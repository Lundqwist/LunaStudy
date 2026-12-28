using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;

namespace LunaStudy.Core;

/// <summary>Where the figures of a page are, to be drawn: what is drawn close together, with its labels, up to the
/// running text around it. A caption tells which parts are one figure. When in doubt the figure is made larger.
/// </summary>
public static partial class PdfText
{
    /// <summary>In points: what is this close together is one drawing.</summary>
    private const double Near = 10;
    /// <summary>Far more than a real page has.</summary>
    private const int MaxShapes = 100_000;

    [GeneratedRegex(@"^(Figure|FIGURE|Fig\.?|FIG\.?|Figur|FIGUR|Bild|Diagram|Chart|CHART|Exhibit)\s*"
        + @"([A-Z]{1,4}[.\-]?)?\d+([.\-–]\d+)*[A-Za-z]?\s*($|[:.|\-—–](?!\d)|\s[\p{Lu}(])")]
    private static partial Regex FigureCaption();

    [GeneratedRegex(@"^[a-h]\)\s")]
    private static partial Regex PanelTitle();

    [GeneratedRegex(@"^(Table|TABLE|Tabell)\s*([A-Z]{1,4}[.\-]?)?\d+([.\-–]\d+)*[A-Za-z]?\s*($|[:.|\-—–](?!\d)|\s[\p{Lu}(])")]
    private static partial Regex TableCaption();

    /// <param name="Slants">Lines that are neither level nor upright, and curves.</param>
    /// <param name="Picture">The image, when it is one.</param>
    private sealed record Shape(Box Box, int Slants = 0, bool Filled = false, bool Dot = false, bool Arrow = false,
        Picture? Picture = null);

    private sealed record Cluster(Box Box, List<Shape> Shapes);

    private enum Role { Label, Prose, Heading, Caption, Margin }

    /// <summary>Words that are set together on one line.</summary>
    private sealed class Piece(string text, Box box, int words, double size)
    {
        public string Text { get; } = text;
        public Box Box { get; } = box;
        public int Words { get; } = words;
        public double Size { get; } = size;
        public Role Role { get; set; }
    }

    private sealed record Caption(Box Box, string Text);

    /// <summary>A part of a page that is one figure.</summary>
    /// <param name="Alone">The image, when the figure is that and nothing else, so that it can be taken as stored.
    /// </param>
    private sealed record Figure(Box Box, string Caption, Picture? Alone, string Look);

