using System.Text.Json;
using LunaStudy.Core;
using Xunit.Abstractions;

namespace LunaStudy.Tests;

public class DrawTests(ITestOutputHelper output)
{
    private static Pack Shipped()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "research")))
            folder = folder.Parent;
        return ResearchParser.Parse(File.ReadAllText(Path.Combine(folder!.FullName, "research", "AZ-900.md")));
    }

    private static Pack Areas(int count)
    {
        var pack = new Pack { Title = "Small" };
        for (var i = 0; i < count; i++) pack.Domains.Add(new Domain { Name = $"Area {i}", Weight = 1 });
        return pack;
    }

    private static Question Make(int n, int area = 0) => new()
    {
        Domain = $"Area {area}",
        Topic = "Topic",
        Text = $"Q{n}?",
        Options = [new Option($"Right {n}", true), new Option($"Wrong {n}", false, "No.")],
    };

    private static List<Question> Pool(int size, int areas = 1) =>
        Enumerable.Range(1, size).Select(n => Make(n, n % areas)).ToList();

    /// <summary>The set as plain text, so the tests do not lean on the key the app makes.</summary>
    private static string Ids(IEnumerable<Question> questions) =>
        string.Join(',', questions.Select(q => q.Id).Order(StringComparer.Ordinal));

    /// <summary>Starts, answers and completes a session, as the app does.</summary>
    private static void Play(PackProgress progress, IReadOnlyList<Question> set, Random random, Func<bool> right)
    {
        progress.Start(set, random);
        var session = progress.Active!;
        while (!session.Finished)
        {
            var question = session.Current;
            var want = right();
            var answer = session.Submit([question.Options.FindIndex(o => o.Correct == want)]);
            progress.Record(question, answer.Correct);
        }
        progress.Complete(new DateTime(2026, 1, 1));
    }

    /// <summary>Draws and plays until there is no new set. Fails on a repeat or a wrong size.</summary>
    private static int DrawUntilNull(Pack pack, IReadOnlyList<Question> pool, int count, PackProgress progress,
        Random random, Func<bool> right, HashSet<string>? seen = null)
    {
        seen ??= [];
        var made = 0;
        while (Selection.Draw(pack, pool, count, progress, random) is { } set)
        {
            Assert.Equal(Math.Min(count, pool.Count), set.Select(q => q.Id).Distinct().Count());
            Assert.Equal(set.Count, set.Select(q => q.Id).Distinct().Count());
            Assert.True(seen.Add(Ids(set)), $"Session {made + 1} repeats an earlier set");
            Play(progress, set, random, right);
            made++;
            Assert.True(made <= 100_000, "Draw never ends");
        }
        return made;
    }

    [Fact]
    public void Two_hundred_sessions_of_thirty_are_all_different()
    {
        var pack = Shipped();
        var random = new Random(11);
        var bank = QuestionBank.Build(pack, random);
        var progress = new PackProgress();
        var seen = new HashSet<string>();

        for (var i = 0; i < 200; i++)
        {
            var set = Selection.Draw(pack, bank, 30, progress, random);
            Assert.NotNull(set);
            Assert.Equal(30, set.Select(q => q.Id).Distinct().Count());
            Assert.True(seen.Add(Ids(set)), $"Session {i + 1} repeats an earlier set");
            Play(progress, set, random, () => random.Next(2) == 0);
        }

        Assert.Equal(200, progress.UsedSets.Count);
        Assert.Equal(200, progress.History.Count);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(50)]
    public void After_a_session_with_all_wrong_missed_questions_are_at_most_half(int count)
    {
        var pack = Shipped();
        for (var seed = 0; seed < 25; seed++)
        {
            var random = new Random(seed);
            var bank = QuestionBank.Build(pack, random);
            var progress = new PackProgress();
            var first = Selection.Draw(pack, bank, count, progress, random)!;
            Play(progress, first, random, () => false);
            var missed = first.Select(q => q.Id).ToHashSet();

            var next = Selection.Draw(pack, bank, count, progress, random)!;

            Assert.NotEqual(Ids(first), Ids(next));
            Assert.Equal(count, next.Count);
            foreach (var (area, wanted) in Selection.PerDomain(pack.Domains, count))
            {
                var others = bank.Count(q => q.Domain == area && !missed.Contains(q.Id));
                Assert.True(others >= wanted, "The area is too small for this test");
                // Half, rounded up when the area gets an odd number of questions.
                Assert.InRange(next.Count(q => q.Domain == area && missed.Contains(q.Id)), 0, (wanted + 1) / 2);
            }
        }
    }

    [Fact]
    public void Unseen_questions_come_before_seen_ones_that_were_right()
    {
        var pack = Areas(1);
        var pool = Pool(40);
        for (var seed = 0; seed < 50; seed++)
        {
            var progress = new PackProgress();
            foreach (var q in pool.Take(30)) progress.Record(q, true);

            var set = Selection.Draw(pack, pool, 20, progress, new Random(seed))!;

            Assert.All(pool.Skip(30), q => Assert.Contains(q, set));
        }
    }

    [Fact]
    public void A_pool_of_31_gives_every_set_of_30_once_and_then_none()
    {
        var pack = Areas(1);
        var pool = Pool(31);
        for (var seed = 0; seed < 20; seed++)
        {
            var random = new Random(seed);
            var progress = new PackProgress();

            Assert.Equal(31, DrawUntilNull(pack, pool, 30, progress, random, () => random.Next(3) > 0));
            Assert.Null(Selection.Draw(pack, pool, 30, progress, random));
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(20)]
    public void A_pool_no_bigger_than_the_session_gives_one_session_only(int size)
    {
        var pack = Areas(1);
        var pool = Pool(size);
        var random = new Random(1);
        var progress = new PackProgress();

        var first = Selection.Draw(pack, pool, 30, progress, random)!;
        Assert.Equal(size, first.Count);
        Play(progress, first, random, () => false);

        Assert.Null(Selection.Draw(pack, pool, 30, progress, random));
    }

    [Fact]
    public void A_paused_session_still_counts_as_used_after_saving_and_loading()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var pack = Areas(1);
            var pool = Pool(5);
            var store = new ProgressStore(Path.Combine(folder, "progress.json"));
            var data = new SaveData();
            var set = Selection.Draw(pack, pool, 5, data.For(pack), new Random(1))!;
            data.For(pack).Start(set, new Random(1));
            data.For(pack).Active!.Submit([0]);
            store.Save(data);

            var progress = store.Load().For(pack);
            Assert.NotNull(progress.Active);
            Assert.Single(progress.UsedSets);
            // Even if it is abandoned, the same set does not come back.
            progress.Active = null;
            Assert.Null(Selection.Draw(pack, pool, 5, progress, new Random(2)));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static string OldQuestion(int n) => $$"""
        { "Domain": "Area 0", "Topic": "Topic", "Text": "Q{{n}}?",
          "Options": [
            { "Text": "Right {{n}}", "Correct": true, "Why": "", "Silly": false },
            { "Text": "Wrong {{n}}", "Correct": false, "Why": "No.", "Silly": false },
            { "Text": "A goose with a lanyard", "Correct": false, "Why": "Made up.", "Silly": true } ],
          "Explanation": "", "Source": 0, "CorrectCount": 1, "Id": "{{Make(n).Id}}" }
        """;

    private static string OldSession(bool redo, params int[] numbers) => $$"""
        { "Questions": [ {{string.Join(',', numbers.Select(OldQuestion))}} ],
          "Answers": [ { "Chosen": [0], "Correct": true } ], "IsRedo": {{(redo ? "true" : "false")}} }
        """;

    [Theory]
    [InlineData("pending redo")]
    [InlineData("redo in progress")]
    [InlineData("session in progress")]
    [InlineData("neither")]
    public void An_old_progress_file_loads_and_its_sets_are_not_drawn_again(string kind)
    {
        var (active, pending, old) = kind switch
        {
            "pending redo" => ("null", $"[ {OldQuestion(1)}, {OldQuestion(2)} ]", new[] { new[] { 1, 2 } }),
            "redo in progress" => (OldSession(true, 2, 1), $"[ {OldQuestion(1)}, {OldQuestion(2)} ]", [[1, 2]]),
            "session in progress" => (OldSession(false, 3, 4), "null", [[3, 4]]),
            _ => ("null", "null", Array.Empty<int[]>()),
        };
        var json = $$"""
            {
              "Settings": { "QuestionsPerSession": 20, "PassesNeeded": 2, "UseOllama": false, "Model": "m:1", "Pack": "Small" },
              "Packs": { "Small": {
                "Questions": { "{{Make(1).Id}}": { "LastCorrect": false, "LastSeenSession": 2 } },
                "Topics": { "Topic": { "Seen": 7, "Wrong": 3 } },
                "History": [
                  { "When": "2026-01-02T10:00:00", "Percent": 100, "Correct": 2, "Total": 2, "Passed": true, "IsRedo": false },
                  { "When": "2026-01-03T10:00:00", "Percent": 50, "Correct": 1, "Total": 2, "Passed": false, "IsRedo": false },
                  { "When": "2026-01-04T10:00:00", "Percent": 100, "Correct": 2, "Total": 2, "Passed": true, "IsRedo": true } ],
                "Active": {{active}},
                "PendingRedo": {{pending}}
              } }
            }
            """;
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "progress.json");
            File.WriteAllText(path, json);
            var store = new ProgressStore(path);
            var pack = Areas(1);
            var pool = Pool(4);
            var oldSets = old.Select(s => Ids(s.Select(n => Make(n)))).ToList();

            var data = store.Load();

            Assert.Null(store.LoadWarning);
            Assert.Equal((20, 2, false, "m:1", "Small"), (data.Settings.QuestionsPerSession, data.Settings.PassesNeeded,
                data.Settings.UseOllama, data.Settings.Model, data.Settings.Pack));
            var progress = data.For(pack);
            Assert.Null(progress.PendingRedo);
            Assert.Equal(3, progress.History.Count);
            Assert.Equal([false, false, true], progress.History.Select(r => r.IsRedo));
            Assert.Equal(1, progress.Passes(false));
            var stat = progress.Questions[Make(1).Id];
            Assert.Equal((false, 2), (stat.LastCorrect, stat.LastSeenSession));
            Assert.Equal((7, 3), (progress.Topics["Topic"].Seen, progress.Topics["Topic"].Wrong));
            Assert.Equal(active != "null", progress.Active is not null);
            Assert.Equal(oldSets.Count, progress.UsedSets.Count);

            store.Save(data);
            Assert.DoesNotContain("PendingRedo", File.ReadAllText(path));
            progress = store.Load().For(pack);
            Assert.Equal(oldSets.Count, progress.UsedSets.Count);

            // The first new session is never an old set.
            for (var seed = 0; seed < 100; seed++)
                Assert.DoesNotContain(Ids(Selection.Draw(pack, pool, 2, progress, new Random(seed))!), oldSets);

            if (progress.Active is { } running)
            {
                Assert.Equal(kind == "redo in progress", running.IsRedo);
                Assert.Single(running.Answers);
                while (!running.Finished) running.Submit([running.Current.Options.FindIndex(o => o.Correct)]);
                progress.Complete(DateTime.Now);
                Assert.Equal(running.IsRedo, progress.History[^1].IsRedo);
                Assert.Equal(running.IsRedo ? 1 : 2, progress.Passes(false));
            }

            var random = new Random(5);
            Assert.True(DrawUntilNull(pack, pool, 2, progress, random, () => true, [.. oldSets]) > 0);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_full_batch_of_written_questions_is_the_session()
    {
        var written = new List<Question> { Make(101), Make(102), Make(103) };

        var set = Selection.Draw(Areas(1), Pool(10), 3, new PackProgress(), new Random(1), written)!;

        Assert.Equal(Ids(written), Ids(set));
    }

    [Fact]
    public void Too_many_or_repeated_written_questions_are_cut_to_the_session_size()
    {
        var written = new List<Question> { Make(101), Make(101), Make(102), Make(103), Make(104) };

        var set = Selection.Draw(Areas(1), Pool(10), 3, new PackProgress(), new Random(1), written)!;

        Assert.Equal(Ids([Make(101), Make(102), Make(103)]), Ids(set));
    }

    [Fact]
    public void Written_questions_are_kept_and_the_pool_fills_the_rest()
    {
        var written = new List<Question> { Make(101), Make(102) };
        var pool = Pool(10);

        var set = Selection.Draw(Areas(1), pool, 5, new PackProgress(), new Random(1), written)!;

        Assert.Equal(5, set.Select(q => q.Id).Distinct().Count());
        Assert.All(written, q => Assert.Contains(q, set));
        Assert.Equal(3, set.Count(pool.Contains));
    }

    [Fact]
    public void A_written_question_that_is_also_in_the_pool_is_asked_once()
    {
        var pool = Pool(4);
        for (var seed = 0; seed < 50; seed++)
        {
            var set = Selection.Draw(Areas(1), pool, 4, new PackProgress(), new Random(seed), [pool[0]])!;

            Assert.Equal(Ids(pool), Ids(set));
        }
    }

    [Fact]
    public void A_top_up_that_gives_a_used_set_is_drawn_again()
    {
        var pool = Pool(3);
        var written = Make(101);
        for (var seed = 0; seed < 200; seed++)
        {
            var progress = new PackProgress();
            progress.UsedSets.Add(Selection.SetKey([written, pool[0]]));
            progress.UsedSets.Add(Selection.SetKey([written, pool[1]]));

            var set = Selection.Draw(Areas(1), pool, 2, progress, new Random(seed), [written])!;

            Assert.Equal(Ids([written, pool[2]]), Ids(set));
        }
    }

    [Fact]
    public void A_used_set_of_written_questions_is_changed_by_one_question()
    {
        var written = new List<Question> { Make(101), Make(102), Make(103) };
        var progress = new PackProgress();
        progress.UsedSets.Add(Selection.SetKey(written));

        var set = Selection.Draw(Areas(1), Pool(5), 3, progress, new Random(1), written)!;

        Assert.Equal(3, set.Select(q => q.Id).Distinct().Count());
        Assert.Equal(2, set.Count(written.Contains));
    }

    [Fact]
    public void Written_questions_alone_give_one_session_when_the_pool_is_empty()
    {
        var written = new List<Question> { Make(101), Make(102) };
        var progress = new PackProgress();

        var set = Selection.Draw(Areas(1), [], 5, progress, new Random(1), written)!;
        Assert.Equal(Ids(written), Ids(set));
        progress.Start(set, new Random(1));

        Assert.Null(Selection.Draw(Areas(1), [], 5, progress, new Random(2), written));
    }

    [Fact]
    public void An_empty_pool_gives_no_session()
    {
        Assert.Null(Selection.Draw(Areas(1), [], 30, new PackProgress(), new Random(1)));
        Assert.Null(Selection.Draw(Shipped(), [], 30, new PackProgress(), new Random(1), []));
    }

    [Fact]
    public void Repeated_questions_in_the_pool_are_not_drawn_twice()
    {
        var pool = Pool(3).Concat(Pool(3)).Concat(Pool(3)).ToList();
        for (var seed = 0; seed < 50; seed++)
        {
            var set = Selection.Draw(Areas(1), pool, 9, new PackProgress(), new Random(seed))!;

            Assert.Equal(Ids(Pool(3)), Ids(set));
        }
    }

    [Fact]
    public void A_draw_from_part_of_the_bank_stays_inside_that_part()
    {
        var pack = Shipped();
        var random = new Random(7);
        var bank = QuestionBank.Build(pack, random);
        // One exam area only, so the other areas' shares have to come from it.
        var part = bank.Where(q => q.Domain == pack.Domains[0].Name).Take(32).ToList();
        var inside = part.Select(q => q.Id).ToHashSet();
        var progress = new PackProgress();
        // Sets used from the whole bank do not stand in the way.
        Play(progress, Selection.Draw(pack, bank, 30, progress, random)!, random, () => true);

        for (var i = 0; i < 40; i++)
        {
            var set = Selection.Draw(pack, part, 30, progress, random)!;
            Assert.Equal(30, set.Select(q => q.Id).Distinct().Count());
            Assert.All(set, q => Assert.Contains(q.Id, inside));
            Assert.DoesNotContain(Selection.SetKey(set), progress.UsedSets);
            Play(progress, set, random, () => random.Next(2) == 0);
        }
    }

    public static TheoryData<int, string> Small() => new()
    {
        { 1, "never answered" }, { 1, "all right" }, { 1, "all wrong" }, { 1, "mixed" },
        { 2, "never answered" }, { 2, "all right" }, { 2, "all wrong" }, { 2, "mixed" },
    };

    /// <summary>Never a repeat. How often the draw gives up before all sets are used is written to the output.</summary>
    [Theory]
    [MemberData(nameof(Small))]
    public void Very_small_pools_never_repeat_a_set(int areas, string answers)
    {
        var sizes = (from n in Enumerable.Range(3, 4)
                     from k in Enumerable.Range(2, 4)
                     where k <= n
                     select (n, k, Seeds: 4))
            .Concat([(8, 4, 2), (12, 10, 2), (22, 20, 1), (31, 30, 2)]);
        // The sizes share nothing, so they run side by side.
        Parallel.ForEach(sizes, size =>
        {
            var (n, k, seeds) = size;
            var pack = Areas(areas);
            var pool = Pool(n, areas);
            var all = (int)Enumerable.Range(1, k).Aggregate(1L, (c, i) => c * (n - k + i) / i);
            int early = 0, fewest = all, stuck = 0;
            long total = 0;
            for (var seed = 0; seed < seeds; seed++)
            {
                var random = new Random(seed);
                var progress = new PackProgress();
                var seen = new HashSet<string>();
                int made;
                if (answers == "never answered")
                {
                    // Sessions that are started and left.
                    made = 0;
                    while (Selection.Draw(pack, pool, k, progress, random) is { } set)
                    {
                        Assert.Equal(k, set.Select(q => q.Id).Distinct().Count());
                        Assert.True(seen.Add(Ids(set)), $"{n}/{k}, seed {seed}: repeat");
                        progress.Start(set, random);
                        made++;
                    }
                }
                else
                {
                    made = DrawUntilNull(pack, pool, k, progress, random,
                        () => answers == "all right" || answers == "mixed" && random.Next(2) == 0, seen);
                }

                Assert.InRange(made, 1, all);
                total += made;
                fewest = Math.Min(fewest, made);
                if (made == all) continue;
                early++;
                // Would pressing the button again have helped?
                if (Enumerable.Range(0, 20).All(_ => Selection.Draw(pack, pool, k, progress, random) is null)) stuck++;
            }
            output.WriteLine($"areas={areas} {answers}: pool {n}, session {k}: {all} possible, "
                + $"average {(double)total / seeds:0.00}, fewest {fewest}, stopped early {early}/{seeds}, "
                + $"still refused after 20 more tries {stuck}");
        });
    }
}
