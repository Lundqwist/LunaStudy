using System.Text;

namespace LunaStudy.Core;

[Flags]
public enum NoteStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
}

/// <summary>A piece of text written one way.</summary>
/// <param name="Link">The web address it opens, always http or https, or null.</param>
public sealed record NoteSpan(string Text, NoteStyle Style = NoteStyle.None, string? Link = null);

/// <summary>One part of the notes of a topic.</summary>
public abstract record NoteBlock
{
    /// <summary>The texts that are shown, each on its own. Search looks in these.</summary>
    public abstract IEnumerable<IReadOnlyList<NoteSpan>> Texts { get; }
}

public sealed record NoteParagraph(IReadOnlyList<NoteSpan> Text) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => [Text];
}

/// <summary>A heading that stands in the notes.</summary>
public sealed record NoteHeading(int Level, IReadOnlyList<NoteSpan> Text) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => [Text];
}

/// <summary>An item of a list.</summary>
/// <param name="Level">0 for the outermost list.</param>
/// <param name="Marker">"•", the number as it is written, or empty for a further paragraph of an item.</param>
public sealed record NoteItem(int Level, string Marker, IReadOnlyList<NoteSpan> Text) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => [Text];
}

/// <summary>A "- **Term**: definition" line, with the term first in the text.</summary>
public sealed record NoteTerm(IReadOnlyList<NoteSpan> Text) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => [Text];
}

/// <param name="Language">What is written after the opening fence, or empty.</param>
public sealed record NoteCode(string Language, IReadOnlyList<NoteSpan> Text) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => [Text];
}

/// <param name="Header">Whether the first row names the columns.</param>
public sealed record NoteTable(bool Header, IReadOnlyList<IReadOnlyList<IReadOnlyList<NoteSpan>>> Rows) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts => Rows.SelectMany(r => r);
}

/// <param name="Image">The image, or null if it is missing.</param>
public sealed record NoteImage(PackImage? Image, string Description) : NoteBlock
{
    public override IEnumerable<IReadOnlyList<NoteSpan>> Texts =>
        Description.Length > 0 ? [[new NoteSpan(Description)]] : [];
}

/// <summary>
/// Turns notes, written as Markdown, into blocks. What is not recognised stays the text it is, HTML included.
/// The time it takes grows with the length of the notes, however they are written.
/// </summary>
public static class NoteReader
{
    /// <summary>Longer paragraphs, code blocks and tables are cut, so that they can be drawn a part at a time.</summary>
    private const int MaxParagraph = 4000, MaxCodeLines = 100, MaxRows = 50;

    /// <summary>Characters that a backslash keeps from meaning something. Others are left with their backslash,
    /// as in "\\server\share".</summary>
    private const string Escapable = "*_`[]|#";

