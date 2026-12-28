using System.Text.Json.Nodes;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>What the user says about the questions made from images, before they can get into a pack.</summary>
public sealed partial class ImageQuestionTests
{
    private async Task<QuestionJob> WithImageQuestions()
    {
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");
        await Run(job, new Fake());
        Assert.Equal(4, job.FromImages.Count);
        return job;
    }

    private static ReviewState[] States(QuestionJob job) => [.. job.FromImages.Select(job.StateOf)];

    private static (int Waiting, int Approved, int Dropped) Counts(QuestionJob job) =>
        (job.ToReview, job.Approved, job.Dropped);

    private static IEnumerable<string> Ids(IEnumerable<Question> questions) => questions.Select(q => q.Id).Order();

    private QuestionRun Loaded()
    {
        var run = new QuestionRun(Store(), new OllamaClient(new HttpClient()));
        Assert.True(run.TryLoad());
        return run;
    }

    /// <summary>A folder where the temporary file is to be written makes every save fail.</summary>
    private void BlockSaving() => Directory.CreateDirectory(JobFile + ".tmp");

    private void AllowSaving() => Directory.Delete(JobFile + ".tmp");

    [Fact]
    public async Task A_new_image_question_waits_and_can_be_approved_or_dropped()
    {
        var job = await WithImageQuestions();
        var text = job.Ready - 4;
        Assert.True(text > 0);
        Assert.Equal((4, 0, 0), Counts(job));
        Assert.Equal(text, job.Usable);
        Assert.False(job.CanUndo);

        var questions = job.FromImages;
        job.Approve(questions[0]);
        job.Drop(questions[1]);

        Assert.Equal(
            [ReviewState.Approved, ReviewState.Dropped, ReviewState.Waiting, ReviewState.Waiting], States(job));
        Assert.Equal((2, 1, 1), Counts(job));
        Assert.Equal(text + 1, job.Usable);
        Assert.Equal(text + 4, job.Ready);
        Assert.Equal(4, job.ImageQuestions);
        Assert.Equal(questions, job.FromImages);

        job.Drop(questions[0]);
        job.Approve(questions[1]);

        Assert.Equal((2, 1, 1), Counts(job));
        Assert.Equal([ReviewState.Dropped, ReviewState.Approved], States(job)[..2]);
    }

    [Fact]
    public async Task Every_choice_is_saved_at_once_and_kept_when_the_job_is_loaded_again()
    {
        var job = await WithImageQuestions();

        job.Approve(job.FromImages[2]);
        var first = Store().Load()!;
        Assert.Equal(ReviewState.Approved, first.StateOf(first.FromImages[2]));
        job.Drop(job.FromImages[3]);

        var loaded = Store().Load()!;
        Assert.Equal(States(job), States(loaded));
        Assert.Equal((2, 1, 1), Counts(loaded));
        Assert.Equal(Ids(job.FromImages), Ids(loaded.FromImages));
    }

