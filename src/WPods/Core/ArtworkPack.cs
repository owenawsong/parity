using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WPods.Core;

internal sealed class ArtworkPack(string root)
{
    internal const string Host = "art.pairside";
    private const int MaxFile = 24 * 1024 * 1024, MaxTotal = 240 * 1024 * 1024, MaxManifest = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex MediaName = new(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,95}\.(webp|webm)\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ModelNames = new(StringComparer.Ordinal)
    {
        "AirPods 1", "AirPods 2", "AirPods 3", "AirPods 4", "AirPods 4 (ANC)", "AirPods 5",
        "AirPods Pro 1", "AirPods Pro 2", "AirPods Pro 3", "AirPods Max", "AirPods Max 1", "AirPods Max 2",
        "max:space-gray", "max:sky-blue", "max:green", "max:pink", "max:midnight", "max:blue", "max:purple", "max:orange",
    };
    private string Selected => Path.Combine(root, "selected");

    internal sealed record Hardware(string? Left, string? Right, string? Case, string? CaseCharging, string? CaseOpen, string? Headphone);
    internal sealed record Wait(string Intro, string Loop, string Poster, double? Cue, bool Aligned);
    internal sealed record Scene(string Video, string Poster);
    internal sealed record Popup(string Layout, Scene Standard, Scene? Charging);
    internal sealed record Manifest(int Version, Dictionary<string, Hardware> Hardware, Dictionary<string, Wait> Waiting,
        Dictionary<string, string> Connections, Dictionary<string, Popup> Popups);
    internal sealed record Active(string Id, string Folder, string Script);

