using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>A pack as one file: Markdown, or a zip of the Markdown and its images.</summary>
public static partial class PackFile
{
    public const int MaxImageBytes = 10 * 1024 * 1024;
    public const int MaxUnpackedBytes = 100 * 1024 * 1024;
    private const int MaxNameLength = 80;
    /// <summary>The research file in a written zip and in an imported pack folder.</summary>
    internal const string MarkdownName = "pack.md";

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(COM|LPT)[\d¹²³]) *(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    /// <summary>The file ending and the bytes: ".md" for a pack without images, ".zip" with them.</summary>
    public static (string Extension, byte[] Data) Write(Pack pack)
    {
        var markdown = Encoding.UTF8.GetBytes(ResearchWriter.Write(pack));
        var images = pack.AllImages.DistinctBy(i => (i.File, i.Hash)).ToList();
        if (images.Count == 0) return (".md", markdown);

        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(MarkdownName, markdown);
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var image in images)
            {
                var data = pack.ReadImage(image)
                    ?? throw new InvalidDataException($"The image \"{image.File}\" is missing or has changed.");
                if (added.Add(image.File)) Add(image.File, data.Bytes);
            }

            void Add(string name, byte[] data)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return (".zip", file.ToArray());
    }

    /// <summary>A suggested file name made safe to save under, with its ending kept. Never empty.</summary>
    public static string SafeFileName(string suggestedName)
    {
        // Not with Path, which would read a "/" in a title as a folder.
        var dot = suggestedName.LastIndexOf('.');
        return dot >= 0 && suggestedName[(dot + 1)..] is { Length: > 0 } ending && ending.All(char.IsAsciiLetterOrDigit)
            ? FileName(suggestedName[..dot]) + "." + ending
            : FileName(suggestedName);
    }

    /// <summary>A title as a file name that Windows allows: no forbidden or reserved names, and short enough to
    /// leave room for the folders under it.</summary>
    internal static string FileName(string title)
    {
        var name = string.Concat(title.Where(c => !char.IsControl(c) && "<>:\"/\\|?*".IndexOf(c) < 0)).Trim(' ', '.');
        if (name.Length > MaxNameLength)
        {
            // Not between the two halves of one character.
            var length = char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
            name = name[..length].TrimEnd(' ', '.');
        }
        if (name.Length == 0) return "pack";
        return DeviceName().IsMatch(name) ? "_" + name : name;
    }

    /// <summary>Whether a relative path stays inside its folder, on Windows as well as elsewhere.</summary>
    internal static bool IsSafePath(string path) =>
        path.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) < 0
        && !path.Any(char.IsControl)
        // No empty parts, so no leading "/". Windows drops trailing dots and spaces, which also rules out "..".
        && path.Split('/').All(part => part.Length > 0 && part[^1] is not ('.' or ' ') && !DeviceName().IsMatch(part));

    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
    };

    /// <summary>The endings of the images that can be shown, each with its dot.</summary>
    public static IReadOnlyCollection<string> ImageEndings => MediaTypes.Keys;

    internal static string? MediaType(string file) => MediaTypes.GetValueOrDefault(Path.GetExtension(file));

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var value = (uint)n;
        for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
        return value;
    }).ToArray();

    /// <summary>The checksum a zip states for each entry.</summary>
    internal static uint Crc32(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data) crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        return ~crc;
    }

    /// <summary>The hash of a usable image, or what is wrong with it.</summary>
    internal static (string Hash, string? Problem) Check(string file, Func<string, byte[]?> source)
    {
        if (new[] { "http:", "https:", "data:", "//" }.Any(a => file.StartsWith(a, StringComparison.OrdinalIgnoreCase)))
            return ("", "is an address, and only files in the zip can be shown");
        if (!IsSafePath(file)) return ("", "has a path that is not allowed");
        if (MediaType(file) is not { } type) return ("", "is not a png, jpg, gif, webp or svg file");
        byte[]? data;
        try
        {
            data = source(file);
        }
        catch (DamagedEntryException)
        {
            return ("", "is damaged");
        }
        if (data is null) return ("", "was not found");
        if (data.Length > MaxImageBytes) return ("", "is larger than 10 MB");
        if (!IsOfType(data, type)) return ("", "does not hold what its file ending says");
        return (Hash(data), null);
    }

    /// <summary>Reads to the end, or until <paramref name="max"/> bytes.</summary>
    internal static byte[] ReadUpTo(Stream stream, int max)
    {
        var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while (result.Length < max && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, max - result.Length))) > 0)
            result.Write(buffer, 0, read);
        return result.ToArray();
    }

    private static bool IsOfType(byte[] data, string type)
    {
        ReadOnlySpan<byte> bytes = data;
        return type switch
        {
            "image/png" => bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            "image/jpeg" => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
            "image/gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
            "image/webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
            _ => IsSvg(data),
        };
    }

    /// <summary>Whether the first element, after any declaration and comments, is "svg".</summary>
    private static bool IsSvg(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data));
        var text = reader.ReadToEnd().AsSpan().TrimStart();
        while (true)
        {
            var end = text.StartsWith("<?") ? "?>"
                : text.StartsWith("<!--") ? "-->"
                // A document type may list entities in brackets.
                : text.StartsWith("<!DOCTYPE") ? (text.IndexOf('[') is var open && open >= 0 && open < text.IndexOf('>') ? "]>" : ">")
                : null;
            if (end is null) break;
            var at = text.IndexOf(end);
            if (at < 0) return false;
            text = text[(at + end.Length)..].TrimStart();
        }
        return text.StartsWith("<svg") && text.Length > 4 && (char.IsWhiteSpace(text[4]) || text[4] is '>' or '/');
    }
}

/// <summary>A zip entry whose bytes do not match its checksum.</summary>
internal sealed class DamagedEntryException : Exception;
