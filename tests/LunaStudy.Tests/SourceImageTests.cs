using System.Buffers.Binary;
using System.Net;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Small images made in code, pages that show them and a web that is not there.</summary>
internal static class Pictures
{
    public static readonly string Long = string.Concat(Enumerable.Repeat("This sentence is here to be read. ", 20)).Trim();

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public static byte[] Png(int width = 400, int height = 300, string mark = "a", int length = 0)
    {
        var data = new byte[Math.Max(length, 24 + mark.Length)];
        ((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]).CopyTo(data);
        "IHDR"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        Bytes(mark).CopyTo(data, 24);
        return data;
    }

    public static byte[] Gif(int width = 400, int height = 300) =>
        [.. "GIF89a"u8, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0, 0, 0, (byte)';'];

    public static byte[] Jpg(int width = 400, int height = 300) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 2, 0xFF, 0xC0, 0, 11, 8,
        (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0, 0xFF, 0xD9,
    ];

    public static byte[] Webp(int width = 400, int height = 300)
    {
        int w = width - 1, h = height - 1;
        return [.. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0,
            (byte)w, (byte)(w >> 8), (byte)(w >> 16), (byte)h, (byte)(h >> 8), (byte)(h >> 16)];
    }

    public static string Drawing(string inside = "<rect width='10' height='10'/>", string root = "width='400' height='300'") =>
        $"<svg xmlns='http://www.w3.org/2000/svg' {root}>{inside}</svg>";

    public static string Html(string body) =>
        $"<html><head><title>A page</title></head><body><p>{Long}</p>{body}</body></html>";

