using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>
/// Has the local model write questions from the research notes. Every question is then answered
/// blind by the model, and kept only if it passes <see cref="AnswerCheck"/>.
/// </summary>
/// <param name="writtenBy">The name of the model, noted on each question.</param>
public sealed partial class QuestionGenerator(ILanguageModel model, string writtenBy = "")
{
    public const int BatchSize = 3;
    private const int MaxChunk = 6000;
    private const int MaxEarlier = 40;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private const string WriterRules =
        """
        You write multiple choice questions for a certification exam.
        Use only facts stated in the notes. Never invent facts.
        Each question has exactly one correct answer and three wrong answers that are clearly wrong
        according to the notes, but believable to someone who has not studied.
        A wrong option must not also do the job: no sibling tool or service that does the same, no broader term
        that covers the correct answer, and no former name of the correct answer.
        State in the question the condition that decides the answer, so that only one option meets it.
        Ask about understanding, often with a short realistic scenario. Do not mention "the notes".
        A line such as "[Image: ...]" only says that a picture is there. Never ask about pictures.
        "why" says in one or two sentences why that wrong answer does not solve the question. State only what the
        notes support; if unsure, say what the wrong answer is for instead of what it cannot do.
        "explanation" says in one or two sentences what makes the correct answer correct.
        Keep answers similar in length. Do not use "all of the above" or "none of the above".
        """;

