using System.Text.Json;

namespace LunaStudy.Core;

/// <param name="Pass">Which time through the notes this is, from 1.</param>
/// <param name="PartsDone">Parts of the notes finished in this pass.</param>
/// <param name="Parts">Parts of the notes to go through in this pass.</param>
/// <param name="Ready">New questions so far.</param>
/// <param name="Topic">The topic being worked on.</param>
/// <param name="PartsWithout">Parts that have been gone through and gave no question at all.</param>
public sealed record JobProgress(
    int Pass, int PartsDone, int Parts, int Ready, int Target, string Topic, int PartsWithout);

/// <summary>A job stopped since the model did not answer. The message can be shown, and the work is saved.</summary>
public sealed class QuestionJobException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Makes a large pool of new questions from all the notes of a pack, one model call at a time, and saves after each
/// round. Made and loaded by <see cref="QuestionJobStore"/>.
/// </summary>
public sealed class QuestionJob
{
    /// <summary>No new pass is started once there are this many new questions.</summary>
    public const int Target = 300;
    private const int PerRound = 4;
    /// <summary>The questions after which a part is finished for the pass.</summary>
    private const int PerPart = 8;
    internal const int PartSize = 2000;
    /// <summary>Rounds in a row without a new question, after which a part is left for the pass.</summary>
    private const int EmptyRounds = 2;

    /// <summary>What each pass asks for. The first one takes what the model finds itself.</summary>
    private static readonly string[] Angles =
    [
        "",
        "Ask about definitions and terms.",
        "Write short scenarios: a situation, and what fits it.",
        "Ask about differences between similar things.",
        "Ask about cause and effect, or the order of steps.",
        "Ask about details such as numbers, names, limits and exceptions.",
    ];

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
    }

    /// <summary>The title of the pack the questions are made for.</summary>
    public string Title { get; }

    /// <summary>The model that writes the questions, noted on each one. It can be changed before a run.</summary>
    public string Model
    {
        get => state.Model;
        set => state.Model = value;
    }

    /// <summary>Whether there is nothing more to do: enough questions, or the notes gave all they could.</summary>
    public bool Finished => state.Finished;

    /// <summary>The number of new questions.</summary>
    public int Ready => state.Parts.Sum(p => p.Questions.Count);

    /// <summary>The number of parts the notes are divided into.</summary>
    public int Parts => state.Parts.Count;

    /// <summary>Parts that have been gone through and gave no question at all.</summary>
    public int PartsWithout => state.Parts.Count(p => p.Questions.Count == 0 && (state.Pass > 1 || p.PassDone));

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
                var part = state.Parts.FirstOrDefault(p => !p.PassDone);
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

        void Report(PartState part)
        {
            var pass = state.Parts.Where(p => !p.Dry).ToList();
            report?.Report(new JobProgress(
                state.Pass, pass.Count(p => p.PassDone), pass.Count, Ready, Target, part.Topic, PartsWithout));
        }
    }

    /// <summary>A new pack with everything the original had, and the new questions divided into batteries. The job
    /// is not changed.</summary>
    public Pack Finish(Random random)
    {
        var pack = QuestionJobStore.ReadPack(packData);
        var added = BatteryDivider.Divide(state.Parts.SelectMany(p => p.Questions).ToList(), pack.Batteries, random);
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

    private async Task RoundAsync(
        QuestionGenerator generator, PartState part, Random random, CancellationToken cancel)
    {
        // The model is told what was asked before: what the file has on the topic, then what came from this part.
        List<Question> earlier =
        [
            .. existing.Where(q => q.Domain == part.Domain && q.Topic == part.Topic),
            .. part.Questions,
        ];
        var before = part.PassCount;
        await generator.WriteCheckedAsync(
            new Domain { Name = part.Domain }, new Topic { Name = part.Topic }, part.Text, PerRound,
            Angles[state.Pass - 1], earlier, random, cancel,
            known: existing.Concat(state.Parts.SelectMany(p => p.Questions)),
            keep: question =>
            {
                part.Questions.Add(question);
                part.PassCount++;
            });
        part.Empty = part.PassCount == before ? part.Empty + 1 : 0;
        part.PassDone = part.PassCount >= PerPart || part.Empty >= EmptyRounds;
    }

    private void EndPass()
    {
        // A whole pass that gave nothing is enough.
        foreach (var part in state.Parts)
            if (part.PassCount == 0)
                part.Dry = true;
        if (state.Pass >= Angles.Length || Ready >= Target || state.Parts.All(p => p.Dry))
        {
            state.Finished = true;
            return;
        }
        state.Pass++;
        foreach (var part in state.Parts.Where(p => !p.Dry))
        {
            part.PassCount = 0;
            part.Empty = 0;
            part.PassDone = false;
        }
    }

    /// <summary>A pass number another version saved may be out of range here.</summary>
    internal static int InRange(int pass) => Math.Clamp(pass, 1, Angles.Length);
}
