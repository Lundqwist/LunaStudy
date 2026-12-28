using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;

namespace LunaStudy.Core;

/// <summary>What a drawing in a Word file shows: its pictures, its alternative text, and the text and numbers of
/// charts and SmartArt, which are not drawn. Only parts inside the file are read.</summary>
internal sealed partial class WordPictures(string origin)
{
    /// <summary>Far more than a readable chart has.</summary>
    private const int MaxSeries = 100, MaxPoints = 2000;

    private readonly DocumentImages kept = new();
    /// <summary>Each picture part is read once, however often it is shown.</summary>
    private readonly Dictionary<Uri, (byte[]? Data, Missing Missing)> read = [];
    private int charts, smartArt, linked, old, unreadable, tooMuch;

    private enum Missing { Old, TooMuch }

    public IReadOnlyList<SourceImage> Images => kept.All;

    public void Tell(List<string> notes)
    {
        DocumentImages.Tell(notes, charts, "chart is not drawn: only its text and numbers are included.",
            "charts are not drawn: only their text and numbers are included.");
        DocumentImages.Tell(notes, smartArt, "SmartArt figure is not drawn: only its text is included.",
            "SmartArt figures are not drawn: only their text is included.");
        DocumentImages.Tell(notes, old, "old EMF or WMF picture is not included.",
            "old EMF or WMF pictures are not included.");
        DocumentImages.Tell(notes, linked, "linked picture is not included: it is not inside the file.",
            "linked pictures are not included: they are not inside the file.");
        DocumentImages.Tell(notes, unreadable, "picture could not be read and is not included.",
            "pictures could not be read and are not included.");
        DocumentImages.Tell(notes, tooMuch, "picture is not included: too large, or too many.",
            "pictures are not included: too large, or too many.");
        if (charts + smartArt + old + unreadable > 0) notes.Add(DocumentImages.Suggestion);
    }

    /// <summary>The blocks of text that a "drawing", "pict" or "object" element gives, in order.</summary>
    /// <param name="part">The part the element is in, which its references are looked up in.</param>
    /// <param name="shown">False in page headers and footers, whose pictures are decoration.</param>
    /// <param name="captioned">Whether a caption goes with it.</param>
    /// <param name="caption">The caption, which describes a picture that has no description of its own.</param>
    public IEnumerable<string> Blocks(OpenXmlElement drawing, OpenXmlPart part, bool shown, bool captioned,
        string caption = "")
    {
        var blocks = new List<string>();
        var elements = Inside(drawing).ToList();
        var properties = elements.FirstOrDefault(e => e.LocalName == "docPr");
        var alt = properties is null ? "" : Alternative(properties);
        var pictures = elements.Where(e => e.LocalName is "blip" or "imagedata").ToList();
        var graphics = elements.Where(e => e.LocalName is "chart" or "relIds").ToList();
        var decoration = !shown
            || properties is not null && (Value(properties, "hidden") is "1" or "true"
                || properties.Descendants().Any(d => d.LocalName == "decorative" && Value(d, "val") is "1" or "true"));
        var names = elements.Where(e => e.LocalName is "docPr" or "cNvPr").Select(e => Value(e, "name"))
            .Concat(pictures.Select(p => Value(p, "title"))).ToList();

        // What is said of a whole group, or of a drawing with no picture of its own.
        if (alt.Length > 0 && graphics.Count == 0 && pictures.Count != 1) blocks.Add($"[Image: {alt}]");

        foreach (var picture in pictures)
        {
            var own = OwnText(picture);
            if (pictures.Count == 1 && alt.Length > 0) own = alt;
            SourceImage? image = null;
            if (!decoration && !ImageFilter.IsDecoration(names))
                image = Take(picture, part, own.Length > 0 ? own : caption, captioned);
            if (image is null)
            {
                if (own.Length > 0) blocks.Add($"[Image: {own}]");
                continue;
            }
            blocks.Add(DocumentImages.Block(image));
            // A long description is cut in the line of the image.
            if (own.Length > image.Description.Length) blocks.Add($"[Image: {own}]");
        }

        foreach (var graphic in graphics)
        {
            var chart = graphic.LocalName == "chart";
            var text = Graphic(graphic, part, chart ? "id" : "dm");
            if (chart) charts++;
            else smartArt++;
            var head = chart ? "Chart" : "SmartArt";
            if (alt.Length > 0) blocks.Add($"{head} description: {alt}");
            blocks.AddRange(text);
        }
        return blocks;
    }

