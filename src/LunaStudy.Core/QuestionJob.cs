using System.Text.Json;

namespace LunaStudy.Core;

/// <param name="Pass">Which time through the notes this is, from 1.</param>
/// <param name="Done">Statements finished in this pass.</param>
/// <param name="Total">Statements of all the notes.</param>
/// <param name="Ready">New questions so far.</param>
/// <param name="Topic">The topic being worked on.</param>
/// <param name="Without">Statements that have been asked about and never gave a question.</param>
public sealed record JobProgress(int Pass, int Done, int Total, int Ready, int Target, string Topic, int Without)
{
    /// <summary>Whether the text passes are over and images are being asked about.</summary>
    public bool InImages { get; init; }
    public int ImagesDone { get; init; }
    public int ImagesTotal { get; init; }
    public int ImageQuestions { get; init; }
    /// <summary>The model that is given the images, or empty before one has been.</summary>
    public string ImageModel { get; init; } = "";
}

/// <summary>An image no question could be asked for, and why.</summary>
public sealed record UnusedImage(string Topic, string Description, string Reason);

/// <summary>What the user has said about a question made from an image. Only an approved one gets into the pack.
/// </summary>
public enum ReviewState { Waiting, Approved, Dropped }

/// <summary>A statement of the notes, as <see cref="StatementSplitter"/> gives it.</summary>
public sealed record NoteStatement(string Topic, string Text);

/// <summary>What a question of a pass had as its right answer, and the name it asked about, if it did.</summary>
internal sealed record Given(string Name, string Answer);

/// <summary>A job stopped since the model did not answer. The message can be shown, and the work is saved.</summary>
public sealed class QuestionJobException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Makes a large pool of new questions from all the notes of a pack. The app goes through the notes itself,
/// statement by statement, one model call at a time, and saves after each round. Then it goes through the images
/// of the notes, with a model that can see them. Made and loaded by <see cref="QuestionJobStore"/>.
/// </summary>
public sealed class QuestionJob
{
    /// <summary>No new pass is started once there are this many new questions.</summary>
    public const int Target = 300;
    /// <summary>The most times a job goes through the notes.</summary>
    public static int MaxPasses => Kinds.Length;
    private const int PerRound = 4;
    private const int PerImage = 4;
    private const int PerImageRound = 2;
    /// <summary>The rounds in a row without a new question after which an image is left.</summary>
    private const int EmptyRounds = 2;
    internal const int PartSize = 2000;
    /// <summary>The times a statement is tried in a pass before it is left for the next.</summary>
    private const int Tries = 2;

    /// <summary>The kind of question each pass asks for, so that a statement gets different ones. The best practice
    /// comes first after the key points, since many notes give enough after two passes.</summary>
    private static readonly string[] Kinds =
    [
        "Ask for the key point of the statement directly: describe it and ask which name, term or thing it is, " +
        "with short options. Never ask which fact or which statement. No story.",
        "Write a short realistic scenario, a person or company with a need, in which the statement decides the answer.",
        "First give in \"name\" the name of the thing the statement is about, or the term or action if it names " +
        "nothing. Then ask what is true of it in a question of at most 14 words that contains that name, such as " +
        "\"What is <name> used for?\". Do not describe the thing in the question. The four options say what " +
        "something does, is for or is limited to, and none of them contains the name. No story.",
    ];
    /// <summary>The pass that asks about things by name.</summary>
    private const int NamedPass = 3;

    private readonly JobState state;
    private readonly byte[] packData;
    private readonly Action<JobState> save;
    private readonly Func<PackImage, ImageData?> readImage;
    /// <summary>The questions the pack had from the start.</summary>
    private readonly List<Question> existing;
    private (Question Question, ReviewState Before)? latest;

    internal QuestionJob(JobState state, byte[] packData, Pack pack, Action<JobState> save)
    {
        this.state = state;
        this.packData = packData;
        this.save = save;
        readImage = pack.ReadImage;
        existing = pack.Questions.ToList();
        Source = pack;
        Title = pack.Title;
        OwnBatteries = pack.Batteries;
    }

    /// <summary>The title of the pack the questions are made for.</summary>
    public string Title { get; }

    /// <summary>The batteries the pack had from the start.</summary>
    public IReadOnlyList<string> OwnBatteries { get; }

