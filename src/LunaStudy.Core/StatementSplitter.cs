using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>
/// Divides notes into statements: a list item, a table row or a sentence. Questions are asked one statement at a
/// time, so that the app and not the model decides what is covered.
/// </summary>
public static partial class StatementSplitter
{
    /// <summary>A shorter statement says too little on its own and is joined with its neighbour.</summary>
    private const int Short = 30;
    /// <summary>The share of a fact's words that another statement must have, for them to say the same.</summary>
    private const double SameWords = 0.8;
    private const string FactMark = "Fact:";

    [GeneratedRegex(@"^\s*#{1,6}\s+(?<text>.*?)[\s#]*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?<indent>\s*)([-*+]|\d+[.)])\s+(\[[ xX]\]\s+)?(?<text>.*)$")]
    private static partial Regex ListItem();

    /// <summary>A line with nothing to ask about: a code fence, a ruled line or an image.</summary>
    [GeneratedRegex(@"^\s*(```.*|~~~.*|([-*_]\s*){3,}|\[Image(:.*)?\]|!\[.*\]\(.*\))$")]
    private static partial Regex Nothing();

    [GeneratedRegex(@"^\s*(([-*+]|\d+[.)])\s+)?([^:]{0,30}:\s*)?(<?https?://\S+?>?|\[[^\]]*\]\([^)]*\))\.?$")]
    private static partial Regex LinkOnly();

    /// <summary>The line under the header of a table.</summary>
    [GeneratedRegex(@"^\s*\|?[\s:|-]*-[\s:|-]*$")]
    private static partial Regex TableRule();

