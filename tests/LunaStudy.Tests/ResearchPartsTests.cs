using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Choosing which parts of the sources get questions, and the job that leaves the others out.</summary>
public sealed class ResearchPartsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-parts-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    private string JobFile => Path.Combine(root, "data", "question-job.json");

    private QuestionJobStore Store() => new(JobFile);

    private static SourceText Source(string name, string text) => new(name, $"{name}.md", text);

    /// <summary>Lines that are each one statement, told apart by the marker.</summary>
    private static string Items(string marker, int count = 3) => string.Join('\n', Enumerable.Range(1, count)
        .Select(i => $"- {marker} item number {i} is kept in the box with number {i} in the cellar"));

    private static IReadOnlySet<int> Places(params int[] places) => places.ToHashSet();

    /// <summary>The statements of the saved job.</summary>
    private List<string> Saved()
    {
        var state = JsonNode.Parse(File.ReadAllText(JobFile))!;
        return [.. state["Parts"]!.AsArray().SelectMany(p => p!["Statements"]!.AsArray())
            .Select(s => s!["Text"]!.GetValue<string>())];
    }

    /// <summary>Writes a question per statement and agrees with it.</summary>
    private sealed class Model : ILanguageModel
    {
        private int written;
        public List<(string Kind, string Prompt, List<string> Statements)> Writes { get; } = [];
        /// <summary>Called before every answer, with the number of the call from 1.</summary>
        public Action<int>? Before { get; set; }
        private int calls;

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            Before?.Invoke(++calls);
            cancel.ThrowIfCancellationRequested();
            prompt = prompt.ReplaceLineEndings("\n");
            if (!prompt.StartsWith("Write ")) return Task.FromResult(Approve(prompt));

            var statements = Regex.Matches(prompt[prompt.LastIndexOf("Statements:", StringComparison.Ordinal)..],
                @"^\d+\. (.*)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
            Writes.Add((prompt.Split('\n')[2], prompt, statements));
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                questions = Enumerable.Range(1, statements.Count).Select(i =>
                {
                    var n = ++written;
                    return new
                    {
                        statement = i,
                        name = $"Box{n}",
                        question = $"What holds Box{n}?",
                        correct = $"Right {n}",
                        explanation = "It is so.",
                        wrong = new[] { "One", "Two", "Three" }.Select(t => new { text = t, why = "No." }),
                    };
                }),
            }));
        }

        private static string Approve(string prompt)
        {
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var at = lines.FindIndex(l => l.StartsWith("Question: "));
            var right = lines.Skip(at).First(l => Regex.IsMatch(l, @"^\d\) Right"));
            return JsonSerializer.Serialize(new { quote = lines.Take(at).MaxBy(l => l.Length), reason = "r", answer = right[0] - '0' });
        }
    }

    // ---------- Which parts start unticked ----------

    [Theory]
    [InlineData("References")]
    [InlineData("REFERENCES")]
    [InlineData("7. References:")]
    [InlineData("References (12)")]
    [InlineData("**References**")]
    [InlineData("Notes and references")]
    [InlineData("References and notes")]
    [InlineData("Citations")]
    [InlineData("External links")]
    [InlineData("Further reading")]
    [InlineData("See also")]
    [InlineData("Related pages")]
    [InlineData("Related resources")]
    [InlineData("Related articles")]
    [InlineData("Media credits")]
    [InlineData("Credits")]
    [InlineData("Terms of Service")]
    [InlineData("Terms of use")]
    [InlineData("User permissions")]
    [InlineData("Share")]
    [InlineData("Share this article!")]
    [InlineData("You might like")]
    [InlineData("You may also like...")]
    [InlineData("Last updated: 2026-01-02")]
    [InlineData("Referenser")]
    [InlineData("Källor")]
    [InlineData("KÄLLFÖRTECKNING")]
    [InlineData("Noter")]
    [InlineData("Externa länkar")]
    [InlineData("Se även")]
    [InlineData("Vidare läsning")]
    [InlineData("Läs mer:")]
    [InlineData("Relaterade artiklar")]
    [InlineData("Relaterade sidor")]
    [InlineData("Dela")]
    [InlineData("3 Senast uppdaterad")]
    public void AHeadingThatNeverHoldsSubjectStartsUnticked(string heading)
    {
        var parts = ResearchBuilder.Parts(Source("s", $"## Subject\n{Items("Alpha")}\n## {heading}\n{Items("Beta")}"));

        Assert.Equal([true, false], parts.Select(p => p.Ticked));
    }

    [Theory]
    [InlineData("Notes")]
    [InlineData("Text")]
    [InlineData("Media")]
    [InlineData("Author")]
    [InlineData("Sources")]
    [InlineData("Credit risk")]
    [InlineData("Share prices")]
    [InlineData("References in C#")]
    [InlineData("Dela upp arbetet")]
    public void AHeadingThatCanBeTheSubjectStaysTicked(string heading)
    {
        var parts = ResearchBuilder.Parts(Source("s", $"## {heading}\n{Items("Alpha")}"));

        Assert.True(Assert.Single(parts).Ticked);
    }

    [Fact]
    public void PartsUnderAnUntickedHeadingAreUntickedAndTheNextHeadingIsTicked()
    {
        var parts = ResearchBuilder.Parts(Source("s",
            $"## Further reading\n{Items("A")}\n### Books\n{Items("B")}\n#### Old books\n{Items("C")}\n## Method\n{Items("D")}"));

        Assert.Equal([false, false, false, true], parts.Select(p => p.Ticked));
        Assert.Equal("Further reading > Books > Old books", parts[2].Heading);
    }

    [Fact]
    public void TextWithoutHeadingsIsAllTickedEvenIfItSaysReferences()
    {
        var text = "References\n\n" + string.Join("\n\n", Enumerable.Range(1, 400).Select(i => $"Sentence {i} is about the subject."));

        var parts = ResearchBuilder.Parts(Source("References", text));

        Assert.True(parts.Count > 1);
        Assert.All(parts, p => Assert.True(p.Ticked));
    }

    [Fact]
    public void ASourceWithOnlyHeadingsIsOnePartThatKeepsThemAll()
    {
        var source = Source("s", "# Alpha\n## Beta\n## Gamma");

        var part = Assert.Single(ResearchBuilder.Parts(source));
        var notes = string.Concat(ResearchBuilder.Build("T", [source]).Domains.SelectMany(d => d.Topics).Select(t => t.Notes.ToString()));

        Assert.True(part.Ticked);
        foreach (var word in new[] { "Alpha", "Beta", "Gamma" }) Assert.Contains(word, notes);
    }

    // ---------- What the job asks about ----------

    [Fact]
    public async Task LeftOutPartsGetNoStatementInAnyPassAndTheOthersGetAllOfTheirs()
    {
        var first = Source("first", $"## Heart\n{Items("Heart")}\n## References\n{Items("Cited")}\n## Lungs\n{Items("Lungs")}");
        var second = Source("second", $"## Liver\n{Items("Liver")}\n## Kidneys\n{Items("Kidneys", 9)}\n## Skin\n{Items("Skin")}");
        var research = ResearchBuilder.BuildChosen("Body", [(first, Places(1)), (second, Places(1))]);
        var store = Store();
        var job = store.Start(research.Pack, "m", research.LeftOut);
        var model = new Model();

        await job.RunAsync(model, new Random(1));

        var wanted = new[] { "Heart", "Lungs", "Liver", "Skin" }
            .SelectMany(m => Items(m).Split('\n')).Select(l => l[2..]).Order().ToList();
        var passes = model.Writes.GroupBy(w => w.Kind).ToList();
        Assert.True(job.Finished);
        Assert.Equal(3, passes.Count);
        foreach (var pass in passes) Assert.Equal(wanted, pass.SelectMany(w => w.Statements).Distinct().Order());
        // Not even as surrounding text.
        Assert.All(model.Writes, w => Assert.DoesNotContain("Cited item", w.Prompt));
        Assert.All(model.Writes, w => Assert.DoesNotContain("Kidneys item", w.Prompt));
        var finished = job.Finish(new Random(1));
        Assert.DoesNotContain(finished.Questions, q => q.Topic is "References" or "Kidneys");
        foreach (var topic in new[] { "Heart", "Lungs", "Liver", "Skin" })
            Assert.Contains(finished.Questions, q => q.Topic == topic);
    }

    public static TheoryData<string> OddHeadings() =>
    [
        "F#", "Using C# and F#", "100% sure", "Growth (40%)", "(40%)", "Growth (2) (40 %)", "Note: the end",
        "A | B", @"C:\temp\new", @"Back\slash \#", "two  spaces   here", "tab\there", "no\u00A0break",
        "line\u2028mark", "zero\u200Bwidth", new string('x', 600), string.Join(' ', Enumerable.Repeat("long", 300)),
        "🚀 Launch", "Räksmörgås på ön ÅÄÖ", "Q: what is it", "[x] Done", "> Quoted", "**Bold** _name_", "A > B",
        "1. Numbered", "# Starts with hash",
    ];

    [Theory]
    [MemberData(nameof(OddHeadings))]
    public void APartIsLeftOutHoweverItIsNamed(string heading)
    {
        var source = Source("s", $"## {heading}\n{Items("Gone")}\n## Kept\n{Items("Stays")}");
        var research = ResearchBuilder.BuildChosen("T", [(source, Places(0))]);

        var store = Store();
        var job = store.Start(research.Pack, "m", research.LeftOut);

        Assert.Equal(3, job.Total);
        Assert.All(Saved(), s => Assert.Contains("Stays item", s));
        Assert.Equal(research.LeftOut, Store().Load()!.LeftOut);
        Assert.Equal(research.LeftOut, research.Pack.Domains[0].Topics.Take(1).Select(t => t.Name));
    }

    [Theory]
    [InlineData("s", "s")]
    [InlineData("Report (40%)", "Report (40%)")]
    [InlineData("name #", "Name #")]
    [InlineData(@"a: b | c \ d", @"a: b | c \ d")]
    [InlineData("two  spaces\there ", "two spaces here")]
    [InlineData("🚀 Ö", "🚀 Ö")]
    public void TheSameHeadingTwiceAndInTwoSourcesLeavesOutOnlyTheChosenOne(string first, string second)
    {
        // Four parts with one heading, and one that is already named as a second would be.
        var one = Source(first, $"## Same\n{Items("One")}\n## SAME\n{Items("Two")}\n## Same (2)\n{Items("Five")}");
        var two = Source(second, $"## Same\n{Items("Three")}\n## Same\n{Items("Four")}");
        var markers = new[] { "One", "Two", "Five", "Three", "Four" };

        for (var gone = 0; gone < markers.Length; gone++)
        {
            var research = ResearchBuilder.BuildChosen("T",
                [(one, gone < 3 ? Places(gone) : Places()), (two, gone >= 3 ? Places(gone - 3) : Places())]);
            var job = Store().Start(research.Pack, "m", research.LeftOut);

            var saved = Saved();
            Assert.Equal(12, job.Total);
            foreach (var (i, marker) in markers.Index())
                Assert.Equal(i == gone ? 0 : 3, saved.Count(s => s.Contains($"{marker} item")));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("s \"quoted\" (100%) #")]
    public void TextBeforeTheFirstHeadingAndTextWithoutHeadingsCanBeLeftOut(string name)
    {
        var preamble = Source(name, $"{Items("Gone")}\n## Kept\n{Items("Stays")}");
        var plain = Source(name, Items("Plain", 200));
        var research = ResearchBuilder.BuildChosen("T", [(preamble, Places(0)), (plain, Places(0))]);

        Store().Start(research.Pack, "m", research.LeftOut);

        var saved = Saved();
        Assert.Equal(2, research.LeftOut.Count);
        Assert.DoesNotContain(saved, s => s.Contains("Gone item") || s.Contains("Plain item number 1 "));
        Assert.Contains(saved, s => s.Contains("Stays item number 3"));
        Assert.Contains(saved, s => s.Contains("Plain item number 200 "));
    }

    [Fact]
    public void AllTextOfLeftOutPartsIsInThePackAndInTheSavedFile()
    {
        var source = Source("s", $"Before {Items("Pre")}\n## Heart\n{Items("Heart")}\n## References\n### Books\n{Items("Cited")}\n## Empty");

        var research = ResearchBuilder.BuildChosen("T", [(source, Places(0, 2))]);
        var file = ResearchWriter.Write(research.Pack);
        Store().Start(research.Pack, "m", research.LeftOut);
        var copy = File.ReadAllText(Path.ChangeExtension(JobFile, ".pack"));

        // The only difference is the line that says which parts get no questions.
        Assert.Equal(2, file.Split("\nQuestions: none\n").Length - 1);
        Assert.Equal(ResearchWriter.Write(ResearchBuilder.Build("T", [source])), file.Replace("\nQuestions: none\n", "\n"));
        Assert.Equal(file, copy);
        foreach (var line in Items("Pre").Split('\n').Concat(Items("Heart").Split('\n')).Concat(Items("Cited").Split('\n')))
            Assert.Contains(line, file);
    }

    [Fact]
    public async Task EverythingUntickedMakesNoQuestionsAndFinishes()
    {
        var research = ResearchBuilder.BuildChosen("T",
            [(Source("s", $"## Heart\n{Items("Heart")}\n## Lungs\n{Items("Lungs")}"), Places(0, 1))]);
        var job = Store().Start(research.Pack, "m", research.LeftOut);
        var model = new Model();

        await job.RunAsync(model, new Random(1));

        Assert.True(job.Finished);
        Assert.Empty(model.Writes);
        Assert.Equal(0, job.Total);
        Assert.Equal(2, job.Finish(new Random(1)).Domains.Single().Topics.Count);
    }

    // ---------- Stopping and opening again ----------

    private static ResearchPack TwoOfThree() => ResearchBuilder.BuildChosen("T",
        [(Source("s", $"## Heart\n{Items("Heart", 9)}\n## Skin\n{Items("Skin")}\n## Lungs\n{Items("Lungs")}"), Places(1))]);

    [Fact]
    public async Task AStoppedJobKeepsTheChoiceWhenItIsOpenedAgain()
    {
        var research = TwoOfThree();
        var job = Store().Start(research.Pack, "m", research.LeftOut);
        using var stop = new CancellationTokenSource();
        var model = new Model { Before = call => { if (call == 6) stop.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.RunAsync(model, new Random(1), cancel: stop.Token));

        var again = Store().Load()!;
        var rest = new Model();
        await again.RunAsync(rest, new Random(1));

        Assert.Equal(["Skin"], again.LeftOut);
        Assert.Equal(12, again.Total);
        Assert.True(again.Finished);
        Assert.All(model.Writes.Concat(rest.Writes), w => Assert.DoesNotContain("Skin item", w.Prompt));
        Assert.Contains(rest.Writes, w => w.Prompt.Contains("Lungs item"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AJobFileWithoutTheChoiceStillOpens(bool removeFromAWholeJob)
    {
        var research = TwoOfThree();
        // A job from before the choice has every part in it, and so has its pack.
        if (!removeFromAWholeJob) foreach (var topic in research.Pack.Topics) topic.NoQuestions = false;
        Store().Start(research.Pack, "m", removeFromAWholeJob ? research.LeftOut : null);
        var state = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        Assert.Equal(3, state["Version"]!.GetValue<int>());
        Assert.True(state.Remove("LeftOut"));
        File.WriteAllText(JobFile, state.ToJsonString());

        var store = Store();
        var job = store.Load();

        Assert.NotNull(job);
        Assert.Null(store.LoadWarning);
        Assert.Empty(job.LeftOut);
        Assert.Equal(removeFromAWholeJob ? 12 : 15, job.Total);
    }

    [Fact]
    public void AJobFileWithTheChoiceSetToNullIsKeptAsDamaged()
    {
        var research = TwoOfThree();
        Store().Start(research.Pack, "m", research.LeftOut);
        var state = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        state["LeftOut"] = null;
        File.WriteAllText(JobFile, state.ToJsonString());

        var store = Store();

        Assert.Null(store.Load());
        Assert.NotNull(store.LoadWarning);
        Assert.False(File.Exists(JobFile));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(JobFile)!, "*.bak"));
    }

    // ---------- The draft ----------

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static async Task Read(ResearchDraft draft, bool failedToo = false)
    {
        using var pages = new WebPages(new NoNetwork());
        await draft.ReadAsync(pages, failedToo);
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    private static string Long => $"## Heart\n{Items("Heart", 10)}\n## References\n{Items("Cited", 10)}\n## Lungs\n{Items("Lungs", 10)}";

    [Fact]
    public async Task CharactersAnyTickedAndChosenFollowTheTicks()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([("a.md", Text(Long))]);
        await Read(draft);
        var parts = draft.Sources[0].Parts;
        var whole = draft.Texts[0].Text.Length;

        Assert.Equal(whole - parts[1].Characters, draft.Characters);
        Assert.True(draft.AnyTicked);
        var before = draft.Chosen;
        Assert.Equal([1], before[0].LeftOut);

        parts[1].Ticked = true;
        Assert.Equal(whole, draft.Characters);
        Assert.Empty(draft.Chosen[0].LeftOut);
        // A copy, which later ticks do not change.
        Assert.Equal([1], before[0].LeftOut);

        foreach (var part in parts) part.Ticked = false;
        Assert.Equal(0, draft.Characters);
        Assert.False(draft.AnyTicked);
        Assert.Equal([0, 1, 2], draft.Chosen[0].LeftOut.Order());
        Assert.Equal(whole, draft.Texts[0].Text.Length);
    }

    [Fact]
    public async Task TicksAreKeptWhenMoreIsReadAndAreGoneWhenTheSourceIsRemoved()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([("a.md", Text(Long))]);
        await Read(draft);
        draft.Sources[0].Parts[0].Ticked = false;
        draft.NewAddresses = "https://example.com/gone";
        draft.AddAddresses();
        draft.AddFiles([("b.md", Text(Long))]);

        await Read(draft);
        await Read(draft, failedToo: true);
        draft.NewAddresses = "https://example.com/gone";
        draft.AddAddresses();
        await Read(draft);
        draft.AddFiles([("a.md", Text(Long))]);

        Assert.Equal([false, false, true], draft.Sources[0].Parts.Select(p => p.Ticked));
        Assert.Empty(draft.Sources[1].Parts);
        Assert.Equal(2, draft.Chosen.Count);
        Assert.Equal([0, 1], draft.Chosen[0].LeftOut.Order());
        Assert.Equal([1], draft.Chosen[1].LeftOut);

        draft.Remove(draft.Sources[0]);
        draft.AddFiles([("a.md", Text(Long))]);
        await Read(draft);

        Assert.Equal([true, false, true], draft.Sources[^1].Parts.Select(p => p.Ticked));
    }

    [Fact]
    public async Task ASourceThatFailedHasNoPartsAndGetsThemWhenItsReplacementIsRead()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([("a.md", Text("short"))]);
        await Read(draft);
        Assert.Empty(draft.Sources[0].Parts);
        Assert.False(draft.AnyTicked);
        Assert.Equal(0, draft.Characters);

        draft.AddFiles([("a.md", Text(Long))]);
        await Read(draft);

        Assert.Equal(3, Assert.Single(draft.Sources).Parts.Count);
        Assert.True(draft.AnyTicked);
    }

    // ---------- Questions made without the model ----------

    [Fact]
    public async Task ALeftOutPartGetsNoTermQuestionEither()
    {
        static string Terms(string marker) => string.Join('\n', Enumerable.Range(1, 3)
            .Select(i => $"- **{marker} {i}**: the thing that is kept in box number {i} of {marker}"));
        var source = Source("s", $"## Heart\n{Terms("Valve")}\n## Further reading\n{Terms("Book")}");
        var research = ResearchBuilder.BuildChosen("T", [(source, Places(1))]);
        var job = Store().Start(research.Pack, "m", research.LeftOut);
        await job.RunAsync(new Model(), new Random(1));

        // What a test is drawn from once the research is saved.
        var bank = QuestionBank.Build(job.Finish(new Random(1)), new Random(1));

        Assert.DoesNotContain(bank, q => q.Topic == "Further reading");
    }

    [Fact]
    public void TheChoiceIsKeptInTheFileAndNoSessionAsksTheModelAboutALeftOutPart()
    {
        var source = Source("s", "## Heart\nThe heart pumps blood.\n## Further reading\nA book about the heart.");
        var pack = ResearchParser.Parse(ResearchWriter.Write(ResearchBuilder.BuildChosen("T", [(source, Places(1))]).Pack));

        Assert.Equal([false, true], pack.Topics.Select(t => t.NoQuestions));
        Assert.Contains("A book about the heart.", pack.Topics.Last().Notes.ToString());
        Assert.DoesNotContain("Questions: none", pack.Topics.Last().Notes.ToString());
        Assert.All(Selection.PickTopics(pack, 20, new PackProgress(), new Random(1)), t => Assert.Equal("Heart", t.Topic.Name));
        // Also when batteries are made again from the saved research.
        Assert.Equal(["Further reading"], Store().Start(pack, "m").LeftOut);
    }

    [Fact]
    public void ANoteThatSaysTheSameAsTheMarkStaysANote()
    {
        var pack = new Pack { Title = "T" };
        var topic = new Topic { Name = "Interview" };
        topic.Notes.Append("Questions: none\nThe patient had no questions.");
        pack.Domains.Add(new Domain { Name = "A", Topics = { topic } });

        var again = ResearchParser.Parse(ResearchWriter.Write(pack)).Topics.Single();

        Assert.False(again.NoQuestions);
        Assert.StartsWith("Questions: none", again.Notes.ToString());
    }

    [Fact]
    public void AFinishedQuestionUnderAMarkedTopicIsStillAsked()
    {
        var pack = ResearchParser.Parse("# T\n## A\n### Books\nquestions: NONE\nA book.\n#### Q: Which?\n- [x] This\n- [ ] That");
        Assert.Equal("Which?", Assert.Single(QuestionBank.Build(pack, new Random(1))).Text);
    }
}