    /// <param name="words">The words that are level.</param>
    /// <param name="turned">The words that are not.</param>
    private static List<Figure> Figures(Page page, List<Span> words, List<(Box Box, double Size)> turned,
        List<Picture> pictures, CancellationToken stop)
    {
        var sheet = new Box(0, page.Width, 0, page.Height);
        var pieces = Pieces(words);
        var shapes = Shapes(page, sheet, stop);
        var separators = Separators(shapes, sheet, stop);
        shapes.RemoveAll(separators.Contains);
        // Tabs and bars at the sides of a page would tie all that they pass into one drawing.
        shapes.RemoveAll(s => s.Picture is null && (s.Box.Right < 0.06 * sheet.Width || s.Box.Left > 0.94 * sheet.Width));
        foreach (var picture in pictures)
            if (picture.Box.Within(sheet) is { } box && box.Width >= 2 && box.Height >= 2)
                shapes.Add(new Shape(box, Picture: picture));

        var captions = Roles(pieces, sheet, stop);
        // The titles of the panels of a figure, "a) ..." and on, are part of it and not running text.
        foreach (var title in pieces.Where(p => p.Role is Role.Prose or Role.Heading && PanelTitle().IsMatch(p.Text)
                     && shapes.Any(s => s.Box.Across(p.Box) > 0 && p.Box.Bottom - s.Box.Top is > -5 and < 40)).ToList())
        {
            title.Role = Role.Label;
            var line = title;
            foreach (var next in pieces.OrderByDescending(p => p.Box.Bottom))
                if (next.Role is Role.Prose or Role.Heading && line.Box.Bottom - next.Box.Bottom is > 0 and var step
                    && step <= 1.7 * next.Size && Math.Abs(next.Box.Left - title.Box.Left) < 20)
                {
                    next.Role = Role.Label;
                    line = next;
                }
        }
        // What stands on such a line at the top of a page is the header.
        foreach (var line in separators.Where(s => s.Box.Bottom > 0.82 * sheet.Height))
            foreach (var piece in pieces.Where(p => p.Box.Bottom - line.Box.Top is > -2 and < 14))
                piece.Role = Role.Margin;
        // A frame around running text, and a coloured box behind it, belong to the text.
        var prose = pieces.Where(p => p.Role == Role.Prose).ToList();
        shapes.RemoveAll(s => s.Picture is null && s.Box.Width >= 100 && s.Box.Height >= 20
            && prose.Count(p => s.Box.Holds(p.Box, 2)) >= 2);
        // So do a wide coloured ground with words on it, such as the bar of a heading, and the rule down the side
        // of a box of text.
        shapes.RemoveAll(s => s.Picture is null && s.Filled && s.Slants == 0 && s.Box.Width >= 0.6 * sheet.Width
            && pieces.Any(p => s.Box.Holds(p.Box, 4)));
        shapes.RemoveAll(s => s.Picture is null && s.Box.Width < 6 && s.Box.Height >= 60
            && prose.Count(p => p.Box.Left - s.Box.Right is > 0 and < 40 && p.Box.Down(s.Box) > 0) >= 2);

        var clusters = Clusters(shapes, stop);
        // A tall and narrow drawing at the side of a page is a bar or tab of the page, which would draw the figures
        // and the text beside it together.
        clusters.RemoveAll(c => c.Box.Width < 0.05 * sheet.Width && c.Box.Height >= 0.5 * sheet.Height
            && (c.Box.Left > 0.9 * sheet.Width || c.Box.Right < 0.1 * sheet.Width)
            && c.Shapes.All(s => s.Picture is null));
        // Straight lines around several lines of running text frame it. Only the pictures in such a frame are kept.
        clusters = clusters.SelectMany(c => c.Shapes.Sum(s => s.Slants) == 0 && prose.Count(p => c.Box.Holds(p.Box, 1)) >= 4
            ? Clusters(c.Shapes.Where(s => s.Picture is not null).ToList(), stop)
            : [c]).ToList();
        // What looks like a page header can be the top numbers or words of a figure that reaches that high.
        foreach (var piece in pieces.Where(p => p.Role == Role.Margin))
            if (clusters.Any(c => c.Box.Height >= 30 && c.Box.Holds(piece.Box, 12)))
                piece.Role = Role.Label;
        // A long title of an axis is a line by itself, set in the middle of what it names.
        foreach (var piece in prose.Where(p => !prose.Any(o => o != p && Math.Abs(o.Box.Bottom - p.Box.Bottom) < 2.5 * p.Size
                     && o.Box.Across(p.Box) > 0 || o != p && Math.Abs(o.Box.Left - p.Box.Left) < 2)))
            if (clusters.Any(c => c.Box.Width >= 0.8 * piece.Box.Width && c.Box.Down(piece.Box) > -3 * piece.Size
                    && Math.Abs(c.Box.Left + c.Box.Right - piece.Box.Left - piece.Box.Right) < 0.15 * c.Box.Width))
                piece.Role = Role.Label;

        // Lines of running text within a drawing are part of it, such as those in the boxes of a diagram.
        foreach (var piece in prose)
            if (clusters.Any(c => c.Shapes.Count >= 3 && c.Box.Holds(piece.Box, 1) && c.Shapes.Any(s => s.Slants > 0)))
                piece.Role = Role.Label;

        InColumns(pieces, clusters, stop);

        var loose = pieces.Where(p => p.Role == Role.Label).Select(p => (p.Box, p.Size))
            .Concat(turned)
            .ToList();
        var barriers = pieces.Where(p => p.Role != Role.Label).ToList();
        var tables = pieces.Where(p => p.Role == Role.Caption && TableCaption().IsMatch(p.Text)).Select(p => p.Box).ToList();
        var taken = new HashSet<Cluster>();
        var figures = new List<Figure>();

        foreach (var caption in captions.OrderByDescending(c => c.Box.Top))
        {
            stop.ThrowIfCancellationRequested();
            if (Captioned(caption, captions, clusters, taken, loose, barriers, sheet) is { } figure) figures.Add(figure);
        }

        // A drawing and its axes can be apart, and meet only with the words between and beside them.
        var others = clusters.Where(c => !taken.Contains(c) && !figures.Any(f => f.Box.Holds(c.Box, 4)))
            .Select(c =>
            {
                stop.ThrowIfCancellationRequested();
                return (c.Shapes, Own: c.Box, Full: Words(c.Shapes, c.Box));
            }).ToList();
        for (var i = 0; i < others.Count; i++)
            for (var j = i + 1; j < others.Count; j++)
            {
                stop.ThrowIfCancellationRequested();
                var (a, b) = (others[i], others[j]);
                if (a.Full.Box.Across(b.Full.Box) < 0 || a.Full.Box.Down(b.Full.Box) < 0) continue;
                a.Shapes.AddRange(b.Shapes);
                var own = a.Own.And(b.Own);
                others[i] = (a.Shapes, own, Words(a.Shapes, own));
                others.RemoveAt(j);
                j = i;
            }

        foreach (var (drawn, own, (box, labels)) in others)
        {
            stop.ThrowIfCancellationRequested();
            var alone = Alone(drawn, labels);
            // A banner or an ornament at the edge of the page.
            if (!LooksLikeFigure(own, box, drawn) || IsTable(box, drawn, loose, tables)
                || alone is null && (own.Bottom > 0.92 * sheet.Height || own.Top < 0.08 * sheet.Height))
                continue;
            figures.Add(new Figure(box, "", alone, Look(drawn)));
        }

        // What is around a picture is seldom part of it, unlike what stands on it.
        (Box Box, int Labels) Words(List<Shape> shapes, Box box) => shapes.All(s => s.Picture is not null)
            ? (box, loose.Count(l => l.Box.Overlap(box) > 0.5 * l.Box.Area))
            : WithLabels(box, loose);

        // Those that lie over each other are drawn as one.
        for (var i = 0; i < figures.Count; i++)
            for (var j = i + 1; j < figures.Count; j++)
            {
                stop.ThrowIfCancellationRequested();
                var (a, b) = (figures[i], figures[j]);
                // Less is needed when one has no caption of its own: it is likely a part of the other.
                var much = a.Caption.Length > 0 && b.Caption.Length > 0 ? 0.3 : 0.1;
                if (a.Box.Overlap(b.Box) < much * Math.Min(a.Box.Area, b.Box.Area)) continue;
                figures[i] = new Figure(a.Box.And(b.Box), a.Caption.Length > 0 ? a.Caption : b.Caption, null,
                    a.Look + b.Look);
                figures.RemoveAt(j);
                j = i;
            }

        return figures.Select(f => f.Alone is not null ? f
            : f with { Box = new Box(f.Box.Left - 3, f.Box.Right + 3, f.Box.Bottom - 3, f.Box.Top + 3).Within(sheet)! })
            .OrderByDescending(f => f.Box.Top).ThenBy(f => f.Box.Left).ToList();
    }