    /// <summary>The model that writes the questions, noted on each one. It can be changed before a run.</summary>
    public string Model
    {
        get => state.Model;
        set => state.Model = value;
    }

    /// <summary>Whether there is nothing more to do: all passes are made, or there are enough questions, and the
    /// images have been asked about or there is no model that can see them.</summary>
    public bool Finished => state.Finished;

    /// <summary>The topics that get no questions, as the user chose. They are in the notes all the same.</summary>
    public IReadOnlyList<string> LeftOut => state.LeftOut;

    /// <summary>The number of new questions.</summary>
    public int Ready => Statements.Sum(s => s.Questions.Count) + ImageQuestions;

    /// <summary>The number of different images in the notes of the topics that get questions.</summary>
    public int ImagesTotal => Images.Count;

    /// <summary>The images not yet asked about. When the job is <see cref="Finished"/> they were not used, since
    /// there was no model that could see them, and <see cref="AddImagePass"/> can take them up.</summary>
    public int ImagesWaiting => Images.Count(i => !i.Done);

    /// <summary>The images a model has looked at and given no question for.</summary>
    public int ImagesWithout => Images.Count(i => i.Done && i.Unusable is null && i.Questions.Count == 0);

    public IReadOnlyList<UnusedImage> ImagesUnused =>
        [.. Images.Where(i => i.Unusable is not null).Select(i => new UnusedImage(i.Topic, i.Description, i.Unusable!))];

    /// <summary>The questions made from images, whatever the user has said about them.</summary>
    public int ImageQuestions => Images.Sum(i => i.Questions.Count);

    /// <summary>Those of <see cref="ImageQuestions"/> the user has not yet approved or dropped.</summary>
    public int ToReview => ImageQuestions - Approved - Dropped;

    public int Approved => Images.Sum(i => i.Questions.Count(q => StateOf(i, q) == ReviewState.Approved));

    public int Dropped => Images.Sum(i => i.Questions.Count(q => StateOf(i, q) == ReviewState.Dropped));

    /// <summary>The new questions that <see cref="Finish"/> takes: those from text, and the approved ones from
    /// images.</summary>
    public int Usable => Ready - ImageQuestions + Approved;

    /// <summary>The questions made from images, in an order that stays.</summary>
    public IReadOnlyList<Question> FromImages => [.. Images.SelectMany(i => i.Questions)];

    /// <summary>The pack the job was started with, which has the images. Not to be changed.</summary>
    public Pack Source { get; }

    /// <summary>Whether there is a choice for <see cref="Undo"/> to take back.</summary>
    public bool CanUndo => latest is not null;

    /// <summary>Raised by each choice, so that a finished pack made before it can be told apart.</summary>
    internal int Choices { get; private set; }

    public ReviewState StateOf(Question question) => StateOf(ImageOf(question), question);

    // The three below save at once, and are not to be called while the job runs. A choice that cannot be saved
    // is not made.

    /// <exception cref="IOException">It could not be saved.</exception>
    /// <exception cref="UnauthorizedAccessException">It could not be saved.</exception>
    public void Approve(Question question) => Choose(question, ReviewState.Approved);

    /// <inheritdoc cref="Approve"/>
    public void Drop(Question question) => Choose(question, ReviewState.Dropped);

    /// <summary>Takes back the latest choice made since the job was loaded.</summary>
    /// <returns>The question it was about, or null if there was nothing to take back.</returns>
    /// <inheritdoc cref="Approve"/>
    public Question? Undo()
    {
        if (latest is not var (question, before)) return null;
        Set(question, before);
        latest = null;
        return question;
    }

    private void Choose(Question question, ReviewState choice)
    {
        var before = StateOf(question);
        if (before == choice) return;
        Set(question, choice);
        latest = (question, before);
    }

    private void Set(Question question, ReviewState choice)
    {
        var image = ImageOf(question);
        var before = StateOf(image, question);
        Put(choice);
        try
        {
            save(state);
        }
        catch
        {
            Put(before);
            throw;
        }
        Choices++;

        void Put(ReviewState value)
        {
            if (value == ReviewState.Waiting) image.Reviewed.Remove(question.Id);
            else image.Reviewed[question.Id] = value == ReviewState.Approved;
        }
    }

