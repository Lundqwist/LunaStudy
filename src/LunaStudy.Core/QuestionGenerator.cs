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
    /// <summary>What a description that gives the answer away is replaced with.</summary>
    private const string PlainDescription = ImageFilter.NoDescription;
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
        The question must not contain the wording of the correct answer. A word of the correct answer may only be in the
        question if a wrong answer has that word too: use other words for it.
        Ask about understanding, often with a short realistic scenario. Do not mention "the notes".
        A line such as "[Image: ...]" only says that a picture is there. Never ask about pictures.
        "why" says in one or two sentences why that wrong answer does not solve the question. State only what the
        notes support; if unsure, say what the wrong answer is for instead of what it cannot do.
        "explanation" says in one or two sentences what makes the correct answer correct.
        The learner never sees the notes or statements: explain with the facts themselves, and never write "the notes",
        "the statement", "the text" or "the description".
        All four options are about equally long: the correct one must not stand out as the longest.
        Keep answers similar in length. Do not use "all of the above" or "none of the above".
        """;

    /// <summary>An option that points at the other options instead of answering.</summary>
    [GeneratedRegex(
        @"\b(all|each|none|any|both|neither) (of )?the above\b|\b(all|each|none|any|both|neither) of (these )?above\b" +
        @"|^(all|each|none|both|neither) (of )?((the|these) )?((other )?(options|answers|choices|statements) )?(are|is) (correct|true|right|wrong|false|incorrect)\.?$" +
        @"|^(alla|inget|ingen|inga|båda)( av)?( de)?( (svar|svaren|alternativ|alternativen|påståenden))?( är)? (rätt|korrekta|sanna|fel)\.?$" +
        @"|^(all|none|both|neither|any) (of )?(these|them|the (other )?(options|answers|choices))( (are )?(correct|true))?\.?$" +
        @"|\b(both|neither) [a-d] (and|nor|&) [a-d]\b|^[a-d] (and|&|och) [a-d]\.?$" +
        @"|\b(alla|allt|inget|ingen|inga|samtliga|båda|bägge)( av)?( de)? ovan(stående)?\b" +
        @"|^(alla|inget|ingen|inga|samtliga|båda|bägge)( av)? (dessa|de här|alternativen|svaren)( (är )?(rätt|korrekta))?\.?$" +
        @"|\b(både|varken) [a-d] (och|eller) [a-d]\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex PointsAtOptions();

    /// <summary>Words that speak of the notes, which the learner does not see. "A billing statement", "an if
    /// statement" and "speech to text" speak of other things.</summary>
    [GeneratedRegex(
        @"\b(the|these|your|provided|given) notes\b|\bnotes (say|state|mention|describe|indicate|explicitly|clearly|define|specif)" +
        @"|\b(the|this|that|first|second|third|fourth|fifth|given|above|provided) statement\b" +
        @"|\bthe description\b(?! (field|of))" +
        @"|\b(in|from|to|per|by) (the|this) text\b(?! (file|box|field|editor|message|into|to|of))" +
        @"|\b(the|this) text (explicitly |clearly |directly )?(say|state|mention|describe|indicate|define|specif|note|explain)" +
        @"|\b(anteckningarna|anteckningen|påståendet|påståendena)\b|\b(i|enligt|från) (texten|beskrivningen)\b" +
        @"|\b(texten|beskrivningen) (säger|anger|nämner|beskriver|visar|definierar)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex SpeaksOfNotes();

    /// <summary>A question about which line of the notes says something, which tests nothing.</summary>
    [GeneratedRegex(@"\b(which|what) fact\b|\b(vilket|vilka) faktum\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksForFact();

    /// <summary>The longest a name may be, and a question that asks what is true of it.</summary>
    private const int MaxNameWords = 5;
    private const int MaxNamedQuestionWords = 16;
    /// <summary>How many times longer than the longest wrong answer a right one of several words may be.</summary>
    private const double MaxLonger = 1.4;
    private const int ShortAnswerWords = 6;

    private const string ImageWriterRules =
        """
        You write multiple choice questions for a certification exam about an image: a chart, diagram, table,
        drawing, screenshot or photo. The learner sees the image beside the question, but never the notes.
        First write in "shows" what can be read in the image: its title, its parts, the labels and printed values,
        and how the parts are connected or compare.
        Then say in "facts" whether there is something to learn from it: data, a structure, steps, labels or settings.
        It is true for every chart, table and diagram, also a small and simple one with a few boxes and arrows. It is false
        only for a view, a scene or a mood photo, decoration and a logo, and then give no question.
        Every question must be impossible to answer without looking at the image: ask which is highest or lowest,
        what comes before or after something, what is connected to what, what a cell or label says, how two things
        compare, or how something changes. Never ask what the notes or common knowledge already answer: ask about
        what the image shows and the notes leave out. Someone who knows the notes by heart but has not seen the image
        must not be able to answer: ask about the less obvious parts, not the one anybody would guess.
        Never ask about colours, layout or how the image looks. Never ask for a sum, a difference or a ratio, or what
        is about twice as large as another.
        Ask only about what can be read for certain: printed words and numbers, what the axes and the legend name, and
        differences so large that nobody can see them another way. Never ask about colours, shades or line styles, about
        where something lies on a map, for a value that has to be read off an axis where no number is printed, or for
        a number of dots or marks that has to be counted.
        Use only what is seen in the image or stated in the notes. Never guess a value: ask for a number only if that
        number is printed in the image, and never for a rough or estimated one. Ask which is larger only if the
        difference is plain to see.
        Name what to look at by what it is, such as "In the chart of monthly sales, ...". Never write "the image",
        "the picture", "above" or "below" to point at it.
        The question must not contain the answer, and must not say what only the image should tell.
        Each question has exactly one correct answer: check that none of the other three also meets what is asked,
        such as a second value above a limit. The three wrong answers are clearly wrong according to the
        image, but believable to someone who has not looked. Use things of the same kind from the image.
        "why" says in one sentence why that wrong answer does not fit. "explanation" says in one or two sentences
        what in the image makes the correct answer correct. The learner never sees the notes: never write "the notes"
        or "the text".
        All four options are about equally long. Do not use "all of the above" or "none of the above".
        """;

    /// <summary>Words that point at the picture instead of naming what is in it.</summary>
    [GeneratedRegex(
        @"\b(the|this) (image|picture|photo|illustration|figure|graphic)\b(?! (of|showing|titled|about|with|comparing)\b)" +
        @"|\bthis (chart|graph|diagram|table|screenshot|drawing)\b" +
        @"|\b(image|picture|figure|chart|graph|diagram|table|screenshot|drawing) (above|below)\b" +
        @"|\b(shown|pictured|depicted|seen) (above|below|here)\b|\b(bilden|figuren) (ovan|nedan)\b|\bden här bilden\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex PointsAtImage();

    /// <summary>A value that is read off by eye may be read otherwise by the learner.</summary>
    [GeneratedRegex(@"\b(approximately|approximate|roughly|estimated?|appears? to|ungefär|ungefärlig[at]?|cirka)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Estimate();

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
    /// <param name="statements">Each with the questions it already has, and the words an earlier try gave its answer
    /// away with, or empty.</param>
    /// <param name="kind">A line on what kind of question to write.</param>
    /// <param name="named">Whether each question is to ask what is true of a named thing, the name given first.</param>
    /// <param name="known">Questions that may not be repeated, in the same or in other words. A repeat is not checked.
    /// </param>
    /// <param name="given">The names and right answers this kind of question has had in the topic. It may grow as
    /// questions are kept.</param>
    /// <param name="keep">Told the index of a statement, its question and what it adds to <paramref name="given"/> as
    /// soon as it has passed, so that a cancel loses none.</param>
    /// <param name="gaveAway">Told the index of a statement and the words its question gave the answer away with.
    /// </param>
    internal async Task WriteForStatementsAsync(
        string domain, string topic, string chunk,
        IReadOnlyList<(string Text, IReadOnlyList<Question> Asked, string Avoid)> statements, string kind, bool named,
        IEnumerable<Question> known, IEnumerable<Given> given, Action<int, Question, Given> keep,
        Action<int, string> gaveAway, Random random, CancellationToken cancel)
    {
        var prompt = new StringBuilder()
            .AppendLine($"Write {statements.Count} questions about \"{topic}\" ({domain}), one for each numbered " +
                        "statement below, and give its number in \"statement\".")
            .AppendLine("The statement settles which answer is right. The rest of the notes is there for context and " +
                        "for believable wrong answers. Do not mention the statements.")
            .AppendLine(kind)
            .AppendLine().AppendLine("Notes:").AppendLine(chunk)
            .AppendLine().AppendLine("Statements:");
        foreach (var (i, (text, asked, avoid)) in statements.Index())
        {
            prompt.AppendLine($"{i + 1}. {text}");
            if (avoid.Length > 0)
                prompt.AppendLine($"   Do not use these words in the question, since they give the answer away: {avoid}.");
            if (asked.Count == 0) continue;
            prompt.AppendLine("   Already asked on this statement. Do not ask any of these again in other words:");
            foreach (var q in asked)
                prompt.AppendLine($"   - {q.Text} -> {q.Options.FirstOrDefault(o => o.Correct)?.Text}");
        }

        var reply = await model.CompleteAsync(
            WriterRules, prompt.ToString(), named ? NamedSchema : StatementSchema, 0.8, cancel);
        var done = new HashSet<int>();
        foreach (var d in (Read<Drafts>(reply)?.Questions ?? []).OfType<Draft>())
        {
            var i = d.Statement - 1 ?? -1;
            if (i < 0 || i >= statements.Count || done.Contains(i)) continue;
            if (ToQuestion(d, domain, topic, Unmarked(statements[i].Text)) is not { } q) continue;
            var name = named ? OneLine(d.Name) : "";
            if (named && !AsksAbout(q, name)) continue;
            if (EchoedWords(q, domain) is { Count: > 0 } echoed)
            {
                gaveAway(i, string.Join(", ", echoed));
                continue;
            }
            // The first option of a new question is the correct one.
            var answer = new Given(name, q.Options[0].Text);
            if (AsksForFact().IsMatch(q.Text) || StandsOut(q) || IsRepeat(q, known)
                || given.Any(earlier => SameAgain(answer, earlier, named, domain))) continue;
            if (await AnswerCheck.CheckAsync(q, chunk, model, random, cancel) != CheckResult.Kept) continue;
            done.Add(i);
            keep(i, q, answer);
        }
    }

    /// <summary>Asks for questions on one image, and keeps those that pass the check with the image and do not
    /// pass it without.</summary>
    /// <param name="notes">The part of the notes the image stands in.</param>
    /// <param name="asked">The questions the image already has. It may grow as questions are kept.</param>
    /// <param name="keep">Told each question as soon as it has passed, so that a cancel loses none.</param>
    /// <returns>False if the model sees nothing to learn from the image.</returns>
    internal async Task<bool> WriteForImageAsync(
        string domain, string topic, string notes, PackImage image, byte[] data, int count,
        IReadOnlyList<Question> asked, Action<Question> keep, Random random, CancellationToken cancel)
    {
        var prompt = new StringBuilder()
            .AppendLine($"Write {count} questions about the image, for the topic \"{topic}\" ({domain}).")
            .AppendLine("Each question asks about something else.")
            .AppendLine().AppendLine("Notes around the image:").AppendLine(notes);
        if (asked.Count > 0)
        {
            prompt.AppendLine().AppendLine("Already asked about this image. Ask about other things than these:");
            foreach (var q in asked)
                prompt.AppendLine($"- {q.Text} -> {q.Options.FirstOrDefault(o => o.Correct)?.Text}");
        }

        var reply = await model.CompleteAsync(
            ImageWriterRules, prompt.ToString(), ImageSchema, 0.8, [data], writtenBy, cancel);
        var left = count;
        var read = Read<Drafts>(reply);
        if (read?.Facts == false) return false;
        foreach (var d in (read?.Questions ?? []).OfType<Draft>())
        {
            if (left == 0) break;
            if (ToQuestion(d, domain, topic, "") is not { } q || PointsAtImage().IsMatch(q.Text)
                || Estimate().IsMatch(q.Text) || StandsOut(q)) continue;
            var answer = q.Options[0].Text;
            var description = Holds(image.Description, answer) ? PlainDescription : image.Description;
            q = q with { Images = [image with { Description = description }] };
            if (Duplicates.IsDuplicate(q, asked)) continue;
            if (await AnswerCheck.CheckImageAsync(q, notes, data, model, writtenBy, random, cancel) != CheckResult.Kept)
                continue;
            keep(q);
            left--;
        }
        return true;
    }

    private static bool Holds(string text, string answer) =>
        $" {Duplicates.Plain(text)} ".Contains($" {Duplicates.Plain(answer)} ");

    private static bool IsRepeat(Question question, IEnumerable<Question> known)
    {
        var text = Duplicates.Plain(question.Text);
        return Duplicates.IsDuplicate(question, known) || known.Any(k => Duplicates.Plain(k.Text) == text);
    }

    /// <summary>Whether the question is short, asks about the thing by its name, and no option gives that name.
    /// </summary>
    private static bool AsksAbout(Question question, string name)
    {
        // "Single sign-on (SSO)" may be asked about by either of its names.
        var names = name.Split('(', ')').Select(Singular).Where(n => n.Any(char.IsLetterOrDigit)).ToList();
        bool Has(string text) => names.Any(n => $" {Singular(text)} ".Contains($" {n} "));
        return names.Count > 0 && WordCount(names[0]) <= MaxNameWords
            && WordCount(question.Text) <= MaxNamedQuestionWords
            && Has(question.Text) && !question.Options.Any(o => Has(o.Text));
    }

    /// <summary>Whether the right answer can be picked for being much longer than the others.</summary>
    private static bool StandsOut(Question question)
    {
        var right = question.Options[0].Text;
        return WordCount(right) > ShortAnswerWords
            && right.Length > MaxLonger * question.Options.Skip(1).Max(o => o.Text.Length);
    }

    /// <summary>Whether this asks the same once more: the same answer, or for a named thing the same name with an
    /// answer that is not clearly another.</summary>
    private static bool SameAgain(Given now, Given earlier, bool named, string domain)
    {
        var sameAnswer = Core(now.Answer, domain) == Core(earlier.Answer, domain);
        if (!named) return sameAnswer;
        string name = $" {Singular(now.Name)} ", other = $" {Singular(earlier.Name)} ";
        if (!name.Contains(other) && !other.Contains(name)) return false;
        // The name is in most answers about a thing, so it tells nothing apart.
        var words = LongWords(now.Answer);
        var others = LongWords(earlier.Answer);
        words.ExceptWith(LongWords(now.Name));
        others.ExceptWith(LongWords(earlier.Name));
        var fewer = Math.Min(words.Count, others.Count);
        return sameAnswer || fewer > 0 && words.Count(others.Contains) >= 0.5 * fewer;
    }

    /// <summary>The words of a short right answer that are in the question but in no wrong answer, so that it can be
    /// picked for them: "PowerShell modules" with the answer "Azure PowerShell". Words of the exam area are in
    /// everything and tell nothing. Words count by their first five letters.</summary>
    private static List<string> EchoedWords(Question question, string domain)
    {
        static string Stem(string word) => word.Length > 5 ? word[..5] : word;

        var right = question.Options[0].Text;
        if (WordCount(right) >= ShortAnswerWords) return [];
        var asked = LongWords(question.Text).Select(Stem).ToHashSet();
        var elsewhere = question.Options.Skip(1).Select(o => o.Text).Append(domain).SelectMany(LongWords).Select(Stem).ToHashSet();
        return LongWords(right).Where(w => asked.Contains(Stem(w)) && !elsewhere.Contains(Stem(w))).ToList();
    }

    /// <summary>A text as <see cref="Duplicates"/> compares it, with "groups" as "group".</summary>
    private static string Singular(string text) => string.Join(' ', Duplicates.Plain(text).Split(' ')
        .Select(w => w.Length > 3 && w[^1] == 's' && w[^2] != 's' ? w[..^1] : w));

    /// <summary>An answer without articles and the words of its exam area, so that "Azure ExpressRoute" is
    /// "ExpressRoute" and "a subnet" is "Subnets".</summary>
    private static string Core(string answer, string domain)
    {
        var whole = Singular(answer);
        var core = string.Join(' ', whole.Split(' ')
            .Except([.. Singular(domain).Split(' '), "a", "an", "the", "en", "ett"]));
        return core.Length > 0 ? core : whole;
    }

    private static int WordCount(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>A statement as it reads without the signs of Markdown.</summary>
    private static string Unmarked(string statement) => statement.Replace("**", "").Replace("`", "");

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
        var questions = (Read<Drafts>(reply)?.Questions ?? []).OfType<Draft>()
            .Select(d => ToQuestion(d, domain.Name, topic.Name, ""))
            .OfType<Question>();
        var repeats = new HashSet<string>(asked, StringComparer.OrdinalIgnoreCase);
        return questions.Where(q => repeats.Add(q.Text)).ToList();
    }

    /// <summary>The draft as a question, or null if it cannot be one.</summary>
    /// <param name="explanation">What explains the answer if the model's own words speak of the notes.</param>
    private Question? ToQuestion(Draft d, string domain, string topic, string explanation)
    {
        if (string.IsNullOrWhiteSpace(d.Question) || string.IsNullOrWhiteSpace(d.Correct) || d.Wrong is null) return null;
        List<Option> options =
        [
            new(OneLine(d.Correct), true),
            .. d.Wrong.OfType<Wrong>().Where(w => !string.IsNullOrWhiteSpace(w.Text))
                .Take(3).Select(w => new Option(OneLine(w.Text), false, Unspoken(w.Why, ""))),
        ];
        if (options.Count < 4 || options.DistinctBy(o => o.Text, StringComparer.OrdinalIgnoreCase).Count() < 4) return null;
        if (options.Any(o => PointsAtOptions().IsMatch(o.Text)) || GivesAway(d.Question, d.Correct)
            || EchoesQuestion(d.Question, options)) return null;
        return new Question
        {
            Domain = domain,
            Topic = topic,
            Text = OneLine(d.Question),
            Options = options,
            Explanation = Unspoken(d.Explanation, explanation),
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

    /// <summary>Whether the right answer takes up the words of the question, and the wrong ones do so much less: it
    /// can be picked without knowing anything. Words count by their first five letters, so that "stores" is
    /// "storing".</summary>
    private static bool EchoesQuestion(string question, List<Option> options)
    {
        static HashSet<string> Stems(string text) => [.. LongWords(text).Select(w => w.Length > 5 ? w[..5] : w)];

        var asked = Stems(question);
        var right = Stems(options[0].Text);
        var shared = right.Count(asked.Contains);
        return right.Count >= 5 && shared >= 0.5 * right.Count
            && shared >= 2 + options.Skip(1).Max(o => Stems(o.Text).Count(asked.Contains));
    }

    /// <summary>The model's words on one line, or <paramref name="instead"/> if they speak of the notes.</summary>
    private static string Unspoken(string? text, string instead) =>
        OneLine(text) is var line && SpeaksOfNotes().IsMatch(line) ? instead : line;

    private static HashSet<string> LongWords(string text) =>
        [.. LongWord().Matches(text.ToLowerInvariant()).Select(m => m.Value)];

    [GeneratedRegex(@"\w{4,}")]
    private static partial Regex LongWord();

    /// <summary>The part of a topic's notes that one of its images stands in, with that image marked.</summary>
    internal static string ImageNotes(Topic topic, string file, int size)
    {
        const string mark = "[This image";
        var parts = NoteChunker.Split(Notes(topic, file), size);
        var part = parts.FirstOrDefault(p => p.Contains(mark, StringComparison.Ordinal)) ?? parts.FirstOrDefault() ?? "";
        // Where it is from says nothing about what it shows.
        return string.Join('\n', part.Split('\n')
            .Where(line => !line.StartsWith("Image source: ", StringComparison.Ordinal)));
    }

    /// <summary>The notes and the facts of the questions in the file. Questions a model wrote are left out:
    /// there can be hundreds, and the model would learn from itself.</summary>
    private static string Notes(Topic topic, string marked = "")
    {
        // Image lines keep their description only: the model cannot see the picture, and a file name says nothing.
        var notes = new StringBuilder().AppendJoin('\n', topic.Notes.ToString().Split('\n').Select(line =>
        {
            var text = line.TrimEnd();
            return ResearchParser.ImageDescription(text) is { } description
                ? $"[{(marked.Length > 0 && text.Contains(marked, StringComparison.Ordinal) ? "This image" : "Image")}" +
                    $": {description}]{line[text.Length..]}"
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

    /// <param name="Facts">Only asked for of an image: whether there is something to learn from it.</param>
    private sealed record Drafts(List<Draft>? Questions, bool? Facts = null);
    private sealed record Draft(
        int? Statement, string? Name, string? Question, string? Correct, string? Explanation, List<Wrong?>? Wrong);
    private sealed record Wrong(string Text, string? Why);

    private static readonly object Text = new { type = "string" };

    private static readonly object WriteSchema = SchemaFor(numbered: false, named: false);
    private static readonly object StatementSchema = SchemaFor(numbered: true, named: false);
    private static readonly object NamedSchema = SchemaFor(numbered: true, named: true);

    // The model says what it reads in the image before it asks about it.
    private static readonly object ImageSchema = new
    {
        type = "object",
        properties = new Dictionary<string, object>
        {
            ["shows"] = Text,
            ["facts"] = new { type = "boolean" },
            ["questions"] = new { type = "array", items = DraftSchema(numbered: false, named: false) },
        },
        required = new[] { "shows", "facts", "questions" },
    };

    /// <param name="numbered">Whether each question first says which statement it is about.</param>
    /// <param name="named">Whether the name of the thing asked about comes before the question.</param>
    private static object SchemaFor(bool numbered, bool named) => new
    {
        type = "object",
        properties = new { questions = new { type = "array", items = DraftSchema(numbered, named) } },
        required = new[] { "questions" },
    };

    private static object DraftSchema(bool numbered, bool named)
    {
        // The model writes the fields in this order.
        var fields = new Dictionary<string, object>();
        if (numbered) fields["statement"] = new { type = "integer" };
        if (named) fields["name"] = Text;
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
        return new { type = "object", properties = fields, required = fields.Keys.ToArray() };
    }
}
