using AngleSharp.Dom;

namespace LunaStudy.Core;

/// <summary>An image on an HTML page, before it has been fetched or looked at.</summary>
/// <param name="Addresses">Where it may be, the best first, as written on the page.</param>
/// <param name="Drawing">The bytes of an SVG that is drawn in the page.</param>
/// <param name="Description">What the page says it shows, or empty.</param>
/// <param name="Captioned">Whether it is in a figure with a caption.</param>
internal sealed record HtmlImage(
    IElement Element, IReadOnlyList<string> Addresses, byte[]? Drawing, string Description, bool Captioned)
{
    /// <summary>The image of an "img" or "svg" element, or null if the markup says that it is decoration.</summary>
    public static HtmlImage? Of(IElement element, Dictionary<string, Dictionary<string, string>> rules)
    {
        var drawn = element.LocalName == "svg";
        var picture = element.ParentElement is { LocalName: "picture" } parent ? parent : null;
        var addresses = drawn ? [] : AddressesOf(element, picture);
        if (!drawn && addresses.Count == 0) return null;
        var names = new[] { element, picture }.OfType<IElement>()
            .SelectMany(e => new[] { e.GetAttribute("class"), e.Id })
            .Concat(addresses.Select(FileName));
        if (ImageFilter.IsDecoration(names, element.GetAttribute("role"))) return null;

        var description = DescriptionOf(element);
        var captioned = !string.IsNullOrWhiteSpace(element.Closest("figure")?.QuerySelector("figcaption")?.TextContent);
        var drawing = drawn ? SvgCleaner.FromPage(element, rules) : null;
        // A page can draw hundreds of small signs, which must not take the places of its images.
        return drawing is not null && ImageFilter.Take(drawing, description, "", captioned) is null ? null
            : new HtmlImage(element, addresses, drawing, description, captioned);
    }

    /// <summary>What the page says an image shows, or empty.</summary>
    public static string DescriptionOf(IElement element) =>
        (element.LocalName == "svg"
            ? element.Children.FirstOrDefault(c => c.LocalName == "title")?.TextContent ?? element.GetAttribute("aria-label")
            : element.GetAttribute("alt") is { } alt && !string.IsNullOrWhiteSpace(alt) ? alt : element.GetAttribute("title"))
        ?.Trim() ?? "";

    /// <summary>The words in a drawing: its labels, title and description, and the text of what is put into it
    /// from HTML, which the cleaned drawing loses.</summary>
    public static IEnumerable<string> WordsIn(IElement svg)
    {
        var stack = new Stack<IElement>([svg]);
        while (stack.TryPop(out var element))
        {
            if (element.LocalName is "text" or "title" or "desc" or "foreignObject")
            {
                if (TextOf(element) is { Length: > 0 } words) yield return words;
            }
            else if (element.LocalName is not ("style" or "script"))
                foreach (var child in element.Children.Reverse()) stack.Push(child);
        }
    }

    private static string TextOf(IElement label)
    {
        var text = new System.Text.StringBuilder();
        var stack = new Stack<INode>([label]);
        while (stack.TryPop(out var node))
        {
            if (node is IText part) text.Append(part.Data);
            else if (node is IElement element && element.LocalName is not ("style" or "script"))
            {
                // A new line or a new box, unlike a part of a word such as the 2 in H2O.
                if (label.LocalName == "foreignObject" || element.HasAttribute("x") || element.HasAttribute("dy"))
                    text.Append(' ');
                foreach (var child in element.ChildNodes.Reverse()) stack.Push(child);
            }
        }
        return ResearchBuilder.OneLine(text.ToString());
    }

    /// <summary>The name of the file an address ends in, or null if it has none.</summary>
    public static string? FileName(string address)
    {
        if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        var path = address.Split('?', '#')[0].Replace('\\', '/').TrimEnd('/');
        var name = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        return name.Length > 0 ? name : null;
    }

    /// <summary>The largest of the sizes offered, then what is loaded late, then what is there from the start. What
    /// is inside the page is left out if there is another address: it then only holds the place.</summary>
    private static List<string> AddressesOf(IElement image, IElement? picture)
    {
        var sources = picture?.Children.Where(c => c.LocalName == "source" && c.GetAttribute("type")?.Trim().ToLowerInvariant()
            is null or "" or "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/svg+xml") ?? [];
        var offered = sources.Append(image)
            .SelectMany(e => Offered(e.GetAttribute("data-srcset")).Concat(Offered(e.GetAttribute("srcset"))))
            .ToList();
        // Widths and densities cannot be compared, and a width says more.
        var best = offered.OrderByDescending(o => o.Width).ThenByDescending(o => o.Size).Select(o => o.Address).Take(1);
        var all = best.Concat(new[] { "data-src", "data-lazy-src", "data-original", "src" }
                .Select(a => image.GetAttribute(a)).OfType<string>())
            .Select(a => a.Trim()).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var elsewhere = all.Where(a => !a.StartsWith("data:", StringComparison.OrdinalIgnoreCase)).ToList();
        return elsewhere.Count > 0 ? elsewhere : all;
    }

    /// <summary>The addresses of a "srcset": each ends at a space, since an address may have commas in it.</summary>
    private static IEnumerable<(string Address, bool Width, double Size)> Offered(string? set)
    {
        var at = 0;
        while (set is not null && at < set.Length)
        {
            while (at < set.Length && (char.IsWhiteSpace(set[at]) || set[at] == ',')) at++;
            var start = at;
            while (at < set.Length && !char.IsWhiteSpace(set[at])) at++;
            var address = set[start..at];
            var size = "";
            if (address.EndsWith(',')) address = address.TrimEnd(',');
            else
            {
                var comma = set.IndexOf(',', at);
                var end = comma < 0 ? set.Length : comma;
                size = set[at..end].Trim();
                at = end;
            }
            if (address.Length == 0) continue;
            var width = size.EndsWith('w');
            yield return (address, width, double.TryParse(size.TrimEnd('w', 'x'),
                System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 1);
        }
    }
}

/// <summary>The images that are kept of a page. Those with the same content are one, with the first one's address.
/// </summary>
internal sealed class KeptImages
{
    private readonly Dictionary<string, SourceImage> files = new(StringComparer.Ordinal);
    private readonly Dictionary<IElement, SourceImage> elements = [];
    private readonly List<SourceImage> all = [];

    public IReadOnlyList<SourceImage> All => all;

    /// <returns>Whether the image is one that is kept.</returns>
    public bool Add(HtmlImage found, byte[] data, string origin)
    {
        if (ImageFilter.Take(data, found.Description, origin, found.Captioned) is not { } image) return false;
        if (files.TryAdd(image.File, image)) all.Add(image);
        elements[found.Element] = image with { Origin = files[image.File].Origin };
        return true;
    }

    public SourceImage? Of(IElement element) => elements.GetValueOrDefault(element);

    /// <summary>The bytes of a "data:" address, or null.</summary>
    public static byte[]? FromData(string address)
    {
        var comma = address.IndexOf(',');
        // Base64 takes a third more room than the bytes.
        if (comma < 0 || address.Length - comma > PackFile.MaxImageBytes * 2) return null;
        var payload = address[(comma + 1)..];
        try
        {
            return address[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(Uri.UnescapeDataString(payload))
                : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