    [Fact]
    public async Task A_job_saved_before_there_were_choices_loads_with_its_image_questions_waiting()
    {
        var job = await WithImageQuestions();
        var saved = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        foreach (var image in saved["Images"]!.AsArray()) Assert.True(image!.AsObject().Remove("Reviewed"));
        File.WriteAllText(JobFile, saved.ToJsonString());

        var store = Store();
        var loaded = store.Load()!;

        Assert.Null(store.LoadWarning);
        Assert.True(loaded.Finished);
        Assert.Equal((4, 0, 0), Counts(loaded));
        Assert.Empty(Made(loaded.Finish(new Random(1))));
        Assert.Equal(job.Ready - 4, loaded.Finish(new Random(1)).Questions.Count());
        loaded.Approve(loaded.FromImages[0]);
        Assert.Equal((3, 1, 0), Counts(Store().Load()!));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"yes\"")]
    [InlineData("{\"0123456789ABCDEF\": null}")]
    [InlineData("{\"0123456789ABCDEF\": \"yes\"}")]
    public async Task A_job_file_with_damaged_choices_is_kept_as_a_backup_and_nothing_breaks(string choices)
    {
        await WithImageQuestions();
        var saved = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        saved["Images"]![0]!["Reviewed"] = JsonNode.Parse(choices);
        File.WriteAllText(JobFile, saved.ToJsonString());

        var store = Store();

        Assert.Null(store.Load());
        Assert.Contains("could not be read", store.LoadWarning);
        Assert.False(File.Exists(JobFile));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(JobFile)!, "*.bak"));
    }

    [Fact]
    public async Task A_choice_about_a_question_that_is_not_there_changes_nothing_in_the_counts()
    {
        await WithImageQuestions();
        var saved = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        saved["Images"]![0]!["Reviewed"] = new JsonObject { ["FFFFFFFFFFFFFFFF"] = true };
        File.WriteAllText(JobFile, saved.ToJsonString());

        var loaded = Store().Load()!;

        Assert.Equal((4, 0, 0), Counts(loaded));
        Assert.Empty(Made(loaded.Finish(new Random(1))));
    }

    [Fact]
    public async Task Only_approved_image_questions_get_into_the_pack_and_the_text_questions_all_do()
    {
        var job = await WithImageQuestions();
        var text = Ids(job.Finish(new Random(1)).Questions).ToList();
        Assert.Equal(job.Ready - 4, text.Count);
        Assert.Empty(Made(job.Finish(new Random(1))));

        var questions = job.FromImages;
        job.Approve(questions[0]);
        job.Drop(questions[1]);
        job.Approve(questions[3]);
        var finished = job.Finish(new Random(1));

        Assert.Equal(Ids([questions[0], questions[3]]), Ids(Made(finished)));
        Assert.Equal(text, Ids(finished.Questions.Where(q => q.Images.Count == 0)));
        Assert.All(finished.Questions, q => Assert.NotEmpty(q.Battery));
        // The job itself is not changed by it.
        Assert.Equal((1, 2, 1), Counts(job));
        Assert.All(job.FromImages, q => Assert.Empty(q.Battery));

        foreach (var question in questions) job.Drop(question);
        Assert.Equal(text, Ids(job.Finish(new Random(1)).Questions));
        Assert.Equal(text.Count, job.Usable);
    }

    [Fact]
    public async Task Undo_takes_back_only_the_latest_choice_and_saves_that()
    {
        var job = await WithImageQuestions();
        Assert.Null(job.Undo());
        var questions = job.FromImages;

        job.Approve(questions[0]);
        job.Drop(questions[1]);
        Assert.True(job.CanUndo);
        Assert.Same(questions[1], job.Undo());

        Assert.Equal((3, 1, 0), Counts(job));
        Assert.Equal((3, 1, 0), Counts(Store().Load()!));
        Assert.False(job.CanUndo);
        Assert.Null(job.Undo());
        Assert.Null(job.Undo());
        Assert.Equal((3, 1, 0), Counts(job));
    }

    [Fact]
    public async Task Undo_of_a_changed_mind_gives_back_the_earlier_choice()
    {
        var job = await WithImageQuestions();
        var question = job.FromImages[0];

        job.Approve(question);
        job.Drop(question);
        // Choosing the same again is no new choice.
        job.Drop(question);
        job.Undo();

        Assert.Equal(ReviewState.Approved, job.StateOf(question));
    }

    [Fact]
    public async Task There_is_nothing_to_undo_after_the_job_is_loaded_again()
    {
        var job = await WithImageQuestions();
        job.Approve(job.FromImages[0]);

        var loaded = Store().Load()!;

        Assert.False(loaded.CanUndo);
        Assert.Null(loaded.Undo());
        Assert.Equal((3, 1, 0), Counts(loaded));
    }

    [Fact]
    public async Task A_choice_that_cannot_be_saved_is_not_made()
    {
        var job = await WithImageQuestions();
        var questions = job.FromImages;
        job.Approve(questions[0]);
        BlockSaving();

        Assert.ThrowsAny<Exception>(() => job.Drop(questions[0]));
        Assert.ThrowsAny<Exception>(() => job.Approve(questions[1]));
        Assert.ThrowsAny<Exception>(() => job.Undo());

        Assert.Equal((3, 1, 0), Counts(job));
        Assert.Equal(ReviewState.Approved, job.StateOf(questions[0]));
        Assert.True(job.CanUndo);
        AllowSaving();
        Assert.Equal(States(job), States(Store().Load()!));
        // The latest choice is still the one before the failed ones.
        Assert.Same(questions[0], job.Undo());
        Assert.Equal((4, 0, 0), Counts(Store().Load()!));
    }

    [Fact]
    public async Task A_save_that_fails_is_told_as_an_error_the_screen_handles()
    {
        var job = await WithImageQuestions();
        BlockSaving();

        var error = Record.Exception(() => job.Approve(job.FromImages[0]));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.GetType().Name);
    }

    [Fact]
    public async Task Dropped_and_waiting_questions_are_not_asked_again_and_count_toward_the_four()
    {
        using var cancel = new CancellationTokenSource();
        var writes = 0;
        var model = new Fake();
        model.Before = call => { if (call.Writes && ++writes == 2) cancel.Cancel(); };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, model, cancel.Token));
        var first = job.FromImages;
        Assert.Equal(2, first.Count);
        job.Drop(first[0]);

        var loaded = Store().Load()!;
        // The next model writes the dropped and the waiting question once more, then new ones.
        var again = new Fake { Text = n => n <= 2 ? first[n - 1].Text : $"In the chart of new item {n}, which part is largest?" };
        again.Right = n => n <= 2 ? $"Right {n}" : $"Right {n + 10}";
        await Run(loaded, again);

        Assert.All(first, q => Assert.Contains(q.Text, again.Writes.First().Prompt));
        Assert.Equal(4, loaded.FromImages.Count);
        Assert.Equal(4, loaded.FromImages.Select(q => q.Text).Distinct().Count());
        Assert.Equal((3, 0, 1), Counts(loaded));
        Assert.Equal(ReviewState.Dropped, loaded.StateOf(loaded.FromImages[0]));
    }

    [Fact]
    public async Task A_finished_image_with_all_questions_dropped_gets_no_new_ones()
    {
        var job = await WithImageQuestions();
        foreach (var question in job.FromImages) job.Drop(question);
        var loaded = Store().Load()!;
        var model = new Fake();

        loaded.AddImagePass();
        await Run(loaded, model);

        Assert.True(loaded.Finished);
        Assert.Empty(model.Calls);
        Assert.Equal((0, 0, 4), Counts(loaded));
        Assert.Equal(0, loaded.ImagesWithout);
    }

    [Fact]
    public async Task A_stopped_job_can_be_looked_through_and_keeps_the_choices_when_it_goes_on()
    {
        using var cancel = new CancellationTokenSource();
        var model = new Fake();
        model.Before = call => { if (call.Images.Length > 0 && call.Images[0][^1] == 2) cancel.Cancel(); };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1), Image(2))), "test:1b");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, model, cancel.Token));
        Assert.False(job.Finished);

        var kept = job.FromImages[0];
        job.Approve(kept);
        job.Drop(job.FromImages[1]);
        Assert.Equal(kept.Id, Assert.Single(Made(job.Finish(new Random(1)))).Id);

        var loaded = Store().Load()!;
        await Run(loaded, new Fake { Text = n => $"In the chart of later item {n}, which part is largest?" });

        Assert.Equal(8, loaded.FromImages.Count);
        Assert.Equal((6, 1, 1), Counts(loaded));
        Assert.Equal(kept.Id, Assert.Single(Made(loaded.Finish(new Random(1)))).Id);
    }

    [Fact]
    public async Task The_finished_pack_is_made_again_after_each_choice_and_kept_otherwise()
    {
        await WithImageQuestions();
        var run = Loaded();
        var job = run.Job!;
        var question = job.FromImages[0];
        var none = run.Finish();
        Assert.Same(none, run.Finish());
        Assert.Empty(Made(none));

        job.Approve(question);
        var approved = run.Finish();
        Assert.Equal(question.Id, Assert.Single(Made(approved)).Id);
        job.Approve(question);
        Assert.Same(approved, run.Finish());

        job.Drop(question);
        Assert.Empty(Made(run.Finish()));
        job.Undo();
        Assert.Single(Made(run.Finish()));

        var before = run.Finish();
        BlockSaving();
        Assert.ThrowsAny<Exception>(() => job.Drop(question));
        Assert.Same(before, run.Finish());
    }
}
