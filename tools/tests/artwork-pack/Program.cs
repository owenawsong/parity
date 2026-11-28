using System.IO.Compression;
using System.Text;
using WPods.Core;

if (args.Length == 2)
{
    var exportedPack = new ArtworkPack(args[1]);
    exportedPack.Import(args[0]);
    var active = exportedPack.Load() ?? throw new InvalidOperationException("Artwork pack did not load.");
    File.WriteAllText(Path.Combine(args[1], "test-init.js"), active.Script);
    Console.WriteLine($"Imported {Directory.GetFiles(active.Folder).Length} media files.");
    return;
}

var temp = Directory.CreateTempSubdirectory("parity-art-");
try
{
    var pack = new ArtworkPack(Path.Combine(temp.FullName, "profile"));
    string zipPath = Path.Combine(temp.FullName, "art.zip");
    const string valid = """
        {"version":1,"hardware":{"AirPods Max 2":{"headphone":"headphone.webp"}},
         "waiting":{},"connections":{},"popups":{}}
        """;

    void WritePack(string manifest, string mediaName = "headphone.webp", byte[]? media = null, bool extra = false)
    {
        File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            writer.Write(manifest);
        using (var file = zip.CreateEntry(mediaName).Open())
            file.Write(media ?? Encoding.ASCII.GetBytes("RIFF1234WEBP"));
        if (extra) zip.CreateEntry("unlisted.js");
    }

    WritePack(valid);
    pack.Import(zipPath);
    var installed = pack.Load() ?? throw new InvalidOperationException("Missing imported pack.");
    if (!installed.Script.Contains($"https://art.pairside/headphone.webp?v={installed.Id}", StringComparison.Ordinal))
        throw new InvalidOperationException("Incorrect artwork origin.");
    if (!File.Exists(Path.Combine(installed.Folder, "headphone.webp")))
        throw new InvalidOperationException("Missing imported media.");

    void CheckRejected()
    {
        try { pack.Import(zipPath); }
        catch (InvalidDataException)
        {
            if (pack.Load()?.Id != installed.Id)
                throw new InvalidOperationException("A failed import replaced the installed pack.");
            return;
        }
        throw new InvalidOperationException("Invalid artwork pack was accepted.");
    }

    WritePack(valid.Replace("headphone.webp", "../headphone.webp"), "../headphone.webp");
    CheckRejected();
    WritePack(valid, extra: true);
    CheckRejected();
    WritePack(valid, media: Encoding.ASCII.GetBytes("invalid     "));
    CheckRejected();

    pack.Clear();
    if (pack.Load() is not null || !File.Exists(Path.Combine(installed.Folder, "headphone.webp")))
        throw new InvalidOperationException("Clearing the selection broke a running viewer.");
    Console.WriteLine("Artwork pack import, validation, and clearing passed.");
}
finally
{
    temp.Delete(recursive: true);
}