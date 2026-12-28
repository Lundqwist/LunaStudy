using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;

namespace LunaStudy.Core;

/// <summary>The text of a PDF file. A PDF only says where each letter is, so lines, paragraphs, columns and tables are
/// found from the positions. Page numbers and page headers stay: better too much than something lost.</summary>
public static partial class PdfText
{
    private const string Damaged = "It is damaged or is not a PDF file.";
    private const string Pictures = "It contains only pictures of text.";
    /// <summary>Far more than any book, so that a made-up file cannot use up all memory.</summary>
    private const int MaxText = 5_000_000;

    [GeneratedRegex(@"^[•◦▪‣●○·\uF0B7\uF0A7\uF0D8]\s*")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^(- |\d{1,3}[.)] )")]
    private static partial Regex ListStart();

    /// <summary>A word that goes on with the next line. "two- and three-part" does not.</summary>
    [GeneratedRegex(@"\p{L}[-\u00AD\u2010]$")]
    private static partial Regex Hyphenated();

    [GeneratedRegex(@"^(?!(and|or|och|eller)\b)\p{Ll}")]
    private static partial Regex RestOfWord();

    private sealed record Span(string Text, double Left, double Right, double Baseline, double Size);

    /// <summary>The words of a page: those that are level, and where the others are.</summary>
    /// <param name="Letters">How many letters those have that are not level.</param>
    private sealed record Words(List<Span> Level, List<(Box Box, double Size)> Turned, int Letters);

    /// <summary>Words on one line, from left to right.</summary>
    private sealed record Row(List<Span> Words)
    {
        public double Baseline => Words[0].Baseline;
        public double Size => Words.Max(w => w.Size);
    }

    private sealed class Block(string text, bool table)
    {
        public StringBuilder Text { get; } = new(text);
        public bool Table { get; } = table;
        /// <summary>The last page it is on, and where on that page.</summary>
        public int Page { get; private set; }
        public Box? Box { get; private set; }

        public void Cover(int page, Row row)
        {
            var box = new Box(row.Words[0].Left, row.Words.Max(w => w.Right), row.Baseline, row.Baseline + 0.7 * row.Size);
            Box = page == Page && Box is not null ? Box.And(box) : box;
            Page = page;
        }
    }

    /// <param name="name">The file name.</param>
    /// <param name="drawer">Draws the figures, where that can be done.</param>
    /// <param name="cancel">Stops the reading and the drawing of figures, which have time limits of their own.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    public static SourceResult Read(string name, byte[] data, IPdfDrawer? drawer = null, CancellationToken cancel = default)
    {
        // What is left to do when the text has been read, outside its time limit.
        Func<SourceResult>? rest = null;
        var unfinished = new SourceResult(name, null, null);
        var result = DocumentRead.Run(name, Damaged, stop =>
        {
            var (problem, then) = Extract(name, data, drawer, cancel, stop);
            rest = then;
            return problem ?? unfinished;
        }, cancel);
        cancel.ThrowIfCancellationRequested();
        if (!ReferenceEquals(result, unfinished)) return result;
        try
        {
            return rest!();
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            return new SourceResult(name, null, Damaged);
        }
    }