    /// <param name="images">The images of the notes. Without them an image line is shown as text.</param>
    public static List<NoteBlock> Read(string notes, IReadOnlyList<PackImage>? images = null)
    {
        var lines = notes.ReplaceLineEndings("\n").Split('\n');
        var byFile = new Dictionary<string, PackImage>(StringComparer.Ordinal);
        foreach (var image in images ?? []) byFile.TryAdd(image.File, image);

        var blocks = new List<NoteBlock>();
        // The paragraph or list item that the next line may go on.
        var open = new StringBuilder();
        (int Level, string Marker)? item = null;
        // The indents of the lists we are in, outermost first.
        var indents = new List<int>();
        var blank = true;

        void Flush()
        {
            if (open.Length == 0 && item is not { Marker.Length: > 0 }) return;
            var spans = Inline(open.ToString());
            blocks.Add(item is var (level, marker) ? new NoteItem(level, marker, spans) : new NoteParagraph(spans));
            open.Clear();
            item = null;
        }

        void EndList()
        {
            Flush();
            indents.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var text = line.TrimStart();
            var indent = Indent(line);
            if (text.Length == 0)
            {
                Flush();
                blank = true;
                continue;
            }
            var afterBlank = blank;
            blank = false;

            if (Fence(text) is var (mark, length, language))
            {
                Flush();
                if (indent == 0) indents.Clear();
                var code = new List<string>();
                while (++i < lines.Length && !Closes(lines[i], mark, length))
                    code.Add(Outdent(lines[i], indent));
                AddCode(blocks, language, code);
            }
            else if (afterBlank && indent >= 4 && indents.Count == 0)
            {
                Flush();
                var code = new List<string> { Outdent(line, 4) };
                for (; i + 1 < lines.Length && (lines[i + 1].Trim().Length == 0 || Indent(lines[i + 1]) >= 4); i++)
                    code.Add(Outdent(lines[i + 1], 4));
                while (code.Count > 0 && code[^1].Trim().Length == 0)
                {
                    code.RemoveAt(code.Count - 1);
                    blank = true;
                }
                AddCode(blocks, "", code);
            }
            else if (images is not null && text.StartsWith("![") && ResearchParser.ImageOf(line) is var (file, description)
                     && (byFile.ContainsKey(file) || !GoesOn(file)))
            {
                Flush();
                if (indent == 0) indents.Clear();
                // The same file may be shown again with another description.
                blocks.Add(new NoteImage(
                    byFile.TryGetValue(file, out var image) ? image with { Description = description } : null, description));
            }
            else if (HeadingLevel(text) is > 0 and var level)
            {
                EndList();
                var words = text[level..].Trim();
                // "## A heading ##" is closed the same way it is opened.
                var end = words.TrimEnd('#');
                if (end.Length < words.Length && (end.Length == 0 || char.IsWhiteSpace(end[^1]))) words = end.TrimEnd();
                blocks.Add(new NoteHeading(level, Inline(words)));
            }
            else if (IsRule(text))
            {
                EndList();
                blocks.Add(new NoteParagraph([new NoteSpan(text)]));
            }
            else if (indent == 0 && HasTermColon(line) && ResearchParser.TermOf(line) is { } term)
            {
                EndList();
                blocks.Add(new NoteTerm(
                    [.. Inline(term.Name).Select(s => s with { Style = s.Style | NoteStyle.Bold }),
                        new NoteSpan(": "), .. Inline(term.Definition)]));
            }
            else if (StartsTable(lines, i))
            {
                Flush();
                if (indent == 0) indents.Clear();
                i = AddTable(blocks, lines, i) - 1;
            }
            else if (Item(text) is var (marker, rest)
                     // A sentence may wrap so that a line starts with a year and a full stop.
                     && !(open.Length > 0 && item is null && marker is not ("•" or "1." or "1)")))
            {
                Flush();
                while (indents.Count > 0 && indents[^1] > indent) indents.RemoveAt(indents.Count - 1);
                if (indents.Count == 0 || indents[^1] < indent) indents.Add(indent);
                item = (indents.Count - 1, marker);
                open.Append(rest);
            }
            else
            {
                // Lines that are read one by one, and are no part of the line before.
                var alone = text.StartsWith('>') || text.StartsWith("Image source:", StringComparison.Ordinal)
                    || text.StartsWith("Text in the image:", StringComparison.Ordinal);
                if (alone || open.Length > MaxParagraph)
                {
                    var on = item;
                    Flush();
                    if (!alone && on is var (l, _)) item = (l, "");
                }
                if (open.Length == 0 && item is null)
                {
                    // A further paragraph of an item is indented under it.
                    while (indents.Count > 0 && indents[^1] >= indent) indents.RemoveAt(indents.Count - 1);
                    if (indents.Count > 0 && afterBlank) item = (indents.Count - 1, "");
                    else indents.Clear();
                }
                if (open.Length > 0) open.Append(' ');
                open.Append(text);
                if (text.StartsWith('>')) Flush();
            }
        }
        Flush();
        return blocks;
    }

