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

    // A number of more digits than three is taken for a year that a wrapped line starts with.
    [GeneratedRegex(@"^(?<indent>\s*)([-*+]|(?<number>\d{1,3})[.)])\s+(\[[ xX]\]\s+)?(?<text>.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\s*(?<mark>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex CodeFence();

    /// <summary>A line with nothing to ask about: a ruled line, or images and nothing else.</summary>
    [GeneratedRegex(@"^\s*(([-*_]\s*){3,}|\[Image(:[^\]]*)?\]|(!\[(\\.|[^\]\\])*\]\(([^()]|\([^()]*\))*\)\s*)+)$")]
    private static partial Regex Nothing();

    [GeneratedRegex(@"^\s*(\[Image(:[^\]]*)?\]|!\[)")]
    private static partial Regex Picture();

    /// <summary>The first line, when it says which file the text came from. An address is a link on its own.</summary>
    [GeneratedRegex(@"^Source: [^|]+\.(pdf|docx|md|markdown|txt|html?)$", RegexOptions.IgnoreCase)]
    private static partial Regex SourceFile();

    /// <summary>A link on its own, or one after a word that only says it is a link. Other text before a link is
    /// something to ask about.</summary>
    [GeneratedRegex(@"^\s*(([-*+]|\d+[.)])\s+)?((sources?|links?|read more|see( also)?|more|references?|källa|källor|länk|läs mer|se( även)?)\s*:\s*)?(<?https?://\S+?>?|\[[^\]]*\]\(([^()]|\([^()]*\))*\))\.?$",
        RegexOptions.IgnoreCase)]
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
        var found = Join(new Reader().Read(parts));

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
        // What leads in to other lines is a statement of its own if nothing comes under it.
        private Found? unusedLeadIn;
        private Found? unusedHeader;
        private (int Indent, Found Found)? unusedItem;
        private bool itemOpen;
        /// <summary>What the open code block started with, or null outside one.</summary>
        private string? fence;
        private int part;
        private bool started;
        /// <summary>Whether there has been an image, so that a line may tell where one is from.</summary>
        private bool pictured;
        /// <summary>Whether the line of a drawing's words is cut in two by the end of a part.</summary>
        private bool inWords;

        public List<Found> Read(IReadOnlyList<string> parts)
        {
            var lines = new List<(int Part, string Text)>();
            foreach (var (number, text) in parts.Index())
            {
                var split = text.ReplaceLineEndings("\n").Split('\n');
                // The break that ends a part is not a blank line.
                var count = split[^1].Length == 0 ? split.Length - 1 : split.Length;
                var added = split.Take(count).Select(line => (number, line.TrimEnd())).ToList();
                // The rest of a long line of words from a drawing is no more to ask about than its start.
                if (inWords && added.Count > 0) added.RemoveAt(0);
                inWords = split[^1].Length > 0 && (inWords && split.Length == 1
                    || split[^1].StartsWith(SourceImage.WordsMark, StringComparison.Ordinal));
                lines.AddRange(added);
            }
            foreach (var (i, (number, line)) in lines.Index())
            {
                if (number != part)
                {
                    // A part is the context of its statements, so none runs on into the next one.
                    EndParagraph();
                    EndItem();
                    part = number;
                }
                Read(line, i + 1 < lines.Count ? lines[i + 1].Text : "");
                started |= line.Length > 0;
            }
            EndAll();
            return found;
        }

        private void Read(string line, string next)
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0)
            {
                EndParagraph();
                EndItem();
                DropHeader();
            }
            else if (trimmed.StartsWith(FactMark, StringComparison.Ordinal))
            {
                EndAll();
                found.Add(new Found(part, "", trimmed[FactMark.Length..].Trim(), true));
            }
            else if (fence is null ? CodeFence().IsMatch(line) : trimmed.Length >= fence.Length && trimmed.All(c => c == fence[0]))
            {
                EndParagraph();
                EndItem();
                fence = fence is null ? CodeFence().Match(line).Groups["mark"].Value : null;
            }
            // In a code block a "#" starts a comment and not a heading.
            else if (fence is not null) Continue(trimmed);
            else if (Heading().Match(line) is { Success: true } title)
            {
                EndAll();
                heading = title.Groups["text"].Value;
            }
            else if (Nothing().IsMatch(line) || LinkOnly().IsMatch(line) || !started && SourceFile().IsMatch(line)
                || TableRule().IsMatch(line) || pictured && (trimmed.StartsWith("Image source: ", StringComparison.Ordinal)
                    || trimmed.StartsWith(SourceImage.WordsMark, StringComparison.Ordinal)))
            {
                pictured |= Picture().IsMatch(line);
                EndParagraph();
                EndItem();
            }
            else if (trimmed.StartsWith('|'))
            {
                EndParagraph();
                EndItem();
                var cells = string.Join(" | ", trimmed.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                if (cells.Length == 0) return;
                if (next.Contains('-') && TableRule().IsMatch(next))
                {
                    DropHeader();
                    DropItem();
                    header = cells;
                    unusedHeader = new Found(part, "", cells);
                }
                else
                {
                    unusedHeader = null;
                    Add(Under(header), cells);
                }
            }
            else if (ListItem().Match(line) is { Success: true } item
                // Only a list that starts at one can break into a sentence.
                && (paragraph.Length == 0 || item.Groups["number"].Value is "" or "1"))
            {
                EndParagraph();
                EndItem();
                DropHeader();
                var indent = item.Groups["indent"].Length;
                if (indent > unusedItem?.Indent) unusedItem = null;
                DropItem();
                items.RemoveAll(open => open.Indent >= indent);
                items.Add((indent, Plain(item.Groups["text"].Value.Trim())));
                itemOpen = true;
            }
            else if (itemOpen)
            {
                items[^1] = (items[^1].Indent, $"{items[^1].Text} {Plain(trimmed)}");
            }
            else Continue(Plain(trimmed));
        }

        /// <summary>Without the mark that says that a line is not a heading.</summary>
        private static string Plain(string line) => line.StartsWith("\\#", StringComparison.Ordinal) ? line[1..] : line;

        /// <summary>Adds a line to the paragraph, or starts one with it.</summary>
        private void Continue(string line)
        {
            if (paragraph.Length == 0)
            {
                DropItem();
                DropHeader();
                DropLeadIn();
                items.Clear();
            }
            else paragraph.Append(' ');
            paragraph.Append(line);
        }

        /// <summary>The heading and lead-in, and what else the next statement stands under.</summary>
        private string Under(string more)
        {
            unusedLeadIn = null;
            return string.Join(" - ", new[] { heading, leadIn.TrimEnd(':'), more }.Where(s => s.Length > 0));
        }

        private void Add(string lead, string text)
        {
            DropItem();
            found.Add(new Found(part, lead, text));
        }

        private void EndItem()
        {
            if (!itemOpen) return;
            itemOpen = false;
            var (indent, text) = items[^1];
            if (text.Length == 0) return;
            var lead = Under(string.Join(" - ", items.SkipLast(1).Select(i => i.Text.TrimEnd(':'))));
            // One that ends in a colon leads in to the items under it.
            if (text.EndsWith(':')) unusedItem = (indent, new Found(part, lead, text));
            else Add(lead, text);
        }

        private void EndParagraph()
        {
            if (paragraph.Length == 0) return;
            var sentences = SentenceEnd().Split(paragraph.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            paragraph.Clear();
            var last = sentences.Count > 0 && sentences[^1].EndsWith(':') ? sentences[^1] : null;
            if (last is not null) sentences.RemoveAt(sentences.Count - 1);
            foreach (var sentence in sentences) Add("", sentence);
            if (last is null) return;
            leadIn = last;
            unusedLeadIn = new Found(part, "", last);
        }

        private void DropItem()
        {
            if (unusedItem is { } item) found.Add(item.Found);
            unusedItem = null;
        }

        private void DropHeader()
        {
            if (unusedHeader is not null) found.Add(unusedHeader);
            unusedHeader = null;
            header = "";
        }

        private void DropLeadIn()
        {
            if (unusedLeadIn is not null) found.Add(unusedLeadIn);
            unusedLeadIn = null;
            leadIn = "";
        }

        private void EndAll()
        {
            EndParagraph();
            EndItem();
            DropItem();
            DropHeader();
            DropLeadIn();
            items.Clear();
            heading = "";
        }
    }
}
