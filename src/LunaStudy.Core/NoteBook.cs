namespace LunaStudy.Core;

/// <summary>The introduction or a topic with notes. The notes are read once, when first asked for.</summary>
public sealed class NoteSection
{
    /// <summary>About how much text is drawn at a time, and how many images at most.</summary>
    private const int PieceSize = 6000, PieceImages = 4;

    private readonly Lazy<List<NoteBlock>> blocks;
    private List<int>? pieces;
    private List<(int Block, string Text)>? texts;

    internal NoteSection(string area, string title, Func<List<NoteBlock>> read)
    {
        Area = area;
        Title = title;
        blocks = new(read);
    }

    /// <summary>The exam area, or empty for the introduction.</summary>
    public string Area { get; }
    public string Title { get; }
    public IReadOnlyList<NoteBlock> Blocks => blocks.Value;

    /// <summary>The first block of each piece that is drawn at a time. There is always at least one piece.</summary>
    public IReadOnlyList<int> Pieces
    {
        get
        {
            if (pieces is not null) return pieces;
            pieces = [0];
            int size = 0, images = 0;
            for (var i = 0; i < Blocks.Count; i++)
            {
                var image = Blocks[i] is NoteImage ? 1 : 0;
                if (size > 0 && (size >= PieceSize || images + image > PieceImages))
                {
                    pieces.Add(i);
                    size = images = 0;
                }
                size += 100 + Blocks[i].Texts.Sum(t => t.Sum(s => s.Text.Length));
                images += image;
            }
            return pieces;
        }
    }

    /// <summary>The piece that holds a block.</summary>
    public int PieceOf(int block)
    {
        var piece = 0;
        while (piece + 1 < Pieces.Count && Pieces[piece + 1] <= block) piece++;
        return piece;
    }

    /// <summary>The block after the last one of a piece.</summary>
    public int EndOf(int piece) => piece + 1 < Pieces.Count ? Pieces[piece + 1] : Blocks.Count;

    /// <summary>The shown texts as plain text, with the block of each.</summary>
    internal List<(int Block, string Text)> Texts => texts ??= Blocks
        .SelectMany((block, i) => block.Texts.Select(t => (i, string.Concat(t.Select(s => s.Text)))))
        .ToList();
}

/// <summary>A section where all the words searched for are found.</summary>
/// <param name="Section">Its place in <see cref="NoteBook.Sections"/>.</param>
/// <param name="Block">The first block with a hit, or -1 if only the title has one.</param>
/// <param name="Snippet">A short piece of text around that hit.</param>
public sealed record NoteHit(int Section, int Block, string Snippet);

/// <summary>The notes of a research, to read and search. Finished questions are not part of it.</summary>
public sealed class NoteBook
{
    private const int Before = 60, After = 100, MaxWords = 20;

    public NoteBook(Pack pack)
    {
        var sections = new List<NoteSection>();
        if (pack.Intro.Trim().Length > 0)
            sections.Add(new NoteSection("", "Introduction", () => NoteReader.Read(pack.Intro)));
        foreach (var domain in pack.Domains)
            foreach (var topic in domain.Topics.Where(t => t.Notes.Length > 0))
                sections.Add(new NoteSection(domain.Name, topic.Name,
                    () => NoteReader.Read(topic.Notes.ToString(), topic.Images)));
        Sections = sections;
    }

    /// <summary>Whether there is anything to read, told without reading it.</summary>
    public static bool HasNotes(Pack pack) => pack.Intro.Trim().Length > 0 || pack.Topics.Any(t => t.Notes.Length > 0);

    public IReadOnlyList<NoteSection> Sections { get; }

    /// <summary>The different words of what is searched for.</summary>
    public static List<string> Words(string query) => query
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(MaxWords)
        .ToList();

    /// <summary>The sections with every word, in the title or the text, in the order they are read.</summary>
    public List<NoteHit> Search(IReadOnlyList<string> words)
    {
        var hits = new List<NoteHit>();
        if (words.Count == 0) return hits;
        for (var i = 0; i < Sections.Count; i++)
        {
            var section = Sections[i];
            if (!words.All(w => Has(section.Title, w) || section.Texts.Any(t => Has(t.Text, w)))) continue;
            var first = section.Texts.FirstOrDefault(t => words.Any(w => Has(t.Text, w)));
            if (first.Text is null)
            {
                var start = section.Texts.FirstOrDefault(t => t.Text.Length > 0).Text ?? "";
                hits.Add(new NoteHit(i, -1, Around(start, 0, 0)));
                continue;
            }
            var at = words.Select(w => first.Text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(p => p >= 0).Min();
            var length = words.Where(w => first.Text.AsSpan(at).StartsWith(w, StringComparison.OrdinalIgnoreCase))
                .Max(w => w.Length);
            hits.Add(new NoteHit(i, first.Block, Around(first.Text, at, length)));
        }
        return hits;

        static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    private static string Around(string text, int at, int length)
    {
        var start = Math.Max(0, at - Before);
        var end = Math.Min(text.Length, at + length + After);
        // Whole words, unless they are very long.
        if (start > 0 && text.IndexOfAny([' ', '\n'], start, at - start) is >= 0 and var space) start = space + 1;
        if (end < text.Length && text.LastIndexOfAny([' ', '\n'], end - 1, end - at - length) is >= 0 and var last) end = last;
        // Never half of a character that takes two.
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        return (start > 0 ? "..." : "") + text[start..end].Replace('\n', ' ') + (end < text.Length ? "..." : "");
    }

    /// <summary>The text cut where the words are found, upper and lower case alike.</summary>
    public static List<(NoteSpan Span, bool Hit)> Mark(IReadOnlyList<NoteSpan> spans, IReadOnlyList<string> words)
    {
        if (words.Count == 0) return spans.Select(s => (s, false)).ToList();
        // A word may start in one span and end in the next, as when a part of it is bold.
        var text = string.Concat(spans.Select(s => s.Text));
        var hit = new bool[text.Length];
        foreach (var word in words.Where(w => w.Length > 0))
            for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(word, i + word.Length, StringComparison.OrdinalIgnoreCase))
                Array.Fill(hit, true, i, word.Length);

        var parts = new List<(NoteSpan, bool)>();
        var at = 0;
        foreach (var span in spans)
        {
            for (var from = 0; from < span.Text.Length;)
            {
                var to = from + 1;
                while (to < span.Text.Length && hit[at + to] == hit[at + from]) to++;
                parts.Add((span with { Text = span.Text[from..to] }, hit[at + from]));
                from = to;
            }
            at += span.Text.Length;
        }
        return parts;
    }
}
