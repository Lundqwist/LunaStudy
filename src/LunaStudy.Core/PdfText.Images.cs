using System.Security.Cryptography;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace LunaStudy.Core;

/// <summary>The images of a PDF file, and the graphs drawn with lines, which are not images and can only be told of.
/// </summary>
public static partial class PdfText
{
    /// <summary>A scanned picture of a page, or a background, covers about this much of it.</summary>
    private const double PageCover = 0.85;
    /// <summary>In points: what is drawn smaller than this is a sign or an ornament.</summary>
    private const double MinDrawn = 36;
    /// <summary>A larger picture is not unpacked, since the file only says how large it is.</summary>
    private const long MaxPixels = 40_000_000;
    /// <summary>Far more than a real page has.</summary>
    private const int MaxImagesOnPage = 2000;

    private enum Kind { Image, Unreadable, Pieces, TooMuch }

    private sealed record Box(double Left, double Right, double Bottom, double Top)
    {
        public double Width => Right - Left;
        public double Height => Top - Bottom;

        public Box And(Box other) => new(Math.Min(Left, other.Left), Math.Max(Right, other.Right),
            Math.Min(Bottom, other.Bottom), Math.Max(Top, other.Top));

        public static Box Of(PdfRectangle r) => new(Math.Min(r.Left, r.Right), Math.Max(r.Left, r.Right),
            Math.Min(r.Bottom, r.Top), Math.Max(r.Bottom, r.Top));
    }

    /// <summary>A picture on a page: one image, or several that touch and make one.</summary>
    private sealed record Picture(Box Box, List<(IPdfImage Image, string Key)> Parts);

    /// <param name="After">The block it goes after, or null if it goes before all of them.</param>
    private sealed record Found(string Key, int Page, Block? After, Kind Kind, SourceImage? Image);

    private sealed class Pictured(string origin)
    {
        private readonly List<Found> found = [];
        private readonly Dictionary<string, (Kind Kind, SourceImage? Image)?> seen = new(StringComparer.Ordinal);
        /// <summary>The pages with a drawing, by what the drawing looks like.</summary>
        private readonly List<(int Page, string Look)> drawings = [];
        private readonly DocumentImages kept = new();
        private int scans;