    /// <summary>An option that points at the other options instead of answering.</summary>
    [GeneratedRegex(
        @"\b(all|none|any|both|neither) (of )?the above\b|\b(all|none|any|both|neither) of (these )?above\b" +
        @"|^(all|none|both|neither|any) (of )?(these|them|the (other )?(options|answers|choices))( (are )?(correct|true))?\.?$" +
        @"|\b(both|neither) [a-d] (and|nor|&) [a-d]\b|^[a-d] (and|&|och) [a-d]\.?$" +
        @"|\b(alla|allt|inget|ingen|inga|samtliga|båda|bägge)( av)?( de)? ovan(stående)?\b" +
        @"|^(alla|inget|ingen|inga|samtliga|båda|bägge)( av)? (dessa|de här|alternativen|svaren)( (är )?(rätt|korrekta))?\.?$" +
        @"|\b(både|varken) [a-d] (och|eller) [a-d]\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex PointsAtOptions();

    public async Task<List<Question>> GenerateAsync(
        Pack pack, int count, PackProgress progress, Random random,
        IProgress<int>? report = null, CancellationToken cancel = default, List<Question>? into = null)
    {
        // A caller can pass its own list, to keep what is ready if it cancels.
        var result = into ?? [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Some questions are thrown away, so allow for more rounds than the minimum.
        var attempts = 2 * (count / BatchSize + 3);

        var wanted = new Queue<(Domain Domain, Topic Topic)>(Selection.PickTopics(pack, count, progress, random));
        var places = new Dictionary<Topic, (IReadOnlyList<string> Chunks, int Next)>();
        var asked = new Dictionary<(Topic, int), List<Question>>();
        while (result.Count < count && wanted.Count > 0 && attempts-- > 0)
        {
            var (domain, topic) = wanted.Peek();
            var batch = Math.Min(wanted.Where(w => w.Topic == topic).Take(BatchSize).Count(), count - result.Count);

            if (!places.TryGetValue(topic, out var place))
            {
                var chunks = Chunks(topic);
                place = (chunks, random.Next(chunks.Count));
            }
            places[topic] = (place.Chunks, (place.Next + 1) % place.Chunks.Count);
            var chunk = place.Chunks[place.Next];
            if (!asked.TryGetValue((topic, place.Next), out var earlier)) asked[(topic, place.Next)] = earlier = [];

            // One spare, since the check throws some away.
            var written = await WriteAsync(domain, topic, chunk, batch + 1, "", earlier, cancel);
            var kept = 0;
            foreach (var q in written)
            {
                if (kept == batch) break;
                if (seen.Contains(q.Text) ||
                    await AnswerCheck.CheckAsync(q, chunk, model, random, cancel) != CheckResult.Kept) continue;
                seen.Add(q.Text);
                earlier.Add(q);
                lock (result) result.Add(q);
                Remove(wanted, topic);
                kept++;
                report?.Report(result.Count);
            }
            // A topic that gave nothing goes to the back, so it cannot stall the rest.
            if (kept == 0) wanted.Enqueue(wanted.Dequeue());
        }
        return result;
    }

    /// <summary>The notes of a topic in parts small enough for the model.</summary>
    public static IReadOnlyList<string> Chunks(Topic topic) => Chunks(topic, MaxChunk);

    internal static IReadOnlyList<string> Chunks(Topic topic, int size) => NoteChunker.Split(Notes(topic), size);

    /// <summary>Writes questions from one part of the notes and returns those that pass the check.</summary>
    /// <param name="chunk">One of <see cref="Chunks"/>.</param>
    /// <param name="angle">A line on what kind of question to write, or empty.</param>
    /// <param name="earlier">Questions already written from this chunk, which are not asked again.</param>
    /// <param name="known">Questions that may not be repeated in other words either. A repeat is not checked.</param>
    /// <param name="keep">Told of each question as soon as it has passed, so that a cancel loses none.</param>
    public async Task<List<Question>> WriteCheckedAsync(
        Domain domain, Topic topic, string chunk, int count, string angle, IReadOnlyList<Question> earlier,
        Random random, CancellationToken cancel = default, IEnumerable<Question>? known = null,
        Action<Question>? keep = null)
    {
        var kept = new List<Question>();
        foreach (var q in await WriteAsync(domain, topic, chunk, count, angle, earlier, cancel))
        {
            if (known is not null && Duplicates.IsDuplicate(q, known.Concat(kept))) continue;
            if (await AnswerCheck.CheckAsync(q, chunk, model, random, cancel) != CheckResult.Kept) continue;
            kept.Add(q);
            keep?.Invoke(q);
        }
        return kept;
    }

    private static void Remove(Queue<(Domain, Topic Topic)> queue, Topic topic)
    {
        var items = queue.ToList();
        var index = items.FindIndex(i => i.Topic == topic);
        if (index >= 0) items.RemoveAt(index);
        queue.Clear();
        items.ForEach(queue.Enqueue);
    }

    private async Task<List<Question>> WriteAsync(
        Domain domain, Topic topic, string chunk, int count, string angle, IReadOnlyList<Question> earlier,
        CancellationToken cancel)
    {
        var prompt = new StringBuilder()
            .AppendLine($"Write {count} questions about \"{topic.Name}\" ({domain.Name}).");
        if (angle.Length > 0) prompt.AppendLine(angle);
        prompt.AppendLine().AppendLine("Notes:").AppendLine(chunk);
        var asked = earlier.Where(q => q.Topic == topic.Name).Select(q => q.Text).ToList();
        if (asked.Count > 0)
            prompt.AppendLine().AppendLine("Ask about something else than these:")
                .AppendJoin('\n', asked.TakeLast(MaxEarlier));

        var reply = await model.CompleteAsync(WriterRules, prompt.ToString(), WriteSchema, 0.8, cancel);
        var questions = new List<Question>();
        foreach (var d in Read<Drafts>(reply)?.Questions ?? [])
        {
            if (string.IsNullOrWhiteSpace(d.Question) || string.IsNullOrWhiteSpace(d.Correct) || d.Wrong is null) continue;
            List<Option> options =
            [
                new(OneLine(d.Correct), true),
                .. d.Wrong.Where(w => !string.IsNullOrWhiteSpace(w.Text))
                    .Take(3).Select(w => new Option(OneLine(w.Text), false, OneLine(w.Why))),
            ];
            if (options.Count < 4 || options.DistinctBy(o => o.Text, StringComparer.OrdinalIgnoreCase).Count() < 4) continue;
            if (options.Any(o => PointsAtOptions().IsMatch(o.Text))) continue;
            questions.Add(new Question
            {
                Domain = domain.Name,
                Topic = topic.Name,
                Text = OneLine(d.Question),
                Options = options,
                Explanation = OneLine(d.Explanation),
                Source = QuestionSource.Generated,
                WrittenBy = writtenBy,
            });
        }
        var repeats = new HashSet<string>(asked, StringComparer.OrdinalIgnoreCase);
        return questions.Where(q => repeats.Add(q.Text)).ToList();
    }

    /// <summary>The notes and the facts of the questions in the file. Questions a model wrote are left out:
    /// there can be hundreds, and the model would learn from itself.</summary>
    private static string Notes(Topic topic)
    {
        // Image lines keep their description only: the model cannot see the picture, and a file name says nothing.
        var notes = new StringBuilder().AppendJoin('\n', topic.Notes.ToString().Split('\n').Select(line =>
        {
            var text = line.TrimEnd();
            return ResearchParser.ImageDescription(text) is { } description
                ? $"[Image: {description}]{line[text.Length..]}"
                : line;
        }));
        foreach (var q in topic.Questions.Where(q => q.WrittenBy.Length == 0 && q.Explanation.Length > 0))
            notes.Append($"Fact: {q.Explanation}\n");
        return notes.ToString();
    }

    /// <summary>As it is saved in a research file, so that the question is the same when read back.</summary>
    private static string OneLine(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private sealed record Drafts(List<Draft>? Questions);
    private sealed record Draft(string? Question, string? Correct, string? Explanation, List<Wrong>? Wrong);
    private sealed record Wrong(string Text, string? Why);

    private static readonly object Text = new { type = "string" };

    private static readonly object WriteSchema = new
    {
        type = "object",
        properties = new
        {
            questions = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        question = Text,
                        correct = Text,
                        explanation = Text,
                        wrong = new
                        {
                            type = "array",
                            minItems = 3,
                            maxItems = 3,
                            items = new
                            {
                                type = "object",
                                properties = new { text = Text, why = Text },
                                required = new[] { "text", "why" },
                            },
                        },
                    },
                    required = new[] { "question", "correct", "explanation", "wrong" },
                },
            },
        },
        required = new[] { "questions" },
    };
}
