using LunaStudy.Core;

namespace LunaStudy.Tests;

public class BatteryTests
{
    private static string Block(int n, string battery) => $"""
        #### Q: Question {n}?
        - [x] Right {n}
        - [ ] Wrong {n}
          - No.
        {(battery.Length > 0 ? $"Battery: {battery}" : "")}

        """;

    /// <summary>A pack read from text, with the given number of questions in each battery, and some terms.</summary>
    private static Pack Batteries(params (string Name, int Size)[] batteries)
    {
        var text = "# Batteries\n\n## Area\n### Topic\n- **Cat**: A pet that purrs\n- **Dog**: A pet that barks\n- **Cow**: An animal that gives milk\n\n";
        var n = 0;
        foreach (var (name, size) in batteries)
            for (var i = 0; i < size; i++)
                text += Block(++n, name);
        return ResearchParser.Parse(text);
    }

    private static List<Question> From(Pack pack, string battery, Random random) =>
        QuestionBank.FromBattery(QuestionBank.Build(pack, random), battery);

    private static string Ids(IEnumerable<Question> questions) =>
        string.Join(',', questions.Select(q => q.Id).Order(StringComparer.Ordinal));

    /// <summary>Starts, answers and completes a session, as the app does.</summary>
    private static void Play(PackProgress progress, IReadOnlyList<Question> set, Random random, string battery)
    {
        progress.Start(set, random, battery);
        var session = progress.Active!;
        while (!session.Finished)
        {
            var question = session.Current;
            var answer = session.Submit([question.Options.FindIndex(o => o.Correct == (random.Next(2) == 0))]);
            progress.Record(question, answer.Correct);
        }
        progress.Complete(new DateTime(2026, 1, 1));
    }

    [Fact]
    public void A_battery_session_has_only_questions_from_that_battery()
    {
        var pack = Batteries(("Battery 1", 40), ("Battery 2", 40), ("", 10));
        var random = new Random(1);
        var progress = new PackProgress();

        for (var i = 0; i < 40; i++)
        {
            var name = i % 2 == 0 ? "Battery 1" : "Battery 2";
            var set = Selection.Draw(pack, From(pack, name, random), 30, progress, random)!;

            Assert.Equal(30, set.Select(q => q.Id).Distinct().Count());
            Assert.All(set, q => Assert.Equal(name, q.Battery));
            Play(progress, set, random, name);
            Assert.Equal(name, progress.History[^1].Battery);
        }
    }

    [Fact]
    public void Sessions_from_the_same_battery_have_different_sets()
    {
        var pack = Batteries(("Battery 1", 40), ("Battery 2", 40));
        var random = new Random(2);
        var progress = new PackProgress();
        var seen = new HashSet<string>();

        for (var i = 0; i < 100; i++)
        {
            var set = Selection.Draw(pack, From(pack, "Battery 1", random), 30, progress, random)!;

            Assert.True(seen.Add(Ids(set)), $"Session {i + 1} repeats an earlier set");
            Play(progress, set, random, "Battery 1");
        }
    }

    [Fact]
    public void A_set_used_in_a_battery_is_not_given_again_under_all_questions()
    {
        // 31 questions in all, 30 of them in the battery: its only set is one of the 31 sets of all questions.
        var pack = Batteries(("Battery 1", 30), ("Battery 2", 1));
        pack.Topics.Single().Terms.Clear();
        for (var seed = 0; seed < 10; seed++)
        {
            var random = new Random(seed);
            var progress = new PackProgress();
            var first = Selection.Draw(pack, From(pack, "Battery 1", random), 30, progress, random)!;
            Play(progress, first, random, "Battery 1");

            var others = 0;
            while (Selection.Draw(pack, From(pack, "", random), 30, progress, random) is { } set)
            {
                Assert.NotEqual(Ids(first), Ids(set));
                Play(progress, set, random, "");
                Assert.True(++others <= 31, "A set came back");
            }

            Assert.Equal(30, others);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(29)]
    public void A_battery_smaller_than_the_session_is_asked_once(int size)
    {
        var pack = Batteries(("Small", size), ("Big", 40));
        var random = new Random(3);
        var progress = new PackProgress();

        var set = Selection.Draw(pack, From(pack, "Small", random), 30, progress, random)!;
        Assert.Equal(size, set.Count);
        Assert.All(set, q => Assert.Equal("Small", q.Battery));
        Play(progress, set, random, "Small");

        Assert.Null(Selection.Draw(pack, From(pack, "Small", random), 30, progress, random));
    }

    [Theory]
    [InlineData("Battery 9")]
    [InlineData("battery 1")]
    public void A_battery_that_is_not_in_the_pack_gives_no_session(string name)
    {
        var pack = Batteries(("Battery 1", 40));
        var random = new Random(4);

        Assert.Empty(From(pack, name, random));
        Assert.Null(Selection.Draw(pack, From(pack, name, random), 30, new PackProgress(), random));
    }

    [Fact]
    public void A_session_in_progress_keeps_its_battery_after_saving_and_loading()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var pack = Batteries(("Battery 1", 40), ("Battery 2", 40));
            var random = new Random(5);
            var store = new ProgressStore(Path.Combine(folder, "progress.json"));
            var data = new SaveData();
            var set = Selection.Draw(pack, From(pack, "Battery 2", random), 10, data.For(pack), random)!;
            data.For(pack).Start(set, random, "Battery 2");
            data.For(pack).Active!.Submit([0]);
            store.Save(data);

            data = store.Load();
            var progress = data.For(pack);
            Assert.Equal("Battery 2", progress.Active!.Battery);
            Assert.All(progress.Active.Questions, q => Assert.Equal("Battery 2", q.Battery));

            while (!progress.Active.Finished) progress.Active.Submit([0]);
            progress.Complete(new DateTime(2026, 1, 1));
            store.Save(data);

            Assert.Equal("Battery 2", Assert.Single(store.Load().For(pack).History).Battery);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void An_old_progress_file_without_batteries_loads()
    {
        const string json = """
            {
              "Settings": { "QuestionsPerSession": 20, "PassesNeeded": 2, "UseOllama": false, "Model": "", "Pack": "Batteries" },
              "Packs": { "Batteries": {
                "History": [
                  { "When": "2026-01-02T10:00:00", "Percent": 100, "Correct": 2, "Total": 2, "Passed": true, "IsRedo": false } ],
                "Active": {
                  "Questions": [ { "Domain": "Area", "Topic": "Topic", "Text": "Q?",
                    "Options": [ { "Text": "Yes", "Correct": true }, { "Text": "No", "Correct": false } ] } ],
                  "Answers": [], "IsRedo": false }
              } }
            }
            """;
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "progress.json");
            File.WriteAllText(path, json);
            var store = new ProgressStore(path);

            var data = store.Load();

            Assert.Null(store.LoadWarning);
            Assert.False(data.Settings.PassesInARow);
            var progress = data.Packs["Batteries"];
            Assert.Equal("", Assert.Single(progress.History).Battery);
            Assert.Equal("", progress.Active!.Battery);
            Assert.Equal(1, progress.Passes(data.Settings.PassesInARow));
        }
        finally { Directory.Delete(folder, true); }
    }
}