    /// <summary>Answers instead of the network. Every path not listed is a picture of its own.</summary>
    public sealed class Web(string page) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        public Func<string, CancellationToken, Task<HttpResponseMessage?>>? Answer { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var address = request.RequestUri!.AbsoluteUri;
            lock (Asked) Asked.Add(address);
            if (address == "https://example.com/page") return Give(Bytes(page), "text/html; charset=utf-8");
            return (Answer is null ? null : await Answer(address, cancel)) ?? Give(Png(mark: request.RequestUri.PathAndQuery));
        }
    }

    public static HttpResponseMessage Give(byte[] data, string type = "image/png")
    {
        var content = new ByteArrayContent(data);
        content.Headers.TryAddWithoutValidation("Content-Type", type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    public static HttpResponseMessage Status(int status, string? location = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        if (location is not null) response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    public static async Task<SourceResult> Fetch(Web web, TimeSpan? imageTime = null, CancellationToken cancel = default)
    {
        using var pages = new WebPages(web) { ImageTime = imageTime ?? TimeSpan.FromSeconds(20) };
        return (await pages.FetchAsync("https://example.com/page", cancel: cancel))[0];
    }

    /// <summary>The source of a page with this body.</summary>
    public static async Task<SourceText> Page(string body) => (await Fetch(new Web(Html(body)))).Source!;

    /// <summary>The text with every image and its lines taken out.</summary>
    public static string WithoutImages(SourceText source) =>
        source.Images.Aggregate(source, (s, image) => s.Without(image)).Text;
}

/// <summary>Images from web pages, web page files and Markdown files.</summary>
public sealed class SourceImageTests : IDisposable
{
    private const int MB = 1024 * 1024;
    private static readonly string Long = Pictures.Long;
    private readonly string sandbox = Directory.CreateTempSubdirectory("lunastudy-sourceimages-").FullName;

    public void Dispose() => Directory.Delete(sandbox, true);

    // ---- What is kept and what is left out ----

    [Theory]
    [InlineData("logo")]
    [InlineData("icon")]
    [InlineData("avatar")]
    [InlineData("sprite")]
    [InlineData("emoji")]
    [InlineData("badge")]
    public async Task AWordForDecorationInClassIdOrFileNameLeavesTheImageOut(string word)
    {
        var upper = char.ToUpperInvariant(word[0]) + word[1..];
        var web = new Pictures.Web(Pictures.Html(
            $"<img src='a.png' alt='A' class='x site-{word}'><img src='b.png' alt='B' id='main{upper}'>"
            + $"<img src='/i/{word}_2.png' alt='C'><img src='d.png' alt='D' class='{word}s'>"
            + $"<picture class='{word}'><img src='e.png' alt='E'></picture>"));
        var source = (await Pictures.Fetch(web)).Source!;
        Assert.Empty(source.Images);
        Assert.Equal("https://example.com/page", Assert.Single(web.Asked));
    }

    [Theory]
    [InlineData("silicon")]
    [InlineData("lexicon")]
    [InlineData("logotherapy")]
    [InlineData("iconoclasm")]
    public async Task AWordThatOnlyHoldsSuchAWordKeepsTheImage(string word)
    {
        var source = await Pictures.Page(
            $"<img src='a.png' alt='A' class='{word}'><img src='b.png' alt='B' id='{word}'><img src='{word}.png' alt='C'>");
        Assert.Equal(3, source.Images.Count);
    }

    [Theory]
    [InlineData(99, 500, "Words", false)]
    [InlineData(500, 99, "Words", false)]
    [InlineData(100, 100, "Words", true)]
    [InlineData(199, 500, "", false)]
    [InlineData(500, 199, "", false)]
    [InlineData(200, 200, "", true)]
    [InlineData(100, 100, "", false)]
    [InlineData(0, 500, "Words", false)]
    [InlineData(-1, 500, "Words", false)]
    [InlineData(int.MaxValue, int.MaxValue, "", true)]
    public void SizesAreReadFromTheImageData(int width, int height, string description, bool kept)
    {
        Assert.Equal(kept, ImageFilter.Take(Pictures.Png(width, height), description, "x") is not null);
        if (width is > 0 and < 60000 && height is > 0 and < 60000)
            foreach (var data in new[] { Pictures.Gif(width, height), Pictures.Jpg(width, height), Pictures.Webp(width, height),
                Pictures.Bytes(Pictures.Drawing(root: $"width='{width}' height='{height}'")) })
            {
                Assert.Equal((width, height), ImageFilter.Size(data));
                Assert.Equal(kept, ImageFilter.Take(data, description, "x") is not null);
            }
    }

    [Theory]
    [InlineData("<img src='a.png' alt='A' role='presentation'>", false)]
    [InlineData("<img src='a.png' alt='A' role='none'>", false)]
    [InlineData("<img src='a.png' alt='A' role='img'>", true)]
    [InlineData("<nav><img src='a.png' alt='A'></nav>", false)]
    [InlineData("<div hidden><img src='a.png' alt='A'></div>", false)]
    [InlineData("<noscript><img src='a.png' alt='A'></noscript>", false)]
    [InlineData("<figure><img src='small.png'><figcaption>Seen here.</figcaption></figure>", true)]
    [InlineData("<img src='small.png'>", false)]
    [InlineData("<img src='small.png' title='What it is'>", true)]
    public async Task TheMarkupDecidesWhatIsFetchedAndKept(string body, bool kept)
    {
        var web = new Pictures.Web(Pictures.Html(body))
        {
            Answer = (a, _) => Task.FromResult(a.EndsWith("small.png") ? Pictures.Give(Pictures.Png(150, 150)) : null),
        };
        Assert.Equal(kept ? 1 : 0, (await Pictures.Fetch(web)).Source!.Images.Count);
    }

    [Theory]
    [InlineData("<img src='s.png' srcset='m.png 400w, l.png 1200w, n.png 800w' alt='A'>", "l.png")]
    [InlineData("<img src='s.png' srcset='m.png 1x, l.png 3x' alt='A'>", "l.png")]
    [InlineData("<img src='data:image/gif;base64,R0lGODlhAQABAAAAADs=' data-src='l.png' alt='A'>", "l.png")]
    [InlineData("<img src='s.png' data-srcset='l.png 900w' alt='A'>", "l.png")]
    [InlineData("<picture><source srcset='x.avif 2000w' type='image/avif'><source srcset='l.png 900w'><img src='s.png' alt='A'></picture>", "l.png")]
    [InlineData("<img src='s.png' srcset='/c/w_300,h_200/a.png 300w,/c/w_900,h_600/a.png 900w' alt='A'>", "c/w_900,h_600/a.png")]
    public async Task TheLargestAndTheLateImageIsTaken(string body, string asked)
    {
        var web = new Pictures.Web(Pictures.Html(body));
        var source = (await Pictures.Fetch(web)).Source!;
        Assert.Equal(["https://example.com/page", "https://example.com/" + asked], web.Asked);
        Assert.Equal("https://example.com/" + asked, Assert.Single(source.Images).Origin);
    }

    // ---- Nothing of the text is lost ----

    private const string Mixed = """
        <p>Before <img src='1.png' alt='One'> after the picture.</p>
        <h2>A heading <img src='2.png' alt='Two'> with words</h2>
        <ul><li>First <img src='3.png' alt='Three'> item</li><li><img src='4.png' alt='Four'></li><li>Last item</li></ul>
        <table><tr><th>Name</th><th>Seen</th></tr><tr><td>Cell <img src='5.png' alt='Five'> text</td><td><img src='6.png' alt='Six'></td></tr></table>
        <blockquote><p>Said <img src='7.png' alt='Seven'> so.</p></blockquote>
        <p>A <a href='/x'>linked <img src='8.png' alt='Eight'> word</a> in a sentence.</p>
        <figure><img src='9.png' alt='Nine'><figcaption>The caption of nine.</figcaption></figure>
        <dl><dt>Term <img src='10.png' alt='Ten'></dt><dd>Meaning <img src='11.png' alt='Eleven'> of it.</dd></dl>
        <p>The end of the page.</p>
        """;

    [Fact]
    public async Task ImagesDoNotCutTheTextApartAndTheTextIsAsWithoutThem()
    {
        var with = await Pictures.Page(Mixed);
        var without = await Pictures.Page(System.Text.RegularExpressions.Regex.Replace(Mixed, "<img[^>]*>", ""));
        Assert.Equal(11, with.Images.Count);
        Assert.Contains("Before after the picture.", with.Text);
        Assert.Contains("| Cell text |  |", with.Text);
        Assert.Contains("A linked word in a sentence.", with.Text);
        Assert.Equal(without.Text, Pictures.WithoutImages(with));
        Assert.Equal(without.Length, with.Length);
        foreach (var image in with.Images)
        {
            Assert.Contains($"{image.Line}\n", with.Text);
            Assert.Contains($"Image source: {image.Origin}", with.Text);
        }
    }

    [Fact]
    public async Task ACaptionStandsWithItsImageAndSource()
    {
        var source = await Pictures.Page("<figure><img src='9.png' alt='Nine'><figcaption>The caption.</figcaption></figure>");
        var image = Assert.Single(source.Images);
        Assert.Contains($"{image.Line}\n\nThe caption.\n\nImage source: https://example.com/9.png", source.Text);
    }

    [Fact]
    public async Task TheWordsOfAnImageThatIsNotKeptAndOfALongDescriptionStayInTheText()
    {
        var full = string.Join(' ', Enumerable.Range(1, 90).Select(n => $"word{n}"));
        var source = await Pictures.Page(
            $"<p>A <img src='logo.png' alt='Acme company'> sign.</p><img src='big.png' alt='{full}'>");
        Assert.Contains("A Acme company sign.", source.Text);
        Assert.True(Assert.Single(source.Images).Description.Length <= 300);
        Assert.Contains("\n\n" + full, source.Text);
    }

    [Theory]
    [InlineData("width='400' height='300'")]
    [InlineData("width='20' height='20'")]
    public async Task TheWordsOfADrawingAreInTheTextKeptOrNot(string size)
    {
        var source = await Pictures.Page($"""
            <svg {size}><title>Water cycle</title><desc>How it goes</desc><rect width='5' height='5'/>
            <text x='1'>Evaporation</text><text>H<tspan>2</tspan>O</text>
            <foreignObject><div>Rain falls</div><div>on land</div></foreignObject></svg>
            """);
        foreach (var words in new[] { "Water cycle", "How it goes", "Evaporation", "H2O", "Rain falls", "on land" })
            Assert.Contains(words, source.Text);
    }

    [Fact]
    public async Task SignsBeyondTheBasicOnesStayInAStoredDrawing()
    {
        // A mathematical x, as formula drawings have, and a smiling face.
        const string label = "\U0001D465 = 5 \U0001F600";
        var source = await Pictures.Page($"<svg width='400' height='300'><rect width='5' height='5'/><text>{label}</text></svg>");
        Assert.Contains(label, source.Text);
        Assert.Contains(label, Encoding.UTF8.GetString(Assert.Single(source.Images).Bytes));
    }

    [Fact]
    public async Task TheSameImageTwiceIsStoredOnceWithBothDescriptions()
    {
        var web = new Pictures.Web(Pictures.Html("<img src='a.png' alt='The first'><p>Between.</p><img src='b.png' alt='The second'>"))
        {
            Answer = (_, _) => Task.FromResult<HttpResponseMessage?>(Pictures.Give(Pictures.Png())),
        };
        var source = (await Pictures.Fetch(web)).Source!;
        var image = Assert.Single(source.Images);
        Assert.Contains($"![The first]({image.File})", source.Text);
        Assert.Contains($"![The second]({image.File})", source.Text);
        var bare = source.Without(image);
        Assert.DoesNotContain("Image source", bare.Text);
        Assert.DoesNotContain("images/", bare.Text);
        Assert.Equal($"{Long}\n\nBetween.", bare.Text);
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(9, 2, false)]
    public async Task AnImageIsAskedForOnceMoreWhenTheConnectionIsDropped(int drops, int asked, bool comes)
    {
        var web = new Pictures.Web(Pictures.Html("<img src='a.png' alt='A chart'>"))
        {
            Answer = (_, _) => drops-- > 0 ? throw new HttpRequestException("Dropped") : Task.FromResult<HttpResponseMessage?>(null),
        };
        var result = await Pictures.Fetch(web);
        Assert.Equal(comes ? 1 : 0, result.Source!.Images.Count);
        Assert.Equal(comes ? null : "1 image could not be fetched or shown.", result.Note);
        Assert.Equal(asked, web.Asked.Count(a => a.EndsWith("a.png")));
    }

    [Fact]
    public async Task AnImageThatIsNotThereIsAskedForOnce()
    {
        var web = new Pictures.Web(Pictures.Html("<img src='a.png' alt='A chart'>"))
        {
            Answer = (_, _) => Task.FromResult<HttpResponseMessage?>(Pictures.Status(404)),
        };
        Assert.Equal("1 image could not be fetched or shown.", (await Pictures.Fetch(web)).Note);
        Assert.Single(web.Asked, a => a.EndsWith("a.png"));
    }

    // ---- The user's own files ----

    private static SourceResult Read(string name, string content, params (string Name, byte[] Data)[] images) =>
        FileText.Read(name, Pictures.Bytes(content), images.ToDictionary(i => i.Name, i => i.Data, StringComparer.OrdinalIgnoreCase));

    private static string Data(byte[] image) => "data:image/png;base64," + Convert.ToBase64String(image);

    [Fact]
    public void AWebPageFileUsesPickedAndInnerImagesAndCountsTheRest()
    {
        var page = Pictures.Html(
            $"<img src='pics/My%20Chart.PNG' alt='Picked'><img src='{Data(Pictures.Png(mark: "in"))}' alt='Inside'>"
            + "<img src='https://example.com/far.png' alt='Far away'><img src='gone.png' alt='Missing'>");
        var result = Read("page.html", page, ("my chart.png", Pictures.Png(mark: "picked")));
        Assert.Equal(["Picked", "Inside"], result.Source!.Images.Select(i => i.Description));
        Assert.All(result.Source.Images, i => Assert.Equal("page.html", i.Origin));
        Assert.Contains("2 images are not included", result.Note);
        Assert.Contains("Far away", result.Source.Text);

        var alone = FileText.Read("page.html", Pictures.Bytes(page));
        Assert.Equal("Inside", Assert.Single(alone.Source!.Images).Description);
        Assert.Contains("3 images are not included", alone.Note);
    }

    [Fact]
    public void AMarkdownFileUsesPickedAndInnerImagesAndKeepsOtherLines()
    {
        var text = $"{Long}\n\n![Picked](img/a.png \"Title\")\n\n![Inside]({Data(Pictures.Png(mark: "in"))})\n\n![Far](https://example.com/f.png)\n\nThe end.";
        var result = Read("notes.md", text, ("a.png", Pictures.Png(mark: "a")));
        Assert.Equal(["Picked", "Inside"], result.Source!.Images.Select(i => i.Description));
        Assert.Contains("![Far](https://example.com/f.png)", result.Source.Text);
        Assert.DoesNotContain("base64", result.Source.Text);
        Assert.Contains("1 image is not included", result.Note);
        Assert.Equal($"{Long}\n\n![Far](https://example.com/f.png)\n\nThe end.", Pictures.WithoutImages(result.Source));
    }

    [Theory]
    [InlineData("See ![A chart](chart.png) here.")]
    [InlineData("- ![A chart](chart.png)")]
    [InlineData("[![A chart](chart.png)](https://example.com/big)")]
    [InlineData("![A chart](chart.png) ![Another](chart.png)")]
    public void AMarkdownImageThatIsNotAloneOnItsLineIsNotLostWithoutAWord(string line)
    {
        var result = Read("notes.md", $"{Long}\n\n{line}", ("chart.png", Pictures.Png()));
        Assert.True(result.Source!.Images.Count == 1 || result.Note is not null,
            $"Not included and no note. Text ends with: {result.Source.Text[^line.Length..]}");
    }

    [Fact]
    public void AnImageInsideAMarkdownSentenceDoesNotBecomeAVeryLongText()
    {
        var data = Data(Pictures.Png(length: 30_000));
        var result = Read("notes.md", $"{Long}\n\nA sign ![dot]({data}) in a sentence.");
        Assert.True(result.Source!.Length < 2000, $"{result.Source.Length} characters of text");
    }

    [Theory]
    [InlineData("chart.html", "<img src='chart.png' alt='A chart'>", true)]
    [InlineData("chart.html", "<img src='chart.png' alt='A chart'>", false)]
    [InlineData("chart.md", "![A chart](chart.png)", true)]
    [InlineData("chart.md", "![A chart](chart.png)", false)]
    public void APickedImageThatIsTooLargeOrDamagedIsToldAbout(string name, string shown, bool tooLarge)
    {
        var data = tooLarge ? Pictures.Png(length: 10 * MB + 1) : Pictures.Bytes("not an image");
        var result = Read(name, name.EndsWith("md") ? $"{Long}\n\n{shown}" : Pictures.Html(shown), ("chart.png", data));
        Assert.Empty(result.Source!.Images);
        Assert.True(result.Note is not null, $"{data.Length} bytes left out without a note");
    }

    // ---- The draft ----

    private static (string, byte[]) Picked(string name, byte[] data) => (name, data);

    [Theory]
    [InlineData("before")]
    [InlineData("together")]
    [InlineData("after")]
    public async Task ImageFilesCanComeBeforeWithOrAfterThePageAndGoAgain(string when)
    {
        var page = Picked("page.html", Pictures.Bytes(Pictures.Html("<h2>Charts</h2><p>Words.</p><img src='c.png' alt='Chart'>")));
        var chart = Picked("c.png", Pictures.Png());
        var spare = Picked("spare.png", Pictures.Png(mark: "spare"));
        var draft = new ResearchDraft();
        using var pages = new WebPages(new Pictures.Web(""));
        if (when == "before") draft.AddFiles([chart, spare]);
        draft.AddFiles(when == "together" ? [page, chart, spare] : [page]);
        await draft.ReadAsync(pages);
        if (when == "after") draft.AddFiles([chart, spare]);

        var source = Assert.Single(draft.Sources);
        Assert.Single(source.Images);
        Assert.Null(source.Result!.Note);
        Assert.Equal(["spare.png"], draft.UnusedImageFiles);

        draft.RemoveImageFile("c.png");
        Assert.Empty(source.Images);
        Assert.Contains("1 image is not included", source.Result!.Note);
        draft.AddFiles([chart]);
        Assert.Single(source.Images);
    }

    [Fact]
    public async Task TakingAnImageAwayKeepsTheTicksAndPartsAndPackAgree()
    {
        var page = "<html><body><h2>One</h2><p>" + Long + "</p><img src='c.png' alt='Chart'><h2>Two</h2><p>" + Long
            + "</p><h2>Drawn</h2><svg width='400' height='300'><rect width='5' height='5'/><text>Label</text></svg></body></html>";
        var draft = new ResearchDraft();
        using var pages = new WebPages(new Pictures.Web(""));
        draft.AddFiles([Picked("page.html", Pictures.Bytes(page)), Picked("c.png", Pictures.Png())]);
        await draft.ReadAsync(pages);
        var source = draft.Sources[0];
        source.Parts[1].Ticked = false;
        var drawing = source.Images.Single(i => i.File.EndsWith(".svg"));
        draft.RemoveImage(source, source.Images.Single(i => i.File.EndsWith(".png")));

        Assert.Equal([true, false, true], source.Parts.Select(p => p.Ticked));
        Assert.Equal(drawing, Assert.Single(source.Images));
        var built = ResearchBuilder.BuildChosen("T", draft.Chosen);
        Assert.Equal(["One", "Two", "Drawn"], built.Pack.Topics.Select(t => t.Name));
        Assert.Equal(["Two"], built.LeftOut);
        Assert.Equal(1, built.Pack.ImageCount);
        draft.RemoveImage(source, drawing);
        Assert.Empty(source.Images);
        Assert.DoesNotContain("Image source", source.Result!.Source!.Text);
        Assert.DoesNotContain("Label", source.Result.Source.Text);
    }

    // ---- The pack ----

    private static IEnumerable<string> Statements(Pack pack) => pack.Topics
        .SelectMany(t => StatementSplitter.Split(NoteChunker.Split(t.Notes.ToString(), 6000)))
        .SelectMany(s => s);

    private static void NoImageLines(Pack pack) =>
        Assert.DoesNotContain(Statements(pack), s => s.Contains("Image source:") || s.Contains("Text in the image:")
            || s.Contains("images/"));

    [Fact]
    public async Task ImageCaptionTextAndSourceAreTogetherAfterAZipRoundTrip()
    {
        var source = await Pictures.Page(Mixed
            + "<h2>Drawn</h2><p>Around it.</p><svg width='400' height='300'><title>Cycle</title><rect width='5' height='5'/><text>Label</text></svg>");
        var pack = ResearchBuilder.Build("Pictures", [source]);
        var (extension, zip) = PackFile.Write(pack);
        Assert.Equal(".zip", extension);
        var library = new PackLibrary(Path.Combine(sandbox, "none"), Path.Combine(sandbox, "in"));
        library.Import("Pictures.zip", zip);
        var loaded = Assert.Single(library.Load());

        Assert.Empty(loaded.Warnings);
        Assert.Equal(source.Images.Count, loaded.ImageCount);
        foreach (var image in loaded.AllImages)
            Assert.Equal(source.Images.Single(i => i.File == image.File).Bytes, loaded.ReadImage(image)!.Bytes);
        var notes = string.Join('\n', loaded.Topics.Select(t => t.Notes.ToString())).ReplaceLineEndings("\n");
        var nine = source.Images.Single(i => i.Description == "Nine");
        Assert.Contains($"{nine.Line}\n\nThe caption of nine.\n\n{nine.SourceLine}", notes);
        Assert.Contains("Text in the image: Cycle; Label", notes);
        NoImageLines(loaded);
        // The same statements as for the page without the images themselves.
        var bare = source.Images.Aggregate(source, (s, i) => s.Without(i));
        Assert.Equal(Statements(ResearchBuilder.Build("Pictures", [bare])), Statements(loaded));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(1500)]
    public async Task TheWordsOfABigDrawingNeverBecomeStatementsOrCountedText(int labels)
    {
        var words = string.Concat(Enumerable.Range(1, labels).Select(n => $"<text>Label {n}</text>"));
        var source = await Pictures.Page($"<svg width='400' height='300'><rect width='5' height='5'/>{words}</svg>");
        var pack = ResearchBuilder.Build("Big", [source]);
        Assert.DoesNotContain(Statements(pack), s => s.Contains("Label "));
        Assert.Equal(Long.Length, ResearchBuilder.Parts(source).Sum(p => p.Characters));
        Assert.Equal(Long.Length, source.Length);
    }

    [Fact]
    public void OverTheLimitTheLargestImagesAreLeftOutAndItIsSaid()
    {
        var images = Enumerable.Range(0, 11)
            .Select(n => ImageFilter.Take(Pictures.Png(mark: $"{n}", length: 10 * MB - n * 1000), $"Image {n}", "o")!)
            .ToList();
        var text = Long + "\n\n" + string.Join("\n\n", images.Select(i => $"{i.Line}\n{i.SourceLine}"));
        var built = ResearchBuilder.BuildChosen("Heavy",
            [(new SourceText("Heavy", "o", text) { Images = images }, new HashSet<int>())]);

        Assert.StartsWith("2 images were left out, the largest first", built.Note);
        Assert.Equal(9, built.Pack.ImageCount);
        var notes = string.Concat(built.Pack.Topics.Select(t => t.Notes.ToString()));
        Assert.Contains("[Image: Image 0]", notes);
        Assert.Contains("[Image: Image 1]", notes);
        NoImageLines(built.Pack);
        var (_, zip) = PackFile.Write(built.Pack);
        var library = new PackLibrary(Path.Combine(sandbox, "none"), Path.Combine(sandbox, "in"));
        Assert.Equal(9, library.Prepare("Heavy.zip", zip).Pack.ImageCount);
    }
}
