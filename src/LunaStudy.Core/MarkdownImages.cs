using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>
/// Puts the lines of the images of a Markdown file into its text. A line of images only gets them in its place.
/// Those inside a sentence, list or table go after it, so that nothing is cut in two. What is in code is left.
/// </summary>
internal sealed partial class MarkdownImages(string origin, FileText.Files files)
{
    // No "![" in the description, so that a strange line cannot make the search slow.
    [GeneratedRegex(@"!\[(?<alt>(?:\\(?!!\[).|(?!!\[)[^\]\\])*)\](?:\((?>\s*)(?<path><[^<>]*>|(?>(?:[^()\s]|\([^()\s]*\))*))(?:(?>\s+)""[^""]*"")?(?>\s*)\)|\[(?<id>[^\[\]]*)\])")]
    private static partial Regex Image();

    /// <summary>What closes a link that has an image as its words.</summary>
    [GeneratedRegex(@"\G\](\((?>(?:[^()\s]|\([^()\s]*\))*)(?:(?>\s+)""[^""]*"")?\)|\[[^\[\]]*\])")]
    private static partial Regex LinkEnd();

    [GeneratedRegex(@"^ {0,3}\[(?<id>[^\[\]]+)\]:[ \t]*(?<path><[^<>]*>|\S+)")]
    private static partial Regex Definition();

    [GeneratedRegex(@"\\([\[\]\\])")]
    private static partial Regex EscapedInDescription();

    [GeneratedRegex(@"^(?>\s*>)*(?>\s*)(?<mark>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(?>\s*>)*(?>\s*)#{1,6}(\s|$)")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*([-*+]|\d{1,9}[.)])\s")]
    private static partial Regex ListItem();

    /// <summary>A line with no words left: only the signs of a quote, list item or heading.</summary>
    [GeneratedRegex(@"^(?>[\s>]*)(([-*+]|\d{1,9}[.)]|#{1,6})(\s+\[[ xX]\])?)?(?>\s*)$")]
    private static partial Regex OnlyMarks();

    /// <summary>An image written out as text, which would be counted as a very long one.</summary>
    [GeneratedRegex(@"(data:[^,\s""'()<>]{0,100};base64,)[A-Za-z0-9+/=%]{200,}", RegexOptions.IgnoreCase)]
    private static partial Regex LongData();

    private readonly Dictionary<string, SourceImage> kept = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> definitions = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Image lines that wait for the end of a paragraph, list or table.</summary>
    private readonly List<string> pending = [];
    private readonly List<string> output = [];

    public IReadOnlyList<SourceImage> All => [.. kept.Values];