        /// <param name="start">How many blocks there were before this page.</param>
        /// <param name="text">Whether the page has text.</param>
        public void Page(Page page, List<Block> blocks, int start, bool text, CancellationToken stop)
        {
            try
            {
                if (Drawing(page) is { } look) drawings.Add((page.Number, look));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Only the note about drawings is missed.
            }

            List<Picture> pictures;
            try
            {
                pictures = Together(page, stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                found.Add(new Found($"page {page.Number}", page.Number, null, Kind.Unreadable, null));
                return;
            }

            var scanned = false;
            foreach (var picture in pictures.OrderByDescending(p => p.Box.Top).ThenBy(p => p.Box.Left))
            {
                stop.ThrowIfCancellationRequested();
                var box = picture.Box;
                if (box.Width < MinDrawn || box.Height < MinDrawn) continue;
                // Text over a picture of the whole page: a scanned page, whose text is what counts.
                if (text && box.Width * box.Height >= PageCover * page.Width * page.Height)
                {
                    scanned = true;
                    continue;
                }
                var key = string.Join(' ', picture.Parts.Select(p => p.Key));
                if (!seen.TryGetValue(key, out var read))
                    seen[key] = read = picture.Parts.Count > 1 ? (Kind.Pieces, null) : Take(picture.Parts[0].Image, page.Number);
                if (read is not var (kind, image)) continue;
                found.Add(new Found(key, page.Number, Place(box, blocks, page.Number, start), kind,
                    image is null ? null : image with { Description = $"Image from page {page.Number}" }));
            }
            if (scanned) scans++;
        }

        /// <summary>The images of a page, with strips and tiles as one picture each.</summary>
        private static List<Picture> Together(Page page, CancellationToken stop)
        {
            var single = new List<Picture>();
            foreach (var image in page.GetImages().Take(MaxImagesOnPage))
            {
                stop.ThrowIfCancellationRequested();
                var key = $"{Convert.ToHexString(SHA256.HashData(image.RawMemory.Span))}:{image.WidthInSamples}x{image.HeightInSamples}";
                single.Add(new Picture(Box.Of(image.BoundingBox), [(image, key)]));
            }
            // First one above the other, then the columns that this makes beside each other.
            var columns = Join(single, b => (b.Left, b.Right), b => (b.Bottom, b.Top));
            return Join(columns, b => (b.Bottom, b.Top), b => (b.Left, b.Right));

            static List<Picture> Join(List<Picture> pictures, Func<Box, (double, double)> across,
                Func<Box, (double From, double To)> along)
            {
                var joined = new List<Picture>();
                foreach (var same in pictures.GroupBy(p =>
                             across(p.Box) is var (a, b) ? (Math.Round(a), Math.Round(b)) : default))
                {
                    Picture? last = null;
                    foreach (var next in same.OrderBy(p => along(p.Box).From))
                    {
                        if (last is not null && Math.Abs(along(next.Box).From - along(last.Box).To) <= 1)
                            last = new Picture(last.Box.And(next.Box), [.. last.Parts, .. next.Parts]);
                        else
                        {
                            if (last is not null) joined.Add(last);
                            last = next;
                        }
                    }
                    if (last is not null) joined.Add(last);
                }
                return joined;
            }
        }

        /// <summary>What an image gives, or null if it is too small to say anything.</summary>
        private (Kind, SourceImage?)? Take(IPdfImage image, int page)
        {
            try
            {
                if (Math.Min(image.WidthInSamples, image.HeightInSamples) < 100) return null;
                if (TooLarge(image) || image.MaskImage is { } mask && TooLarge(mask)) return (Kind.TooMuch, null);

                var raw = image.RawMemory.Span;
                byte[]? data = null;
                // A JPEG with four colours, for print, is shown wrongly or not at all.
                if (raw.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) && image.ColorSpaceDetails?.NumberOfColorComponents != 4)
                    data = raw.ToArray();
                else if (image.TryGetPng(out var png)) data = png;
                if (data is null) return (Kind.Unreadable, null);
                if (data.Length > PackFile.MaxImageBytes) return (Kind.TooMuch, null);

                if (ImageFilter.Take(data, $"Image from page {page}", origin) is not { } taken)
                    return ImageFilter.Size(data) is null ? (Kind.Unreadable, null) : null;
                return kept.Keep(taken) is { } own ? (Kind.Image, own) : (Kind.TooMuch, null);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return (Kind.Unreadable, null);
            }

            static bool TooLarge(IPdfImage image) => (long)image.WidthInSamples * image.HeightInSamples > MaxPixels;
        }

        /// <summary>The block a picture goes after: the last one above it, in the reading order. If the text around it
        /// does not say where, it goes after the page.</summary>
        private static Block? Place(Box box, List<Block> blocks, int page, int start)
        {
            var end = blocks.Count > 0 ? blocks[^1] : null;
            int? above = null, below = null;
            // The block before the page's own may go on onto it.
            for (var i = Math.Max(0, start - 1); i < blocks.Count; i++)
            {
                if (blocks[i].Page != page || blocks[i].Box is not { } text) continue;
                if (text.Right <= box.Left || text.Left >= box.Right) continue;
                if (text.Bottom >= box.Top - 2 && below is null) above = i;
                else if (text.Top <= box.Bottom + 2) below ??= i;
                else return end;
            }
            if (above is { } a) return blocks[a];
            if (below is not { } b) return end;
            // A paragraph from the page before cannot be cut.
            if (b < start) return blocks[b];
            return b > 0 ? blocks[b - 1] : null;
        }

