using System.Text.Json;

namespace LunaStudy.Core;

/// <param name="Pass">Which time through the notes this is, from 1.</param>
/// <param name="Done">Statements finished in this pass.</param>
/// <param name="Total">Statements of all the notes.</param>
/// <param name="Ready">New questions so far.</param>
/// <param name="Topic">The topic being worked on.</param>
/// <param name="Without">Statements that have been asked about and never gave a question.</param>
public sealed record JobProgress(int Pass, int Done, int Total, int Ready, int Target, string Topic, int Without);

/// <summary>A statement of the notes, as <see cref="StatementSplitter"/> gives it.</summary>
public sealed record NoteStatement(string Topic, string Text);

/// <summary>What a question of a pass had as its right answer, and the name it asked about, if it did.</summary>
internal sealed record Given(string Name, string Answer);

/// <summary>A job stopped since the model did not answer. The message can be shown, and the work is saved.</summary>
public sealed class QuestionJobException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Makes a large pool of new questions from all the notes of a pack. The app goes through the notes itself,
/// statement by statement, one model call at a time, and saves after each round. Made and loaded by
/// <see cref="QuestionJobStore"/>.
/// </summary>
public sealed class QuestionJob
{
    /// <summary>No new pass is started once there are this many new questions.</summary>
    public const int Target = 300;
    /// <summary>The most times a job goes through the notes.</summary>
    public static int MaxPasses => Kinds.Length;
    private const int PerRound = 4;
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
    /// <summary>The questions the pack had from the start.</summary>
    private readonly List<Question> existing;

    internal QuestionJob(JobState state, byte[] packData, Pack pack, Action<JobState> save)
    {
        this.state = state;
        this.packData = packData;
        this.save = save;
        existing = pack.Questions.ToList();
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

    /// <summary>Whether there is nothing more to do: all passes are made, or there are enough questions.</summary>
    public bool Finished => state.Finished;

    /// <summary>The topics that get no questions, as the user chose. They are in the notes all the same.</summary>
    public IReadOnlyList<string> LeftOut => state.LeftOut;

    /// <summary>The number of new questions.</summary>
    public int Ready => Statements.Sum(s => s.Questions.Count);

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
        try
        {
            while (!state.Finished)
            {
                var part = state.Parts.FirstOrDefault(p => p.Statements.Any(s => !s.Done));
                if (part is null)
                {
                    EndPass();
                    save(state);
                    continue;
                }
                cancel.ThrowIfCancellationRequested();
                if (first) Report(part);
                first = false;
                await RoundAsync(generator, part, random, cancel);
                save(state);
                Report(part);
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

        void Report(PartState part) => report?.Report(new JobProgress(
            state.Pass, Statements.Count(s => s.Done), Total, Ready, Target, part.Topic, Without.Count));
    }

    /// <summary>A new pack with everything the original had, and the new questions divided into batteries. The job
    /// is not changed.</summary>
    public Pack Finish(Random random)
    {
        var pack = QuestionJobStore.ReadPack(packData);
        var added = BatteryDivider.Divide(Statements.SelectMany(s => s.Questions).ToList(), pack.Batteries, random);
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

    private void EndPass()
    {
        if (state.Pass >= Kinds.Length || Ready >= Target || Total == 0)
        {
            state.Finished = true;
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
