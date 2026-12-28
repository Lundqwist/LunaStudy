using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using LunaStudy.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LunaStudy.Tests;

public class WebPagesTests
{
    private const int Limit = 10 * 1024 * 1024;
    private static readonly string Long = string.Concat(Enumerable.Repeat("This sentence is here to be read. ", 20)).Trim();

    /// <summary>Answers instead of the network, and remembers what was asked for.</summary>
    private sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        public List<Dictionary<string, string>> Headers { get; } = [];

        public Fake(Func<string, HttpResponseMessage> answer)
            : this((request, _) => Task.FromResult(answer(request.RequestUri!.AbsoluteUri))) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            Headers.Add(request.Headers.ToDictionary(h => h.Key, h => string.Join(" ", h.Value)));
            Assert.Equal(HttpMethod.Get, request.Method);
            return answer(request, cancel);
        }
    }

    private static HttpResponseMessage Answer(byte[] data, string? type, int status = 200, bool length = true)
    {
        HttpContent content = length ? new ByteArrayContent(data) : new StreamContent(new NoLength(data));
        if (type is not null) content.Headers.TryAddWithoutValidation("Content-Type", type);
        return new HttpResponseMessage((HttpStatusCode)status) { Content = content };
    }

    private static HttpResponseMessage Text(string text = "", string? type = "text/plain; charset=utf-8", int status = 200) =>
        Answer(Encoding.UTF8.GetBytes(text.Length > 0 ? text : Long), type, status);

    private static HttpResponseMessage Sent(string? to, int status = 302)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        if (to is not null) response.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static async Task<IReadOnlyList<SourceResult>> Fetch(Fake fake, string addresses)
    {
        using var pages = new WebPages(fake);
        return await pages.FetchAsync(addresses);
    }

    private static async Task<SourceResult> One(Func<string, HttpResponseMessage> answer, string address = "https://example.com/a") =>
        Assert.Single(await Fetch(new Fake(answer), address));

    private static void Problem(SourceResult result, string part)
    {
        Assert.Null(result.Source);
        Assert.Contains(part, result.Problem);
    }

    // Addresses

    [Theory]
    [InlineData("example.com/a", "https://example.com/a")]
    [InlineData("  example.com/a  ", "https://example.com/a")]
    [InlineData("//example.com/a", "https://example.com/a")]
    [InlineData("example.com:8080/a", "https://example.com:8080/a")]
    [InlineData("localhost:5000", "https://localhost:5000/")]
    [InlineData("HTTP://Example.com/a", "http://example.com/a")]
    [InlineData("https://sv.wikipedia.org/wiki/Öland", "https://sv.wikipedia.org/wiki/%C3%96land")]
    public async Task AnAddressIsUnderstood(string given, string asked)
    {
        var fake = new Fake(_ => Text());
        var result = Assert.Single(await Fetch(fake, given));
        Assert.Equal(asked, Assert.Single(fake.Asked));
        Assert.NotNull(result.Source);
    }

    [Theory]
    [InlineData("ftp://example.com/a")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"C:\notes\a.txt")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<p>x</p>")]
    [InlineData("not an address at all")]
    [InlineData("https://")]
    public async Task WhatIsNotAWebAddressIsNeverAskedFor(string given)
    {
        var fake = new Fake(_ => Text());
        var result = Assert.Single(await Fetch(fake, given));
        Problem(result, "not a web address");
        Assert.Equal(given, result.Origin);
        Assert.Empty(fake.Asked);
    }

    [Fact]
    public async Task AnEnormousAddressIsAResultAndNotACrash()
    {
        var address = "https://example.com/" + new string('a', 200_000);
        Assert.Equal(address, Assert.Single(await Fetch(new Fake(_ => Text()), address)).Origin);
    }

    [Fact]
    public async Task EmptyLinesGiveNothing() =>
        Assert.Empty(await Fetch(new Fake(_ => Text()), "  \r\n\n\t\n"));

    [Fact]
    public async Task EachPageIsFetchedOnceAndAPlaceInItIsNotAnotherPage()
    {
        var fake = new Fake(_ => Text());
        var results = await Fetch(fake, "example.com/a#top\r\nhttps://EXAMPLE.com/a\nhttps://example.com/a#end\n"
            + "https://example.com/a?page=2\nhttps://example.com/A\nftp://x\nftp://x");
        Assert.Equal(["https://example.com/a", "https://example.com/a?page=2", "https://example.com/A"],
            fake.Asked.Select(a => a.Split('#')[0]));
        Assert.Equal(["https://example.com/a#top", "https://example.com/a?page=2", "https://example.com/A", "ftp://x"],
            results.Select(r => r.Origin));
    }

    [Fact]
    public async Task GoodAndBadComeBackInTheOrderGivenWithProgress()
    {
        var fake = new Fake((request, _) => request.RequestUri!.Host switch
        {
            "gone.se" => Task.FromResult(Text(status: 404)),
            "down.se" => Task.FromException<HttpResponseMessage>(new HttpRequestException("no such host")),
            "odd.se" => Task.FromException<HttpResponseMessage>(new InvalidOperationException("an error of its own")),
            _ => Task.FromResult(Text()),
        });
        var seen = new List<(int, int)>();
        using var pages = new WebPages(fake);
        var results = await pages.FetchAsync("first.se\ngone.se\nftp://x\ndown.se\nodd.se\nlast.se", new Seen(seen));

        Assert.Equal(["https://first.se", "https://gone.se", "ftp://x", "https://down.se", "https://odd.se", "https://last.se"],
            results.Select(r => r.Origin));
        Assert.Equal([true, false, false, false, false, true], results.Select(r => r.Source is not null));
        Assert.Contains("not found", results[1].Problem);
        Assert.Contains("not a web address", results[2].Problem);
        Assert.Equal("The page did not answer.", results[3].Problem);
        Assert.Equal("The page did not answer.", results[4].Problem);
        Assert.Equal([(1, 6), (2, 6), (3, 6), (4, 6), (5, 6), (6, 6)], seen);
    }

    // What is sent

    [Fact]
    public async Task OnlyTheNameOfTheAppIsSentAndNoCookieOrRefererComesBack()
    {
        var fake = new Fake(address =>
        {
            if (!address.EndsWith("/a")) return Text();
            var sent = Sent("/b");
            sent.Headers.Add("Set-Cookie", "id=123");
            return sent;
        });
        await Fetch(fake, "example.com/a\nexample.com/c");

        Assert.Equal(3, fake.Headers.Count);
        Assert.All(fake.Headers, headers =>
        {
            Assert.Equal(["Accept", "User-Agent"], headers.Keys.Order());
            Assert.Equal("LunaStudy", headers["User-Agent"]);
        });
    }

    [Fact]
    public void TheRealHandlerKeepsNoCookiesAndFollowsNothingItself()
    {
        using var pages = new WebPages();
        var client = typeof(WebPages).GetField("http", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pages)!;
        var handler = Assert.IsType<HttpClientHandler>(
            typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(client));
        Assert.False(handler.UseCookies);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseDefaultCredentials);
        Assert.Null(handler.Credentials);
    }

    // Redirects

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task ARedirectIsFollowedAndTheOriginIsTheAddressGiven(int status)
    {
        var fake = new Fake(address => address.EndsWith("/old") ? Sent("/new/page", status) : Text());
        var result = Assert.Single(await Fetch(fake, "example.com/old"));
        Assert.Equal(["https://example.com/old", "https://example.com/new/page"], fake.Asked);
        Assert.Equal("https://example.com/old", result.Origin);
        Assert.Equal("https://example.com/old", result.Source!.Origin);
    }

    [Theory]
    [InlineData("next", "https://example.com/dir/next")]
    [InlineData("../up", "https://example.com/up")]
    [InlineData("?page=2", "https://example.com/dir/old?page=2")]
    [InlineData("//other.org/x", "https://other.org/x")]
    public async Task ARelativeRedirectIsTakenFromThePageThatSentIt(string location, string expected)
    {
        var fake = new Fake(address => address.EndsWith("/dir/old") ? Sent(location) : Text());
        await Fetch(fake, "example.com/dir/old");
        Assert.Equal(expected, fake.Asked[^1]);
    }

    [Fact]
    public async Task FromHttpOnToHttpsIsFollowed()
    {
        var fake = new Fake(address => address.StartsWith("http:") ? Sent("https://example.com/a", 301) : Text());
        Assert.NotNull(Assert.Single(await Fetch(fake, "http://example.com/a")).Source);
        Assert.Equal(2, fake.Asked.Count);
    }

    [Theory]
    [InlineData("http://example.com/a")]
    [InlineData("ftp://example.com/a")]
    [InlineData("file:///C:/secret.txt")]
    public async Task ARedirectAwayFromHttpsOrTheWebIsRefused(string to)
    {
        var fake = new Fake(_ => Sent(to));
        Problem(Assert.Single(await Fetch(fake, "https://example.com/a")), "not allowed");
        Assert.Single(fake.Asked);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public async Task TenRedirectsAreFollowedAndNoMore(int redirects, bool read)
    {
        var count = 0;
        var fake = new Fake(_ => count++ < redirects ? Sent($"/step{count}") : Text());
        var result = Assert.Single(await Fetch(fake, "example.com"));
        if (read) Assert.NotNull(result.Source);
        else Problem(result, "too many times");
    }

    [Fact]
    public async Task APageThatSendsOnToItselfForEverEnds()
    {
        var fake = new Fake(address => Sent(address));
        Problem(Assert.Single(await Fetch(fake, "example.com")), "too many times");
        Assert.Equal(11, fake.Asked.Count);
    }

    [Fact]
    public async Task ARedirectWithoutAnAddressIsAProblem() => Problem(await One(_ => Sent(null)), "302");

    [Theory]
    [InlineData("/login")]
    [InlineData("/users/sign_in?next=%2Fa")]
    [InlineData("https://login.example.com/")]
    [InlineData("https://sso.example.org/start")]
    [InlineData("/account/logga-in")]
    public async Task SentOnToALoginPageMeansItNeedsALogin(string to) =>
        Problem(await One(address => address.EndsWith("/article") ? Sent(to) : Text(), "example.com/article"), "needs a login");

    [Fact]
    public async Task APageTheUserAskedForIsReadThoughItsAddressSaysLogin() =>
        Assert.NotNull((await One(_ => Text(), "example.com/login")).Source);

    [Theory]
    [InlineData("/blog/what-is-sso-and-why")]
    [InlineData("/guides/the-login-process-explained")]
    public async Task AnArticleAboutLoginThatOneIsSentOnToIsRead(string to) =>
        Assert.NotNull((await One(address => address.EndsWith("/p/12") ? Sent(to, 301) : Text(), "example.com/p/12")).Source);

    // Problems

    [Theory]
    [InlineData(401, "needs a login")]
    [InlineData(403, "needs a login")]
    [InlineData(404, "not found")]
    [InlineData(410, "not found")]
    [InlineData(429, "too many requests")]
    [InlineData(500, "error 500")]
    [InlineData(503, "error 503")]
    [InlineData(418, "error 418")]
    [InlineData(304, "error 304")]
    public async Task AnErrorFromTheSiteIsTold(int status, string part) =>
        Problem(await One(_ => Text(status: status)), part);

    [Fact]
    public async Task APlainHttpPageThatFailsSaysToTryHttps() =>
        Problem(Assert.Single(await Fetch(new Fake((_, _) => throw new HttpRequestException("cleartext not permitted")),
            "http://example.com")), "Try https://");

    /// <summary>What the time limit looks like from outside: cancelled, but not by the user.</summary>
    [Fact]
    public async Task ACancelThatIsNotTheUsersIsNoAnswer()
    {
        var results = await Fetch(new Fake((_, _) => throw new TaskCanceledException()), "a.se\nb.se");
        Assert.Equal(["The page did not answer.", "The page did not answer."], results.Select(r => r.Problem));
    }

    [Fact]
    public async Task ABodyThatBreaksOffIsAProblem() => Problem(await One(_ => new HttpResponseMessage
    {
        Content = new StreamContent(new Broken()) { Headers = { ContentType = new MediaTypeHeaderValue("text/plain") } },
    }), "did not answer");

    // Cancel

    [Fact]
    public async Task CancelWhileWaitingForTheAnswerStopsEverything()
    {
        using var cancel = new CancellationTokenSource();
        var never = new TaskCompletionSource<HttpResponseMessage>();
        // Takes no notice of the token, as some handlers do not.
        var fake = new Fake((_, _) =>
        {
            cancel.CancelAfter(20);
            return never.Task;
        });
        using var pages = new WebPages(fake);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pages.FetchAsync("a.se\nb.se", null, cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(fake.Asked);
    }

    [Fact]
    public async Task CancelWhileReadingTheBodyStopsEverything()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new Fake(_ => new HttpResponseMessage
        {
            Content = new StreamContent(new Stuck(() => cancel.CancelAfter(20)))
            { Headers = { ContentType = new MediaTypeHeaderValue("text/plain") } },
        });
        using var pages = new WebPages(fake);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pages.FetchAsync("a.se\nb.se", null, cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(fake.Asked);
    }

    [Fact]
    public async Task AnotherKindOfErrorAfterCancelIsStillACancel()
    {
        using var cancel = new CancellationTokenSource();
        using var pages = new WebPages(new Fake((_, _) =>
        {
            cancel.Cancel();
            throw new IOException("the connection was closed");
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pages.FetchAsync("a.se", null, cancel.Token));
    }

    [Fact]
    public async Task CancelledFromTheStartAsksForNothing()
    {
        var fake = new Fake(_ => Text());
        using var pages = new WebPages(fake);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pages.FetchAsync("a.se", null, new CancellationToken(true)));
        Assert.Empty(fake.Asked);
    }

    // Size

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APageOfExactlyTheLimitIsReadInFull(bool length)
    {
        var data = Encoding.ASCII.GetBytes(new string('a', Limit - 3) + "end");
        var result = await One(_ => Answer(data, "text/plain", length: length));
        Assert.Equal(Limit, result.Source!.Text.Length);
        Assert.EndsWith("end", result.Source.Text);
    }

    [Theory]
    [InlineData("text/plain", true, "The page is too large")]
    [InlineData("text/plain", false, "The page is too large")]
    [InlineData("application/pdf", true, "The PDF is too large")]
    [InlineData("application/pdf", false, "The PDF is too large")]
    public async Task OneByteOverTheLimitIsAProblemAndNothingIsCutShort(string type, bool length, string part)
    {
        var data = new byte[Limit + 1];
        Array.Fill(data, (byte)'a');
        Problem(await One(_ => Answer(data, type, length: length)), part);
    }

    [Fact]
    public async Task ASizeThatIsSaidToBeSmallDoesNotFoolTheLimit()
    {
        var data = new byte[Limit + 1];
        Problem(await One(_ =>
        {
            var response = Answer(data, "text/plain", length: false);
            response.Content.Headers.ContentLength = 5;
            return response;
        }), "too large");
    }

    [Fact]
    public async Task APageWithoutEndIsStopped() => Problem(await One(_ => new HttpResponseMessage
    {
        Content = new StreamContent(new Endless()) { Headers = { ContentType = new MediaTypeHeaderValue("text/html") } },
    }), "too large");

    // Types

    [Theory]
    [InlineData("text/html", "https://example.com/a")]
    [InlineData("TEXT/HTML; charset=utf-8", "https://example.com/a")]
    [InlineData("application/xhtml+xml", "https://example.com/a")]
    [InlineData(null, "https://example.com/a.html")]
    [InlineData(null, "https://example.com/a.HTM?x=1")]
    [InlineData("application/octet-stream", "https://example.com/a.htm")]
    [InlineData(null, "https://example.com/a")]
    [InlineData("application/octet-stream", "https://example.com/index.php")]
    [InlineData("application/octet-stream", "https://example.com/a")]
    public async Task APageIsReadAsHtml(string? type, string address)
    {
        var html = $"\uFEFF \r\n<html><head><title>Title</title></head><body><nav>Menu</nav><p>{Long}</p></body></html>";
        var result = await One(_ => Answer(Encoding.UTF8.GetBytes(html), type), address);
        Assert.Null(result.Problem);
        Assert.Equal("Title", result.Source!.Name);
        Assert.Equal(Long, result.Source.Text);
    }

    [Theory]
    [InlineData("text/plain", "https://example.com/a")]
    [InlineData("text/markdown", "https://example.com/a")]
    [InlineData("text/x-markdown", "https://example.com/a")]
    [InlineData(null, "https://example.com/a.md")]
    [InlineData("application/octet-stream", "https://example.com/a.MARKDOWN")]
    [InlineData("application/octet-stream", "https://example.com/a.txt")]
    public async Task PlainTextAndMarkdownAreUsedAsTheyAre(string? type, string address)
    {
        var text = $"# Heading\n\n<b>{Long}</b>";
        var result = await One(_ => Text(text, type), address);
        Assert.Equal(text, result.Source!.Text);
        Assert.Equal(address, result.Source.Name);
    }

    [Theory]
    [InlineData("image/png", "https://example.com/a.html")]
    [InlineData("application/json", "https://example.com/a.txt")]
    [InlineData("video/mp4", "https://example.com/a")]
    [InlineData(null, "https://example.com/a")]
    [InlineData("application/octet-stream", "https://example.com/a.zip")]
    public async Task OtherTypesAreAProblem(string? type, string address) =>
        Problem(await One(_ => Text(type: type), address), "cannot be read");

    [Theory]
    [InlineData("<p>Hi</p>")]
    [InlineData("<div id='app'></div><script>start()</script>")]
    public async Task APageWithAlmostNoTextSaysWhy(string html) =>
        Problem(await One(_ => Text(html, "text/html")), "built by scripts");

    // Character sets

    private const string Swedish = "Räksmörgås på Öland. ÅÄÖ.";

    private static async Task ReadsSwedish(byte[] data, string type)
    {
        var result = await One(_ => Answer(data, type));
        Assert.Contains(Swedish, result.Source!.Text);
    }

    private static byte[] Encoded(string name, string head = "", bool html = true)
    {
        var text = string.Concat(Enumerable.Repeat(Swedish + " ", 20));
        Encoding encoding = name == "utf-8" ? Encoding.UTF8
            : CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        return encoding.GetBytes(html ? $"<html><head>{head}</head><body><p>{text}</p></body></html>" : text);
    }

    [Theory]
    [InlineData("windows-1252", "text/html; charset=windows-1252")]
    [InlineData("windows-1252", "text/html; charset=\"ISO-8859-1\"")]
    [InlineData("iso-8859-15", "text/html; charset=iso-8859-15")]
    [InlineData("utf-16", "text/html; charset=utf-16le")]
    [InlineData("utf-8", "text/html")]
    [InlineData("utf-8", "text/html; charset=no-such-set")]
    public async Task TheHeaderSaysTheCharacterSet(string set, string type) => await ReadsSwedish(Encoded(set), type);

    [Theory]
    [InlineData("<meta charset=\"windows-1252\">")]
    [InlineData("<META CHARSET=latin1>")]
    [InlineData("<meta http-equiv='Content-Type' content='text/html; charset=iso-8859-1'>")]
    public async Task ThePageSaysItWhenTheHeaderDoesNot(string meta) =>
        await ReadsSwedish(Encoded("windows-1252", meta), "text/html");

    [Fact]
    public async Task TheHeaderGoesBeforeThePage() =>
        await ReadsSwedish(Encoded("utf-8", "<meta charset=windows-1252>"), "text/html; charset=utf-8");

    [Fact]
    public async Task AByteOrderMarkGoesBeforeAWrongHeader() => await ReadsSwedish(
        [.. Encoding.Unicode.Preamble, .. Encoded("utf-16")], "text/html; charset=windows-1252");

    [Fact]
    public async Task PlainTextFollowsTheHeader() =>
        await ReadsSwedish(Encoded("windows-1252", html: false), "text/plain; charset=windows-1252");

    [Fact]
    public async Task APageThatNamesACharacterSetNotAllowedHereIsStillRead()
    {
        var result = await One(_ => Text($"<meta charset=utf-7><p>{Long}</p>", "text/html"));
        Assert.Null(result.Problem);
        Assert.Equal(Long, result.Source!.Text);
    }

    // PDF

    private static byte[] Pdf(int lines = 12)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        for (var i = 0; i < lines; i++)
            page.AddText($"Line {i} of a document about the planets.", 11, new PdfPoint(50, 780 - 16 * i), font);
        return builder.Build();
    }

    [Theory]
    [InlineData("application/pdf", "https://example.com/files/Planet%20guide.pdf", "Planet guide")]
    [InlineData("application/x-pdf", "https://example.com/files/guide.pdf?v=2#page=3", "guide")]
    [InlineData("application/pdf", "https://example.com/download", "download")]
    [InlineData("application/pdf", "https://example.com/files/%C3%96rter.pdf/", "Örter")]
    [InlineData("application/octet-stream", "https://example.com/a.PDF", "a")]
    [InlineData(null, "https://example.com/a.pdf", "a")]
    public async Task APdfIsReadAndNamedFromItsAddress(string? type, string address, string name)
    {
        var result = await One(_ => Answer(Pdf(), type), address);
        Assert.Null(result.Problem);
        Assert.Equal(name, result.Source!.Name);
        Assert.Contains("Line 0 of a document", result.Source.Text);
        Assert.Contains("Line 11 of a document", result.Source.Text);
        Assert.Equal(address, result.Origin);
        Assert.Equal(address, result.Source.Origin);
    }

    [Fact]
    public async Task APdfAtTheRootOfASiteIsNamedByTheAddress()
    {
        var result = await One(_ => Answer(Pdf(), "application/pdf"), "https://example.com/");
        Assert.Equal("https://example.com/", result.Source!.Name);
    }

    [Fact]
    public async Task APdfNameKeepsTheNumberAfterADot()
    {
        var result = await One(_ => Answer(Pdf(), "application/pdf"), "https://example.com/pdf/2301.12345");
        Assert.Equal("2301.12345", result.Source!.Name);
    }

    [Fact]
    public async Task ARedirectedPdfKeepsTheOriginTheUserGave()
    {
        var result = await One(
            address => address.EndsWith("/latest") ? Sent("/files/report.pdf") : Answer(Pdf(), "application/pdf"),
            "example.com/latest");
        Assert.Equal("https://example.com/latest", result.Origin);
        Assert.Equal("https://example.com/latest", result.Source!.Origin);
        Assert.Equal("report", result.Source.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Please log in</body></html>")]
    [InlineData("%PDF-1.7 and then nothing")]
    public async Task ABrokenPdfIsAProblemWithTheAddressAsOrigin(string content)
    {
        var result = await One(_ => Answer(Encoding.ASCII.GetBytes(content), "application/pdf"), "example.com/x.pdf");
        Problem(result, "not a PDF");
        Assert.Equal("https://example.com/x.pdf", result.Origin);
    }

    [Fact]
    public async Task APdfWithAlmostNoTextSaysSo()
    {
        var result = await One(_ => Answer(Pdf(1), "application/pdf"), "example.com/x.pdf");
        Problem(result, "almost no text");
        Assert.Equal("https://example.com/x.pdf", result.Origin);
    }

    private sealed class Seen(List<(int, int)> list) : IProgress<(int Number, int Count)>
    {
        public void Report((int Number, int Count) value) => list.Add(value);
    }

    /// <summary>A body whose size is not known before it has been read.</summary>
    private sealed class NoLength(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    private class Body : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("broke off");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Broken : Body;

    private sealed class Endless : Body
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)'a', offset, count);
            return count;
        }
    }

    /// <summary>Gives nothing and takes no notice of being cancelled.</summary>
    private sealed class Stuck(Action started) : Body
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => Never();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => new(Never());

        private Task<int> Never()
        {
            started();
            return new TaskCompletionSource<int>().Task;
        }
    }
}
