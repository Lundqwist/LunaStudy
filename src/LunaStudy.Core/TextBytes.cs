using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Makes text of the bytes of a file or a web page.</summary>
internal static partial class TextBytes
{
    /// <summary>A page says its character set near its start.</summary>
    private const int Head = 64 * 1024;

    [GeneratedRegex(@"<meta\b[^>]*?\bcharset\s*=\s*[""']?\s*(?<name>[-\w:.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharset();

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Goes by the byte order mark, then <paramref name="charset"/>, then what an HTML page says about
    /// itself, and otherwise takes it for UTF-8.</summary>
    /// <param name="oldIfNotUtf8">Takes text that is not valid UTF-8 for Windows-1252, as old Swedish text files
    /// are.</param>
    public static string Decode(byte[] data, string? charset = null, bool html = false, bool oldIfNotUtf8 = false)
    {
        foreach (var marked in (Encoding[])[Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode])
        {
            var mark = marked.Preamble;
            if (data.AsSpan().StartsWith(mark)) return marked.GetString(data.AsSpan(mark.Length));
        }

        var encoding = Named(charset);
        if (encoding is null && html)
        {
            var start = Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, Head));
            if (MetaCharset().Match(start) is { Success: true } meta) encoding = Named(meta.Groups["name"].Value);
            // What could be read to find this is not UTF-16.
            if (encoding is { CodePage: 1200 or 1201 }) encoding = Encoding.UTF8;
        }
        if (encoding is not null) return encoding.GetString(data);
        if (!oldIfNotUtf8) return Encoding.UTF8.GetString(data);
        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return Named("windows-1252")!.GetString(data);
        }
    }

    /// <summary>Null if there is no such character set here.</summary>
    private static Encoding? Named(string? name)
    {
        name = name?.Trim().Trim('"', '\'').ToLowerInvariant();
        if (string.IsNullOrEmpty(name)) return null;
        // As browsers do: text that says one of these often has characters that only Windows-1252 has.
        if (name is "iso-8859-1" or "latin1" or "us-ascii" or "ascii") name = "windows-1252";
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        // Not known, or not allowed, as UTF-7 is.
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