    /// <summary>The lines across a page that set the header or a section apart. They are part of no figure.</summary>
    private static HashSet<Shape> Separators(List<Shape> shapes, Box sheet, CancellationToken stop)
    {
        var across = shapes.Where(s => s.Picture is null && s.Box.Height < 2 && s.Box.Width >= 0.5 * sheet.Width)
            .Distinct().OrderBy(s => s.Box.Bottom).ToList();
        var apart = new HashSet<Shape>();
        for (var i = 0; i < across.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            var line = across[i];
            // Two such lines that are close are beside each other in this order, which spares looking at all shapes
            // for each of very many lines.
            if (i > 0 && across[i - 1].Box.Gap(line.Box) <= 2
                || i + 1 < across.Count && across[i + 1].Box.Gap(line.Box) <= 2) continue;
            if (!shapes.Any(o => o != line && o.Box.Gap(line.Box) <= 2)) apart.Add(line);
        }
        return apart;
    }

    /// <summary>A line that starts where the lines of a column of text do, and is set as they are, is part of that
    /// column, though it is too short to be told as running text: it is not a word of a drawing beside it.</summary>
    private static void InColumns(List<Piece> pieces, List<Cluster> clusters, CancellationToken stop)
    {
        var prose = pieces.Where(p => p.Role == Role.Prose).ToList();
        var labels = pieces.Where(p => p.Role == Role.Label && p.Words >= 2
            && !clusters.Any(c => c.Box.Overlap(p.Box) > 0)).ToList();
        for (var found = true; found;)
        {
            stop.ThrowIfCancellationRequested();
            found = false;
            foreach (var label in labels.Where(l => l.Role == Role.Label))
            {
                stop.ThrowIfCancellationRequested();
                // The line next to it, in the same column. A first line may be set in from it.
                if (!prose.Any(p => Math.Abs(p.Size - label.Size) < 0.8
                        && Math.Abs(p.Box.Bottom - label.Box.Bottom) <= 1.4 * label.Size
                        && (Math.Abs(p.Box.Left - label.Box.Left) < 2
                            || p.Box.Bottom < label.Box.Bottom && label.Box.Left - p.Box.Left is > 0 and < 30)
                        && prose.Count(o => Math.Abs(o.Box.Left - p.Box.Left) < 2) >= 4)) continue;
                label.Role = Role.Prose;
                prose.Add(label);
                found = true;
            }
        }
    }

