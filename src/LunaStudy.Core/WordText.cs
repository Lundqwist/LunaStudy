using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;

namespace LunaStudy.Core;

/// <summary>The text of a Word file (.docx) as Markdown: headings, paragraphs, lists, tables, footnotes, endnotes,
/// text boxes, headers and footers, with the pictures and what charts and SmartArt say. Text deleted with "track
/// changes" is left out. Nothing outside the file is read: links and other external parts are never followed.</summary>
public static partial class WordText
{
    private const string Damaged = "It is damaged or is not a Word file.";
    private const int MaxUnpackedBytes = 100 * 1024 * 1024;
    /// <summary>Far deeper than any real document, and shallow enough to go through by recursion.</summary>
    private const int MaxDepth = 256;

    /// <param name="name">The file name.</param>
    public static SourceResult Read(string name, byte[] data) =>
        DocumentRead.Run(name, Damaged, stop => Extract(name, data, stop));

    private static SourceResult Extract(string name, byte[] data, CancellationToken stop)
    {
        // An old Word file and a protected new one are both of this older kind of file, not zips.
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))
            return new SourceResult(name, null,
                data.AsSpan().IndexOf(Encoding.Unicode.GetBytes("EncryptedPackage")) >= 0
                    ? "It is protected by a password."
                    : "It is in the old Word format: save it as .docx first.");

        if (Check(data, stop) is { } problem) return new SourceResult(name, null, problem);

        using var document = WordprocessingDocument.Open(new MemoryStream(data), false);
        var main = document.MainDocumentPart;
        if (main?.Document?.Body is not { } body) return new SourceResult(name, null, Damaged);

        var pictures = new WordPictures(name);
        var reader = new Reader(main, pictures, stop);
        reader.Blocks(body);
        reader.Rest();
        var notes = new List<string>();
        pictures.Tell(notes);
        return SourceResult.Of(Path.GetFileNameWithoutExtension(name), name, reader.Text.ToString(),
            notes.Count > 0 ? string.Join(" ", notes) : null, images: pictures.Images);
    }

    /// <summary>Unpacks everything once without keeping it, before the library keeps it in memory, and goes through
    /// the XML, which would end the app if it were nested too deeply.</summary>
    private static string? Check(byte[] data, CancellationToken stop)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var buffer = new byte[81920];
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            var content = new MemoryStream();
            var xml = entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
            using (var stream = entry.Open())
                for (int read; (read = stream.Read(buffer)) > 0;)
                {
                    if ((total += read) > MaxUnpackedBytes) return "It is too large to read.";
                    if (xml) content.Write(buffer, 0, read);
                }
            if (!xml) continue;

            content.Position = 0;
            using var reader = XmlReader.Create(content, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
                if (reader.Depth > MaxDepth) return Damaged;
        }
        return null;
    }

    [GeneratedRegex(@"^\s*(Figure|Fig\.|Figur|Bild|Diagram)\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex TypedCaption();

    [GeneratedRegex(@"^[-+−]?\d+([.,]\d+)?$")]
    private static partial Regex RaisedNumber();

    /// <summary>Goes through the elements by name, so that those from newer versions of Word are read too.</summary>
    private sealed class Reader(MainDocumentPart main, WordPictures pictures, CancellationToken stop)
    {
        public StringBuilder Text { get; } = new();

        private readonly Dictionary<string, OpenXmlElement> styles = ById(main.StyleDefinitionsPart?.Styles, "style", "styleId");
        private readonly Dictionary<string, OpenXmlElement> footnotes = Notes(main.FootnotesPart?.Footnotes, "footnote");
        private readonly Dictionary<string, OpenXmlElement> endnotes = Notes(main.EndnotesPart?.Endnotes, "endnote");
        private readonly Dictionary<string, OpenXmlElement> numbers = ById(main.NumberingDefinitionsPart?.Numbering, "num", "numId");
        private readonly Dictionary<string, OpenXmlElement> lists =
            ById(main.NumberingDefinitionsPart?.Numbering, "abstractNum", "abstractNumId");
        /// <summary>Where each numbered list has got to, by level.</summary>
        private readonly Dictionary<string, int?[]> counts = [];
        /// <summary>The lists begun. One may start its numbers again, though it shares them with an earlier one.</summary>
        private readonly HashSet<string> begun = [];
        private bool inList;
        /// <summary>The part being read, which its references are looked up in.</summary>
        private OpenXmlPart part = main;
        /// <summary>In page headers and footers, whose pictures are decoration.</summary>
        private bool margin;

        /// <summary>The paragraphs and tables under an element.</summary>
        public void Blocks(OpenXmlElement parent)
        {
            foreach (var child in Content(parent))
            {
                stop.ThrowIfCancellationRequested();
                if (child.LocalName == "p") Paragraph(child);
                else if (child.LocalName == "tbl") Table(child);
                else Blocks(child);
            }
        }

        /// <summary>Headers, footers, and notes that nothing points to.</summary>
        public void Rest()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var roots = main.HeaderParts.Select(p => (Part: (OpenXmlPart)p, Root: (OpenXmlElement?)p.Header))
                .Concat(main.FooterParts.Select(p => (Part: (OpenXmlPart)p, Root: (OpenXmlElement?)p.Footer)));
            margin = true;
            foreach (var (from, root) in roots)
            {
                // Often the same on the first page and the others.
                if (root is null || !seen.Add(root.InnerText + string.Concat(root.Descendants()
                        .Where(d => d.LocalName == "docPr").SelectMany(d => d.GetAttributes())
                        .Where(a => a.LocalName is "descr" or "title").Select(a => a.Value)))) continue;
                part = from;
                Blocks(root);
            }
            (part, margin) = (main, false);
            foreach (var note in footnotes.Keys.ToList()) Note(footnotes, note, "Footnote");
            foreach (var note in endnotes.Keys.ToList()) Note(endnotes, note, "Endnote");
        }

        private void Paragraph(OpenXmlElement paragraph)
        {
            var line = new Line();
            Inline(paragraph, line);
            var text = line.Text.ToString().Trim();
            if (text.Length > 0)
            {
                if (HeadingLevel(paragraph) is { } level)
                    Add($"{new string('#', Math.Min(level + 1, 6))} {OneLine(text)}");
                else if (Marker(paragraph) is { } marker)
                    Add(marker + OneLine(text), list: true);
                else Add(DocumentRead.NotHeading(text));
            }
            var caption = line.Drawings.Count > 0 ? CaptionOf(paragraph) : null;
            After(line, caption is not null, FigureCaption(caption));
        }

        /// <summary>What a paragraph or table holds beside its own text, and follows it.</summary>
        private void After(Line line, bool captioned = false, string description = "")
        {
            foreach (var drawing in line.Drawings)
                foreach (var block in pictures.Blocks(drawing, part, !margin, captioned, description))
                    Add(block);
            foreach (var box in line.Boxes) Blocks(box);
            foreach (var id in line.Footnotes) Note(footnotes, id, "Footnote");
            foreach (var id in line.Endnotes) Note(endnotes, id, "Endnote");
        }

        /// <summary>A footnote or endnote, after the text that points to it. Each is written once.</summary>
        private void Note(Dictionary<string, OpenXmlElement> notes, string id, string kind)
        {
            if (!notes.Remove(id, out var note)) return;
            var before = part;
            part = (OpenXmlPart?)(kind == "Footnote" ? main.FootnotesPart : main.EndnotesPart) ?? main;
            var line = new Line();
            var paragraphs = Paragraphs(note, line);
            if (paragraphs.Length > 0) Add($"{kind}: {paragraphs}");
            After(line);
            part = before;
        }

        private void Table(OpenXmlElement table)
        {
            var line = new Line();
            var rows = new List<List<string>>();
            foreach (var row in Rows(table, "tr"))
                rows.Add(Rows(row, "tc").Select(cell => Paragraphs(cell, line).Replace('|', '/')).ToList());
            rows.RemoveAll(cells => cells.All(c => c.Length == 0));
            if (rows.Count > 0)
            {
                var lines = rows.Select(cells => $"| {string.Join(" | ", cells)} |").ToList();
                // The first row is taken as the header, which each of the others is then asked about under.
                if (rows.Count > 1 && rows[0].Count > 1) lines.Insert(1, "|" + string.Concat(rows[0].Select(_ => "---|")));
                Add(string.Join('\n', lines));
            }
            After(line);
        }

        /// <summary>The rows of a table or cells of a row, also those inside content controls and the like.</summary>
        private static IEnumerable<OpenXmlElement> Rows(OpenXmlElement parent, string name) =>
            Content(parent).SelectMany(c => c.LocalName == name ? [c] : Rows(c, name));

        /// <summary>All paragraphs under an element on one line, also those of a table inside it.</summary>
        private string Paragraphs(OpenXmlElement parent, Line found)
        {
            var parts = new List<string>();
            Walk(parent);
            return string.Join(' ', parts);

            void Walk(OpenXmlElement element)
            {
                foreach (var child in Content(element))
                {
                    if (child.LocalName != "p")
                    {
                        Walk(child);
                        continue;
                    }
                    var line = new Line();
                    Inline(child, line);
                    if (OneLine(line.Text.ToString()) is { Length: > 0 } text)
                    {
                        // On one line only the number says something, not the "-" of a list.
                        var number = Marker(child)?.Trim() ?? "";
                        if (number.StartsWith('-')) number = number[1..].Trim();
                        parts.Add(number.Length > 0 ? $"{number} {text}" : text);
                    }
                    foreach (var box in line.Boxes) Walk(box);
                    found.Footnotes.AddRange(line.Footnotes);
                    found.Endnotes.AddRange(line.Endnotes);
                    found.Drawings.AddRange(line.Drawings);
                }
            }
        }

        private static void Inline(OpenXmlElement parent, Line line)
        {
            foreach (var child in Content(parent))
            {
                switch (child.LocalName)
                {
                    case "t": line.Text.Append(WordSymbols.Plain(child.InnerText, FontOf(parent))); break;
                    case "sym": line.Text.Append(WordSymbols.Named(Value(child, "char"), Value(child, "font"))); break;
                    case "oMath": line.Text.Append(WordMath.Text(child, line.Text)); break;
                    // 10 with a raised 6 is not 106.
                    case "r" when IsRaisedNumber(child) && line.Text.Length > 0
                            && (char.IsLetterOrDigit(line.Text[^1]) || line.Text[^1] == ')'):
                        line.Text.Append('^');
                        Inline(child, line);
                        break;
                    // Deleted or moved away with "track changes", or the settings of a paragraph or run.
                    case "del" or "moveFrom" or "pPr" or "rPr" or "delText" or "instrText": break;
                    case "tab" or "ptab": line.Text.Append(' '); break;
                    case "br" or "cr": line.Text.Append('\n'); break;
                    case "noBreakHyphen": line.Text.Append('-'); break;
                    case "txbxContent": line.Boxes.Add(child); break;
                    case "drawing" or "pict" or "object":
                        line.Drawings.Add(child);
                        Inline(child, line);
                        break;
                    case "footnoteReference": if (Value(child, "id") is { } foot) line.Footnotes.Add(foot); break;
                    case "endnoteReference": if (Value(child, "id") is { } end) line.Endnotes.Add(end); break;
                    default: Inline(child, line); break;
                }
            }
        }

        private static string? FontOf(OpenXmlElement run) =>
            Child(Child(run, "rPr"), "rFonts") is { } fonts ? Value(fonts, "ascii") ?? Value(fonts, "hAnsi") : null;

        private static bool IsRaisedNumber(OpenXmlElement run) =>
            Child(Child(run, "rPr"), "vertAlign") is { } align && Value(align, "val") == "superscript"
            && RaisedNumber().IsMatch(string.Concat(run.ChildElements.Where(c => c.LocalName is "t" or "noBreakHyphen")
                .Select(c => c.LocalName == "t" ? c.InnerText : "-")).Trim());

        /// <summary>The children that are part of the document: of two ways to say the same thing for different
        /// versions of Word, only one, and no deleted row or moved text.</summary>
        private static IEnumerable<OpenXmlElement> Content(OpenXmlElement parent)
        {
            foreach (var child in parent.ChildElements)
            {
                if (child.LocalName == "AlternateContent")
                {
                    // A picture or chart has no text of its own.
                    var choice = child.ChildElements.FirstOrDefault(c => c.LocalName == "Choice"
                            && (c.InnerText.Length > 0 || WordPictures.Shows(c)))
                        ?? child.ChildElements.FirstOrDefault(c => c.LocalName == "Fallback")
                        ?? child.ChildElements.FirstOrDefault();
                    if (choice is not null) yield return choice;
                }
                else if (child.LocalName is not ("del" or "moveFrom")
                    && !(child.LocalName == "tr" && Child(Child(child, "trPr"), "del") is not null))
                    yield return child;
            }
        }

        /// <summary>The paragraph that names the pictures of this one: itself, or the one under or above it, or null.
        /// </summary>
        private OpenXmlElement? CaptionOf(OpenXmlElement paragraph)
        {
            if (IsCaption(paragraph)) return paragraph;
            var (above, below) = (paragraph.PreviousSibling(), paragraph.NextSibling());
            if (!IsCaption(below)) return IsCaption(above) ? above : null;
            // With captions above the pictures, the one below belongs to the next picture.
            return IsCaption(above) && HasDrawing(below!.NextSibling()) && !HasDrawing(above!.PreviousSibling())
                ? above
                : below;

            static bool HasDrawing(OpenXmlElement? element) =>
                element is not null && element.Descendants().Any(d => d.LocalName is "drawing" or "pict" or "object");
        }

        /// <summary>The text of a caption that names a figure, or nothing: a table's says nothing of a picture.
        /// </summary>
        private static string FigureCaption(OpenXmlElement? caption)
        {
            var text = caption is null ? "" : Written(caption);
            return TypedCaption().IsMatch(text) ? text : "";
        }

        /// <summary>The text of a paragraph on one line, as it is seen, so without the codes that a number can be made
        /// with.</summary>
        private static string Written(OpenXmlElement paragraph)
        {
            var line = new Line();
            Inline(paragraph, line);
            return OneLine(line.Text.ToString());
        }

        /// <summary>Whether this is the paragraph that names a picture or table, by its style or by how it starts.
        /// </summary>
        private bool IsCaption(OpenXmlElement? paragraph) =>
            paragraph?.LocalName == "p"
            && (TypedCaption().IsMatch(Written(paragraph))
                || Child(Child(paragraph, "pPr"), "pStyle") is { } style && Value(style, "val") is { } id
                && styles.TryGetValue(id, out var found) && Child(found, "name") is { } name
                && string.Equals(Value(name, "val"), "caption", StringComparison.OrdinalIgnoreCase));

        /// <summary>0 for the top level, or null for body text. Taken from the outline level, since the names of
        /// styles differ between languages.</summary>
        private int? HeadingLevel(OpenXmlElement paragraph) =>
            int.TryParse(Property(paragraph, "outlineLvl") is { } level ? Value(level, "val") : null, out var n) && n is >= 0 and < 9
                ? n
                : null;

        /// <summary>A setting of the paragraph, or of its style or the style that one is based on.</summary>
        private OpenXmlElement? Property(OpenXmlElement paragraph, string name)
        {
            var properties = Child(paragraph, "pPr");
            if (Child(properties, name) is { } own) return own;
            var id = Child(properties, "pStyle") is { } style ? Value(style, "val") : null;
            // A limit, since a made-up file can have styles based on each other in a circle.
            for (var i = 0; i < 20 && id is not null && styles.TryGetValue(id, out var found); i++)
            {
                if (Child(Child(found, "pPr"), name) is { } inherited) return inherited;
                id = Child(found, "basedOn") is { } parent ? Value(parent, "val") : null;
            }
            return null;
        }

        /// <summary>What a list item starts with, indented by its level, or null if it is not in a list. The numbers
        /// are not in the text of the file, so they are counted here.</summary>
        private string? Marker(OpenXmlElement paragraph)
        {
            var numbering = Property(paragraph, "numPr");
            var id = Child(numbering, "numId") is { } num ? Value(num, "val") : null;
            if (id is null or "0") return null;
            var level = int.TryParse(Child(numbering, "ilvl") is { } l ? Value(l, "val") : null, out var n) ? Math.Clamp(n, 0, 8) : 0;
            var indent = new string(' ', 2 * level);

            var shared = numbers.TryGetValue(id, out var list) && Child(list, "abstractNumId") is { } a ? Value(a, "val") : null;
            var changed = list?.ChildElements.Where(c => c.LocalName == "lvlOverride").ToList() ?? [];
            var definition = Child(changed.FirstOrDefault(c => Value(c, "ilvl") == level.ToString()), "lvl")
                ?? (shared is not null && lists.TryGetValue(shared, out var found)
                    ? found.ChildElements.FirstOrDefault(c => c.LocalName == "lvl" && Value(c, "ilvl") == level.ToString())
                    : null);
            var format = Child(definition, "numFmt") is { } f ? Value(f, "val") : null;
            if (format is null or "bullet" or "none") return indent + "- ";

            shared ??= "";
            if (!counts.TryGetValue(shared, out var count)) counts[shared] = count = new int?[9];
            if (begun.Add(id))
                foreach (var change in changed)
                    if (Child(change, "startOverride") is { } again && int.TryParse(Value(again, "val"), out var restart)
                        && int.TryParse(Value(change, "ilvl"), out var at) && at is >= 0 and < 9)
                        count[at] = restart - 1;
            var first = Child(definition, "start") is { } s && int.TryParse(Value(s, "val"), out var start) ? start : 1;
            var number = count[level] + 1 ?? first;
            count[level] = number;
            Array.Clear(count, level + 1, 8 - level);
            return indent + format switch
            {
                "lowerLetter" => $"- {Letter(number, 'a')}) ",
                "upperLetter" => $"- {Letter(number, 'A')}) ",
                "lowerRoman" => $"- {Roman(number).ToLowerInvariant()}) ",
                "upperRoman" => $"- {Roman(number)}) ",
                _ => $"{number}. ",
            };
        }

        private static string Letter(int number, char first) =>
            number is >= 1 and <= 26 ? ((char)(first + number - 1)).ToString() : number.ToString();

        private static string Roman(int number)
        {
            if (number is < 1 or > 3999) return number.ToString();
            var result = new StringBuilder();
            foreach (var (value, letters) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"),
                         (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
                for (; number >= value; number -= value) result.Append(letters);
            return result.ToString();
        }

        /// <summary>Adds a paragraph. The items of a list have no blank line between them.</summary>
        private void Add(string text, bool list = false)
        {
            if (Text.Length > 0) Text.Append(list && inList ? "\n" : "\n\n");
            Text.Append(text);
            inList = list;
        }

        private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        private static OpenXmlElement? Child(OpenXmlElement? parent, string name) =>
            parent?.ChildElements.FirstOrDefault(c => c.LocalName == name);

        private static string? Value(OpenXmlElement element, string name) =>
            element.GetAttributes().FirstOrDefault(a => a.LocalName == name).Value;

        private static Dictionary<string, OpenXmlElement> ById(OpenXmlElement? root, string name, string attribute)
        {
            var found = new Dictionary<string, OpenXmlElement>(StringComparer.Ordinal);
            foreach (var element in root?.ChildElements.Where(c => c.LocalName == name) ?? [])
                if (Value(element, attribute) is { } id) found.TryAdd(id, element);
            return found;
        }

        /// <summary>Without the lines that Word draws between the text and the notes.</summary>
        private static Dictionary<string, OpenXmlElement> Notes(OpenXmlElement? root, string name)
        {
            var notes = ById(root, name, "id");
            foreach (var (id, note) in notes)
                if (Value(note, "type") is { } type && type != "normal") notes.Remove(id);
            return notes;
        }

        private sealed class Line
        {
            public StringBuilder Text { get; } = new();
            public List<OpenXmlElement> Boxes { get; } = [];
            public List<string> Footnotes { get; } = [];
            public List<string> Endnotes { get; } = [];
            public List<OpenXmlElement> Drawings { get; } = [];
        }
    }
}
