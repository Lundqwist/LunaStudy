using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

public enum CheckResult
{
    Kept,
    /// <summary>The model did not choose the marked answer.</summary>
    WrongAnswer,
    /// <summary>The model gave no sentence from the notes, or one too short to settle anything.</summary>
    NoQuote,
    /// <summary>The sentence the model gave is not in the notes.</summary>
    QuoteNotFound,
    /// <summary>The first round agreed with the marked answer, the second did not.</summary>
    SecondRoundDiffered,
    /// <summary>The model guessed the marked answer of an image question twice without the image.</summary>
    ImageNotNeeded,
    /// <summary>The image question is of a kind the model cannot be trusted with: colours, shades, places on a map or
    /// values that have to be read by eye.</summary>
    UnreliableKind,
    /// <summary>Asked without the options, the model did not come to the marked answer of an image question.</summary>
    FreeAnswerDiffered,
}

/// <summary>
/// Has a model answer one question from its notes without knowing the marked answer. The model must quote the
/// sentence that settles it, and must give the marked answer twice, with the options in two different orders.
/// </summary>
public static partial class AnswerCheck
{
    private const int MinQuote = 15;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private const string CheckerRules =
        """
        You check exam questions against the notes. Be strict. Use only the notes, not what you know yourself.
        Every condition in the question has to be met by the answer.
        """;

