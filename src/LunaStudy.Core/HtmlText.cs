using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace LunaStudy.Core;

/// <summary>
/// The readable text of an HTML page, as Markdown. Only what clearly is not content is left out: nothing is judged
/// by how important it looks. Nothing on the page is run or loaded.
/// </summary>
public static partial class HtmlText
{
    /// <summary>Deeper down than this, only the text is taken, so that a strange page cannot end the app.</summary>
    private const int MaxDepth = 200;
    /// <summary>No real table has a cell that covers more than this many rows or columns.</summary>
    private const int MaxSpan = 100;
    /// <summary>Cells that cover several rows or columns do so only this far out in a row.</summary>
    private const int MaxCovered = 1000;
    /// <summary>Stands for a line break until the text around it has been tidied.</summary>
    private const char Break = '\u0001';

    private const string Footnotes = "[class*=footnote i], [id*=footnote i], [role=doc-footnotes], [role=doc-endnotes]";

    private static readonly HashSet<string> NotContent =
    [
        "script", "style", "noscript", "template", "nav", "iframe", "input", "select", "textarea", "datalist",
    ];

    /// <summary>The classes of the menus that Wikipedia and other such wikis put inside the article: links for
    /// editing a section, the other languages, the boxes of links to other articles, and the categories.</summary>
    private static readonly HashSet<string> WikiMenus = ["mw-editsection", "mw-portlet-lang", "navbox", "catlinks", "printfooter"];

    private static readonly HashSet<string> NotContentRoles = ["navigation", "banner", "contentinfo", "search"];

