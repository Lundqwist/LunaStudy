using System.Text;

namespace LunaStudy.Core;

/// <summary>Tells when a question asks what another one already does.</summary>
public static class Duplicates
{
    /// <summary>The share of words two questions with the same answer must have in common.</summary>
    private const double SharedWords = 0.6;

    public static bool IsDuplicate(Question question, IEnumerable<Question> others)
    {
        var text = Plain(question.Text);
        var words = Words(text);
        var answers = Answers(question);
        var images = Images(question);
        return others.Any(other =>
        {
            // The same words about another picture ask something else.
            if (!images.SetEquals(Images(other))) return false;
            var otherText = Plain(other.Text);
            if (text == otherText) return true;
            if (!answers.SequenceEqual(Answers(other))) return false;
            var otherWords = Words(otherText);
            var shared = words.Count(otherWords.Contains);
            return shared >= SharedWords * (words.Count + otherWords.Count - shared);
        });
    }

    private static HashSet<string> Words(string plain) => [.. plain.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static IEnumerable<string> Answers(Question question) =>
        question.Options.Where(o => o.Correct).Select(o => Plain(o.Text)).Order(StringComparer.Ordinal);

    private static HashSet<string> Images(Question question) => [.. question.Images.Select(i => i.Hash)];

    /// <summary>Without case, punctuation and extra spaces.</summary>
    private static string Plain(string text)
    {
        // Composed, so that "å" typed as one character equals "a" followed by a ring.
        var lower = text.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        // Punctuation parts words. "#" and "%" do not count as it, or "C#" would be "C".
        var spaced = string.Concat(lower.Select(c => char.IsPunctuation(c) && c is not ('#' or '%') ? ' ' : c));
        var plain = string.Join(' ', spaced.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // An answer such as "!" is nothing but punctuation.
        return plain.Length > 0 ? plain : lower.Trim();
    }
}
