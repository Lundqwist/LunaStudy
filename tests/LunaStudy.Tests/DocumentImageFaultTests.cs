using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>What real PDF and Word files showed about their images and graphs, made again in code.</summary>
public class DocumentImageFaultTests
{
    private static readonly string[] Filler =
    [
        "The heart is a muscle that pumps blood through the whole body every minute.",
        "The lungs take up oxygen from the air and give off carbon dioxide again.",
        "The kidneys clean the blood and decide how much water the body will keep.",
        "The liver stores sugar and breaks down most of the medicines we swallow.",
        "The stomach mixes food with acid before it is passed on to the intestines.",
    ];

    private static byte[] Png(int width, int height)
    {
        var rows = new MemoryStream();
        using (var zlib = new ZLibStream(rows, CompressionLevel.Fastest, true))
            zlib.Write(new byte[(1 + 3 * width) * height]);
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

    // ---------- PDF, written by hand so that any drawing and image dictionary can be made ----------

    /// <summary>One page with the filler text, then what is drawn, and perhaps a JPEG named Im1.</summary>
    private static byte[] Pdf(string drawn, byte[]? jpeg = null, string colors = "/DeviceRGB")
    {
        var content = string.Concat(Filler.Select((line, i) => $"BT /F1 10 Tf 1 0 0 1 50 {780 - 14 * i} Tm ({line}) Tj ET\n"))
            + drawn;
        var image = jpeg is null ? "" : " /XObject << /Im1 6 0 R >>";
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >>{image} >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];
        if (jpeg is not null)
            objects.Add($"<< /Type /XObject /Subtype /Image /Width 300 /Height 220 /ColorSpace {colors} /BitsPerComponent 8 "
                + $"/Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n{Encoding.Latin1.GetString(jpeg)}\nendstream");

        var file = new StringBuilder("%PDF-1.5\n");
        var offsets = new List<int>();
        foreach (var (i, body) in objects.Index())
        {
            offsets.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{body}\nendobj\n");
        }
        var xref = file.Length;
        file.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append($"{offset:D10} 00000 n \n");
        file.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    private static string N(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private const string Shown = "q 300 0 0 220 50 300 cm /Im1 Do Q\n";

    private static SourceResult ReadPdf(byte[] data) => PdfText.Read("doc.pdf", data);

    /// <summary>A circle of the size of a point in a graph.</summary>
    private static string Dot(double x, double y)
    {
        const double r = 3, k = 1.66;
        return N($"{x + r} {y} m {x + r} {y + k} {x + k} {y + r} {x} {y + r} c {x - k} {y + r} {x - r} {y + k} {x - r} {y} c ")
            + N($"{x - r} {y - k} {x - k} {y - r} {x} {y - r} c {x + k} {y - r} {x + r} {y - k} {x + r} {y} c f\n");
    }

    [Fact]
    public void Pdf_table_with_mitred_borders_is_not_told_of_as_a_graph()
    {
        // As PDF files made from web pages draw them: each side of each cell is a thin filled shape with slanted ends.
        var table = new StringBuilder();
        for (var row = 0; row < 5; row++)
            for (var column = 0; column <= 4; column++)
            {
                double x = 60 + 90 * column, y = 400 + 20 * row;
                table.Append(N($"{x} {y} m {x + 0.75} {y + 0.75} l {x + 0.75} {y + 19.25} l {x} {y + 20} l f\n"));
            }

        var result = ReadPdf(Pdf(table.ToString()));

        Assert.Null(result.Note);
    }

    [Fact]
    public void Pdf_scatter_graph_of_dots_is_told_of()
    {
        var graph = new StringBuilder("60 300 m 460 300 l S 60 300 m 60 600 l S\n");
        for (var i = 0; i < 60; i++) graph.Append(Dot(70 + 6 * i, 310 + 4 * i + 11 * (i % 4)));

        var result = ReadPdf(Pdf(graph.ToString()));

        Assert.Contains("graphs or drawings made of lines", result.Note ?? "");
    }

    [Fact]
    public void Pdf_jpeg_that_the_page_shows_inverted_is_not_kept_as_it_is_without_a_word()
    {
        var jpeg = Jpg(300, 220);

        var result = ReadPdf(Pdf(Shown, jpeg, "/DeviceRGB /Decode [1 0 1 0 1 0]"));

        var asStored = result.Source!.Images.Any(image => image.Bytes.SequenceEqual(jpeg));
        Assert.False(asStored && result.Note is null, "The stored bytes are shown, though the page inverts them.");
    }

    [Fact]
    public void Pdf_jpeg_with_four_colours_is_told_of_and_the_text_stays()
    {
        var result = ReadPdf(Pdf(Shown, Jpg(300, 220), "/DeviceCMYK"));

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.Empty(result.Source.Images);
        Assert.StartsWith("1 picture could not be read and is not included.", result.Note);
    }

    [Fact]
    public void Pdf_low_banner_without_a_caption_is_left_out_as_in_word_and_web_pages()
    {
        var result = ReadPdf(Pdf("q 480 0 0 90 50 300 cm /Im1 Do Q\n", Jpg(640, 120)));

        Assert.Empty(result.Source!.Images);
    }

    [Fact]
    public void Pdf_cut_off_or_with_changed_bytes_never_throws()
    {
        var whole = Pdf(Shown, Jpg(300, 220));

        Damage(whole, ReadPdf);
    }

    // ---------- Word ----------

    private const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" "
        + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" "
        + "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" "
        + "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" "
        + "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" "
        + "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" "
        + "xmlns:v=\"urn:schemas-microsoft-com:vml\"";

    private static byte[] Word(string body, params (string Id, byte[] Data)[] pictures)
    {
        var memory = new MemoryStream();
        using (var document = WordprocessingDocument.Create(memory, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var filler = string.Concat(Filler.Select(P));
            using (var stream = main.GetStream(FileMode.Create))
                stream.Write(Encoding.UTF8.GetBytes($"<w:document {Namespaces}><w:body>{body}{filler}</w:body></w:document>"));
            foreach (var (id, data) in pictures)
                main.AddNewPart<ImagePart>("image/png", id).FeedData(new MemoryStream(data));
        }
        return memory.ToArray();
    }

    private static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";

    private static string Drawing(string id) =>
        "<w:drawing><wp:inline><wp:docPr id=\"1\" name=\"Picture 1\"/><a:graphic><a:graphicData>"
        + $"<pic:pic><pic:blipFill><a:blip r:embed=\"{id}\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing>";

    private static SourceResult ReadWord(byte[] data) => WordText.Read("doc.docx", data);

    [Fact]
    public void Word_picture_stored_in_a_new_and_an_old_way_comes_once()
    {
        var both = $"<w:p><w:r><mc:AlternateContent><mc:Choice Requires=\"wps\">{Drawing("new")}</mc:Choice>"
            + "<mc:Fallback><w:pict><v:shape><v:imagedata r:id=\"old\"/></v:shape></w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>";

        var result = ReadWord(Word(both, ("new", Png(300, 220)), ("old", Png(300, 221))));

        Assert.Single(result.Source!.Images);
        Assert.Null(result.Note);
    }

    [Fact]
    public void Word_text_is_the_same_with_pictures_apart_from_their_lines()
    {
        var with = ReadWord(Word($"{P("Before.")}<w:p><w:r><w:t>Beside it.</w:t></w:r><w:r>{Drawing("p1")}</w:r></w:p>{P("After.")}",
            ("p1", Png(300, 220))));
        var without = ReadWord(Word(P("Before.") + P("Beside it.") + P("After.")));

        var image = Assert.Single(with.Source!.Images);
        Assert.Equal(without.Source!.Text, with.Source.Text.Replace($"\n\n{image.Line}\n{image.SourceLine}", ""));
    }

    [Fact]
    public void Word_cut_off_or_with_changed_bytes_never_throws()
    {
        var whole = Word($"<w:p><w:r>{Drawing("p1")}</w:r></w:p>", ("p1", Png(300, 220)));

        Damage(whole, ReadWord);
    }

    /// <summary>Reads the file cut off at many places and with bytes changed. Each must end in a text or a problem.
    /// </summary>
    private static void Damage(byte[] whole, Func<byte[], SourceResult> read)
    {
        var random = new Random(63);
        var files = new List<byte[]>();
        for (var i = 0; i < 20; i++) files.Add(whole[..(whole.Length * i / 20)]);
        for (var i = 0; i < 100; i++)
        {
            var copy = (byte[])whole.Clone();
            for (var n = 0; n <= i % 10; n++) copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
            files.Add(copy);
        }

        foreach (var file in files)
        {
            var result = read(file);
            Assert.True(result.Source is not null || result.Problem is not null);
            Assert.NotEqual("It takes too long to read.", result.Problem);
        }
    }
}
