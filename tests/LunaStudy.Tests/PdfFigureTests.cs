using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Which parts of a page are drawn as figures, with PDF files made in code and a drawer that only records
/// what it is asked for.</summary>
public class PdfFigureTests
{
    private static readonly string[] Filler =
    [
        "The heart is a muscle that pumps blood through the whole body every minute.",
        "The lungs take up oxygen from the air and give off carbon dioxide again.",
        "The kidneys clean the blood and decide how much water the body will keep.",
        "The liver stores sugar and breaks down most of the medicines we swallow.",
        "The stomach mixes food with acid before it is passed on to the intestines.",
    ];

    private const string LineGraph = "150 300 m 150 500 l S 150 300 m 450 300 l S "
        + "150 310 m 160 330 l 180 380 l 200 360 l 220 390 l 240 370 l 260 350 l 290 420 l 310 400 l 330 450 l "
        + "360 430 l 390 470 l 430 490 l S\n";

    private sealed class Drawer : IPdfDrawer
    {
        public List<(int Page, PagePart Part, int Width)> Asked { get; } = [];
        public TimeSpan Time { get; init; } = TimeSpan.FromSeconds(60);
        public TimeSpan Slow { get; init; }
        public bool Fails { get; init; }
        public Action? Drawing { get; init; }

        public IPdfPages? Open(byte[] data, CancellationToken cancel) => new Pages(this);

        private sealed class Pages(Drawer drawer) : IPdfPages
        {
            public byte[]? Png(int page, PagePart part, int width, CancellationToken cancel)
            {
                drawer.Asked.Add((page, part, width));
                drawer.Drawing?.Invoke();
                Thread.Sleep(drawer.Slow);
                return drawer.Fails ? null : Picture(200 + drawer.Asked.Count);
            }

            public void Dispose() { }
        }
    }