    private static Picture? Alone(List<Shape> shapes, int labels) =>
        labels == 0 && shapes is [{ Picture: { } picture }] ? picture : null;

    /// <summary>What a figure looks like, to tell those that are on every page.</summary>
    private static string Look(List<Shape> shapes)
    {
        var hash = 0L;
        foreach (var shape in shapes)
            hash = unchecked(hash * 31 + (long)Math.Round(shape.Box.Left) * 7919 + (long)Math.Round(shape.Box.Bottom) * 104729
                + (long)Math.Round(shape.Box.Width) * 1299709 + (long)Math.Round(shape.Box.Height)
                + (shape.Picture?.Parts[0].Key.GetHashCode(StringComparison.Ordinal) ?? 0));
        return $"figure {shapes.Count} {hash}";
    }

    private static List<Piece> Pieces(List<Span> words)
    {
        var pieces = new List<Piece>();
        foreach (var row in Rows(words))
        {
            var from = 0;
            for (var i = 1; i <= row.Words.Count; i++)
            {
                if (i < row.Words.Count && row.Words[i].Left - row.Words[i - 1].Right < 1.5 * row.Words[i].Size) continue;
                var part = row.Words.GetRange(from, i - from);
                from = i;
                var size = part.Max(w => w.Size);
                pieces.Add(new Piece(string.Join(' ', part.Select(w => w.Text)),
                    new Box(part[0].Left, part.Max(w => w.Right), part[0].Baseline - 0.2 * size, part[0].Baseline + 0.75 * size),
                    part.Count, size));
            }
        }
        return pieces;
    }

