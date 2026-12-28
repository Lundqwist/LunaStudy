using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using LunaStudy.Core;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LunaStudy.Tests;

/// <summary>Every word of the notes is found in what the reader gives, in the same order.</summary>
public partial class NoteLossTests
{
    /// <summary>The address of a link is opened and not read, and an image is shown and not written.</summary>
    [GeneratedRegex(@"(?<=\])\((https?://[^()\s]*(\([^()\s]*\))?[^()\s]*)\)")]
    private static partial Regex LinkAddress();

    [GeneratedRegex(@"(?m)(?<=^\s*!\[[^\n]*\])\([^\n]*\)\s*$")]
    private static partial Regex ImagePath();

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+")]
    private static partial Regex Word();

    private static void NothingLost(string notes, IReadOnlyList<PackImage>? images = null)
    {
        var shown = new StringBuilder();
        foreach (var block in NoteReader.Read(notes, images))
        {
            if (block is NoteItem item) shown.Append(item.Marker).Append(' ');
            if (block is NoteCode code) shown.Append(code.Language).Append(' ');
            foreach (var text in block.Texts) shown.Append(string.Concat(text.Select(s => s.Text))).Append(' ');
        }
        var all = shown.ToString();
        var source = LinkAddress().Replace(notes.ReplaceLineEndings("\n"), "");
        if (images is not null) source = ImagePath().Replace(source, "");
        var at = 0;
        foreach (Match word in Word().Matches(source))
        {
            var found = all.IndexOf(word.Value, at, StringComparison.Ordinal);
            Assert.True(found >= 0, $"\"{word.Value}\" is lost after \"{all[Math.Max(0, at - 80)..at]}\"\nin: "
                + source[Math.Max(0, word.Index - 120)..Math.Min(source.Length, word.Index + 80)]);
            at = found + word.Length;
        }
    }

    private static void EveryTopic(Pack pack)
    {
        NothingLost(pack.Intro);
        foreach (var topic in pack.Topics) NothingLost(topic.Notes.ToString(), topic.Images);
    }

