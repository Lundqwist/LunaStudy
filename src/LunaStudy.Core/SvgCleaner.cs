using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using AngleSharp.Dom;

namespace LunaStudy.Core;

/// <summary>
/// Copies an SVG with only the elements and attributes that are listed here, so that nothing in it can run or
/// load anything from outside. Styles are turned into the attributes they stand for. It is read as a stream, so
/// that a strange file cannot use much memory or end the app.
/// </summary>
internal static partial class SvgCleaner
{
    private const string Namespace = "http://www.w3.org/2000/svg";
    private const int MaxDepth = 100;
    private const int MaxElements = 100_000;
    /// <summary>More copies than any real drawing makes with "use".</summary>
    private const int MaxUses = 2000;
    private const int MaxCharacters = 20_000_000;
    /// <summary>More style sheet than any real page has is not read.</summary>
    private const int MaxStyleSheet = 1_000_000;

    private static readonly HashSet<string> Drawn =
        ["path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "use"];

    private static readonly HashSet<string> Elements =
    [
        .. Drawn, "svg", "g", "a", "defs", "symbol", "title", "desc", "tspan", "linearGradient", "radialGradient",
        "stop", "clipPath", "mask", "marker", "pattern",
    ];

    /// <summary>What may be said as an attribute and in a style.</summary>
    private static readonly HashSet<string> Presentation =
    [
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-dasharray",
        "stroke-dashoffset", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "opacity", "color",
        "stop-color", "stop-opacity", "font-family", "font-size", "font-weight", "font-style", "text-anchor",
        "dominant-baseline", "alignment-baseline", "baseline-shift", "letter-spacing", "visibility", "display",
        "clip-path", "clip-rule", "mask", "marker-start", "marker-mid", "marker-end", "paint-order", "vector-effect",
    ];

    private static readonly HashSet<string> Attributes =
    [
        .. Presentation, "id", "viewBox", "width", "height", "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx",
        "ry", "fx", "fy", "d", "points", "transform", "gradientTransform", "patternTransform", "gradientUnits",
        "patternUnits", "patternContentUnits", "clipPathUnits", "maskUnits", "markerUnits", "markerWidth",
        "markerHeight", "refX", "refY", "orient", "offset", "preserveAspectRatio", "dx", "dy", "rotate", "textLength",
        "lengthAdjust", "version",
    ];

    /// <summary>A function in a value. Only those that cannot load anything may be there.</summary>
    [GeneratedRegex(@"(?<name>[-\w]*)\s*\(")]
    private static partial Regex Function();

    [GeneratedRegex(@"url\(\s*(['""]?)#[\w.\-:]+\1\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex LocalUrl();

    [GeneratedRegex(@"^#[\w.\-:]+$")]
    private static partial Regex LocalLink();

    [GeneratedRegex(@"/\*.*?(\*/|$)", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>A selector of one element name, one class, or both.</summary>
    [GeneratedRegex(@"^([a-zA-Z]+)?(\.[-\w]+)?$")]
    private static partial Regex Selector();

    public static XmlReader Open(byte[] data) => XmlReader.Create(new MemoryStream(data), new XmlReaderSettings
    {
        // A document type is passed over, and an entity it would have made is then an error.
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaxCharacters,
    });

    public static bool IsSvg(byte[] data)
    {
        // Spares the XML reader all that starts in another way. UTF-16 starts with its mark.
        ReadOnlySpan<byte> start = data;
        if (start.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) start = start[3..];
        start = start.TrimStart(" \t\r\n"u8);
        if (start.Length == 0 || start[0] is not ((byte)'<' or 0xFF or 0xFE)) return false;
        try
        {
            using var reader = Open(data);
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "svg";
        }
        catch (Exception e) when (e is XmlException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The cleaned SVG, or null if it is damaged, too strange, or draws nothing.</summary>
    public static byte[]? Clean(byte[] data)
    {
        try
        {
            return Survey(data) is var (styles, copying) ? Copy(data, styles, copying) : null;
        }
        catch (Exception e) when (e is XmlException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The style rules of the page's own "style" elements that are read. No other sheet is fetched.
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>> RulesOf(IDocument page)
    {
        var css = new StringBuilder();
        foreach (var style in page.QuerySelectorAll("style"))
            if (style.GetAttribute("media")?.Trim().ToLowerInvariant() is null or "" or "all" or "screen"
                && css.Length + style.TextContent.Length <= MaxStyleSheet)
                css.Append(style.TextContent).Append('\n');
        return Rules(css.ToString());
    }

    /// <summary>An SVG drawn in an HTML page, as a file of its own to be cleaned.</summary>
    /// <param name="rules">The page's style rules, which are written out as attributes. The drawing's own styles
    /// still go before them.</param>
    public static byte[] FromPage(IElement svg, Dictionary<string, Dictionary<string, string>> rules)
    {
        var file = new MemoryStream();
        using (var writer = XmlWriter.Create(file, Writing()))
        {
            // A null stands for the end of an element.
            var stack = new Stack<INode?>([svg]);
            while (stack.TryPop(out var node))
            {
                if (node is null) writer.WriteEndElement();
                else if (node is IText text) writer.WriteString(Writable(text.Data));
                else if (node is IElement element && IsName(element.LocalName))
                {
                    writer.WriteStartElement(element.LocalName, Namespace);
                    var said = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var attribute in element.Attributes)
                        if (IsName(attribute.LocalName) && attribute.LocalName != "xmlns")
                            said.TryAdd(attribute.LocalName, attribute.Value);
                    var styled = new Dictionary<string, string>(StringComparer.Ordinal);
                    Apply(rules, element.LocalName, element.GetAttribute("class"), styled);
                    foreach (var (name, value) in styled)
                        // A drawing that the page hides until later is still to be seen.
                        if (element != svg || name is not ("display" or "visibility")) said[name] = value;
                    foreach (var (name, value) in said)
                        writer.WriteAttributeString(name, Writable(value));
                    stack.Push(null);
                    foreach (var child in element.ChildNodes.Reverse()) stack.Push(child);
                }
            }
        }
        return file.ToArray();

        static bool IsName(string name) => name.Length > 0 && XmlConvert.IsStartNCNameChar(name[0])
            && name.All(XmlConvert.IsNCNameChar);
    }

    /// <summary>Without what XML cannot hold. A character outside the basic plane is two that belong together.
    /// </summary>
    private static string Writable(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
            if (XmlConvert.IsXmlChar(text[i])) result.Append(text[i]);
            else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                result.Append(text[i]).Append(text[++i]);
        return result.ToString();
    }

    private static XmlWriterSettings Writing() => new() { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true };

    /// <summary>The style rules, and the ids of the elements that hold a "use". A "use" of one of those is left
    /// out, or copies of copies could be without end.</summary>
    private static (Dictionary<string, Dictionary<string, string>> Styles, HashSet<string> Copying)? Survey(byte[] data)
    {
        var copying = new HashSet<string>(StringComparer.Ordinal);
        var ids = new string?[MaxDepth + 1];
        var css = new StringBuilder();
        var count = 0;
        var draws = false;
        using var reader = Open(data);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "svg") return null;
        var inStyle = -1;
        do
        {
            if (reader.Depth > MaxDepth) return null;
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (++count > MaxElements) return null;
                draws |= Drawn.Contains(reader.LocalName);
                ids[reader.Depth] = reader.GetAttribute("id");
                if (reader.LocalName == "style" && !reader.IsEmptyElement) inStyle = reader.Depth;
                if (reader.LocalName == "use")
                    for (var depth = 0; depth <= reader.Depth; depth++)
                        if (ids[depth] is { } id) copying.Add(id);
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == inStyle) inStyle = -1;
            else if (inStyle >= 0 && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA) css.Append(reader.Value);
        } while (reader.Read());
        if (!draws) return null;

        return (Rules(css.ToString()), copying);
    }

    /// <summary>The rules with a selector that is read, by selector.</summary>
    private static Dictionary<string, Dictionary<string, string>> Rules(string css)
    {
        var styles = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var rule in WithoutAtRules(Comment().Replace(css, " ")).Split('}'))
        {
            if (rule.Split('{') is not [var selectors, var body]) continue;
            var said = Declarations(body).ToList();
            foreach (var selector in selectors.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Selector().IsMatch(selector)) continue;
                if (!styles.TryGetValue(selector, out var to)) styles[selector] = to = new(StringComparer.Ordinal);
                foreach (var (name, value) in said) to[name] = value;
            }
        }
        return styles;
    }

    /// <summary>Without "@media" and the like: their rules hold only at times, such as on a dark screen.</summary>
    private static string WithoutAtRules(string css)
    {
        if (!css.Contains('@')) return css;
        var kept = new StringBuilder();
        for (var i = 0; i < css.Length; i++)
        {
            if (css[i] != '@')
            {
                kept.Append(css[i]);
                continue;
            }
            // To the ";" that ends it, or past the braces it opens.
            var depth = 0;
            for (; i < css.Length; i++)
                if (css[i] == '{') depth++;
                else if (css[i] == '}' && --depth <= 0 || css[i] == ';' && depth == 0) break;
        }
        return kept.ToString();
    }

    private static void Apply(
        Dictionary<string, Dictionary<string, string>> styles, string element, string? classes,
        Dictionary<string, string> to)
    {
        if (styles.Count == 0) return;
        var names = classes?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        foreach (var selector in names.Select(n => "." + n).Prepend(element).Concat(names.Select(n => $"{element}.{n}")))
            if (styles.TryGetValue(selector, out var said))
                foreach (var (name, value) in said) to[name] = value;
    }

    private static byte[]? Copy(
        byte[] data, Dictionary<string, Dictionary<string, string>> styles, HashSet<string> copying)
    {
        var file = new MemoryStream();
        var uses = 0;
        using (var reader = Open(data))
        using (var writer = XmlWriter.Create(file, Writing()))
        {
            reader.MoveToContent();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var name = reader.LocalName;
                    // Only to another part of this file: a "use" copies it, and a gradient takes over its colours.
                    var link = name is "use" or "linearGradient" or "radialGradient"
                        ? reader.GetAttribute("href") ?? reader.GetAttribute("href", "http://www.w3.org/1999/xlink")
                        : null;
                    if (link is not null && !LocalLink().IsMatch(link)) link = null;
                    if (!Elements.Contains(name) || reader.NamespaceURI is not ("" or Namespace)
                        || name == "use" && (link is null || copying.Contains(link[1..]) || ++uses > MaxUses))
                    {
                        // With all that is inside it.
                        reader.Skip();
                        continue;
                    }
                    var empty = reader.IsEmptyElement;
                    // A link is only a group here.
                    writer.WriteStartElement(name == "a" ? "g" : name, Namespace);
                    foreach (var (attribute, value) in AttributesOf(reader, name, styles))
                        writer.WriteAttributeString(attribute, value);
                    if (link is not null) writer.WriteAttributeString("href", link);
                    if (empty) writer.WriteEndElement();
                }
                else if (reader.NodeType == XmlNodeType.EndElement) writer.WriteEndElement();
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace
                    or XmlNodeType.SignificantWhitespace && reader.Depth > 0)
                    writer.WriteString(reader.Value);
                reader.Read();
            }
        }
        return file.ToArray();
    }

    /// <summary>The attributes that may stay, with what the styles say in place of them.</summary>
    private static Dictionary<string, string> AttributesOf(
        XmlReader reader, string element, Dictionary<string, Dictionary<string, string>> styles)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string? classes = null;
        string? style = null;
        while (reader.MoveToNextAttribute())
        {
            if (reader.NamespaceURI.Length > 0) continue;
            if (reader.LocalName == "class") classes = reader.Value;
            else if (reader.LocalName == "style") style = reader.Value;
            else if (Attributes.Contains(reader.LocalName) && Safe(reader.Value)) result[reader.LocalName] = reader.Value;
        }
        reader.MoveToElement();

        Apply(styles, element, classes, result);
        if (style is not null)
            foreach (var (name, value) in Declarations(style)) result[name] = value;
        return result;
    }

    private static IEnumerable<(string Name, string Value)> Declarations(string style) =>
        from declaration in style.Split(';')
        let colon = declaration.IndexOf(':')
        where colon > 0
        let name = declaration[..colon].Trim().ToLowerInvariant()
        let value = declaration[(colon + 1)..].Replace("!important", "").Trim()
        where Presentation.Contains(name) && value.Length > 0 && Safe(value)
        select (name, value);

    private static bool Safe(string value)
    {
        // A backslash could spell out "url" in a way that is not seen here.
        if (value.Contains('\\') || value.Contains('@') || value.Contains("/*")) return false;
        if (!value.Contains('(')) return true;
        var rest = LocalUrl().Replace(value, " ");
        return Function().Matches(rest).All(f => f.Groups["name"].Value is
            "rgb" or "rgba" or "hsl" or "hsla" or "matrix" or "translate" or "scale" or "rotate" or "skewX" or "skewY");
    }
}