    /// <summary>Tells running text, headings, captions and page headers from the words of figures.</summary>
    /// <returns>The captions of figures, each with all its lines.</returns>
    private static List<Caption> Roles(List<Piece> pieces, Box sheet, CancellationToken stop)
    {
        var sizes = pieces.Where(p => p.Words >= 6).OrderBy(p => p.Size).ToList();
        var body = sizes.Count > 0 ? sizes[sizes.Count / 2].Size : 10;

        foreach (var piece in pieces)
            // Points of a graph can be letters of a font, which no running text is made of.
            if (piece.Size >= 0.85 * body && piece.Text.Count(char.IsLetter) >= 2 * piece.Words
                && (piece.Words >= 6 && piece.Box.Width >= Math.Max(150, 0.25 * sheet.Width)
                    || piece.Words >= 4 && piece.Box.Width >= 0.55 * sheet.Width))
                piece.Role = Role.Prose;

        var ordered = pieces.OrderByDescending(p => p.Box.Bottom).ToList();

        // Narrow running text, such as that which goes around a picture: several lines with the same edge.
        foreach (var first in ordered.Where(p => p.Words >= 3))
        {
            stop.ThrowIfCancellationRequested();
            var lines = new List<Piece> { first };
            while (ordered.FirstOrDefault(p => p.Words >= 3 && p.Box.Width >= 60 && Follows(lines[^1], p)
                       && (Math.Abs(p.Box.Left - first.Box.Left) < 2 || Math.Abs(p.Box.Right - first.Box.Right) < 2)) is { } next)
                lines.Add(next);
            if (lines.Count >= 4)
                foreach (var line in lines.Where(l => l.Text.Count(char.IsLetter) >= 2 * l.Words))
                    line.Role = Role.Prose;
        }

        // The first and last lines of a paragraph are shorter than the others. From the top down.
        for (var i = 0; i < ordered.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            var piece = ordered[i];
            if (piece.Role == Role.Prose) continue;
            if (ordered.Any(p => p.Role == Role.Prose && Follows(p, piece) && Math.Abs(p.Box.Left - piece.Box.Left) < 2))
                piece.Role = Role.Prose;
            else if (piece.Words >= 4 && ordered.Any(p => p.Role == Role.Prose && Follows(piece, p)
                         && piece.Box.Left - p.Box.Left is > -2 and < 40 && Math.Abs(piece.Box.Right - p.Box.Right) < 12))
                piece.Role = Role.Prose;
        }

        var margins = prosePlaces();
        foreach (var piece in pieces)
            if (piece.Box.Bottom > 0.925 * sheet.Height || piece.Box.Top < 0.065 * sheet.Height)
                piece.Role = Role.Margin;
            else if (piece.Size >= 1.15 * body && piece.Text.Any(char.IsLetter)
                     && margins.Any(left => Math.Abs(left - piece.Box.Left) < 3))
                piece.Role = Role.Heading;

        var captions = new List<Caption>();
        foreach (var first in ordered)
        {
            stop.ThrowIfCancellationRequested();
            var table = TableCaption().IsMatch(first.Text);
            if (!table && !FigureCaption().IsMatch(first.Text)) continue;
            // In running text, "Figure 2." can end a sentence that began on the line above.
            if (ordered.Any(p => p.Role == Role.Prose && Follows(p, first) && Math.Abs(p.Box.Left - first.Box.Left) < 2
                                 && p.Text[^1] is not ('.' or '!' or '?' or ':')))
                continue;
            first.Role = Role.Caption;
            var (box, text, last) = (first.Box, first.Text, first);
            foreach (var next in ordered)
            {
                if (next.Box.Bottom >= last.Box.Bottom || !Follows(last, next) || next.Box.Across(box) <= 0
                    || next.Role is not (Role.Label or Role.Prose) || FigureCaption().IsMatch(next.Text))
                    continue;
                (box, text, last) = (box.And(next.Box), $"{text} {next.Text}", next);
                next.Role = Role.Caption;
            }
            if (!table) captions.Add(new Caption(box, text));
        }
        return captions;

        // Where lines of running text start.
        List<double> prosePlaces() => pieces.Where(p => p.Role == Role.Prose).Select(p => p.Box.Left).Distinct().ToList();

        // The next line of the same text.
        static bool Follows(Piece above, Piece below) =>
            above.Box.Bottom - below.Box.Bottom is > 0 and var step && step <= 1.7 * below.Size
            && Math.Abs(above.Size - below.Size) < 0.8;
    }