    private ImageState ImageOf(Question question) => Images.First(i => i.Questions.Contains(question));

    private static ReviewState StateOf(ImageState image, Question question) =>
        !image.Reviewed.TryGetValue(question.Id, out var approved) ? ReviewState.Waiting
        : approved ? ReviewState.Approved : ReviewState.Dropped;

    /// <summary>The model that was given the images, or empty if none has been.</summary>
    public string ImageModel => state.ImageModel ?? "";

    private List<ImageState> Images => state.Images!;

    /// <summary>Opens a finished job again for the images that were not used. Not to be called while it runs.
    /// </summary>
    public void AddImagePass()
    {
        if (!state.Finished || ImagesWaiting == 0) return;
        state.TextDone = true;
        state.Finished = false;
        save(state);
    }

    /// <summary>The number of statements in the notes.</summary>
    public int Total => state.Parts.Sum(p => p.Statements.Count);

    /// <summary>The number of statements not yet asked about at all.</summary>
    public int Unasked => state.Pass > 1 ? 0 : Statements.Count(s => !s.Done && s.Tries == 0);

    /// <summary>The statements that have been asked about and never gave a question.</summary>
    public IReadOnlyList<NoteStatement> Without =>
    [
        .. from part in state.Parts
           from statement in part.Statements
           where statement.Questions.Count == 0 && (state.Pass > 1 || statement.Done)
           select new NoteStatement(part.Topic, statement.Text),
    ];

    private IEnumerable<StatementState> Statements => state.Parts.SelectMany(p => p.Statements);

