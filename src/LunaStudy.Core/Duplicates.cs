using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Tells when a question asks what another one already does. In doubt it does not: losing a good
/// question is worse than a near-repeat now and then.</summary>
public static partial class Duplicates
{
    /// <summary>The share of words two questions with the same answer must have in common.</summary>
    private const double SharedWords = 0.6;

    private static readonly string[] Negations = ["not", "never", "no", "except", "cannot", "inte", "ej", "aldrig"];
    private static readonly string[] YesOrNo = ["yes", "no", "true", "false", "ja", "nej", "sant", "falskt"];
    // Without "en" and "ett", which are also the Swedish "a".
    private static readonly string[] NumberWords =
    [
        "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "två", "tre", "fyra", "fem", "sex", "sju", "åtta", "nio", "tio",
    ];
    /// <summary>What may stand around a sign that is asked about.</summary>
    private static readonly char[] AroundSigns = "\"'`“”‘’«»(),;".ToCharArray();

    [GeneratedRegex(@"n['’]t\b")]
    private static partial Regex Contraction();

    public static bool IsDuplicate(Question question, IEnumerable<Question> others)
    {
        var text = Plain(question.Text);
        var words = Words(text);
        var names = NamesAndNumbers(question.Text);
        var options = Options(question);
        var answers = Answers(question);
        var images = Images(question);
        return others.Any(other =>
        {
            // The same words about another picture ask something else.
            if (!images.SetEquals(Images(other))) return false;
            var otherText = Plain(other.Text);
            // "Which of these is correct?" with other things to choose from is another question.
            if (text == otherText) return options.Overlaps(Options(other));
            // "Yes" answers any number of questions, and word order may be all that tells them apart.
            if (!answers.SequenceEqual(Answers(other)) || answers.All(YesOrNo.Contains)) return false;
            var otherWords = Words(otherText);
            if (words.Overlaps(Negations) != otherWords.Overlaps(Negations)) return false;
            // Each has a name or number of its own, such as "LRS" and "ZRS".
            if (words.Except(otherWords).Any(names.Contains)
                && otherWords.Except(words).Any(NamesAndNumbers(other.Text).Contains)) return false;
            var shared = words.Count(otherWords.Contains);
            return shared >= SharedWords * (words.Count + otherWords.Count - shared);
        });
    }

    private static HashSet<string> Words(string plain) => [.. plain.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static HashSet<string> NamesAndNumbers(string text)
    {
        var result = new HashSet<string>();
        var sentenceStart = true;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = Words(Plain(word));
            // A first word has a capital whatever it is, so only one further in counts there.
            var capital = sentenceStart
                ? word.SkipWhile(c => !char.IsLetterOrDigit(c)).Skip(1).Any(char.IsUpper)
                : word.Any(char.IsUpper);
            if (capital || word.Any(char.IsDigit) || parts.Overlaps(NumberWords)) result.UnionWith(parts);
            sentenceStart = word.TrimEnd(AroundSigns) is [.., '.' or '!' or '?'];
        }
        return result;
    }

    private static HashSet<string> Options(Question question) => [.. question.Options.Select(o => Plain(o.Text))];

    private static IEnumerable<string> Answers(Question question) =>
        question.Options.Where(o => o.Correct).Select(o => Plain(o.Text)).Order(StringComparer.Ordinal);

    private static HashSet<string> Images(Question question) => [.. question.Images.Select(i => i.Hash)];

    /// <summary>Without case, punctuation and extra spaces.</summary>
    internal static string Plain(string text)
    {
        // Composed, so that "å" typed as one character equals "a" followed by a ring.
        var lower = Contraction().Replace(text.Normalize(NormalizationForm.FormC).ToLowerInvariant(), " not");
        var words = lower.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("–" or "—"))
            .SelectMany(Parts)
            .ToList();
        // A question mark set apart from its sentence.
        if (words.Count > 1 && words[^1] is "?" or ".") words.RemoveAt(words.Count - 1);
        return words.Count > 0 ? string.Join(' ', words) : lower.Trim();
    }

    private static string[] Parts(string word)
    {
        // A word of signs only, such as "&&" or "??", is what is asked about.
        if (!word.Any(char.IsLetterOrDigit))
            return [word.Trim(AroundSigns) is { Length: > 0 } sign ? sign : word];
        // Punctuation parts words. "#" and "%" do not count as it, or "C#" would be "C", and nor does a minus sign.
        return string.Concat(word.Select((c, i) => char.IsPunctuation(c) && c is not ('#' or '%') && !IsMinus(word, i)
                ? ' ' : c))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsMinus(string word, int i) =>
        word[i] == '-' && i + 1 < word.Length && char.IsDigit(word[i + 1])
        && (i == 0 || !char.IsLetterOrDigit(word[i - 1]));
}
