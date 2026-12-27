using LunaStudy.Core;

namespace LunaStudy.Tests;

public class PassCountTests
{
    /// <summary>A history written as letters: P pass, F fail, p redone and passed, f redone and failed.</summary>
    private static PackProgress History(string sessions)
    {
        var progress = new PackProgress();
        foreach (var (i, c) in sessions.Index())
        {
            var passed = char.ToUpperInvariant(c) == 'P';
            progress.History.Add(new SessionResult(new DateTime(2026, 1, 1).AddHours(i),
                passed ? 100 : 50, passed ? 10 : 5, 10, passed, char.IsLower(c)));
        }
        return progress;
    }

    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("P", 1, 1)]
    [InlineData("F", 0, 0)]
    [InlineData("PPFP", 3, 1)]
    [InlineData("PPPF", 3, 0)]
    [InlineData("FPPP", 3, 3)]
    [InlineData("PFPPFPP", 5, 2)]
    public void Passes_are_counted_in_total_or_since_the_latest_failed_one(string sessions, int total, int inARow)
    {
        var progress = History(sessions);

        Assert.Equal(total, progress.Passes(false));
        Assert.Equal(inARow, progress.Passes(true));
    }

    [Theory]
    [InlineData("PPfP", 3, 3)]
    [InlineData("PpP", 2, 2)]
    [InlineData("PFpP", 2, 1)]
    [InlineData("PPFPf", 3, 1)]
    [InlineData("PPFPp", 3, 1)]
    [InlineData("pfpf", 0, 0)]
    public void Old_redone_sessions_change_neither_count(string sessions, int total, int inARow)
    {
        var progress = History(sessions);

        Assert.Equal(total, progress.Passes(false));
        Assert.Equal(inARow, progress.Passes(true));
    }

    [Fact]
    public void Switching_back_and_forth_gives_the_same_numbers_and_keeps_the_history()
    {
        var progress = History("PPFPp");
        var before = progress.History.ToList();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1, progress.Passes(true));
            Assert.Equal(3, progress.Passes(false));
        }

        Assert.Equal(before, progress.History);
    }

    [Fact]
    public void A_session_just_under_the_pass_mark_sets_the_count_in_a_row_to_zero()
    {
        var progress = new PackProgress();
        var question = new Question
        {
            Domain = "Area", Topic = "Topic", Text = "Q?",
            Options = [new Option("Yes", true), new Option("No", false)],
        };
        void Play(int right)
        {
            progress.Active = Session.Create(Enumerable.Repeat(question, 10), new Random(right));
            var session = progress.Active;
            while (!session.Finished)
            {
                var want = session.Answers.Count < right;
                session.Submit([session.Current.Options.FindIndex(o => o.Correct == want)]);
            }
            progress.Complete(new DateTime(2026, 1, 1));
        }

        Play(10);
        Play(9);
        Assert.Equal((2, 2), (progress.Passes(false), progress.Passes(true)));
        Play(8);
        Assert.Equal((2, 0), (progress.Passes(false), progress.Passes(true)));
        Play(9);
        Assert.Equal((3, 1), (progress.Passes(false), progress.Passes(true)));
    }

    [Fact]
    public void A_very_long_history_is_counted_right()
    {
        var progress = History(new string('P', 50_000) + "F" + new string('P', 49_999));

        Assert.Equal(99_999, progress.Passes(false));
        Assert.Equal(49_999, progress.Passes(true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_choice_is_saved(bool inARow)
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new ProgressStore(Path.Combine(folder, "progress.json"));
            var data = new SaveData();
            data.Settings.PassesInARow = inARow;
            store.Save(data);

            Assert.Equal(inARow, store.Load().Settings.PassesInARow);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Settings_from_an_older_file_count_in_total()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "progress.json");
            File.WriteAllText(path, """
                { "Settings": { "QuestionsPerSession": 10, "PassesNeeded": 2, "UseOllama": true, "Model": "", "Pack": "" }, "Packs": {} }
                """);
            var store = new ProgressStore(path);

            var data = store.Load();

            Assert.Null(store.LoadWarning);
            Assert.False(data.Settings.PassesInARow);
            Assert.Equal(2, data.Settings.PassesNeeded);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_choice_that_is_not_yes_or_no_is_reported_and_the_file_is_kept()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "progress.json");
            const string json = """{ "Settings": { "PassesInARow": "row" }, "Packs": {} }""";
            File.WriteAllText(path, json);
            var store = new ProgressStore(path);

            var data = store.Load();

            Assert.False(data.Settings.PassesInARow);
            Assert.NotNull(store.LoadWarning);
            Assert.Equal(json, File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "*.bak"))));
        }
        finally { Directory.Delete(folder, true); }
    }
}