    [GeneratedRegex(@"(?<=[.!?][""”')\]*_]*)(?<!\b(e\.g|i\.e|t\.ex|bl\.a|vs|approx)\.)\s+(?=[""“'(\[*_]*[\p{Lu}\d])")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    /// <summary>The statements of each part, in order. Headings, images and links on their own are left out, as is
    /// a "Fact:" line that says the same as another statement. All other text is in some statement.</summary>
    /// <param name="parts">The notes of one topic, in the parts they are split into.</param>
    public static List<List<string>> Split(IReadOnlyList<string> parts)
    {
        var reader = new Reader();
        foreach (var (part, text) in parts.Index()) reader.Read(part, text);
        var found = Join(reader.End());

        var said = found.Where(s => !s.Fact).Select(s => Words(s.Full)).ToList();
        var result = parts.Select(_ => new List<string>()).ToList();
        foreach (var statement in found)
        {
            if (statement.Fact)
            {
                var words = Words(statement.Full);
                if (said.Any(other => SaysTheSame(words, other))) continue;
                said.Add(words);
            }
            result[statement.Part].Add(statement.Full);
        }
        return result;
    }

    /// <param name="Lead">The heading, lead-in line or table header it belongs to, or empty.</param>
    private sealed record Found(int Part, string Lead, string Text, bool Fact = false)
    {
        public string Full => Lead.Length == 0 ? Text : $"{Lead.TrimEnd(':')}: {Text}";
    }

    private static List<Found> Join(List<Found> found)
    {
        for (var i = 0; i < found.Count; i++)
        {
            var it = found[i];
            if (it.Fact || it.Text.Length >= Short) continue;
            bool Near(int n, bool sameLead) => n >= 0 && n < found.Count && !found[n].Fact
                && found[n].Part == it.Part && (!sameLead || found[n].Lead == it.Lead);

            if (Near(i - 1, true)) found[i - 1] = found[i - 1] with { Text = $"{found[i - 1].Text} {it.Text}" };
            else if (Near(i + 1, true)) found[i + 1] = found[i + 1] with { Text = $"{it.Text} {found[i + 1].Text}" };
            else if (Near(i - 1, false)) found[i - 1] = found[i - 1] with { Text = $"{found[i - 1].Text} {it.Full}" };
            else continue;
            found.RemoveAt(i--);
        }
        return found;
    }

    private static HashSet<string> Words(string text) => [.. Word().Matches(text.ToLowerInvariant()).Select(m => m.Value)];

    private static bool SaysTheSame(HashSet<string> fact, HashSet<string> other) =>
        fact.Count(other.Contains) >= SameWords * fact.Count
        // A number of its own is something of its own to ask about.
        && fact.Where(w => w.Any(char.IsDigit)).All(other.Contains);

    /// <summary>Goes through the lines. What a line belongs to is remembered from one part to the next.</summary>
    private sealed class Reader
    {
        private readonly List<Found> found = [];
        private readonly StringBuilder paragraph = new();
        /// <summary>The open list item and those it is inside, with their indents.</summary>
        private readonly List<(int Indent, string Text)> items = [];
        private string heading = "";
        private string leadIn = "";
        private string header = "";
        /// <summary>A lead-in that nothing has been put under yet. It is a statement if nothing is.</summary>
        private Found? unused;
        private bool itemOpen;
        private int part;

        public void Read(int number, string text)
        {
            part = number;
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
                Read(lines[i].TrimEnd(), i + 1 < lines.Length ? lines[i + 1] : "");
            // A part is the context of its statements, so none runs on into the next one.
            EndParagraph();
            EndItem();
        }

        public List<Found> End()
        {
            DropLeadIn();
            return found;
        }

        private void Read(string line, string next)
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0)
            {
                EndParagraph();
                EndItem();
                header = "";
            }
            else if (trimmed.StartsWith(FactMark, StringComparison.Ordinal))
            {
                EndAll();
                found.Add(new Found(part, "", trimmed[FactMark.Length..].Trim(), true));
            }
            else if (Heading().Match(line) is { Success: true } title)
            {
                EndAll();
                heading = title.Groups["text"].Value;
            }
            else if (Nothing().IsMatch(line) || LinkOnly().IsMatch(line) || TableRule().IsMatch(line))
            {
                EndParagraph();
                EndItem();
            }
            else if (trimmed.StartsWith('|'))
            {
                EndParagraph();
                EndItem();
                var cells = string.Join(" | ", trimmed.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                if (cells.Length == 0) return;
                if (next.Contains('-') && TableRule().IsMatch(next)) header = cells;
                else Add(Under(header), cells);
            }
            else if (ListItem().Match(line) is { Success: true } item)
            {
                EndParagraph();
                EndItem();
                var indent = item.Groups["indent"].Length;
                items.RemoveAll(open => open.Indent >= indent);
                items.Add((indent, item.Groups["text"].Value.Trim()));
                itemOpen = true;
            }
            else if (itemOpen)
            {
                items[^1] = (items[^1].Indent, $"{items[^1].Text} {trimmed}");
            }
            else
            {
                if (paragraph.Length == 0)
                {
                    DropLeadIn();
                    items.Clear();
                    header = "";
                }
                else paragraph.Append(' ');
                paragraph.Append(trimmed);
            }
        }

        /// <summary>The heading and lead-in, and what else the next statement stands under.</summary>
        private string Under(string more)
        {
            unused = null;
            return string.Join(" - ", new[] { heading, leadIn.TrimEnd(':'), more }.Where(s => s.Length > 0));
        }

        private void Add(string lead, string text) => found.Add(new Found(part, lead, text));

        private void EndItem()
        {
            if (!itemOpen) return;
            itemOpen = false;
            var text = items[^1].Text;
            // One that ends in a colon only leads in to the items under it.
            if (text.Length == 0 || text.EndsWith(':')) return;
            Add(Under(string.Join(" - ", items.SkipLast(1).Select(i => i.Text.TrimEnd(':')))), text);
        }

        private void EndParagraph()
        {
            if (paragraph.Length == 0) return;
            var sentences = SentenceEnd().Split(paragraph.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            paragraph.Clear();
            if (sentences.Count > 0 && sentences[^1].EndsWith(':'))
            {
                leadIn = sentences[^1];
                unused = new Found(part, "", leadIn);
                sentences.RemoveAt(sentences.Count - 1);
            }
            foreach (var sentence in sentences) Add("", sentence);
        }

        private void DropLeadIn()
        {
            if (unused is not null) found.Add(unused);
            unused = null;
            leadIn = "";
        }

        private void EndAll()
        {
            EndParagraph();
            EndItem();
            DropLeadIn();
            items.Clear();
            header = "";
            heading = "";
        }
    }
}
