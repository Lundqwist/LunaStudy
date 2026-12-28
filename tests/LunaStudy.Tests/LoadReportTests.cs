using System.IO.Compression;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>What the user is told about a prepared question file, and reading one before it is imported.</summary>
public sealed class LoadReportTests : IDisposable
{
    private readonly string sandbox = Directory.CreateTempSubdirectory("lunastudy-load-").FullName;
    private readonly string imports;
    private readonly PackLibrary library;

    public LoadReportTests()
    {
        imports = Path.Combine(sandbox, "imports");
        library = new PackLibrary(Path.Combine(sandbox, "built-in"), imports);
    }

    public void Dispose() => Directory.Delete(sandbox, true);

    // ---- Making files ----

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static string Question(int n, string battery = "", string image = "") =>
        $"#### Q: Question {n}?\n{(image.Length > 0 ? $"![A chart]({image})\n" : "")}- [x] Yes\n- [ ] No\n"
        + (battery.Length > 0 ? $"Battery: {battery}\n" : "") + "\n";

    private const string Terms =
        "- **Alpha**: the first letter\n- **Beta**: the second letter\n- **Gamma**: the third letter\n\n";

    private static string Research(string body, string title = "Exam") =>
        $"# {title}\n\n## Area (100%)\n### Topic\nSome notes.\n\n{body}";

    private static string Questions(int count) => string.Concat(Enumerable.Range(1, count).Select(n => Question(n)));

    private static Pack Parse(string body) =>
        ResearchParser.Parse(Research(body), images: name => name.EndsWith(".png") ? Png : null);

