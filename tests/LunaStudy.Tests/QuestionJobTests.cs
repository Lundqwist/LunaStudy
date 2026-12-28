using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>The job that makes the pool of questions, with a model that is made up in code.</summary>
public sealed partial class QuestionJobTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-job-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    private string JobFile => Path.Combine(root, "data", "question-job.json");
    private string PackCopy => Path.Combine(root, "data", "question-job.pack");

    private QuestionJobStore Store() => new(JobFile);

    /// <summary>A statement of its own for every number, long enough not to be joined with another.</summary>
    private static string Item(int i) => $"- Item number {i} is kept in the box with number {i} in the cellar";

    private static Pack PackWith(int statements, int topics = 1)
    {
        var pack = new Pack { Title = "Boxes" };
        var domain = new Domain { Name = "Only" };
        pack.Domains.Add(domain);
        for (var t = 0; t < topics; t++)
        {
            var topic = new Topic { Name = $"Topic {t}" };
            topic.Notes.Append(string.Join('\n', Enumerable.Range(t * statements, statements).Select(Item)));
            domain.Topics.Add(topic);
        }
        return pack;
    }

    private sealed record Asked(string Kind, List<string> Statements, string Prompt);

    /// <summary>Writes one question per numbered statement and approves what it wrote.</summary>
    private sealed partial class Fake : ILanguageModel
    {
        private int written;
        public int Calls { get; private set; }
        public List<Asked> Writes { get; } = [];
        /// <summary>Called before every answer, with the number of the call from 1.</summary>
        public Action<int>? Before { get; set; }
        /// <summary>The correct answer for a statement, or null to give it no question.</summary>
        public Func<string, int, string?> Answer { get; set; } = (_, n) => $"Right {n}";
        /// <summary>Replaces the reply to a writing prompt.</summary>
        public Func<List<string>, string>? Reply { get; set; }
        /// <summary>The name a question of the pass that asks by name is about. It must be in the question, and
        /// by default is its last two words, so that no two questions are about the same thing.</summary>
        public Func<string, string> Name { get; set; } =
            question => string.Join(' ', question.TrimEnd('?').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).TakeLast(2));

        [GeneratedRegex(@"^(\d+)\. (.*?)\r?$", RegexOptions.Multiline)]
        private static partial Regex Numbered();

        public static object Question(int statement, string question, string correct, params string[] wrong) => new
        {
            statement,
            question,
            correct,
            explanation = "Because the notes say so.",
            wrong = (wrong.Length > 0 ? wrong : ["Wrong one", "Wrong two", "Wrong three"])
                .Select(t => new { text = t, why = "It is not." }),
        };

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            Before?.Invoke(++Calls);
            cancel.ThrowIfCancellationRequested();
            if (!prompt.StartsWith("Write ")) return Task.FromResult(Approve(prompt));

            var list = prompt[prompt.LastIndexOf("Statements:", StringComparison.Ordinal)..];
            var statements = Numbered().Matches(list).Select(m => m.Groups[2].Value).ToList();
            var kind = prompt.Split('\n')[2].Trim();
            Writes.Add(new Asked(kind, statements, prompt));
            // Only the pass that asks by name wants a "name" with each question.
            var named = JsonSerializer.Serialize(schema).Contains("\"name\"");
            if (Reply is not null) return Task.FromResult(named ? WithNames(Reply(statements)) : Reply(statements));

            var questions = new List<object>();
            foreach (var (i, statement) in statements.Index())
                if (Answer(statement, ++written) is { } answer)
                    questions.Add(Question(i + 1, $"Question {written}?", answer));
            var reply = JsonSerializer.Serialize(new { questions });
            return Task.FromResult(named ? WithNames(reply) : reply);
        }

        /// <summary>The reply with a name on every question that can have one. Other replies are left as they are.
        /// </summary>
        private string WithNames(string reply)
        {
            JsonNode? node;
            try { node = JsonNode.Parse(reply); }
            catch (JsonException) { return reply; }
            if (node is not JsonObject whole || whole["questions"] is not JsonArray questions) return reply;
            foreach (var question in questions.OfType<JsonObject>())
                if (question["question"] is { } text)
                    question["name"] = Name(text.GetValue<string>());
            return node.ToJsonString();
        }

        private static string Approve(string prompt)
        {
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var end = lines.FindIndex(l => l.StartsWith("Question: "));
            var right = lines.Skip(end).First(l => Regex.IsMatch(l, @"^\d\) Right"));
            return JsonSerializer.Serialize(new
            {
                quote = lines.Take(end).MaxBy(l => l.Length),
                reason = "r",
                answer = right[0] - '0',
            });
        }

        public int TimesAsked(string part) => Writes.Sum(w => w.Statements.Count(s => s.Contains(part)));
    }

    private sealed class Sync(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }

    private static Task Run(QuestionJob job, ILanguageModel model, CancellationToken cancel = default,
        IProgress<JobProgress>? report = null) => job.RunAsync(model, new Random(3), report, cancel);

    private static List<Question> Made(Pack finished) => finished.Questions.Where(q => q.WrittenBy == "test:1b").ToList();

    // ---- Passes ----

    [Theory]
    // Statements, passes, questions.
    [InlineData(330, 1, 330)]
    [InlineData(300, 1, 300)]
    [InlineData(299, 2, 598)]
    [InlineData(160, 2, 320)]
    [InlineData(150, 2, 300)]
    [InlineData(149, 3, 447)]
    [InlineData(20, 3, 60)]
    public async Task A_later_pass_starts_only_under_300_and_is_finished(int statements, int passes, int questions)
    {
        var model = new Fake();
        var job = Store().Start(PackWith(statements), "test:1b");
        Assert.Equal(statements, job.Total);

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal(questions, job.Ready);
        Assert.Empty(job.Without);
        var kinds = model.Writes.Select(w => w.Kind).Distinct().ToList();
        Assert.Equal(passes, kinds.Count);
        Assert.All(kinds, kind => Assert.Equal(statements,
            model.Writes.Where(w => w.Kind == kind).SelectMany(w => w.Statements).Distinct().Count()));
        Assert.All(model.Writes, w => Assert.InRange(w.Statements.Count, 1, 4));
    }

    [Fact]
    public async Task The_first_pass_covers_every_topic_past_300()
    {
        var model = new Fake();
        var job = Store().Start(PackWith(90, 5), "test:1b");

        await Run(job, model);

        Assert.Equal(450, job.Ready);
        Assert.Equal(450, model.Writes.SelectMany(w => w.Statements).Distinct().Count());
        Assert.Equal(5, Made(job.Finish(new Random(1))).Select(q => q.Topic).Distinct().Count());
    }

    [Fact]
    public async Task A_statement_gets_two_tries_a_pass_and_is_then_listed_without()
    {
        var model = new Fake { Answer = (s, n) => s.Contains("number 7 ") ? null : $"Right {n}" };
        var job = Store().Start(PackWith(12), "test:1b");

        await Run(job, model);

        Assert.Equal(6, model.TimesAsked("number 7 "));
        Assert.All(model.Writes.GroupBy(w => w.Kind),
            pass => Assert.Equal(2, pass.Sum(w => w.Statements.Count(s => s.Contains("number 7 ")))));
        Assert.Contains("number 7 ", Assert.Single(job.Without).Text);
        Assert.Equal(33, job.Ready);
        Assert.True(job.Finished);
    }

    [Fact]
    public async Task A_model_that_gives_nothing_ends_after_six_tries_each()
    {
        var model = new Fake { Reply = _ => """{"questions":[]}""" };
        var job = Store().Start(PackWith(10), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal(0, job.Ready);
        Assert.Equal(10, job.Without.Count);
        Assert.All(Enumerable.Range(0, 10), i => Assert.Equal(6, model.TimesAsked($"number {i} ")));
        Assert.Empty(Made(job.Finish(new Random(1))));
    }

    [Fact]
    public async Task A_pack_without_notes_finishes_at_once()
    {
        var model = new Fake();
        var job = Store().Start(new Pack { Title = "Empty" }, "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal((0, 0, 0), (job.Total, job.Ready, model.Calls));
        Assert.Empty(job.Finish(new Random(1)).Questions);
    }

    [Fact]
    public async Task The_same_answer_is_not_the_answer_twice_from_a_part_in_a_pass()
    {
        // In the pass that asks by name, it is the same thing with the same answer that must not come twice.
        var model = new Fake { Answer = (_, _) => "Right every time", Name = _ => "Question" };
        var job = Store().Start(PackWith(12), "test:1b");

        await Run(job, model);

        // One part, three passes.
        Assert.Equal(3, job.Ready);
        Assert.True(job.Finished);
        Assert.InRange(job.Ready, 0, QuestionJob.Target - 1);
    }

    // ---- What comes back from the model ----

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    public async Task A_question_with_a_statement_number_that_is_not_there_is_dropped(int number)
    {
        var model = new Fake
        {
            Reply = _ => JsonSerializer.Serialize(new { questions = new[] { Fake.Question(number, "Where?", "Right 1") } }),
        };
        var job = Store().Start(PackWith(4), "test:1b");

        await Run(job, model);

        Assert.Equal(0, job.Ready);
        Assert.Equal(4, job.Without.Count);
    }

    [Fact]
    public async Task Missing_and_repeated_statement_numbers_give_at_most_one_question_each()
    {
        var n = 0;
        var model = new Fake
        {
            Reply = _ =>
            {
                var good = JsonSerializer.Serialize(Fake.Question(2, $"Second {++n}?", $"Right {n}"));
                var twice = JsonSerializer.Serialize(Fake.Question(2, $"Again {++n}?", $"Right {n}"));
                var none = JsonSerializer.Serialize(Fake.Question(1, $"Unnumbered {++n}?", $"Right {n}"))
                    .Replace("\"statement\":1,", "");
                return $$"""{"questions":[{{none}},{{good}},{{twice}}]}""";
            },
        };
        var job = Store().Start(PackWith(2), "test:1b");

        await Run(job, model);

        var made = Made(job.Finish(new Random(1)));
        Assert.All(made, q => Assert.StartsWith("Second ", q.Text));
        Assert.Contains("number 0 ", Assert.Single(job.Without).Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{"questions":null}""")]
    [InlineData("""{"questions":[{"statement":"1"}]}""")]
    [InlineData("""{"questions":[{"statement":1,"question":"Q?","correct":"Right","wrong":[]}]}""")]
    public async Task A_reply_that_cannot_be_used_counts_as_a_try(string reply)
    {
        var model = new Fake { Reply = _ => reply };
        var job = Store().Start(PackWith(3), "test:1b");

        await Run(job, model);

        Assert.Equal(0, job.Ready);
        Assert.Equal(3, job.Without.Count);
    }

    [Theory]
    [InlineData("""{"questions":[null]}""")]
    [InlineData("""{"questions":[{"statement":1,"question":"Q?","correct":"Right","wrong":[null,null,null]}]}""")]
    public async Task A_reply_with_empty_entries_does_not_stop_the_job_with_a_crash(string reply)
    {
        var model = new Fake { Reply = _ => reply };
        var job = Store().Start(PackWith(3), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
    }

    // ---- Cancel, failure and going on ----

    /// <summary>The statements and kinds of the questions a job has, read from what it saved.</summary>
    private Dictionary<string, int> Saved()
    {
        using var state = JsonDocument.Parse(File.ReadAllBytes(JobFile));
        return state.RootElement.GetProperty("Parts").EnumerateArray()
            .SelectMany(p => p.GetProperty("Statements").EnumerateArray())
            .ToDictionary(s => s.GetProperty("Text").GetString()!, s => s.GetProperty("Questions").GetArrayLength());
    }

    [Theory]
    // Calls: one to write, then two to check each of the four questions of a round.
    [InlineData(1, 0)]
    [InlineData(4, 1)]
    [InlineData(9, 3)]
    [InlineData(10, 4)]
    [InlineData(14, 5)]
    public async Task A_cancel_in_a_round_keeps_what_passed_the_check(int at, int kept)
    {
        using var cancel = new CancellationTokenSource();
        var model = new Fake { Before = call => { if (call == at) cancel.Cancel(); } };
        var job = Store().Start(PackWith(12), "test:1b");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, model, cancel.Token));

        Assert.Equal(kept, job.Ready);
        Assert.False(job.Finished);
        var loaded = Store().Load()!;
        Assert.Equal((kept, 12, false, "test:1b"), (loaded.Ready, loaded.Total, loaded.Finished, loaded.Model));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9)]
    [InlineData(30)]
    [InlineData(70)]
    public async Task Going_on_after_a_cancel_asks_nothing_twice(int at)
    {
        using var cancel = new CancellationTokenSource();
        var first = new Fake { Before = call => { if (call == at) cancel.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Run(Store().Start(PackWith(12), "test:1b"), first, cancel.Token));
        var before = Store().Load()!.Ready;
        var done = Saved();

        var store = Store();
        var job = store.Load()!;
        // A new model starts its numbers again, so that the answers differ from the first one's.
        var n = 1000;
        var second = new Fake { Answer = (_, _) => $"Right {++n}" };
        second.Reply = statements => JsonSerializer.Serialize(new
        {
            questions = statements.Select((_, i) => Fake.Question(i + 1, $"Later {++n - 900}?", $"Right {n}")),
        });
        await Run(job, second);

        Assert.Null(store.LoadWarning);
        Assert.True(job.Finished);
        Assert.Equal(36, job.Ready);
        Assert.All(Saved(), s => Assert.Equal(3, s.Value));
        // Each statement is asked again only in the passes it has no question for.
        Assert.All(done, s => Assert.Equal(3 - s.Value, second.TimesAsked(s.Key)));
        Assert.Equal(36 - before, second.Writes.Sum(w => w.Statements.Count));
    }

    [Theory]
    [InlineData("connection")]
    [InlineData("status")]
    [InlineData("timeout")]
    [InlineData("json")]
    public async Task A_model_that_stops_answering_leaves_the_work_saved_and_nothing_marked_done(string kind)
    {
        Exception failure = kind switch
        {
            "connection" => new HttpRequestException("The connection to Ollama failed."),
            "status" => new HttpRequestException("Ollama answered 500: out of memory", null,
                System.Net.HttpStatusCode.InternalServerError),
            "timeout" => new TaskCanceledException("timed out"),
            _ => new JsonException("broken"),
        };
        var model = new Fake { Before = call => { if (call >= 14) throw failure; } };
        var job = Store().Start(PackWith(12), "test:1b");

        var thrown = await Assert.ThrowsAsync<QuestionJobException>(() => Run(job, model));

        Assert.Same(failure, thrown.InnerException);
        Assert.StartsWith("Ollama stopped answering. The work so far is saved and can be continued.", thrown.Message);
        Assert.EndsWith(kind == "status" ? "out of memory" : "Check that Ollama is running.", thrown.Message);
        var loaded = Store().Load()!;
        Assert.Equal((5, false), (loaded.Ready, loaded.Finished));
        Assert.Empty(loaded.Without);

        await Run(loaded, new Fake { Answer = (_, n) => $"Right {n + 100}" });

        Assert.True(loaded.Finished);
        Assert.Equal(36, loaded.Ready);
        Assert.Empty(loaded.Without);
    }

    [Fact]
    public async Task A_cancel_before_the_start_calls_nothing()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var model = new Fake();
        var job = Store().Start(PackWith(4), "test:1b");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, model, cancel.Token));

        Assert.Equal(0, model.Calls);
        Assert.NotNull(Store().Load());
    }

    [Fact]
    public async Task A_finished_job_stays_finished_and_asks_nothing_more()
    {
        await Run(Store().Start(PackWith(5), "test:1b"), new Fake());

        var job = Store().Load()!;
        var model = new Fake();
        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal((15, 0), (job.Ready, model.Calls));
    }

    [Fact]
    public async Task Progress_is_told_before_the_first_round_and_after_each_one()
    {
        var told = new List<JobProgress>();
        var job = Store().Start(PackWith(10), "test:1b");

        await Run(job, new Fake(), report: new Sync(told.Add));

        Assert.Equal(10, told.Count);
        Assert.Equal(new JobProgress(1, 0, 10, 0, 300, "Topic 0", 0), told[0]);
        Assert.Equal(new JobProgress(3, 10, 10, 30, 300, "Topic 0", 0), told[^1]);
        Assert.Equal([0, 4, 8, 10], told.Where(p => p.Pass == 1).Select(p => p.Done));
    }

    [Fact]
    public async Task A_later_pass_lists_what_was_asked_and_image_lines_go_without_their_file_names()
    {
        var pack = PackWith(3);
        pack.Topics.Single().Notes.Append("\n\n![A diagram of zones](img/secret-name.png)\n");
        var model = new Fake();
        var job = Store().Start(pack, "test:1b");

        await Run(job, model);

        Assert.All(model.Writes, w => Assert.Contains("[Image: A diagram of zones]", w.Prompt));
        Assert.All(model.Writes, w => Assert.DoesNotContain("secret-name", w.Prompt));
        Assert.Equal(3, job.Total);
        Assert.DoesNotContain("Already asked", model.Writes[0].Prompt);
        Assert.Contains("Already asked", model.Writes[^1].Prompt);
    }

    // ---- The files of the job ----

    private static byte[] Png(string content) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.UTF8.GetBytes(content)];

    private static Pack PictureParsed(Dictionary<string, byte[]> files) => ResearchParser.Parse(
        "# Pictures\n\nAn introduction.\n\n## Area (60%)\n### Zones\nA region has three availability zones in it.\n\n" +
        "![A map](img/map.png)\n\n#### Q: Which one is shown?\n![The chart](img/chart.png)\n- [x] Yes\n- [ ] No\n" +
        "  - Because.\n> Shown.\nBattery: Battery 2\n",
        images: files.GetValueOrDefault);

    private static Dictionary<string, byte[]> Files() =>
        new() { ["img/map.png"] = Png("map"), ["img/chart.png"] = Png("chart") };

    [Fact]
    public async Task A_pack_with_images_survives_a_restart_and_is_finished_unchanged()
    {
        var files = Files();
        var original = PictureParsed(files);
        Store().Start(original, "test:1b");
        files.Clear();

        var store = Store();
        var job = store.Load()!;
        await Run(job, new Fake());
        var finished = job.Finish(new Random(1));
        var (extension, data) = PackFile.Write(finished);

        Assert.Null(store.LoadWarning);
        Assert.Equal(".zip", extension);
        var back = QuestionJobTests.Unzip(data);
        Assert.Equal(Png("map"), back.ReadImage(back.Topics.Single().Images.Single())!.Bytes);
        var old = back.Questions.Single(q => q.WrittenBy.Length == 0);
        Assert.Equal(original.Questions.Single().Id, old.Id);
        Assert.Equal(Png("chart"), back.ReadImage(old.Images.Single())!.Bytes);
        Assert.Equal(finished.Questions.Select(q => q.Id), back.Questions.Select(q => q.Id));
    }

    private static Pack Unzip(byte[] data)
    {
        var files = new Dictionary<string, byte[]>();
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            var bytes = new MemoryStream();
            using (var stream = entry.Open()) stream.CopyTo(bytes);
            files[entry.FullName] = bytes.ToArray();
        }
        return ResearchParser.Parse(Encoding.UTF8.GetString(files["pack.md"]), images: files.GetValueOrDefault);
    }

    [Fact]
    public async Task Finish_keeps_the_original_and_numbers_the_batteries_after_those_there()
    {
        var original = PackWith(150);
        original.Intro = "Sources.";
        var written = new Question
        {
            Domain = "Only",
            Topic = "Topic 0",
            Text = "An old question?",
            Options = [new("Yes", true), new("No", false, "It is not so.")],
            Explanation = "An explanation of its own about old things.",
            Battery = "Battery 7",
            Source = QuestionSource.Written,
        };
        original.Topics.Single().Questions.Add(written);
        var job = Store().Start(original, "test:1b");
        await Run(job, new Fake());

        var finished = job.Finish(new Random(1));

        Assert.Equal(original.Intro, finished.Intro);
        Assert.Equal(original.Topics.Single().Notes.ToString(),
            finished.Topics.Single().Notes.ToString().ReplaceLineEndings("\n").TrimEnd('\n'));
        var old = finished.Questions.First();
        Assert.Equal((written.Id, written.Battery, written.Explanation), (old.Id, old.Battery, old.Explanation));
        Assert.Equal(written.Options, old.Options);
        Assert.Equal(original.Questions.Count() + job.Ready, finished.Questions.Count());
        Assert.Equal(["Battery 7", "Battery 8", "Battery 9", "Battery 10"], finished.Batteries);
        Assert.All(Made(finished), q => Assert.Equal(QuestionSource.Written, ReadBack(finished, q).Source));
        Assert.All(Made(finished), q => Assert.Equal(q.Id, ReadBack(finished, q).Id));

        // Finishing leaves the job as it was.
        Assert.Equal(finished.Questions.Count(), job.Finish(new Random(2)).Questions.Count());
        Assert.Equal(job.Ready, Store().Load()!.Ready);
    }

    private Pack? readBack;

    private Question ReadBack(Pack finished, Question question)
    {
        readBack ??= ResearchParser.Parse(Encoding.UTF8.GetString(PackFile.Write(finished).Data));
        return readBack.Questions.Single(q => q.Text == question.Text);
    }

    [Theory]
    [InlineData("**Bold** and `code`", "> A quoted answer")]
    [InlineData("- a dash first", "[x] a box first")]
    [InlineData("Written by: someone", "Battery: Battery 99")]
    [InlineData("#### Q: not a heading", "  spaces   and\nbreaks  ")]
    public async Task Awkward_text_from_the_model_keeps_its_id_in_the_finished_pack(string correct, string wrong)
    {
        var model = new Fake
        {
            Reply = _ => JsonSerializer.Serialize(new
            {
                questions = new[]
                {
                    Fake.Question(1, "#### Q: Q: What is\nodd?", "Right " + correct, wrong, "Wrong two", "Wrong three"),
                },
            }),
        };
        var job = Store().Start(PackWith(1), "test:1b");
        await Run(job, model);
        var finished = job.Finish(new Random(1));

        var back = ResearchParser.Parse(Encoding.UTF8.GetString(PackFile.Write(finished).Data));

        Assert.NotEmpty(finished.Questions);
        Assert.Equal(finished.Questions.Select(q => q.Id), back.Questions.Select(q => q.Id));
        Assert.All(back.Questions, q => Assert.Equal(4, q.Options.Count));
        Assert.Empty(back.Warnings);
    }

    // ---- The store ----

    [Fact]
    public void Nothing_is_loaded_and_nothing_is_warned_of_without_a_job()
    {
        var store = Store();

        Assert.Null(store.Load());
        Assert.Null(store.LoadWarning);
        store.Delete();
    }

    private static readonly string[] JobFiles =
        ["question-job.json", "question-job.json.tmp", "question-job.pack", "question-job.pack.tmp"];

    private Dictionary<string, byte[]> Snapshot() => JobFiles
        .Where(f => File.Exists(Path.Combine(root, "data", f)))
        .ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(root, "data", f)));

    private void Put(Dictionary<string, byte[]> files)
    {
        Store().Delete();
        Directory.CreateDirectory(Path.Combine(root, "data"));
        foreach (var (name, data) in files) File.WriteAllBytes(Path.Combine(root, "data", name), data);
    }

    /// <summary>The files as a kill would leave them after each file operation of a start over an old job.</summary>
    [Fact]
    public async Task A_kill_during_a_start_leaves_no_job_or_a_whole_one()
    {
        await Run(Store().Start(PackWith(5), "old:1b"), new Fake());
        var old = Snapshot();
        Store().Start(PackWith(8), "new:1b");
        var made = Snapshot();
        var (state, pack) = (made["question-job.json"], made["question-job.pack"]);
        byte[] Half(byte[] data) => data[..(data.Length / 2)];

        List<Dictionary<string, byte[]>> stages =
        [
            old,
            // The old files go one by one.
            new() { ["question-job.pack"] = old["question-job.pack"] },
            new(),
            new() { ["question-job.pack.tmp"] = Half(pack) },
            new() { ["question-job.pack.tmp"] = pack },
            new() { ["question-job.pack"] = pack },
            new() { ["question-job.pack"] = pack, ["question-job.json.tmp"] = Half(state) },
            new() { ["question-job.pack"] = pack, ["question-job.json.tmp"] = state },
            made,
        ];

        foreach (var (i, files) in stages.Index())
        {
            Put(files);
            var store = Store();
            var job = store.Load();

            Assert.Null(store.LoadWarning);
            if (i == 0) Assert.Equal((5, 15, "old:1b"), (job!.Total, job.Ready, job.Model));
            else if (i == stages.Count - 1) Assert.Equal((8, 0, "new:1b"), (job!.Total, job.Ready, job.Model));
            else Assert.Null(job);

            // A new job can always be started on what was left.
            store.Start(PackWith(3), "next:1b");
            Assert.Equal(3, Store().Load()!.Total);
        }
    }

    [Fact]
    public async Task A_kill_during_a_save_leaves_the_job_as_it_was()
    {
        await Run(Store().Start(PackWith(5), "test:1b"), new Fake());
        var files = Snapshot();
        files["question-job.json.tmp"] = files["question-job.json"][..50];
        Put(files);

        var store = Store();
        var job = store.Load()!;

        Assert.Null(store.LoadWarning);
        Assert.Equal((5, 15), (job.Total, job.Ready));
    }

    private void AssertBackedUp(QuestionJobStore store, byte[] state)
    {
        Assert.Null(store.Load());
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(root, "data"), "*.bak"));
        Assert.Equal($"The saved question job could not be read and was saved as {backup}.", store.LoadWarning);
        Assert.Equal(state, File.ReadAllBytes(backup));
        Assert.False(File.Exists(JobFile));
        Assert.False(File.Exists(PackCopy));

        // The warning is told once, and a new job leaves the backup.
        Assert.Null(store.Load());
        Assert.Null(store.LoadWarning);
        store.Start(PackWith(3), "test:1b");
        store.Delete();
        Assert.Equal(state, File.ReadAllBytes(backup));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("cut off")]
    [InlineData("garbage")]
    [InlineData("null")]
    [InlineData("list")]
    [InlineData("no parts")]
    [InlineData("null part")]
    [InlineData("null statement")]
    [InlineData("older version")]
    [InlineData("newer version")]
    [InlineData("version as text")]
    public void A_state_that_cannot_be_used_is_backed_up_and_reported(string kind)
    {
        Store().Start(PackWith(3), "test:1b");
        var good = File.ReadAllText(JobFile);
        var version = Regex.Match(good, "\"Version\":(\\d+)");
        var number = int.Parse(version.Groups[1].Value);
        var text = kind switch
        {
            "empty" => "",
            "cut off" => good[..(good.Length / 2)],
            "garbage" => "\0\0\0 not a job",
            "null" => "null",
            "list" => "[1,2]",
            "no parts" => good.Replace("\"Parts\":[", "\"Parts\":null,\"Old\":["),
            "null part" => good.Replace("\"Parts\":[", "\"Parts\":[null,"),
            "null statement" => good.Replace("\"Statements\":[", "\"Statements\":[null,"),
            "older version" => good.Replace(version.Value, $"\"Version\":{number - 1}"),
            "newer version" => good.Replace(version.Value, $"\"Version\":{number + 1}"),
            _ => good.Replace(version.Value, $"\"Version\":\"{number}\""),
        };
        Assert.NotEqual(good, text);
        File.WriteAllText(JobFile, text);

        AssertBackedUp(Store(), Encoding.UTF8.GetBytes(text));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("cut off")]
    public void A_job_whose_pack_file_is_not_the_one_it_started_with_is_backed_up(string kind)
    {
        Store().Start(PackWith(3), "test:1b");
        var state = File.ReadAllBytes(JobFile);
        if (kind == "missing") File.Delete(PackCopy);
        else if (kind == "changed") File.AppendAllText(PackCopy, " ");
        else File.WriteAllBytes(PackCopy, File.ReadAllBytes(PackCopy)[..20]);

        AssertBackedUp(Store(), state);

        if (kind != "missing")
            Assert.Single(Directory.GetFiles(Path.Combine(root, "data"), "*.pack"));
    }

    [Theory]
    [InlineData(99)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task A_pass_number_out_of_range_does_not_crash(int pass)
    {
        Store().Start(PackWith(3), "test:1b");
        File.WriteAllText(JobFile, File.ReadAllText(JobFile).Replace("\"Pass\":1", $"\"Pass\":{pass}"));

        var job = Store().Load()!;
        await Run(job, new Fake());

        Assert.True(job.Finished);
    }

    [Fact]
    public async Task A_missing_image_refuses_the_start_and_keeps_the_earlier_job()
    {
        await Run(Store().Start(PackWith(5), "test:1b"), new Fake());
        var files = Files();
        var pack = PictureParsed(files);
        files.Remove("img/map.png");

        Assert.Throws<InvalidDataException>(() => Store().Start(pack, "test:1b"));

        Assert.Equal(15, Store().Load()!.Ready);
    }

    [Fact]
    public void Delete_takes_the_job_and_its_pack_away()
    {
        Store().Start(PackWith(3), "test:1b");

        Store().Delete();

        Assert.Empty(Directory.GetFiles(Path.Combine(root, "data")));
        Assert.Null(Store().Load());
    }
}
