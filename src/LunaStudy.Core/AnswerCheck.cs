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
    /// <summary>The model chose the marked answer of an image question without the image.</summary>
    ImageNotNeeded,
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

    /// <summary>The check of a question on an image. The model must give the marked answer twice with the image, in
    /// two orders, and must not give it from the notes alone, as the question would then not need the image.</summary>
    internal static async Task<CheckResult> CheckImageAsync(
        Question question, string notes, byte[] image, ILanguageModel model, string name, Random random,
        CancellationToken cancel)
    {
        if (question.CorrectCount != 1) return CheckResult.WrongAnswer;

        var first = QuestionBank.Shuffle(question.Options, random);
        if (!await PicksAsync(first, [image])) return CheckResult.WrongAnswer;
        List<Option> second;
        do second = QuestionBank.Shuffle(question.Options, random);
        while (second.Count > 1 && second.FindIndex(o => o.Correct) == first.FindIndex(o => o.Correct));
        if (!await PicksAsync(second, [image])) return CheckResult.SecondRoundDiffered;
        return await PicksAsync(second, []) ? CheckResult.ImageNotNeeded : CheckResult.Kept;

        async Task<bool> PicksAsync(List<Option> options, IReadOnlyList<byte[]> images)
        {
            var prompt = new StringBuilder("Notes:\n").AppendLine(notes)
                .AppendLine().AppendLine($"Question: {question.Text}");
            foreach (var (n, o) in options.Index()) prompt.AppendLine($"  {n + 1}) {o.Text}");
            prompt.AppendLine().AppendLine(images.Count > 0
                ? """
                  First write in "seen" what in the image settles the question, read carefully.
                  Then in "options" take every option in turn, whatever you found before it: give in "reason" one
                  sentence that holds it against each condition of the question, and in "correct" whether it meets them.
                  Then give in "answer" the number of the one correct option. Give 0 if the image cannot be read, if it
                  does not show the answer, if none or more than one option is correct, or if the answer is a number that
                  is neither printed in the image nor follows exactly from printed numbers.
                  """
                : """
                  The question is about an image that you are not given. Say what the notes alone settle.
                  First write in "seen" the words of the notes that settle the question, or nothing.
                  Then in "options" give for every option in "reason" one sentence on it, and in "correct" whether the
                  notes show it to be correct.
                  Then give in "answer" the number of the option that the notes show to be correct. Give 0 if the notes
                  alone do not settle it. Do not guess.
                  """);
            var reply = Read(await model.CompleteAsync(
                images.Count > 0 ? ImageCheckerRules : CheckerRules, prompt.ToString(), ImageSchema, 0, images, name,
                cancel));
            if (reply?.Answer is not { } answer || answer < 1 || answer > options.Count || !options[answer - 1].Correct)
                return false;
            // With the image no other option may be judged correct either.
            return images.Count == 0 || (reply.Options ?? []).All(o => o is null || !o.Correct || o.Number == answer);
        }
    }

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

        var reply = Read(await model.CompleteAsync(CheckerRules, prompt.ToString(), Schema, 0, cancel));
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

    private static Reply? Read(string json)
    {
        try { return JsonSerializer.Deserialize<Reply>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <param name="Options">Only asked for of an image: what the model says of each option.</param>
    private sealed record Reply(string? Quote, string? Reason, int? Answer, List<Verdict?>? Options = null);
    private sealed record Verdict(int Number, bool Correct);
}