    private static string[] Report(string body, int perSession = 10, bool ollama = false, bool batteries = false) =>
        LoadReport.Loaded(Parse(body), perSession, ollama, batteries).Split('\n');

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] ImageZip(string title, byte[] png)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in new[]
                     {
                         ("exam.md", Bytes(Research(Question(1, image: "img/a.png"), title))),
                         ("img/a.png", png),
                     })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Every file and folder under the sandbox, with what each file holds.</summary>
    private string[] Snapshot() => Directory.EnumerateFileSystemEntries(sandbox, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(p => Path.GetRelativePath(sandbox, p)
            + (File.Exists(p) ? " " + Convert.ToHexString(File.ReadAllBytes(p)) : ""))
        .ToArray();

    // ---- Counts ----

    [Fact]
    public void The_counts_of_questions_term_questions_batteries_and_images_are_given()
    {
        var body = Terms + Question(1, "Battery 1", "a.png") + Question(2, "Battery 2", "b.png")
            + Question(3, "Battery 2", "a.png");

        var lines = Report(body, perSession: 6);

        Assert.Equal("Loaded \"Exam\": 3 finished questions, 3 more made from terms, 2 batteries, 2 images.",
            Assert.Single(lines));
    }

    [Fact]
    public void One_of_each_is_written_in_the_singular()
    {
        var lines = Report(Question(1, "Battery 1", "a.png"), perSession: 1);

        Assert.Equal("Loaded \"Exam\": 1 finished question, 1 battery, 1 image.", Assert.Single(lines));
    }

    [Fact]
    public void A_file_without_batteries_or_images_says_no_batteries_and_nothing_of_images()
    {
        var lines = Report(Questions(2), perSession: 2);

        Assert.Equal("Loaded \"Exam\": 2 finished questions, no batteries.", Assert.Single(lines));
    }

    [Fact]
    public void On_a_device_only_for_tests_nothing_is_said_about_Ollama()
    {
        var report = LoadReport.Loaded(ResearchParser.Parse(Terms), 3, false, false, makesQuestions: false);

        Assert.DoesNotContain("Ollama", report);
        Assert.Contains("Use a file with finished questions.", report);
    }

    [Fact]
    public void A_term_only_file_says_how_many_questions_the_terms_give()
    {
        var lines = Report(Terms, perSession: 3);

        Assert.Equal(
        [
            "Loaded \"Exam\". It has notes but no finished questions.",
            "3 questions can be asked from its terms.",
            "To have questions written from the notes, Ollama is needed. Without it, use a file with finished questions.",
        ], lines);
    }

    [Theory]
    [InlineData(false, false, "To have questions written from the notes, Ollama is needed. Without it, use a file with finished questions.")]
    [InlineData(true, false, "Ollama can write questions from the notes.")]
    [InlineData(true, true, "Ollama can write questions from the notes: see \"Make question batteries\" below.")]
    public void A_notes_only_file_says_what_Ollama_can_do_with_it(bool ollama, bool batteries, string expected)
    {
        var lines = Report("", ollama: ollama, batteries: batteries);

        Assert.Equal(["Loaded \"Exam\". It has notes but no finished questions.", expected], lines);
    }

    [Theory]
    [InlineData(2, "1 question repeats another and is counted once.")]
    [InlineData(3, "2 questions repeat others and are counted once.")]
    public void Repeated_questions_are_counted_once_and_named(int copies, string expected)
    {
        var lines = Report(string.Concat(Enumerable.Repeat(Question(1), copies)), perSession: 1);

        Assert.Equal(["Loaded \"Exam\": 1 finished question, no batteries.", expected], lines);
    }

    [Theory]
    [InlineData(false, "That is fewer than the 10 questions of a session. Only one session can be made from them: choose fewer questions per session, or use more questions.")]
    [InlineData(true, "That is fewer than the 10 questions of a session. Ollama can write the rest.")]
    public void Too_few_questions_for_a_session_are_pointed_out(bool ollama, string expected)
    {
        var lines = Report(Questions(9), ollama: ollama);

        Assert.Equal(expected, lines[1]);
    }

    [Fact]
    public void Term_questions_count_towards_a_session()
    {
        Assert.Single(Report(Terms + Questions(7)));
    }

    [Fact]
    public void Enough_questions_for_a_session_give_no_warning()
    {
        Assert.Single(Report(Questions(10)));
        Assert.Single(Report(Questions(500), perSession: 50));
    }

    // ---- Problems ----

    private static string Broken(int count) =>
        string.Concat(Enumerable.Range(1, count).Select(n => $"#### Q: Broken {n}?\n- [x] Only one\n\n"));

    [Fact]
    public void One_skipped_question_is_said_in_the_singular_with_its_line()
    {
        var lines = Report(Questions(1) + Broken(1), perSession: 1);

        Assert.Equal("1 question was skipped.", lines[1]);
        Assert.StartsWith("Line ", lines[2]);
        Assert.Contains("\"Broken 1?\"", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Theory]
    [InlineData(3, 0)]
    [InlineData(4, 1)]
    [InlineData(40, 37)]
    public void Only_three_problems_are_shown_and_the_rest_are_counted(int broken, int rest)
    {
        var lines = Report(Questions(1) + Broken(broken), perSession: 1);

        Assert.Equal($"{broken} questions were skipped.", lines[1]);
        Assert.Equal(3, lines.Count(l => l.StartsWith("Line ")));
        if (rest > 0) Assert.Equal($"And {rest} more.", lines[^1]);
        else Assert.DoesNotContain(lines, l => l.StartsWith("And "));
    }

    // ---- The question before replacing ----

    [Fact]
    public void The_replace_text_compares_both_files_and_promises_that_progress_is_kept()
    {
        var current = Parse(Question(1));
        var added = Parse(Terms + Question(1, "Battery 1", "a.png") + Question(2, "Battery 2") + Broken(1));

        var text = LoadReport.Replacing(current, added);

        Assert.Equal(
            "\"Exam\" is already here, with 1 finished question, no batteries.\n"
            + "The new file has 2 finished questions, 3 more made from terms, 2 batteries, 1 image. "
            + "1 question in it is skipped.\n"
            + "Your progress is kept if you replace it.", text);
    }

    [Fact]
    public void The_replace_text_says_nothing_of_skipping_when_nothing_is_skipped()
    {
        var text = LoadReport.Replacing(Parse(Question(1)), Parse(Questions(2) + Broken(2)));
        Assert.Contains("2 questions in it are skipped.", text);

        Assert.DoesNotContain("skipped", LoadReport.Replacing(Parse(Question(1)), Parse(Questions(2))));
    }

    // ---- Reading before importing ----

    [Fact]
    public void Preparing_a_research_file_writes_nothing()
    {
        var prepared = library.Prepare("exam.md", Bytes(Research(Questions(2))));

        Assert.Equal(2, prepared.Pack.Questions.Count());
        Assert.False(Directory.Exists(imports));
    }

    [Fact]
    public void Preparing_a_zip_writes_nothing_and_its_image_can_be_read()
    {
        var prepared = library.Prepare("exam.zip", ImageZip("Exam", Png));

        Assert.False(Directory.Exists(imports));
        Assert.Equal(Png, prepared.Pack.ReadImage(prepared.Pack.Questions.Single().Images.Single())!.Bytes);
    }

    [Theory]
    [InlineData("exam.md")]
    [InlineData("exam.zip")]
    public void Preparing_leaves_an_imported_research_as_it_was(string name)
    {
        byte[] File(int version) => name.EndsWith(".zip")
            ? ImageZip("Exam", [.. Png, (byte)version])
            : Bytes(Research(Questions(version)));
        library.Import(name, File(1));
        var before = Snapshot();

        library.Prepare(name, File(2));

        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("exam.md")]
    [InlineData("exam.zip")]
    public void Importing_a_prepared_file_stores_the_same_as_importing_at_once(string name)
    {
        var data = name.EndsWith(".zip") ? ImageZip("Exam", Png) : Bytes(Research(Questions(2)));
        var direct = library.Import(name, data);
        var stored = Snapshot();
        Directory.Delete(imports, true);

        var prepared = library.Prepare(name, data);
        var added = prepared.Import();

        Assert.Equal(stored, Snapshot());
        Assert.Equal(direct.Title, added.Title);
        Assert.Equal(direct.Questions.Select(q => q.Id), added.Questions.Select(q => q.Id));
    }

    [Fact]
    public void An_image_can_still_be_read_after_the_prepared_file_is_imported()
    {
        var prepared = library.Prepare("exam.zip", ImageZip("Exam", Png));

        var added = prepared.Import();

        var image = added.Questions.Single().Images.Single();
        Assert.Equal(Png, added.ReadImage(image)!.Bytes);
        Assert.Equal(Png, prepared.Pack.ReadImage(image)!.Bytes);
        var loaded = library.Load().Single();
        Assert.Equal(Png, loaded.ReadImage(loaded.Questions.Single().Images.Single())!.Bytes);
    }

    [Fact]
    public void A_file_where_every_question_is_skipped_says_why_and_stores_nothing()
    {
        var text = "# Exam\n\n## Area\n### Topic\n" + Broken(5);

        var error = Assert.Throws<InvalidDataException>(() => library.Prepare("exam.md", Bytes(text)));

        var lines = error.Message.Split('\n');
        Assert.Equal("No question in the file could be used.", lines[0]);
        Assert.Contains("at least two options", lines[1]);
        Assert.Equal("And 2 more.", lines[^1]);
        Assert.False(Directory.Exists(imports));
    }

    [Theory]
    [InlineData("Exam A?", "Exam A*")]
    [InlineData("C# basics", "C basics")]
    [InlineData("Exam", "Exam 2")]
    public void A_similar_title_does_not_replace_another_research(string first, string second)
    {
        library.Prepare("a.md", Bytes(Research(Question(1), first))).Import();

        library.Prepare("b.md", Bytes(Research(Question(2), second))).Import();

        var packs = library.Load();
        Assert.Equal(new[] { first, second }.Order(), packs.Select(p => p.Title).Order());
        Assert.Equal("Question 1?", packs.Single(p => p.Title == first).Questions.Single().Text);
        Assert.Equal("Question 2?", packs.Single(p => p.Title == second).Questions.Single().Text);
    }

    // ---- The example in the file format description ----

    [Fact]
    public void The_example_in_the_format_description_loads_without_warnings()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", "FORMAT.md")))
            folder = folder.Parent;
        var format = File.ReadAllText(Path.Combine(folder!.FullName, "docs", "FORMAT.md")).ReplaceLineEndings("\n");
        var section = format[format.IndexOf("\n## Example with two batteries", StringComparison.Ordinal)..];
        const string fence = "```markdown\n";
        var start = section.IndexOf(fence, StringComparison.Ordinal) + fence.Length;
        var example = section[start..section.IndexOf("\n```", start, StringComparison.Ordinal)];

        var pack = library.Prepare("example.md", Bytes(example)).Pack;

        Assert.Empty(pack.Warnings);
        Assert.Equal(0, pack.SkippedQuestions);
        Assert.Equal(4, pack.Questions.Select(q => q.Id).Distinct().Count());
        Assert.Equal(["Battery 1", "Battery 2"], pack.Batteries);
        Assert.All(pack.Batteries, b => Assert.Equal(2, pack.Questions.Count(q => q.Battery == b)));
    }
}