    /// <summary>Whether what was read as the path of an image is the end of one and more words, as in
    /// "![A logo](a.png) is shown (see below)".</summary>
    private static bool GoesOn(string path)
    {
        var depth = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '(') depth++;
            else if (path[i] == ')' && depth-- == 0) return i + 1 < path.Length && char.IsWhiteSpace(path[i + 1]);
        }
        return false;
    }

    /// <summary>Whether a colon follows the bold words. "- **Never** share keys" is a sentence, not a term.</summary>
    private static bool HasTermColon(string line)
    {
        var start = line.IndexOf("**", StringComparison.Ordinal);
        var end = start < 0 ? -1 : line.IndexOf("**", start + 2, StringComparison.Ordinal);
        return end > 0 && (line[end - 1] == ':' || line.AsSpan(end + 2).TrimStart().StartsWith(":"));
    }

    private static int Indent(string line)
    {
        var width = 0;
        foreach (var c in line)
        {
            if (c == ' ') width++;
            else if (c == '\t') width += 4;
            else break;
        }
        return width;
    }

    private static string Outdent(string line, int width)
    {
        var at = 0;
        for (var taken = 0; at < line.Length && taken < width && line[at] is ' ' or '\t'; at++)
            taken += line[at] == '\t' ? 4 : 1;
        return line[at..];
    }

    private static (char Mark, int Length, string Language)? Fence(string text)
    {
        if (text[0] is not ('`' or '~')) return null;
        var length = 1;
        while (length < text.Length && text[length] == text[0]) length++;
        var language = text[length..].Trim();
        return length >= 3 && (text[0] == '~' || !language.Contains('`')) ? (text[0], length, language) : null;
    }

    private static bool Closes(string line, char mark, int length)
    {
        var text = line.AsSpan().Trim();
        return text.Length >= length && !text.ContainsAnyExcept(mark);
    }

    private static void AddCode(List<NoteBlock> blocks, string language, List<string> lines)
    {
        for (var i = 0; i == 0 || i < lines.Count; i += MaxCodeLines)
        {
            var part = string.Join('\n', lines.Skip(i).Take(MaxCodeLines));
            blocks.Add(new NoteCode(i == 0 ? language : "", [new NoteSpan(part, NoteStyle.Code)]));
        }
    }

    private static int HeadingLevel(string text)
    {
        var level = 0;
        while (level < text.Length && text[level] == '#') level++;
        return level <= 6 && (level == text.Length || char.IsWhiteSpace(text[level])) ? level : 0;
    }

    /// <summary>A line such as "---" or "===".</summary>
    private static bool IsRule(string text) =>
        text.Length >= 3 && text[0] is '-' or '*' or '_' or '='
        && !text.AsSpan().ContainsAnyExcept(text[0], ' ') && text.Count(c => c == text[0]) >= 3;

    private static (string Marker, string Words)? Item(string text)
    {
        var end = 0;
        if (text[0] is '-' or '*' or '+') end = 1;
        else
        {
            while (end < text.Length && end < 9 && char.IsAsciiDigit(text[end])) end++;
            if (end == 0 || end == text.Length || text[end] is not ('.' or ')')) return null;
            end++;
        }
        if (end < text.Length && !char.IsWhiteSpace(text[end])) return null;
        return (end == 1 && !char.IsAsciiDigit(text[0]) ? "•" : text[..end], text[end..].TrimStart());
    }

    /// <summary>Rows are written "| a | b |", or have a line of dashes under the first one.</summary>
    private static bool StartsTable(string[] lines, int at)
    {
        var text = lines[at].Trim();
        return text.Length > 1 && text[0] == '|' && text[^1] == '|'
            || text.Contains('|') && at + 1 < lines.Length && IsDivider(lines[at + 1]);
    }

    private static bool IsDivider(string line)
    {
        var text = line.AsSpan().Trim();
        return text.Contains('|') && text.Contains('-') && !text.ContainsAnyExcept("|-: ");
    }

    /// <returns>The first line after the table.</returns>
    private static int AddTable(List<NoteBlock> blocks, string[] lines, int at)
    {
        var header = at + 1 < lines.Length && IsDivider(lines[at + 1]);
        var rows = new List<IReadOnlyList<IReadOnlyList<NoteSpan>>> { Cells(lines[at]) };
        var piped = lines[at].TrimStart().StartsWith('|');
        for (at += header ? 2 : 1; at < lines.Length; at++)
        {
            var text = lines[at].Trim();
            if (text.Length == 0 || (piped ? text[0] != '|' : !text.Contains('|'))) break;
            rows.Add(Cells(text));
        }
        for (var i = 0; i < rows.Count; i += MaxRows)
            blocks.Add(new NoteTable(header && i == 0, rows.GetRange(i, Math.Min(MaxRows, rows.Count - i))));
        return at;
    }

    private static List<IReadOnlyList<NoteSpan>> Cells(string line)
    {
        var text = line.Trim();
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = text.StartsWith('|') ? 1 : 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                // "\|" is a "|" within a cell, also within code.
                if (text[i + 1] != '|') cell.Append('\\');
                cell.Append(text[++i]);
            }
            else if (text[i] != '|') cell.Append(text[i]);
            else
            {
                cells.Add(cell.ToString());
                cell.Clear();
                continue;
            }
            if (i == text.Length - 1) cells.Add(cell.ToString());
        }
        return cells.Select(c => (IReadOnlyList<NoteSpan>)Inline(c.Trim())).ToList();
    }

    private sealed class Token(string text)
    {
        public string Text = text;
        public NoteStyle Style;
        public string? Link;
        /// <summary>"*" or "_" for a run of them, which may start or end bold or italic text.</summary>
        public char Mark;
        public bool Opens, Closes;
    }

    /// <summary>The bold, italic, code and links of a text.</summary>
    public static List<NoteSpan> Inline(string text)
    {
        var tokens = new List<Token>();
        var plain = new StringBuilder();
        // Where each run of backticks starts, by its length, so that the closing one is found at once.
        var backticks = BacktickRuns(text);
        var brackets = new Stack<(int Token, bool Image)>();

        void End()
        {
            if (plain.Length == 0) return;
            tokens.Add(new Token(plain.ToString()));
            plain.Clear();
        }

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && Escapable.Contains(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
            }
            else if (c == '`')
            {
                var length = Run(text, i);
                if (backticks.TryGetValue(length, out var starts))
                    while (starts.Count > 0 && starts.Peek() <= i) starts.Dequeue();
                if (starts is { Count: > 0 })
                {
                    var close = starts.Peek();
                    var code = text[(i + length)..close].Replace('\n', ' ');
                    if (code.Length > 1 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0) code = code[1..^1];
                    End();
                    tokens.Add(new Token(code) { Style = NoteStyle.Code });
                    i = close + length;
                }
                else
                {
                    plain.Append(c, length);
                    i += length;
                }
            }
            else if (c is '*' or '_')
            {
                var length = Run(text, i);
                var (opens, closes) = Flanking(text, i, length);
                // Longer runs are seldom meant as more than what they are.
                if (length <= 3 && (opens || closes))
                {
                    End();
                    tokens.Add(new Token(text.Substring(i, length)) { Mark = c, Opens = opens, Closes = closes });
                }
                else plain.Append(c, length);
                i += length;
            }
            else if (c == '[')
            {
                var image = plain.Length > 0 && plain[^1] == '!';
                End();
                brackets.Push((tokens.Count, image));
                tokens.Add(new Token("["));
                i++;
            }
            else if (c == ']' && brackets.Count > 0)
            {
                var (at, image) = brackets.Pop();
                if (Destination(text, i + 1) is var (address, end))
                {
                    End();
                    if (!image && WebAddress(address) is { } link)
                    {
                        tokens[at].Text = "";
                        for (var t = at + 1; t < tokens.Count; t++) tokens[t].Link = link;
                        // A link with nothing to press shows its address.
                        if (tokens.Skip(at + 1).All(t => t.Text.Length == 0)) tokens.Add(new Token(address) { Link = link });
                        // No link within a link.
                        brackets.Clear();
                    }
                    // Another kind of address, or an image within a line, stays as it is written.
                    else tokens.Add(new Token(text[i..end]));
                    i = end;
                }
                else
                {
                    plain.Append(c);
                    i++;
                }
            }
            else if (c == '<' && IsWebStart(text, i + 1)
                     && text.AsSpan(i + 1).IndexOfAny("<> \n") is >= 0 and var close && text[i + 1 + close] == '>'
                     && WebAddress(text.Substring(i + 1, close)) is { } angled)
            {
                End();
                tokens.Add(new Token(text.Substring(i + 1, close)) { Link = angled });
                i += close + 2;
            }
            else if (c is 'h' or 'H' && IsWebStart(text, i) && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                var address = text[i..BareEnd(text, i)];
                if (WebAddress(address) is { } link)
                {
                    End();
                    tokens.Add(new Token(address) { Link = link });
                }
                else plain.Append(address);
                i += address.Length;
            }
            else
            {
                plain.Append(c);
                i++;
            }
        }
        End();
        return Join(tokens);
    }

    /// <summary>Pairs the runs of "*" and "_", and joins what is written the same way.</summary>
    private static List<NoteSpan> Join(List<Token> tokens)
    {
        // How many bold and italic texts start and stop before each token.
        var bold = new int[tokens.Count + 1];
        var italic = new int[tokens.Count + 1];
        var stars = new Stack<(int Token, int Left)>();
        var underscores = new Stack<(int Token, int Left)>();
        var left = new int[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Mark == '\0') continue;
            var openers = token.Mark == '*' ? stars : underscores;
            left[i] = token.Text.Length;
            while (token.Closes && left[i] > 0 && openers.TryPop(out var opener))
            {
                var used = left[i] >= 2 && opener.Left >= 2 ? 2 : 1;
                var count = used == 2 ? bold : italic;
                count[opener.Token + 1]++;
                count[i]--;
                left[i] -= used;
                left[opener.Token] -= used;
                if (opener.Left > used) openers.Push((opener.Token, opener.Left - used));
            }
            if (token.Opens && left[i] > 0) openers.Push((i, left[i]));
        }

        var spans = new List<NoteSpan>();
        var text = new StringBuilder();
        var (style, link) = (NoteStyle.None, (string?)null);
        var (bolds, italics) = (0, 0);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            bolds += bold[i];
            italics += italic[i];
            var words = token.Mark == '\0' ? token.Text : new string(token.Mark, left[i]);
            if (words.Length == 0) continue;
            var next = token.Style | (bolds > 0 ? NoteStyle.Bold : 0) | (italics > 0 ? NoteStyle.Italic : 0);
            if (next != style || token.Link != link) End();
            (style, link) = (next, token.Link);
            text.Append(words);
        }
        End();
        return spans;

        void End()
        {
            if (text.Length == 0) return;
            spans.Add(new NoteSpan(text.ToString(), style, link));
            text.Clear();
        }
    }

    private static int Run(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && text[end] == text[at]) end++;
        return end - at;
    }

    private static Dictionary<int, Queue<int>> BacktickRuns(string text)
    {
        var runs = new Dictionary<int, Queue<int>>();
        for (var i = text.IndexOf('`'); i >= 0; i = text.IndexOf('`', i))
        {
            var length = Run(text, i);
            if (!runs.TryGetValue(length, out var starts)) runs[length] = starts = new Queue<int>();
            starts.Enqueue(i);
            i += length;
        }
        return runs;
    }

    private static (bool Opens, bool Closes) Flanking(string text, int at, int length)
    {
        var before = at > 0 ? text[at - 1] : ' ';
        var after = at + length < text.Length ? text[at + length] : ' ';
        static bool Sign(char c) => char.IsPunctuation(c) || char.IsSymbol(c);
        var opens = !char.IsWhiteSpace(after) && (!Sign(after) || char.IsWhiteSpace(before) || Sign(before));
        var closes = !char.IsWhiteSpace(before) && (!Sign(before) || char.IsWhiteSpace(after) || Sign(after));
        // Within a word they are part of it, as in "file_name" and "2*3*4".
        if (text[at] == '_' || length == 1)
        {
            opens &= !char.IsLetterOrDigit(before);
            closes &= !char.IsLetterOrDigit(after);
        }
        return (opens, closes);
    }

    /// <summary>The "(address)" or "(address "title")" of a link, and where it ends.</summary>
    private static (string Address, int End)? Destination(string text, int at)
    {
        if (at >= text.Length || text[at] != '(') return null;
        var i = Skip(at + 1);
        string address;
        if (i < text.Length && text[i] == '<')
        {
            var length = text.AsSpan(i + 1).IndexOfAny("<>\n");
            if (length < 0 || text[i + 1 + length] != '>') return null;
            address = text.Substring(i + 1, length);
            i += length + 2;
        }
        else
        {
            var start = i;
            for (var depth = 0; i < text.Length && !char.IsWhiteSpace(text[i]) && (text[i] != ')' || depth > 0); i++)
            {
                // Few enough that a row of "](" is not read again and again.
                if (text[i] == '(' && ++depth > 3) return null;
                if (text[i] == ')') depth--;
            }
            address = text[start..i];
        }
        i = Skip(i);
        if (i < text.Length && text[i] is '"' or '\'')
        {
            var close = text.IndexOf(text[i], i + 1);
            if (close < 0) return null;
            i = Skip(close + 1);
        }
        return i < text.Length && text[i] == ')' ? (address, i + 1) : null;

        int Skip(int from)
        {
            while (from < text.Length && char.IsWhiteSpace(text[from])) from++;
            return from;
        }
    }

    private static bool IsWebStart(string text, int at) =>
        text.AsSpan(at).StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || text.AsSpan(at).StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where an address written as it is ends. A full stop or a bracket after it is not part of it.</summary>
    private static int BareEnd(string text, int at)
    {
        var end = at;
        var open = 0;
        for (; end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '"' or '`' or '[' or ']'); end++)
        {
            if (text[end] == '(') open++;
            else if (text[end] == ')') open--;
        }
        while (end > at)
        {
            var last = text[end - 1];
            if (last == ')' && open < 0) open++;
            else if (last is not ('.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '_' or '~')) break;
            end--;
        }
        return end;
    }

    /// <summary>The address as it may be opened, or null if it is not an http or https one.</summary>
    public static string? WebAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? uri.AbsoluteUri
            : null;
}
