using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>What the question-making screen relies on: the run, the model it picks, what it counts, and the
/// saving of the finished pack over the one in the library.</summary>
public sealed class QuestionRunTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-run-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    private string JobFile => Path.Combine(root, "data", "question-job.json");
    private string PackCopy => Path.Combine(root, "data", "question-job.pack");

    /// <summary>Stands in for Ollama: writes a plain question per statement and agrees with it.</summary>
    private sealed class Ollama : HttpMessageHandler
    {
        private int written;
        public int Calls { get; private set; }
        public List<string> Models { get; } = [];
        /// <summary>Waited for before every answer, with the number of the call from 1.</summary>
        public Func<int, CancellationToken, Task>? Before { get; set; }
        /// <summary>Put in every question, so that two jobs make different ones.</summary>
        public string Mark { get; set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var body = await request.Content!.ReadAsStringAsync(cancel);
            using var sent = JsonDocument.Parse(body);
            Models.Add(sent.RootElement.GetProperty("model").GetString()!);
            if (Before is not null) await Before(++Calls, cancel);
            var prompt = sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!
                .ReplaceLineEndings("\n");
            var content = prompt.StartsWith("Write ") ? Write(prompt) : Approve(prompt);
            return new HttpResponseMessage
            {
                Content = new StringContent(JsonSerializer.Serialize(new { message = new { content } }),
                    Encoding.UTF8, "application/json"),
            };
        }

        private string Write(string prompt)
        {
            var statements = Regex.Matches(prompt[prompt.LastIndexOf("Statements:", StringComparison.Ordinal)..],
                @"^\d+\. ", RegexOptions.Multiline).Count;
            return JsonSerializer.Serialize(new
            {
                questions = Enumerable.Range(1, statements).Select(i =>
                {
                    var n = ++written;
                    return new
                    {
                        statement = i,
                        name = $"Box{Mark}{n}",
                        question = $"What holds Box{Mark}{n}?",
                        correct = $"Right {Mark}{n}",
                        explanation = "It is so.",
                        wrong = new[] { "One", "Two", "Three" }.Select(t => new { text = t, why = "No." }),
                    };
                }),
            });
        }

        private static string Approve(string prompt)
        {
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var at = lines.FindIndex(l => l.StartsWith("Question: "));
            var right = lines.Skip(at).First(l => Regex.IsMatch(l, @"^\d\) Right"));
            return JsonSerializer.Serialize(new
            {
                quote = lines.Take(at).MaxBy(l => l.Length),
                reason = "r",
                answer = right[0] - '0',
            });
        }
    }

    private QuestionRun NewRun(Ollama ollama, out OllamaClient client)
    {
        client = new OllamaClient(new HttpClient(ollama) { BaseAddress = new Uri("http://localhost/") });
        return new QuestionRun(new QuestionJobStore(JobFile), client);
    }

    private QuestionRun NewRun(Ollama? ollama = null) => NewRun(ollama ?? new Ollama(), out _);

    private static Pack PackWith(int statements, string title = "Boxes")
    {
        var topic = new Topic { Name = "Cellar" };
        topic.Notes.Append(string.Join('\n', Enumerable.Range(0, statements)
            .Select(i => $"- Item number {i} is kept in the box with number {i} in the cellar")));
        var domain = new Domain { Name = "Only" };
        domain.Topics.Add(topic);
        var pack = new Pack { Title = title };
        pack.Domains.Add(domain);
        return pack;
    }

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!done()) await Task.Delay(5, limit.Token);
    }

    private static Task Ended(QuestionRun run) => Until(() => !run.Running);

    /// <summary>A model that stops answering at a call, until the run is cancelled.</summary>
    private static Ollama StuckAt(int call) =>
        new() { Before = (n, cancel) => n >= call ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask };

    // ---- Loading ----

    [Fact]
    public void Without_a_saved_job_there_is_none_and_nothing_is_wrong()
    {
        var run = NewRun();

        Assert.True(run.TryLoad());
        Assert.Null(run.Job);
        Assert.Null(run.LoadWarning);
        run.Run("any");
        run.Stop();
        Assert.False(run.Running);
        Assert.False(run.Stopping);
    }

    [Fact]
    public void A_job_file_that_cannot_be_opened_says_so_and_is_loaded_later()
    {
        new QuestionJobStore(JobFile).Start(PackWith(3), "test:1b");
        var run = NewRun();

        using (File.Open(JobFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(run.TryLoad());
            Assert.Null(run.Job);
        }

        Assert.True(run.TryLoad());
        Assert.Equal(3, run.Job!.Total);
    }

    [Fact]
    public void A_damaged_job_file_is_set_aside_with_a_warning()
    {
        new QuestionJobStore(JobFile).Start(PackWith(3), "test:1b");
        File.WriteAllText(JobFile, "not a job");
        var run = NewRun();

        Assert.True(run.TryLoad());
        Assert.Null(run.Job);
        Assert.Contains("could not be read", run.LoadWarning);
    }

    // ---- Running, stopping and deleting ----

    [Fact]
    public async Task A_run_works_to_the_end_and_tells_of_it_with_the_chosen_model()
    {
        var ollama = new Ollama();
        var run = NewRun(ollama, out var client);
        var news = 0;
        run.Changed += () => Interlocked.Increment(ref news);
        await run.StartAsync(PackWith(5), "first:1b");

        run.Run("second:1b");
        // A later choice on the screen does not change a run that has started.
        client.Model = "third:1b";
        await Ended(run);
        await run.StopAsync();

        Assert.Null(run.Failure);
        Assert.True(run.Job!.Finished);
        Assert.Equal(15, run.Job.Ready);
        Assert.Equal((10, 15), (run.Progress!.Total + 5, run.Progress.Ready));
        Assert.True(news > 1);
        Assert.Equal(["second:1b"], ollama.Models.Distinct());

        // A finished job is not run again.
        var calls = ollama.Calls;
        run.Run("second:1b");
        Assert.False(run.Running);
        Assert.Equal(calls, ollama.Calls);
    }

    [Fact]
    public async Task A_stopped_run_keeps_what_is_ready_and_can_go_on()
    {
        var ollama = StuckAt(10);
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        run.Run("test:1b");
        await Until(() => ollama.Calls >= 10);
        // A second press of the button does not start a second run.
        run.Run("test:1b");
        Assert.True(run.Running);

        run.Stop();
        await run.StopAsync();

        Assert.False(run.Running);
        Assert.False(run.Stopping);
        Assert.Null(run.Failure);
        Assert.False(run.Job!.Finished);
        Assert.Equal(4, run.Job.Ready);
        Assert.Equal(4, new QuestionJobStore(JobFile).Load()!.Ready);

        ollama.Before = null;
        run.Run("test:1b");
        await Ended(run);
        Assert.True(run.Job.Finished);
        Assert.Equal(36, run.Job.Ready);
    }

    [Fact]
    public async Task Delete_during_a_run_stops_it_and_leaves_nothing()
    {
        var ollama = StuckAt(10);
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        run.Run("test:1b");
        await Until(() => ollama.Calls >= 10);

        await run.DeleteAsync();

        Assert.False(run.Running);
        Assert.Null(run.Job);
        Assert.Null(run.Progress);
        Assert.Null(run.Failure);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "data")));
    }

    [Fact]
    public async Task A_job_that_cannot_be_removed_is_still_there()
    {
        var run = NewRun();
        await run.StartAsync(PackWith(3), "test:1b");

        using (File.Open(JobFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(run.DeleteAsync);
            Assert.Equal(3, run.Job!.Total);
        }

        await run.DeleteAsync();
        Assert.Null(run.Job);
    }

    [Fact]
    public async Task A_new_job_takes_the_place_of_a_running_one()
    {
        var ollama = StuckAt(10);
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        run.Run("test:1b");
        await Until(() => ollama.Calls >= 10);

        await run.StartAsync(PackWith(2, "Other"), "test:1b");

        Assert.False(run.Running);
        Assert.Null(run.Progress);
        Assert.Equal(("Other", 0), (run.Job!.Title, run.Job.Ready));
    }

    // ---- The result ----

    [Fact]
    public async Task The_result_is_the_same_until_the_job_is_worked_on_again()
    {
        var ollama = StuckAt(10);
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        run.Run("test:1b");
        await Until(() => ollama.Calls >= 10);
        await run.StopAsync();

        var early = run.Finish();
        Assert.Same(early, run.Finish());
        Assert.Equal(4, early.Questions.Count());

        ollama.Before = null;
        run.Run("test:1b");
        await Ended(run);

        var late = run.Finish();
        Assert.NotSame(early, late);
        Assert.Same(late, run.Finish());
        Assert.Equal(36, late.Questions.Count());
    }

    // ---- Failures ----

    [Theory]
    [InlineData("throws", "Check that Ollama is running.")]
    [InlineData("500", "out of memory")]
    public async Task A_model_that_stops_answering_gives_a_message_to_show(string kind, string ending)
    {
        var ollama = new Ollama();
        var client = new HttpClient(new Failing(ollama, kind)) { BaseAddress = new Uri("http://localhost/") };
        var run = new QuestionRun(new QuestionJobStore(JobFile), new OllamaClient(client));
        await run.StartAsync(PackWith(12), "test:1b");

        run.Run("test:1b");
        await Ended(run);

        Assert.StartsWith("Ollama stopped answering. The work so far is saved and can be continued.", run.Failure);
        Assert.EndsWith(ending, run.Failure);
        Assert.False(run.Job!.Finished);
        Assert.Equal(4, new QuestionJobStore(JobFile).Load()!.Ready);
    }

    /// <summary>Answers nine calls, then fails.</summary>
    private sealed class Failing(HttpMessageHandler inner, string kind) : DelegatingHandler(inner)
    {
        private int calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            ++calls < 10 ? base.SendAsync(request, cancel)
            : kind == "throws" ? throw new HttpRequestException("refused")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                { Content = new StringContent("out of memory") });
    }

    [Fact]
    public async Task Work_that_cannot_be_saved_gives_a_message_and_stops()
    {
        var ollama = new Ollama();
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        // A folder where the file is written first, so that no save gets through.
        Directory.CreateDirectory(JobFile + ".tmp");

        run.Run("test:1b");
        await Ended(run);

        Assert.Equal(
            "The questions could not be saved, so the work stopped. Check that there is room on this device.",
            run.Failure);
        Assert.False(run.Running);
    }

    [Fact]
    public async Task Any_other_error_gives_a_message_and_the_next_run_starts_clean()
    {
        var run = NewRun();
        await run.StartAsync(PackWith(12), "test:1b");
        var broken = true;
        run.Changed += () =>
        {
            if (!broken) return;
            broken = false;
            throw new InvalidOperationException("a text key");
        };

        run.Run("test:1b");
        await Ended(run);

        Assert.Equal("Making the questions stopped because of an error. What was saved before it is kept.", run.Failure);

        run.Run("test:1b");
        await Ended(run);
        Assert.Null(run.Failure);
        Assert.True(run.Job!.Finished);
    }

    // ---- The model that is picked ----

    [Theory]
    // Installed models, the wanted one, the one picked.
    [InlineData("a:1b,qwen3:14b", "a:1b", "a:1b")]
    [InlineData("a:1b,qwen3:14b", "gone:1b", "qwen3:14b")]
    [InlineData("a:1b,qwen3:14b", "", "qwen3:14b")]
    [InlineData("b:1b,c:1b", "gone:1b", "b:1b")]
    [InlineData("", "gone:1b", "")]
    public void The_model_is_the_wanted_one_then_the_suggested_one_then_any(string models, string wanted, string picked)
    {
        var status = new OllamaStatus(true, models.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(picked, status.Choose(wanted));
    }

    // ---- Statements not asked about ----

    [Fact]
    public async Task Unasked_counts_the_statements_of_the_first_pass_not_yet_tried()
    {
        var ollama = StuckAt(10);
        var run = NewRun(ollama);
        await run.StartAsync(PackWith(12), "test:1b");
        Assert.Equal(12, run.Job!.Unasked);
        run.Run("test:1b");
        await Until(() => ollama.Calls >= 10);
        await run.StopAsync();

        // One round of four is done.
        Assert.Equal(8, run.Job.Unasked);
        Assert.Equal(8, new QuestionJobStore(JobFile).Load()!.Unasked);

        ollama.Before = null;
        run.Run("test:1b");
        await Ended(run);
        Assert.Equal(0, run.Job.Unasked);
    }

    // ---- Saving over the pack in the library ----

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static Pack Parsed() => ResearchParser.Parse(
        "# Boxes\n\n## Only (100%)\n### Cellar\n- Item number 0 is kept in the box with number 0 in the cellar\n" +
        "- Item number 1 is kept in the box with number 1 in the cellar\n\n![A map](img/map.png)\n\n" +
        "#### Q: What is in the old box?\n- [x] Jam\n- [ ] Sand\n  - No.\n> It is jam.\nBattery: Battery 1\n",
        images: name => name == "img/map.png" ? Png : null);

    [Fact]
    public async Task Saving_the_finished_pack_over_the_old_one_keeps_progress_and_question_ids()
    {
        var builtIn = Directory.CreateDirectory(Path.Combine(root, "built-in")).FullName;
        var library = new PackLibrary(builtIn, Path.Combine(root, "packs"));
        var first = Parsed();
        var (extension, bytes) = PackFile.Write(first);
        library.Import("Boxes" + extension, bytes);

        // A session has been taken on the old question before the new ones are made.
        var store = new ProgressStore(Path.Combine(root, "progress.json"));
        var data = new SaveData();
        var old = library.Load().Single().Questions.Single();
        var progress = data.For(first);
        progress.Start([old], new Random(1), "Battery 1");
        progress.Record(old, correct: false);
        store.Save(data);

        var ollama = new Ollama();
        var saved = await MakeAndSave(library, ollama);
        var made = saved.Questions.Where(q => q.WrittenBy == "test:1b").Select(q => q.Id).ToList();
        // Two statements and the fact of the old question, three passes.
        Assert.Equal(9, made.Count);

        var after = store.Load().For(saved);
        Assert.Equal(old.Id, saved.Questions.Single(q => q.WrittenBy.Length == 0).Id);
        Assert.False(after.Questions[old.Id].LastCorrect);
        Assert.Single(after.UsedSets);
        Assert.Equal(old.Id, after.Active!.Questions.Single().Id);
        Assert.Equal(Png, saved.ReadImage(saved.Topics.Single().Images.Single())!.Bytes);

        // Made once more, over the pack that now has questions with history.
        var newest = saved.Questions.First(q => q.Id == made[0]);
        data = store.Load();
        data.For(saved).Record(newest, correct: true);
        store.Save(data);

        ollama.Mark = "again";
        var twice = await MakeAndSave(library, ollama);

        Assert.Equal(19, twice.Questions.Count());
        Assert.Equal(19, twice.Questions.Select(q => q.Id).Distinct().Count());
        Assert.Subset(twice.Questions.Select(q => q.Id).ToHashSet(), made.Append(old.Id).ToHashSet());
        Assert.True(store.Load().For(twice).Questions[newest.Id].LastCorrect);
    }

    /// <summary>A job on the pack in the library, saved over it as the screen does it.</summary>
    private async Task<Pack> MakeAndSave(PackLibrary library, Ollama ollama)
    {
        var run = NewRun(ollama);
        await run.StartAsync(library.Load().Single(), "test:1b");
        run.Run("test:1b");
        await Ended(run);
        Assert.Null(run.Failure);
        var finished = run.Finish();
        var (extension, data) = PackFile.Write(finished);
        library.Import(finished.Title, data);
        await run.DeleteAsync();
        Assert.False(File.Exists(PackCopy));
        return library.Load().Single();
    }
}
