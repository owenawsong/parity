using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    internal enum Outcome { DesktopOnly, ControlsInstalled, ApprovalCanceled, ControlsFailed, RestartRequired }
    private const string RuntimeKey = @"SOFTWARE\dotnet\Setup\InstalledVersions\x64";
    private const string EdgeKey = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private const string DotNetUrl = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
    private const string WebViewUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    private const int UntrustedInstaller = 22352;
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    internal static readonly string DesktopExe = Path.Combine(Local, @"Programs\Pairside\Pairside.exe");

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 1 && args[0] == "--install-bluetooth")
        {
            try { return BluetoothProvisioning.Install(); }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Parity Bluetooth", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
        if (args.Length == 2 && (args[0] == "--verify-package" || args[0] == "--verify-bluetooth-package"))
        {
            try
            {
                string directory = Path.GetFullPath(args[1]);
                RequireEmptyStage(directory);
                if (args[0] == "--verify-package") InstallDesktop(directory, new Progress<string>());
                else BluetoothProvisioning.Unpack(directory);
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "parity-package-verification.log"), error.ToString());
                return 1;
            }
        }

        using (var mutex = new System.Threading.Mutex(false, @"Local\Parity.Setup"))
        {
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (System.Threading.AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                MessageBox.Show("Parity Setup is already open.", "Parity Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }

            try
            {
                using (var wizard = new SetupWindow()) Application.Run(wizard);
            }
            finally { mutex.ReleaseMutex(); }
        }
        return 0;
    }

    private static void RequireEmptyStage(string directory)
    {
        string root = Path.GetPathRoot(directory);
        if (String.Equals(root, directory, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(directory) || (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()))
            throw new IOException("Package verification requires an empty staging directory.");
    }

    private static string ReadRegistry(RegistryHive hive, RegistryView view, string key, string property)
    {
        using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
        using (var valueKey = baseKey.OpenSubKey(key))
            return valueKey == null ? null : valueKey.GetValue(property) as string;
    }

    private static bool HasDesktopRuntime()
    {
        string location = ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, RuntimeKey, "InstallLocation");
        if (String.IsNullOrEmpty(location))
            location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        string shared = Path.Combine(location, @"shared\Microsoft.WindowsDesktop.App");
        return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.*").Any(directory =>
        {
            Version version;
            return Version.TryParse(Path.GetFileName(directory), out version) && version.Major == 10
                && File.Exists(Path.Combine(directory, "Microsoft.WindowsDesktop.App.deps.json"));
        });
    }

    private static bool HasWebView()
    {
        var machine = ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, EdgeKey, "pv");
        var user = ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, EdgeKey, "pv");
        Version version;
        return (Version.TryParse(machine, out version) && version.Major > 0) ||
               (Version.TryParse(user, out version) && version.Major > 0);
    }

    internal static string RequiredComponents()
    {
        try
        {
            bool desktop = !HasDesktopRuntime(), web = !HasWebView();
            if (!desktop && !web) return "";
            string missing = desktop && web ? ".NET 10 Desktop Runtime and Edge WebView2" :
                desktop ? ".NET 10 Desktop Runtime" : "Edge WebView2";
            return "Setup will also download and install " + missing + " from Microsoft.";
        }
        catch (Exception e)
        {
            if (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)
                return "Setup checks for .NET 10 and WebView2 and installs missing components from Microsoft.";
            throw;
        }
    }

    internal static void StopParityService()
    {
        using (var service = new System.ServiceProcess.ServiceController(BluetoothProvisioning.ServiceName))
        {
            if (service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) return;
            if (service.Status != System.ServiceProcess.ServiceControllerStatus.StopPending) service.Stop();
            service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
        }
    }

    internal static Outcome Install(bool bluetooth, IProgress<string> status)
    {
        string temp = NewTemp();
        try
        {
            if (!HasDesktopRuntime())
            {
                status.Report("Installing the Microsoft .NET 10 Desktop Runtime…");
                RunVerifiedInstaller(Download(DotNetUrl, temp, "dotnet-desktop-x64.exe"), "/install /quiet /norestart", "Microsoft Corporation");
                if (!HasDesktopRuntime())
                    throw new InvalidOperationException("The .NET 10 Desktop Runtime could not be detected after installation.");
            }
            if (!HasWebView())
            {
                status.Report("Installing Microsoft Edge WebView2…");
                RunVerifiedInstaller(Download(WebViewUrl, temp, "MicrosoftEdgeWebView2Setup.exe"), "/silent /install", "Microsoft Corporation");
                if (!HasWebView())
                    throw new InvalidOperationException("The WebView2 Runtime could not be detected after installation.");
            }
            InstallDesktop(null, status);
            if (!bluetooth) return Outcome.DesktopOnly;
            status.Report("Waiting for administrator approval to set up AirPods controls…");
            int result;
            try
            {
                var start = new ProcessStartInfo(Application.ExecutablePath, "--install-bluetooth")
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
                };
                using (var process = Process.Start(start))
                {
                    process.WaitForExit();
                    result = process.ExitCode;
                }
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode != 1223) throw;
                return Outcome.ApprovalCanceled;
            }
            if (result == BluetoothProvisioning.RestartRequired)
                return Outcome.RestartRequired;
            if (result != 0)
                return Outcome.ControlsFailed;
            return Outcome.ControlsInstalled;
        }
        finally { CleanTemp(temp); }
    }


    private static string NewTemp()
    {
        string path = Path.Combine(Path.GetTempPath(), "ParitySetup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanTemp(string path)
    {
        try { Directory.Delete(path,true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Download(string uri,string directory,string name)
    {
        string file = Path.Combine(directory,name);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        using (var client = new WebClient()) client.DownloadFile(uri,file);
        return file;
    }

    private static string PS(string text) { return "'" + text.Replace("'","''") + "'"; }
    private static string Quote(string path) { return "\"" + path + "\""; }

    private static string VerifyPublisher(string file, string publisher)
    {
        return "$s=Get-AuthenticodeSignature -LiteralPath " + PS(file) + ";" +
            "if($s.Status -ne 'Valid' -or ($s.SignerCertificate.SubjectName.Format($true) -split '\\r?\\n') " +
            "-cnotcontains " + PS("O=" + publisher) + "){exit " + UntrustedInstaller + "};";
    }

    private static int RunPowerShell(string script)
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop';" + script));
        return Run(PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + encoded, false);
    }

    internal static bool TrustedPublisher(string file, string publisher)
    {
        return RunPowerShell(VerifyPublisher(file, publisher) + "exit 0") == 0;
    }

    internal static int RunVerifiedInstaller(string file, string args, string publisher, string hash = null)
    {
        // Keep the executable locked against replacement throughout verification and launch.
        using (var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (hash != null)
            {
                using (var sha = SHA256.Create())
                    if (!String.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A bundled component failed its integrity check.");
            }
            string start = "$p=[Diagnostics.Process]::Start(" + PS(file) + "," + PS(args) + ");$p.WaitForExit();exit $p.ExitCode";
            int result = RunPowerShell(VerifyPublisher(file, publisher) + start);
            if (result == UntrustedInstaller) throw new IOException("Setup could not verify the publisher of " + Path.GetFileName(file) + ".");
            if (result != 0 && result != BluetoothProvisioning.RestartRequired)
                throw new IOException(Path.GetFileName(file) + " returned setup code " + result + ".");
            return result;
        }
    }

    internal static int Run(string executable,string args,bool visible)
    {
        var start = new ProcessStartInfo(executable, args)
        {
            UseShellExecute=visible,
            CreateNoWindow=!visible,
            WindowStyle=visible ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden,
            WorkingDirectory=Environment.SystemDirectory,
        };
        // A process launched from PowerShell 7 can inherit a module path that has no Windows PowerShell modules.
        if (!visible && String.Equals(executable, PowerShell, StringComparison.OrdinalIgnoreCase))
            start.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(PowerShell), "Modules");
        using (var process=Process.Start(start))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    private static void InstallDesktop(string stage,IProgress<string> status)
    {
        status.Report("Verifying the Parity package and installing app files…");
        string temp=NewTemp();
        try
        {
            string archive=Path.Combine(temp,"desktop.zip");
            using (var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("ParityDesktop.zip"))
            using (var zip=File.Create(archive))
                resource.CopyTo(zip);
            string contents=Path.Combine(temp,"contents");
            ZipFile.ExtractToDirectory(archive,contents);
            string script=Path.Combine(contents,"Install-Parity.ps1");
            string log=Path.Combine(Local,@"Pairside\setup.log");
            if (stage!=null) log=Path.Combine(Path.GetDirectoryName(stage),"parity-stage-setup.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            string stageSwitch=stage==null ? "" : " -StageDirectory " + PS(stage);
            string command="$ErrorActionPreference='Stop';try{ & " + PS(script) + " -RegisterUninstall" +
                stageSwitch + " *>> " + PS(log) + ";exit 0}catch{$_ | Out-String | Add-Content -LiteralPath " + PS(log) + ";exit 1}";
            int result=Run(PowerShell,"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + Quote(command),false);
            string target = stage==null ? DesktopExe : Path.Combine(stage,"Pairside.exe");
            string uninstall = Path.Combine(Path.GetDirectoryName(target),"Uninstall-Parity.ps1");
            if (result!=0 || !File.Exists(target) || !File.Exists(uninstall))
                throw new IOException("Parity could not be installed. Details are in " + log + ".");
        }
        finally { CleanTemp(temp); }
    }

}

internal sealed class SetupChoices
{
    private readonly Version targetVersion;
    private readonly bool desktopInstalled;
    private readonly Version desktopVersion;
    private readonly BluetoothProvisioning.Installation controls;
    private readonly bool? wPodsPresent;
    internal readonly AdapterCheck Adapter;

    internal bool WPodsPresent { get { return wPodsPresent == true; } }
    internal bool CanChooseControls { get { return controls.Registered.HasValue && wPodsPresent == false && (Adapter == null || !Adapter.Missing); } }

    private static readonly Version PackageVersion = InstalledFileVersion.Read(typeof(Setup).Assembly.Location);

    internal static SetupChoices Detect()
    {
        bool desktopInstalled = File.Exists(Setup.DesktopExe);
        Version desktopVersion = desktopInstalled ? InstalledFileVersion.Read(Setup.DesktopExe) : null;
        var controls = BluetoothProvisioning.ReadInstallation();
        bool? wPods = BluetoothProvisioning.ReadWPodsPresence();
        // Managed adapters are already bound and need not enumerate as native Windows radios.
        return new SetupChoices(PackageVersion, desktopInstalled, desktopVersion, controls, wPods,
            controls.Registered == false && wPods == false ? AdapterCheck.Detect() : null);
    }

    internal SetupChoices(Version targetVersion, bool desktopInstalled, Version desktopVersion,
        BluetoothProvisioning.Installation controls, bool? wPodsPresent, AdapterCheck adapter = null)
    {
        this.targetVersion = targetVersion;
        this.desktopInstalled = desktopInstalled;
        this.desktopVersion = desktopVersion;
        this.controls = controls;
        this.wPodsPresent = wPodsPresent;
        Adapter = wPodsPresent == false && controls.Registered == false ? adapter : null;
    }

    private static string VersionSuffix(Version version)
    {
        return version == null ? "" : " " + version.ToString(version.Revision > 0 ? 4 : 3);
    }

    private string Action(bool installed, Version version)
    {
        if (!installed) return "Install";
        if (version == null || targetVersion == null || version > targetVersion) return "Replace";
        return version == targetVersion ? "Reinstall" : "Update";
    }

    private string DesktopAction { get { return Action(desktopInstalled, desktopVersion); } }

    private bool FirstInstall { get { return !desktopInstalled && controls.Registered == false && wPodsPresent == false; } }
    internal string Introduction
    {
        get
        {
            if (FirstInstall) return "";
            if (!desktopInstalled && WPodsPresent) return "WPods already manages Bluetooth on this PC.";
            return CurrentInstallations;
        }
    }

    internal string DesktopDescription
    {
        get
        {
            if (FirstInstall && Adapter != null && Adapter.State == AdapterCheck.Result.NoRadio)
                return "Install now and pair through Windows when Bluetooth is available. You can add controls later.";
            if (FirstInstall) return "Pair and play through Windows without changing Bluetooth. You can add controls later.";
            return DesktopDetails;
        }
    }

    internal string ControlsDescription
    {
        get
        {
            if (WPodsPresent) return "To use Parity’s Bluetooth service, remove WPods in Installed apps first.";
            if (Adapter != null && Adapter.Missing) return "Live battery levels and listening modes need a supported Bluetooth adapter.";
            if (FirstInstall) return "Add battery levels, listening modes and EQ. The Bluetooth service and signed USB/IP driver need admin approval. Bluetooth may disconnect or require a restart. Keep a wired or built-in keyboard or mouse handy.";
            return ControlsDetails;
        }
    }

    internal string Heading
    {
        get
        {
            string action = DesktopAction;
            if (action == "Replace") return "Install Parity" + VersionSuffix(targetVersion);
            return action + " Parity" + (action == "Update" && targetVersion != null ? " to" : "") + VersionSuffix(targetVersion);
        }
    }

    internal string CurrentInstallations
    {
        get
        {
            string desktop = !desktopInstalled ? "The desktop app is not installed for this account." :
                desktopVersion == null ? "The desktop app is installed. Its version is unknown." :
                "Desktop app" + VersionSuffix(desktopVersion) + " is installed.";
            return desktop + Environment.NewLine + DescribeControls();
        }
    }

    private string Plan(string action, string component)
    {
        if (targetVersion == null)
            return action + " " + component + (action == "Replace" ? " with the version in this setup." : ".");
        string version = VersionSuffix(targetVersion);
        if (action == "Update") return "Update " + component + " to" + version + ".";
        if (action == "Replace") return "Replace " + component + " with version" + version + ".";
        return action + " " + component + " at version" + version + ".";
    }

    internal string DesktopDetails
    {
        get
        {
            string plan = Plan(DesktopAction, "the desktop app");
            if (controls.Registered == true)
                return plan + (controls.Version == null ? " Keep the existing AirPods controls installation." :
                    " Keep AirPods controls at" + VersionSuffix(controls.Version) + ".");
            if (WPodsPresent) return plan + " WPods continues to manage Bluetooth.";
            if (controls.Registered == false && wPodsPresent == false) return plan + " Pair and play through Windows Bluetooth.";
            return plan;
        }
    }

    internal string ControlsDetails
    {
        get
        {
            if (WPodsPresent)
                return "WPods manages Bluetooth. Remove it in Installed apps before choosing Parity’s AirPods controls.";
            if (Adapter != null && Adapter.Missing)
                return "Battery readings and listening modes need a supported USB Bluetooth radio. You can add controls later.";
            if (controls.Registered == null)
                return "Check again to verify the existing Bluetooth service. You can still set up the desktop app.";
            if (!CanChooseControls)
                return "Setup could not check whether WPods manages Bluetooth. You can still set up the desktop app.";
            string action = Action(controls.Registered == true, controls.Version);
            string features = controls.Registered == false ? " Battery readings and listening modes use a Bluetooth service and signed USB/IP driver." : "";
            return Plan(action, "AirPods controls") + features +
                " Administrator approval is required. Bluetooth may disconnect and Windows may need to restart.";
        }
    }

    internal string ActionLabel(bool includeControls)
    {
        return DesktopAction + (includeControls ? " with AirPods controls" : " desktop app only");
    }

    private string DescribeControls()
    {
        if (controls.Registered == false) return "Parity AirPods controls are not installed.";
        if (controls.Registered == null) return "Setup could not check for installed AirPods controls.";
        string version = controls.Version == null ? "AirPods controls are registered. Their version is unknown." :
            "AirPods controls" + VersionSuffix(controls.Version) + " are installed.";
        switch (controls.State)
        {
            case BluetoothProvisioning.ServiceState.RestartPending:
                return version + " A Windows restart is pending.";
            case BluetoothProvisioning.ServiceState.Running:
                return version + " The Bluetooth service is running.";
            case BluetoothProvisioning.ServiceState.Starting:
                return version + " The Bluetooth service is starting.";
            case BluetoothProvisioning.ServiceState.Stopping:
                return version + " The Bluetooth service is stopping.";
            case BluetoothProvisioning.ServiceState.NotRunning:
                return version + " The Bluetooth service is not running.";
            default:
                return version + " Setup could not verify the Bluetooth service status.";
        }
    }

    internal bool NeedsRestart(Setup.Outcome outcome)
    {
        return outcome == Setup.Outcome.RestartRequired || controls.State == BluetoothProvisioning.ServiceState.RestartPending;
    }

    internal string CompletionDetails(Setup.Outcome outcome)
    {
        string message = "The desktop app" + VersionSuffix(desktopVersion) + " is installed." + Environment.NewLine + Environment.NewLine;
        if (outcome == Setup.Outcome.ApprovalCanceled) message += "The Windows administrator prompt was canceled. ";
        if (outcome == Setup.Outcome.ControlsFailed) message += "AirPods controls setup failed. ";
        message += DescribeControls();

        if (NeedsRestart(outcome)) return message + " Restart Windows, then open Parity.";
        if (WPodsPresent) return message + " WPods manages Bluetooth on this PC.";
        if (outcome == Setup.Outcome.ApprovalCanceled)
            return message + " Run Setup again and approve the administrator prompt to set up AirPods controls.";
        if (outcome == Setup.Outcome.ControlsFailed || (outcome == Setup.Outcome.ControlsInstalled && controls.Registered != true))
            return message + " Run Setup again to retry AirPods controls.";
        if (outcome == Setup.Outcome.DesktopOnly && controls.Registered == false && wPodsPresent == false)
            return message + " Open Parity to pair through Windows. You can add AirPods controls later by running Setup again.";
        if (outcome == Setup.Outcome.DesktopOnly && controls.Version != null && targetVersion != null && controls.Version < targetVersion)
            return message + " To update AirPods controls to" + VersionSuffix(targetVersion) + ", run Setup again and select AirPods controls.";
        if (controls.State == BluetoothProvisioning.ServiceState.NotRunning)
            return message + " Run Setup again to repair AirPods controls.";
        return message;
    }
}

internal sealed class SetupWindow : Form
{
    private readonly Label heading = new Label();
    private readonly Label status = new Label();
    private readonly Button next;
    private readonly SetupOption desktop;
    private readonly SetupOption bluetooth;
    private readonly ProgressBar progress = new ProgressBar();
    private readonly Label currentInstallations = new Label();
    private readonly Label adapter = new Label();
    private readonly Label dependencies = new Label();
    private readonly LinkLabel settings = new LinkLabel();
    private readonly TableLayoutPanel layout = new TableLayoutPanel();
    private readonly Func<SetupChoices> detect;
    private readonly float scale;
    private readonly int contentWidth;
    private bool busy;
    private bool installed;
    private bool needsRestart;
    private bool showAdapter;
    private bool showSettings;
    private SetupChoices choices;

    private int Px(int value) { return (int)Math.Round(value * scale, MidpointRounding.AwayFromZero); }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    internal SetupWindow() : this(SetupChoices.Detect, Setup.RequiredComponents()) { }

    internal SetupWindow(Func<SetupChoices> readChoices, string prerequisites = "")
    {
        detect = readChoices;
        Text = "Parity Setup";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 10);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = SetupAppearance.Canvas;
        ForeColor = SetupAppearance.Ink;
        using (Graphics g = CreateGraphics()) scale = Math.Max(1, g.DpiX / 96f);
        if (!SetupAppearance.Contrast)
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }
        var screen = Screen.FromControl(this).WorkingArea.Size;
        int w = Math.Min(Px(526), screen.Width - Px(24));
        contentWidth = w - Px(52) - SystemInformation.VerticalScrollBarWidth;
        desktop = new SetupOption(Px);
        bluetooth = new SetupOption(Px);
        next = new SetupAction(Px);
        ClientSize = new Size(w, Math.Min(Px(508), screen.Height - Px(70)));
        SuspendLayout();
        layout.Dock = DockStyle.Fill;
        layout.AutoScroll = false;
        layout.Padding = new Padding(Px(26), Px(20), Px(26), Px(6));
        layout.ColumnCount = 1;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowCount = 8;
        for (int row = 0; row < layout.RowCount; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        FormatText(heading, 5);
        heading.Font = new Font("Segoe UI", 20, FontStyle.Bold);
        heading.ForeColor = SetupAppearance.Ink;
        FormatText(currentInstallations, 10);
        desktop.Text = "Desktop app only";
        desktop.Width = contentWidth;
        desktop.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        desktop.Checked = true;
        desktop.TabIndex = 0;
        desktop.Margin = new Padding(0, 0, 0, Px(9));
        bluetooth.Text = "Desktop app and AirPods controls";
        bluetooth.Width = contentWidth;
        bluetooth.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        bluetooth.TabIndex = 1;
        bluetooth.Margin = new Padding(0, 0, 0, Px(13));
        bluetooth.CheckedChanged += delegate { RefreshInstallButton(); };
        FormatText(adapter, 4);
        FormatText(settings, 14);
        settings.LinkColor = settings.VisitedLinkColor = SetupAppearance.Contrast ? SystemColors.HotTrack : SetupAppearance.Accent;
        settings.ActiveLinkColor = SetupAppearance.Ink;
        settings.LinkBehavior = LinkBehavior.HoverUnderline;
        settings.TabIndex = 2;
        settings.LinkClicked += delegate
        {
            if (!choices.WPodsPresent) { RefreshBluetoothChoice(); return; }
            try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); }
            catch (Win32Exception)
            {
                SetStatus("Open Settings, then Apps > Installed apps to manage WPods.", true);
            }
        };
        FormatText(status, 5);
        status.Visible = false;
        FormatText(dependencies, 6);
        dependencies.Text = prerequisites;
        dependencies.Visible = prerequisites.Length > 0;
        layout.Controls.Add(heading);
        layout.Controls.Add(currentInstallations);
        layout.Controls.Add(adapter);
        layout.Controls.Add(settings);
        layout.Controls.Add(desktop);
        layout.Controls.Add(bluetooth);
        layout.Controls.Add(dependencies);
        layout.Controls.Add(status);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = Px(79), Padding = new Padding(Px(26), Px(10), Px(26), Px(26)) };
        progress.Style = ProgressBarStyle.Marquee;
        progress.Dock = DockStyle.Top;
        progress.Height = Px(4);
        progress.Visible = false;
        next.Dock = DockStyle.Fill;
        next.Font = new Font("Segoe UI Semibold", 10);
        next.TabIndex = 0;
        next.Click += Begin;
        footer.Controls.Add(next);
        Controls.Add(layout);
        Controls.Add(progress);
        Controls.Add(footer);
        layout.TabIndex = 0;
        footer.TabIndex = 1;
        AcceptButton = next;
        RefreshBluetoothChoice();
        Activated += delegate { RefreshBluetoothChoice(); };
        FormClosing += delegate(object sender, FormClosingEventArgs args) { if (busy) args.Cancel = true; };
        ResumeLayout(true);
    }

    private void FormatText(Label label, int gap)
    {
        label.AutoSize = true;
        label.MaximumSize = new Size(contentWidth, 0);
        label.Margin = new Padding(0, 0, 0, Px(gap));
        label.UseMnemonic = false;
        label.ForeColor = SetupAppearance.Secondary;
    }

    private void SetStatus(string message, bool problem)
    {
        status.Text = message;
        status.ForeColor = problem ? SetupAppearance.Note : SetupAppearance.Ink;
        status.Visible = message.Length != 0;
        FitContent();
        if (status.Visible && !installed) layout.ScrollControlIntoView(status);
    }

    private void FitContent()
    {
        // Measure children at the actual wrap width. TableLayoutPanel's preferred
        // height also counts its unused scrolling space when AutoScroll is on.
        int height = layout.Padding.Vertical + Px(89) + (busy && !installed ? Px(4) : 0);
        foreach (Control item in layout.Controls)
        {
            if (installed && item != heading && item != status) continue;
            if ((item == currentInstallations && item.Text.Length == 0) ||
                (item == adapter && !showAdapter) || (item == settings && !showSettings) ||
                (item == dependencies && dependencies.Text.Length == 0) ||
                (item == status && status.Text.Length == 0)) continue;
            height += (item.AutoSize ? item.GetPreferredSize(new Size(contentWidth, 0)).Height : item.Height)
                + item.Margin.Vertical;
        }
        // Reserve the same screen position for the action during normal setup.
        if (busy && !installed) height = Math.Max(height, ClientSize.Height);
        int limit = Screen.FromControl(this).WorkingArea.Height - Px(60);
        int desired = Math.Max(Px(245), height);
        layout.AutoScroll = desired > limit;
        if (Visible && Top + desired + Height - ClientSize.Height > Screen.FromControl(this).WorkingArea.Bottom)
            Top = Math.Max(Screen.FromControl(this).WorkingArea.Top, Screen.FromControl(this).WorkingArea.Bottom - desired - Px(40));
        ClientSize = new Size(ClientSize.Width, Math.Min(limit, desired));
    }

    private bool RefreshBluetoothChoice()
    {
        if (busy || installed) return false;
        SetupChoices previous = choices;
        choices = detect();
        bool changed = bluetooth.Checked && (!choices.CanChooseControls ||
            previous == null || !AdapterCheck.SameCandidates(previous.Adapter, choices.Adapter));
        layout.SuspendLayout();
        heading.Text = choices.Heading;
        currentInstallations.Text = choices.Introduction;
        currentInstallations.Visible = currentInstallations.Text.Length > 0;
        desktop.Describe(choices.DesktopDescription);
        bluetooth.Enabled = choices.CanChooseControls;
        if (changed || !choices.CanChooseControls) desktop.Checked = true;
        adapter.Visible = showAdapter = choices.Adapter != null;
        adapter.Text = choices.Adapter == null ? "" : choices.Adapter.Detail;
        bool caution = choices.Adapter != null && (choices.Adapter.State == AdapterCheck.Result.Caution ||
            choices.Adapter.State == AdapterCheck.Result.Unavailable);
        adapter.ForeColor = caution ? SetupAppearance.Note : SetupAppearance.Secondary;
        settings.Text = choices.WPodsPresent ? "Open Installed apps" : "Check again";
        settings.Visible = showSettings = !choices.CanChooseControls || (choices.Adapter != null && choices.Adapter.State != AdapterCheck.Result.Present);
        adapter.Margin = new Padding(0, 0, 0, Px(showSettings ? 4 : 14));
        bluetooth.Describe(choices.ControlsDescription);
        bluetooth.AccessibleDescription = (choices.ControlsDescription + " " + adapter.Text).Trim();
        if (changed) SetStatus("Bluetooth changed. Review your choice before continuing.", true);
        RefreshInstallButton();
        layout.ResumeLayout(true);
        FitContent();
        return changed;
    }

    private void RefreshInstallButton()
    {
        if (!busy && !installed && choices != null)
            next.Text = choices.ActionLabel(bluetooth.Checked);
    }

    private void ShowCompletion(Setup.Outcome outcome)
    {
        choices = detect();
        installed = true;
        needsRestart = choices.NeedsRestart(outcome);
        currentInstallations.Visible = false;
        desktop.Visible = bluetooth.Visible = adapter.Visible = settings.Visible = dependencies.Visible = false;
        heading.Text = needsRestart ? "Restart to finish Bluetooth setup" : "Parity desktop is ready";
        SetStatus(choices.CompletionDetails(outcome), outcome == Setup.Outcome.ControlsFailed);
        next.Text = needsRestart ? "Close" : "Open Parity";
        layout.AutoScrollPosition = Point.Empty;
        FitContent();
    }

    private async void Begin(object sender,EventArgs args)
    {
        if (installed)
        {
            if (needsRestart) { Close(); return; }
            try { Process.Start(Setup.DesktopExe); Close(); }
            catch (Win32Exception error) { SetStatus(error.Message, true); }
            return;
        }

        if (RefreshBluetoothChoice()) return;
        busy=true;
        next.Enabled=false;
        bool addControls = bluetooth.Checked && bluetooth.Enabled;
        desktop.Enabled=false;
        bluetooth.Enabled=false;
        progress.Visible=true;
        settings.Enabled = false;
        SetStatus("Checking the required Windows components…", false);
        next.Text = "Installing…";
        try
        {
            var reporter=new Progress<string>(message=> { if (busy && !installed) SetStatus(message, false); });
            ShowCompletion(await Task.Run(()=>Setup.Install(addControls, reporter)));
        }
        catch (Exception error)
        {
            SetStatus(error.Message, true);
        }
        finally
        {
            busy=false;
            progress.Visible=false;
            desktop.Enabled=true;
            settings.Enabled = true;
            next.Enabled=true;
            if (installed) next.Focus();
            RefreshBluetoothChoice();
        }
    }
}