    private static byte[] Picture(int width)
    {
        var rows = new MemoryStream();
        using (var zlib = new ZLibStream(rows, CompressionLevel.Fastest, true))
            zlib.Write(new byte[(1 + 3 * width) * 200]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), 200);
        (header[8], header[9]) = (8, 2);
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            .. Chunk("IHDR", header), .. Chunk("IDAT", rows.ToArray()), .. Chunk("IEND", [])];

        static byte[] Chunk(string type, byte[] data)
        {
            var chunk = new byte[data.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
            Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
            data.CopyTo(chunk, 8);
            return chunk;
        }
    }

    private static string Text(double x, double y, string text) =>
        string.Create(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 1 0 0 1 {x} {y} Tm ({text}) Tj ET\n");

    private static string Body => string.Concat(Filler.Select((line, i) => Text(50, 780 - 14 * i, line)));

    private static byte[] Pdf(string content, string page = "", string font = "/BaseFont /Helvetica")
    {
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] {page} /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            $"<< /Type /Font /Subtype /Type1 {font} >>",
        ];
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

    private static SourceResult Read(byte[] data, IPdfDrawer drawer) => PdfText.Read("doc.pdf", data, drawer);

    /// <summary>Whether the part holds a point, given in PDF units on the whole page.</summary>
    private static bool Holds(PagePart part, double x, double y) =>
        x >= part.Left * 595 && x <= (part.Left + part.Width) * 595
        && 842 - y >= part.Top * 842 && 842 - y <= (part.Top + part.Height) * 842;

    [Fact]
    public void Line_graph_is_drawn_with_its_labels_and_named_by_its_caption()
    {
        var content = Body + LineGraph + Text(250, 285, "Time in days") + Text(130, 500, "Max")
            + Text(200, 260, "Figure 1: A test graph.");
        var drawer = new Drawer();

        var result = Read(Pdf(content), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        Assert.True(Holds(part, 133, 502) && Holds(part, 450, 300) && Holds(part, 255, 287));
        Assert.False(Holds(part, 60, 730));
        Assert.Equal("Figure 1: A test graph.", Assert.Single(result.Source!.Images).Description);
        Assert.Null(result.Note);
        Assert.Equal(PdfText.Read("doc.pdf", Pdf(content)).Source!.Text,
            result.Source.Text.Replace($"{result.Source.Images[0].Line}\n{result.Source.Images[0].SourceLine}\n\n", ""));
    }

    [Fact]
    public void Graph_under_a_table_called_a_figure_keeps_its_own_caption()
    {
        // As in OpenIntro Statistics: a table of counts with a "Figure" caption, and a graph right under it.
        var content = Body
            + "100 660 m 500 660 l S 100 642 m 500 642 l S 100 624 m 500 624 l S\n"
            + Text(105, 648, "Rate") + Text(200, 648, "5-7") + Text(300, 648, "7-10") + Text(400, 648, "10-12")
            + Text(105, 630, "Count") + Text(200, 630, "11") + Text(300, 630, "15") + Text(400, 630, "8")
            + Text(200, 605, "Figure 1: Counts for the binned data.")
            + LineGraph + Text(250, 285, "Interest rate")
            + Text(200, 260, "Figure 2: A histogram of the data.");

        var result = Read(Pdf(content), new Drawer());

        Assert.Equal("Figure 2: A histogram of the data.", Assert.Single(result.Source!.Images).Description);
    }

    [Fact]
    public void Scatter_graph_of_dots_is_drawn()
    {
        var content = new StringBuilder(Body + "60 300 m 460 300 l S 60 300 m 60 600 l S\n");
        for (var i = 0; i < 40; i++)
        {
            double x = 70 + 9 * i, y = 310 + 6 * i;
            content.Append(string.Create(CultureInfo.InvariantCulture,
                $"{x + 3} {y} m {x + 3} {y + 2} {x + 2} {y + 3} {x} {y + 3} c {x - 2} {y + 3} {x - 3} {y + 2} {x - 3} {y} c f\n"));
        }
        var drawer = new Drawer();

        Read(Pdf(content.ToString()), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        Assert.True(Holds(part, 60, 600) && Holds(part, 460, 300));
    }

    [Fact]
    public void Boxes_with_arrows_are_drawn()
    {
        var content = Body + "100 400 100 50 re S 300 400 100 50 re S 200 425 m 290 425 l S 290 420 m 300 425 l 290 430 l f\n"
            + Text(130, 422, "Heart") + Text(330, 422, "Lungs");
        var drawer = new Drawer();

        Read(Pdf(content), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        Assert.True(Holds(part, 100, 450) && Holds(part, 400, 400));
    }

    [Fact]
    public void Two_panels_with_one_caption_are_one_figure()
    {
        const string panel = "0 0 m 0 100 l S 0 0 m 120 0 l S 0 10 m 30 60 l 60 40 l 120 90 l S";
        var content = Body + $"q 1 0 0 1 80 400 cm {panel} Q q 1 0 0 1 330 400 cm {panel} Q\n"
            + Text(130, 385, "(a)") + Text(380, 385, "(b)") + Text(150, 360, "Figure 2: Two panels.");
        var drawer = new Drawer();

        Read(Pdf(content), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        Assert.True(Holds(part, 80, 500) && Holds(part, 450, 400));
    }

    [Fact]
    public void Figure_in_a_column_does_not_take_the_other_column()
    {
        var content = new StringBuilder();
        for (var i = 0; i < 40; i++) content.Append(Text(320, 780 - 14 * i, "Words of the right column run on and on here."));
        for (var i = 0; i < 8; i++) content.Append(Text(50, 780 - 14 * i, "Words of the left column run on and on here."));
        content.Append("60 450 m 60 600 l S 60 450 m 250 450 l S 60 460 m 90 500 l 130 480 l 170 560 l 250 590 l S\n");
        content.Append(Text(90, 420, "Figure 3: In one column."));
        var drawer = new Drawer();

        Read(Pdf(content.ToString()), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        Assert.True((part.Left + part.Width) * 595 < 315);
    }

    [Fact]
    public void Table_underline_and_frame_around_text_are_no_figures()
    {
        var table = new StringBuilder();
        for (var row = 0; row <= 5; row++) table.Append($"60 {400 + 20 * row} m 420 {400 + 20 * row} l S\n");
        for (var column = 0; column <= 4; column++) table.Append($"{60 + 90 * column} 400 m {60 + 90 * column} 500 l S\n");
        var drawer = new Drawer();

        var result = Read(Pdf(Body + table + "50 778 m 300 778 l S 40 712 500 82 re S\n"), drawer);

        Assert.Empty(drawer.Asked);
        Assert.Null(result.Note);
    }

    [Theory]
    [InlineData("/Rotate 90", "0 1 -1 0 595 0 cm\n", 842, 595)]
    [InlineData("/CropBox [50 100 545 800]", "", 495, 700)]
    public void Part_is_of_the_page_as_it_is_shown(string page, string turn, double width, double height)
    {
        var drawer = new Drawer();

        Read(Pdf(turn + "150 200 m 150 400 l S 150 200 m 450 200 l S 150 210 m 160 230 l 180 280 l 200 260 l 220 290 l "
            + "240 270 l 260 250 l 290 320 l 310 300 l 330 350 l 360 330 l 390 370 l 430 390 l S\n", page), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        // The crop box starts 50 to the right of and 100 above the corner of the page.
        var (x, y) = turn.Length > 0 ? (0.0, 0.0) : (50.0, 100.0);
        Assert.Equal((150 - 3 - x) / width, part.Left, 2);
        Assert.Equal((height - (400 + 3 - y)) / height, part.Top, 2);
        Assert.Equal(306 / width, part.Width, 2);
        Assert.Equal(206 / height, part.Height, 2);
    }

    [Fact]
    public void Slow_drawing_is_given_up_and_the_text_stays()
    {
        var result = Read(Pdf(Body + LineGraph),
            new Drawer { Time = TimeSpan.FromMilliseconds(100), Slow = TimeSpan.FromSeconds(2) });

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.Empty(result.Source.Images);
        Assert.StartsWith("1 figure is not included: drawing took too long.", result.Note);
    }

    [Fact]
    public void Failing_drawer_is_told_of_and_the_text_stays()
    {
        var result = Read(Pdf(Body + LineGraph), new Drawer { Fails = true });

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.StartsWith("1 figure could not be drawn and is not included.", result.Note);
    }

    [Fact]
    public void Drawing_can_be_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        var drawer = new Drawer { Drawing = cancel.Cancel, Slow = TimeSpan.FromSeconds(2) };

        Assert.ThrowsAny<OperationCanceledException>(
            () => FileText.Read("doc.pdf", Pdf(Body + LineGraph), null, drawer, cancel.Token));
    }

    [Fact]
    public void File_without_figures_gives_the_same_text_with_a_drawer()
    {
        var drawer = new Drawer();

        var result = Read(Pdf(Body), drawer);

        Assert.Empty(drawer.Asked);
        Assert.Equal(PdfText.Read("doc.pdf", Pdf(Body)).Source!.Text, result.Source!.Text);
    }

    [Fact]
    public void Title_of_an_upright_axis_is_drawn_whole()
    {
        // As in files from LaTeX, whose fonts often do not say how tall their letters are.
        var font = "/BaseFont /Custom /FirstChar 32 /LastChar 126 /Widths [" + string.Join(' ', Enumerable.Repeat(600, 95))
            + "] /FontDescriptor << /Type /FontDescriptor /FontName /Custom /Flags 32 /FontBBox [0 0 0 0] "
            + "/ItalicAngle 0 /Ascent 0 /Descent 0 /CapHeight 0 /StemV 80 >>";
        // Written from below and up, as beside most graphs: the letters stand to the left of where they are set.
        var content = Body + LineGraph + "BT /F1 10 Tf 0 1 -1 0 130 360 Tm (Amount in tons) Tj ET\n";
        var drawer = new Drawer();

        Read(Pdf(content, font: font), drawer);

        var part = Assert.Single(drawer.Asked).Part;
        // Letters of 10 points stand about 7 to the left of x = 130.
        Assert.True(Holds(part, 123, 380), $"The part starts {part.Left * 595:0} from the left, the letters at 123.");
    }

    [Fact]
    public void Page_full_of_lines_across_it_is_looked_through_quickly()
    {
        // The time grows with the square: 100 000 lines take half a minute, half of where the whole file is given up.
        var content = new StringBuilder(Body);
        for (var i = 0; i < 12_000; i++)
            content.Append(string.Create(CultureInfo.InvariantCulture, $"0 {i * 0.07:0.###} m 595 {i * 0.07:0.###} l S\n"));
        var data = Pdf(content.ToString());
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = Read(data, new Drawer());

        Assert.Contains(Filler[^1], result.Source!.Text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.5), $"It took {clock.Elapsed.TotalSeconds:0.0} seconds.");
    }

    private sealed class Answers(Func<int, byte[]?>? png) : IPdfDrawer
    {
        public List<int> Widths { get; } = [];

        public IPdfPages? Open(byte[] data, CancellationToken cancel) =>
            png is null ? throw new InvalidOperationException("Cannot be drawn.") : new Pages(this, png);

        private sealed class Pages(Answers drawer, Func<int, byte[]?> png) : IPdfPages
        {
            public byte[]? Png(int page, PagePart part, int width, CancellationToken cancel)
            {
                drawer.Widths.Add(width);
                return png(width);
            }

            public void Dispose() { }
        }
    }

    [Fact]
    public void File_that_the_drawer_cannot_open_is_read_as_without_one()
    {
        var data = Pdf(Body + LineGraph);
        var without = PdfText.Read("doc.pdf", data);

        var result = Read(data, new Answers(null));

        Assert.Equal(without.Source!.Text, result.Source!.Text);
        Assert.Equal(without.Note, result.Note);
    }

    [Fact]
    public void Part_that_is_drawn_blank_is_left_out_without_a_word()
    {
        var result = Read(Pdf(Body + LineGraph), new Answers(_ => []));

        Assert.Empty(result.Source!.Images);
        Assert.Null(result.Note);
    }

    [Fact]
    public void Too_large_drawing_is_drawn_again_at_half_the_width()
    {
        var drawer = new Answers(_ => new byte[PackFile.MaxImageBytes + 1]);

        var result = Read(Pdf(Body + LineGraph), drawer);

        Assert.Equal([drawer.Widths[0], drawer.Widths[0] / 2], drawer.Widths);
        Assert.Empty(result.Source!.Images);
        Assert.StartsWith("1 figure could not be drawn and is not included.", result.Note);
    }

    [Fact]
    public void Cut_off_file_gives_the_same_with_a_drawer()
    {
        var whole = Pdf(Body + LineGraph);
        foreach (var part in new[] { 1, 2, 4, 9 })
        {
            var data = whole[..(whole.Length * part / 10)];
            var without = PdfText.Read("doc.pdf", data);
            var result = Read(data, new Drawer());

            Assert.Equal(without.Problem, result.Problem);
        }
    }
}