    /// <summary>What is drawn on a page, without what cannot be seen.</summary>
    private static List<Shape> Shapes(Page page, Box sheet, CancellationToken stop)
    {
        var shapes = new List<Shape>();
        foreach (var path in page.Paths)
        {
            stop.ThrowIfCancellationRequested();
            if (path.IsClipping || !path.IsFilled && !path.IsStroked) continue;
            // White on white, such as the background that drawing programs put behind a figure.
            if ((!path.IsFilled || IsWhite(path, false)) && (!path.IsStroked || IsWhite(path, true))) continue;
            foreach (var part in path)
            {
                stop.ThrowIfCancellationRequested();
                if (shapes.Count >= MaxShapes) return shapes;
                if (part.GetBoundingRectangle() is not { } bounds || Box.Of(bounds).Within(sheet) is not { } box) continue;
                // The whole page: a background or a border.
                if (box.Area >= 0.8 * sheet.Area) continue;
                var (lines, curves) = (0, 0);
                foreach (var command in part.Commands)
                {
                    if (command is PdfSubpath.Line line)
                    {
                        // Cut to what is seen, a curve is many short lines, which in a small dot are very short.
                        var least = Math.Min(0.5, 0.03 * Math.Max(box.Width, box.Height));
                        if (Math.Abs(line.To.X - line.From.X) > least && Math.Abs(line.To.Y - line.From.Y) > least) lines++;
                    }
                    else if (command is PdfSubpath.CubicBezierCurve or PdfSubpath.QuadraticBezierCurve) curves++;
                }
                // The side of a cell of a table, drawn as a thin shape with slanted ends.
                if (!path.IsStroked && Math.Min(box.Width, box.Height) < 2) (lines, curves) = (0, 0);
                var small = Math.Max(box.Width, box.Height) < 15;
                shapes.Add(new Shape(box, lines + curves, path.IsFilled,
                    Dot: small && (curves > 0 || lines >= 6), Arrow: small && path.IsFilled && lines is > 0 and <= 4 && curves <= 2));
            }
        }
        return shapes;

        static bool IsWhite(PdfPath path, bool stroke)
        {
            try
            {
                return (stroke ? path.StrokeColor : path.FillColor)?.ToRGBValues() is var (r, g, b)
                    && Math.Min(r, Math.Min(g, b)) > 0.985;
            }
            // A pattern has no colour to ask for.
            catch (Exception)
            {
                return false;
            }
        }
    }

    private static List<Cluster> Clusters(List<Shape> shapes, CancellationToken stop)
    {
        var clusters = new List<Cluster>();
        foreach (var shape in shapes)
        {
            stop.ThrowIfCancellationRequested();
            var cluster = new Cluster(shape.Box, [shape]);
            while (clusters.FindIndex(c => c.Box.Gap(cluster.Box) <= Near) is var at and >= 0)
            {
                var other = clusters[at];
                clusters[at] = clusters[^1];
                clusters.RemoveAt(clusters.Count - 1);
                // The longer list is added to, so that many shapes do not take long.
                var (more, fewer) = other.Shapes.Count > cluster.Shapes.Count
                    ? (other.Shapes, cluster.Shapes)
                    : (cluster.Shapes, other.Shapes);
                more.AddRange(fewer);
                cluster = new Cluster(cluster.Box.And(other.Box), more);
            }
            clusters.Add(cluster);
        }
        return clusters;
    }

    /// <summary>Whether what looks like a drawing is the shading and rules of a table: named as one, or full of rows
    /// of words.</summary>
    private static bool IsTable(Box box, List<Shape> shapes, List<(Box Box, double Size)> loose, List<Box> tables) =>
        shapes.All(s => s.Picture is null) && shapes.Sum(s => s.Slants) < 10
        && (tables.Any(t => t.Across(box) > 0 && t.Bottom - box.Top is > -20 and < 60)
            || loose.Where(l => box.Holds(l.Box, 1)).GroupBy(l => Math.Round(l.Box.Bottom))
                .Count(row => row.Count() >= 3) >= 10);