    /// <summary>Whether a drawing holds something that this reads.</summary>
    public static bool Shows(OpenXmlElement element) =>
        element.Descendants().Any(d => d.LocalName is "blip" or "imagedata" or "chart" or "relIds");

    /// <summary>The elements of a drawing, without the text boxes, which are read as text.</summary>
    private static IEnumerable<OpenXmlElement> Inside(OpenXmlElement parent)
    {
        foreach (var child in parent.ChildElements)
        {
            if (child.LocalName == "txbxContent") continue;
            if (child.LocalName == "AlternateContent")
            {
                var choice = child.ChildElements.FirstOrDefault(c => c.LocalName == "Choice" && Shows(c))
                    ?? child.ChildElements.FirstOrDefault(c => c.LocalName == "Fallback");
                if (choice is null) continue;
                foreach (var inner in Inside(choice)) yield return inner;
                continue;
            }
            yield return child;
            foreach (var inner in Inside(child)) yield return inner;
        }
    }

    /// <summary>An address or a file name, which programs put in by themselves and which describes nothing.</summary>
    [GeneratedRegex(@"^((https?|ftp|file)://\S+|www\.\S+|([a-z]:[\\/]|\\\\).*\.\w{2,4}|[^\s]+\.(png|jpe?g|gif|bmp|tiff?|svg|webp|emf|wmf))$",
        RegexOptions.IgnoreCase)]
    private static partial Regex AddressOrFile();

    /// <summary>The description, or else the title.</summary>
    private static string Alternative(OpenXmlElement properties) =>
        Said(Value(properties, "descr")) is { Length: > 0 } description ? description : Said(Value(properties, "title"));

    private static string Said(string? text) =>
        OneLine(text ?? "") is var line && !AddressOrFile().IsMatch(line) ? line : "";

    /// <summary>What is said of one picture among several, or of one in the old way of drawing.</summary>
    private static string OwnText(OpenXmlElement picture)
    {
        if (picture.LocalName == "imagedata")
            return Said(picture.Parent is { } shape ? Value(shape, "alt") : null);
        var frame = picture.Ancestors().FirstOrDefault(a => a.LocalName == "pic");
        var properties = frame?.Descendants().FirstOrDefault(d => d.LocalName == "cNvPr");
        return properties is null ? "" : Alternative(properties);
    }

    private SourceImage? Take(OpenXmlElement picture, OpenXmlPart part, string description, bool captioned)
    {
        var id = Reference(picture, picture.LocalName == "blip" ? "embed" : "id");
        if (id is null)
        {
            if (Reference(picture, "link") is not null || Reference(picture, "href") is not null) linked++;
            return null;
        }
        try
        {
            if (!part.TryGetPartById(id, out var found) || found is null)
            {
                linked++;
                return null;
            }
            if (!read.TryGetValue(found.Uri, out var file)) read[found.Uri] = file = Read(found);
            if (file.Data is not { } data)
            {
                Count(file.Missing);
                return null;
            }
            if (ImageFilter.Take(data, description, origin, captioned) is not { } image)
            {
                // Left out as too small to say anything, unless it is no picture that can be shown.
                var ending = ImageFilter.Ending(data);
                if (ending is null || ending != ".svg" && ImageFilter.Size(data) is null) unreadable++;
                return null;
            }
            if (kept.Keep(image) is { } own) return own;
            tooMuch++;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            unreadable++;
        }
        return null;
    }

