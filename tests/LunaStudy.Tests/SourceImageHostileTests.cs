using System.Net;
using System.Text;
using System.Xml.Linq;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Images that are meant to do harm, damaged ones, and sites that misbehave.</summary>
public class SourceImageHostileTests
{
    private const int MB = 1024 * 1024;

    // ---- Drawings that would run or load something ----

    private static readonly string[] MayBeStored =
    [
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "use", "title",
        "desc", "defs", "symbol", "linearGradient", "radialGradient", "stop", "clipPath", "mask", "marker", "pattern",
    ];

    private static void Harmless(byte[] stored)
    {
        var text = Encoding.UTF8.GetString(stored);
        foreach (var bad in new[] { "script", "javascript", "data:", "evil", "@import", "<!DOCTYPE", "<!ENTITY", "<?", "\\" })
            Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        foreach (var element in XDocument.Parse(text).Descendants())
        {
            Assert.Equal("http://www.w3.org/2000/svg", element.Name.NamespaceName);
            Assert.Contains(element.Name.LocalName, MayBeStored);
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                Assert.False(attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase), attribute.ToString());
                Assert.NotEqual("style", attribute.Name.LocalName);
                if (attribute.Name.LocalName == "href") Assert.StartsWith("#", attribute.Value);
                if (attribute.Value.Contains("url", StringComparison.OrdinalIgnoreCase)) Assert.StartsWith("url(#", attribute.Value);
            }
        }
    }

    private const string Attacks = """
        <script>evil()</script><SCRIPT>evil()</SCRIPT><Script href="https://evil/x.js"/>
        <rect width="9" height="9" onclick="evil()" onLoad="evil()" ONMOUSEOVER="evil()"/>
        <foreignObject><body xmlns="http://www.w3.org/1999/xhtml"><img src="x" onerror="evil()"/></body></foreignObject>
        <style>@import url(https://evil/a.css); rect { fill: url(https://evil/b) } circle { fill: u\72l(https://evil/c) }
        path { fill: URL ( 'https://evil/d' ) } g { background-image: url(https://evil/e) }</style>
        <rect style="fill:url(https://evil/1);stroke:url('javascript:evil()')"/>
        <circle style="fill:u\rl(https://evil/2)" fill="u\72l(https://evil/3)" stroke="expression(evil())"/>
        <path d="M0 0" fill="url(data:image/svg+xml,evil)" filter="url(https://evil/f)" mask="url( //evil/m )"/>
        <a href="javascript:evil()"><text>Label</text></a><a xlink:href="https://evil/"><rect/></a>
        <use href="https://evil/u.svg#a"/><use xlink:href="data:image/svg+xml,evil#a"/><use href="//evil#a"/>
        <image href="https://evil/i.png"/><feImage href="https://evil/i.png"/><iframe src="https://evil"/>
        <linearGradient href="https://evil/g#a"/>
        <animate attributeName="href" to="javascript:evil()"/><set attributeName="onload" to="evil()"/>
        <handler>evil()</handler><x:script xmlns:x="http://www.w3.org/1999/xhtml">evil()</x:script>
        <h:rect xmlns:h="http://www.w3.org/1999/xhtml"/><rect xmlns:e="https://evil/ns" e:onclick="evil()"/>
        """;

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public void ADrawingFileIsStoredWithNothingThatCanRunOrLoad(string encoding)
    {
        var svg = $"<?xml version='1.0'?><?xml-stylesheet href='https://evil/s.css'?><!-- evil -->"
            + $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='400' height='300' onload='evil()'>{Attacks}</svg>";
        var chosen = Encoding.GetEncoding(encoding);
        byte[] data = [.. chosen.GetPreamble(), .. chosen.GetBytes(svg)];
        var image = ImageFilter.Take(data, "d", "o");
        Assert.NotNull(image);
        Harmless(image.Bytes);
    }

    [Fact]
    public async Task ADrawingInAPageIsStoredWithNothingThatCanRunOrLoad()
    {
        var source = await Pictures.Page(
            $"<SVG WIDTH='400' HEIGHT='300' ONLOAD='evil()'><RECT WIDTH='5' HEIGHT='5' ONCLICK='evil()'/>{Attacks}</SVG>");
        Harmless(Assert.Single(source.Images, i => i.File.EndsWith(".svg")).Bytes);
    }

    [Fact]
    public async Task EveryImageOfASourceIsShownInItsText()
    {
        // A drawing with a web page box in it that holds a picture, as some diagram tools make them.
        var source = await Pictures.Page("<svg width='400' height='300'><rect width='5' height='5'/>"
            + "<foreignObject><div>Words<img src='in.png' alt='Inner'></div></foreignObject></svg>");
        Assert.All(source.Images, image => Assert.Contains(image.File, source.Text));
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY a 'aaaaaaaaaa'><!ENTITY b '&a;&a;&a;&a;&a;&a;&a;&a;'>]>", "<rect/><text>&b;</text>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]>", "<rect/><text>&x;</text>")]
    [InlineData("<!DOCTYPE svg SYSTEM 'https://evil/x.dtd' [<!ENTITY % p SYSTEM 'https://evil/p'> %p;]>", "<rect/><text>&y;</text>")]
    public void EntitiesAreNeitherExpandedNorFetched(string doctype, string inside)
    {
        var data = Pictures.Bytes(doctype + Pictures.Drawing(inside));
        Assert.Null(ImageFilter.Take(data, "d", "o"));
    }

    [Theory]
    [InlineData(150)]
    [InlineData(5000)]
    public async Task AVeryDeepDrawingIsRefusedWithoutACrash(int depth)
    {
        var deep = string.Concat(Enumerable.Repeat("<g>", depth)) + "<rect/><text>Deep words</text>"
            + string.Concat(Enumerable.Repeat("</g>", depth));
        Assert.Null(ImageFilter.Take(Pictures.Bytes(Pictures.Drawing(deep)), "d", "o"));
        var source = await Pictures.Page($"<svg width='400' height='300'>{deep}</svg>");
        Assert.Empty(source.Images);
        Assert.Contains("Deep words", source.Text);
    }

    [Fact]
    public void CopiesOfCopiesAreNotStored()
    {
        var bomb = new StringBuilder("<defs><g id='l0'><rect/></g>");
        for (var i = 1; i <= 12; i++)
            bomb.Append($"<g id='l{i}'>").Insert(bomb.Length, $"<use href='#l{i - 1}'/>", 10).Append("</g>");
        bomb.Append("</defs><use href='#l12'/><g id='self'><use href='#self'/></g>");
        bomb.Insert(bomb.Length, "<use href='#l0'/>", 5000);
        var stored = ImageFilter.Take(Pictures.Bytes(Pictures.Drawing(bomb.ToString())), "d", "o")!.Bytes;
        var document = XDocument.Parse(Encoding.UTF8.GetString(stored));
        var uses = document.Descendants().Where(e => e.Name.LocalName == "use").ToList();
        Assert.InRange(uses.Count, 1, 2000);
        var byId = document.Descendants().Where(e => e.Attribute("id") is not null)
            .ToDictionary(e => e.Attribute("id")!.Value);
        Assert.All(uses, use => Assert.DoesNotContain(
            byId[use.Attribute("href")!.Value[1..]].DescendantsAndSelf(), e => e.Name.LocalName == "use"));
    }

    // ---- Damaged and lying data ----

    public static TheoryData<string> Kinds => ["png", "jpg", "gif", "webp", "svg"];

    private static byte[] Sample(string kind) => kind switch
    {
        "png" => Pictures.Png(),
        "jpg" => Pictures.Jpg(),
        "gif" => Pictures.Gif(),
        "webp" => Pictures.Webp(),
        _ => Pictures.Bytes(Pictures.Drawing()),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void DamagedDataNeverThrowsOrHangs(string kind)
    {
        var whole = Sample(kind);
        for (var length = 0; length <= whole.Length; length++) Try(whole[..length]);
        for (var at = 0; at < whole.Length; at++)
            foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF })
            {
                var broken = (byte[])whole.Clone();
                broken[at] = value;
                Try(broken);
            }
        // Bytes of no meaning after the mark of the type.
        var random = new Random(1);
        for (var i = 0; i < 300; i++)
        {
            var noise = new byte[random.Next(60)];
            random.NextBytes(noise);
            Try([.. whole[..Math.Min(12, whole.Length)], .. noise]);
        }

        static void Try(byte[] data)
        {
            _ = ImageFilter.Ending(data);
            _ = ImageFilter.Size(data);
            _ = ImageFilter.Take(data, "d", "o");
        }
    }

    [Theory]
    [InlineData("wrong.gif", "image/gif")]
    [InlineData("wrong", "text/html")]
    [InlineData("wrong.svg", "image/svg+xml")]
    public async Task TheBytesSayWhatAnImageIsNotItsNameOrType(string name, string type)
    {
        var web = new Pictures.Web(Pictures.Html($"<img src='{name}' alt='A'>"))
        {
            Answer = (_, _) => Task.FromResult<HttpResponseMessage?>(Pictures.Give(Pictures.Png(), type)),
        };
        Assert.EndsWith(".png", Assert.Single((await Pictures.Fetch(web)).Source!.Images).File);
    }

    [Theory]
    [InlineData("<html>Not found</html>")]
    [InlineData("\u0089PNG\r\n\u001a\n")]
    [InlineData("GIF89a")]
    [InlineData("<svg")]
    public async Task AnImageThatCannotBeShownIsCountedAndTheOthersCome(string content)
    {
        var data = content.StartsWith('\u0089') ? Pictures.Png()[..8] : Pictures.Bytes(content);
        var web = new Pictures.Web(Pictures.Html("<img src='bad.png' alt='Bad'><img src='good.png' alt='Good'>"))
        {
            Answer = (a, _) => Task.FromResult(a.EndsWith("bad.png") ? Pictures.Give(data) : null),
        };
        var result = await Pictures.Fetch(web);
        Assert.Equal("Good", Assert.Single(result.Source!.Images).Description);
        Assert.Equal("1 image could not be fetched or shown.", result.Note);
    }

    // ---- Fetching ----

    [Fact]
    public async Task OnlyThePageAndItsImagesAreAskedForAndOneFailureStopsNothing()
    {
        var web = new Pictures.Web(Pictures.Html(
            "<a href='/other'>A link</a><link rel='preload' href='/style.css'><iframe src='/frame'></iframe>"
            + "<img src='404.png' alt='A'><img src='throws.png' alt='B'><img src='ftp://example.com/c.png' alt='C'>"
            + "<img src='file:///C:/Windows/d.png' alt='D'><img src='http://example.com/e.png' alt='E'><img src='f.png' alt='F'>"
            + "<video poster='/poster.png'></video><p style='background:url(/bg.png)'>x</p>"))
        {
            Answer = (a, _) => a.EndsWith("404.png") ? Task.FromResult<HttpResponseMessage?>(Pictures.Status(404))
                : a.EndsWith("throws.png") ? Task.FromException<HttpResponseMessage?>(new HttpRequestException("down"))
                : Task.FromResult<HttpResponseMessage?>(null),
        };
        var result = await Pictures.Fetch(web);
        Assert.Equal(["E", "F"], result.Source!.Images.Select(i => i.Description));
        Assert.Equal("4 images could not be fetched or shown.", result.Note);
        Assert.Equal(["https://example.com/404.png", "https://example.com/e.png", "https://example.com/f.png",
            "https://example.com/page",
            // Asked for once more, since the connection failed.
            "https://example.com/throws.png", "https://example.com/throws.png"], web.Asked.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("https://example.com/a.png", 11)]
    [InlineData("http://example.com/plain.png", 1)]
    [InlineData("file:///C:/a.png", 1)]
    public async Task RedirectsOfAnImageAreLimited(string location, int asked)
    {
        var web = new Pictures.Web(Pictures.Html("<img src='a.png' alt='A'>"))
        {
            Answer = (_, _) => Task.FromResult<HttpResponseMessage?>(Pictures.Status(302, location)),
        };
        var result = await Pictures.Fetch(web);
        Assert.Empty(result.Source!.Images);
        Assert.Equal(asked, web.Asked.Count - 1);
        Assert.Equal("1 image could not be fetched or shown.", result.Note);
    }

    private sealed class Endless : Stream
    {
        public long Given { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Given > 50 * MB) throw new IOException("Read far past the limit.");
            Given += count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AnImageOverTenMegabytesIsNotTakenWhateverTheSiteSays()
    {
        var endless = new Endless();
        var web = new Pictures.Web(Pictures.Html(
            "<img src='exact.png' alt='Exact'><img src='over.png' alt='Over'><img src='endless.png' alt='Endless'>"))
        {
            Answer = (a, _) => Task.FromResult<HttpResponseMessage?>(
                a.EndsWith("exact.png") ? Pictures.Give(Pictures.Png(length: 10 * MB))
                : a.EndsWith("over.png") ? Pictures.Give(Pictures.Png(length: 10 * MB + 1))
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(endless) }),
        };
        var result = await Pictures.Fetch(web);
        Assert.Equal("Exact", Assert.Single(result.Source!.Images).Description);
        Assert.Equal("2 images larger than 10 MB.", result.Note);
        Assert.True(endless.Given < 11 * MB);
    }

    [Theory]
    [InlineData(8 * MB)]
    [InlineData(10 * MB + 1)]
    public void AnImageInsideAPageFileThatIsOverTheLimitIsToldAbout(int length)
    {
        var page = Pictures.Html(
            $"<img src='data:image/png;base64,{Convert.ToBase64String(Pictures.Png(length: length))}' alt='Inside'>");
        var result = FileText.Read("p.html", Pictures.Bytes(page));
        if (length <= 10 * MB) Assert.Single(result.Source!.Images);
        else Assert.True(result.Source!.Images.Count == 0 && result.Note is not null, "Left out without a note");
    }

    [Fact]
    public async Task AHundredImagesAreTakenFourAtATime()
    {
        var now = 0;
        var counting = new Lock();
        var most = 0;
        var web = new Pictures.Web(Pictures.Html(string.Concat(
            Enumerable.Range(1, 105).Select(n => $"<img src='{n}.png' alt='{n}'>"))))
        {
            Answer = async (_, cancel) =>
            {
                var here = Interlocked.Increment(ref now);
                lock (counting) most = Math.Max(most, here);
                await Task.Delay(1, cancel);
                Interlocked.Decrement(ref now);
                return null;
            },
        };
        var result = await Pictures.Fetch(web);
        Assert.Equal(100, result.Source!.Images.Count);
        Assert.Equal("5 images skipped: a page's images have limits in number, size and time.", result.Note);
        Assert.Equal(101, web.Asked.Count);
        Assert.InRange(most, 2, 4);
    }

    [Fact]
    public async Task ASlowSiteCostsOnlyTheImagesAndTheyAreCounted()
    {
        var web = new Pictures.Web(Pictures.Html("<img src='fast.png' alt='Fast'>"
            + string.Concat(Enumerable.Range(1, 6).Select(n => $"<img src='slow{n}.png' alt='Slow'>"))))
        {
            Answer = async (a, cancel) =>
            {
                if (a.Contains("slow")) await Task.Delay(Timeout.Infinite, cancel);
                return null;
            },
        };
        var result = await Pictures.Fetch(web, TimeSpan.FromMilliseconds(400));
        Assert.Equal("Fast", Assert.Single(result.Source!.Images).Description);
        Assert.Equal("6 images skipped: a page's images have limits in number, size and time.", result.Note);
        Assert.Contains(Pictures.Long, result.Source.Text);
    }

    [Fact]
    public async Task CancelStopsTheImagesAndGivesNoResult()
    {
        using var cancel = new CancellationTokenSource();
        var sent = 0;
        var web = new Pictures.Web(Pictures.Html(string.Concat(Enumerable.Range(1, 9).Select(n => $"<img src='{n}.png' alt='A'>"))))
        {
            Answer = async (_, token) =>
            {
                // With its token already cancelled, the real handler sends nothing.
                if (!token.IsCancellationRequested) Interlocked.Increment(ref sent);
                cancel.CancelAfter(50);
                await Task.Delay(Timeout.Infinite, token);
                return null;
            },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pictures.Fetch(web, cancel: cancel.Token));
        Assert.InRange(sent, 1, 4);
    }
}