    private const string ImageCheckerRules =
        """
        You check exam questions about an image against the image and the notes around it. Be strict. Use only what is
        seen in the image and stated in the notes, not what you know yourself.
        Every condition in the question has to be met by the answer.
        """;

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"^[ \t]*([-*+]|\d+[.)])[ \t]+(\[[ xX]\][ \t]+)?", RegexOptions.Multiline)]
    private static partial Regex ListMark();

    [GeneratedRegex(@"[*_`#>|~\[\]\\]")]
    private static partial Regex MarkdownSign();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // The order of the fields matters: the model writes them one after another, so it has to find support first.
    private static readonly object Schema = new
    {
        type = "object",
        properties = new
        {
            quote = new { type = "string" },
            reason = new { type = "string" },
            answer = new { type = "integer" },
        },
        required = new[] { "quote", "reason", "answer" },
    };

    /// <param name="notes">The notes the question was written from.</param>
    /// <param name="model">The writer of the question, or another model for a second opinion.</param>
    public static async Task<CheckResult> CheckAsync(
        Question question, string notes, ILanguageModel model, Random random, CancellationToken cancel = default)
    {
        // The model names one option, so a question with any other number of right ones cannot pass.
        if (question.CorrectCount != 1) return CheckResult.WrongAnswer;

        var first = QuestionBank.Shuffle(question.Options, random);
        var result = await AskAsync(question.Text, first, notes, model, cancel);
        if (result != CheckResult.Kept) return result;

        // The marked answer gets another number the second time.
        List<Option> second;
        do second = QuestionBank.Shuffle(question.Options, random);
        while (second.Count > 1 && second.FindIndex(o => o.Correct) == first.FindIndex(o => o.Correct));
        return await AskAsync(question.Text, second, notes, model, cancel) == CheckResult.Kept
            ? CheckResult.Kept
            : CheckResult.SecondRoundDiffered;
    }

    private const string SorterRules = "You sort exam questions about images by what it takes to answer them.";

    private const string ViewerRules = "You answer questions about an image. Look carefully and say only what can be seen or read in it.";

    private const string ComparerRules = "You compare an answer with the options of a question. Be strict.";

    private const string GuesserRules = "You are a clever student taking a test without having seen its picture.";

    // The kinds of question a small model that sees gets wrong again and again, also when it agrees with itself. Each
    // group is asked about by itself: asked together with the others, a value to be estimated is seen everywhere.
    private static readonly (string Ask, object Schema)[] Kinds =
    [
        ("""
         "shade": Is the answer told only by colours or shades, such as how dark an area is?
         "place": Does it ask which country, state, county or other part of a geographic map?
         """, YesOrNo("shade", "place")),
        ("""
         "estimate": Is the answer a value that is printed nowhere in the image, so that it has to be estimated from
         where a point, line, bar or box lies against an axis? False if it asks which one is highest, lowest or larger.
         """, YesOrNo("estimate")),
    ];

    private static object YesOrNo(params string[] names) => new
    {
        type = "object",
        properties = names.ToDictionary(n => n, _ => new { type = "boolean" }),
        required = names,
    };

    private static readonly object FreeSchema = new
    {
        type = "object",
        properties = new { seen = new { type = "string" }, answer = new { type = "string" } },
        required = new[] { "seen", "answer" },
    };

    private static readonly object ChoiceSchema = new
    {
        type = "object",
        properties = new { reason = new { type = "string" }, answer = new { type = "integer" } },
        required = new[] { "reason", "answer" },
    };

    // Looking comes first, as the quote does for text. Then each option is judged on its own, since a model that only
    // names one option can miss that another is right too.
    private static readonly object ImageSchema = new
    {
        type = "object",
        properties = new
        {
            seen = new { type = "string" },
            options = new
            {
                type = "array",
                minItems = 4,
                maxItems = 4,
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        number = new { type = "integer" },
                        reason = new { type = "string" },
                        correct = new { type = "boolean" },
                    },
                    required = new[] { "number", "reason", "correct" },
                },
            },
            answer = new { type = "integer" },
        },
        required = new[] { "seen", "options", "answer" },
    };

    /// <summary>The check of a question on an image. It must not be of a kind the model cannot be trusted with. The
    /// model must come to the marked answer on its own, without the options, and pick it twice with the image, in two
    /// orders. It must not guess it twice without the image, as the question would then not need the image. The
    /// cheapest way to fail comes first.</summary>
    internal static async Task<CheckResult> CheckImageAsync(
        Question question, string notes, byte[] image, ILanguageModel model, string name, Random random,
        CancellationToken cancel)
    {
        if (question.CorrectCount != 1) return CheckResult.WrongAnswer;

        var first = QuestionBank.Shuffle(question.Options, random);
        if (await SortedOutAsync()) return CheckResult.UnreliableKind;
        if (!await AnswersFreelyAsync()) return CheckResult.FreeAnswerDiffered;
        if (!await PicksAsync(first)) return CheckResult.WrongAnswer;
        List<Option> second;
        do second = QuestionBank.Shuffle(question.Options, random);
        while (second.Count > 1 && second.FindIndex(o => o.Correct) == first.FindIndex(o => o.Correct));
        if (!await PicksAsync(second)) return CheckResult.SecondRoundDiffered;
        return await GuessesAsync(first) && await GuessesAsync(second) ? CheckResult.ImageNotNeeded : CheckResult.Kept;

        async Task<bool> SortedOutAsync()
        {
            foreach (var (ask, schema) in Kinds)
            {
                var prompt = new StringBuilder("A multiple choice question about the image:\n")
                    .AppendLine(question.Text);
                foreach (var o in first) prompt.AppendLine($"  - {o.Text}");
                prompt.AppendLine().AppendLine("Do not answer it. Say what kind of question it is.").AppendLine(ask);
                var reply = await model.CompleteAsync(SorterRules, prompt.ToString(), schema, 0, [image], name, cancel);
                // No answer sorts nothing out, but the other rounds are still to come.
                if (Read<Dictionary<string, bool>>(reply)?.ContainsValue(true) == true) return true;
            }
            return false;
        }

        // Without options there is nothing to be led by, and then a value read by eye often comes out differently.
        async Task<bool> AnswersFreelyAsync()
        {
            var prompt = new StringBuilder($"Question: {question.Text}").AppendLine().AppendLine().AppendLine(
                """
                First write in "seen" what in the image settles this, read carefully. Then answer in "answer", as short
                as you can. If the image does not show it clearly enough to be sure, answer "unknown".
                """);
            var free = Read<Free>(
                await model.CompleteAsync(ViewerRules, prompt.ToString(), FreeSchema, 0, [image], name, cancel));
            if (string.IsNullOrWhiteSpace(free?.Answer)) return false;

            prompt.Clear().AppendLine($"Question: {question.Text}").AppendLine($"Someone answered: {free.Answer}")
                .AppendLine();
            Number(prompt, first);
            prompt.AppendLine().AppendLine(
                """
                Give in "answer" the number of the option that says the same as that answer. A number has to be the
                same, not merely near. Give 0 if none says the same, or if the answer is unknown.
                """);
            var match = await model.CompleteAsync(ComparerRules, prompt.ToString(), ChoiceSchema, 0, [], name, cancel);
            return IsMarked(Read<Reply>(match), first);
        }

        async Task<bool> PicksAsync(List<Option> options)
        {
            var prompt = new StringBuilder("Notes:\n").AppendLine(notes)
                .AppendLine().AppendLine($"Question: {question.Text}");
            Number(prompt, options);
            prompt.AppendLine().AppendLine(
                """
                First write in "seen" what in the image settles the question, read carefully.
                Then in "options" take every option in turn, whatever you found before it: give in "reason" one
                sentence that holds it against each condition of the question, and in "correct" whether it meets them.
                Then give in "answer" the number of the one correct option. Give 0 if the image cannot be read, if it
                does not show the answer, if none or more than one option is correct, or if the answer is a number that
                is neither printed in the image nor follows exactly from printed numbers.
                """);
            var reply = Read<Reply>(await model.CompleteAsync(
                ImageCheckerRules, prompt.ToString(), ImageSchema, 0, [image], name, cancel));
            // No other option may be judged correct either.
            return IsMarked(reply, options)
                && (reply!.Options ?? []).All(o => o is null || !o.Correct || o.Number == reply.Answer);
        }

        // It has to guess: asked whether the notes settle it, a model says no to what common knowledge answers.
        async Task<bool> GuessesAsync(List<Option> options)
        {
            var prompt = new StringBuilder("Notes:\n").AppendLine(notes)
                .AppendLine().AppendLine($"Question: {question.Text}");
            Number(prompt, options);
            prompt.AppendLine().AppendLine(
                """
                The question is about an image that you are not given. Guess from the notes, the wording and common
                knowledge which option is most likely right. Give its number in "answer"; always guess one.
                """);
            var reply = await model.CompleteAsync(GuesserRules, prompt.ToString(), ChoiceSchema, 0, [], name, cancel);
            return IsMarked(Read<Reply>(reply), options);
        }
    }

    private static void Number(StringBuilder prompt, List<Option> options)
    {
        foreach (var (n, o) in options.Index()) prompt.AppendLine($"  {n + 1}) {o.Text}");
    }

    private static bool IsMarked(Reply? reply, List<Option> options) =>
        reply?.Answer is { } answer && answer >= 1 && answer <= options.Count && options[answer - 1].Correct;

    private static async Task<CheckResult> AskAsync(
        string question, List<Option> options, string notes, ILanguageModel model, CancellationToken cancel)
    {
        var prompt = new StringBuilder("Notes:\n").AppendLine(notes)
            .AppendLine().AppendLine($"Question: {question}");
        foreach (var (n, o) in options.Index()) prompt.AppendLine($"  {n + 1}) {o.Text}");
        prompt.AppendLine().AppendLine(
            """
            First copy into "quote" the one sentence or line of the notes that settles the question, word for word.
            Then give in "reason" one sentence that holds each condition of the question against the quote.
            Then give in "answer" the number of the one correct option. Give 0 if the notes do not contain the answer,
            or if none or more than one option is correct.
            """);

        var reply = Read<Reply>(await model.CompleteAsync(CheckerRules, prompt.ToString(), Schema, 0, cancel));
        if (reply is null) return CheckResult.NoQuote;
        if (reply.Answer is not { } answer || answer < 1 || answer > options.Count || !options[answer - 1].Correct)
            return CheckResult.WrongAnswer;

        // The model may put quotation marks around the quote, or a full stop where the notes have none.
        var quote = Plain(reply.Quote ?? "").Trim(' ', '"', '\'', '“', '”', '.', '…');
        if (quote.Length < MinQuote) return CheckResult.NoQuote;
        return Plain(notes).Contains(quote, StringComparison.Ordinal) ? CheckResult.Kept : CheckResult.QuoteNotFound;
    }

    /// <summary>The words of a text, without case, extra spaces, list marks and Markdown signs.</summary>
    private static string Plain(string text)
    {
        text = ListMark().Replace(Link().Replace(text, "$1"), "");
        return Spaces().Replace(MarkdownSign().Replace(text, ""), " ").Trim().ToLowerInvariant();
    }

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <param name="Options">Only asked for of an image: what the model says of each option.</param>
    private sealed record Reply(string? Quote, string? Reason, int? Answer, List<Verdict?>? Options = null);
    private sealed record Verdict(int Number, bool Correct);
    private sealed record Free(string? Answer);
}
