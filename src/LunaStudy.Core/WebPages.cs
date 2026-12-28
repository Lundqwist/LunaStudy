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

    private readonly HttpClient http;

    /// <param name="handler">For tests. Redirects are followed here, so it must not follow them itself.</param>
    public WebPages(HttpMessageHandler? handler = null)
    {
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
                return await ReadAsync(origin, at, response.Content, timeout).ConfigureAwait(false);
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

    private static async Task<SourceResult> ReadAsync(string origin, Uri at, HttpContent content, CancellationTokenSource timeout)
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

        using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var data = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        // Stopped as soon as it is too large, whatever the site said its size was.
        while ((read = await stream.ReadAsync(buffer, cancel).AsTask().WaitAsync(cancel).ConfigureAwait(false)) > 0)
        {
            if (data.Length + read > MaxSize) return Failed(tooLarge);
            data.Write(buffer, 0, read);
        }

        if (pdf)
        {
            // The page has answered. Reading a long PDF has a time limit of its own.
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var name = Uri.UnescapeDataString(at.Segments[^1]).Trim('/');
            var result = await Task.Run(() => PdfText.Read(name, data.ToArray()), cancel).WaitAsync(cancel).ConfigureAwait(false);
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

        var text = TextBytes.Decode(data.ToArray(), content.Headers.ContentType?.CharSet, html);
        var title = "";
        if (html) (title, text) = HtmlText.Read(text);
        return SourceResult.Of(title.Length > 0 ? title : origin, origin, text,
            tooLittle: "The page has almost no text. It may need a login or be built by scripts.");
    }
}