    internal Active? Load()
    {
        if (!File.Exists(Selected) || new FileInfo(Selected).Length > 64) return null;
        var id = File.ReadAllText(Selected);
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        string versionFolder = Path.Combine(root, id);
        string manifestPath = Path.Combine(versionFolder, "manifest.json");
        string folder = Path.Combine(versionFolder, "media");
        if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > MaxManifest) return null;
        Manifest manifest = ReadManifest(File.ReadAllText(manifestPath));
        var mapped = Map(manifest, (file, ext) =>
        {
            string name = CheckName(file, ext);
            if (!File.Exists(Path.Combine(folder, name))) throw new InvalidDataException("Artwork file is missing.");
            return $"https://{Host}/{name}?v={id}";
        });
        return new(id, folder, "window.parityArtwork = " + JsonSerializer.Serialize(mapped, Json) + ";");
    }

    internal void Import(string file)
    {
        if (new FileInfo(file).Length > MaxTotal) throw new InvalidDataException("Artwork pack is too large.");
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count is < 2 or > 300) throw new InvalidDataException("Unexpected number of files.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Duplicate artwork file.");
        if (!entries.TryGetValue("manifest.json", out var spec) || spec.Length is < 2 or > MaxManifest)
            throw new InvalidDataException("The artwork manifest is missing.");

        using var content = spec.Open();
        using var buffer = new MemoryStream();
        CopyExact(content, buffer, spec.Length);
        Manifest manifest = ReadManifest(System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        var selected = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long total = 0;
        var checkedManifest = Map(manifest, (file, ext) =>
        {
            string name = CheckName(file, ext);
            if (!entries.TryGetValue(name, out var entry) || entry.FullName != name || entry.Length is < 12 or > MaxFile)
                throw new InvalidDataException("Invalid artwork file.");
            if (selected.TryAdd(name, entry)) total += entry.Length;
            if (total > MaxTotal) throw new InvalidDataException("The artwork media exceeds the size limit.");
            return name;
        });
        if (selected.Count != entries.Count - 1) throw new InvalidDataException("The pack contains unlisted files.");

        string id = Guid.NewGuid().ToString("N");
        string destination = Path.Combine(root, id);
        string folder = Path.Combine(destination, "media");
        string pending = Path.Combine(root, id + ".new");
        Directory.CreateDirectory(folder);
        bool committed = false;
        try
        {
            byte[] signature = new byte[12];
            foreach ((string name, ZipArchiveEntry entry) in selected)
            {
                using var input = entry.Open();
                input.ReadExactly(signature);
                bool valid = name.EndsWith(".webp", StringComparison.Ordinal)
                    ? signature.AsSpan(0, 4).SequenceEqual("RIFF"u8) && signature.AsSpan(8, 4).SequenceEqual("WEBP"u8)
                    : signature.AsSpan(0, 4).SequenceEqual(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 });
                if (!valid) throw new InvalidDataException("A media file has an unexpected format.");
                using var output = File.Create(Path.Combine(folder, name));
                output.Write(signature);
                CopyExact(input, output, entry.Length - signature.Length);
            }
            File.WriteAllText(Path.Combine(destination, "manifest.json"), JsonSerializer.Serialize(checkedManifest, Json));
            File.WriteAllText(pending, id);
            File.Move(pending, Selected, overwrite: true);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                File.Delete(pending);
                Directory.Delete(destination, recursive: true);
            }
        }
    }

    internal void Clear() => File.Delete(Selected);

    private static Manifest ReadManifest(string text) => JsonSerializer.Deserialize<Manifest>(text, Json)
        ?? throw new InvalidDataException("The artwork manifest is empty.");

    private static string CheckName(string? file, string ext)
    {
        if (file is null || !file.EndsWith(ext, StringComparison.Ordinal) || !MediaName.IsMatch(file))
            throw new InvalidDataException("Invalid artwork filename.");
        return file;
    }

    private static Manifest Map(Manifest input, Func<string?, string, string> resolve)
    {
        string Photo(string? value) => resolve(value, ".webp");
        string Movie(string? value) => resolve(value, ".webm");
        string? Optional(string? value) => value is null ? null : Photo(value);
        Scene ReadScene(Scene? scene) => scene is null ? throw new InvalidDataException("Missing popup scene.")
            : new(Movie(scene.Video), Photo(scene.Poster));
        Dictionary<string, T> Checked<T>(Dictionary<string, T>? source, Func<T, T> project)
        {
            if (source is null || source.Keys.Any(key => !ModelNames.Contains(key)) || source.Values.Any(value => value is null))
                throw new InvalidDataException("Invalid artwork model.");
            return source.ToDictionary(item => item.Key, item => project(item.Value), StringComparer.Ordinal);
        }
        if (input.Version != 1 || input.Hardware?.Count is not > 0)
            throw new InvalidDataException("Unsupported artwork pack.");

        return new(1,
            Checked(input.Hardware, art => art.Headphone is { } headset
                ? new(null, null, null, null, null, Photo(headset))
                : new(Photo(art.Left), Photo(art.Right), Photo(art.Case), Optional(art.CaseCharging), Optional(art.CaseOpen), null)),
            Checked(input.Waiting, wait => wait.Cue is < 0 or > 60
                ? throw new InvalidDataException("Invalid artwork animation cue.")
                : new(Movie(wait.Intro), Movie(wait.Loop), Photo(wait.Poster), wait.Cue, wait.Aligned)),
            Checked(input.Connections, Movie),
            Checked(input.Popups, popup => popup.Layout is "split" or "single"
                ? new(popup.Layout, ReadScene(popup.Standard), popup.Charging is { } charging ? ReadScene(charging) : null)
                : throw new InvalidDataException("Invalid popup layout.")));
    }

    private static void CopyExact(Stream from, Stream to, long length)
    {
        Span<byte> data = stackalloc byte[8192];
        while (length > 0)
        {
            int read = Math.Min(data.Length, (int)length);
            from.ReadExactly(data[..read]);
            to.Write(data[..read]);
            length -= read;
        }
        if (from.ReadByte() != -1) throw new InvalidDataException("An artwork file exceeds its declared size.");
    }
}
