using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Research files with images. Everything is made in code, in a temporary folder.</summary>
public sealed class ImageFormatTests : IDisposable
{
    private const int MB = 1024 * 1024;

    private readonly string sandbox = Directory.CreateTempSubdirectory("lunastudy-images-").FullName;
    private readonly string imports;
    private readonly PackLibrary library;

    public ImageFormatTests()
    {
        // Nested, so that a path with ".." still lands inside the sandbox, where it is seen.
        imports = Path.Combine(sandbox, "a", "b", "imports");
        library = new PackLibrary(Path.Combine(sandbox, "built-in"), imports);
    }

    public void Dispose() => Directory.Delete(sandbox, true);

    // ---- Making files ----

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Png(string content, int length = 0)
    {
        byte[] data = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Bytes(content)];
        if (length > data.Length) Array.Resize(ref data, length);
        return data;
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in files)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                entry.Write(data);
            }
        return stream.ToArray();
    }

    /// <summary>A research file with one question per group of image lines, and one without images.</summary>
    private static string Research(string title, params string[] imageLines)
    {
        var text = new StringBuilder($"# {title}\n\n## Area (100%)\n### Topic\nSome notes.\n\n");
        for (var i = 0; i < imageLines.Length; i++)
            text.Append($"#### Q: Picture question {i}?\n{imageLines[i]}\n- [x] Yes\n- [ ] No\n\n");
        text.Append("#### Q: Plain question?\n- [x] Yes\n- [ ] No\n");
        return text.ToString();
    }

    private static byte[] GoodZip(string title, string content) =>
        Zip(("exam.md", Bytes(Research(title, "![A chart](img/a.png)"))), ("img/a.png", Png(content)));

    /// <summary>Changes the start of an entry's compressed bytes into a block type that does not exist.</summary>
    private static byte[] Corrupt(byte[] zip, string name)
    {
        var at = Headers(zip, name).Local;
        var start = at + 30 + BitConverter.ToUInt16(zip, at + 26) + BitConverter.ToUInt16(zip, at + 28);
        zip[start] = 0xFF;
        return zip;
    }

    /// <summary>Makes the zip say that an entry is smaller than it is.</summary>
    private static byte[] DeclareSize(byte[] zip, string name, int size)
    {
        var (local, central) = Headers(zip, name);
        BitConverter.GetBytes(size).CopyTo(zip, local + 22);
        BitConverter.GetBytes(size).CopyTo(zip, central + 24);
        return zip;
    }

    private static (int Local, int Central) Headers(byte[] zip, string name)
    {
        var wanted = Bytes(name);
        int Find(byte third, byte fourth, int nameAt)
        {
            for (var i = 0; i + nameAt + wanted.Length <= zip.Length; i++)
                if (zip[i] == 'P' && zip[i + 1] == 'K' && zip[i + 2] == third && zip[i + 3] == fourth
                    && zip.AsSpan(i + nameAt, wanted.Length).SequenceEqual(wanted))
                    return i;
            throw new InvalidOperationException($"No entry {name} in the test zip.");
        }
        return (Find(3, 4, 30), Find(1, 2, 46));
    }

    /// <summary>Every file and folder under a folder, with a hash of each file.</summary>
    private static List<string> Snapshot(string folder) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(folder, p) +
                (File.Exists(p) ? " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "/"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static List<string> Summary(Pack pack) =>
        [pack.Title, .. pack.Questions.Select(q => q.Id + " " + q.Text + " " + string.Join(";", q.Images)),
         .. pack.Topics.SelectMany(t => t.Images).Select(i => i.ToString()), .. pack.Warnings];

    private static byte[] Read(Pack pack, PackImage image)
    {
        var data = pack.ReadImage(image);
        Assert.NotNull(data);
        return data.Bytes;
    }

    /// <summary>The errors the app shows as a message. Anything else would end it.</summary>
    private static void AssertRefused(Action import)
    {
        var error = Record.Exception(import);
        Assert.NotNull(error);
        Assert.True(error is IOException or UnauthorizedAccessException or InvalidDataException,
            $"The app does not catch {error.GetType().Name}: {error.Message}");
    }

    // ---- Question ids ----

    private static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "research")))
            folder = folder.Parent;
        return folder!.FullName;
    }

    private static string HashOfIds(IEnumerable<Question> questions) => Convert.ToHexString(SHA256.HashData(
        Bytes(string.Join(',', questions.Select(q => q.Id).Order(StringComparer.Ordinal)))));

    /// <summary>The expected values were printed by the code on main, before images existed.</summary>
    [Fact]
    public void Every_AZ900_question_keeps_the_id_it_had_before_images()
    {
        var pack = ResearchParser.Parse(File.ReadAllText(Path.Combine(Repository(), "research", "AZ-900.md")));
        var written = pack.Questions.ToList();
        var bank = QuestionBank.Build(pack, new Random(1));

        Assert.Empty(pack.Warnings);
        Assert.Equal(83, written.Count);
        Assert.Equal("BA7F560991484F73A59A5375FD4C778F5DEF02293F1C65C5D91A5D3D6211F359", HashOfIds(written));
        Assert.Equal(185, bank.Count);
        Assert.Equal("DAFE4889662D5DC32D91C774561425F316BF22CB622507095ED407D82F7FB20C", HashOfIds(bank));
        Assert.Equal("0D49FCBF75856CEA", written[0].Id);
        Assert.Equal("3C2643A6F079B38D", written[40].Id);
    }

    [Fact]
    public void The_same_text_with_another_graph_is_another_question()
    {
        var pack = ResearchParser.Parse(
            "## A\n### T\n#### Q: Highest month?\n![g](one.png)\n- [x] May\n- [ ] June\n" +
            "#### Q: Highest month?\n![g](two.png)\n- [x] May\n- [ ] June\n" +
            "#### Q: Highest month?\n- [x] May\n- [ ] June\n",
            images: file => Png(file));

        Assert.Equal(3, pack.Questions.Select(q => q.Id).Distinct().Count());
    }

    [Fact]
    public void Renaming_an_image_or_changing_its_description_keeps_the_id()
    {
        string Id(string line) => ResearchParser.Parse(
            $"## A\n### T\n#### Q: Highest month?\n{line}\n- [x] May\n- [ ] June\n",
            images: _ => Png("same")).Questions.Single().Id;

        Assert.Equal(Id("![Sales](old.png)"), Id("![Sales per month](images/new name.png)"));
    }

    [Fact]
    public void The_order_of_several_images_does_not_change_the_id()
    {
        string Id(string lines) => ResearchParser.Parse(
            $"## A\n### T\n#### Q: Compare?\n{lines}\n- [x] A\n- [ ] B\n",
            images: file => Png(file)).Questions.Single().Id;

        Assert.Equal(Id("![](a.png)\n![](b.png)"), Id("![](b.png)\n![](a.png)"));
    }

    // ---- Round trip ----

    [Fact]
    public void A_zip_round_trip_keeps_images_in_questions_and_notes()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["images/sales.png"] = Png("sales"),
            ["images/photo.jpg"] = [0xFF, 0xD8, 0xFF, 1, 2],
            ["anim.gif"] = Bytes("GIF89a..."),
            ["deep/er/pic.webp"] = Bytes("RIFF....WEBPdata"),
            ["drawing.svg"] = Bytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"),
        };
        var research = "# Images\n\n## Area (100%)\n### Topic\nSome notes.\n![Map in notes](drawing.svg)\nMore notes.\n\n" +
            "#### Q: Which?\n![Sales](images/sales.png)\n![Photo](images/photo.jpg)\n- [x] A\n- [ ] B\n" +
            "#### Q: And this?\n![Anim](anim.gif)\n![Web](deep/er/pic.webp)\n- [x] A\n- [ ] B\n";
        var original = ResearchParser.Parse(research, images: f => files.GetValueOrDefault(f));
        Assert.Empty(original.Warnings);

        var (extension, data) = PackFile.Write(original);
        Assert.Equal(".zip", extension);
        var imported = library.Import("Images" + extension, data);
        var loaded = Assert.Single(library.Load());

        foreach (var pack in new[] { imported, loaded })
        {
            Assert.Equal(Summary(original), Summary(pack));
            Assert.Equal(5, pack.ImageCount);
            Assert.Equal(0, pack.SkippedQuestions);
            Assert.Contains("![Map in notes](drawing.svg)", pack.Topics.Single().Notes.ToString());
            Assert.All(pack.AllImages, i => Assert.Equal(files[i.File], Read(pack, i)));
        }
        Assert.Equal(["image/gif", "image/jpeg", "image/png", "image/svg+xml", "image/webp"],
            loaded.AllImages.Select(i => loaded.ReadImage(i)!.MediaType).Order(StringComparer.Ordinal));
        // Writing the loaded pack gives a zip that imports the same again.
        Assert.Equal(Summary(original), Summary(library.Import("again", PackFile.Write(loaded).Data)));
    }

    [Theory]
    [InlineData("images/sales chart (final).png")]
    [InlineData("my pictures (1)/a (2).png")]
    [InlineData("diagram åäö #1.png")]
    public void Paths_with_spaces_parentheses_and_other_letters_work(string path)
    {
        var zip = Zip(("exam.md", Bytes(Research("Paths", $"![x]({path})"))), (path, Png("p")));

        var pack = library.Import("Paths", zip);
        var written = library.Import("Paths", PackFile.Write(pack).Data);

        foreach (var p in new[] { pack, written, library.Load().Single() })
        {
            Assert.Empty(p.Warnings);
            var image = Assert.Single(p.AllImages);
            Assert.Equal(path, image.File);
            Assert.Equal(Png("p"), Read(p, image));
        }
    }

    [Theory]
    [InlineData("Values [1] and [2]")]
    [InlineData(@"A back\slash")]
    [InlineData(@"Ends with a backslash \")]
    [InlineData("Tricky ](other.png) inside")]
    [InlineData(@"\] already escaped [\\]")]
    [InlineData("")]
    public void Descriptions_with_brackets_and_backslashes_round_trip(string description)
    {
        var bytes = Png("d");
        var question = new Question
        {
            Domain = "Area", Topic = "Topic", Text = "Which?",
            Options = [new Option("A", true), new Option("B", false)],
            Images = [new PackImage("a.png", description, Convert.ToHexString(SHA256.HashData(bytes)))],
        };
        var pack = new Pack { Title = "D", ImageSource = _ => bytes };
        var domain = new Domain { Name = "Area" };
        var topic = new Topic { Name = "Topic" };
        topic.Questions.Add(question);
        domain.Topics.Add(topic);
        pack.Domains.Add(domain);

        var back = library.Import("D", PackFile.Write(pack).Data);

        Assert.Empty(back.Warnings);
        Assert.Equal(description, Assert.Single(back.Questions.Single().Images).Description);
        Assert.Equal(question.Id, back.Questions.Single().Id);
    }

    [Fact]
    public void A_pack_without_images_is_written_as_md()
    {
        var (extension, data) = PackFile.Write(ResearchParser.Parse(Research("Plain")));

        Assert.Equal(".md", extension);
        Assert.StartsWith("# Plain", Encoding.UTF8.GetString(data));
    }

    // ---- Missing and broken images ----

    public static TheoryData<string, string> Broken() => new()
    {
        { "missing.png", "was not found" },
        { "wrong.png", "does not hold" },
        { "empty.png", "does not hold" },
        { "big.png", "larger than 10 MB" },
        { "notes.txt", "is not a png" },
        { "http://example.org/a.png", "is an address" },
        { "HTTPS://example.org/a.png", "is an address" },
        { "//example.org/a.png", "is an address" },
        { "data:image/png;base64," + new string('A', 5000), "is an address" },
        { "<>", "" },
        { "", "" },
    };

    /// <summary>An extreme or wrong image line gives a warning with line and name, and only its question is lost.</summary>
    [Theory]
    [MemberData(nameof(Broken))]
    public void A_broken_image_gives_a_warning_and_skips_the_question(string path, string warning)
    {
        var zip = Zip(("exam.md", Bytes(Research("Broken", $"![x]({path})"))),
            ("wrong.png", Bytes("<html>not a picture</html>")), ("empty.png", []),
            ("big.png", Png("big", 10 * MB + 1)), ("notes.txt", Bytes("text")));

        var pack = library.Import("Broken", zip);

        var found = Assert.Single(pack.Warnings);
        Assert.StartsWith("Line 8: ", found);
        Assert.Contains(warning, found);
        Assert.True(found.Length < 250, "The warning is too long to read");
        Assert.Equal(1, pack.SkippedQuestions);
        Assert.Equal(["Plain question?"], pack.Questions.Select(q => q.Text));
        Assert.Equal(0, pack.ImageCount);
        Assert.Equal(Summary(pack), Summary(library.Load().Single()));
    }

    [Fact]
    public void An_image_of_exactly_10_MB_is_used()
    {
        var zip = Zip(("exam.md", Bytes(Research("Big", "![x](a.png)"))), ("a.png", Png("big", 10 * MB)));

        var pack = library.Import("Big", zip);

        Assert.Empty(pack.Warnings);
        Assert.Equal(10 * MB, Read(pack, pack.AllImages.Single()).Length);
    }

    [Fact]
    public void Broken_images_in_notes_keep_the_notes_text()
    {
        var research = "# N\n## A\n### T\nBefore.\n![x](gone.png)\n![y](https://example.org/y.png)\nAfter.\n";

        var pack = library.Import("N", Zip(("n.md", Bytes(research))));

        Assert.Equal(2, pack.Warnings.Count);
        Assert.StartsWith("Line 5: ", pack.Warnings[0]);
        Assert.Contains("gone.png", pack.Warnings[0]);
        Assert.StartsWith("Line 6: ", pack.Warnings[1]);
        Assert.Equal(["Before.", "![x](gone.png)", "![y](https://example.org/y.png)", "After."],
            pack.Topics.Single().Notes.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        Assert.Empty(pack.Topics.Single().Images);
    }

    [Fact]
    public void A_plain_md_with_image_lines_warns_and_skips()
    {
        var pack = library.Import("Plain", Bytes(Research("Plain", "![x](images/a.png)")));

        Assert.Contains("was not found", Assert.Single(pack.Warnings));
        Assert.Equal(1, pack.SkippedQuestions);
        Assert.Single(pack.Questions);
    }

    // ---- SVG ----

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>")]
    [InlineData("\uFEFF<?xml version=\"1.0\"?>\r\n<svg/>")]
    [InlineData("<!-- Made by a drawing program -->\n<!-- second -->\n<svg>")]
    [InlineData("<?xml version=\"1.0\"?>\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\">\n<svg></svg>")]
    [InlineData("<?xml version=\"1.0\"?>\n<!-- c -->\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.0//EN\" \"x.dtd\" [\n <!ENTITY ns \"http://ns.adobe.com/\">\n <!ENTITY b \">\">\n]>\n<svg x=\"1\"></svg>")]
    public void Svg_with_a_declaration_comments_or_doctype_is_an_image(string svg)
    {
        var pack = library.Import("Svg",
            Zip(("s.md", Bytes(Research("Svg", "![x](a.svg)"))), ("a.svg", Bytes(svg))));

        Assert.Empty(pack.Warnings);
        Assert.Equal("image/svg+xml", pack.ReadImage(pack.AllImages.Single())?.MediaType);
    }

    [Theory]
    [InlineData("<html><svg></svg></html>")]
    [InlineData("<!-- <svg> --><html></html>")]
    [InlineData("<?xml version=\"1.0\"?>")]
    [InlineData("<!-- never closed <svg>")]
    [InlineData("<svgfoo></svgfoo>")]
    [InlineData("<svg")]
    public void Text_that_is_not_svg_is_not_an_image(string content)
    {
        var pack = library.Import("Svg",
            Zip(("s.md", Bytes(Research("Svg", "![x](a.svg)"))), ("a.svg", Bytes(content))));

        Assert.Contains("does not hold", Assert.Single(pack.Warnings));
        Assert.Equal(1, pack.SkippedQuestions);
    }

    // ---- What a zip may hold ----

    [Theory]
    [InlineData("")]
    [InlineData("My exam (v2)/")]
    public void The_research_file_may_be_at_the_top_or_in_one_folder(string folder)
    {
        var zip = Zip((folder + "exam.md", Bytes(Research("Folder", "![x](img/a.png)"))), (folder + "img/a.png", Png("a")),
            ("__MACOSX/exam.md", Bytes("junk")), ("._exam.md", Bytes("junk")), ("unused.exe", Bytes("junk")));

        var pack = library.Import("Folder", zip);

        Assert.Empty(pack.Warnings);
        Assert.Equal(1, pack.ImageCount);
        // Only the research file and the images it uses are unpacked.
        Assert.Equal(["img", Path.Combine("img", "a.png"), "pack.md"], Directory
            .EnumerateFileSystemEntries(Path.Combine(imports, "Folder"), "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(Path.Combine(imports, "Folder"), p)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Backslashes_in_entry_names_are_read_as_folders()
    {
        var zip = Zip((@"top\exam.md", Bytes(Research("Slash", "![x](img/a.png)"))), (@"top\img\a.png", Png("a")));

        var pack = library.Import("Slash", zip);

        Assert.Empty(pack.Warnings);
        Assert.Equal(Png("a"), Read(library.Load().Single(), pack.AllImages.Single()));
    }

    public static TheoryData<string> NotAZipOfResearch() => new()
    {
        "no md", "empty zip", "md two folders down", "two md", "not a zip", "nothing", "md without research",
        "md outside with ..",
    };

    [Theory]
    [MemberData(nameof(NotAZipOfResearch))]
    public void A_file_without_exactly_one_research_file_is_refused(string kind)
    {
        var research = Bytes(Research("X"));
        var data = kind switch
        {
            "no md" => Zip(("a.png", Png("a"))),
            "empty zip" => Zip(),
            "md two folders down" => Zip(("a/b/exam.md", research)),
            "two md" => Zip(("exam.md", research), ("other.md", research)),
            "not a zip" => Png("random picture"),
            "nothing" => [],
            "md without research" => Zip(("readme.md", Bytes("Hello."))),
            _ => Zip(("../exam.md", research)),
        };

        AssertRefused(() => library.Import("X", data));
        Assert.DoesNotContain(Snapshot(sandbox), s => !s.EndsWith('/'));
    }

    public static TheoryData<string> Outside() => new()
    {
        "../evil.png", "../../evil.png", "img/../../evil.png", @"..\evil.png", "/evil.png", "ABSOLUTE", "DRIVE",
        @"\\server\share\evil.png", "img/.. /evil.png", "a.png:stream.png", "CON.png",
    };

    [Theory]
    [MemberData(nameof(Outside))]
    public void No_path_in_a_zip_writes_outside_the_pack_folder(string path)
    {
        var target = Path.Combine(sandbox, "evil.png");
        if (path == "ABSOLUTE") path = target.Replace('\\', '/');
        if (path == "DRIVE") path = target;
        var zip = Zip(("exam.md", Bytes(Research("Safe", $"![x]({path})"))), (path, Png("evil")),
            ("../evil.md", Bytes("junk")), ("../../escaped.png", Png("evil")), (target, Png("evil")));

        var pack = library.Import("Safe", zip);

        Assert.Single(pack.Warnings);
        Assert.Equal(1, pack.SkippedQuestions);
        Assert.False(File.Exists(target));
        Assert.Equal(["a/", @"a\b/", @"a\b\imports/", @"a\b\imports\Safe/", @"a\b\imports\Safe\pack.md"],
            Snapshot(sandbox).Select(s => s.Split(' ')[0].Replace('/', '\\').TrimEnd('\\') + (s.EndsWith('/') ? "/" : "")));
    }

    [Theory]
    [InlineData("../../Escape")]
    [InlineData(@"..\..\Escape")]
    [InlineData(@"C:\Windows\Escape")]
    [InlineData("..")]
    [InlineData("???")]
    [InlineData(".new-hidden")]
    public void A_title_cannot_place_a_pack_outside_the_import_folder(string title)
    {
        library.Import("t", GoodZip(title, "x"));

        Assert.DoesNotContain(Snapshot(sandbox), s => !s.StartsWith(@"a\b\imports\") && !s.EndsWith('/'));
        Assert.Equal(title, Assert.Single(library.Load()).Title);
    }

    [Fact]
    public void An_extremely_long_title_imports_or_is_refused_cleanly()
    {
        library.Import("Exam", GoodZip("Exam", "old"));
        var title = new string('x', 5000);

        var error = Record.Exception(() => library.Import("long", GoodZip(title, "new")));

        if (error is not null) AssertRefused(() => library.Import("long", GoodZip(title, "new")));
        Assert.Contains(library.Load(), p => p.Title == "Exam");
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(imports), e => Path.GetFileName(e).StartsWith('.'));
    }

    // ---- Sizes ----

    private static byte[] ManyBigImages(int count, bool lie)
    {
        var lines = string.Join("\n", Enumerable.Range(0, count).Select(i => $"![x]({i}.png)"));
        var zip = Zip([("exam.md", Bytes(Research("Exam", lines))),
            .. Enumerable.Range(0, count).Select(i => ($"{i}.png", Png($"{i}", 10 * MB)))]);
        if (lie)
            for (var i = 0; i < count; i++) DeclareSize(zip, $"{i}.png", 100);
        return zip;
    }

    [Fact]
    public void More_than_100_MB_unpacked_is_refused()
    {
        AssertRefused(() => library.Import("Exam", ManyBigImages(11, lie: false)));
        Assert.Empty(library.Load());
    }

    [Fact]
    public void A_zip_that_states_small_sizes_cannot_pass_the_100_MB_limit()
    {
        var error = Record.Exception(() => library.Import("Exam", ManyBigImages(11, lie: true)));

        if (error is not null) Assert.True(error is IOException or InvalidDataException, error.ToString());
        var stored = Directory.Exists(imports)
            ? new DirectoryInfo(imports).EnumerateFiles("*", SearchOption.AllDirectories).ToList()
            : [];
        Assert.All(stored, f => Assert.True(f.Length <= 10 * MB, $"{f.Name} is {f.Length} bytes"));
        Assert.True(stored.Sum(f => f.Length) <= 100 * MB);
    }

    /// <summary>An image that is too large must not get in, or be cut short unnoticed, because the zip says
    /// that it is small.</summary>
    [Fact]
    public void A_zip_that_states_a_small_size_for_a_too_large_image_does_not_get_it_in()
    {
        var zip = DeclareSize(
            Zip(("exam.md", Bytes(Research("Exam", "![x](a.png)"))), ("a.png", Png("big", 11 * MB))), "a.png", 100);

        var pack = Record.Exception(() => library.Import("Exam", zip)) is null ? library.Load().Single() : null;

        if (pack is null) return;
        Assert.Empty(pack.AllImages);
        Assert.Equal(1, pack.SkippedQuestions);
    }

    // ---- Replacing ----

    [Theory]
    [InlineData("Exam")]
    [InlineData("AZ-900: Azure / Fundamentals? \"v2\" <new> | *")]
    public void Importing_a_title_again_replaces_it_whichever_kind_it_was(string title)
    {
        var md = Bytes(Research(title));
        foreach (var (data, images) in new[]
                 {
                     (md, 0), (GoodZip(title, "one"), 1), (md, 0), (GoodZip(title, "two"), 1), (GoodZip(title, "three"), 1),
                 })
        {
            var imported = library.Import("file", data);

            var loaded = Assert.Single(library.Load());
            Assert.Equal(title, loaded.Title);
            Assert.Equal(images, loaded.ImageCount);
            Assert.Equal(Summary(imported), Summary(loaded));
            Assert.Single(Directory.EnumerateFileSystemEntries(imports));
        }
    }

    [Fact]
    public void A_title_in_other_letter_case_replaces_the_earlier_pack()
    {
        library.Import("a", GoodZip("Exam", "one"));
        library.Import("b", Bytes(Research("EXAM")));

        Assert.Equal("EXAM", Assert.Single(library.Load()).Title);
        Assert.Single(Directory.EnumerateFileSystemEntries(imports));
    }

    [Theory]
    [InlineData("AB", "A/B", "zip")]
    [InlineData("AB", "A/B", "md")]
    [InlineData("What now", "What now?", "zip")]
    public void A_pack_with_a_different_title_is_not_removed(string first, string second, string kind)
    {
        library.Import("a", GoodZip(first, "one"));
        library.Import("b", kind == "zip" ? GoodZip(second, "two") : Bytes(Research(second)));

        Assert.Equal(new[] { first, second }.Order(), library.Load().Select(p => p.Title).Order());
    }

    public static TheoryData<string, string> Failures()
    {
        var data = new TheoryData<string, string>();
        foreach (var earlier in new[] { "zip", "md" })
            foreach (var failure in new[]
                     {
                         "truncated zip", "corrupt md entry", "corrupt image entry", "over 100 MB", "two md", "no md",
                         "a.png and a.png/b.png", "a.png/b.png and a.png", "earlier file in use",
                     })
                data.Add(earlier, failure);
        return data;
    }

    private static byte[] Failing(string failure)
    {
        var good = GoodZip("Exam", "new");
        var research = Bytes(Research("Exam"));
        byte[] Colliding(string first, string second) => Zip(
            ("exam.md", Bytes(Research("Exam", $"![x]({first})", $"![y]({second})"))),
            (first, Png("1")), (second, Png("2")));
        return failure switch
        {
            "truncated zip" => good[..(good.Length / 2)],
            "corrupt md entry" => Corrupt(good, "exam.md"),
            "corrupt image entry" => Corrupt(good, "img/a.png"),
            "over 100 MB" => ManyBigImages(11, lie: false),
            "two md" => Zip(("exam.md", research), ("two.md", research)),
            "no md" => Zip(("a.png", Png("a"))),
            "a.png and a.png/b.png" => Colliding("a.png", "a.png/b.png"),
            "a.png/b.png and a.png" => Colliding("a.png/b.png", "a.png"),
            _ => good,
        };
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void A_failed_import_leaves_the_earlier_pack_as_it_was(string earlier, string failure)
    {
        library.Import("Exam", earlier == "zip" ? GoodZip("Exam", "old") : Bytes(Research("Exam")));
        var files = Snapshot(imports);
        var before = Summary(library.Load().Single());
        var data = Failing(failure);

        // As when a virus scanner or a picture viewer holds a file of the pack.
        var held = earlier == "zip" ? Path.Combine(imports, "Exam", "img", "a.png") : Path.Combine(imports, "Exam.md");
        using (failure == "earlier file in use" ? new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            AssertRefused(() => library.Import("Exam", data));

        Assert.Equal(files, Snapshot(imports));
        var loaded = library.Load().Single();
        Assert.Equal(before, Summary(loaded));
        if (earlier == "zip") Assert.Equal(Png("old"), Read(loaded, loaded.AllImages.Single()));
    }

    [Fact]
    public void Two_images_that_differ_only_in_letter_case_are_refused()
    {
        var zip = Zip(("exam.md", Bytes(Research("Case", "![x](a.png)", "![y](A.png)"))),
            ("a.png", Png("lower")), ("A.png", Png("upper")));

        AssertRefused(() => library.Import("Case", zip));
        Assert.Empty(library.Load());
    }

    // ---- Reading images later ----

    [Fact]
    public void An_image_that_changed_in_a_new_import_is_not_given_to_the_old_pack()
    {
        var old = library.Import("Exam", GoodZip("Exam", "old"));
        var image = old.AllImages.Single();

        var next = library.Import("Exam", GoodZip("Exam", "new"));

        Assert.Null(old.ReadImage(image));
        Assert.Null(next.ReadImage(image));
        Assert.Equal(Png("new"), Read(next, next.AllImages.Single()));
        Assert.Throws<InvalidDataException>(() =>
        {
            next.Topics.Single().Images.Add(image);
            PackFile.Write(next);
        });
    }

    [Fact]
    public void A_removed_image_file_or_a_made_up_path_gives_null()
    {
        var pack = library.Import("Exam", GoodZip("Exam", "old"));
        var image = pack.AllImages.Single();
        File.WriteAllBytes(Path.Combine(sandbox, "secret.png"), Png("old"));

        foreach (var path in new[] { "../../../../secret.png", Path.Combine(sandbox, "secret.png"), "pack.md" })
            Assert.Null(pack.ReadImage(image with { File = path }));
        File.Delete(Path.Combine(imports, "Exam", "img", "a.png"));
        Assert.Null(pack.ReadImage(image));
        var loaded = library.Load().Single();
        Assert.Equal(1, loaded.SkippedQuestions);
        Assert.Equal(0, loaded.ImageCount);
    }

    [Fact]
    public void Image_and_skipped_counts_are_right()
    {
        var research = "# C\n## A\n### T\nNotes.\n![n](a.png)\n![n](b.png)\n" +
            "#### Q: One?\n![x](a.png)\n![x](./a.png)\n- [x] Y\n- [ ] N\n" +
            "#### Q: Two?\n![x](gone.png)\n![x](gone2.png)\n- [x] Y\n- [ ] N\n" +
            "#### Q: Three?\n- [x] Only one option\n" +
            "#### Q: Four?\n![x](gone.png)\n- [x] Y\n- [ ] N\n";

        var pack = library.Import("C", Zip(("c.md", Bytes(research)), ("a.png", Png("a")), ("b.png", Png("b"))));

        Assert.Equal(2, pack.ImageCount);
        Assert.Equal(3, pack.SkippedQuestions);
        Assert.Equal(["One?"], pack.Questions.Select(q => q.Text));
        Assert.Equal(4, pack.Warnings.Count);
    }

    // ---- Progress ----

    [Fact]
    public void A_progress_file_with_an_image_question_holds_no_image_data()
    {
        var picture = Png(new string('Z', 3000));
        var pack = library.Import("Exam", Zip(("exam.md", Bytes(Research("Exam", "![A chart](a.png)"))), ("a.png", picture)));
        var path = Path.Combine(sandbox, "progress.json");
        var data = new SaveData();
        var question = pack.Questions.First(q => q.Images.Count > 0);
        data.For(pack).Start([question], new Random(1));
        var store = new ProgressStore(path);

        store.Save(data);

        var json = File.ReadAllText(path);
        Assert.DoesNotContain("ZZZZ", json);
        Assert.DoesNotContain(Convert.ToBase64String(picture)[20..60], json);
        Assert.True(json.Length < picture.Length, $"The progress file is {json.Length} characters");
        using var document = JsonDocument.Parse(json);
        var saved = document.RootElement.GetProperty("Packs").GetProperty("Exam").GetProperty("Active")
            .GetProperty("Questions")[0].GetProperty("Images")[0];
        Assert.Equal(["Description", "File", "Hash"], saved.EnumerateObject().Select(p => p.Name).Order());

        var restored = store.Load().For(pack).Active!.Current;
        Assert.Equal(question.Id, restored.Id);
        Assert.Equal(picture, Read(pack, restored.Images.Single()));
    }
}
