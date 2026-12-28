using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace LunaStudy.Core;

/// <summary>A research file that has been read and checked, but not yet imported.</summary>
/// <param name="Import">Imports it, and gives the pack as it was stored.</param>
public sealed record PreparedPack(Pack Pack, Func<Pack> Import);

/// <summary>Research files: the ones shipped with the app and the ones the user has imported.
/// An imported zip is kept as a folder with the research file and its images.</summary>
public sealed class PackLibrary(string builtInFolder, string importFolder)
{
    // Names of packs on their way in or out. They are not loaded.
    private const string Incoming = ".new-";
    private const string Outgoing = ".old-";

    public List<Pack> Load()
    {
        var packs = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);
        // Imported files come last, so a newer version replaces the shipped one with the same title.
        foreach (var folder in new[] { builtInFolder, importFolder })
            foreach (var entry in Entries(folder))
            {
                var pack = Read(entry);
                if (pack.Domains.Count > 0) packs[pack.Title] = pack;
            }
        return [.. packs.Values.OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)];
    }

    public Pack Import(string file) => Import(Path.GetFileName(file), File.ReadAllBytes(file));

    /// <summary>Imports the text of a research file, for places that give a stream and no path.</summary>
    public Pack Import(string text, string fallbackTitle) => Prepare(text, fallbackTitle).Import();

    /// <summary>Imports a zip or a research file, told apart by what is in it.</summary>
    /// <param name="name">The file name or title, used if the research has no title.</param>
    public Pack Import(string name, byte[] data) => Prepare(name, data).Import();

    /// <summary>Reads and checks a file as <see cref="Import(string, byte[])"/> does, and changes nothing.</summary>
    public PreparedPack Prepare(string name, byte[] data)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is ".md" or ".zip") name = Path.GetFileNameWithoutExtension(name);
        var isZip = data.AsSpan().StartsWith("PK\u0003\u0004"u8) || data.AsSpan().StartsWith("PK\u0005\u0006"u8);
        if (isZip) return PrepareZip(data, name);
        try
        {
            return Prepare(Decode(data), name);
        }
        // Named as a zip, but neither a zip nor research.
        catch (InvalidDataException e) when (extension == ".zip")
        {
            throw UnreadableZip(e);
        }
    }

    private PreparedPack Prepare(string text, string fallbackTitle)
    {
        var pack = ResearchParser.Parse(text, fallbackTitle);
        Require(pack);
        return new PreparedPack(pack, () =>
        {
            Store(pack, ".md", text, File.WriteAllText);
            return pack;
        });
    }

    private static InvalidDataException UnreadableZip(Exception cause) =>
        new("The zip file is damaged or is not a zip file.", cause);

    /// <summary>Runs a step that reads the zip itself. .NET's own message is a text key in a trimmed app, so it
    /// is replaced.</summary>
    private static T ReadZip<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw UnreadableZip(e);
        }
    }

    private PreparedPack PrepareZip(byte[] data, string fallbackTitle)
    {
        using var zip = ReadZip(() => new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read));
        // Some Windows tools write "\" in the names. They are only looked up, never used as paths to write to.
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in ReadZip(() => zip.Entries)) entries.TryAdd(entry.FullName.Replace('\\', '/'), entry);

        var research = entries.Keys.Where(n => n.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            && PackFile.IsSafePath(n) && n.Count(c => c == '/') <= 1
            // Extra files that macOS puts in zips.
            && !n.StartsWith("__MACOSX/") && !Path.GetFileName(n).StartsWith('.')).ToList();
        if (research.Count != 1)
            throw new InvalidDataException("A zip needs exactly one .md file, at the top or in one folder.");
        var folder = research[0][..(research[0].LastIndexOf('/') + 1)];

        // Counted as the bytes come out: the sizes a zip states cannot be trusted.
        var left = PackFile.MaxUnpackedBytes;
        byte[] Unpack(ZipArchiveEntry entry, int max)
        {
            var bytes = ReadZip(() =>
            {
                using var stream = entry.Open();
                return PackFile.ReadUpTo(stream, Math.Min(max, left + 1));
            });
            if (bytes.Length > left) throw new InvalidDataException("The zip holds more than 100 MB unpacked.");
            left -= bytes.Length;
            // .NET stops at the size the zip states, so a wrong size cuts the entry short without an error. The
            // checksum tells. It cannot be compared when the reading stopped at our own limit.
            if (bytes.Length < max && PackFile.Crc32(bytes) != entry.Crc32) throw new DamagedEntryException();
            return bytes;
        }

        string text;
        try
        {
            text = Decode(Unpack(entries[research[0]], int.MaxValue));
        }
        catch (DamagedEntryException)
        {
            throw new InvalidDataException("The research file in the zip is damaged.");
        }
        var used = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var pack = ResearchParser.Parse(text, fallbackTitle, file =>
        {
            if (!entries.TryGetValue(folder + file, out var entry)) return null;
            // One byte over the limit is enough to tell that an image is too large.
            var bytes = Unpack(entry, PackFile.MaxImageBytes + 1);
            if (!used.TryAdd(file, bytes) && !used[file].AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"Two images are named \"{file}\" but for upper and lower case.");
            return bytes;
        });
        Require(pack);
        // The zip is closed when this returns.
        pack.ImageSource = file => used.GetValueOrDefault(file);

        return new PreparedPack(pack, () =>
        {
            var target = Store(pack, "", text, (staging, markdown) =>
            {
                Directory.CreateDirectory(staging);
                File.WriteAllText(Path.Combine(staging, PackFile.MarkdownName), markdown);
                foreach (var (file, bytes) in used)
                {
                    var path = Path.Combine(staging, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, bytes);
                }
            });
            pack.ImageSource = FolderImages(target);
            return pack;
        });
    }

    private static void Require(Pack pack)
    {
        if (pack.Questions.Any() || pack.Topics.Any(t => t.Notes.Length > 0)) return;
        if (pack.SkippedQuestions > 0)
            throw new InvalidDataException("No question in the file could be used.\n" + LoadReport.Problems(pack.Warnings));
        throw new InvalidDataException(
                "No research found in the file. It needs \"## Domain\" and \"### Topic\" headings, see docs/FORMAT.md.");
    }

    /// <summary>Whether <see cref="Remove"/> has anything to remove. What came with the app stays.</summary>
    public bool CanRemove(string title) => Imported(title).Any();

    /// <summary>Removes imported research and its images. If one with the same title came with the app, that one is
    /// loaded again.</summary>
    /// <exception cref="IOException">It could not be removed, and is still there.</exception>
    /// <exception cref="UnauthorizedAccessException">It could not be removed, and is still there.</exception>
    public void Remove(string title)
    {
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var entry in Imported(title).ToList()) moved.Add((entry, MoveAside(entry)));
        }
        catch
        {
            foreach (var (from, to) in moved) Directory.Move(to, from);
            throw;
        }
        foreach (var (_, to) in moved) Delete(to);
    }

    private IEnumerable<string> Imported(string title) => Entries(importFolder)
        .Where(e => Read(e, images: false).Title.Equals(title, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gives a pack a name under which it is not loaded, and returns its new path.</summary>
    private string MoveAside(string entry)
    {
        var aside = Path.Combine(importFolder, Outgoing + Guid.NewGuid().ToString("N"));
        // Moves files as well as folders.
        Directory.Move(entry, aside);
        return aside;
    }

    /// <summary>Writes a pack under a temporary name, then puts it in place of any earlier one with the same
    /// title. If anything fails, the earlier one stays.</summary>
    /// <param name="write">Writes the pack to the path it is given, with the research text it is given.</param>
    private string Store(Pack pack, string extension, string text, Action<string, string> write)
    {
        Directory.CreateDirectory(importFolder);
        var staging = Path.Combine(importFolder, Incoming + Guid.NewGuid().ToString("N"));
        var moved = new List<(string From, string To)>();
        try
        {
            var earlier = Imported(pack.Title).ToList();
            var name = FreeName(pack.Title, earlier);
            // A title taken from the file name is read back from the stored name. Written into the file, it stays
            // when the two differ. Last, so that the line numbers in warnings are the same.
            if (name != pack.Title && ResearchParser.Parse(text, name).Title != pack.Title)
                text += $"\n# {pack.Title.ReplaceLineEndings(" ")}\n";
            var target = Path.Combine(importFolder, name + extension);
            write(staging, text);

            foreach (var entry in earlier) moved.Add((entry, MoveAside(entry)));
            Directory.Move(staging, target);
            foreach (var (_, to) in moved) Delete(to);
            return target;
        }
        catch
        {
            foreach (var (from, to) in moved) Directory.Move(to, from);
            Delete(staging);
            throw;
        }
    }

    /// <summary>A file name for a title that no other pack has. A short hash of the title is added when the
    /// name cannot be the title as it is, or is taken.</summary>
    /// <param name="earlier">The packs about to be replaced. Their names are free.</param>
    private string FreeName(string title, List<string> earlier)
    {
        var name = PackFile.FileName(title);
        // Both forms are checked, so that a folder and a file never share a name.
        bool Taken(string candidate) => new[] { candidate, candidate + ".md" }
            .Select(n => Path.Combine(importFolder, n))
            .Any(p => Path.Exists(p) && !earlier.Contains(p, StringComparer.OrdinalIgnoreCase));
        if (name == title && !Taken(name)) return name;

        // Titles that differ only in letter case are the same pack.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title.ToUpperInvariant())))[..8];
        var result = $"{name} {hash}";
        for (var i = 2; Taken(result); i++) result = $"{name} {hash} {i}";
        return result;
    }

    /// <summary>Removes a leftover. Failing to is harmless, since it is never loaded.</summary>
    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The research files and pack folders in a folder.</summary>
    private static IEnumerable<string> Entries(string folder) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, "*.md")
            .Concat(Directory.EnumerateDirectories(folder).Where(d =>
                !Path.GetFileName(d).StartsWith(Incoming) && !Path.GetFileName(d).StartsWith(Outgoing)
                && File.Exists(Path.Combine(d, PackFile.MarkdownName))))
            .Order(StringComparer.OrdinalIgnoreCase);

    private static Pack Read(string entry, bool images = true) =>
        Directory.Exists(entry)
            ? ResearchParser.Parse(File.ReadAllText(Path.Combine(entry, PackFile.MarkdownName)), Path.GetFileName(entry),
                images ? FolderImages(entry) : null)
            : ResearchParser.Parse(File.ReadAllText(entry), Path.GetFileNameWithoutExtension(entry));

    private static Func<string, byte[]?> FolderImages(string folder) => file =>
    {
        try
        {
            var path = Path.Combine(folder, file);
            if (!PackFile.IsSafePath(file) || !File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            return PackFile.ReadUpTo(stream, PackFile.MaxImageBytes + 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    };

    /// <summary>As File.ReadAllText reads: UTF-8 unless a byte order mark says otherwise.</summary>
    private static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
