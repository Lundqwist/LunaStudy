using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class FileTextTests
{
    private const string Swedish = "Räksmörgås på Öland är ÅÄÖ.";
    private static readonly string Long = string.Join("\n", Enumerable.Repeat(Swedish, 20));

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static Encoding Windows1252 => CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private static SourceText Source(SourceResult result)
    {
        Assert.Null(result.Problem);
        return Assert.IsType<SourceText>(result.Source);
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData("notes.markdown")]
    [InlineData("notes.txt")]
    [InlineData("NOTES.MD")]
    [InlineData("Notes.Txt")]
    public void TextAndMarkdownAreUsedAsTheyAre(string name)
    {
        var text = $"# Heading\n\n<p>not a tag here</p>\n\n{Long}";
        var source = Source(FileText.Read(name, Utf8(text)));
        Assert.Equal(text, source.Text);
        Assert.Equal(name[..name.LastIndexOf('.')], source.Name);
        Assert.Equal(name, source.Origin);
    }

    [Theory]
    [InlineData("page.html")]
    [InlineData("page.htm")]
    [InlineData("PAGE.HTML")]
    public void HtmlFilesGiveTheirReadableTextAndTitle(string name)
    {
        var html = $"<title>My page</title><nav>Menu</nav><p>{Swedish.Replace("å", "&aring;")}</p><p>{Long}</p>";
        var source = Source(FileText.Read(name, Utf8(html)));
        Assert.Equal("My page", source.Name);
        Assert.Equal(name, source.Origin);
        Assert.StartsWith(Swedish, source.Text);
        Assert.DoesNotContain("Menu", source.Text);
        Assert.DoesNotContain("<p>", source.Text);
    }

    [Fact]
    public void AnHtmlFileWithoutATitleIsNamedByTheFile() =>
        Assert.Equal("My page", Source(FileText.Read("My page.html", Utf8($"<p>{Long}</p>"))).Name);

    public static TheoryData<string> Marked => ["utf-8", "utf-16", "utf-16BE", "utf-32"];

    [Theory]
    [MemberData(nameof(Marked))]
    public void AByteOrderMarkIsFollowedAndNotKept(string set)
    {
        var encoding = Encoding.GetEncoding(set);
        var preamble = set == "utf-8" ? Encoding.UTF8.GetPreamble() : encoding.GetPreamble();
        Assert.NotEmpty(preamble);
        Assert.Equal(Long, Source(FileText.Read("a.txt", [.. preamble, .. encoding.GetBytes(Long)])).Text);
    }

    [Fact]
    public void Utf8WithoutAMarkIsRead() => Assert.Equal(Long, Source(FileText.Read("a.txt", Utf8(Long))).Text);

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.md")]
    [InlineData("a.html")]
    public void AnOldSwedishFileIsReadAsWindows1252(string name)
    {
        var text = Long + "\n– “citat” €";
        var content = name.EndsWith("html") ? $"<pre>{text}</pre>" : text;
        Assert.Contains(text, Source(FileText.Read(name, Windows1252.GetBytes(content))).Text);
    }

    [Fact]
    public void AnHtmlFileFollowsItsOwnCharacterSetFirst()
    {
        // The bytes are also valid UTF-8, so only the page's own word tells them apart.
        var html = $"<meta charset='windows-1252'><p>{Long}</p><p>Ã©</p>";
        Assert.EndsWith("Ã©", Source(FileText.Read("a.html", Windows1252.GetBytes(html))).Text);
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.html")]
    [InlineData("a.pdf")]
    [InlineData("a.docx")]
    [InlineData("a.doc")]
    public void AnEmptyFileIsAProblem(string name)
    {
        var result = FileText.Read(name, []);
        Assert.Null(result.Source);
        Assert.Equal(name, result.Origin);
        Assert.Contains("empty or could not be read", result.Problem);
    }

    [Theory]
    [InlineData("a.rtf")]
    [InlineData("a.pptx")]
    [InlineData("a.txt.exe")]
    [InlineData("noending")]
    [InlineData("")]
    public void AnUnknownTypeListsTheTypesThatCanBeRead(string name)
    {
        var result = FileText.Read(name, Utf8(Long));
        Assert.Null(result.Source);
        Assert.Equal(name, result.Origin);
        Assert.Contains("cannot be read", result.Problem);
        foreach (var ending in FileText.Endings) Assert.Contains(ending, result.Problem);
    }

    [Fact]
    public void TheEndingsAreThoseThatCanBeReadAndNotDoc() =>
        Assert.Equal([".docx", ".htm", ".html", ".markdown", ".md", ".pdf", ".txt"],
            FileText.Endings.Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("a.pdf", "not a PDF file")]
    [InlineData("A.PDF", "not a PDF file")]
    [InlineData("a.docx", "not a Word file")]
    [InlineData("A.Docx", "not a Word file")]
    public void PdfAndWordFilesGoToTheirOwnReader(string name, string said)
    {
        // Plain text, which a text reader would accept.
        var result = FileText.Read(name, Utf8(Long));
        Assert.Null(result.Source);
        Assert.Equal(name, result.Origin);
        Assert.Contains(said, result.Problem);
    }

    [Theory]
    [InlineData("old.doc")]
    [InlineData("OLD.DOC")]
    public void AnOldWordFileSaysToSaveItAsDocx(string name)
    {
        byte[] data = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[600]];
        var result = FileText.Read(name, data);
        Assert.Equal(name, result.Origin);
        Assert.Contains("save it as .docx first", result.Problem);
    }

    [Theory]
    [InlineData(299, false)]
    [InlineData(300, true)]
    public void FewerThan300LettersIsAlmostNoText(int letters, bool read)
    {
        var result = FileText.Read("a.txt", Utf8(string.Join(" \n", new string('a', letters).ToCharArray())));
        Assert.Equal(read, result.Source is not null);
        if (!read) Assert.Contains("almost no text", result.Problem);
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.html")]
    public void RubbishIsAResultAndNotACrash(string name)
    {
        var data = new byte[100_000];
        new Random(1).NextBytes(data);
        var result = FileText.Read(name, data);
        Assert.Equal(name, result.Origin);
        Assert.True(result.Source is not null || result.Problem is not null);
    }

    [Fact]
    public void AVeryLargeFileIsReadInFull()
    {
        var text = new string('a', 20_000_000) + "the end";
        Assert.Equal(text, Source(FileText.Read("big.txt", Utf8(text))).Text);
    }

    [Fact]
    public void ABadFileDoesNotStopTheNextAndNoBytesAreChanged()
    {
        var good = Utf8(Long);
        var bad = Utf8("PK this is not a zip");
        var results = new[] { ("bad.docx", bad), ("good.txt", good) }.Select(f => FileText.Read(f.Item1, f.Item2)).ToList();
        Assert.NotNull(results[0].Problem);
        Assert.Equal(Long, results[1].Source!.Text);
        Assert.Equal(Utf8(Long), good);
    }

    [Fact]
    public void AnHtmlFileThatNamesACharacterSetNotAllowedHereIsStillRead() =>
        Assert.Contains(Swedish, Source(FileText.Read("a.html", Utf8($"<meta charset=utf-7><p>{Long}</p>"))).Text);
}