    /// <summary>A problem with the file, or else what makes the result of it.</summary>
    private static (SourceResult? Problem, Func<SourceResult>? Then) Extract(
        string name, byte[] data, IPdfDrawer? drawer, CancellationToken cancel, CancellationToken stop)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data);
        }
        catch (PdfDocumentEncryptedException)
        {
            return (new SourceResult(name, null, "It is protected by a password."), null);
        }

        IPdfPages? pages = null;
        // They are drawn after this, unless the file is given up.
        var toDraw = false;
        using (document)
        try
        {
            var blocks = new List<Block>();
            pages = Open(drawer, data, stop);
            // For the figures, what is drawn is wanted as it is seen: a shape can be far larger than the part that shows.
            using var clipped = pages is null ? null : PdfDocument.Open(data, new ParsingOptions { ClipPaths = true });
            var images = new Pictured(name, pages is not null);
            int empty = 0, broken = 0, length = 0, read = 0;
            var pictures = false;
            for (var number = 1; number <= document.NumberOfPages && length < MaxText; number++)
            {
                stop.ThrowIfCancellationRequested();
                read = number;
                try
                {
                    var page = document.GetPage(number);
                    var before = blocks.Count;
                    var words = Page(page, blocks);
                    var found = words.Level.Sum(w => w.Text.Length) + words.Letters;
                    length += found;
                    images.Page(page, () => Clipped(clipped, number), blocks, before, words, found > 0, stop);
                    if (found > 0) continue;
                    empty++;
                    pictures |= page.GetImages().Any();
                }
                // One damaged page does not spoil the others.
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    broken++;
                }
            }
            if (broken > 0 && broken == read)
                return (new SourceResult(name, null, Damaged), null);

            var notes = new List<string>();
            if (empty > 0) notes.Add($"{empty} of {document.NumberOfPages} pages had no text, only pictures or nothing.");
            if (broken > 0) notes.Add($"{broken} of {document.NumberOfPages} pages are damaged and were left out.");
            if (read < document.NumberOfPages) notes.Add($"It is very long: only the first {read} pages were read.");

            toDraw = true;
            return (null, () =>
            {
                if (pages is not null) images.Draw(pages, drawer!.Time, read, cancel);
                var text = images.Text(blocks, read, notes);
                return SourceResult.Of(
                    name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name, name, text,
                    notes.Count > 0 ? string.Join(" ", notes) : null,
                    pictures && length == 0 ? Pictures : "It has almost no text.", images.Images,
                    // Without any text the pictures are most likely scanned pages, which cannot be read.
                    imagesEnough: length > 0);
            });
        }
        finally
        {
            if (!toDraw) pages?.Dispose();
        }
    }

    private static Page? Clipped(PdfDocument? document, int number)
    {
        try
        {
            return document?.GetPage(number);
        }
        // What is drawn on the page is then taken as it is.
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Null if there is nothing to draw with, or if the file cannot be drawn.</summary>
    private static IPdfPages? Open(IPdfDrawer? drawer, byte[] data, CancellationToken stop)
    {
        try
        {
            return drawer?.Open(data, stop);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Adds the text of a page to the blocks and returns its words.</summary>
    private static Words Page(Page page, List<Block> blocks)
    {
        var level = new List<Span>();
        var turned = new List<string>();
        var sideways = new List<(Box, double)>();
        foreach (var word in page.GetWords(NearestNeighbourWordExtractor.Instance))
        {
            var text = Plain(word.Text);
            if (text.Length == 0) continue;
            if (word.TextOrientation != TextOrientation.Horizontal)
            {
                turned.Add(text);
                sideways.Add((Turned(word), word.Letters.Max(l => l.PointSize)));
                continue;
            }
            var box = word.BoundingBox;
            var size = word.Letters.Max(l => l.PointSize);
            level.Add(new Span(text, Math.Min(box.Left, box.Right), Math.Max(box.Left, box.Right),
                word.Letters[0].StartBaseLine.Y, size > 1 ? size : Math.Max(1, Math.Abs(box.Height))));
        }

        var rows = Rows(level);
        // The usual distance between lines, which is larger in a file with double spacing.
        var steps = rows.Zip(rows.Skip(1), (a, b) => (a.Baseline - b.Baseline) / Math.Max(a.Size, b.Size))
            .Where(s => s is > 0.8 and < 3).Order().ToList();
        var paragraphStep = Math.Max(1.45, steps.Count > 0 ? steps[steps.Count / 2] * 1.25 : 0);

        foreach (var column in Columns(rows, 0)) Paragraphs(column, paragraphStep, blocks, page.Number);
        // Text on its side, such as in a margin.
        if (turned.Count > 0) blocks.Add(new Block(string.Join(' ', turned), false));
        return new Words(level, sideways, turned.Sum(t => t.Length));
    }

    /// <summary>Where a word that is not level stands. Some fonts do not say how tall their letters are, so that it
    /// has no width when it stands upright: the height is then taken from the size of the letters, from the line
    /// that they stand on.</summary>
    private static Box Turned(Word word)
    {
        var box = Box.Of(word.BoundingBox);
        var size = word.Letters.Max(l => l.PointSize);
        if (size <= 1 || Math.Min(box.Width, box.Height) >= 0.3 * size) return box;
        foreach (var letter in word.Letters)
        {
            var (from, to) = (letter.StartBaseLine, letter.EndBaseLine);
            var length = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
            if (length <= 0) continue;
            // Upwards as seen from the letter: a quarter turn from the way it is written.
            var (x, y) = ((from.Y - to.Y) / length * size, (to.X - from.X) / length * size);
            foreach (var point in new[] { from, to })
                box = box.And(new Box(point.X - 0.2 * x, point.X - 0.2 * x, point.Y - 0.2 * y, point.Y - 0.2 * y))
                    .And(new Box(point.X + 0.75 * x, point.X + 0.75 * x, point.Y + 0.75 * y, point.Y + 0.75 * y));
        }
        return box;
    }

    /// <summary>Without control characters, and with joined letters such as "fi" as two.</summary>
    private static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\uFB00' and <= '\uFB06') plain.Append(c.ToString().Normalize(NormalizationForm.FormKC));
            else if (!char.IsControl(c) && !char.IsWhiteSpace(c)) plain.Append(c);
        }
        return plain.ToString();
    }

    private static List<Row> Rows(List<Span> words)
    {
        var rows = new List<List<Span>>();
        foreach (var word in words.OrderByDescending(w => w.Baseline))
        {
            // Raised and lowered figures belong to their line.
            if (rows.Count > 0 && rows[^1][0].Baseline - word.Baseline < 0.5 * Math.Max(rows[^1][0].Size, word.Size))
                rows[^1].Add(word);
            else rows.Add([word]);
        }
        return rows.Select(r => new Row([.. r.OrderBy(w => w.Left)])).ToList();
    }

    /// <summary>The rows in reading order, in the pieces that each are read from top to bottom. A column is all read
    /// before the one to its right, between lines that go across both.</summary>
    private static IEnumerable<List<Row>> Columns(List<Row> rows, int depth)
    {
        if (depth > 2 || Gutter(rows) is not { } x)
        {
            yield return rows;
            yield break;
        }
        List<Row> left = [], right = [], across = [];
        foreach (var row in rows)
        {
            if (Crosses(row, x))
            {
                if (left.Count + right.Count > 0)
                {
                    foreach (var column in Columns(left, depth + 1)) yield return column;
                    foreach (var column in Columns(right, depth + 1)) yield return column;
                    (left, right) = ([], []);
                }
                across.Add(row);
                continue;
            }
            if (across.Count > 0)
            {
                yield return across;
                across = [];
            }
            // Set off from the text above, and below where the right column ends, a line is not part of the left one.
            if (right.Count > 0 && left.Count > 0 && row.Words[^1].Right < x
                && right[^1].Baseline - row.Baseline > 1.5 * row.Size && left[^1].Baseline - row.Baseline > 1.7 * row.Size)
            {
                foreach (var column in Columns(left, depth + 1)) yield return column;
                foreach (var column in Columns(right, depth + 1)) yield return column;
                (left, right) = ([], []);
            }
            if (row.Words.Where(w => w.Left < x).ToList() is { Count: > 0 } before) left.Add(new Row(before));
            if (row.Words.Where(w => w.Left >= x).ToList() is { Count: > 0 } after) right.Add(new Row(after));
        }
        if (across.Count > 0) yield return across;
        if (left.Count > 0) foreach (var column in Columns(left, depth + 1)) yield return column;
        if (right.Count > 0) foreach (var column in Columns(right, depth + 1)) yield return column;
    }

    /// <summary>Whether a line goes on over the place where the right column starts.</summary>
    private static bool Crosses(Row row, double x)
    {
        for (var i = 0; i < row.Words.Count; i++)
        {
            var word = row.Words[i];
            if (word.Left >= x)
                // A right column starts at its edge: text far into it is the next cell of a wider table.
                return i > 0 && (word.Left - row.Words[i - 1].Right < 0.6 * word.Size || word.Left - x > 3 * word.Size);
            if (word.Right > x) return true;
        }
        return false;
    }

    /// <summary>Where a right column starts, or null. Both sides must be wide: narrow ones are the cells of a table,
    /// which are read row by row.</summary>
    private static double? Gutter(List<Row> rows)
    {
        if (rows.Count < 3) return null;
        var from = rows.Min(r => r.Words[0].Left);
        var width = rows.Max(r => r.Words.Max(w => w.Right)) - from;
        var starts = rows.SelectMany(r => r.Words.Where((w, i) => i == 0 || w.Left - r.Words[i - 1].Right >= 0.6 * w.Size))
            .Select(w => w.Left - 1)
            .Where(x => x > from + 0.25 * width && x < from + 0.75 * width)
            .GroupBy(x => Math.Round(x / 3))
            .Where(g => g.Count() >= 3)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .Select(g => g.Min());

        foreach (var x in starts)
        {
            var apart = rows.Where(r => !Crosses(r, x)).ToList();
            var left = apart.Select(r => r.Words.Where(w => w.Left < x).ToList()).Where(w => w.Count > 0).ToList();
            var right = apart.Select(r => r.Words.Where(w => w.Left >= x).ToList()).Where(w => w.Count > 0).ToList();
            if (left.Count < 3 || right.Count < 3 || left.Count + right.Count < rows.Count - apart.Count) continue;
            if (!Prose(left) || !Prose(right)) continue;
            return x;
        }
        return null;

        // Lines of running text are wide and have several words, which the cells of a table seldom do.
        bool Prose(List<List<Span>> parts) =>
            parts.Select(p => p[^1].Right - p[0].Left).Order().ElementAt(parts.Count / 2) >= 0.25 * width
            && parts.Select(p => p.Count).Order().ElementAt(parts.Count / 2) >= 4;
    }

    /// <summary>Joins the lines of each paragraph, and writes the rows of a table with "|" between the cells.</summary>
    private static void Paragraphs(List<Row> rows, double paragraphStep, List<Block> blocks, int page)
    {
        var cells = rows.Select(Cells).ToList();
        rows = [.. rows];
        JoinHeaders(rows, cells);
        var table = new bool[rows.Count];
        // Rows of a table have cells that start at the same places, which loosely set text does not.
        for (var i = 1; i < rows.Count; i++)
            if (cells[i - 1].Skip(1).Any(a => cells[i].Skip(1).Any(b => Math.Abs(a.Left - b.Left) < 0.3 * a.Size)))
                table[i - 1] = table[i] = true;

        var right = rows.Count > 0 ? rows.Max(r => r.Words[^1].Right) : 0;
        var joins = false;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (table[i])
            {
                var line = $"| {string.Join(" | ", cells[i].Select(c => c.Text))} |";
                if (i > 0 && table[i - 1]) blocks[^1].Text.Append('\n').Append(line);
                else blocks.Add(new Block(line, true));
                blocks[^1].Cover(page, row);
                joins = false;
                continue;
            }

            var text = Bullet().Replace(string.Join(' ', row.Words.Select(w => w.Text)), "- ");
            var near = joins && rows[i - 1].Baseline - row.Baseline <= paragraphStep * Math.Max(rows[i - 1].Size, row.Size)
                && Math.Abs(rows[i - 1].Size - row.Size) < 1
                // A sentence that ends well before the right edge ends its paragraph.
                && !(blocks[^1].Text[^1] is '.' or '!' or '?' && right - rows[i - 1].Words[^1].Right > 4 * row.Size);
            // A sentence that goes on in the next column or on the next page starts with a small letter.
            var goesOn = i == 0 && blocks.Count > 0 && !blocks[^1].Table && text.Length > 0 && char.IsLower(text[0])
                && blocks[^1].Text[^1] is not ('.' or '!' or '?' or ':');
            if (!ListStart().IsMatch(text) && (near || goesOn)) Join(blocks[^1].Text, text);
            else blocks.Add(new Block(text, false));
            blocks[^1].Cover(page, row);
            joins = true;
        }
    }

    /// <summary>Makes one row of a table header whose lines are apart because a cell of it is wrapped: a line with
    /// every cell and then the rest of some of them, or a cell of two lines with the one-line cells halfway between.
    /// Only done when the cells start where those of the row below do, the lines are close together and that row is
    /// set clearly further down.</summary>
    private static void JoinHeaders(List<Row> rows, List<List<Span>> cells)
    {
        for (var below = 2; below < rows.Count; below++)
        {
            var columns = cells[below];
            if (columns.Count < 3 || HeaderStart(below) is not { } start) continue;
            var header = columns.Select(column =>
            {
                var parts = cells[start..below].SelectMany(line => line).Where(part => SameStart(part, column)).ToList();
                var text = new StringBuilder(parts[0].Text);
                foreach (var part in parts.Skip(1)) Join(text, part.Text);
                return parts[0] with { Text = text.ToString(), Right = parts.Max(p => p.Right) };
            }).ToList();
            cells[start] = header;
            cells.RemoveRange(start + 1, below - start - 1);
            rows.RemoveRange(start + 1, below - start - 1);
            below = start + 1;

            int? HeaderStart(int end)
            {
                var last = end - 1;
                var from = last;
                while (from > 0 && Fits(from) && cells[from].Count < columns.Count && Close(from - 1)) from--;
                var topAligned = from < last && Fits(from) && cells[from].Count == columns.Count;
                if (!topAligned)
                {
                    from = end - 3;
                    if (from < 0 || !Fits(from) || !Fits(from + 1) || !Fits(last) || !Close(from) || !Close(from + 1))
                        return null;
                    var around = Columns(from);
                    var middle = Columns(from + 1);
                    if (!around.SetEquals(Columns(last)) || around.Overlaps(middle)
                        || around.Count + middle.Count != columns.Count)
                        return null;
                }
                var height = rows[from].Baseline - rows[last].Baseline;
                var step = topAligned ? height / (last - from) : height;
                if (rows[last].Baseline - rows[end].Baseline < 1.5 * step) return null;
                // Only the first row of a table: further down it is a cell of the body that is wrapped.
                for (var i = from - 1; i >= 0 && Fits(i); i--)
                    if (cells[i].Count > 1)
                        return null;
                return from;
            }

            bool Fits(int line) => Columns(line) is var found && !found.Contains(-1) && found.Count == cells[line].Count;

            HashSet<int> Columns(int line) =>
                [.. cells[line].Select(part => columns.FindIndex(column => SameStart(part, column)))];

            bool Close(int line) =>
                rows[line].Baseline - rows[line + 1].Baseline <= 1.35 * Math.Max(rows[line].Size, rows[line + 1].Size);
        }

        static bool SameStart(Span a, Span b) => Math.Abs(a.Left - b.Left) < 0.3 * a.Size;
    }

    /// <summary>The parts of a row that have a wide space between them.</summary>
    private static List<Span> Cells(Row row)
    {
        var cells = new List<Span>();
        foreach (var word in row.Words)
        {
            if (cells.Count > 0 && word.Left - cells[^1].Right < 0.6 * word.Size)
                cells[^1] = cells[^1] with { Text = $"{cells[^1].Text} {word.Text}", Right = word.Right };
            else cells.Add(word);
        }
        // A bullet is often set far from its text.
        if (cells.Count > 1 && Bullet().Replace(cells[0].Text, "").Length == 0)
        {
            cells[1] = cells[1] with { Text = $"{cells[0].Text} {cells[1].Text}", Left = cells[0].Left };
            cells.RemoveAt(0);
        }
        return cells;
    }

    /// <summary>Adds the next line of a paragraph. A word divided at the end of a line keeps its hyphen, since it may
    /// be one that belongs there.</summary>
    private static void Join(StringBuilder paragraph, string line)
    {
        var end = paragraph.Length < 2 ? "" : paragraph.ToString(paragraph.Length - 2, 2);
        if (!Hyphenated().IsMatch(end) || !RestOfWord().IsMatch(line)) paragraph.Append(' ');
        paragraph.Append(line);
    }
}
