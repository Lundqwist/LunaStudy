using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class CoreTests
{
    private const string Sample =
        """
        # Sample exam

        ## First (75%)
        ### Animals
        Some notes.
        - **Cat**: A small pet that purrs
        - **Dog**: A pet that barks
        - **Cow**: A farm animal that gives milk

        #### Q: Which one purrs?
        - [x] Cat
        - [ ] Dog
          - Dogs bark.
        > Cats purr.

        #### Q: Broken question
        - [ ] Only wrong
        - [ ] Also wrong

        ## Second (25%)
        ### Colours
        #### Q: Pick TWO warm colours
        - [x] Red
        - [x] Orange
        - [ ] Blue
        """;

    private static Pack Parsed() => ResearchParser.Parse(Sample);

    private static string RealResearch()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "research")))
            folder = folder.Parent;
        return File.ReadAllText(Path.Combine(folder!.FullName, "research", "AZ-900.md"));
    }

    [Fact]
    public void Parses_domains_questions_terms_and_reasons()
    {
        var pack = Parsed();

        Assert.Equal("Sample exam", pack.Title);
        Assert.Equal([75, 25], pack.Domains.Select(d => d.Weight));
        Assert.Equal(3, pack.Domains[0].Topics[0].Terms.Count);
        var question = pack.Questions.First();
        Assert.Equal("Which one purrs?", question.Text);
        Assert.Equal("Dogs bark.", question.Options[1].Why);
        Assert.Equal("Cats purr.", question.Explanation);
        Assert.Equal(2, pack.Questions.Last().CorrectCount);
        Assert.Contains("Broken question", Assert.Single(pack.Warnings));
    }

    [Fact]
    public void Terms_become_questions_that_explain_the_wrong_choice()
    {
        var term = QuestionBank.Build(Parsed(), new Random(1))
            .First(q => q.Source == QuestionSource.Term && q.Explanation.StartsWith("Cat:"));

        Assert.Equal("Cat", Assert.Single(term.Options, o => o.Correct).Text);
        Assert.Contains(term.Options, o => o.Why == "Dog means: A pet that barks.");
    }

    [Fact]
    public void The_shipped_research_is_complete()
    {
        var pack = ResearchParser.Parse(RealResearch());

        Assert.Empty(pack.Warnings);
        Assert.Equal(3, pack.Domains.Count);
        Assert.All(pack.Questions, q =>
        {
            Assert.NotEmpty(q.Explanation);
            Assert.All(q.Options.Where(o => !o.Correct), o => Assert.NotEmpty(o.Why));
        });
        var bank = QuestionBank.Build(pack, new Random(1));
        Assert.True(bank.Count >= 150, $"Only {bank.Count} questions");
        Assert.Equal(bank.Count, bank.Select(q => q.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(40)]
    public void Sessions_follow_the_exam_weights(int count)
    {
        var pack = ResearchParser.Parse(RealResearch());
        var picked = Selection.Pick(pack, QuestionBank.Build(pack, new Random(2)), count, new PackProgress(), new Random(3));

        Assert.Equal(count, picked.Count);
        Assert.Equal(count, picked.Distinct().Count());
        foreach (var (domain, wanted) in Selection.PerDomain(pack.Domains, count))
            Assert.Equal(wanted, picked.Count(q => q.Domain == domain));
    }

    [Fact]
    public void A_multiple_answer_question_needs_every_right_option()
    {
        var session = Session.Create([Parsed().Questions.Last()], new Random(1));
        var right = session.Current.Options.Index().Where(o => o.Item.Correct).Select(o => o.Index).ToList();

        Assert.False(Session.Create(session.Questions, new Random(1)).Submit([0]).Correct);
        Assert.True(session.Submit(right).Correct);
    }

    [Fact]
    public void Every_question_gets_one_silly_answer_and_asking_again_does_not_stack_them()
    {
        var pack = ResearchParser.Parse(RealResearch());
        var first = Session.Create(QuestionBank.Build(pack, new Random(1)).Take(50), new Random(2));
        var again = Session.Create(first.Questions, new Random(3));

        foreach (var session in new[] { first, again })
        {
            var silly = session.Questions.Select(q => Assert.Single(q.Options, o => o.Silly)).ToList();
            Assert.All(silly, o => Assert.False(o.Correct));
            Assert.Equal(50, silly.Select(o => o.Text).Distinct().Count());
        }
        Assert.Equal(first.Questions.Sum(q => q.Options.Count), again.Questions.Sum(q => q.Options.Count));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(8, false)]
    public void Ninety_percent_passes(int right, bool passes)
    {
        var session = Answer(Session.Create(Enumerable.Repeat(Parsed().Questions.First(), 10), new Random(1)), right);

        Assert.Equal(passes, session.Passed);
    }

    [Fact]
    public void A_failed_session_leaves_nothing_to_redo_and_only_new_passes_count()
    {
        var questions = Enumerable.Repeat(Parsed().Questions.First(), 10).ToList();
        var progress = new PackProgress();
        // Passed redone sessions from an older version.
        progress.History.Add(new SessionResult(DateTime.Now, 100, 10, 10, true, true));
        progress.Active = Answer(Session.Create(questions, new Random(1)), 5);

        progress.Complete(DateTime.Now);
        Assert.Null(progress.Active);
        Assert.Null(progress.PendingRedo);
        Assert.False(progress.History[^1].IsRedo);
        Assert.Equal(0, progress.Passes(false));

        progress.Active = Answer(Session.Create(questions, new Random(2)), 10);
        progress.Complete(DateTime.Now);
        Assert.False(progress.History[^1].IsRedo);
        Assert.Equal(1, progress.Passes(false));
    }

    [Fact]
    public void Progress_and_an_unfinished_session_survive_a_restart()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new ProgressStore(Path.Combine(folder, "progress.json"));
            var data = new SaveData();
            var session = Session.Create(Parsed().Questions, new Random(1));
            session.Submit([0]);
            data.For(Parsed()).Active = session;
            store.Save(data);

            var loaded = store.Load().For(Parsed()).Active!;
            Assert.Single(loaded.Answers);
            Assert.Equal(session.Current.Id, loaded.Current.Id);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_finished_session_can_be_saved_and_completed()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new ProgressStore(Path.Combine(folder, "progress.json"));
            var data = new SaveData();
            data.For(Parsed()).Active = Answer(Session.Create(Enumerable.Repeat(Parsed().Questions.First(), 10), new Random(1)), 10);
            store.Save(data);

            var progress = store.Load().For(Parsed());
            progress.Complete(DateTime.Now);
            Assert.True(Assert.Single(progress.History).Passed);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void An_imported_file_replaces_the_shipped_one_with_the_same_title()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var shipped = Directory.CreateDirectory(Path.Combine(root, "shipped")).FullName;
            File.WriteAllText(Path.Combine(shipped, "a.md"), Sample);
            var newer = Path.Combine(root, "newer.md");
            File.WriteAllText(newer, Sample.Replace("Which one purrs?", "Who purrs?"));
            var library = new PackLibrary(shipped, Path.Combine(root, "imported"));

            library.Import(newer);

            Assert.Equal("Who purrs?", Assert.Single(library.Load()).Questions.First().Text);
            var empty = Path.Combine(root, "empty.md");
            File.WriteAllText(empty, "just text");
            Assert.Throws<InvalidDataException>(() => library.Import(empty));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Generated_questions_are_kept_only_when_the_check_agrees()
    {
        var pack = Parsed();

        var good = await new QuestionGenerator(new FakeModel(agree: true))
            .GenerateAsync(pack, 2, new PackProgress(), new Random(1));
        var bad = await new QuestionGenerator(new FakeModel(agree: false))
            .GenerateAsync(pack, 2, new PackProgress(), new Random(1));

        Assert.Equal(2, good.Count);
        Assert.All(good, q => Assert.Equal(QuestionSource.Generated, q.Source));
        Assert.Empty(bad);
    }

    [Fact]
    public async Task Cancelling_keeps_the_questions_already_written()
    {
        using var source = new CancellationTokenSource();
        var ready = new List<Question>();
        var stop = new Immediate(_ => source.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new QuestionGenerator(new FakeModel(agree: true))
            .GenerateAsync(Parsed(), 8, new PackProgress(), new Random(1), stop, source.Token, ready));

        Assert.NotEmpty(ready);
    }

    private sealed class Immediate(Action<int> act) : IProgress<int>
    {
        public void Report(int value) => act(value);
    }

    private static Session Answer(Session session, int right)
    {
        for (var i = 0; !session.Finished; i++)
        {
            var want = i < right;
            session.Submit([session.Current.Options.FindIndex(o => o.Correct == want)]);
        }
        return session;
    }

    /// <summary>Writes numbered questions, then "answers" them rightly or not at all.</summary>
    private sealed class FakeModel(bool agree) : ILanguageModel
    {
        private int _written;

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (prompt.StartsWith("Write "))
            {
                var items = Enumerable.Range(0, 4).Select(_ => $$"""
                    {"question":"Question {{++_written}}?","correct":"Right","explanation":"Because.",
                     "wrong":[{"text":"A","why":"no"},{"text":"B","why":"no"},{"text":"C","why":"no"}]}
                    """);
                return Task.FromResult($$"""{"questions":[{{string.Join(',', items)}}]}""");
            }
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var right = lines.Single(l => l.EndsWith(") Right"));
            // The longest line of the notes, so the quote is really there whether the fake agrees or not.
            var quote = lines.TakeWhile(l => !l.StartsWith("Question: ")).MaxBy(l => l.Length)!;
            var answer = agree ? int.Parse(right[..right.IndexOf(')')]) : 0;
            return Task.FromResult(JsonSerializer.Serialize(new { quote, reason = "Because.", answer }));
        }
    }
}
