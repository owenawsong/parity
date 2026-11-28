using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using WPods.Core;

namespace WPods.Ui;

/// <summary>
/// One WebView2 controller in a host window, showing a page of web\ through https://app.wpods/. Messages from the page
/// arrive on the UI thread; <see cref="Post"/> drops messages until the page has sent "ready".
/// </summary>
internal sealed class WebPane : IDisposable
{
    private static string HostName => AppIdentity.IsPairside ? "app.pairside" : "app.wpods";
    internal static ArtworkPack LocalArtwork { get; } = new(Path.Combine(AppIdentity.Profile, "Artwork"));
    private static readonly Lazy<ArtworkPack.Active?> LoadedArtwork = new(() =>
    {
        try { return LocalArtwork.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Log.Warn("ui", "Could not load imported artwork.");
            return null;
        }
    });

    private readonly Action<WebPane, PageMessage> _onMessage;
    private readonly Action<WebPane, CoreWebView2ProcessFailedKind> _onFailed;
    private CoreWebView2Controller? _controller;
    private Rectangle _bounds;
    private bool _visible = true;
    private bool _disposed;

    public WebPane(Action<WebPane, PageMessage> onMessage, Action<WebPane, CoreWebView2ProcessFailedKind> onFailed, bool reduceMotion)
    {
        _onMessage = onMessage;
        _onFailed = onFailed;
        ReduceMotion = reduceMotion;
    }

    /// <summary>The page sent "ready" (it has its listener and waits for init).</summary>
    public bool Ready { get; private set; }

    /// <summary>One environment per process; user data in %LOCALAPPDATA%\WPods\WebView2.</summary>
    public static Task<CoreWebView2Environment> CreateEnvironmentAsync() =>
        CoreWebView2Environment.CreateAsync(
            null,
            Path.Combine(AppIdentity.Profile, "WebView2"),
            new CoreWebView2EnvironmentOptions());

    /// <summary>Creates the controller in <paramref name="parent"/> and navigates to <paramref name="page"/> (e.g. "index.html").</summary>
    public async Task InitializeAsync(CoreWebView2Environment environment, nint parent, string page, Color background)
    {
        CoreWebView2ControllerOptions options = environment.CreateCoreWebView2ControllerOptions();
        options.DefaultBackgroundColor = background;
        CoreWebView2Controller controller = await environment.CreateCoreWebView2ControllerAsync(parent, options);
        if (_disposed)
        {
            controller.Close();
            return;
        }
        _controller = controller;
        controller.AllowExternalDrop = false;
        controller.Bounds = _bounds;
        controller.IsVisible = _visible;
        CoreWebView2 core = controller.CoreWebView2;
        CoreWebView2Settings settings = core.Settings;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
#endif
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsNonClientRegionSupportEnabled = false;
        core.SetVirtualHostNameToFolderMapping(HostName, Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += static (_, e) => e.Cancel = !IsAppOrigin(e.Uri);
        if (AppIdentity.IsPairside && page is ("index.html" or "popup.html") && LoadedArtwork.Value is { } artwork)
        {
            core.SetVirtualHostNameToFolderMapping(ArtworkPack.Host, artwork.Folder, CoreWebView2HostResourceAccessKind.Allow);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(artwork.Script);
            if (_disposed) return;
        }
        core.NewWindowRequested += static (_, e) => e.Handled = true;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn("ui", $"WebView2 {page} process failed: {e.ProcessFailedKind} {e.Reason}");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                // Before the host's posted rebuild: nothing queued earlier may post to the dead webview.
                Ready = false;
                _onFailed(this, e.ProcessFailedKind);
            }
        };
        if (ReduceMotion)
        {
            await ApplyMotionPreferenceAsync(core, true);
            if (_disposed) return;
        }
        core.Navigate($"https://{HostName}/{page}");
    }

    public bool ReduceMotion { get; private set; }

    public void SetReducedMotion(bool reduce)
    {
        if (ReduceMotion == reduce) return;
        ReduceMotion = reduce;
        if (_controller is { } controller)
            _ = ApplyMotionPreferenceAsync(controller.CoreWebView2, reduce);
    }

    private static async Task ApplyMotionPreferenceAsync(CoreWebView2 core, bool reduce)
    {
        // CSS, videos controlled by matchMedia, and JS animations all follow the same preference.
        // An empty features list releases the override and restores the Windows preference.
        string options = reduce
            ? """{"features":[{"name":"prefers-reduced-motion","value":"reduce"}]}"""
            : """{"features":[]}""";
        try { await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia", options); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            Log.Warn("ui", $"Could not apply motion preference: {e.Message}");
        }
    }

    public void Post(string json)
    {
        if (Ready && _controller is { } controller)
        {
            controller.CoreWebView2.PostWebMessageAsJson(json);
        }
    }

    public void SetBounds(Rectangle bounds)
    {
        _bounds = bounds;
        if (_controller is { } controller)
        {
            controller.Bounds = bounds;
        }
    }

    /// <summary>Hidden = no rendering; showing again also resumes a suspended page.</summary>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (_controller is { } controller)
        {
            controller.IsVisible = visible;
        }
    }

    /// <summary>Suspends the hidden page's script and timers (frees memory); a later <see cref="SetVisible"/>(true) resumes it.</summary>
    public async Task SuspendAsync()
    {
        if (_controller is { IsVisible: false } controller)
        {
            try
            {
                await controller.CoreWebView2.TrySuspendAsync();
            }
            catch (Exception e) when (e is InvalidOperationException or COMException)
            {
                // Not suspendable right now; it stays hidden, which is enough.
                Log.Info("ui", $"page not suspended: {e.Message}");
            }
        }
    }

    public void SetBackground(Color background)
    {
        if (_controller is { } controller)
        {
            controller.DefaultBackgroundColor = background;
        }
    }

    public void Focus() => _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);

    public void NotifyMoved() => _controller?.NotifyParentWindowPositionChanged();

    public void Dispose()
    {
        _disposed = true;
        Ready = false;
        _controller?.Close();
        _controller = null;
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsAppOrigin(e.Source)) return;
        PageMessage? message;
        try
        {
            message = JsonSerializer.Deserialize(e.WebMessageAsJson, PageJson.Default.PageMessage);
        }
        catch (JsonException ex)
        {
            Log.Warn("ui", $"page message not parsed: {ex.Message}");
            return;
        }
        if (message is null)
        {
            return;
        }
        if (message.Type == "ready")
        {
            Ready = true;
        }
        _onMessage(this, message);
    }

    private static bool IsAppOrigin(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.IdnHost == HostName;
}