    /// <summary>Goes on from where the job is until it is <see cref="Finished"/>. A cancel or a failure keeps what
    /// is ready.</summary>
    /// <param name="model">Answers as <see cref="Model"/>.</param>
    /// <param name="report">Told before the first round and after each one.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    /// <exception cref="QuestionJobException">The model did not answer.</exception>
    public async Task RunAsync(
        ILanguageModel model, Random random, IProgress<JobProgress>? report = null,
        CancellationToken cancel = default)
    {
        var generator = new QuestionGenerator(model, state.Model);
        var first = true;
        string? imageModel = null;
        try
        {
            while (!state.Finished)
            {
                if (!state.TextDone)
                {
                    var part = state.Parts.FirstOrDefault(p => p.Statements.Any(s => !s.Done));
                    if (part is null)
                    {
                        EndPass();
                        save(state);
                        continue;
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (first) Report(part.Topic);
                    first = false;
                    await RoundAsync(generator, part, random, cancel);
                    save(state);
                    Report(part.Topic);
                    continue;
                }

                var image = Images.FirstOrDefault(i => !i.Done);
                if (image is null)
                {
                    state.Finished = true;
                    save(state);
                    continue;
                }
                cancel.ThrowIfCancellationRequested();
                if (imageModel is null)
                {
                    imageModel = await model.ImageModelAsync(cancel);
                    if (imageModel is null)
                    {
                        // After a text round it has just answered. Otherwise no model may mean no Ollama.
                        if (first && !await model.AnswersAsync(cancel)) throw new HttpRequestException("No answer.");
                        // The images wait for a model that can see them.
                        state.Finished = true;
                        save(state);
                        continue;
                    }
                    state.ImageModel = imageModel;
                    Report(image.Topic);
                }
                await ImageAsync(model, imageModel, image, random, cancel);
                save(state);
                Report(image.Topic);
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException
            || e is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            // Other messages come from .NET, which gives only a text key in a trimmed app.
            var reason = e is HttpRequestException { StatusCode: not null } ? e.Message : "Check that Ollama is running.";
            throw new QuestionJobException(
                $"Ollama stopped answering. The work so far is saved and can be continued. {reason}", e);
        }
        finally
        {
            // What a broken round had kept.
            save(state);
        }

        void Report(string topic) => report?.Report(new JobProgress(
            state.Pass, Statements.Count(s => s.Done), Total, Ready, Target, topic, Without.Count)
        {
            InImages = state.TextDone,
            ImagesDone = ImagesTotal - ImagesWaiting,
            ImagesTotal = ImagesTotal,
            ImageQuestions = ImageQuestions,
            ImageModel = ImageModel,
        });
    }

    /// <summary>A new pack with everything the original had, and the new questions divided into batteries. Of those
    /// from images only the approved ones are taken. The job is not changed.</summary>
    public Pack Finish(Random random)
    {
        var pack = QuestionJobStore.ReadPack(packData);
        var approved = Images.SelectMany(i => i.Questions.Where(q => StateOf(i, q) == ReviewState.Approved));
        var made = Statements.SelectMany(s => s.Questions).Concat(approved).ToList();
        var added = BatteryDivider.Divide(made, pack.Batteries, random);
        foreach (var question in added)
        {
            var domain = pack.Domains.FirstOrDefault(d => d.Name == question.Domain);
            if (domain is null) pack.Domains.Add(domain = new Domain { Name = question.Domain });
            var topic = domain.Topics.FirstOrDefault(t => t.Name == question.Topic);
            if (topic is null) domain.Topics.Add(topic = new Topic { Name = question.Topic });
            topic.Questions.Add(question);
        }
        return pack;
    }

    /// <summary>Asks about the next statements of a part: those not yet tried in this pass, then those that gave
    /// nothing.</summary>
    private async Task RoundAsync(
        QuestionGenerator generator, PartState part, Random random, CancellationToken cancel)
    {
        var left = part.Statements.Where(s => !s.Done).ToList();
        var fewest = left.Min(s => s.Tries);
        var round = left.Where(s => s.Tries == fewest).Take(PerRound).ToList();

        // Two statements, also in two parts of a topic, may say the same in other words.
        var given = state.Parts.Where(p => p.Domain == part.Domain && p.Topic == part.Topic)
            .SelectMany(p => p.Given);
        await generator.WriteForStatementsAsync(
            part.Domain, part.Topic, part.Text,
            round.Select(s => (s.Text, (IReadOnlyList<Question>)s.Questions.ToList(), s.Avoid ?? "")).ToList(),
            Kinds[state.Pass - 1], state.Pass == NamedPass,
            existing.Concat(Statements.SelectMany(s => s.Questions)),
            given,
            (i, question, answer) =>
            {
                round[i].Questions.Add(question);
                round[i].Done = true;
                part.Given.Add(answer);
            },
            (i, words) => round[i].Avoid = words,
            random, cancel);

        foreach (var statement in round.Where(s => !s.Done))
            statement.Done = ++statement.Tries >= Tries;
    }

    /// <summary>Asks about one image, a few questions at a time, until two rounds in a row give nothing new.</summary>
    private async Task ImageAsync(
        ILanguageModel model, string imageModel, ImageState image, Random random, CancellationToken cancel)
    {
        var source = new PackImage(image.File, image.Description, image.Hash);
        if (readImage(source) is not { } data)
        {
            image.Unusable = "The file is missing or damaged.";
            image.Done = true;
            return;
        }
        var generator = new QuestionGenerator(model, imageModel);
        try
        {
            var empty = 0;
            while (empty < EmptyRounds && image.Questions.Count < PerImage)
            {
                var before = image.Questions.Count;
                var facts = await generator.WriteForImageAsync(
                    image.Domain, image.Topic, image.Text, source, data.Bytes,
                    Math.Min(PerImageRound, PerImage - before), image.Questions, image.Questions.Add, random, cancel);
                if (!facts) break;
                empty = image.Questions.Count > before ? 0 : empty + 1;
            }
        }
        catch (HttpRequestException)
        {
            // If the model still answers without the image, the image is what it failed on. Otherwise this throws.
            await model.CompleteAsync("Answer in JSON.", "Say that you are there.", new { type = "object" }, 0, [],
                imageModel, cancel);
            if (image.Questions.Count == 0) image.Unusable = "The model could not read it.";
        }
        image.Done = true;
    }

    private void EndPass()
    {
        if (state.Pass >= Kinds.Length || Ready >= Target || Total == 0)
        {
            state.TextDone = true;
            return;
        }
        state.Pass++;
        foreach (var part in state.Parts) part.Given.Clear();
        foreach (var statement in Statements)
        {
            statement.Tries = 0;
            statement.Avoid = "";
            statement.Done = false;
        }
    }

    /// <summary>A pass number another version saved may be out of range here.</summary>
    internal static int InRange(int pass) => Math.Clamp(pass, 1, Kinds.Length);
}
