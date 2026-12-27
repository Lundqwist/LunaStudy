using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Stored names of imported packs and damaged zips. Everything is made in a temporary folder.</summary>
public sealed class ImageFixTests : IDisposable
{
    private const int MB = 1024 * 1024;

    private readonly string sandbox = Directory.CreateTempSubdirectory("lunastudy-names-").FullName;
    private readonly string imports;
    private readonly PackLibrary library;

    public ImageFixTests()
    {
        imports = Path.Combine(sandbox, "imports");
        library = new PackLibrary(Path.Combine(sandbox, "built-in"), imports);
    }

    public void Dispose() => Directory.Delete(sandbox, true);

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Png(string content) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Bytes(content)];

    private static byte[] Zip(params (string Name, byte[] Data)[] files) => Zip(CompressionLevel.Fastest, files);

    private static byte[] Zip(CompressionLevel level, params (string Name, byte[] Data)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in files)
            {
                using var entry = zip.CreateEntry(name, level).Open();
                entry.Write(data);
            }
        return stream.ToArray();
    }

    /// <summary>A research file whose question and notes carry the version, so that packs can be told apart.</summary>
    private static string Text(string? title, string version) =>
        (title is null ? "" : $"# {title}\n\n") +
        $"## Area (100%)\n### Topic\nNotes {version}.\n\n#### Q: Version {version}?\n- [x] Yes\n- [ ] No\n";

    private static byte[] Pack(string? title, string version, string kind) => kind == "md"
        ? Bytes(Text(title, version))
        : Zip(("exam.md", Bytes(Text(title, version).Replace("\n- [x]", "\n![A chart](a.png)\n- [x]"))),
            ("a.png", Png(version)));

    private Dictionary<string, string> Loaded() =>
        library.Load().ToDictionary(p => p.Title, p => p.Questions.Single().Text);

    private int Stored() => Directory.EnumerateFileSystemEntries(imports).Count();

    /// <summary>Imports each title, checks that all are there, then updates each one and checks again.</summary>
    private void AllLiveSideBySide(string[] titles, string kind)
    {
        for (var i = 0; i < titles.Length; i++) library.Import("file", Pack(titles[i], $"first {i}", kind));

        Assert.Equal(titles.Length, Stored());
        var loaded = Loaded();
        for (var i = 0; i < titles.Length; i++) Assert.Equal($"Version first {i}?", loaded[titles[i]]);

        for (var i = 0; i < titles.Length; i++) library.Import("file", Pack(titles[i], $"second {i}", kind));

        Assert.Equal(titles.Length, Stored());
        loaded = Loaded();
        for (var i = 0; i < titles.Length; i++) Assert.Equal($"Version second {i}?", loaded[titles[i]]);
    }

    // ---- Titles that clean to the same name ----

    [Theory]
    [InlineData("md", false)]
    [InlineData("md", true)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public void Titles_with_the_same_cleaned_name_live_side_by_side(string kind, bool reversed)
    {
        string[] titles = ["AB", "A/B", "A?B", "A:B", "AB.", "AB.md"];
        if (reversed) Array.Reverse(titles);

        AllLiveSideBySide(titles, kind);
    }

    [Theory]
    [InlineData("md", false)]
    [InlineData("zip", true)]
    public void Very_long_titles_that_differ_only_at_the_end_live_side_by_side(string kind, bool reversed)
    {
        var start = new string('x', 5000);
        // The last pair has a two-part character across the 80 character limit.
        var emoji = new string('y', 79) + "\U0001F319";
        string[] titles = [start + "1", start + "2", start[..80], emoji + "1", emoji + "2"];
        if (reversed) Array.Reverse(titles);

        AllLiveSideBySide(titles, kind);

        Assert.All(Directory.EnumerateFileSystemEntries(imports), e => Assert.True(Path.GetFileName(e).Length <= 100));
    }

    [Theory]
    [InlineData("md")]
    [InlineData("zip")]
    public void Windows_device_names_as_titles_are_stored_and_loaded(string kind)
    {
        AllLiveSideBySide(["CON", "_CON", "CON.backup", "NUL", "LPT1", "COM¹", "aux .x"], kind);

        Assert.All(Directory.EnumerateFileSystemEntries(imports), e => Assert.DoesNotMatch(
            @"^(?i)(CON|PRN|AUX|NUL|COM[\d¹²³]|LPT[\d¹²³]) *(\.|$)", Path.GetFileName(e)));
    }

    [Fact]
    public void A_title_equal_to_another_packs_stored_name_does_not_remove_it()
    {
        library.Import("a", Pack("A/B", "slash", "md"));
        var storedName = Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(imports).Single());

        library.Import("b", Pack(storedName, "literal", "md"));

        Assert.Equal("Version slash?", Loaded()["A/B"]);
        Assert.Equal("Version literal?", Loaded()[storedName]);
    }

    // ---- Packs stored by earlier builds ----

    /// <summary>Writes a pack the way an earlier build did: under the title with the forbidden characters removed.</summary>
    private void StoreAsBefore(string name, string text, string kind)
    {
        Directory.CreateDirectory(imports);
        if (kind == "md")
        {
            File.WriteAllText(Path.Combine(imports, name + ".md"), text);
            return;
        }
        Directory.CreateDirectory(Path.Combine(imports, name));
        File.WriteAllText(Path.Combine(imports, name, "pack.md"), text);
    }

    [Theory]
    [InlineData("A/B", "AB", "md")]
    [InlineData("A/B", "AB", "zip")]
    [InlineData("What now?", "What now", "md")]
    [InlineData("LONG", "LONG", "md")]
    public void A_pack_saved_under_the_old_plain_name_loads_and_is_replaced(string title, string name, string kind)
    {
        if (title == "LONG") title = name = new string('z', 150);
        StoreAsBefore(name, Text(title, "old"), kind);
        Assert.Equal("Version old?", Loaded()[title]);

        library.Import("file", Pack(title, "new", "md"));

        Assert.Equal("Version new?", Assert.Single(Loaded()).Value);
        Assert.Equal(1, Stored());
    }

    [Fact]
    public void An_old_pack_is_not_removed_by_a_title_that_matches_only_its_file_name()
    {
        StoreAsBefore("AB", Text("A/B", "old"), "md");

        library.Import("file", Pack("AB", "new", "md"));

        Assert.Equal("Version old?", Loaded()["A/B"]);
        Assert.Equal("Version new?", Loaded()["AB"]);
    }

    [Fact]
    public void An_old_pack_without_a_title_is_replaced_by_the_same_file_name()
    {
        StoreAsBefore("My notes", Text(null, "old"), "md");
        Assert.Equal("Version old?", Loaded()["My notes"]);

        library.Import("My notes.md", Pack(null, "new", "md"));

        Assert.Equal("Version new?", Assert.Single(Loaded()).Value);
        Assert.Equal(1, Stored());
    }

    // ---- Packs without a title ----

    public static TheoryData<string, string> OddNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in new[]
                 {
                     "What? Why: <a> | b *", "A/B", "Notes [v2] #1", "CON", ".hidden", "Ends with dots...",
                     new string('n', 81), new string('n', 3000),
                 })
            foreach (var kind in new[] { "md", "zip" })
                data.Add(name, kind);
        return data;
    }

    [Theory]
    [MemberData(nameof(OddNames))]
    public void A_pack_without_a_title_keeps_its_name_after_a_reload(string name, string kind)
    {
        var imported = library.Import(name, Pack(null, "first", kind));

        Assert.Equal(name, imported.Title);
        Assert.Equal(name, Assert.Single(library.Load()).Title);
        Assert.Empty(library.Load().Single().Warnings);

        library.Import(name, Pack(null, "second", kind));

        Assert.Equal("Version second?", Assert.Single(Loaded()).Value);
        Assert.Equal(1, Stored());
    }

    /// <summary>Windows allows a space first in a file name and before ".md".</summary>
    private Pack ImportFile(string file, string version)
    {
        var path = Path.Combine(sandbox, file);
        File.WriteAllText(path, Text(null, version));
        return library.Import(path);
    }

    /// <summary>The app selects the imported pack by the title it is given.</summary>
    [Theory]
    [InlineData("Notes .md")]
    [InlineData(" Notes.md")]
    public void A_file_with_a_space_in_its_name_has_the_same_title_after_a_reload(string file)
    {
        var imported = ImportFile(file, "first");

        Assert.Equal(imported.Title, Assert.Single(library.Load()).Title);
    }

    [Theory]
    [InlineData("Notes .md")]
    [InlineData(" Notes.md")]
    public void A_file_with_a_space_in_its_name_can_be_updated(string file)
    {
        ImportFile(file, "first");

        ImportFile(file, "second");

        Assert.Equal("Version second?", Assert.Single(Loaded()).Value);
        Assert.Equal(1, Stored());
    }

    // ---- Damaged files in a zip ----

    /// <summary>Changes the checksum an entry states. It still unpacks.</summary>
    private static byte[] WrongChecksum(byte[] zip, string name)
    {
        var wanted = Bytes(name);
        var changed = 0;
        for (var i = 0; i + 46 + wanted.Length <= zip.Length; i++)
        {
            if (zip[i] != 'P' || zip[i + 1] != 'K') continue;
            if (zip[i + 2] == 3 && zip[i + 3] == 4 && zip.AsSpan(i + 30, wanted.Length).SequenceEqual(wanted))
            {
                zip[i + 14] ^= 0xFF;
                changed++;
            }
            if (zip[i + 2] == 1 && zip[i + 3] == 2 && zip.AsSpan(i + 46, wanted.Length).SequenceEqual(wanted))
            {
                zip[i + 16] ^= 0xFF;
                changed++;
            }
        }
        Assert.Equal(2, changed);
        return zip;
    }

    private static string Pictured => "# Exam\n\n## Area (100%)\n### Topic\nNotes.\n![In notes](a.png)\n\n" +
        "#### Q: With picture?\n![A chart](a.png)\n- [x] Yes\n- [ ] No\n\n#### Q: Plain?\n- [x] Yes\n- [ ] No\n";

    [Theory]
    [InlineData(20)]
    [InlineData(10 * MB)]
    public void An_image_with_a_wrong_checksum_is_reported_as_damaged(int size)
    {
        var picture = Png("picture");
        Array.Resize(ref picture, size);
        var zip = WrongChecksum(Zip(("exam.md", Bytes(Pictured)), ("a.png", picture)), "a.png");

        var pack = library.Import("Exam", zip);

        Assert.Equal(2, pack.Warnings.Count);
        Assert.All(pack.Warnings, w => Assert.Contains("\"a.png\" is damaged", w));
        Assert.StartsWith("Line 6: ", pack.Warnings[0]);
        Assert.StartsWith("Line 9: ", pack.Warnings[1]);
        Assert.Equal(["Plain?"], pack.Questions.Select(q => q.Text));
        Assert.Equal(1, pack.SkippedQuestions);
        Assert.Equal(0, library.Load().Single().ImageCount);
    }

    [Fact]
    public void An_image_with_a_changed_byte_is_reported_as_damaged()
    {
        var zip = Zip(CompressionLevel.NoCompression, ("exam.md", Bytes(Pictured)), ("a.png", Png("UNCHANGED")));
        zip[zip.AsSpan().IndexOf("UNCHANGED"u8)] = (byte)'X';

        var pack = library.Import("Exam", zip);

        Assert.All(pack.Warnings, w => Assert.Contains("is damaged", w));
        Assert.Equal(1, pack.SkippedQuestions);
    }

    [Fact]
    public void A_damaged_image_that_nothing_shows_is_ignored()
    {
        var zip = WrongChecksum(
            Zip(("exam.md", Bytes(Pictured)), ("a.png", Png("a")), ("unused.png", Png("b"))), "unused.png");

        var pack = library.Import("Exam", zip);

        Assert.Empty(pack.Warnings);
        Assert.Equal(2, pack.Questions.Count());
    }

    [Theory]
    [InlineData("md", "checksum")]
    [InlineData("zip", "checksum")]
    [InlineData("md", "changed byte")]
    [InlineData("zip", "changed byte")]
    public void A_damaged_research_file_in_a_zip_fails_and_keeps_the_earlier_pack(string earlier, string damage)
    {
        library.Import("Exam", Pack("Exam", "old", earlier));
        var files = Directory.EnumerateFiles(imports, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        var zip = Zip(CompressionLevel.NoCompression, ("exam.md", Bytes(Text("Exam", "new"))));
        if (damage == "checksum") WrongChecksum(zip, "exam.md");
        else zip[zip.AsSpan().IndexOf("Notes new"u8)] = (byte)'M';

        var error = Assert.Throws<InvalidDataException>(() => library.Import("Exam", zip));

        Assert.Equal("The research file in the zip is damaged.", error.Message);
        Assert.Equal(files, Directory.EnumerateFiles(imports, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
        Assert.Equal("Version old?", Loaded()["Exam"]);
    }

    // ---- Ids ----

    [Fact]
    public void Importing_AZ900_keeps_every_question_id()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "research")))
            folder = folder.Parent;

        var imported = library.Import(Path.Combine(folder!.FullName, "research", "AZ-900.md"));
        var loaded = Assert.Single(library.Load());

        foreach (var pack in new[] { imported, loaded })
            Assert.Equal("BA7F560991484F73A59A5375FD4C778F5DEF02293F1C65C5D91A5D3D6211F359",
                Convert.ToHexString(SHA256.HashData(Bytes(string.Join(',',
                    pack.Questions.Select(q => q.Id).Order(StringComparer.Ordinal))))));
    }

    // ---- Zips that cannot be read ----

    private const string Unreadable = "The zip file is damaged or is not a zip file.";

    private static byte[] Junk(int length)
    {
        var junk = new byte[length];
        new Random(1).NextBytes(junk);
        return junk;
    }

    private Dictionary<string, string> Files() => Directory.EnumerateFiles(imports, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    /// <summary>Imports over an earlier pack. It must fail with the message and leave that pack as it was.</summary>
    private void FailsAndKeepsTheEarlierPack(string message, byte[] data, string name = "Exam.zip")
    {
        library.Import("Exam", Pack("Exam", "old", "zip"));
        var before = Files();

        var error = Assert.Throws<InvalidDataException>(() => library.Import(name, data));

        Assert.Equal(message, error.Message);
        Assert.Equal(before, Files());
        Assert.Equal(1, Stored());
        Assert.Equal("Version old?", Loaded()["Exam"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(100_000)]
    public void A_zip_start_followed_by_random_bytes_is_unreadable(int length) =>
        FailsAndKeepsTheEarlierPack(Unreadable, [.. "PK\u0003\u0004"u8, .. Junk(length)]);

    [Theory]
    [InlineData("only the start")]
    [InlineData("half")]
    [InlineData("without the end record")]
    [InlineData("one byte short")]
    public void A_truncated_zip_is_unreadable(string cut)
    {
        var zip = Pack("Exam", "new", "zip");
        var length = cut switch
        {
            "only the start" => 4,
            "half" => zip.Length / 2,
            "without the end record" => zip.Length - 22,
            _ => zip.Length - 1,
        };

        FailsAndKeepsTheEarlierPack(Unreadable, zip[..length]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(18)]
    [InlineData(5000)]
    public void An_end_record_followed_by_junk_is_unreadable(int length)
    {
        var junk = new byte[length];
        Array.Fill(junk, (byte)0xAB);

        FailsAndKeepsTheEarlierPack(Unreadable, [.. "PK\u0005\u0006"u8, .. junk]);
    }

    /// <summary>Overwrites the compressed bytes of an entry with ones that cannot be unpacked.</summary>
    private static byte[] CorruptStream(byte[] zip, string name)
    {
        var wanted = Bytes(name);
        for (var i = 0; i + 30 + wanted.Length <= zip.Length; i++)
        {
            if (!zip.AsSpan(i).StartsWith("PK\u0003\u0004"u8) || !zip.AsSpan(i + 30, wanted.Length).SequenceEqual(wanted))
                continue;
            Assert.Equal(8, BitConverter.ToUInt16(zip, i + 8)); // Deflate.
            var size = BitConverter.ToInt32(zip, i + 18);
            Assert.True(size > 0);
            zip.AsSpan(i + 30 + BitConverter.ToUInt16(zip, i + 26) + BitConverter.ToUInt16(zip, i + 28), size).Fill(0xFF);
            return zip;
        }
        throw new InvalidOperationException($"No entry named {name}.");
    }

    [Theory]
    [InlineData("exam.md")]
    [InlineData("a.png")]
    public void A_corrupt_compressed_stream_is_unreadable(string entry)
    {
        var zip = Zip(CompressionLevel.Optimal, ("exam.md", Bytes(Pictured)), ("a.png", Png(new string('a', 2000))));

        FailsAndKeepsTheEarlierPack(Unreadable, CorruptStream(zip, entry));
    }

    [Theory]
    [InlineData("random", "x.zip")]
    [InlineData("random", "Exam.ZIP")]
    [InlineData("empty", "x.zip")]
    [InlineData("text", "Exam.zip")]
    [InlineData("web page", "x.zip")]
    public void Junk_named_as_a_zip_is_unreadable(string kind, string name) =>
        FailsAndKeepsTheEarlierPack(Unreadable, kind switch
        {
            "random" => Junk(5000),
            "empty" => [],
            "text" => Bytes("Just a shopping list."),
            _ => Bytes("<html><body>Not found</body></html>"),
        }, name);

    // ---- The app's own messages about a zip ----

    private const string OneResearchFile = "A zip needs exactly one .md file, at the top or in one folder.";

    [Fact]
    public void A_zip_without_a_research_file_says_so() =>
        FailsAndKeepsTheEarlierPack(OneResearchFile, Zip(("a.png", Png("a"))));

    [Fact]
    public void An_empty_zip_says_it_has_no_research_file()
    {
        byte[] empty = Zip();

        FailsAndKeepsTheEarlierPack(OneResearchFile, empty);
    }

    [Fact]
    public void A_zip_with_two_research_files_says_so() =>
        FailsAndKeepsTheEarlierPack(OneResearchFile,
            Zip(("exam.md", Bytes(Text("Exam", "new"))), ("other.md", Bytes(Text("Exam", "other")))));

    [Fact]
    public void A_zip_over_100_MB_unpacked_says_so() =>
        FailsAndKeepsTheEarlierPack("The zip holds more than 100 MB unpacked.",
            Zip(("exam.md", new byte[100 * MB + 1])));

    [Fact]
    public void A_wrong_research_checksum_in_a_file_named_zip_keeps_its_message() =>
        FailsAndKeepsTheEarlierPack("The research file in the zip is damaged.",
            WrongChecksum(Zip(("exam.md", Bytes(Text("Exam", "new")))), "exam.md"));

    [Theory]
    [InlineData("Exam", "Exam")]
    [InlineData(null, "x")]
    public void Research_text_named_as_a_zip_is_imported(string? title, string expected)
    {
        var pack = library.Import("x.zip", Bytes(Text(title, "plain")));

        Assert.Equal(expected, pack.Title);
        Assert.Equal("Version plain?", Loaded()[expected]);
    }
}
