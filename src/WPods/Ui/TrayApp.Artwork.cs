using System.Text.Json;
using WPods.Core;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    private bool _importingArtwork;
    private string? _artworkNotice;

    private async void ChangeArtwork(bool import)
    {
        if (_exiting || _importingArtwork || _main is not { } main || _mainCompact) return;
        string? path = null;
        if (import)
        {
            using var picker = new OpenFileDialog
            {
                Title = Text("artwork.import"),
                Filter = "Parity artwork pack (*.zip)|*.zip",
                Multiselect = false,
                RestoreDirectory = true,
            };
            if (picker.ShowDialog(main) != DialogResult.OK) return;
            path = picker.FileName;
        }

        _importingArtwork = true;
        _artworkNotice = null;
        SendArtworkStatus();
        try
        {
            await Task.Run(() =>
            {
                if (path is null) WebPane.LocalArtwork.Clear();
                else WebPane.LocalArtwork.Import(path);
            });
            _artworkNotice = import ? "imported" : "cleared";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Log.Warn("ui", $"Artwork pack import: {e.GetType().Name}");
            _artworkNotice = "failed";
        }
        finally
        {
            _importingArtwork = false;
            SendArtworkStatus();
        }
    }

    private void SendArtworkStatus()
    {
        if (_exiting || !MainLive) return;
        var w = _writer.Begin("artworkStatus");
        w.WriteBoolean("busy", _importingArtwork);
        w.WriteString("notice", _artworkNotice);
        PostMain(_writer.End());
    }
}