    public string Place(string text)
    {
        var lines = text.Split('\n');
        foreach (var line in lines)
            if (Definition().Match(line) is { Success: true } definition)
                definitions.TryAdd(definition.Groups["id"].Value, definition.Groups["path"].Value);

        string? fence = null;
        bool blank = true, inList = false, inCode = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var end = lines[i].EndsWith('\r') ? "\r" : "";
            var line = lines[i][..^end.Length];
            if (fence is not null)
            {
                var closing = line.TrimStart(' ', '\t', '>').TrimEnd();
                if (closing.Length >= fence.Length && closing.All(c => c == fence[0])) fence = null;
                output.Add(lines[i]);
            }
            else if (Fence().Match(line) is { Success: true } opening)
            {
                Release(end, after: true);
                fence = opening.Groups["mark"].Value;
                output.Add(lines[i]);
                blank = false;
            }
            else if (line.Trim().Length == 0)
            {
                Release(end, after: false);
                output.Add(lines[i]);
                blank = true;
            }
            // An indented code block, unlike the next lines of a list item.
            else if (!inList && (blank || inCode) && (line.StartsWith("    ") || line.StartsWith('\t')))
            {
                output.Add(lines[i]);
                (blank, inCode) = (false, true);
            }
            else
            {
                var heading = Heading().IsMatch(line);
                if (heading) Release(end, after: true);
                if (ListItem().IsMatch(line)) inList = true;
                else if (heading || blank && !char.IsWhiteSpace(line[0])) inList = false;
                (blank, inCode) = (false, false);
                Line(line, end);
                if (heading && i + 1 < lines.Length && lines[i + 1].Trim().Length > 0) Release(end, after: true);
            }
        }
        Release("", after: false);
        return LongData().Replace(string.Join('\n', output), "$1...");
    }

    /// <summary>Puts out the waiting image lines, with a blank line before and, if asked for, one after.</summary>
    private void Release(string end, bool after)
    {
        if (pending.Count == 0) return;
        output.Add(end);
        foreach (var block in pending) output.Add(block);
        if (after) output.Add(end);
        pending.Clear();
    }

    private void Line(string line, string end)
    {
        // A definition with the image in it says nothing to a reader.
        if (Definition().Match(line) is { Success: true } definition
            && definition.Groups["path"].Value.TrimStart('<').StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return;

        var matches = Image().Matches(line);
        if (matches.Count == 0)
        {
            output.Add(line + end);
            return;
        }
        var code = CodeSpans(line);
        var rest = new System.Text.StringBuilder();
        var blocks = new List<string>();
        var done = 0;
        var span = 0;
        foreach (Match match in matches)
        {
            while (span < code.Count && code[span].End <= match.Index) span++;
            if (match.Index < done || span < code.Count && code[span].Start <= match.Index || Escaped(line, match.Index))
                continue;
            var alt = EscapedInDescription().Replace(match.Groups["alt"].Value, "$1").Trim();
            var written = match.Groups["path"];
            if (!written.Success)
            {
                var id = match.Groups["id"].Value;
                if (!definitions.TryGetValue(id.Length > 0 ? id : match.Groups["alt"].Value, out var defined)) continue;
                Take(defined);
            }
            else Take(written.Value);

            void Take(string path)
            {
                var address = path.Trim('<', '>').Trim();
                var (from, to) = (match.Index, match.Index + match.Length);
                if (Keep(address, alt) is { } image)
                {
                    var full = ImageFilter.TooLong(alt) is { } words ? $"{end}\n{end}\n{words}" : "";
                    blocks.Add($"{image.Line}{end}\n{image.SourceLine}{full}{end}");
                    // With the link around it, if it was all the link showed.
                    if (from > done && line[from - 1] == '[' && LinkEnd().Match(line, to) is { Success: true } link)
                        (from, to) = (from - 1, to + link.Length);
                    rest.Append(line, done, from - done);
                    // Not two spaces where it stood, and none before what ends the sentence.
                    var spaced = rest.Length == 0 || rest[^1] == ' ';
                    if (spaced && to < line.Length && line[to] == ' ') to++;
                    else if (spaced && rest.Length > 0 && (to == line.Length || char.IsPunctuation(line[to]) && line[to] != '|'))
                        rest.Length--;
                }
                else if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    rest.Append(line, done, from - done).Append(alt.Length > 0 ? $"[Image: {alt}]" : "[Image]");
                }
                else return;
                done = to;
            }
        }
        rest.Append(line, done, line.Length - done);
        var left = rest.ToString();

        if (blocks.Count == 0) output.Add(left + end);
        else if (left.Trim().Length == 0 && pending.Count == 0) output.AddRange(blocks);
        else
        {
            if (!OnlyMarks().IsMatch(left)) output.Add(left + end);
            pending.AddRange(blocks);
        }
    }

    /// <summary>The image of an address, if it is there and is one to keep.</summary>
    private SourceImage? Keep(string address, string description)
    {
        if (ImageFilter.IsDecoration([HtmlImage.FileName(address)]) || files.Find([address]) is not { } bytes) return null;
        if (ImageFilter.Take(bytes, description, origin) is not { } image)
        {
            files.Rejected(bytes);
            return null;
        }
        kept.TryAdd(image.File, image);
        return image;
    }

    private static bool Escaped(string line, int at)
    {
        var slashes = 0;
        while (at > slashes && line[at - slashes - 1] == '\\') slashes++;
        return slashes % 2 == 1;
    }

    /// <summary>The `code` of a line: from a run of backticks to the next run of the same length.</summary>
    private static List<(int Start, int End)> CodeSpans(string line)
    {
        var runs = new List<(int Start, int Length)>();
        for (var i = line.IndexOf('`'); i >= 0; i = line.IndexOf('`', i))
        {
            var start = i;
            while (i < line.Length && line[i] == '`') i++;
            runs.Add((start, i - start));
        }
        // The next run of the same length, found from the end so that many runs take no longer than few.
        var next = new int[runs.Count];
        var seen = new Dictionary<int, int>();
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            next[i] = seen.GetValueOrDefault(runs[i].Length, -1);
            seen[runs[i].Length] = i;
        }
        var spans = new List<(int, int)>();
        for (var i = 0; i < runs.Count; i++)
            if (next[i] is var close && close >= 0)
            {
                spans.Add((runs[i].Start, runs[close].Start + runs[close].Length));
                i = close;
            }
        return spans;
    }
}
