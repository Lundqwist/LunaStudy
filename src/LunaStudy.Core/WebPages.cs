using System.Net;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>
/// Fetches the pages the user gives the addresses of, and nothing else: no links are followed, no cookies are
/// kept and nothing about the user is sent. What comes back is not trusted.
/// </summary>
public sealed partial class WebPages : IDisposable
{
    private const int MaxSize = 10 * 1024 * 1024;
    private const int MaxRedirects = 10;
    private const string TooLarge = "The page is too large. The limit is 10 MB.";
    private const string PdfTooLarge = "The PDF is too large to fetch. The limit is 10 MB: download it and add it as a file.";
    private const string NoAnswer = "The page did not answer.";
    private const string NeedsLogin = "The page needs a login.";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private const int MaxImages = 100;
    private const int ImagesAtOnce = 4;

    private readonly HttpClient http;
    private readonly IPdfDrawer? drawer;

    /// <param name="handler">For tests. Redirects are followed here, so it must not follow them itself.</param>
    /// <param name="drawer">Draws the figures of PDF files, where that can be done.</param>
    public WebPages(HttpMessageHandler? handler = null, IPdfDrawer? drawer = null)
    {
        this.drawer = drawer;
        // Not SocketsHttpHandler: the usual one keeps to Android's rules about plain HTTP.
        http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LunaStudy");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html, text/plain;q=0.9, text/markdown;q=0.9, application/pdf;q=0.9, */*;q=0.5");
    }

    public void Dispose() => http.Dispose();

    /// <summary>How long all the images of one page may take.</summary>
    public TimeSpan ImageTime { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>An address with a scheme, which "host:port" is not.</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]*:(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    [GeneratedRegex(@"(^|[/.:])((wp-|user)?log[-_]?in|logga-?in|sign[-_]?in|logon|auth|oauth2?|sso)($|[/.])", RegexOptions.IgnoreCase)]
    private static partial Regex LoginPage();

    /// <summary>A result for each address, in the order given. A problem with one never stops the others.</summary>
    /// <param name="addresses">One address per line.</param>
    /// <param name="progress">Told before each page is fetched.</param>
    public async Task<IReadOnlyList<SourceResult>> FetchAsync(
        string addresses, IProgress<(int Number, int Count)>? progress = null, CancellationToken cancel = default)
    {
        var found = Parse(addresses);
        var results = new List<SourceResult>();
        foreach (var (i, (_, origin, address)) in found.Index())
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report((i + 1, found.Count));
            results.Add(address is null
                ? new SourceResult(origin, null, "This is not a web address. Only http and https can be used.")
                // Away from the screen's thread, where Android does not allow the network.
                : await Task.Run(() => FetchOneAsync(origin, address, cancel), cancel).ConfigureAwait(false));
        }
        return results;
    }

    /// <summary>The addresses of the lines as <see cref="FetchAsync"/> takes them, each page once.</summary>
    /// <returns>For each, what tells it apart from other pages, and the address.</returns>
    public static IReadOnlyList<(string Key, string Address)> Addresses(string lines) =>
        [.. Parse(lines).Select(a => (a.Key, a.Origin))];

    /// <summary>Each address once, with no Uri if it cannot be used.</summary>
    private static List<(string Key, string Origin, Uri? Address)> Parse(string addresses)
    {
        var found = new List<(string, string, Uri?)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in addresses.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var origin = Scheme().IsMatch(line) ? line : "https://" + line.TrimStart('/');
            var usable = Uri.TryCreate(origin, UriKind.Absolute, out var address) && IsWeb(address) && address.Host.Length > 0;
            // The part after "#" is a place in the page, not another page.
            var key = usable ? address!.GetLeftPart(UriPartial.Query) : line;
            if (seen.Add(key))
                found.Add(usable ? (key, origin, address) : (key, line, null));
        }
        return found;
    }

    private static bool IsWeb(Uri address) => address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps;

    private async Task<SourceResult> FetchOneAsync(string origin, Uri address, CancellationToken cancel)
    {
        SourceResult Failed(string problem) => new(origin, null, problem);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Wait);
        var at = address;
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                using var response = await http.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var next = new Uri(at, location);
                    // From http on to https is usual. Anything else than the web, or back from https, is not.
                    if (!IsWeb(next) || at.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                        return Failed("The page sends on to an address that is not allowed.");
                    if (redirects == MaxRedirects) return Failed("The page sends on too many times.");
                    at = next;
                    continue;
                }
                if (status is 401 or 403) return Failed(NeedsLogin);
                if (at != address && IsLogin(at) && !IsLogin(address)) return Failed(NeedsLogin);
                if (status is 404 or 410) return Failed("The page was not found.");
                if (status == 429) return Failed("The site has had too many requests. Try again later.");
                if (status >= 500) return Failed($"The site has a problem (error {status}). Try again later.");
                if (!response.IsSuccessStatusCode) return Failed($"The site did not give the page (error {status}).");
                return await ReadAsync(origin, at, response.Content, timeout, cancel).ConfigureAwait(false);
            }
        }
        // Whatever goes wrong with one page, the others are still to be fetched. Android has errors of its own.
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            return Failed(at.Scheme == Uri.UriSchemeHttp ? $"{NoAnswer} Try https:// instead of http://." : NoAnswer);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new OperationCanceledException(cancel);
        }
    }

    private static bool IsLogin(Uri address) => LoginPage().IsMatch($"{address.Host}{address.AbsolutePath}");

    private async Task<SourceResult> ReadAsync(
        string origin, Uri at, HttpContent content, CancellationTokenSource timeout, CancellationToken stop)
    {
        SourceResult Failed(string problem) => new(origin, null, problem);

        var cancel = timeout.Token;
        var type = content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var ending = Path.GetExtension(at.AbsolutePath).ToLowerInvariant();
        var html = type is "text/html" or "application/xhtml+xml";
        var plain = type is "text/plain" or "text/markdown" or "text/x-markdown";
        var pdf = type is "application/pdf" or "application/x-pdf";
        // Some sites do not say what a file is, and then its name has to do.
        var unknown = type is null or "application/octet-stream";
        if (unknown)
        {
            html = ending is ".html" or ".htm";
            plain = ending is ".md" or ".markdown" or ".txt";
            pdf = ending is ".pdf";
        }
        if (!html && !plain && !pdf && !unknown) return Failed("This type of page cannot be read.");
        var tooLarge = pdf ? PdfTooLarge : TooLarge;
        if (content.Headers.ContentLength > MaxSize) return Failed(tooLarge);

        if (await ReadUpToLimitAsync(content, cancel).ConfigureAwait(false) is not { } data) return Failed(tooLarge);

        if (pdf)
        {
            // The page has answered. Reading a long PDF has a time limit of its own.
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var name = Uri.UnescapeDataString(at.Segments[^1]).Trim('/');
            var result = await Task.Run(() => PdfText.Read(name, data.ToArray(), drawer, stop), stop)
                .WaitAsync(stop).ConfigureAwait(false);
            return result with
            {
                Origin = origin,
                Source = result.Source is { } source
                    ? source with { Name = source.Name.Length > 0 ? source.Name : origin, Origin = origin }
                    : null,
            };
        }

        // With no type and no name to go by, what starts as a tag is a page.
        if (!html && !plain)
        {
            html = data.ToArray().SkipWhile(b => b is 0xEF or 0xBB or 0xBF or <= 32).FirstOrDefault() == (byte)'<';
            if (!html) return Failed("This type of page cannot be read.");
        }

        const string tooLittle = "The page has almost no text. It may need a login or be built by scripts.";
        var text = TextBytes.Decode(data.ToArray(), content.Headers.ContentType?.CharSet, html);
        if (!html) return SourceResult.Of(origin, origin, text, tooLittle: tooLittle);

        // The page has answered. Its images have a time limit of their own.
        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
        var page = new HtmlText.Reading(text);
        var (kept, note) = await ImagesAsync(origin, at, page, stop).ConfigureAwait(false);
        (var title, text) = page.Read(kept.Of);
        return SourceResult.Of(title.Length > 0 ? title : origin, origin, text, note, tooLittle, kept.All, false);
    }

    /// <summary>All of a page or image, or null if it is larger than the limit.</summary>
    private static async Task<MemoryStream?> ReadUpToLimitAsync(HttpContent content, CancellationToken cancel)
    {
        using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var data = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        // Stopped as soon as it is too large, whatever the site said its size was.
        while ((read = await stream.ReadAsync(buffer, cancel).AsTask().WaitAsync(cancel).ConfigureAwait(false)) > 0)
        {
            if (data.Length + read > MaxSize) return null;
            data.Write(buffer, 0, read);
        }
        return data;
    }

    private enum Missed { No, Failed, TooLarge, Limit }

    /// <summary>Fetches the images of a page, a few at a time, and tells in the note what did not come along.
    /// </summary>
    private async Task<(KeptImages Kept, string? Note)> ImagesAsync(
        string origin, Uri at, HtmlText.Reading page, CancellationToken cancel)
    {
        var start = page.Base is { } written && Uri.TryCreate(at, written, out var based) && IsWeb(based) ? based : at;
        // Those with the same addresses are fetched once.
        var wanted = page.Images().GroupBy(i => i.Drawing is null ? string.Join('\n', i.Addresses) : (object)i.Element)
            .ToList();

        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(ImageTime);
        using var turns = new SemaphoreSlim(ImagesAtOnce);
        long held = 0;
        var fetched = await Task.WhenAll(wanted.Take(MaxImages).Select(async images =>
        {
            var image = images.First();
            if (image.Drawing is { } drawing) return (images, drawing, origin, Missed.No);
            try
            {
                await turns.WaitAsync(time.Token).ConfigureAwait(false);
                try
                {
                    var missed = Missed.Failed;
                    foreach (var address in image.Addresses)
                    {
                        var (data, from, why) = await ImageAsync(address, start, at, origin, time.Token).ConfigureAwait(false);
                        // Together no more than a pack can hold.
                        if (data is not null)
                            return Interlocked.Add(ref held, data.Length) <= PackFile.MaxUnpackedBytes
                                ? (images, data, from, Missed.No)
                                : (images, null, from, Missed.Limit);
                        missed = why;
                    }
                    return (images, null, "", missed);
                }
                finally
                {
                    turns.Release();
                }
            }
            // The time for the page's images is over.
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                return (images, null, "", Missed.Limit);
            }
        })).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();

        var kept = new KeptImages();
        int failed = 0, large = 0, skipped = wanted.Count - fetched.Length;
        foreach (var (images, data, from, missed) in fetched)
        {
            if (missed == Missed.TooLarge) large++;
            else if (missed == Missed.Limit) skipped++;
            else if (data is null) failed++;
            // From a "data:" address, which no limit has been set on yet.
            else if (data.Length > MaxSize) large++;
            else
            {
                var taken = false;
                foreach (var image in images) taken |= kept.Add(image, data, from);
                // What is not an image, or of a kind that cannot be shown.
                if (!taken && ImageFilter.Unusable(data)) failed++;
            }
        }
        List<string> notes = [];
        if (failed > 0) notes.Add($"{Count(failed)} could not be fetched or shown.");
        if (large > 0) notes.Add($"{Count(large)} larger than 10 MB.");
        if (skipped > 0) notes.Add($"{Count(skipped)} skipped: a page's images have limits in number, size and time.");
        return (kept, notes.Count == 0 ? null : string.Join(' ', notes));

        static string Count(int count) => count == 1 ? "1 image" : $"{count} images";
    }

    /// <summary>One image of a page, with the same rules as for pages. A problem is told and not thrown, unless the
    /// time for all images is over.</summary>
    private async Task<(byte[]? Data, string From, Missed Missed)> ImageAsync(
        string written, Uri start, Uri page, string origin, CancellationToken cancel)
    {
        if (written.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return KeptImages.FromData(written) is { } inside ? (inside, origin, Missed.No) : (null, "", Missed.Failed);
        if (!Uri.TryCreate(start, written, out var address) || !IsWeb(address)) return (null, "", Missed.Failed);
        // As browsers do, a secure page's images are asked for securely.
        if (page.Scheme == Uri.UriSchemeHttps && address.Scheme == Uri.UriSchemeHttp)
            address = new UriBuilder(address) { Scheme = Uri.UriSchemeHttps, Port = address.IsDefaultPort ? -1 : address.Port }.Uri;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Wait);
        for (var again = false; ; again = true)
        {
            var at = address;
            try
            {
                for (var redirects = 0; redirects <= MaxRedirects; redirects++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, at);
                    request.Headers.Accept.ParseAdd("image/*");
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                        .WaitAsync(timeout.Token).ConfigureAwait(false);
                    if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                    {
                        var next = new Uri(at, location);
                        if (!IsWeb(next) || at.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                            return (null, "", Missed.Failed);
                        at = next;
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) return (null, "", Missed.Failed);
                    if (response.Content.Headers.ContentLength > MaxSize
                        || await ReadUpToLimitAsync(response.Content, timeout.Token).ConfigureAwait(false) is not { } bytes)
                        return (null, "", Missed.TooLarge);
                    return (bytes.ToArray(), address.AbsoluteUri, Missed.No);
                }
                break;
            }
            // A connection can be dropped by chance, above all one that is used again: one more try.
            catch (Exception e) when (!again && e is (HttpRequestException or IOException) && !timeout.IsCancellationRequested) { }
            // Whatever goes wrong with one image, the others are still to be fetched.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                break;
            }
        }
        cancel.ThrowIfCancellationRequested();
        return (null, "", Missed.Failed);
    }
}