    [Fact]
    public void AZ_900()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "research", "AZ-900.md"))) folder = folder.Parent;
        var pack = ResearchParser.Parse(File.ReadAllText(Path.Combine(folder.FullName, "research", "AZ-900.md")));

        Assert.True(pack.Topics.Count() > 10);
        EveryTopic(pack);
    }

    [Theory]
    [InlineData("Intro\n- a\n  b\n\n  c\n\n      d\n\ne")]
    [InlineData("| a | b\n| c |\nd | e\n\n| f \\| g |\n|---|\n| h | i | j |")]
    [InlineData("x | y\n:-:|---\nz | w\n## k | l")]
    [InlineData("```lang more words\ninside\n~~~\nstill\n```\n~~~\nopen")]
    [InlineData("# one #\n## two\n#### three\n---\n===\n> four\n>> five\n- > six")]
    [InlineData("**a** __b__ *c* _d_ ***e*** **f *g** h* `i` ``j`k`` [l](m) [n](https://o.com/p) <https://q.com> r")]
    [InlineData("<div class=\"s\">t &amp; u</div> <!-- v --> ![w](x) z")]
    [InlineData("1. one\n3) three\n10. ten\n2024. year\n- - dash\n*\n-\n+ plus")]
    [InlineData("- **term**: meaning\n  more of it\n- **other** not: a term")]
    [InlineData("[a][b]\n\n[b]: https://c.com \"d\"\n\ne[^1]\n\n[^1]: footnote")]
    [InlineData("term\n: definition\n\nTitle\n=====\n\n\tindented\n\t\tmore")]
    public void Written_in_many_ways(string notes)
    {
        NothingLost(notes);
        NothingLost(notes, []);
    }

    [Fact]
    public void Lines_put_together_at_random()
    {
        string[] parts =
        [
            "word", "öra", "42", " ", " ", " ", "\n", "\n", "\n\n", "- ", "  ", "    ", "1. ", "# ", "| ", " |", "---",
            "|--|", "```", "~~~", "`", "*", "**", "_", "[", "]", "(", ")", "![", "> ", "\\", "<", ">", ":", "\"",
        ];
        var random = new Random(3);
        for (var n = 0; n < 20000; n++)
        {
            var notes = string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => parts[random.Next(parts.Length)]));
            NothingLost(notes);
        }
    }

    [Fact]
    public void Text_of_a_web_page()
    {
        var page = HtmlText.Read(
            "<html><body><h1>Title</h1><h2>Sub *star*</h2><p>One <b>bold</b> <i>it</i> <code>a|b</code> "
            + "<a href='https://x.com'>link</a> 2 * 3 [4] #5 _six_</p><ul><li>a<ul><li>b</li></ul></li></ul>"
            + "<ol><li>c</li></ol><table><tr><th>h1</th><th>h|2</th></tr><tr><td>d1</td></tr></table>"
            + "<pre>code *x*\n  indented\n```\nafter</pre><blockquote>quoted</blockquote>"
            + "<dl><dt>term</dt><dd>meaning</dd></dl><p>- not a list</p><p># not a heading</p></body></html>").Text;

        Assert.Contains("quoted", page);
        NothingLost(page);
    }

    [Fact]
    public void Text_of_a_Word_document()
    {
        static string Run(string text) => $"<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r>";
        static string Paragraph(string text, string style = "") =>
            $"<w:p>{(style.Length > 0 ? $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>" : "")}{Run(text)}</w:p>";
        static string Row(params string[] cells) =>
            $"<w:tr>{string.Concat(cells.Select(c => $"<w:tc>{Paragraph(c)}</w:tc>"))}</w:tr>";
        var body = Paragraph("Heading here", "Heading1") + Paragraph("Stars * and _lines_ | pipes [x] # hash")
            + Paragraph("- dash first") + Paragraph("1999. a year") + Paragraph("```ticks")
            + $"<w:tbl>{Row("name", "use|case")}{Row("vm", "**run**")}</w:tbl>" + Paragraph("The last words");
        var memory = new MemoryStream();
        using (var document = WordprocessingDocument.Create(memory, WordprocessingDocumentType.Document))
        {
            var part = document.AddMainDocumentPart();
            using var stream = part.GetStream(FileMode.Create);
            stream.Write(Encoding.UTF8.GetBytes(
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
                + body + string.Concat(Enumerable.Repeat(Paragraph("Filler so that the document has text."), 12))
                + "</w:body></w:document>"));
        }
        var result = WordText.Read("a.docx", memory.ToArray());

        Assert.Null(result.Problem);
        Assert.Contains("last words", result.Source!.Text);
        NothingLost(result.Source.Text);
    }

    [Fact]
    public void Text_of_a_PDF()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(595, 842);
        string[] lines =
        [
            "A heading of the page", "- first point with a * star", "1. a numbered point | with a pipe",
            "[square] and # hash and _under_ and `tick", "```", "| looks like a table |", "--- ",
            .. Enumerable.Repeat("The heart is a muscle that pumps blood through the whole body.", 8),
        ];
        for (var i = 0; i < lines.Length; i++) page.AddText(lines[i], 10, new PdfPoint(50, 780 - 14 * i), font);
        var result = PdfText.Read("a.pdf", builder.Build());

        Assert.Null(result.Problem);
        NothingLost(result.Source!.Text);
    }

    [Fact]
    public void Markdown_with_images_put_in_their_places()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("Plants turn light into sugar.", 20));
        var result = FileText.Read("notes.md", Encoding.UTF8.GetBytes(
                "See ![A](chart.png) here.\n\n- item ![B](chart.png)\n- next\n\n| t | ![C](chart.png) |\n|---|---|\n\n"
                + "```\n![kept](chart.png)\n```\n\n" + long_),
            new Dictionary<string, byte[]> { ["chart.png"] = Pictures.Png() });
        var source = result.Source!;
        var images = source.Images.Select(i => new PackImage(i.File, i.Description, "h")).ToList();

        Assert.NotEmpty(images);
        NothingLost(source.Text, images);
        Assert.Contains(NoteReader.Read(source.Text, images), b => b is NoteImage { Image: not null });
    }
}
