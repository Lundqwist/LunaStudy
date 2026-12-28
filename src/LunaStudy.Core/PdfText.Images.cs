using System.Diagnostics;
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
    /// <summary>Sharp enough to read the small numbers of a graph.</summary>
    private const int Dpi = 200;
    private const int MaxPixelSide = 2000;

    private enum Kind { Image, Unreadable, Pieces, TooMuch, TooMany, ToDraw, Undrawn, Late }

    private sealed record Box(double Left, double Right, double Bottom, double Top)
    {
        public double Width => Right - Left;
        public double Height => Top - Bottom;
        public double Area => Width * Height;

        /// <summary>How much of the width two have in common. Below zero, the distance between them.</summary>
        public double Across(Box other) => Math.Min(Right, other.Right) - Math.Max(Left, other.Left);

        /// <summary>The same for the height.</summary>
        public double Down(Box other) => Math.Min(Top, other.Top) - Math.Max(Bottom, other.Bottom);

        public double Gap(Box other) => Math.Max(0, Math.Max(-Across(other), -Down(other)));

        public double Overlap(Box other) => Math.Max(0, Across(other)) * Math.Max(0, Down(other));

        public bool Holds(Box other, double slack) => other.Left >= Left - slack && other.Right <= Right + slack
            && other.Bottom >= Bottom - slack && other.Top <= Top + slack;

        /// <summary>The part that is within the page, or null if nothing is.</summary>
        public Box? Within(Box page) => Across(page) < 0 || Down(page) < 0 ? null : new(Math.Max(Left, page.Left),
            Math.Min(Right, page.Right), Math.Max(Bottom, page.Bottom), Math.Min(Top, page.Top));

        public Box And(Box other) => new(Math.Min(Left, other.Left), Math.Max(Right, other.Right),
            Math.Min(Bottom, other.Bottom), Math.Max(Top, other.Top));

        public static Box Of(PdfRectangle r) => new(Math.Min(r.Left, r.Right), Math.Max(r.Left, r.Right),
            Math.Min(r.Bottom, r.Top), Math.Max(r.Bottom, r.Top));
    }

    /// <summary>A picture on a page: one image, or several that touch and make one.</summary>
    private sealed record Picture(Box Box, List<(IPdfImage Image, string Key)> Parts);

    /// <param name="After">The block it goes after, or null if it goes before all of them.</param>
    private sealed record Found(string Key, int Page, Block? After, Kind Kind, SourceImage? Image)
    {
        /// <summary>What is left to draw.</summary>
        public Request? Draw { get; init; }
    }

    /// <param name="Stored">The page is only this picture, so it is drawn to see that it is not blank, or because it
    /// cannot be taken as stored.</param>
    private sealed record Request(PagePart Part, int Width, string Description, bool Stored = false);

    /// <param name="drawing">Whether figures can be drawn.</param>
    private sealed class Pictured(string origin, bool drawing)
    {
        /// <summary>Finding figures takes time, which must not be so much that the text is lost.</summary>
        private static readonly TimeSpan FindingTime = TimeSpan.FromSeconds(25);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<Found> found = [];
        private readonly Dictionary<string, (Kind Kind, SourceImage? Image)?> seen = new(StringComparer.Ordinal);
        /// <summary>The pages with a drawing, by what the drawing looks like.</summary>
        private readonly List<(int Page, string Look)> drawings = [];
        /// <summary>The images taken as stored while reading, and those shown in the end.</summary>
        private readonly DocumentImages kept = new(), shown = new();
        private int scans;
        /// <summary>The pages with something drawn on them where figures were not looked for, for lack of time.
        /// </summary>
        private int unsearched;

        /// <param name="clipped">Gives the page with its shapes cut to what is seen of them, if that can be had.</param>
        /// <param name="start">How many blocks there were before this page.</param>
        /// <param name="text">Whether the page has text.</param>
        public void Page(Page page, Func<Page?> clipped, List<Block> blocks, int start, Words words, bool text,
            CancellationToken stop)
        {
            // When that time is over, within a page or between two, the rest is read as without anything to draw with.
            var late = drawing && clock.Elapsed >= FindingTime;
            if (drawing && !late)
            {
                var scanned = scans;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                try
                {
                    var seen = clipped() ?? page;
                    var left = FindingTime - clock.Elapsed;
                    limit.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
                    limit.Token.ThrowIfCancellationRequested();
                    Figured(seen, blocks, start, words, text, limit.Token);
                    return;
                }
                // The pictures of the page are then taken as they are stored.
                catch (Exception e) when (e is not OperationCanceledException || !stop.IsCancellationRequested)
                {
                    late = e is OperationCanceledException;
                    found.RemoveAll(f => f.Page == page.Number);
                    scans = scanned;
                }
            }
            if (late && HasPaths(page)) unsearched++;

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

            var covered = false;
            foreach (var picture in pictures.OrderByDescending(p => p.Box.Top).ThenBy(p => p.Box.Left))
            {
                stop.ThrowIfCancellationRequested();
                var box = picture.Box;
                if (box.Width < MinDrawn || box.Height < MinDrawn) continue;
                // Text over a picture of the whole page: a scanned page, whose text is what counts.
                if (text && box.Area >= PageCover * page.Width * page.Height)
                {
                    covered = true;
                    continue;
                }
                var captioned = Captioned(box, blocks, page.Number);
                if (Stored(picture, page.Number, captioned) is not var (key, kind, image)) continue;
                found.Add(new Found(key, page.Number, Place(box, blocks, page.Number, start), kind, image));
            }
            if (covered) scans++;
        }

        private static bool HasPaths(Page page)
        {
            try
            {
                return page.Paths.Count > 0;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return false;
            }
        }

        /// <summary>Whether a paragraph that names a figure stands by the box.</summary>
        private static bool Captioned(Box box, List<Block> blocks, int page) => blocks.Any(b =>
            b.Page == page && b.Box is { } text && text.Across(box) > 0 && text.Gap(box) <= 40
            && FigureCaption().IsMatch(b.Text.ToString()));

        /// <summary>A picture as it is stored, or null if it is too small to say anything.</summary>
        private (string Key, Kind Kind, SourceImage? Image)? Stored(Picture picture, int page, bool captioned)
        {
            var key = string.Join(' ', picture.Parts.Select(p => p.Key));
            var known = captioned ? key + " captioned" : key;
            if (!seen.TryGetValue(known, out var read))
                seen[known] = read = picture.Parts.Count > 1
                    ? (Kind.Pieces, null)
                    : Take(picture.Parts[0].Image, page, captioned);
            if (read is not var (kind, image)) return null;
            return (key, kind, image is null ? null : image with { Description = $"Image from page {page}" });
        }

        private void Figured(Page page, List<Block> blocks, int start, Words words, bool text, CancellationToken stop)
        {
            List<Picture> pictures;
            try
            {
                pictures = Together(page, stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // They are on the page all the same, so they are drawn with what is drawn around them.
                pictures = [];
            }

            var sheet = new Box(0, page.Width, 0, page.Height);
            bool Covers(Picture p) => (p.Box.Within(sheet)?.Area ?? 0) >= PageCover * sheet.Area;
            // Also a scan in many tiles that are not joined.
            var tiles = pictures.Count >= 8 && pictures.Sum(p => p.Box.Within(sheet)?.Area ?? 0) >= PageCover * sheet.Area;
            var covering = tiles || pictures.Any(Covers);
            // Text over a picture of the whole page: a scanned page, whose text is what counts.
            if (covering && text)
            {
                scans++;
                if (tiles) pictures = [];
                else pictures.RemoveAll(Covers);
            }
            else if (covering)
            {
                // A scan without text. Only a blank one is left out.
                foreach (var picture in pictures)
                {
                    stop.ThrowIfCancellationRequested();
                    if (Stored(picture, page.Number, false) is not var (key, kind, image)) continue;
                    found.Add(new Found(key, page.Number, Place(picture.Box, blocks, page.Number, start), kind, image)
                    {
                        Draw = Ask(page, picture.Box.Within(sheet) ?? sheet, $"Image from page {page.Number}", true),
                    });
                }
                return;
            }

            foreach (var figure in Figures(page, words.Level, words.Turned, pictures, stop))
            {
                var after = Place(figure.Box, blocks, page.Number, start, true);
                var description = figure.Caption.Length > 0 ? figure.Caption : $"Image from page {page.Number}";
                if (figure.Alone is { Parts: [var (image, _)] } alone && AsOnPage(page, image))
                {
                    var stored = Stored(alone, page.Number, figure.Caption.Length > 0);
                    // Too small to say anything, unless a caption says that it does.
                    if (stored is null && figure.Caption.Length == 0) continue;
                    if (stored is var (key, _, taken) && taken is not null)
                    {
                        found.Add(new Found(key, page.Number, after, Kind.Image,
                            taken with { Description = Described(taken, description) }));
                        continue;
                    }
                }
                found.Add(new Found(figure.Look, page.Number, after, Kind.ToDraw, null)
                {
                    Draw = Ask(page, figure.Box, description),
                });
            }
        }

        private string Described(SourceImage image, string description) =>
            ImageFilter.Take(image.Bytes, description, origin, true)?.Description ?? image.Description;

        /// <summary>Whether the stored bytes show the picture as the page does.</summary>
        private static bool AsOnPage(Page page, IPdfImage image)
        {
            var corners = image.BoundingBox;
            return page.Rotation.Value == 0 && image.MaskImage is null && !image.IsImageMask && !Inverted(image)
                && corners.TopLeft.Y > corners.BottomLeft.Y && corners.BottomRight.X > corners.BottomLeft.X
                && Math.Abs(corners.TopLeft.X - corners.BottomLeft.X) < 1
                && image.ColorSpaceDetails?.NumberOfColorComponents is 1 or 3;
        }

        private static bool Inverted(IPdfImage image) =>
            image.Decode is { Count: >= 2 } decode && decode[0] > decode[1];

        /// <summary>The part of a page to draw, sharp enough to read small numbers: 200 points to the inch.</summary>
        private static Request Ask(Page page, Box box, string description, bool stored = false)
        {
            var scale = Math.Min(Dpi / 72.0, MaxPixelSide / Math.Max(1, Math.Max(box.Width, box.Height)));
            var part = new PagePart(box.Left / page.Width, (page.Height - box.Top) / page.Height,
                box.Width / page.Width, box.Height / page.Height);
            return new Request(part, Math.Max(1, (int)Math.Round(box.Width * scale)), description, stored);
        }

        /// <summary>Draws the figures that have been found, for as long as the time allows. The pages are disposed
        /// of, also when a drawing does not come back.</summary>
        /// <param name="read">How many pages were read.</param>
        public void Draw(IPdfPages pages, TimeSpan time, int read, CancellationToken cancel)
        {
            // What is on most pages is not shown, so it need not be drawn.
            var repeated = OnMostPages(read);
            var wanted = found.Index().Where(f => f.Item.Draw is not null && !repeated.Contains(f.Item.Key)).ToList();
            var results = new (bool Done, byte[]? Png)[wanted.Count];
            var all = found.ToList();

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stop.CancelAfter(time);
            var token = stop.Token;
            var drawn = Task.Run(() =>
            {
                using (pages)
                {
                    // In the order of the document, those taken as stored and those drawn counted together.
                    var taken = new HashSet<string>(StringComparer.Ordinal);
                    var i = 0;
                    foreach (var (at, item) in all.Index())
                    {
                        if (token.IsCancellationRequested) break;
                        if (repeated.Contains(item.Key)) continue;
                        if (item.Draw is not { } request)
                        {
                            if (item.Image is not null) taken.Add(item.Image.File);
                            continue;
                        }
                        var next = i++;
                        // More than can be kept need not be drawn.
                        if (!request.Stored && taken.Count >= DocumentImages.MaxImages) continue;
                        var png = Png(pages, item.Page, request, token);
                        if (token.IsCancellationRequested) break;
                        lock (results) results[next] = (true, png);
                        if (request.Stored && item.Image is not null && png is not { Length: 0 }) taken.Add(item.Image.File);
                        else if (png is { Length: > 0 }) taken.Add($"drawn {at}");
                    }
                }
            }, CancellationToken.None);
            try
            {
                drawn.Wait(token);
            }
            // The time is over, or it is cancelled. A drawing that is stuck is left behind.
            catch (OperationCanceledException) { }
            catch (AggregateException) { }
            cancel.ThrowIfCancellationRequested();
            var late = token.IsCancellationRequested;

            lock (results)
                foreach (var (i, (at, item)) in wanted.Index())
                {
                    var (done, png) = results[i];
                    var request = item.Draw!;
                    if (request.Stored)
                    {
                        // Blank, or drawn in place of what could not be taken as stored.
                        if (!done || png is null) continue;
                        if (png.Length == 0) found[at] = item with { Kind = Kind.ToDraw, Image = null };
                        else if (item.Image is null) found[at] = WithDrawing(item, png, request);
                    }
                    else if (!done) found[at] = item with { Kind = late ? Kind.Late : Kind.TooMany };
                    else if (png is null) found[at] = item with { Kind = Kind.Undrawn };
                    else if (png.Length > 0) found[at] = WithDrawing(item, png, request);
                }
        }

        private static byte[]? Png(IPdfPages pages, int page, Request request, CancellationToken stop)
        {
            try
            {
                var png = pages.Png(page, request.Part, request.Width, stop);
                // A very busy figure is drawn again with fewer pixels.
                return png?.Length > PackFile.MaxImageBytes
                    ? pages.Png(page, request.Part, request.Width / 2, stop)
                    : png;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return null;
            }
        }

        private Found WithDrawing(Found item, byte[] png, Request request)
        {
            // It has been judged to be a figure, so its size does not decide.
            if (png.Length > PackFile.MaxImageBytes || ImageFilter.Ending(png) is null)
                return item with { Kind = Kind.Undrawn };
            var image = new SourceImage($"images/{PackFile.Hash(png).ToLowerInvariant()}.png", png, ImageFilter.NoDescription, origin);
            return item with { Kind = Kind.Image, Image = image with { Description = ImageFilter.Described(request.Description) } };
        }

        private HashSet<string> OnMostPages(int pages) => found.GroupBy(f => f.Key)
            .Where(g => Repeated(g.Select(f => f.Page), pages)).Select(g => g.Key).ToHashSet();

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
        private (Kind, SourceImage?)? Take(IPdfImage image, int page, bool captioned)
        {
            try
            {
                if (Math.Min(image.WidthInSamples, image.HeightInSamples) < 100) return null;
                if (TooLarge(image) || image.MaskImage is { } mask && TooLarge(mask)) return (Kind.TooMuch, null);

                var raw = image.RawMemory.Span;
                byte[]? data = null;
                // A JPEG with four colours, for print, is shown wrongly or not at all.
                if (raw.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
                {
                    // Nor is one that the page inverts, as it is stored.
                    if (image.ColorSpaceDetails?.NumberOfColorComponents != 4 && !Inverted(image)) data = raw.ToArray();
                }
                else if (image.TryGetPng(out var png)) data = png;
                if (data is null) return (Kind.Unreadable, null);
                if (data.Length > PackFile.MaxImageBytes) return (Kind.TooMuch, null);

                // "Image from page N" says nothing of what it shows, so it has no part in how large it must be.
                if (ImageFilter.Take(data, "", origin, captioned) is not { } taken)
                    return ImageFilter.Size(data) is null ? (Kind.Unreadable, null) : null;
                return kept.Keep(taken with { Description = $"Image from page {page}" }) is { } own
                    ? (Kind.Image, own)
                    : (kept.Room > 0 ? Kind.TooMuch : Kind.TooMany, null);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return (Kind.Unreadable, null);
            }

            static bool TooLarge(IPdfImage image) => (long)image.WidthInSamples * image.HeightInSamples > MaxPixels;
        }

        /// <summary>The block a picture goes after: the last one above it, in the reading order. If the text around it
        /// does not say where, it goes after the page.</summary>
        /// <param name="figure">Whether the box is a figure, whose own words stand in it.</param>
        private static Block? Place(Box box, List<Block> blocks, int page, int start, bool figure = false)
        {
            var end = blocks.Count > 0 ? blocks[^1] : null;
            int? above = null, below = null;
            // The block before the page's own may go on onto it.
            for (var i = Math.Max(0, start - 1); i < blocks.Count; i++)
            {
                if (blocks[i].Page != page || blocks[i].Box is not { } text) continue;
                if (text.Right <= box.Left || text.Left >= box.Right) continue;
                if (figure)
                {
                    if (text.Overlap(box) > 0.5 * text.Area) continue;
                    if (text.Bottom + text.Top > box.Bottom + box.Top) above = i;
                    else below ??= i;
                }
                else if (text.Bottom >= box.Top - 2 && below is null) above = i;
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
            var repeated = OnMostPages(pages);
            // The limit for one file goes to what comes first in the document.
            var listed = found.Where(f => !repeated.Contains(f.Key)).Select(f =>
            {
                if (f.Image is not { } image) return f;
                if (shown.Keep(image) is { } own) return f with { Image = own with { Description = image.Description } };
                return f with { Kind = shown.Room > 0 ? Kind.TooMuch : Kind.TooMany, Image = null };
            }).ToList();
            var after = listed.Where(f => f.Image is not null).ToLookup(f => f.After, f => DocumentImages.Block(f.Image!));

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
            DocumentImages.Tell(notes, Of(Kind.TooMany),
                $"picture is not included: at most {DocumentImages.MaxImages} from one file.",
                $"pictures are not included: at most {DocumentImages.MaxImages} from one file.");
            DocumentImages.Tell(notes, unsearched, "page was not looked through for figures: it took too long.",
                "pages were not looked through for figures: it took too long.");
            if (drawn > 0)
                notes.Add($"About {drawn} {(drawn == 1 ? "page has" : "pages have")} graphs or drawings made of lines, " +
                    "which are not included.");
            var undrawn = listed.Count(f => f.Kind == Kind.Undrawn);
            var late = listed.Count(f => f.Kind == Kind.Late);
            DocumentImages.Tell(notes, undrawn, "figure could not be drawn and is not included.",
                "figures could not be drawn and are not included.");
            DocumentImages.Tell(notes, late, "figure is not included: drawing took too long.",
                "figures are not included: drawing took too long.");
            if (drawn + undrawn + late > 0 || Of(Kind.Unreadable) > 0 || Of(Kind.Pieces) > 0)
                notes.Add(DocumentImages.Suggestion);

            var parts = after[null].Concat(blocks.SelectMany(block =>
                after[block].Prepend(DocumentRead.NotHeading(block.Text.ToString()).Replace("\u00AD", ""))));
            return string.Join("\n\n", parts);

            int Of(Kind kind) => listed.Where(f => f.Kind == kind).Select(f => f.Key).Distinct().Count();
        }

        public IReadOnlyList<SourceImage> Images => shown.All;

        private static bool Repeated(IEnumerable<int> on, int pages) => pages >= 4 && on.Distinct().Count() * 2 > pages;

        /// <summary>What a page's graph looks like, or null if it seems to have none. Tables, rules, underlines and
        /// boxes are straight across or down, and signs and ornaments are small, so a graph is told by many slanting
        /// or curved strokes over a large enough area, or by bars of different heights on one line.</summary>
        private static string? Drawing(Page page)
        {
            var strokes = 0;
            Box? area = null;
            var bars = new List<Box>();
            var dots = new List<Box>();
            foreach (var path in page.Paths)
            {
                if (path.IsClipping || !path.IsFilled && !path.IsStroked) continue;
                foreach (var part in path)
                {
                    if (part.GetBoundingRectangle() is not { } bounds) continue;
                    var box = Box.Of(bounds);
                    // The side of a cell of a table, drawn as a thin shape with slanted ends.
                    if (!path.IsStroked && Math.Min(box.Width, box.Height) < 2) continue;
                    if (box.Width < 15 && box.Height < 15)
                    {
                        if (part.Commands.Any(c => c is PdfSubpath.CubicBezierCurve or PdfSubpath.QuadraticBezierCurve))
                            dots.Add(box);
                        continue;
                    }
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

            // The points of a scatter graph are spread both ways, which the bullets of a list are not.
            if (dots.Select(d => Math.Round(d.Left)).Distinct().Count() >= 8
                && dots.Select(d => Math.Round(d.Bottom)).Distinct().Count() >= 8
                && dots.Aggregate((a, b) => a.And(b)) is { Width: >= 100, Height: >= 50 } spread)
                return $"dots {dots.Count} {Math.Round(spread.Left)} {Math.Round(spread.Bottom)} {Math.Round(spread.Width)} {Math.Round(spread.Height)}";

            foreach (var line in bars.GroupBy(b => Math.Round(b.Bottom)))
                if (line.Select(b => Math.Round(b.Left)).Distinct().Count() >= 4
                    && line.Select(b => Math.Round(b.Height / 3)).Distinct().Count() >= 3)
                    return "bars " + string.Join(' ', line.Select(b => $"{Math.Round(b.Left)}:{Math.Round(b.Height)}"));
            return null;
        }
    }
}
