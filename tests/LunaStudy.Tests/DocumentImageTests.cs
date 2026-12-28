using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using LunaStudy.Core;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LunaStudy.Tests;

public class DocumentImageTests
{
    private static readonly string[] Filler =
    [
        "The heart is a muscle that pumps blood through the whole body every minute.",
        "The lungs take up oxygen from the air and give off carbon dioxide again.",
        "The kidneys clean the blood and decide how much water the body will keep.",
        "The liver stores sugar and breaks down most of the medicines we swallow.",
        "The stomach mixes food with acid before it is passed on to the intestines.",
    ];

    // ---------- Images ----------

    private static byte[] Png(int width, int height, byte shade = 0)
    {
        var rows = new MemoryStream();
        using (var zlib = new ZLibStream(rows, CompressionLevel.Fastest, true))
            for (var y = 0; y < height; y++)
            {
                var row = new byte[1 + 3 * width];
                Array.Fill(row, shade, 1, 3 * width);
                zlib.Write(row);
            }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 2);
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            .. Chunk("IHDR", header), .. Chunk("IDAT", rows.ToArray()), .. Chunk("IEND", [])];

        static byte[] Chunk(string type, byte[] data)
        {
            byte[] named = [.. Encoding.ASCII.GetBytes(type), .. data];
            var crc = uint.MaxValue;
            foreach (var b in named)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
            }
            var chunk = new byte[named.Length + 8];
            BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
            named.CopyTo(chunk, 4);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), ~crc);
            return chunk;
        }
    }

    /// <summary>Only the header of a JPEG, which is all that is looked at.</summary>
    private static byte[] Jpg(int width, int height) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        0xFF, 0xC0, 0x00, 0x11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width,
        3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF, 0xD9,
    ];

    // ---------- PDF ----------

    private sealed class Pdf
    {
        private readonly PdfDocumentBuilder builder = new();
        private readonly PdfDocumentBuilder.AddedFont font;

        public Pdf() => font = builder.AddStandard14Font(Standard14Font.Helvetica);

        public PdfPageBuilder Page(double top = 800, params string[] lines)
        {
            var page = builder.AddPage(595, 842);
            Write(page, top, lines);
            return page;
        }

        public void Write(PdfPageBuilder page, double top, params string[] lines)
        {
            for (var i = 0; i < lines.Length; i++) page.AddText(lines[i], 10, new PdfPoint(50, top - 14 * i), font);
        }

        public byte[] Build() => builder.Build();
    }

    private static PdfRectangle At(double bottom, double width = 200, double height = 150, double left = 50) =>
        new(left, bottom, left + width, bottom + height);

    private static SourceResult Read(Pdf pdf) => PdfText.Read("doc.pdf", pdf.Build());

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    private static int At(SourceResult result, string part)
    {
        var at = result.Source!.Text.IndexOf(part, StringComparison.Ordinal);
        Assert.True(at >= 0, $"Missing: {part}\n{result.Source.Text}");
        return at;
    }

    [Fact]
    public void Pdf_png_and_jpg_are_kept_in_their_places()
    {
        var pdf = new Pdf();
        var page = pdf.Page(800, Filler);
        page.AddPng(Png(300, 220), At(500));
        pdf.Write(page, 450, "Between the two pictures there is this line.");
        page.AddJpeg(Jpg(300, 220), At(200));
        pdf.Write(page, 150, "And this line comes after both of them.");

        var result = Read(pdf);

        Assert.Equal(2, result.Source!.Images.Count);
        Assert.EndsWith(".png", result.Source.Images[0].File);
        Assert.EndsWith(".jpg", result.Source.Images[1].File);
        var first = result.Source.Images[0];
        Assert.Equal("Image from page 1", first.Description);
        Assert.Contains($"\n\n{first.Line}\n{first.SourceLine}\n\n", result.Source.Text);
        Assert.True(At(result, Filler[^1]) < At(result, first.Line));
        Assert.True(At(result, first.Line) < At(result, "Between the two"));
        Assert.True(At(result, "Between the two") < At(result, result.Source.Images[1].Line));
        Assert.True(At(result, result.Source.Images[1].Line) < At(result, "comes after both"));
        Assert.Null(result.Note);
    }

    [Fact]
    public void Pdf_image_above_all_text_of_a_page_does_not_cut_a_paragraph_going_on()
    {
        var pdf = new Pdf();
        pdf.Page(800, [.. Filler, "This sentence goes on over"]);
        var second = pdf.Page(500, "to the next page and ends here.");
        second.AddPng(Png(300, 220), At(600));

        var result = Read(pdf);

        Assert.True(At(result, "goes on over to the next page and ends here.") < At(result, result.Source!.Images[0].Line));
    }

    [Fact]
    public void Pdf_image_on_every_page_and_small_icons_are_left_out()
    {
        var pdf = new Pdf();
        for (var i = 0; i < 4; i++)
        {
            var page = pdf.Page(800, Filler);
            page.AddPng(Png(300, 120, 7), At(20, 150, 60));
            page.AddPng(Png(40, 40, 9), At(300, 40, 40));
            if (i == 1) page.AddPng(Png(300, 220), At(450));
        }

        var result = Read(pdf);

        Assert.Single(result.Source!.Images);
        Assert.Equal("Image from page 2", result.Source.Images[0].Description);
        Assert.Equal(1, Count(result.Source.Text, "!["));
        Assert.Null(result.Note);
    }

    [Fact]
    public void Pdf_picture_of_a_whole_scanned_page_is_counted_and_not_kept()
    {
        var pdf = new Pdf();
        pdf.Page(800, Filler).AddPng(Png(600, 850), new PdfRectangle(0, 0, 595, 842));

        var result = Read(pdf);

        Assert.Empty(result.Source!.Images);
        Assert.Equal("1 scanned page: only its text is kept, not the picture of the page.", result.Note);
    }

    [Fact]
    public void Pdf_with_little_text_is_taken_for_its_image_and_one_with_none_is_not()
    {
        var little = new Pdf();
        little.Page(800, "Figure 1: Sales per month.").AddPng(Png(300, 220), At(500));
        var scan = new Pdf();
        for (var i = 0; i < 3; i++) scan.Page().AddPng(Png(600, 850, (byte)(i * 40)), new PdfRectangle(0, 0, 595, 842));

        Assert.Single(Read(little).Source!.Images);
        var none = Read(scan);
        Assert.Null(none.Source);
        Assert.Equal("It contains only pictures of text.", none.Problem);
    }

    [Fact]
    public void Pdf_keeps_the_first_300_images_and_says_that_the_number_is_the_reason()
    {
        var pdf = new Pdf();
        pdf.Page(800, Filler);
        for (var i = 0; i < 302; i++) pdf.Page(800, $"Page of picture {i}.").AddJpeg(Jpg(300 + i, 220), At(500));

        var result = Read(pdf);

        Assert.Equal(300, result.Source!.Images.Count);
        Assert.Equal("Image from page 2", result.Source.Images[0].Description);
        Assert.Equal("Image from page 301", result.Source.Images[^1].Description);
        Assert.Contains("2 pictures are not included: at most 300 from one file.", result.Note);
    }

    [Fact]
    public void Pdf_reading_stops_when_it_is_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var pdf = new Pdf();
        pdf.Page(800, Filler);
        Assert.Throws<OperationCanceledException>(() => PdfText.Read("doc.pdf", pdf.Build(), cancel: cancelled.Token));
    }

    [Fact]
    public void Pdf_picture_in_strips_is_counted_once()
    {
        var pdf = new Pdf();
        var page = pdf.Page(800, Filler);
        for (var i = 0; i < 5; i++) page.AddPng(Png(300, 40, (byte)i), At(300 + 30 * i, 225, 30));

        var result = Read(pdf);

        Assert.Empty(result.Source!.Images);
        Assert.StartsWith("1 picture is stored in pieces and is not included.", result.Note);
    }

    [Fact]
    public void Pdf_graph_drawn_as_lines_is_told_of_and_tables_and_rules_are_not()
    {
        var plain = new Pdf();
        var table = plain.Page(800, Filler);
        for (var i = 0; i < 6; i++)
        {
            table.DrawLine(new PdfPoint(50, 300 + 20 * i), new PdfPoint(450, 300 + 20 * i));
            table.DrawLine(new PdfPoint(50 + 80 * i, 300), new PdfPoint(50 + 80 * i, 400));
            table.DrawRectangle(new PdfPoint(50 + 80 * i, 200), 80, 20, 1, true);
        }
        Assert.Null(Read(plain).Note);

        var pdf = new Pdf();
        var graph = pdf.Page(800, Filler);
        for (var i = 0; i < 20; i++)
            graph.DrawLine(new PdfPoint(60 + 15 * i, 300 + 7 * (i % 5)), new PdfPoint(75 + 15 * i, 300 + 7 * ((i + 1) % 5) + 30));
        var bars = pdf.Page(800, Filler);
        for (var i = 0; i < 5; i++) bars.DrawRectangle(new PdfPoint(80 + 50 * i, 300), 30, 40 + 25 * i, 1, true);

        var note = Read(pdf).Note;

        Assert.StartsWith("About 2 pages have graphs or drawings made of lines, which are not included.", note);
        Assert.Contains(".md or .html", note);
    }

    /// <summary>A page with text and one image in a format that cannot be turned into another.</summary>
    [Fact]
    public void Pdf_image_that_cannot_be_read_is_counted_and_the_text_stays()
    {
        var content = string.Concat(Filler.Select((line, i) => $"BT /F1 10 Tf 1 0 0 1 50 {700 - 14 * i} Tm ({line}) Tj ET\n"))
            + "q 200 0 0 150 50 300 cm /Im1 Do Q\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> /XObject << /Im1 6 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /XObject /Subtype /Image /Width 300 /Height 200 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /JPXDecode /Length 4 >>\nstream\nJPX!\nendstream",
        ];
        var file = new StringBuilder("%PDF-1.5\n");
        var offsets = new List<int>();
        foreach (var (i, body) in objects.Index())
        {
            offsets.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{body}\nendobj\n");
        }
        var xref = file.Length;
        file.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append($"{offset:D10} 00000 n \n");
        file.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        var result = PdfText.Read("j.pdf", Encoding.Latin1.GetBytes(file.ToString()));

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.Empty(result.Source.Images);
        Assert.StartsWith("1 picture could not be read and is not included.", result.Note);
    }

    // ---------- Word ----------

    private const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" "
        + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" "
        + "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" "
        + "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" "
        + "xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" "
        + "xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" "
        + "xmlns:v=\"urn:schemas-microsoft-com:vml\"";

    [Theory]
    [InlineData("Figure 2. The water cycle")]
    [InlineData("Figure 2")]
    public void Word_typed_figure_caption_keeps_the_picture_above_it(string caption)
    {
        // Too small to be kept when nothing is said of it.
        static byte[] File(string under) => Word($"<w:p>{Image("a")}</w:p>{under}",
            main => Picture(main, "a", Png(150, 150)));

        Assert.Empty(Read(File("")).Source!.Images);
        Assert.Single(Read(File(P(caption))).Source!.Images);
    }

    [Theory]
    [InlineData("http://www.example.invalid/images/spacer.gif")]
    [InlineData(@"K:\projects\pictures\nature.jpg")]
    [InlineData("tomcat.png")]
    public void Word_description_that_is_only_an_address_or_file_name_is_dropped(string description)
    {
        var result = Read(Word($"<w:p>{Image("a", description)}</w:p>", main => Picture(main, "a", Png(300, 220))));

        Assert.Single(result.Source!.Images);
        Assert.DoesNotContain(description, result.Source.Text);
    }

    [Fact]
    public void Word_caption_describes_a_picture_that_has_no_description_of_its_own()
    {
        var file = Word($"<w:p>{Image("a")}</w:p>{P("Figure 1: Sales per month.")}<w:p>{Image("b", "Own words")}</w:p>{P("Figure 2: Costs.")}",
            main =>
            {
                Picture(main, "a", Png(300, 220));
                Picture(main, "b", Png(320, 220));
            });

        // Two short lines are little text, but the pictures are worth taking.
        Assert.Equal(["Figure 1: Sales per month.", "Own words"], Read(file).Source!.Images.Select(i => i.Description));
    }

    private static void Fill(OpenXmlPart part, string xml)
    {
        using var stream = part.GetStream(FileMode.Create);
        stream.Write(Encoding.UTF8.GetBytes(xml));
    }

    private static void Picture(OpenXmlPart owner, string id, byte[] data, string type = "image/png")
    {
        var part = owner is MainDocumentPart main ? main.AddNewPart<ImagePart>(type, id) : ((HeaderPart)owner).AddNewPart<ImagePart>(type, id);
        part.FeedData(new MemoryStream(data));
    }

    private static byte[] Word(string body, Action<MainDocumentPart>? parts = null)
    {
        var memory = new MemoryStream();
        using (var document = WordprocessingDocument.Create(memory, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var filler = string.Concat(Filler.Select(P));
            Fill(main, $"<w:document {Namespaces}><w:body>{body}{filler}</w:body></w:document>");
            parts?.Invoke(main);
        }
        return memory.ToArray();
    }

    private static string R(string text) => $"<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string P(string text) => $"<w:p>{R(text)}</w:p>";

    private static string Drawing(string content, string alt = "") =>
        $"<w:r><w:drawing><wp:inline><wp:docPr id=\"1\" name=\"Picture 1\" descr=\"{alt}\"/>"
        + $"<a:graphic><a:graphicData>{content}</a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";

    private static string Image(string id, string alt = "", string attribute = "embed") =>
        Drawing($"<pic:pic><pic:blipFill><a:blip r:{attribute}=\"{id}\"/></pic:blipFill></pic:pic>", alt);

    private static SourceResult Read(byte[] data) => WordText.Read("doc.docx", data);

    [Fact]
    public void Word_png_and_jpg_follow_the_paragraph_they_are_in()
    {
        var data = Word($"<w:p>{R("Before the picture, ")}{Image("p1", "The heart")}{R("and after it.")}</w:p>"
            + $"<w:p>{Image("p2")}</w:p>" + P("Last."),
            main =>
            {
                Picture(main, "p1", Png(300, 220));
                Picture(main, "p2", Jpg(300, 220), "image/jpeg");
            });

        var result = Read(data);

        var images = result.Source!.Images;
        Assert.Equal(2, images.Count);
        Assert.Equal("The heart", images[0].Description);
        Assert.Equal("Image", images[1].Description);
        Assert.EndsWith(".jpg", images[1].File);
        Assert.StartsWith($"Before the picture, and after it.\n\n{images[0].Line}\nImage source: doc.docx\n\n"
            + $"{images[1].Line}\nImage source: doc.docx\n\nLast.", result.Source.Text);
        Assert.Null(result.Note);
    }

    [Fact]
    public void Word_picture_in_a_table_follows_the_table_and_one_in_a_footnote_follows_it()
    {
        var table = $"<w:tbl><w:tr><w:tc><w:p>{R("cell")}{Image("p1")}</w:p></w:tc><w:tc>{P("other")}</w:tc></w:tr></w:tbl>";
        var data = Word(table + $"<w:p>{R("claim")}<w:r><w:footnoteReference w:id=\"1\"/></w:r></w:p>", main =>
        {
            Picture(main, "p1", Png(300, 220));
            var notes = main.AddNewPart<FootnotesPart>();
            var part = notes.AddNewPart<ImagePart>("image/png", "f1");
            part.FeedData(new MemoryStream(Png(300, 220, 5)));
            Fill(notes, $"<w:footnotes {Namespaces}><w:footnote w:id=\"1\"><w:p>{R("note text")}{Image("f1")}</w:p></w:footnote></w:footnotes>");
        });

        var result = Read(data);

        var images = result.Source!.Images;
        Assert.Equal(2, images.Count);
        Assert.StartsWith($"| cell | other |\n\n{images[0].Line}\n{images[0].SourceLine}\n\nclaim\n\n"
            + $"Footnote: note text\n\n{images[1].Line}\n", result.Source.Text);
    }

    [Fact]
    public void Word_alternative_text_is_never_lost()
    {
        var longText = string.Join(' ', Enumerable.Repeat("valve", 80));
        var data = Word($"<w:p>{Image("small", "A tiny sign")}</w:p><w:p>{Image("big", longText)}</w:p>"
            + $"<w:p>{Image("gone", "A linked one", "link")}</w:p>",
            main =>
            {
                Picture(main, "small", Png(40, 40));
                Picture(main, "big", Png(300, 220));
                main.AddExternalRelationship("http://schemas.openxmlformats.org/officeDocument/2006/relationships/image",
                    new Uri("https://example.invalid/a.png"), "gone");
                var header = main.AddNewPart<HeaderPart>();
                Picture(header, "h1", Png(300, 220, 3));
                Fill(header, $"<w:hdr {Namespaces}><w:p>{Image("h1", "School crest")}</w:p></w:hdr>");
            });

        var result = Read(data);

        Assert.Single(result.Source!.Images);
        var text = result.Source.Text;
        Assert.Contains("[Image: A tiny sign]", text);
        Assert.Contains($"[Image: {longText}]", text);
        Assert.Contains("[Image: A linked one]", text);
        Assert.Contains("[Image: School crest]", text);
        Assert.Equal("1 linked picture is not included: it is not inside the file.", result.Note);
    }

    [Fact]
    public void Word_old_vector_picture_is_counted()
    {
        var data = Word($"<w:p><w:r><w:pict><v:shape alt=\"A formula\"><v:imagedata r:id=\"w1\"/></v:shape></w:pict></w:r></w:p>",
            main => Picture(main, "w1", [1, 2, 3], "image/x-wmf"));

        var result = Read(data);

        Assert.Contains("[Image: A formula]", result.Source!.Text);
        Assert.StartsWith("1 old EMF or WMF picture is not included.", result.Note);
    }

    [Fact]
    public void Word_chart_gives_its_text_and_numbers_and_a_note()
    {
        static string Rich(string text) => $"<c:title><c:tx><c:rich><a:p><a:r><a:t>{text}</a:t></a:r></a:p></c:rich></c:tx></c:title>";
        static string Cache(string kind, params string[] values) =>
            $"<c:{kind}Ref><c:{kind}Cache>{string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"))}</c:{kind}Cache></c:{kind}Ref>";
        var data = Word($"<w:p>{R("See the chart.")}{Drawing("<c:chart r:id=\"c1\"/>")}</w:p>", main =>
            Fill(main.AddNewPart<ChartPart>("c1"), $"<c:chartSpace {Namespaces}><c:chart>{Rich("Pulse at rest")}<c:plotArea><c:barChart>"
                + $"<c:ser><c:tx>{Cache("str", "Beats")}</c:tx><c:cat>{Cache("str", "Child", "Adult")}</c:cat>"
                + $"<c:val>{Cache("num", "100", "70.000000000000014")}</c:val></c:ser></c:barChart>"
                + $"<c:catAx>{Rich("Age")}</c:catAx><c:valAx>{Rich("Per minute")}</c:valAx></c:plotArea></c:chart></c:chartSpace>"));

        var result = Read(data);

        Assert.StartsWith("See the chart.\n\nChart: Pulse at rest\n\nAxis titles: Age; Per minute\n\n"
            + "| Age | Beats |\n|---|---|\n| Child | 100 |\n| Adult | 70 |\n\n", result.Source!.Text);
        Assert.StartsWith("1 chart is not drawn: only its text and numbers are included.", result.Note);
    }

    [Fact]
    public void Word_smartart_text_is_read()
    {
        static string Point(string text, string type = "") =>
            $"<dgm:pt {type}><dgm:t><a:p><a:r><a:t>{text}</a:t></a:r></a:p></dgm:t></dgm:pt>";
        var data = Word($"<w:p>{Drawing("<dgm:relIds r:dm=\"d1\"/>")}</w:p>", main =>
            Fill(main.AddNewPart<DiagramDataPart>("d1"), $"<dgm:dataModel {Namespaces}><dgm:ptLst>"
                + Point("LAYOUT", "type=\"pres\"") + Point("Inhale") + Point("Exhale") + "</dgm:ptLst></dgm:dataModel>"));

        var result = Read(data);

        Assert.StartsWith("SmartArt:\n- Inhale\n- Exhale\n\n", result.Source!.Text);
        Assert.StartsWith("1 SmartArt figure is not drawn: only its text is included.", result.Note);
    }

    [Fact]
    public void Word_damaged_picture_does_not_spoil_the_text()
    {
        var data = Word($"<w:p>{R("text")}{Image("bad")}{Image("nowhere")}</w:p>", main => Picture(main, "bad", [1, 2, 3]));

        var result = Read(data);

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.Empty(result.Source.Images);
        Assert.NotNull(result.Note);
    }
}