    /// <summary>Whether a drawing without a caption is a figure. Tables, rules, underlines and frames are straight
    /// across or down.</summary>
    /// <param name="drawn">What is drawn, without the words.</param>
    /// <param name="box">With the words.</param>
    private static bool LooksLikeFigure(Box drawn, Box box, List<Shape> shapes)
    {
        if (shapes.Any(s => s.Picture is not null && s.Box.Width >= MinDrawn && s.Box.Height >= MinDrawn)) return true;
        if (drawn.Width < 20 || drawn.Height < 20 || box.Width < 50 || box.Height < 40) return false;

        // The marks of an axis. The points of a graph can be letters of a font, so it may be all that is drawn.
        if (shapes.Count(s => s.Picture is null && Math.Min(s.Box.Width, s.Box.Height) < 1
                && Math.Max(s.Box.Width, s.Box.Height) is >= 1.5 and <= 8) >= 6)
            return true;

        var rectangles = shapes.Count(s => s.Box.Width >= 20 && s.Box.Height >= 12 && s.Picture is null);
        if (rectangles >= 2 && shapes.Any(s => s.Arrow)) return true;
        if (shapes.Where(s => !s.Dot).Sum(s => s.Slants) >= 10) return true;
        var dots = shapes.Where(s => s.Dot).ToList();
        if (Distinct(dots, s => s.Box.Left) >= 8 && Distinct(dots, s => s.Box.Bottom) >= 8) return true;

        var bars = shapes.Where(s => s.Filled && s.Slants == 0 && Math.Min(s.Box.Width, s.Box.Height) >= 2.5).ToList();
        return bars.GroupBy(b => Math.Round(b.Box.Bottom)).Any(line => Distinct(line, b => b.Box.Left) >= 4
                   && line.Select(b => Math.Round(b.Box.Height / 3)).Distinct().Count() >= 3
                   && line.All(b => b.Box.Width <= 100))
            || bars.GroupBy(b => Math.Round(b.Box.Left)).Any(line => Distinct(line, b => b.Box.Bottom) >= 4
                && line.Select(b => Math.Round(b.Box.Width / 3)).Distinct().Count() >= 3
                && line.All(b => b.Box.Height <= 100));

        static int Distinct(IEnumerable<Shape> shapes, Func<Shape, double> of) =>
            shapes.Select(s => Math.Round(of(s))).Distinct().Count();
    }

    /// <summary>The box with the words in it and beside it: numbers and titles of axes, legends and so on.</summary>
    private static (Box Box, int Labels) WithLabels(Box box, List<(Box Box, double Size)> loose)
    {
        var left = loose.ToList();
        var labels = 0;
        for (var grown = true; grown;)
        {
            grown = false;
            for (var i = left.Count - 1; i >= 0; i--)
            {
                var (text, size) = left[i];
                var near = text.Across(box) > 0
                    ? text.Down(box) > -1.8 * size
                    : text.Down(box) > 0 && text.Across(box) > -(2 * size + 8);
                if (!near) continue;
                box = box.And(text);
                left.RemoveAt(i);
                labels++;
                grown = true;
            }
        }
        return (box, labels);
    }

