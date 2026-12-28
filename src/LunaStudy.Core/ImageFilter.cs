using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LunaStudy.Core;

/// <summary>
/// Tells images that carry information from logos, icons and decoration, and reads what is needed of them. The
/// data is not trusted: its type is told from the bytes, and no size in it is relied on. In doubt, an image is kept.
/// </summary>
public static partial class ImageFilter
{
    private const int MinSide = 100;
    /// <summary>Without a description or caption, a small image is taken for decoration.</summary>
    private const int MinSideUndescribed = 200;
    private const int MaxDescription = 300;
    /// <summary>A view box says no size in pixels, but one this small is a sign's.</summary>
    private const int MaxSignBox = 64;
    public const string NoDescription = "Image";

    /// <summary>The words of a class, id or file name, also where a capital letter starts one.</summary>
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})|[^\p{L}]+")]
    private static partial Regex BetweenWords();

    [GeneratedRegex(@"^(logo|icon|avatar|sprite|emoji|badge)s?$", RegexOptions.IgnoreCase)]
    private static partial Regex DecorationWord();

    [GeneratedRegex(@"^\s*(?<number>\d{1,9}(\.\d{1,9})?)\s*(?<unit>px|pt|pc|mm|cm|in)?\s*$")]
    private static partial Regex Length();

    /// <summary>Whether the markup says that this is no information.</summary>
    /// <param name="names">The class, id and file name of the image.</param>
    public static bool IsDecoration(IEnumerable<string?> names, string? role = null) =>
        role?.Trim().ToLowerInvariant() is "presentation" or "none"
        || names.Any(name => name is not null && BetweenWords().Split(name).Any(DecorationWord().IsMatch));

    /// <summary>The ending of the file that the bytes are, or null if they are no image that can be shown.</summary>
    public static string? Ending(byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return ".png";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return ".gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return ".webp";
        return SvgCleaner.IsSvg(data) ? ".svg" : null;
    }

    /// <summary>The image as it is to be kept, or null if it is too small, damaged or no image. An SVG is cleaned
    /// of all that could run or load anything.</summary>
    /// <param name="description">What the document says the image shows, or empty.</param>
    /// <param name="captioned">Whether a caption goes with it.</param>
    public static SourceImage? Take(byte[] data, string description, string origin, bool captioned = false)
    {
        if (data.Length > PackFile.MaxImageBytes || Ending(data) is not { } ending) return null;
        if (ending == ".svg")
        {
            if (SvgCleaner.Clean(data) is not { } clean || clean.Length > PackFile.MaxImageBytes) return null;
            data = clean;
        }
        var described = OneLine(description);
        var size = Size(data);
        // A photo or drawing that gives no size cannot be shown. An SVG need not give one.
        if (size is null && ending != ".svg") return null;
        if (size is null && described.Length == 0 && !captioned && ViewBox(data) is var (wide, high)
            && Math.Max(wide, high) <= MaxSignBox && !HasText(data))
            return null;
        if (size is var (width, height))
        {
            var least = Math.Min(width, height);
            if (least < MinSide || least < MinSideUndescribed && described.Length == 0 && !captioned) return null;
        }
        return new SourceImage($"images/{PackFile.Hash(data).ToLowerInvariant()}{ending}", data,
            described.Length > 0 ? described : NoDescription, origin);
    }

    /// <summary>A description as it is kept with an image.</summary>
    internal static string Described(string description) =>
        OneLine(description) is { Length: > 0 } line ? line : NoDescription;

    /// <summary>Whether an image that is not taken could not be used, unlike one that is left out for being small.
    /// </summary>
    internal static bool Unusable(byte[] data)
    {
        if (data.Length > PackFile.MaxImageBytes || Ending(data) is not { } ending) return true;
        var size = Size(data);
        if (ending != ".svg") return size is null;
        return SvgCleaner.Clean(data) is null && !(size is var (width, height) && Math.Min(width, height) < MinSide);
    }

    private static bool HasText(byte[] cleaned) => XDocument.Load(new MemoryStream(cleaned)).Descendants()
        .Any(e => e.Name.LocalName == "text" && !string.IsNullOrWhiteSpace(e.Value));

    /// <summary>The whole description on one line, if it is too long to be kept with the image, or null. It then
    /// goes into the text by the image.</summary>
    public static string? TooLong(string description) =>
        ResearchBuilder.OneLine(description) is { Length: > MaxDescription } line ? DocumentRead.NotHeading(line) : null;

    /// <summary>A description on one line, and without what would end it in an image line.</summary>
    private static string OneLine(string text)
    {
        var line = ResearchBuilder.OneLine(text).Replace('[', '(').Replace(']', ')').Replace('\\', '/');
        if (line.Length <= MaxDescription) return line;
        return line[..(char.IsHighSurrogate(line[MaxDescription - 1]) ? MaxDescription - 1 : MaxDescription)];
    }

    /// <summary>Width and height in pixels as the data gives them, or null if it does not.</summary>
    public static (int Width, int Height)? Size(byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        var size = Ending(data) switch
        {
            ".png" when bytes.Length >= 24 && bytes[12..].StartsWith("IHDR"u8) =>
                (BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..])),
            ".gif" when bytes.Length >= 10 =>
                (BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..])),
            ".jpg" => JpegSize(bytes),
            ".webp" => WebpSize(bytes),
            ".svg" => SvgSize(data),
            _ => default((int, int)?),
        };
        return size is var (width, height) && width > 0 && height > 0 ? size : null;
    }

    /// <summary>Goes from one segment to the next until the one that starts the picture.</summary>
    private static (int, int)? JpegSize(ReadOnlySpan<byte> bytes)
    {
        var at = 2;
        while (at + 1 < bytes.Length && bytes[at] == 0xFF)
        {
            var marker = bytes[at + 1];
            // Fill bytes, and markers that have no length.
            if (marker == 0xFF) { at++; continue; }
            if (marker is 0x01 or >= 0xD0 and <= 0xD8) { at += 2; continue; }
            if (at + 4 > bytes.Length) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return at + 9 <= bytes.Length
                    ? (BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 5)..]))
                    : null;
            if (length < 2 || marker is 0xD9 or 0xDA) break;
            at += 2 + length;
        }
        return null;
    }

    private static (int, int)? WebpSize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 30) return null;
        var kind = bytes[12..16];
        if (kind.SequenceEqual("VP8 "u8) && bytes[23..26].SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A]))
            return (BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]) & 0x3FFF);
        if (kind.SequenceEqual("VP8L"u8) && bytes[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..]);
            return ((int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1);
        }
        if (kind.SequenceEqual("VP8X"u8))
            return ((bytes[24] | bytes[25] << 8 | bytes[26] << 16) + 1, (bytes[27] | bytes[28] << 8 | bytes[29] << 16) + 1);
        return null;
    }

    private static (int, int)? SvgSize(byte[] data) => OfRoot(data, root =>
        Pixels(root.GetAttribute("width")) is { } width && Pixels(root.GetAttribute("height")) is { } height
            ? (width, height)
            : default((int, int)?));

    private static (int, int)? ViewBox(byte[] data) => OfRoot(data, root =>
        root.GetAttribute("viewBox")?.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            is [_, _, var w, var h] && Pixels(w) is { } wide && Pixels(h) is { } high
            ? (wide, high)
            : default((int, int)?));

    private static (int, int)? OfRoot(byte[] data, Func<XmlReader, (int, int)?> read)
    {
        try
        {
            using var reader = SvgCleaner.Open(data);
            return reader.MoveToContent() == XmlNodeType.Element ? read(reader) : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static int? Pixels(string? text)
    {
        if (text is null || Length().Match(text) is not { Success: true } length) return null;
        var each = length.Groups["unit"].Value switch
        {
            "pt" => 4.0 / 3, "pc" => 16, "mm" => 96 / 25.4, "cm" => 96 / 2.54, "in" => 96, _ => 1,
        };
        return (int)Math.Min(double.Parse(length.Groups["number"].Value, CultureInfo.InvariantCulture) * each, int.MaxValue);
    }
}
