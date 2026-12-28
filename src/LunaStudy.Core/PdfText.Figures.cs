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
        + @"([A-Z][.\-]?)?\d+([.\-–]\d+)*[a-z]?\s*($|[:.|\-—–]|\s[\p{Lu}(])")]
    private static partial Regex FigureCaption();

    [GeneratedRegex(@"^(Table|TABLE|Tabell)\s*([A-Z][.\-]?)?\d+([.\-–]\d+)*\s*($|[:.|\-—–]|\s[\p{Lu}(])")]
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
        foreach (var picture in pictures)
            if (picture.Box.Within(sheet) is { } box && box.Width >= 2 && box.Height >= 2)
                shapes.Add(new Shape(box, Picture: picture));

        var captions = Roles(pieces, sheet);
        // A frame around running text, and a coloured box behind it, belong to the text.
        var prose = pieces.Where(p => p.Role == Role.Prose).ToList();
        shapes.RemoveAll(s => s.Picture is null && s.Box.Width >= 100 && s.Box.Height >= 20
            && prose.Count(p => s.Box.Holds(p.Box, 2)) >= 2);

        var clusters = Clusters(shapes, stop);
        // Lines of running text within a drawing are part of it, such as those in the boxes of a diagram.
        foreach (var piece in prose)
            if (clusters.Any(c => c.Shapes.Count >= 3 && c.Box.Holds(piece.Box, 1) && c.Shapes.Any(s => s.Slants > 0)))
                piece.Role = Role.Label;

        var loose = pieces.Where(p => p.Role == Role.Label).Select(p => (p.Box, p.Size))
            .Concat(turned)
            .ToList();
        var barriers = pieces.Where(p => p.Role != Role.Label).ToList();
        var taken = new HashSet<Cluster>();
        var figures = new List<Figure>();

        foreach (var caption in captions.OrderByDescending(c => c.Box.Top))
        {
            stop.ThrowIfCancellationRequested();
            if (Captioned(caption, captions, clusters, taken, loose, barriers, sheet) is { } figure) figures.Add(figure);
        }

        foreach (var cluster in clusters.Where(c => !taken.Contains(c)))
        {
            stop.ThrowIfCancellationRequested();
            if (figures.Any(f => f.Box.Holds(cluster.Box, 4)) || !LooksLikeFigure(cluster)) continue;
            var (box, labels) = WithLabels(cluster.Box, loose);
            var alone = Alone(cluster.Shapes, labels);
            // A banner or an ornament at the edge of the page.
            if (alone is null && (box.Bottom > 0.92 * sheet.Height || box.Top < 0.08 * sheet.Height
                    || box.Height < 50 || box.Width < 72 || box.Width > 4 * box.Height && box.Height < 100))
                continue;
            figures.Add(new Figure(box, "", alone, Look(cluster.Shapes)));
        }

        // Those that lie over each other are drawn as one.
        for (var i = 0; i < figures.Count; i++)
            for (var j = i + 1; j < figures.Count; j++)
            {
                var (a, b) = (figures[i], figures[j]);
                if (a.Box.Overlap(b.Box) < 0.3 * Math.Min(a.Box.Area, b.Box.Area)) continue;
                figures[i] = new Figure(a.Box.And(b.Box), a.Caption.Length > 0 ? a.Caption : b.Caption, null,
                    a.Look + b.Look);
                figures.RemoveAt(j);
                j = i;
            }

        return figures.Select(f => f.Alone is not null ? f
            : f with { Box = new Box(f.Box.Left - 3, f.Box.Right + 3, f.Box.Bottom - 3, f.Box.Top + 3).Within(sheet)! })
            .OrderByDescending(f => f.Box.Top).ThenBy(f => f.Box.Left).ToList();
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
    private static List<Caption> Roles(List<Piece> pieces, Box sheet)
    {
        var sizes = pieces.Where(p => p.Words >= 6).OrderBy(p => p.Size).ToList();
        var body = sizes.Count > 0 ? sizes[sizes.Count / 2].Size : 10;

        foreach (var piece in pieces)
            if (piece.Size >= 0.85 * body
                && (piece.Words >= 6 && piece.Box.Width >= Math.Max(150, 0.25 * sheet.Width)
                    || piece.Words >= 4 && piece.Box.Width >= 0.55 * sheet.Width))
                piece.Role = Role.Prose;

        // The first and last lines of a paragraph are shorter than the others. From the top down.
        var ordered = pieces.OrderByDescending(p => p.Box.Bottom).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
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
                if (shapes.Count >= MaxShapes) return shapes;
                if (part.GetBoundingRectangle() is not { } bounds || Box.Of(bounds).Within(sheet) is not { } box) continue;
                // The whole page: a background or a border.
                if (box.Area >= 0.8 * sheet.Area) continue;
                var (lines, curves) = (0, 0);
                foreach (var command in part.Commands)
                {
                    if (command is PdfSubpath.Line line)
                    {
                        if (Math.Abs(line.To.X - line.From.X) > 0.5 && Math.Abs(line.To.Y - line.From.Y) > 0.5) lines++;
                    }
                    else if (command is PdfSubpath.CubicBezierCurve or PdfSubpath.QuadraticBezierCurve) curves++;
                }
                // The side of a cell of a table, drawn as a thin shape with slanted ends.
                if (!path.IsStroked && Math.Min(box.Width, box.Height) < 2) (lines, curves) = (0, 0);
                var small = Math.Max(box.Width, box.Height) < 15;
                shapes.Add(new Shape(box, lines + curves, path.IsFilled,
                    Dot: small && curves > 0, Arrow: small && path.IsFilled && lines is > 0 and <= 4 && curves <= 2));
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

    /// <summary>Whether a drawing without a caption is a figure. Tables, rules, underlines and frames are straight
    /// across or down.</summary>
    private static bool LooksLikeFigure(Cluster cluster)
    {
        var (box, shapes) = (cluster.Box, cluster.Shapes);
        if (shapes.Any(s => s.Picture is not null && s.Box.Width >= MinDrawn && s.Box.Height >= MinDrawn)) return true;
        if (box.Width < 72 || box.Height < 40) return false;

        var rectangles = shapes.Count(s => s.Box.Width >= 20 && s.Box.Height >= 12 && s.Picture is null);
        if (rectangles >= 2 && shapes.Any(s => s.Arrow)) return true;
        if (box.Width < 100 || box.Height < 50) return false;
        if (shapes.Where(s => !s.Dot).Sum(s => s.Slants) >= 10) return true;
        var dots = shapes.Where(s => s.Dot).ToList();
        if (Distinct(dots, s => s.Box.Left) >= 8 && Distinct(dots, s => s.Box.Bottom) >= 8) return true;

        var bars = shapes.Where(s => s.Filled && s.Slants == 0 && Math.Min(s.Box.Width, s.Box.Height) >= 4).ToList();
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
        var (from, to) = Column(caption.Box, barriers, sheet);
        // Figures beside each other, each with its caption.
        foreach (var other in captions)
        {
            if (other == caption || other.Box.Down(caption.Box) <= 0 || other.Box.Across(caption.Box) > 0) continue;
            if (other.Box.Left > caption.Box.Right) to = Math.Min(to, (caption.Box.Right + other.Box.Left) / 2);
            else from = Math.Max(from, (caption.Box.Left + other.Box.Right) / 2);
        }

        var free = clusters.Where(c => !taken.Contains(c)).ToList();
        var above = Band(true);
        var below = Band(false);
        var chosen = above.Count > 0 && (below.Count == 0 || Distance(above) <= Distance(below) + 25) ? above : below;
        // A caption in the margin, beside its figure.
        if (chosen.Count == 0)
            chosen = free.Where(c => c.Box.Down(caption.Box) > 0 && Big(c.Box)).ToList();
        if (chosen.Count == 0) return null;

        var box = chosen.Select(c => c.Box).Aggregate((a, b) => a.And(b));
        if (!Big(box)) return null;
        var shapes = chosen.SelectMany(c => c.Shapes).ToList();
        foreach (var cluster in chosen) taken.Add(cluster);
        var lower = box.Bottom >= caption.Box.Top - 2;
        var upper = box.Top <= caption.Box.Bottom + 2;
        var (grown, labels) = WithLabels(box, loose.Where(l => l.Box.Across(new Box(from, to, 0, 0)) > 0
            && (!lower || l.Box.Bottom >= caption.Box.Top - 2) && (!upper || l.Box.Top <= caption.Box.Bottom + 2)).ToList());
        return new Figure(grown, caption.Text, Alone(shapes, labels), Look(shapes));

        // The drawings from the caption up, or down, to the first running text.
        List<Cluster> Band(bool up)
        {
            var limit = up ? sheet.Top : sheet.Bottom;
            foreach (var barrier in barriers)
            {
                if (barrier.Box.Across(new Box(from, to, 0, 0)) <= Math.Min(20, 0.5 * barrier.Box.Width)) continue;
                if (up && barrier.Box.Bottom >= caption.Box.Top) limit = Math.Min(limit, barrier.Box.Bottom);
                if (!up && barrier.Box.Top <= caption.Box.Bottom) limit = Math.Max(limit, barrier.Box.Top);
            }
            return free.Where(c =>
            {
                var middle = (c.Box.Bottom + c.Box.Top) / 2;
                return (up ? middle > caption.Box.Top - 4 && middle < limit : middle < caption.Box.Bottom + 4 && middle > limit)
                    && c.Box.Across(new Box(from, to, 0, 0)) > 0.5 * Math.Min(c.Box.Width, to - from);
            }).ToList();
        }

        double Distance(List<Cluster> found) => found.Min(c => Math.Max(0, -c.Box.Down(caption.Box)));

        static bool Big(Box box) => box.Width >= 40 && box.Height >= 24;
    }

    /// <summary>The part of the page's width that the caption's figure is looked for in.</summary>
    private static (double From, double To) Column(Box caption, List<Piece> barriers, Box sheet)
    {
        var middle = sheet.Width / 2;
        var prose = barriers.Where(b => b.Role == Role.Prose).ToList();
        if (caption.Width < 0.52 * sheet.Width && prose.Count(p => p.Box.Right < middle + 8) >= 4
            && prose.Count(p => p.Box.Left > middle - 8) >= 4)
        {
            if (caption.Right < middle + 8) return (0, middle);
            if (caption.Left > middle - 8) return (middle, sheet.Width);
        }
        return (0, sheet.Width);
    }
}