    /// <summary>The bytes of a picture part, or why there are none.</summary>
    private static (byte[]? Data, Missing Missing) Read(OpenXmlPart part)
    {
        var kind = part.ContentType + Path.GetExtension(part.Uri.OriginalString);
        if (new[] { "emf", "wmf", "emz", "wmz" }.Any(k => kind.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return (null, Missing.Old);

        var memory = new MemoryStream();
        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        var buffer = new byte[81920];
        for (int got; (got = stream.Read(buffer)) > 0;)
        {
            if (memory.Length + got > PackFile.MaxImageBytes) return (null, Missing.TooMuch);
            memory.Write(buffer, 0, got);
        }
        return (memory.ToArray(), default);
    }

    private void Count(Missing missing)
    {
        if (missing == Missing.Old) old++;
        else tooMuch++;
    }

    /// <summary>The text of a chart or SmartArt figure, or nothing if it cannot be read.</summary>
    private static List<string> Graphic(OpenXmlElement reference, OpenXmlPart part, string attribute)
    {
        try
        {
            if (Reference(reference, attribute) is not { } id || !part.TryGetPartById(id, out var found)
                // Only what has been checked for how deeply it is nested.
                || found is null || !found.Uri.OriginalString.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return [];
            return found switch
            {
                ChartPart { ChartSpace: { } space } => Chart(space),
                ExtendedChartPart { ChartSpace: { } space } => Loose("Chart", space),
                DiagramDataPart { DataModelRoot: { } data } => SmartArt(data),
                _ => [],
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return [];
        }
    }

    private static List<string> SmartArt(OpenXmlElement data)
    {
        var items = data.Descendants().Where(d => d.LocalName == "pt"
                // The others are how it is laid out, and the lines between.
                && Value(d, "type") is null or "node" or "asst")
            .Select(Words).Where(t => t.Length > 0).ToList();
        return items.Count == 0 ? [] : ["SmartArt:\n" + string.Join('\n', items.Select(i => $"- {i}"))];
    }

    private sealed record Series(string Name, Dictionary<int, string> Categories, Dictionary<int, string> Values);

    private static List<string> Chart(OpenXmlElement space)
    {
        var chart = Child(space, "chart");
        if (chart is null) return [];
        var title = Child(chart, "title") is { } t ? Words(t) : "";
        var axes = chart.Descendants()
            .Where(d => d.LocalName is "catAx" or "valAx" or "dateAx" or "serAx")
            .Select(a => (Kind: a.LocalName, Title: Child(a, "title") is { } own ? Words(own) : ""))
            .Where(a => a.Title.Length > 0).ToList();
        var series = chart.Descendants().Where(d => d.LocalName == "ser").Take(MaxSeries)
            .Select(s => new Series(
                Child(s, "tx") is { } name ? string.Join(' ', Points(name).OrderBy(p => p.Key).Select(p => p.Value)) : "",
                Points(Child(s, "cat") ?? Child(s, "xVal")),
                Points(Child(s, "val") ?? Child(s, "yVal"))))
            .ToList();

        var blocks = new List<string> { title.Length > 0 ? $"Chart: {title}" : "Chart" };
        if (axes.Count > 0) blocks.Add($"Axis titles: {string.Join("; ", axes.Select(a => a.Title))}");
        if (series.Count == 0) return blocks;

        var across = axes.FirstOrDefault(a => a.Kind is "catAx" or "dateAx").Title ?? "Category";
        // Series that share their categories make one table, others one each.
        var shared = series.All(s => Same(s.Categories, series[0].Categories));
        foreach (var group in shared ? [series] : series.Select(s => new List<Series> { s }))
        {
            var rows = group.SelectMany(s => s.Values.Keys.Concat(s.Categories.Keys)).Distinct().Order().Take(MaxPoints).ToList();
            var lines = new List<string>
            {
                Line([across, .. group.Select(s => s.Name.Length > 0 ? s.Name : "Value")]),
                "|" + string.Concat(Enumerable.Repeat("---|", group.Count + 1)),
            };
            lines.AddRange(rows.Select(row => Line(
                [group[0].Categories.GetValueOrDefault(row) ?? $"{row + 1}", .. group.Select(s => s.Values.GetValueOrDefault(row) ?? "")])));
            blocks.Add(string.Join('\n', lines));
        }
        return blocks;

        static bool Same(Dictionary<int, string> a, Dictionary<int, string> b) =>
            a.Count == b.Count && a.All(p => b.GetValueOrDefault(p.Key) == p.Value);

        static string Line(IEnumerable<string> cells) => $"| {string.Join(" | ", cells.Select(c => c.Replace('|', '/')))} |";
    }

    /// <summary>The cached values of a name, the categories or the values of a series, by their place.</summary>
    private static Dictionary<int, string> Points(OpenXmlElement? parent)
    {
        var points = new Dictionary<int, string>();
        if (parent is null) return points;
        // Categories in several levels: the first level is the innermost one.
        var holder = parent.Descendants().FirstOrDefault(d => d.LocalName == "lvl") ?? parent;
        var dates = parent.Descendants().Any(d => d.LocalName == "formatCode" && d.InnerText.Contains("yy"));
        foreach (var point in holder.Descendants().Where(d => d.LocalName == "pt"))
        {
            if (points.Count >= MaxPoints) break;
            if (int.TryParse(Value(point, "idx"), out var at) && at >= 0 && Child(point, "v") is { } value)
                points.TryAdd(at, Number(value.InnerText, dates));
        }
        // A name can be written as it is, without a cache.
        if (points.Count == 0 && Child(parent, "v") is { } plain) points.Add(0, OneLine(plain.InnerText));
        return points;
    }

    /// <summary>A number without the noise of how it is stored, and a date as one.</summary>
    private static string Number(string text, bool date)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return OneLine(text);
        return date && number is > 0 and < 2_000_000
            ? DateTime.FromOADate(number).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : number.ToString("G10", CultureInfo.InvariantCulture);
    }

    /// <summary>All the words and values, for the newer kinds of charts.</summary>
    private static List<string> Loose(string head, OpenXmlElement root)
    {
        var words = root.Descendants().Where(d => !d.HasChildren && d.LocalName is "t" or "v" or "pt")
            .Select(d => OneLine(d.InnerText)).Where(t => t.Length > 0).Take(MaxPoints).ToList();
        return words.Count == 0 ? [] : [$"{head}: {string.Join("; ", words)}"];
    }

    /// <summary>The written text under an element, its paragraphs apart.</summary>
    private static string Words(OpenXmlElement element) =>
        OneLine(string.Join(' ', element.Descendants().Where(d => d.LocalName == "p")
            .Select(p => string.Concat(p.Descendants().Where(d => d.LocalName == "t").Select(d => d.InnerText))))
            is { } rich && !string.IsNullOrWhiteSpace(rich)
            ? rich
            : string.Join(' ', element.Descendants().Where(d => d.LocalName == "v").Select(d => d.InnerText)));

    private static string OneLine(string text) => ResearchBuilder.OneLine(text);

    private static OpenXmlElement? Child(OpenXmlElement parent, string name) =>
        parent.ChildElements.FirstOrDefault(c => c.LocalName == name);

    private static string? Value(OpenXmlElement element, string name) =>
        element.GetAttributes().FirstOrDefault(a => a.LocalName == name).Value;

    /// <summary>The id of another part, which "id" alone may not be.</summary>
    private static string? Reference(OpenXmlElement element, string name) =>
        element.GetAttributes()
            .FirstOrDefault(a => a.LocalName == name && a.NamespaceUri.Contains("relationships", StringComparison.Ordinal)).Value;
}
