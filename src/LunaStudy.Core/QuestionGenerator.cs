using System.Text;
using System.Text.Json;

namespace LunaStudy.Core;

/// <summary>
/// Has the local model write questions from the research notes. Every question is then answered
/// blind by the model, and kept only if that answer matches the one it was written with.
/// </summary>
/// <param name="writtenBy">The name of the model, noted on each question.</param>
public sealed class QuestionGenerator(ILanguageModel model, string writtenBy = "")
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
        Ask about understanding, often with a short realistic scenario. Do not mention "the notes".
        "why" says in one or two sentences why that wrong answer does not solve the question. State only what the
        notes support; if unsure, say what the wrong answer is for instead of what it cannot do.
        "explanation" says in one or two sentences what makes the correct answer correct.
        Keep answers similar in length. Do not use "all of the above" or "none of the above".
        """;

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
            var fresh = written.Where(q => !seen.Contains(q.Text)).ToList();
            var kept = await VerifyAsync(chunk, fresh, random, cancel);

            foreach (var q in kept.Take(batch))
            {
                seen.Add(q.Text);
                earlier.Add(q);
                lock (result) result.Add(q);
                Remove(wanted, topic);
            }
            // A topic that gave nothing goes to the back, so it cannot stall the rest.
            if (kept.Count == 0) wanted.Enqueue(wanted.Dequeue());
            report?.Report(result.Count);
        }
        return result;
    }

    /// <summary>The notes of a topic in parts small enough for the model.</summary>
    public static IReadOnlyList<string> Chunks(Topic topic) => NoteChunker.Split(Notes(topic), MaxChunk);

    /// <summary>Writes questions from one part of the notes and returns those that pass the check.</summary>
    /// <param name="chunk">One of <see cref="Chunks"/>.</param>
    /// <param name="angle">A line on what kind of question to write, or empty.</param>
    /// <param name="earlier">Questions already written from this chunk, which are not asked again.</param>
    public async Task<List<Question>> WriteCheckedAsync(
        Domain domain, Topic topic, string chunk, int count, string angle, IReadOnlyList<Question> earlier,
        Random random, CancellationToken cancel = default)
    {
        var written = await WriteAsync(domain, topic, chunk, count, angle, earlier, cancel);
        return await VerifyAsync(chunk, written, random, cancel);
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
                new(d.Correct.Trim(), true),
                .. d.Wrong.Where(w => !string.IsNullOrWhiteSpace(w.Text))
                    .Take(3).Select(w => new Option(w.Text.Trim(), false, w.Why?.Trim() ?? "")),
            ];
            if (options.Count < 4 || options.DistinctBy(o => o.Text, StringComparer.OrdinalIgnoreCase).Count() < 4) continue;
            questions.Add(new Question
            {
                Domain = domain.Name,
                Topic = topic.Name,
                Text = d.Question.Trim(),
                Options = options,
                Explanation = d.Explanation?.Trim() ?? "",
                Source = QuestionSource.Generated,
                WrittenBy = writtenBy,
            });
        }
        var repeats = new HashSet<string>(asked, StringComparer.OrdinalIgnoreCase);
        return questions.Where(q => repeats.Add(q.Text)).ToList();
    }

    private async Task<List<Question>> VerifyAsync(string chunk, List<Question> questions, Random random, CancellationToken cancel)
    {
        if (questions.Count == 0) return [];
        var shuffled = questions.Select(q => q with { Options = QuestionBank.Shuffle(q.Options, random) }).ToList();
        var prompt = new StringBuilder("Notes:\n").AppendLine(chunk);
        foreach (var (i, q) in shuffled.Index())
        {
            prompt.AppendLine().AppendLine($"Question {i + 1}: {q.Text}");
            foreach (var (n, o) in q.Options.Index()) prompt.AppendLine($"  {n + 1}) {o.Text}");
        }
        prompt.AppendLine().AppendLine(
            "For each question give the number of the one correct option. " +
            "Give 0 if the notes do not contain the answer, or if none or more than one is correct.");

        var reply = await model.CompleteAsync(
            "You check exam questions against the notes. Be strict.", prompt.ToString(), CheckSchema, 0, cancel);
        var answers = Read<Checks>(reply)?.Answers ?? [];
        return shuffled.Where((q, i) =>
            i < answers.Count && answers[i] >= 1 && answers[i] <= q.Options.Count && q.Options[answers[i] - 1].Correct)
            .ToList();
    }

    /// <summary>The notes and the facts of the questions in the file. Questions a model wrote are left out:
    /// there can be hundreds, and the model would learn from itself.</summary>
    private static string Notes(Topic topic)
    {
        var notes = new StringBuilder().Append(topic.Notes);
        foreach (var q in topic.Questions.Where(q => q.WrittenBy.Length == 0 && q.Explanation.Length > 0))
            notes.Append($"Fact: {q.Explanation}\n");
        return notes.ToString();
    }

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private sealed record Drafts(List<Draft>? Questions);
    private sealed record Draft(string? Question, string? Correct, string? Explanation, List<Wrong>? Wrong);
    private sealed record Wrong(string Text, string? Why);
    private sealed record Checks(List<int>? Answers);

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

    private static readonly object CheckSchema = new
    {
        type = "object",
        properties = new { answers = new { type = "array", items = new { type = "integer" } } },
        required = new[] { "answers" },
    };
}