        /// <summary>The text of the blocks with the images in their places.</summary>
        /// <param name="pages">How many pages were read.</param>
        public string Text(List<Block> blocks, int pages, List<string> notes)
        {
            // What is on most pages belongs to the page, such as the mark of a school.
            var repeated = found.GroupBy(f => f.Key)
                .Where(g => Repeated(g.Select(f => f.Page), pages)).Select(g => g.Key).ToHashSet();
            var shown = found.Where(f => !repeated.Contains(f.Key)).ToList();
            var after = shown.Where(f => f.Image is not null).ToLookup(f => f.After, f => DocumentImages.Block(f.Image!));
            kept.All.RemoveAll(image => !shown.Any(f => f.Image?.File == image.File));

            var frequent = drawings.GroupBy(d => d.Look)
                .Where(g => Repeated(g.Select(d => d.Page), pages)).Select(g => g.Key).ToHashSet();
            var drawn = drawings.Count(d => !frequent.Contains(d.Look));

            DocumentImages.Tell(notes, scans, "scanned page: only its text is kept, not the picture of the page.",
                "scanned pages: only their text is kept, not the pictures of the pages.");
            DocumentImages.Tell(notes, Of(Kind.Unreadable), "picture could not be read and is not included.",
                "pictures could not be read and are not included.");
            DocumentImages.Tell(notes, Of(Kind.Pieces), "picture is stored in pieces and is not included.",
                "pictures are stored in pieces and are not included.");
            DocumentImages.Tell(notes, Of(Kind.TooMuch), "picture is not included: too large, or too many.",
                "pictures are not included: too large, or too many.");
            if (drawn > 0)
                notes.Add($"About {drawn} {(drawn == 1 ? "page has" : "pages have")} graphs or drawings made of lines, " +
                    "which are not included.");
            if (drawn > 0 || Of(Kind.Unreadable) > 0 || Of(Kind.Pieces) > 0) notes.Add(DocumentImages.Suggestion);

            var parts = after[null].Concat(blocks.SelectMany(block =>
                after[block].Prepend(DocumentRead.NotHeading(block.Text.ToString()).Replace("\u00AD", ""))));
            return string.Join("\n\n", parts);

            int Of(Kind kind) => shown.Where(f => f.Kind == kind).Select(f => f.Key).Distinct().Count();
        }

        public IReadOnlyList<SourceImage> Images => kept.All;

        private static bool Repeated(IEnumerable<int> on, int pages) => pages >= 4 && on.Distinct().Count() * 2 > pages;

        /// <summary>What a page's graph looks like, or null if it seems to have none. Tables, rules, underlines and
        /// boxes are straight across or down, and signs and ornaments are small, so a graph is told by many slanting
        /// or curved strokes over a large enough area, or by bars of different heights on one line.</summary>
        private static string? Drawing(Page page)
        {
            var strokes = 0;
            Box? area = null;
            var bars = new List<Box>();
            foreach (var path in page.Paths)
            {
                if (path.IsClipping || !path.IsFilled && !path.IsStroked) continue;
                foreach (var part in path)
                {
                    if (part.GetBoundingRectangle() is not { } bounds) continue;
                    var box = Box.Of(bounds);
                    if (box.Width < 15 && box.Height < 15) continue;
                    if (path.IsFilled && part.IsDrawnAsRectangle)
                    {
                        if (box.Width is >= 4 and <= 100 && box.Height >= 4) bars.Add(box);
                        continue;
                    }
                    var slanted = 0;
                    var curves = 0;
                    foreach (var command in part.Commands)
                    {
                        if (command is PdfSubpath.Line line)
                        {
                            if (Math.Abs(line.To.X - line.From.X) > 0.5 && Math.Abs(line.To.Y - line.From.Y) > 0.5) slanted++;
                        }
                        else if (command is PdfSubpath.CubicBezierCurve or PdfSubpath.QuadraticBezierCurve) curves++;
                    }
                    // Up to two round boxes drawn in one go have only their corners curved.
                    if (slanted == 0 && curves <= 8) continue;
                    strokes += slanted + curves;
                    area = area?.And(box) ?? box;
                }
            }
            if (strokes >= 10 && area is { Width: >= 100, Height: >= 50 })
                return $"{strokes} {Math.Round(area.Left)} {Math.Round(area.Bottom)} {Math.Round(area.Width)} {Math.Round(area.Height)}";

            foreach (var line in bars.GroupBy(b => Math.Round(b.Bottom)))
                if (line.Select(b => Math.Round(b.Left)).Distinct().Count() >= 4
                    && line.Select(b => Math.Round(b.Height / 3)).Distinct().Count() >= 3)
                    return "bars " + string.Join(' ', line.Select(b => $"{Math.Round(b.Left)}:{Math.Round(b.Height)}"));
            return null;
        }
    }
}