    /// <summary>The words of a link that only goes back up the page it is on.</summary>
    [GeneratedRegex(
        @"^\W*(back to (the )?top|return to (the )?top|to (the )?top|till toppen|tillbaka (till toppen|upp))\W*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex ToTop();

    /// <summary>A few words and no sentence: what a button says, unlike a text about shares.</summary>
    [GeneratedRegex(@"^\s*[^.!?:]{0,40}\s*$")]
    private static partial Regex Label();

    /// <summary>All the text of a placeholder that stands there until the real content has been fetched.</summary>
    [GeneratedRegex(@"^\s*(loading|laddar|läser in)\s*(\.+|…)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Loading();

    private static readonly HashSet<string> Blocks =
    [
        "address", "article", "aside", "blockquote", "body", "caption", "center", "dd", "details", "dialog", "dir", "div",
        "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header",
        "hgroup", "hr", "legend", "li", "main", "menu", "ol", "p", "pre", "section", "summary", "table", "tbody", "td",
        "tfoot", "th", "thead", "tr", "ul",
    ];

    [GeneratedRegex(@"[\s\u00a0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\u00ad\u200b\ufeff\u0001]")]
    private static partial Regex Invisible();

    /// <summary>A number or power that would run into what it is raised above: 10^6 is not 106.</summary>
    [GeneratedRegex(@"^[-+−]?(\d+([.,]\d+)?|n)$")]
    private static partial Regex Power();

    public static (string Title, string Text) Read(string html) => new Reading(html).Read();

    /// <summary>A page that is read twice: first for the images it has, and then for its text with those that are
    /// kept.</summary>
    internal sealed class Reading
    {
        private readonly IDocument document;
        private readonly Page page;

        public Reading(string html)
        {
            document = new HtmlParser().ParseDocument(html);
            page = new Page(document);
        }

        /// <summary>What relative addresses on the page start from, if it says.</summary>
        public string? Base => document.QuerySelector("base[href]")?.GetAttribute("href");

        /// <summary>The images in the text that may carry information, in order.</summary>
        public IReadOnlyList<HtmlImage> Images()
        {
            var found = new List<HtmlImage>();
            var seen = new HashSet<IElement>();
            var rules = SvgCleaner.RulesOf(document);
            Read(element =>
            {
                if (seen.Add(element) && HtmlImage.Of(element, rules) is { } image) found.Add(image);
                return null;
            });
            // What is inside a kept drawing is not shown on its own, so it is not fetched either.
            var drawings = found.Where(i => i.Drawing is not null).Select(i => i.Element).ToHashSet();
            if (drawings.Count > 0)
                found.RemoveAll(i =>
                {
                    for (var e = i.Element.ParentElement; e is not null; e = e.ParentElement)
                        if (drawings.Contains(e)) return true;
                    return false;
                });
            return found;
        }

        /// <param name="images">Gives the image that is kept for an element, or null. Without one, the element's
        /// own words are in the text.</param>
        public (string Title, string Text) Read(Func<IElement, SourceImage?>? images = null)
        {
            page.Images = null;
            var title = Line(document.Title ?? "");
            if (title.Length == 0 && document.QuerySelector("h1") is { } first) title = page.Inline(first);
            if (document.Body is null) return (title, "");
            var root = Root(page, document);
            page.Images = images;
            return (title, page.Text(root));
        }
    }

    /// <summary>The only "main", otherwise the only "article", otherwise the whole body.</summary>
    private static IElement Root(Page page, IDocument document)
    {
        var body = document.Body!;
        var main = document.QuerySelectorAll("main").Where(e => !page.LeftOutAbove(e)).ToList();
        if (main.Count == 1) return main[0];
        var articles = document.QuerySelectorAll("article").Where(e => !page.LeftOutAbove(e)).ToList();
        // An article with less than half of the page's text is a box on the page and not the page.
        return articles.Count == 1 && page.Text(articles[0]).Length * 2 >= page.Text(body).Length ? articles[0] : body;
    }

    [GeneratedRegex(@"^\s*~+", RegexOptions.Multiline)]
    private static partial Regex Tildes();

    private static string Unescape(string text) => text.StartsWith("\\#", StringComparison.Ordinal) ? text[1..] : text;

    private static string Line(string text) => Spaces().Replace(Invisible().Replace(text, ""), " ").Trim();

    private sealed class Page
    {
        /// <summary>Gives the image that is kept for an element.</summary>
        public Func<IElement, SourceImage?>? Images { get; set; }
        /// <summary>Image lines that wait for the end of a paragraph, list, table or the like.</summary>
        private readonly List<string> pending = [];
        /// <summary>Above 0 inside what an image line cannot stand in.</summary>
        private int held;
        /// <summary>The source lines that wait for the end of a figure, so that its caption comes first.</summary>
        private List<string>? captioned;

        /// <summary>What a button or tab on the page opens. It is content even while it is closed.</summary>
        private readonly HashSet<string> opened;

        public Page(IDocument document) =>
            opened = [.. document.QuerySelectorAll("[aria-controls][aria-expanded], [aria-controls][role=tab]")
                .SelectMany(e => e.GetAttribute("aria-controls")!.Split(' ', StringSplitOptions.RemoveEmptyEntries))];

        public bool LeftOutAbove(IElement element)
        {
            for (IElement? e = element; e is not null && e.LocalName is not ("body" or "html"); e = e.ParentElement)
                if (LeftOut(e)) return true;
            return false;
        }

        private bool LeftOut(IElement element)
        {
            var name = element.LocalName;
            if (NotContent.Contains(name) || element.ClassList.Any(WikiMenus.Contains)) return true;
            if (element.GetAttribute("role") is { } role && NotContentRoles.Contains(role)) return true;
            if (IsClutter(element)) return true;
            // A tab or a closed section is there to be read, hidden or not.
            if ((element.HasAttribute("hidden") && element.GetAttribute("hidden") != "until-found"
                    || element.GetAttribute("aria-hidden") == "true")
                && element.GetAttribute("role") != "tabpanel"
                && !(element.Id is { Length: > 0 } id && opened.Contains(id)))
                return true;
            return name switch
            {
                // A footer in a quote says who said it, and one may hold the footnotes.
                "footer" => element.Closest("blockquote, figure, table") is null
                    && !element.Matches(Footnotes) && element.QuerySelector(Footnotes) is null,
                "header" => element.Closest("main, article, section, aside") is null,
                // Headings, table headers, tabs and folded questions are often buttons.
                "button" => element.GetAttribute("role") != "tab" && !element.HasAttribute("aria-expanded")
                    && element.Closest("h1, h2, h3, h4, h5, h6, th, td, dt, summary") is null,
                _ => false,
            };
        }

        /// <summary>Things the markup says are no part of the text: a wiki template's "view talk edit" links, the
        /// pop-up label of a share button, a sign that something is loading, and a link back to the top.</summary>
        private static bool IsClutter(IElement element) =>
            element.ClassList.Contains("navbar") && element.QuerySelector(".nv-view, .nv-talk, .nv-edit") is not null
            || element.HasAttribute("popover")
                && element.Id?.Split('-', '_').Contains("share", StringComparer.OrdinalIgnoreCase) == true
                && Label().IsMatch(element.TextContent)
            || element.ClassList.Any(c => c.Contains("loading", StringComparison.OrdinalIgnoreCase)
                    || c.Contains("spinner", StringComparison.OrdinalIgnoreCase))
                && Loading().IsMatch(element.TextContent)
            || element.LocalName == "a" && element.GetAttribute("href")?.StartsWith('#') == true
                && ToTop().IsMatch(element.TextContent);

        /// <summary>A word written downwards, one letter and a line break at a time, or null. Only a capital and
        /// small letters, so that a list of letters such as A, B and C stays as it is.</summary>
        private static string? Stacked(IElement element)
        {
            if (element.ChildElementCount < 2 || element.Children.Any(c => c.LocalName != "br")) return null;
            var word = new StringBuilder();
            var broken = true;
            foreach (var node in element.ChildNodes)
            {
                if (node is IElement) broken = true;
                else if (node is IText { Data: var data } && data.Trim() is { Length: > 0 } letter)
                {
                    if (!broken || letter.Length > 1
                        || !(word.Length == 0 ? char.IsUpper(letter[0]) : char.IsLower(letter[0])))
                        return null;
                    word.Append(letter);
                    broken = false;
                }
            }
            return word.Length > 2 ? word.ToString() : null;
        }

        /// <summary>The text of an element and all inside it, as Markdown blocks with a blank line between.</summary>
        public string Text(IElement root)
        {
            var blocks = new Writer();
            Children(root, blocks, 0);
            Release(blocks);
            return string.Join("\n\n", blocks.Done());
        }

        /// <summary>The text of an element on one line.</summary>
        public string Inline(IElement element) => Unescape(Line(Text(element)));

        private void Release(Writer to)
        {
            if (held > 0 || pending.Count == 0) return;
            foreach (var block in pending) to.Add(block);
            pending.Clear();
        }

        private void Place(IElement element, SourceImage image, Writer to)
        {
            var after = image.SourceLine;
            if (element.LocalName == "svg" && string.Join("; ", HtmlImage.WordsIn(element)) is { Length: > 0 } words)
                after += "\n" + SourceImage.WordsMark + words;
            var lines = image.Line;
            if (captioned is null) lines += "\n" + after;
            else captioned.Add(after);
            if (ImageFilter.TooLong(HtmlImage.DescriptionOf(element)) is { } full) lines += "\n\n" + full;
            // It does not cut a sentence in two.
            if (held == 0 && to.Inline.ToString().All(c => c == Break || char.IsWhiteSpace(c))) to.Add(lines);
            else pending.Add(lines);
        }

        private void Children(INode node, Writer to, int depth)
        {
            foreach (var child in node.ChildNodes) Add(child, to, depth + 1);
        }

        private List<string> BlocksOf(IElement element, int depth)
        {
            var writer = new Writer();
            Children(element, writer, depth);
            return writer.Done();
        }

        private void Add(INode node, Writer to, int depth)
        {
            if (node is IText text)
            {
                to.Inline.Append(text.Data.Replace(Break, ' ').ReplaceLineEndings(" "));
                return;
            }
            if (node is not IElement element || LeftOut(element)) return;
            if (depth > MaxDepth)
            {
                Flatten(element, to.Inline);
                return;
            }

            var name = element.LocalName;
            switch (name)
            {
                case "br":
                    to.Inline.Append(Break);
                    return;
                case "img" or "svg" when Images?.Invoke(element) is { } image:
                    Place(element, image, to);
                    return;
                case "img":
                    if (element.GetAttribute("alt") is { } alt && !string.IsNullOrWhiteSpace(alt))
                        to.Inline.Append(' ').Append(alt).Append(' ');
                    return;
                case "math":
                    var formula = element.GetAttribute("alttext") is { Length: > 0 } written ? written
                        : element.QuerySelector("annotation")?.TextContent ?? element.TextContent;
                    to.Inline.Append(' ').Append(formula.ReplaceLineEndings(" ")).Append(' ');
                    return;
                case "sup" when element.QuerySelector("a") is null && Power().IsMatch(element.TextContent.Trim()):
                    if (to.Inline.Length > 0 && (char.IsLetterOrDigit(to.Inline[^1]) || to.Inline[^1] == ')'))
                        to.Inline.Append('^');
                    break;
                // A footnote's number would run into the word or number before it.
                case "sup" when element.QuerySelector("a") is not null && element.TextContent.Trim() is var note
                    && note.Length > 0 && note.All(char.IsAsciiDigit):
                    to.Inline.Append('[').Append(note).Append(']');
                    return;
                // Labels in a drawing stand apart there.
                case "text" or "title" or "desc":
                    to.Inline.Append(' ');
                    Children(element, to, depth);
                    to.Inline.Append(' ');
                    return;
            }
            if (!Blocks.Contains(name))
            {
                if (Stacked(element) is { } word)
                {
                    to.Inline.Append(word);
                    return;
                }
                Children(element, to, depth);
                return;
            }

            to.Flush();
            Release(to);
            var holds = name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "ul" or "ol" or "menu" or "dir" or "li"
                or "dl" or "blockquote";
            if (holds) held++;
            switch (name)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    var heading = Unescape(Line(string.Join(" ", BlocksOf(element, depth)))).TrimEnd('¶', ' ');
                    if (heading.Length > 0) to.Add($"{new string('#', name[1] - '0')} {heading}");
                    break;
                case "ul" or "ol" or "menu" or "dir":
                    List(element, to, depth);
                    break;
                case "li":
                    Item(element, "- ", to, depth);
                    break;
                case "dl":
                    Definitions(element, to, depth);
                    break;
                case "table":
                    Table(element, to, depth);
                    break;
                case "pre":
                    Code(element, to);
                    break;
                case "blockquote":
                    foreach (var block in BlocksOf(element, depth))
                        to.Add(string.Join("\n", block.Split('\n').Select(line => $"> {line}".TrimEnd())));
                    break;
                case "figure":
                    var outer = captioned;
                    captioned = element.QuerySelector("figcaption") is null ? null : [];
                    Children(element, to, depth);
                    to.Flush();
                    Release(to);
                    foreach (var source in captioned ?? [])
                        if (held == 0) to.Add(source);
                        else pending.Add(source);
                    captioned = outer;
                    break;
                default:
                    Children(element, to, depth);
                    break;
            }
            if (holds) held--;
            to.Flush();
            Release(to);
        }

        private void List(IElement list, Writer to, int depth)
        {
            var numbered = list.LocalName == "ol";
            var step = list.HasAttribute("reversed") ? -1 : 1;
            var number = int.TryParse(list.GetAttribute("start"), out var start) ? start
                : step < 0 ? list.Children.Count(c => c.LocalName == "li") : 1;
            // The items of one list are one block, so that those under an item stay under it.
            var items = new Writer();
            foreach (var child in list.ChildNodes)
            {
                if (child is IElement { LocalName: "li" } item)
                {
                    if (LeftOut(item)) continue;
                    if (int.TryParse(item.GetAttribute("value"), out var value)) number = value;
                    Item(item, numbered ? $"{number}. " : "- ", items, depth + 1);
                    number = unchecked(number + step);
                }
                // A list straight inside a list belongs to the item before it.
                else if (child is IElement { LocalName: "ul" or "ol" } inner && !LeftOut(inner))
                {
                    var under = new Writer();
                    List(inner, under, depth + 1);
                    foreach (var block in under.Done()) items.Add(Indent(block, 2));
                }
                else Add(child, items, depth + 1);
            }
            var done = items.Done();
            // Blocks that are not list items, such as whole sections in a list, keep their blank lines.
            to.Add(string.Join(done.All(IsListLine) ? "\n" : "\n\n", done));
        }

        private static bool IsListLine(string block) =>
            !block.Contains("\n\n") && (block.StartsWith("- ") || block.StartsWith("  ")
                || char.IsAsciiDigit(block.FirstOrDefault()) && block.Contains(". "));

        private void Item(IElement item, string mark, Writer to, int depth)
        {
            var blocks = BlocksOf(item, depth);
            if (blocks.Count == 0) return;
            // With headings inside it is a part of the page and not a line in a list.
            if (blocks.Any(b => b.StartsWith('#')))
            {
                foreach (var block in blocks) to.Add(block);
                return;
            }
            // No blank lines, which would end the item.
            var text = string.Join("\n", blocks.SelectMany(b => b.Split('\n')).Where(l => l.Length > 0));
            to.Add(mark + Indent(text, mark.Length).TrimStart());
        }

        private static string Indent(string text, int width) =>
            string.Join("\n", text.Split('\n').Select(line => line.Length == 0 ? line : new string(' ', width) + line));

        /// <summary>Each term with what is said about it, as a list.</summary>
        private void Definitions(IElement list, Writer to, int depth)
        {
            var lines = new List<string>();
            var terms = new List<string>();
            var said = new List<List<string>>();

            void End()
            {
                if (terms.Count == 0 && said.Count == 0) return;
                var term = string.Join(", ", terms);
                if (said is [[var only]] && !only.Contains('\n') && term.Length > 0 && !IsListLine(only))
                    lines.Add($"- {term.TrimEnd(':')}: {only}");
                else
                {
                    if (term.Length > 0) lines.Add($"- {term.TrimEnd(':')}:");
                    foreach (var block in said.SelectMany(s => s))
                    {
                        var text = string.Join("\n", block.Split('\n').Where(l => l.Length > 0));
                        lines.Add(Indent(IsListLine(text) ? text : "- " + Indent(text, 2).TrimStart(), term.Length > 0 ? 2 : 0));
                    }
                }
                terms.Clear();
                said.Clear();
            }

            void Visit(IElement parent, int level)
            {
                // Also text that is in no element of its own.
                foreach (var node in parent.ChildNodes)
                {
                    var child = node as IElement;
                    if (child is not null && LeftOut(child)) continue;
                    if (child?.LocalName == "dt")
                    {
                        if (said.Count > 0) End();
                        var term = Line(string.Join(" ", BlocksOf(child, level)));
                        if (term.Length > 0) terms.Add(term);
                    }
                    else if (child?.LocalName == "dd")
                    {
                        var blocks = BlocksOf(child, level);
                        if (blocks.Count > 0) said.Add(blocks);
                    }
                    else if (child?.LocalName == "div" && level < MaxDepth) Visit(child, level + 1);
                    else
                    {
                        var writer = new Writer();
                        Add(node, writer, level);
                        var blocks = writer.Done();
                        if (blocks.Count > 0) said.Add(blocks);
                    }
                }
            }

            Visit(list, depth);
            End();
            to.Add(string.Join("\n", lines));
        }

        private void Table(IElement table, Writer to, int depth)
        {
            foreach (var caption in table.Children.Where(c => c.LocalName == "caption")) Add(caption, to, depth + 1);
            var rows = table.Children.SelectMany(c => c.LocalName == "tr" ? [c]
                    : c.LocalName is "thead" or "tbody" or "tfoot" && !LeftOut(c) ? c.Children.Where(r => r.LocalName == "tr")
                    : [])
                .Where(r => !LeftOut(r))
                .Select(r => r.Children.Where(c => c.LocalName is "td" or "th" && !LeftOut(c)).ToList())
                .Where(cells => cells.Count > 0)
                .ToList();

            // A table that lays out a page is read as the page it is, not squeezed into rows.
            if (table.GetAttribute("role") == "presentation"
                || rows.Any(r => r.Any(c => c.QuerySelector("table, pre, h1, h2, h3, h4, h5, h6") is not null))
                || rows.All(r => r.Count == 1))
            {
                foreach (var cell in rows.SelectMany(r => r)) Add(cell, to, depth + 1);
                return;
            }

            held++;
            var lines = new List<string>();
            // What cells from rows above cover of the next row, by column.
            var above = new Dictionary<int, (int Rows, string Text)>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = new List<string>();
                void FromAbove()
                {
                    while (above.TryGetValue(row.Count, out var cell))
                    {
                        if (cell.Rows == 1) above.Remove(row.Count);
                        else above[row.Count] = (cell.Rows - 1, cell.Text);
                        row.Add(cell.Text);
                    }
                }
                foreach (var cell in rows[i])
                {
                    FromAbove();
                    var text = CellText(cell, depth);
                    var height = Span(cell, "rowspan");
                    var width = Span(cell, "colspan");
                    // Every cell is kept, but a strange page cannot make a row endless with cells that cover many.
                    for (var column = 0; column == 0 || column < width && row.Count < MaxCovered; column++)
                    {
                        // Said again in each row it covers, so that every row can be read on its own.
                        if (height > 1 && row.Count < MaxCovered) above[row.Count] = (height - 1, text);
                        row.Add(text);
                        text = "";
                    }
                }
                FromAbove();
                if (row.All(c => c.Length == 0)) continue;
                lines.Add($"| {string.Join(" | ", row)} |");
                if (lines.Count == 1 && (rows[i].All(c => c.LocalName == "th") || rows[i][0].ParentElement?.ParentElement?.LocalName == "thead"))
                    lines.Add($"|{string.Concat(Enumerable.Repeat(" --- |", row.Count))}");
            }
            held--;
            to.Add(string.Join("\n", lines));
        }

        private static int Span(IElement cell, string name) =>
            int.TryParse(cell.GetAttribute(name), out var span) ? Math.Clamp(span, 1, MaxSpan) : 1;

        private string CellText(IElement cell, int depth)
        {
            var lines = BlocksOf(cell, depth + 1).SelectMany(b => b.Split('\n'))
                .Select(l => l.Trim()).Where(l => l.Length > 0)
                .Select(l => Unescape(l.StartsWith("- ") ? l[2..] : l));
            var text = new StringBuilder();
            foreach (var line in lines)
            {
                if (text.Length > 0) text.Append(text[^1] is '.' or ':' or ';' or ',' or '!' or '?' ? " " : "; ");
                text.Append(line);
            }
            return text.ToString().Replace("|", "\\|");
        }

        private void Code(IElement pre, Writer to)
        {
            var code = new StringBuilder();
            var stack = new Stack<INode?>([pre]);
            while (stack.TryPop(out var node))
            {
                if (node is null)
                {
                    // The end of an element that is a line of its own.
                    if (code.Length > 0 && code[^1] != '\n') code.Append('\n');
                }
                else if (node is IText text) code.Append(text.Data);
                else if (node is IElement element && !LeftOut(element))
                {
                    if (element.LocalName == "br") code.Append('\n');
                    if (element != pre && element.LocalName is "div" or "li" or "tr" or "p") stack.Push(null);
                    foreach (var child in element.ChildNodes.Reverse()) stack.Push(child);
                }
            }
            var written = code.ToString().ReplaceLineEndings("\n").Trim('\n').TrimEnd();
            if (written.Length == 0) return;
            var fence = !written.Contains("```") ? "```"
                : new string('~', Tildes().Matches(written).Select(m => m.Value.Trim().Length + 1).Append(3).Max());
            to.Add($"{fence}\n{written}\n{fence}");
        }

        private void Flatten(IElement element, StringBuilder to)
        {
            var stack = new Stack<INode>([element]);
            while (stack.TryPop(out var node))
            {
                if (node is IText text) to.Append(text.Data.ReplaceLineEndings(" "));
                else if (node is IElement inner && !LeftOut(inner))
                {
                    to.Append(' ');
                    foreach (var child in inner.ChildNodes.Reverse()) stack.Push(child);
                }
            }
        }
    }

    /// <summary>Collects blocks. Text that is not yet a block is in <see cref="Inline"/>.</summary>
    private sealed class Writer
    {
        private readonly List<string> blocks = [];

        public StringBuilder Inline { get; } = new();

        public void Add(string block)
        {
            Flush();
            if (block.Length > 0) blocks.Add(block);
        }

        public void Flush()
        {
            if (Inline.Length == 0) return;
            var lines = Inline.ToString().Split(Break).Select(Line).Where(l => l.Length > 0)
                .Select(DocumentRead.NotHeading);
            var text = string.Join("\n", lines);
            Inline.Clear();
            if (text.Length > 0) blocks.Add(text);
        }

        public List<string> Done()
        {
            Flush();
            return blocks;
        }
    }
}
