using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>The pass of the question job that asks about the images in the notes, with made-up models.</summary>
public sealed partial class ImageQuestionTests : IDisposable
{
    private const string Eyes = "eyes:1b";

    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-images-").FullName;
    private readonly Dictionary<string, byte[]> files = [];

    public void Dispose() => Directory.Delete(root, true);

    private string JobFile => Path.Combine(root, "data", "question-job.json");

    private QuestionJobStore Store() => new(JobFile);

    /// <summary>A png as far as the file check looks, told apart by its number.</summary>
    private static byte[] Png(int number) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)number];

    private static byte[] Svg => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");

    private PackImage Image(int number, string description = "A chart", bool svg = false)
    {
        var bytes = svg ? Svg : Png(number);
        var file = $"images/{number}{(svg ? ".svg" : ".png")}";
        files[file] = bytes;
        return new PackImage(file, description, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static Topic TopicWith(string name, params PackImage[] images)
    {
        var topic = new Topic { Name = name };
        topic.Notes.Append($"- The notes of {name} say something long enough to be a statement\n");
        foreach (var image in images)
        {
            topic.Notes.Append($"\n![{image.Description}]({image.File})\nImage source: https://example.org/secret-{name}\n");
            topic.Images.Add(image);
        }
        return topic;
    }

    private Pack PackOf(params Topic[] topics)
    {
        var domain = new Domain { Name = "Only" };
        domain.Topics.AddRange(topics);
        var pack = new Pack { Title = "Charts", ImageSource = files.GetValueOrDefault };
        pack.Domains.Add(domain);
        return pack;
    }

    private sealed record Call(string Prompt, byte[][] Images, string? Model)
    {
        public bool Writes => Prompt.StartsWith("Write ");
        public bool Sorts => Prompt.StartsWith("A multiple choice question about the image:");
        public bool AnswersFreely => Images.Length > 0 && Prompt.StartsWith("Question: ");
        public bool Compares => Prompt.Contains("Someone answered: ");
        public bool Picks => Images.Length > 0 && Prompt.StartsWith("Notes:");
        public bool Guesses => Images.Length == 0 && Prompt.StartsWith("Notes:");
    }

    /// <summary>Writes new image questions each time, and agrees with them when it is given the image.</summary>
    private sealed partial class Fake : ILanguageModel
    {
        private int written;
        /// <summary>The calls that had a model named, which are the ones of the image pass.</summary>
        public List<Call> Calls { get; } = [];
        public string? Sees { get; set; } = Eyes;
        public bool Answers { get; set; } = true;
        /// <summary>Called before every answer of the image pass.</summary>
        public Action<Call>? Before { get; set; }
        /// <summary>The right answer of the question with this number.</summary>
        public Func<int, string> Right { get; set; } = n => $"Right {n}";
        public Func<int, string> Text { get; set; } = n => $"In the chart of item {n}, which part is largest?";
        /// <summary>How many writing calls give questions.</summary>
        public int Gives { get; set; } = int.MaxValue;
        /// <summary>Whether the check with the image agrees, told which time it is asked from 1.</summary>
        public Func<int, bool> Agrees { get; set; } = _ => true;
        public bool RightWithoutImage { get; set; }
        /// <summary>Told which guess without the image it is, from 1. Overrides <see cref="RightWithoutImage"/>.
        /// </summary>
        public Func<int, bool>? GuessesRight { get; set; }
        /// <summary>What the question is sorted as.</summary>
        public bool Shade { get; set; }
        public bool Place { get; set; }
        public bool Estimated { get; set; }
        /// <summary>The answer given without the options, and whether it is the same as the marked one.</summary>
        public string Freely { get; set; } = "What it shows";
        public bool Same { get; set; } = true;
        private int guesses;
        public bool Facts { get; set; } = true;
        /// <summary>Whether the check also calls another option right.</summary>
        public bool TwoRight { get; set; }
        private int checks;

        [GeneratedRegex(@"^Write (\d+) ")]
        private static partial Regex Wanted();

        public Task<string?> ImageModelAsync(CancellationToken cancel) => Task.FromResult(Sees);

        public Task<bool> AnswersAsync(CancellationToken cancel) => Task.FromResult(Answers);

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!prompt.StartsWith("Write ")) return Task.FromResult(Agree(prompt, true));
            var statements = Regex.Matches(prompt[prompt.LastIndexOf("Statements:", StringComparison.Ordinal)..],
                @"^\d+\. ", RegexOptions.Multiline).Count;
            var reply = JsonSerializer.Serialize(new
            {
                questions = Enumerable.Range(1, statements)
                    .Select(i => { var n = ++written; return Question(i, $"Text question {n}?", $"Right {n}"); }),
            });
            // The pass that asks by name wants one.
            var node = JsonNode.Parse(reply)!;
            foreach (var q in node["questions"]!.AsArray()) q!["name"] = q["question"]!.GetValue<string>().TrimEnd('?');
            return Task.FromResult(node.ToJsonString());
        }

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature,
            IReadOnlyList<byte[]> images, string? model, CancellationToken cancel)
        {
            if (model is null) return CompleteAsync(system, prompt, schema, temperature, cancel);
            var call = new Call(prompt.ReplaceLineEndings("\n"), [.. images], model);
            Calls.Add(call);
            Before?.Invoke(call);
            cancel.ThrowIfCancellationRequested();
            if (call.Writes)
            {
                var count = Gives-- > 0 ? int.Parse(Wanted().Match(prompt).Groups[1].Value) : 0;
                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    shows = "A chart",
                    facts = Facts,
                    questions = Enumerable.Range(0, count)
                        .Select(_ => { var n = ++written; return Question(0, Text(n), Right(n)); }),
                }));
            }
            if (call.Sorts)
                return Task.FromResult(call.Prompt.Contains("\"estimate\"")
                    ? JsonSerializer.Serialize(new { estimate = Estimated })
                    : JsonSerializer.Serialize(new { shade = Shade, place = Place }));
            if (call.AnswersFreely)
                return Task.FromResult(JsonSerializer.Serialize(new { seen = "s", answer = Freely }));
            var agrees = call.Compares ? Same
                : call.Picks ? Agrees(++checks)
                : GuessesRight?.Invoke(++guesses) ?? RightWithoutImage;
            var reply = JsonNode.Parse(Agree(call.Prompt, agrees))!;
            if (TwoRight && images.Count > 0)
            {
                var other = reply["answer"]!.GetValue<int>() % 4 + 1;
                reply["options"] = new JsonArray(new JsonObject { ["number"] = other, ["correct"] = true });
            }
            return Task.FromResult(reply.ToJsonString());
        }

        private static object Question(int statement, string question, string correct) => new
        {
            statement,
            question,
            correct,
            explanation = "It can be seen.",
            wrong = new[] { "Wrong one", "Wrong two", "Wrong three" }.Select(t => new { text = t, why = "No." }),
        };

        private static string Agree(string prompt, bool agrees)
        {
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var at = lines.FindIndex(l => l.StartsWith("Question: "));
            var right = lines.Skip(at + 1).SkipWhile(l => !Regex.IsMatch(l, @"^\d\) "))
                .TakeWhile(l => Regex.IsMatch(l, @"^\d\) "))
                .FirstOrDefault(l => !l.Contains("Wrong"));
            return JsonSerializer.Serialize(new
            {
                quote = lines.Take(at).MaxBy(l => l.Length),
                seen = "s",
                reason = "r",
                answer = agrees && right is not null ? right[0] - '0' : 0,
            });
        }

        public IEnumerable<Call> Writes => Calls.Where(c => c.Writes);
    }

    private sealed class Sync(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }

    private static Task Run(QuestionJob job, ILanguageModel model, CancellationToken cancel = default,
        IProgress<JobProgress>? report = null) => job.RunAsync(model, new Random(3), report, cancel);

    private static List<Question> Made(Pack finished) => finished.Questions.Where(q => q.Images.Count > 0).ToList();

    private static void ApproveAll(QuestionJob job)
    {
        foreach (var question in job.FromImages) job.Approve(question);
    }

    [Fact]
    public async Task An_image_gets_four_questions_and_is_sent_when_writing_and_when_checking()
    {
        var model = new Fake();
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal((1, 0, 0, 4), (job.ImagesTotal, job.ImagesWaiting, job.ImagesWithout, job.ImageQuestions));
        Assert.Equal(Eyes, job.ImageModel);
        Assert.All(model.Calls, c => Assert.Equal(Eyes, c.Model));
        Assert.Equal(2, model.Writes.Count());
        Assert.All(model.Writes, c => Assert.Equal(Png(1), Assert.Single(c.Images)));
        // Each question: sorted, answered without options and picked twice with the image. The free answer is
        // compared, and one wrong guess without the image is enough.
        Assert.Equal(8, model.Calls.Count(c => c.Sorts && c.Images.Length == 1));
        Assert.Equal(4, model.Calls.Count(c => c.AnswersFreely));
        Assert.Equal(4, model.Calls.Count(c => c.Compares && c.Images.Length == 0));
        Assert.Equal(8, model.Calls.Count(c => c.Picks));
        Assert.Equal(4, model.Calls.Count(c => c.Guesses));
        Assert.All(model.Calls.Where(c => c.Writes || c.Picks || c.Guesses),
            c => Assert.Contains("[This image: A chart]", c.Prompt));
        // What could lead the answer is not given.
        Assert.All(model.Calls.Where(c => c.AnswersFreely), c => Assert.DoesNotContain("Right ", c.Prompt));
        Assert.All(model.Calls, c => Assert.DoesNotContain("secret", c.Prompt));
        Assert.Contains("Already asked", model.Writes.Last().Prompt);
        ApproveAll(job);
        var made = Made(job.Finish(new Random(1)));
        Assert.Equal(4, made.Count);
        Assert.All(made, q => Assert.Equal(Eyes, q.WrittenBy));
    }

    [Fact]
    public async Task The_rounds_end_when_two_in_a_row_give_nothing_new()
    {
        var model = new Fake { Gives = 1 };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(2, job.ImageQuestions);
        Assert.Equal(3, model.Writes.Count());
    }

    [Fact]
    public async Task An_image_whose_first_round_gives_nothing_gets_one_more()
    {
        var model = new Fake();
        // The first two drafts fail the first pick, the next ones pass.
        model.Agrees = n => n > 2;
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(4, job.ImageQuestions);
        Assert.Equal(3, model.Writes.Count());
    }

    [Fact]
    public async Task A_question_guessed_right_only_once_without_the_image_is_kept()
    {
        var model = new Fake { GuessesRight = n => n % 2 == 1, Gives = 1 };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(2, job.ImageQuestions);
        Assert.Equal(4, model.Calls.Count(c => c.Guesses));
    }

    [Theory]
    [InlineData("shade")]
    [InlineData("place")]
    [InlineData("estimate")]
    [InlineData("unknown")]
    [InlineData("other")]
    public async Task A_question_is_dropped_before_the_picks(string failure)
    {
        var model = new Fake
        {
            Shade = failure == "shade",
            Place = failure == "place",
            Estimated = failure == "estimate",
            Freely = failure == "unknown" ? " " : "What it shows",
            Same = failure != "other",
        };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(0, job.ImageQuestions);
        Assert.DoesNotContain(model.Calls, c => c.Picks || c.Guesses);
    }

    [Theory]
    // The first check, the second, and the guesses without the image that both get it right.
    [InlineData("first")]
    [InlineData("second")]
    [InlineData("notes")]
    public async Task A_question_that_fails_the_check_is_thrown_away(string failure)
    {
        var model = new Fake
        {
            Agrees = n => failure switch { "first" => false, "second" => n % 2 == 1, _ => true },
            RightWithoutImage = failure == "notes",
        };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal(0, job.ImageQuestions);
        Assert.Equal(1, job.ImagesWithout);
    }

    [Fact]
    public async Task A_question_with_a_second_right_option_is_thrown_away()
    {
        var model = new Fake { TwoRight = true };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(0, job.ImageQuestions);
    }

    [Theory]
    [InlineData("In the image above, which part is largest?")]
    [InlineData("Which part is largest in this picture?")]
    [InlineData("According to the chart below, which part is largest?")]
    [InlineData("Approximately how large is the part in the chart of sales?")]
    public async Task A_question_that_points_at_the_picture_or_asks_for_a_guess_is_not_kept(string text)
    {
        var model = new Fake { Text = _ => text };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(0, job.ImageQuestions);
    }

    [Fact]
    public async Task An_image_the_model_finds_nothing_to_learn_from_gets_no_question()
    {
        var model = new Fake { Facts = false };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal((0, 1), (job.ImageQuestions, job.ImagesWithout));
        Assert.Single(model.Calls);
    }

    [Fact]
    public async Task The_same_question_is_kept_once_on_an_image()
    {
        var model = new Fake { Right = _ => "North", Text = _ => "In the chart of sales, which region is largest?" };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Run(job, model);

        Assert.Equal(1, job.ImageQuestions);
    }

    [Fact]
    public async Task A_description_that_holds_the_answer_is_replaced()
    {
        var model = new Fake { Right = _ => "North", Gives = 1 };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1, "Sales peak in the north, 2024"))), "test:1b");

        await Run(job, model);

        ApproveAll(job);
        var made = Made(job.Finish(new Random(1)));
        Assert.NotEmpty(made);
        Assert.All(made, q => Assert.Equal("Image", Assert.Single(q.Images).Description));
    }

    [Fact]
    public async Task Without_a_model_that_sees_the_text_is_done_and_the_images_wait()
    {
        var model = new Fake { Sees = null };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1)), TopicWith("Cost", Image(2))), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Empty(model.Calls);
        Assert.True(job.Ready > 0);
        Assert.Equal((2, 2, 0, ""), (job.ImagesTotal, job.ImagesWaiting, job.ImageQuestions, job.ImageModel));
        var (extension, data) = PackFile.Write(job.Finish(new Random(1)));
        Assert.Equal(".zip", extension);
        Assert.NotEmpty(data);

        // Loaded again, with a model that can see by now.
        var loaded = Store().Load()!;
        Assert.True(loaded.Finished);
        var textQuestions = loaded.Ready;
        model.Sees = Eyes;
        loaded.AddImagePass();
        Assert.False(loaded.Finished);
        await Run(loaded, model);

        Assert.True(loaded.Finished);
        Assert.Equal((0, 8, textQuestions + 8), (loaded.ImagesWaiting, loaded.ImageQuestions, loaded.Ready));
        Assert.All(model.Calls, c => Assert.Equal(Eyes, c.Model));
    }

    [Fact]
    public async Task A_stop_in_the_image_pass_is_continued_where_it_was()
    {
        using var cancel = new CancellationTokenSource();
        var model = new Fake();
        model.Before = call => { if (call.Images.Length > 0 && call.Images[0][^1] == 2) cancel.Cancel(); };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1), Image(2))), "test:1b");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, model, cancel.Token));

        var loaded = Store().Load()!;
        Assert.False(loaded.Finished);
        Assert.Equal((1, 4), (loaded.ImagesWaiting, loaded.ImageQuestions));
        var again = new Fake();
        var news = new List<JobProgress>();
        await Run(loaded, again, report: new Sync(news.Add));

        Assert.Equal(8, loaded.ImageQuestions);
        Assert.All(again.Calls.Where(c => c.Images.Length > 0), c => Assert.Equal(2, c.Images[0][^1]));
        Assert.All(news, n => Assert.True(n.InImages));
        Assert.Equal((2, 2, 8, Eyes), (news[^1].ImagesDone, news[^1].ImagesTotal, news[^1].ImageQuestions, news[^1].ImageModel));
    }

    [Fact]
    public async Task No_answer_from_Ollama_on_a_resume_is_not_taken_for_no_model()
    {
        using var cancel = new CancellationTokenSource();
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Run(job, new Fake { Before = _ => cancel.Cancel() }, cancel.Token));

        await Assert.ThrowsAsync<QuestionJobException>(() => Run(job, new Fake { Sees = null, Answers = false }));

        Assert.False(job.Finished);
        Assert.Equal(1, job.ImagesWaiting);
    }

    [Fact]
    public async Task An_svg_is_skipped_and_counted()
    {
        var model = new Fake();
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1, svg: true), Image(2))), "test:1b");

        await Run(job, model);

        Assert.Equal((2, 0, 0, 4), (job.ImagesTotal, job.ImagesWaiting, job.ImagesWithout, job.ImageQuestions));
        Assert.Contains("SVG", Assert.Single(job.ImagesUnused).Reason);
        Assert.All(model.Calls.Where(c => c.Images.Length > 0), c => Assert.Equal(2, c.Images[0][^1]));
    }

    [Fact]
    public async Task An_error_on_one_image_does_not_stop_the_job()
    {
        var model = new Fake
        {
            Before = call =>
            {
                if (call.Images.Length > 0 && call.Images[0][^1] == 1)
                    throw new HttpRequestException("Ollama answered 500", null, HttpStatusCode.InternalServerError);
            },
        };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1), Image(2))), "test:1b");

        await Run(job, model);

        Assert.True(job.Finished);
        Assert.Equal(4, job.ImageQuestions);
        Assert.Single(job.ImagesUnused);
    }

    [Fact]
    public async Task Ollama_stopping_in_the_image_pass_stops_the_job_for_later()
    {
        var model = new Fake { Before = _ => throw new HttpRequestException("refused") };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");

        await Assert.ThrowsAsync<QuestionJobException>(() => Run(job, model));

        Assert.False(job.Finished);
        Assert.Equal(1, job.ImagesWaiting);
        Assert.Empty(job.ImagesUnused);
        await Run(job, new Fake());
        Assert.Equal(4, job.ImageQuestions);
    }

    [Fact]
    public async Task Parts_without_questions_get_no_image_questions_and_a_shared_image_is_asked_about_once()
    {
        var shared = Image(1);
        var none = TopicWith("None", Image(2));
        none.NoQuestions = true;
        var pack = PackOf(none, TopicWith("Left", Image(3), shared), TopicWith("First", shared), TopicWith("Second", shared));
        var job = Store().Start(pack, "test:1b", ["Left"]);

        await Run(job, new Fake());

        Assert.Equal(1, job.ImagesTotal);
        ApproveAll(job);
        var made = Made(job.Finish(new Random(1)));
        Assert.Equal(4, made.Count);
        Assert.All(made, q => Assert.Equal("First", q.Topic));
    }

    [Fact]
    public async Task The_images_are_there_after_a_zip_round_trip_and_divided_over_the_batteries()
    {
        var images = Enumerable.Range(1, 40).Select(n => Image(n)).ToArray();
        var job = Store().Start(PackOf(TopicWith("Sales", images)), "test:1b");
        await Run(job, new Fake());

        ApproveAll(job);
        var finished = job.Finish(new Random(1));
        var (_, data) = PackFile.Write(finished);
        var library = new PackLibrary(Path.Combine(root, "built-in"), Path.Combine(root, "packs"));
        library.Import("Charts.zip", data);
        var loaded = Assert.Single(library.Load());

        var made = Made(loaded);
        Assert.Equal(160, made.Count);
        Assert.Equal(Made(finished).Select(q => q.Id).Order(), made.Select(q => q.Id).Order());
        Assert.All(made, q => Assert.NotNull(loaded.ReadImage(Assert.Single(q.Images))));
        var sizes = made.GroupBy(q => q.Battery).Select(g => g.Count()).ToList();
        Assert.Equal(2, sizes.Count);
        Assert.True(sizes.Max() - sizes.Min() <= 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_job_from_before_opens_and_a_finished_one_stays_finished(bool finished)
    {
        var model = new Fake { Sees = null };
        var job = Store().Start(PackOf(TopicWith("Sales", Image(1))), "test:1b");
        if (finished) await Run(job, model);
        var saved = JsonNode.Parse(File.ReadAllText(JobFile))!.AsObject();
        Assert.True(saved.Remove("Images"));
        Assert.True(saved.Remove("TextDone"));
        Assert.True(saved.Remove("ImageModel"));
        File.WriteAllText(JobFile, saved.ToJsonString());

        var loaded = Store().Load()!;

        Assert.Equal(finished, loaded.Finished);
        Assert.Equal((1, 1), (loaded.ImagesTotal, loaded.ImagesWaiting));
        model.Sees = Eyes;
        loaded.AddImagePass();
        await Run(loaded, model);
        Assert.Equal(4, loaded.ImageQuestions);
    }
}
