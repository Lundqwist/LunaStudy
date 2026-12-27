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
        The question must not contain the wording of the correct answer.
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
    public async Task<List<Question>> WriteCheckedAsync(
        Domain domain, Topic topic, string chunk, int count, string angle, IReadOnlyList<Question> earlier,
        Random random, CancellationToken cancel = default)
    {
        var kept = new List<Question>();
        foreach (var q in await WriteAsync(domain, topic, chunk, count, angle, earlier, cancel))
            if (await AnswerCheck.CheckAsync(q, chunk, model, random, cancel) == CheckResult.Kept)
                kept.Add(q);
        return kept;
    }

    /// <summary>Asks for one question on each of the statements, and checks what comes back against the whole part.
    /// </summary>
    /// <param name="chunk">The part of the notes the statements are from.</param>
    /// <param name="statements">Each with the questions it already has.</param>
    /// <param name="kind">A line on what kind of question to write.</param>
    /// <param name="known">Questions that may not be repeated in other words either. A repeat is not checked.</param>
    /// <param name="used">Correct answers that may not be the answer again. It may grow as questions are kept.</param>
    /// <param name="keep">Told the index of a statement and its question as soon as it has passed, so that a cancel
    /// loses none.</param>
    internal async Task WriteForStatementsAsync(
        string domain, string topic, string chunk,
        IReadOnlyList<(string Text, IReadOnlyList<Question> Asked)> statements, string kind,
        IEnumerable<Question> known, IEnumerable<string> used, Action<int, Question> keep, Random random,
        CancellationToken cancel)
    {
        var prompt = new StringBuilder()
            .AppendLine($"Write {statements.Count} questions about \"{topic}\" ({domain}), one for each numbered " +
                        "statement below, and give its number in \"statement\".")
            .AppendLine("The statement settles which answer is right. The rest of the notes is there for context and " +
                        "for believable wrong answers. Do not mention the statements.")
            .AppendLine(kind)
            .AppendLine().AppendLine("Notes:").AppendLine(chunk)
            .AppendLine().AppendLine("Statements:");
        foreach (var (i, (text, asked)) in statements.Index())
        {
            prompt.AppendLine($"{i + 1}. {text}");
            if (asked.Count == 0) continue;
            prompt.AppendLine("   Already asked on this statement. Do not ask any of these again in other words:");
            foreach (var q in asked)
                prompt.AppendLine($"   - {q.Text} -> {q.Options.FirstOrDefault(o => o.Correct)?.Text}");
        }

        var reply = await model.CompleteAsync(WriterRules, prompt.ToString(), StatementSchema, 0.8, cancel);
        var done = new HashSet<int>();
        foreach (var d in Read<Drafts>(reply)?.Questions ?? [])
        {
            var i = d.Statement - 1 ?? -1;
            if (i < 0 || i >= statements.Count || done.Contains(i)) continue;
            if (ToQuestion(d, domain, topic) is not { } q || Duplicates.IsDuplicate(q, known)) continue;
            // The first option of a new question is the correct one.
            if (used.Select(Bare).Contains(Bare(q.Options[0].Text), StringComparer.OrdinalIgnoreCase)) continue;
            if (await AnswerCheck.CheckAsync(q, chunk, model, random, cancel) != CheckResult.Kept) continue;
            done.Add(i);
            keep(i, q);
        }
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
        var questions = (Read<Drafts>(reply)?.Questions ?? [])
            .Select(d => ToQuestion(d, domain.Name, topic.Name))
            .OfType<Question>();
        var repeats = new HashSet<string>(asked, StringComparer.OrdinalIgnoreCase);
        return questions.Where(q => repeats.Add(q.Text)).ToList();
    }

    /// <summary>The draft as a question, or null if it cannot be one.</summary>
    private Question? ToQuestion(Draft d, string domain, string topic)
    {
        if (string.IsNullOrWhiteSpace(d.Question) || string.IsNullOrWhiteSpace(d.Correct) || d.Wrong is null) return null;
        List<Option> options =
        [
            new(OneLine(d.Correct), true),
            .. d.Wrong.Where(w => !string.IsNullOrWhiteSpace(w.Text))
                .Take(3).Select(w => new Option(OneLine(w.Text), false, OneLine(w.Why))),
        ];
        if (options.Count < 4 || options.DistinctBy(o => o.Text, StringComparer.OrdinalIgnoreCase).Count() < 4) return null;
        if (options.Any(o => PointsAtOptions().IsMatch(o.Text)) || GivesAway(d.Question, d.Correct)) return null;
        return new Question
        {
            Domain = domain,
            Topic = topic,
            Text = OneLine(d.Question),
            Options = options,
            Explanation = OneLine(d.Explanation),
            Source = QuestionSource.Generated,
            WrittenBy = writtenBy,
        };
    }

    /// <summary>Whether the question already says what the answer does: "Which service stores messages for later?"
    /// with the answer "It is the service that stores messages for later". A short answer such as a name may be in the
    /// question.</summary>
    internal static bool GivesAway(string question, string answer)
    {
        var inAnswer = LongWords(answer);
        return inAnswer.Count >= 4 && inAnswer.Count(LongWords(question).Contains) >= 0.7 * inAnswer.Count;
    }

    private static HashSet<string> LongWords(string text) =>
        [.. LongWord().Matches(text.ToLowerInvariant()).Select(m => m.Value)];

    [GeneratedRegex(@"\w{4,}")]
    private static partial Regex LongWord();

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

    /// <summary>An answer without a full stop, which the model sets on some and not on others.</summary>
    private static string Bare(string answer) => answer.TrimEnd('.', ' ');

    /// <summary>As it is saved in a research file, so that the question is the same when read back.</summary>
    private static string OneLine(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private sealed record Drafts(List<Draft>? Questions);
    private sealed record Draft(int? Statement, string? Question, string? Correct, string? Explanation, List<Wrong>? Wrong);
    private sealed record Wrong(string Text, string? Why);

    private static readonly object Text = new { type = "string" };

    private static readonly object WriteSchema = SchemaFor(numbered: false);
    private static readonly object StatementSchema = SchemaFor(numbered: true);

    /// <param name="numbered">Whether each question first says which statement it is about.</param>
    private static object SchemaFor(bool numbered)
    {
        // The model writes the fields in this order.
        var fields = new Dictionary<string, object>();
        if (numbered) fields["statement"] = new { type = "integer" };
        fields["question"] = Text;
        fields["correct"] = Text;
        fields["explanation"] = Text;
        fields["wrong"] = new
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
        };
        return new
        {
            type = "object",
            properties = new
            {
                questions = new
                {
                    type = "array",
                    items = new { type = "object", properties = fields, required = fields.Keys.ToArray() },
                },
            },
            required = new[] { "questions" },
        };
    }
}