    /// <summary>The figure that a caption names: what is drawn between it and the running text on its other side, or
    /// null if there is nothing drawn.</summary>
    private static Figure? Captioned(Caption caption, List<Caption> captions, List<Cluster> clusters,
        HashSet<Cluster> taken, List<(Box Box, double Size)> loose, List<Piece> barriers, Box sheet)
    {
        var (from, to) = Part(caption);
        var free = clusters.Where(c => !taken.Contains(c)).ToList();
        var above = Band(caption, true);
        var below = Band(caption, false);
        var chosen = above.Count > 0 && (below.Count == 0 || Distance(caption, above) <= Distance(caption, below) + 25)
            ? above
            : below;
        // What stands under the caption can have its own caption under it, as a graph under a table that is also
        // called a figure has.
        if (chosen == below && chosen.Count > 0 && captions.Any(o => o.Box.Top < caption.Box.Bottom
                && Band(o, true) is var its && its.Intersect(chosen).Any() && Band(o, false).Count == 0
                && Apart(o, its) < Apart(caption, chosen)))
            return null;
        // A caption in the margin, beside its figure.
        if (chosen.Count == 0)
            chosen = free.Where(c => c.Box.Down(caption.Box) > 0 && Big(c)).ToList();
        if (chosen.Count == 0) return null;

        var box = chosen.Select(c => c.Box).Aggregate((a, b) => a.And(b));
        var shapes = chosen.SelectMany(c => c.Shapes).ToList();
        // Nothing but rules: a table, though it is called a figure.
        if (shapes.All(s => s.Picture is null && s.Slants == 0 && Math.Min(s.Box.Width, s.Box.Height) < 2)) return null;
        foreach (var cluster in chosen) taken.Add(cluster);
        var lower = box.Bottom >= caption.Box.Top - 2;
        var upper = box.Top <= caption.Box.Bottom + 2;
        var (grown, labels) = WithLabels(box, loose.Where(l => l.Box.Across(new Box(from, to, 0, 0)) > 0
            && (!lower || l.Box.Bottom >= caption.Box.Top - 2) && (!upper || l.Box.Top <= caption.Box.Bottom + 2)).ToList());
        return new Figure(grown, caption.Text, Alone(shapes, labels), Look(shapes));

        // The part of the width that is looked at, which is less when figures are beside each other.
        (double From, double To) Part(Caption own)
        {
            var (from, to) = Column(own.Box, barriers, sheet);
            foreach (var other in captions)
            {
                if (other == own || other.Box.Down(own.Box) <= 0 || other.Box.Across(own.Box) > 0) continue;
                if (other.Box.Left > own.Box.Right) to = Math.Min(to, (own.Box.Right + other.Box.Left) / 2);
                else from = Math.Max(from, (own.Box.Left + other.Box.Right) / 2);
            }
            return (from, to);
        }

        // The drawings from a caption up, or down, to the first running text. None if they are only short rules, such
        // as those under the letters of a caption, which are no figure.
        List<Cluster> Band(Caption caption, bool up)
        {
            var (from, to) = Part(caption);
            var limit = up ? sheet.Top : sheet.Bottom;
            foreach (var barrier in barriers)
            {
                if (barrier.Box.Across(new Box(from, to, 0, 0)) <= Math.Min(20, 0.5 * barrier.Box.Width)) continue;
                if (up && barrier.Box.Bottom >= caption.Box.Top) limit = Math.Min(limit, barrier.Box.Bottom);
                if (!up && barrier.Box.Top <= caption.Box.Bottom) limit = Math.Max(limit, barrier.Box.Top);
            }
            var found = free.Where(c =>
            {
                var middle = (c.Box.Bottom + c.Box.Top) / 2;
                return (up ? middle > caption.Box.Top - 4 && middle < limit : middle < caption.Box.Bottom + 4 && middle > limit)
                    && c.Box.Across(new Box(from, to, 0, 0)) > 0.5 * Math.Min(c.Box.Width, to - from);
            }).ToList();
            return found.Any(Big) ? found : [];
        }

        double Distance(Caption caption, List<Cluster> found) =>
            found.Where(Big).Min(c => Math.Max(0, -c.Box.Down(caption.Box)));

        // With the words of the drawings, which can reach far from what is drawn.
        double Apart(Caption caption, List<Cluster> found) =>
            found.Where(Big).Min(c => Math.Max(0, -WithLabels(c.Box, loose).Box.Down(caption.Box)));

        // With its words: the points of a graph can be letters of a font, and only the axis drawn.
        bool Big(Cluster cluster) => WithLabels(cluster.Box, loose).Box is { Width: >= 40, Height: >= 24 };
    }

    /// <summary>The part of the page's width that the caption's figure is looked for in.</summary>
    private static (double From, double To) Column(Box caption, List<Piece> barriers, Box sheet)
    {
        var middle = sheet.Width / 2;
        var prose = barriers.Where(b => b.Role == Role.Prose).ToList();
        if (caption.Width >= 0.52 * sheet.Width) return (0, sheet.Width);
        var left = prose.Count(p => p.Box.Right < middle + 8) >= 4;
        var right = prose.Count(p => p.Box.Left > middle - 8) >= 4;
        // A figure can fill its column, which then has no text. Text that goes over the middle tells of one column.
        var whole = prose.Any(p => p.Box.Left < middle - 8 && p.Box.Right > middle + 8);
        if (caption.Right < middle + 8 && right && (left || !whole)) return (0, middle);
        if (caption.Left > middle - 8 && left && (right || !whole)) return (middle, sheet.Width);
        return (0, sheet.Width);
    }
}
