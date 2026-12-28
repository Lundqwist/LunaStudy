using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using LunaStudy.Core;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LunaStudy.Tests;

public class DocumentTests
{
    /// <summary>Enough text for a document not to count as almost empty.</summary>
    private static readonly string[] Filler =
    [
        "The heart is a muscle that pumps blood through the whole body every minute.",
        "The lungs take up oxygen from the air and give off carbon dioxide again.",
        "The kidneys clean the blood and decide how much water the body will keep.",
        "The liver stores sugar and breaks down most of the medicines we swallow.",
        "The stomach mixes food with acid before it is passed on to the intestines.",
    ];

    // ---------- PDF ----------

    private sealed record Put(string Text, double X, double Y);

    private static List<Put> Lines(IEnumerable<string> lines, double x = 50, double top = 700) =>
        lines.Select((line, i) => new Put(line, x, top - 14 * i)).ToList();

    private static byte[] Pdf(params IReadOnlyList<Put>[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var puts in pages)
        {
            var page = builder.AddPage(595, 842);
            foreach (var put in puts) page.AddText(put.Text, 10, new PdfPoint(put.X, put.Y), font);
        }
        return builder.Build();
    }

    /// <summary>One page with letters such as å and ö, which the builder's built-in fonts cannot write.</summary>
    private static byte[] LatinPdf(IReadOnlyList<Put> puts)
    {
        var content = string.Concat(puts.Select(p => FormattableString.Invariant(
            $"BT /F1 10 Tf 1 0 0 1 {p.X} {p.Y} Tm ({p.Text}) Tj ET\n")));
        return RawPdf("",
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
    }

    private static string Text(SourceResult result)
    {
        Assert.Null(result.Problem);
        Assert.NotNull(result.Source);
        return result.Source.Text;
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    [Fact]
    public void Pdf_words_paragraphs_and_swedish_letters_are_read_in_order()
    {
        var data = LatinPdf([.. Lines(Filler), .. Lines(["Räksmörgåsen på ön åts av Åke och Örjan."], top: 500)]);

        var result = PdfText.Read("kropp.pdf", data);
        var text = Text(result);

        Assert.Equal("kropp", result.Source!.Name);
        Assert.Equal("kropp.pdf", result.Origin);
        Assert.Null(result.Note);
        var at = -1;
        foreach (var line in Filler)
        {
            var found = text.IndexOf(line, StringComparison.Ordinal);
            Assert.True(found > at, $"Missing or out of order: {line}");
            at = found;
        }
        Assert.Contains("\n\nRäksmörgåsen på ön åts av Åke och Örjan.", text);
    }

    [Fact]
    public void Pdf_two_columns_are_read_one_after_the_other()
    {
        var left = Enumerable.Range(1, 8).Select(i => $"left{i} has some plain words here").ToList();
        var right = Enumerable.Range(1, 8).Select(i => $"right{i} has other plain words there").ToList();

        var text = Text(PdfText.Read("c.pdf", Pdf([.. Lines(left, 50), .. Lines(right, 320)])));

        var at = -1;
        foreach (var line in left.Concat(right))
        {
            var found = text.IndexOf(line, StringComparison.Ordinal);
            Assert.True(found > at, $"Missing, broken or out of order: {line}\n{text}");
            at = found;
        }
    }

    [Fact]
    public void Pdf_simple_table_keeps_each_row_with_all_its_cells()
    {
        var rows = new[] { ("Organ", "Job", "Weight"), ("Heart", "Pumps", "300"), ("Liver", "Cleans", "1500"), ("Lung", "Breathes", "600") };
        List<Put> page = [.. Lines(Filler)];
        foreach (var (i, (a, b, c)) in rows.Index())
            page.AddRange([new Put(a, 50, 500 - 14 * i), new Put(b, 200, 500 - 14 * i), new Put(c, 350, 500 - 14 * i)]);

        var text = Text(PdfText.Read("t.pdf", Pdf(page)));

        foreach (var (a, b, c) in rows) Assert.Contains($"| {a} | {b} | {c} |", text);
    }

    [Theory]
    [InlineData("The doctor gave some informa-", "tion about the dose.", "informa-tion")]
    [InlineData("The course has a two-", "and a three-part exam.", "two- and")]
    [InlineData("Kursen har en för-", "och eftertest.", "för- och")]
    public void Pdf_word_divided_at_the_end_of_a_line(string first, string second, string expected)
    {
        var text = Text(PdfText.Read("h.pdf", LatinPdf([.. Lines(Filler), .. Lines([first, second], top: 500)])));

        Assert.Contains(expected, text);
    }

    [Fact]
    public void Pdf_with_an_empty_page_uses_the_rest_and_says_so()
    {
        var result = PdfText.Read("e.pdf", Pdf(Lines(Filler), [], Lines(["The very last page is here too."])));

        Assert.Contains("The very last page is here too.", Text(result));
        Assert.Contains(Filler[0], result.Source!.Text);
        Assert.Equal("1 of 3 pages had no text, only pictures or nothing.", result.Note);
    }

    private static byte[] PicturePdf(params string[] lines)
    {
        // One white pixel.
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4//8/AAX+Av4N70a4AAAAAElFTkSuQmCC");
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(595, 842).AddPng(png, new PdfRectangle(50, 50, 500, 700));
        if (lines.Length > 0)
        {
            var page = builder.AddPage(595, 842);
            foreach (var put in Lines(lines)) page.AddText(put.Text, 10, new PdfPoint(put.X, put.Y), font);
        }
        return builder.Build();
    }

    [Fact]
    public void Pdf_with_only_pictures_says_so()
    {
        var result = PdfText.Read("scan.pdf", PicturePdf());

        Assert.Null(result.Source);
        Assert.Equal("It contains only pictures of text.", result.Problem);
    }

    [Fact]
    public void Pdf_with_a_picture_page_and_a_little_text_does_not_claim_to_be_only_pictures()
    {
        var result = PdfText.Read("cover.pdf", PicturePdf("A short page of real, selectable text."));

        Assert.Null(result.Source);
        Assert.Equal("It has almost no text.", result.Problem);
    }

    /// <summary>A PDF written by hand. Each entry is the body of an object, numbered from one.</summary>
    private static byte[] RawPdf(string trailer, params string[] objects)
    {
        var file = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var (i, body) in objects.Index())
        {
            offsets.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{body}\nendobj\n");
        }
        var xref = file.Length;
        file.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append($"{offset:D10} 00000 n \n");
        file.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R {trailer}>>\nstartxref\n{xref}\n%%EOF\n");
        // One byte for each character, so that the offsets above are right.
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    [Fact]
    public void Pdf_protected_by_a_password_says_so()
    {
        var key = new string('A', 64);
        var data = RawPdf($"/Encrypt 4 0 R /ID [<{key[..32]}><{key[..32]}>] ",
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
            $"<< /Filter /Standard /V 1 /R 2 /O <{key}> /U <{key}> /P -4 >>");

        var result = PdfText.Read("secret.pdf", data);

        Assert.Null(result.Source);
        Assert.Equal("It is protected by a password.", result.Problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a pdf at all")]
    [InlineData("%PDF-1.7\n")]
    [InlineData("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 9 0 R >>\nendobj\n%%EOF")]
    public void Pdf_that_is_damaged_gives_a_problem(string content)
    {
        var result = PdfText.Read("bad.pdf", Encoding.ASCII.GetBytes(content));

        Assert.Null(result.Source);
        Assert.False(string.IsNullOrEmpty(result.Problem));
    }

    [Fact]
    public void Pdf_cut_off_anywhere_never_gives_part_of_the_text_without_saying_so()
    {
        var whole = Pdf(Lines(Filler), Lines(Filler.Select(l => "Second page. " + l)), Lines(["LAST PAGE MARKER"]));
        var silent = new List<int>();

        for (var percent = 5; percent < 100; percent += 5)
        {
            var result = PdfText.Read("cut.pdf", whole[..(whole.Length * percent / 100)]);
            Assert.True(result.Source is null != result.Problem is null);
            if (result.Source is { } source && result.Note is null && !source.Text.Contains("LAST PAGE MARKER"))
                silent.Add(percent);
        }

        Assert.True(silent.Count == 0, $"Text was lost without a word when cut at (percent): {string.Join(", ", silent)}");
    }

    [Fact]
    public void Pdf_with_one_damaged_page_keeps_the_others_and_says_so()
    {
        var content = string.Concat(Lines(Filler).Select(p => FormattableString.Invariant(
            $"BT /F1 10 Tf 1 0 0 1 {p.X} {p.Y} Tm ({p.Text}) Tj ET\n")));
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents ";
        var data = RawPdf("",
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>",
            page + "4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            page + "7 0 R >>",
            "<< /Length 8 /Filter /FlateDecode >>\nstream\nGARBAGE!\nendstream");

        var result = PdfText.Read("half.pdf", data);

        Assert.Contains(Filler[^1], Text(result));
        Assert.Contains("1 of 2 pages", result.Note);
    }

    [Fact]
    public void Pdf_is_read_through_the_file_reader()
    {
        Assert.Contains(Filler[2], Text(FileText.Read("UPPER.PDF", Pdf(Lines(Filler)))));
        Assert.Contains(".pdf", FileText.Endings);
    }

    // ---------- Word ----------

    private const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" "
        + "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" "
        + "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" "
        + "xmlns:v=\"urn:schemas-microsoft-com:vml\" "
        + "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";

    private static void Fill(OpenXmlPart part, string root, string inner)
    {
        using var stream = part.GetStream(FileMode.Create);
        stream.Write(Encoding.UTF8.GetBytes($"<w:{root} {Namespaces}>{inner}</w:{root}>"));
    }

    private static byte[] Word(string body, string? styles = null, string? numbering = null, string? footnotes = null,
        string? endnotes = null, string? header = null, string? footer = null)
    {
        var memory = new MemoryStream();
        using (var document = WordprocessingDocument.Create(memory, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var filler = string.Concat(Filler.Select(P));
            Fill(main, "document", $"<w:body>{body}{filler}</w:body>");
            if (styles is not null) Fill(main.AddNewPart<StyleDefinitionsPart>(), "styles", styles);
            if (numbering is not null) Fill(main.AddNewPart<NumberingDefinitionsPart>(), "numbering", numbering);
            if (footnotes is not null) Fill(main.AddNewPart<FootnotesPart>(), "footnotes", footnotes);
            if (endnotes is not null) Fill(main.AddNewPart<EndnotesPart>(), "endnotes", endnotes);
            if (header is not null) Fill(main.AddNewPart<HeaderPart>(), "hdr", header);
            if (footer is not null) Fill(main.AddNewPart<FooterPart>(), "ftr", footer);
        }
        return memory.ToArray();
    }

    private static string R(string text) => $"<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string P(string text) => $"<w:p>{R(text)}</w:p>";

    private static string Styled(string style, string text) => $"<w:p><w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>{R(text)}</w:p>";

    private static string Item(int list, int level, string text) =>
        $"<w:p><w:pPr><w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{list}\"/></w:numPr></w:pPr>{R(text)}</w:p>";

    private static string Cell(string content) => $"<w:tc>{content}</w:tc>";

    private static string Row(params string[] cells) => $"<w:tr>{string.Concat(cells.Select(c => Cell(P(c))))}</w:tr>";

    private static string Level(int level, string format) =>
        $"<w:lvl w:ilvl=\"{level}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"{format}\"/></w:lvl>";

    private static readonly string Numbering =
        $"<w:abstractNum w:abstractNumId=\"1\">{Level(0, "decimal")}{Level(1, "lowerLetter")}{Level(2, "lowerRoman")}</w:abstractNum>"
        + $"<w:abstractNum w:abstractNumId=\"2\">{Level(0, "bullet")}{Level(1, "bullet")}</w:abstractNum>"
        + "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"1\"/></w:num>"
        + "<w:num w:numId=\"2\"><w:abstractNumId w:val=\"2\"/></w:num>";

    private static string Read(byte[] data) => Text(WordText.Read("doc.docx", data));

    [Fact]
    public void Word_headings_come_from_the_outline_level_whatever_the_style_is_called()
    {
        var styles =
            "<w:style w:type=\"paragraph\" w:styleId=\"Rubrik1\"><w:name w:val=\"Rubrik 1\"/><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Otsikko2\"><w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Egen\"><w:basedOn w:val=\"Otsikko2\"/></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"Heading 1\"/></w:style>";
        var body = Styled("Rubrik1", "Överst") + Styled("Otsikko2", "Under") + Styled("Egen", "Ärvd")
            + $"<w:p><w:pPr><w:outlineLvl w:val=\"2\"/></w:pPr>{R("Direct")}</w:p>"
            + $"<w:p><w:pPr><w:outlineLvl w:val=\"9\"/></w:pPr>{R("Body level")}</w:p>"
            + Styled("Heading1", "Only a name");

        var lines = Read(Word(body, styles)).Split('\n');

        Assert.Contains("# Överst", lines);
        Assert.Contains("## Under", lines);
        Assert.Contains("## Ärvd", lines);
        Assert.Contains("### Direct", lines);
        Assert.Contains("Body level", lines);
        Assert.Contains("Only a name", lines);
    }

    [Fact]
    public void Word_styles_based_on_each_other_in_a_circle_do_not_hang()
    {
        var styles = "<w:style w:styleId=\"A\"><w:basedOn w:val=\"B\"/></w:style><w:style w:styleId=\"B\"><w:basedOn w:val=\"A\"/></w:style>";

        Assert.Contains("round and round", Read(Word(Styled("A", "round and round"), styles)));
    }

    [Fact]
    public void Word_nested_and_numbered_lists_keep_numbers_and_levels()
    {
        var body = Item(1, 0, "first") + Item(1, 1, "sub one") + Item(1, 1, "sub two") + Item(1, 2, "deep")
            + Item(1, 0, "second") + Item(1, 1, "sub again") + Item(2, 0, "dot") + Item(2, 1, "inner dot");

        var text = Read(Word(body, numbering: Numbering));

        Assert.Contains("1. first\n  - a) sub one\n  - b) sub two\n    - i) deep\n2. second\n  - a) sub again\n- dot\n  - inner dot", text);
    }

    [Fact]
    public void Word_list_that_restarts_at_one_is_numbered_from_one()
    {
        // What Word writes for "Restart at 1".
        var numbering = Numbering + "<w:num w:numId=\"3\"><w:abstractNumId w:val=\"1\"/>"
            + "<w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"1\"/></w:lvlOverride></w:num>";
        var body = Item(1, 0, "wash") + Item(1, 0, "dry") + P("Then, for the other patient:") + Item(3, 0, "greet") + Item(3, 0, "ask");

        var text = Read(Word(body, numbering: numbering));

        Assert.Contains("1. wash\n2. dry", text);
        Assert.Contains("1. greet\n2. ask", text);
    }

    [Fact]
    public void Word_table_has_all_cells_with_rows_in_order()
    {
        var table = "<w:tbl>" + Row("Organ", "Job") + Row("Heart", "Pumps") + Row("Lung", "")
            + $"<w:tr>{Cell(P("two") + P("paragraphs"))}{Cell("<w:tbl>" + Row("nested", "table") + "</w:tbl><w:p/>")}</w:tr>"
            + $"<w:sdt><w:sdtContent>{Row("in a", "control")}</w:sdtContent></w:sdt></w:tbl>";

        var text = Read(Word(table));

        Assert.Contains("| Organ | Job |\n|---|---|\n| Heart | Pumps |\n| Lung |  |\n| two paragraphs | nested table |\n| in a | control |", text);
    }

    [Fact]
    public void Word_cell_with_a_bar_stays_one_cell()
    {
        var text = Read(Word("<w:tbl>" + Row("Sign", "Meaning") + Row("a|b", "a or b") + "</w:tbl>"));

        // The bar is written as a slash, so that it does not start a new cell.
        Assert.Contains("| a/b | a or b |", text);
    }

    [Fact]
    public void Word_numbered_list_inside_a_table_keeps_its_numbers()
    {
        var table = $"<w:tbl><w:tr>{Cell(Item(1, 0, "wash hands") + Item(1, 0, "put on gloves"))}{Cell(P("before care"))}</w:tr></w:tbl>";

        var text = Read(Word(table, numbering: Numbering));

        Assert.Contains("2. put on gloves", text);
    }

    [Fact]
    public void Word_footnotes_and_endnotes_follow_their_text_once()
    {
        string Note(string kind, int id, string text) => $"<w:{kind} w:id=\"{id}\">{P(text)}</w:{kind}>";
        var footnotes = "<w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:r><w:t>SEPARATOR</w:t></w:r></w:p></w:footnote>"
            + Note("footnote", 1, "the foot text") + Note("footnote", 2, "nobody points here");
        var endnotes = Note("endnote", 1, "the end text");
        var body = $"<w:p>{R("claim")}<w:r><w:footnoteReference w:id=\"1\"/></w:r><w:r><w:endnoteReference w:id=\"1\"/></w:r></w:p>"
            + $"<w:p>{R("again")}<w:r><w:footnoteReference w:id=\"1\"/></w:r></w:p>";

        var text = Read(Word(body, footnotes: footnotes, endnotes: endnotes));

        Assert.Contains("claim\n\nFootnote: the foot text\n\nEndnote: the end text\n\nagain", text);
        Assert.Equal(1, Count(text, "the foot text"));
        Assert.Equal(1, Count(text, "nobody points here"));
        Assert.DoesNotContain("SEPARATOR", text);
    }

    private static string Box(string content) => $"<w:txbxContent>{content}</w:txbxContent>";

    [Fact]
    public void Word_text_box_is_read_once_and_not_twice()
    {
        // Word writes a text box twice: for new versions and for old ones.
        var body = $"<w:p>{R("around the box")}<w:r><mc:AlternateContent>"
            + $"<mc:Choice Requires=\"wps\"><w:drawing><wps:txbx>{Box(P("inside the box"))}</wps:txbx></w:drawing></mc:Choice>"
            + $"<mc:Fallback><w:pict><v:textbox>{Box(P("inside the box"))}</v:textbox></w:pict></mc:Fallback>"
            + "</mc:AlternateContent></w:r></w:p>";

        var text = Read(Word(body));

        Assert.Equal(1, Count(text, "inside the box"));
        Assert.Contains("around the box\n\ninside the box", text);
    }

    [Fact]
    public void Word_text_box_in_a_table_cell_is_not_lost()
    {
        var cell = $"<w:p>{R("cell text")}<w:r><w:pict><v:textbox>{Box(P("boxed in a cell"))}</v:textbox></w:pict></w:r></w:p>";

        var text = Read(Word($"<w:tbl><w:tr>{Cell(cell)}</w:tr></w:tbl>"));

        Assert.Contains("| cell text boxed in a cell |", text);
    }

    [Fact]
    public void Word_tracked_changes_leave_out_deleted_text_and_keep_inserted()
    {
        var body = $"<w:p>{R("The dose is ")}"
            + "<w:del w:id=\"1\"><w:r><w:delText>ten</w:delText></w:r></w:del>"
            + $"<w:ins w:id=\"2\">{R("five")}</w:ins>{R(" milligrams")}"
            + $"<w:moveFrom w:id=\"3\">{R(" MOVEDAWAY")}</w:moveFrom><w:moveTo w:id=\"4\">{R(" movedhere")}</w:moveTo></w:p>"
            + "<w:tbl>" + Row("kept row", "x")
            + $"<w:tr><w:trPr><w:del w:id=\"5\"/></w:trPr>{Cell(P("DELETEDROW"))}</w:tr></w:tbl>";

        var text = Read(Word(body));

        Assert.Contains("The dose is five milligrams movedhere", text);
        Assert.Contains("kept row", text);
        Assert.DoesNotContain("ten milligrams", text);
        Assert.DoesNotContain("MOVEDAWAY", text);
        Assert.DoesNotContain("DELETEDROW", text);
    }

    [Fact]
    public void Word_header_and_footer_are_read()
    {
        var text = Read(Word(P("body"), header: P("Anatomy course 2026"), footer: P("Internal use only")));

        Assert.Contains("Anatomy course 2026", text);
        Assert.Contains("Internal use only", text);
    }

    [Fact]
    public void Word_tabs_breaks_links_fields_and_controls_keep_their_text()
    {
        var body = $"<w:p>{R("one")}<w:r><w:tab/></w:r>{R("two")}<w:r><w:br/></w:r>{R("three")}<w:r><w:noBreakHyphen/></w:r>{R("four")}</w:p>"
            + $"<w:p><w:hyperlink>{R("linked words")}</w:hyperlink></w:p>"
            + $"<w:p><w:fldSimple w:instr=\"PAGE\">{R("field result")}</w:fldSimple><w:r><w:instrText>HIDDENCODE</w:instrText></w:r></w:p>"
            + $"<w:sdt><w:sdtContent>{P("in a content control")}</w:sdtContent></w:sdt>";

        var text = Read(Word(body));

        Assert.Contains("one two\nthree-four", text);
        Assert.Contains("linked words", text);
        Assert.Contains("field result", text);
        Assert.Contains("in a content control", text);
        Assert.DoesNotContain("HIDDENCODE", text);
    }

    [Fact]
    public void Word_inserted_symbol_is_not_lost()
    {
        // What "Insert > Symbol" writes: here greater than or equal in the Symbol font.
        var body = $"<w:p>{R("Give oxygen when the value is ")}<w:r><w:sym w:font=\"Symbol\" w:char=\"F0B3\"/></w:r>{R(" 90")}</w:p>";

        var text = Read(Word(body));

        Assert.DoesNotContain("the value is  90", text);
    }

    [Theory]
    [InlineData("Symbol", "F0B3", "a ≥ b")]
    [InlineData("Symbol", "F0A3", "a ≤ b")]
    [InlineData("Symbol", "F06D", "a μ b")]
    [InlineData("Symbol", "F0B1", "a ± b")]
    [InlineData("Wingdings", "F0E0", "a → b")]
    [InlineData("Webdings", "F061", "a [symbol] b")]
    [InlineData("Calibri", "2265", "a ≥ b")]
    public void Word_symbol_is_the_right_one(string font, string number, string expected)
    {
        var symbol = $"<w:r><w:sym w:font=\"{font}\" w:char=\"{number}\"/></w:r>";
        Assert.Contains(expected, Read(Word($"<w:p>{R("a ")}{symbol}{R(" b")}</w:p>")));

        var written = $"<w:r><w:rPr><w:rFonts w:ascii=\"{font}\"/></w:rPr><w:t>&#x{number};</w:t></w:r>";
        Assert.Contains(expected, Read(Word($"<w:p>{R("a ")}{written}{R(" b")}</w:p>")));
    }

    [Theory]
    [InlineData("Give 2", "<m:f><m:num>1</m:num><m:den>2</m:den></m:f>", "Give 2 1/2 now")]
    [InlineData("x = ", "<m:f><m:num>a+b</m:num><m:den>2</m:den></m:f>", "x = (a+b)/2 now")]
    [InlineData("E = m", "<m:sSup><m:e>c</m:e><m:sup>2</m:sup></m:sSup>", "E = mc^2 now")]
    [InlineData("x = ", "<m:rad><m:deg></m:deg><m:e>16</m:e></m:rad>", "x = √(16) now")]
    [InlineData("s = ", "<m:nary><m:naryPr><m:chr m:val=\"∑\"/></m:naryPr><m:sub>i=1</m:sub><m:sup>n</m:sup><m:e>i</m:e></m:nary>", "s = ∑_(i=1)^n i now")]
    [InlineData("x = ", "<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e>5</m:e></m:d>", "x = [5] now")]
    public void Word_equation_can_be_read_on_one_line(string before, string equation, string expected)
    {
        var runs = System.Text.RegularExpressions.Regex.Replace(equation, "(?<=>)[^<>]+(?=<)", "<m:r><m:t>$0</m:t></m:r>");
        Assert.Contains(expected, Read(Word($"<w:p>{R(before)}<m:oMath>{runs}</m:oMath>{R(" now")}</w:p>")));
    }

    [Fact]
    public void Word_raised_number_is_a_power_and_raised_letters_are_not()
    {
        string Raised(string text) => $"<w:r><w:rPr><w:vertAlign w:val=\"superscript\"/></w:rPr><w:t>{text}</w:t></w:r>";
        var text = Read(Word($"<w:p>{R("about 10")}{Raised("6")}{R(" on the 4")}{Raised("th")}{R(" day")}</w:p>"));
        Assert.Contains("about 10^6 on the 4th day", text);
    }

    [Theory]
    [InlineData("# of planets in the solar system is eight")]
    public void Word_text_with_a_hash_sign_is_not_a_heading(string line)
    {
        var said = StatementSplitter.Split([Read(Word(P(line)))]).SelectMany(s => s);
        Assert.Contains(said, s => s.Contains(line) && !s.Contains('\\'));
    }

    [Fact]
    public void Word_fraction_does_not_run_its_numbers_together()
    {
        var body = $"<w:p>{R("Give ")}<m:oMath><m:f><m:num><m:r><m:t>1</m:t></m:r></m:num>"
            + $"<m:den><m:r><m:t>2</m:t></m:r></m:den></m:f></m:oMath>{R(" tablet")}</w:p>";

        var text = Read(Word(body));

        Assert.DoesNotContain("Give 12 tablet", text);
    }

    [Fact]
    public void Word_text_becomes_topics_in_a_pack()
    {
        var styles = "<w:style w:styleId=\"Rubrik1\"><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr></w:style>";

        var result = FileText.Read("Anatomi.DOCX", Word(Styled("Rubrik1", "Hjärtat") + P("Det slår."), styles));
        var pack = ResearchBuilder.Build("t", [result.Source!]);

        Assert.Equal("Anatomi", pack.Domains.Single().Name);
        Assert.Equal("Hjärtat", pack.Topics.Single().Name);
        Assert.Contains("Det slår.", pack.Topics.Single().Notes.ToString());
    }

    private static byte[] OldFormat(string content) =>
        [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. Encoding.Unicode.GetBytes(content)];

    [Fact]
    public void Word_old_file_asks_to_be_saved_as_docx()
    {
        var result = FileText.Read("old.doc", OldFormat("WordDocument"));

        Assert.Null(result.Source);
        Assert.Equal("It is in the old Word format: save it as .docx first.", result.Problem);
        Assert.DoesNotContain(".doc", FileText.Endings);
    }

    [Fact]
    public void Word_protected_file_says_it_has_a_password()
    {
        var result = WordText.Read("locked.docx", OldFormat("EncryptedPackage"));

        Assert.Equal("It is protected by a password.", result.Problem);
    }

    private static byte[] Zip(string name, string content)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
            writer.Write(content);
        return memory.ToArray();
    }

    public static TheoryData<string> Damage() => ["text", "cut", "other zip", "broken xml", "too deep", "entity"];

    [Theory]
    [MemberData(nameof(Damage))]
    public void Word_damaged_data_gives_a_problem(string kind)
    {
        var good = Word(P("fine"));
        var data = kind switch
        {
            "text" => Encoding.ASCII.GetBytes("this is not a zip"),
            "cut" => good[..(good.Length / 2)],
            "other zip" => Zip("hello.txt", "hello"),
            "broken xml" => Zip("word/document.xml", "<a><b></a>"),
            "too deep" => Zip("word/document.xml", string.Concat(Enumerable.Repeat("<a>", 5000)) + string.Concat(Enumerable.Repeat("</a>", 5000))),
            _ => Zip("word/document.xml", "<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>"),
        };

        var result = WordText.Read("bad.docx", data);

        Assert.Null(result.Source);
        Assert.Equal("It is damaged or is not a Word file.", result.Problem);
    }

    [Fact]
    public void Word_file_that_unpacks_to_far_too_much_is_refused()
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        using (var stream = zip.CreateEntry("word/media/big.bin", CompressionLevel.Fastest).Open())
        {
            var block = new byte[1024 * 1024];
            for (var i = 0; i <= 100; i++) stream.Write(block);
        }

        var result = WordText.Read("bomb.docx", memory.ToArray());

        Assert.Equal("It is too large to read.", result.Problem);
    }

    // ---------- PDF: table headers with a wrapped cell ----------

    private static List<Put> Cells(double y, params string[] cells) =>
        [.. cells.Select((text, i) => new Put(text, 50 + 150 * i, y)).Where(p => p.Text.Length > 0)];

    /// <summary>The text of a page, after checking that every word of it is there as many times as on the page. The
    /// page gets <see cref="Filler"/> above what is given, which is not returned.</summary>
    private static string EveryWordOnce(List<Put> page)
    {
        page = [.. Lines(Filler), .. page];
        var text = Text(PdfText.Read("t.pdf", Pdf(page)));
        static IEnumerable<string> Words(string s) =>
            s.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Trim('|', '-', '•').Length > 0).Order(StringComparer.Ordinal);
        Assert.Equal(Words(string.Join(' ', page.Select(p => p.Text))), Words(text));
        return text[(text.IndexOf(Filler[^1], StringComparison.Ordinal) + Filler[^1].Length)..].Trim();
    }

    private static List<Put> Body(double top) =>
    [
        .. Cells(top, "Heart", "Pumps", "300"), .. Cells(top - 18, "Liver", "Cleans", "1500"),
        .. Cells(top - 36, "Lung", "Breathes", "600"),
    ];

    [Fact]
    public void Pdf_header_with_a_cell_wrapped_below_is_one_row()
    {
        var text = EveryWordOnce([.. Cells(500, "Organ", "Main job", "Weight in"), .. Cells(488, "", "", "grams"), .. Body(464)]);

        Assert.Contains("| Organ | Main job | Weight in grams |\n| Heart | Pumps | 300 |\n", text);
    }

    [Fact]
    public void Pdf_header_with_several_cells_wrapped_to_three_lines_is_one_row()
    {
        var text = EveryWordOnce(
        [
            .. Cells(500, "Organ", "The job", "Weight in"), .. Cells(488, "", "it does", "grams for"),
            .. Cells(476, "", "", "adults"), .. Body(452),
        ]);

        Assert.Contains("| Organ | The job it does | Weight in grams for adults |\n| Heart | Pumps | 300 |", text);
    }

    [Fact]
    public void Pdf_header_with_the_one_line_cells_halfway_is_one_row()
    {
        var text = EveryWordOnce(
        [
            .. Cells(500, "", "", "Weight in"), .. Cells(494, "Organ", "Main job", ""), .. Cells(488, "", "", "grams"),
            .. Body(464),
        ]);

        Assert.Contains("| Organ | Main job | Weight in grams |\n| Heart | Pumps | 300 |\n", text);
    }

    [Fact]
    public void Pdf_header_wrapped_under_a_line_of_text_leaves_that_line_alone()
    {
        var text = EveryWordOnce(
        [
            .. Lines(["The organs and what they weigh."], top: 530),
            .. Cells(500, "Organ", "Main job", "Weight in"), .. Cells(488, "", "", "grams"), .. Body(464),
        ]);

        Assert.Contains("The organs and what they weigh.\n\n| Organ | Main job | Weight in grams |", text);
    }

    [Fact]
    public void Pdf_body_rows_with_wrapped_cells_are_not_joined_to_the_header()
    {
        var text = EveryWordOnce(
        [
            .. Cells(500, "Organ", "Job", "Weight"),
            .. Cells(482, "Heart", "Pumps", "300"), .. Cells(470, "", "blood", ""),
            .. Cells(446, "Liver", "Cleans", "1500"), .. Cells(434, "", "toxins", ""),
            .. Cells(410, "Lung", "Breathes", "600"),
        ]);

        // As it was read before headers were joined.
        Assert.Equal("| Organ | Job | Weight |\n| Heart | Pumps | 300 |\n\nblood\n\nLiver Cleans 1500 toxins\n\nLung Breathes 600", text);
    }

    [Fact]
    public void Pdf_table_without_a_wrapped_header_is_unchanged()
    {
        var text = EveryWordOnce([.. Cells(500, "Organ", "Job", "Weight"), .. Body(482)]);

        Assert.Equal("| Organ | Job | Weight |\n| Heart | Pumps | 300 |\n| Liver | Cleans | 1500 |\n| Lung | Breathes | 600 |", text);
    }

    [Fact]
    public void Pdf_table_with_an_empty_cell_in_its_first_row_is_unchanged()
    {
        var text = EveryWordOnce(
            [.. Cells(500, "Organ", "Job", "Weight"), .. Cells(488, "Skin", "", "4000"), .. Cells(476, "Heart", "Pumps", "300")]);

        Assert.Contains("| Organ | Job | Weight |\n", text);
        Assert.Contains("| Heart | Pumps | 300 |", text);
    }

    [Fact]
    public void Pdf_two_column_table_is_not_joined()
    {
        var text = EveryWordOnce(
        [
            .. Cells(500, "Organ", "Weight in"), .. Cells(488, "", "grams"),
            .. Cells(464, "Heart", "300"), .. Cells(450, "Liver", "1500"),
        ]);

        // As it was read before headers were joined.
        Assert.Equal("Organ Weight in grams\n\n| Heart | 300 |\n| Liver | 1500 |", text);
    }

    [Fact]
    public void Pdf_list_is_unchanged()
    {
        var text = EveryWordOnce([.. Lines(["- apples", "- pears", "- plums"], top: 560),
            .. Lines(["After the list comes more text."], top: 480)]);

        Assert.Contains("- apples\n\n- pears\n\n- plums", text);
        Assert.DoesNotContain("|", text);
    }
}
