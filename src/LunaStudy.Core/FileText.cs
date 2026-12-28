using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Reads the user's own files. The file name's ending says how. No image is fetched for them: those inside
/// a file and those picked with it are used.</summary>
public static partial class FileText
{
    [GeneratedRegex(@"\\([\[\]\\])")]
    private static partial Regex EscapedInDescription();

    private static readonly IReadOnlyDictionary<string, byte[]> NoImages = new Dictionary<string, byte[]>();

    /// <summary>A line that is one image and nothing else.</summary>
    [GeneratedRegex(@"^[ \t]*!\[(?<alt>(?:\\.|[^\]\\])*)\]\(\s*(?<path><[^<>]*>|(?>(?:[^()\s]|\([^()\s]*\))*))(\s+""[^""]*"")?\s*\)[ \t\r]*$",
        RegexOptions.Multiline)]
    private static partial Regex ImageLine();

    private static readonly Dictionary<string, Func<string, byte[], SourceResult>> Readers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = (name, data) => Markdown(name, data, NoImages),
        [".markdown"] = (name, data) => Markdown(name, data, NoImages),
        [".txt"] = Plain,
        [".html"] = (name, data) => Html(name, data, NoImages),
        [".htm"] = (name, data) => Html(name, data, NoImages),
        [".pdf"] = PdfText.Read,
        [".docx"] = WordText.Read,
        // Only to say that it must be saved as .docx first.
        [".doc"] = WordText.Read,
    };

    /// <summary>The endings that can be read, each with its dot.</summary>
    public static IReadOnlyCollection<string> Endings { get; } = [.. Readers.Keys.Where(ending => ending != ".doc")];

    /// <param name="data">The whole file, or nothing if the device could not read it.</param>
    /// <param name="images">The image files picked together with it, by name. Only web pages and Markdown use them.
    /// </param>
    public static SourceResult Read(string name, byte[] data, IReadOnlyDictionary<string, byte[]>? images = null)
    {
        if (!Readers.TryGetValue(Path.GetExtension(name), out var reader))
            return new SourceResult(name, null, $"This type of file cannot be read. These can: {string.Join(", ", Endings)}.");
        if (data.Length == 0) return new SourceResult(name, null, "The file is empty or could not be read.");
        try
        {
            if (images is not null)
                switch (Path.GetExtension(name).ToLowerInvariant())
                {
                    case ".md" or ".markdown": return Markdown(name, data, images);
                    case ".html" or ".htm": return Html(name, data, images);
                }
            return reader(name, data);
        }
        // Whatever is wrong with one file, the others are still to be read.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new SourceResult(name, null, "The file could not be read.");
        }
    }

    private static SourceResult Plain(string name, byte[] data) =>
        SourceResult.Of(Path.GetFileNameWithoutExtension(name), name, TextBytes.Decode(data, oldIfNotUtf8: true));

    private static SourceResult Html(string name, byte[] data, IReadOnlyDictionary<string, byte[]> picked)
    {
        var page = new HtmlText.Reading(TextBytes.Decode(data, html: true, oldIfNotUtf8: true));
        var files = new Files(picked);
        var kept = new KeptImages();
        foreach (var image in page.Images())
            if ((image.Drawing ?? files.Find(image.Addresses)) is { } bytes) kept.Add(image, bytes, name);
        var (title, text) = page.Read(kept.Of);
        return SourceResult.Of(title.Length > 0 ? title : Path.GetFileNameWithoutExtension(name), name, text,
            files.Note, images: kept.All).Asking(files.Wanted);
    }

    /// <summary>The text with the lines of the images that are there made ready for the pack. Other lines stay as
    /// they are.</summary>
    private static SourceResult Markdown(string name, byte[] data, IReadOnlyDictionary<string, byte[]> picked)
    {
        var files = new Files(picked);
        var kept = new Dictionary<string, SourceImage>(StringComparer.Ordinal);
        var text = ImageLine().Replace(TextBytes.Decode(data, oldIfNotUtf8: true), line =>
        {
            var address = line.Groups["path"].Value.Trim('<', '>').Trim();
            var description = EscapedInDescription().Replace(line.Groups["alt"].Value, "$1").Trim();
            var end = line.Value.EndsWith('\r') ? "\r" : "";
            if (!ImageFilter.IsDecoration([HtmlImage.FileName(address)])
                && files.Find([address]) is { } bytes
                && ImageFilter.Take(bytes, description, name) is { } image)
            {
                kept.TryAdd(image.File, image);
                var rest = ImageFilter.TooLong(description) is { } full ? $"\n\n{full}" : "";
                return $"{image.Line}\n{image.SourceLine}{rest}{end}";
            }
            // An image inside the file would otherwise be counted as a very long text.
            if (!address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return line.Value;
            return (description.Length > 0 ? $"[Image: {description}]" : "[Image]") + end;
        });
        return SourceResult.Of(Path.GetFileNameWithoutExtension(name), name, text, files.Note,
            images: [.. kept.Values]).Asking(files.Wanted);
    }

    /// <summary>Finds the images of one file, and counts those that are not there.</summary>
    private sealed class Files(IReadOnlyDictionary<string, byte[]> picked)
    {
        private int missing;

        public HashSet<string> Wanted { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Note => missing == 0 ? null
            : $"{missing} {(missing == 1 ? "image is" : "images are")} not included. Nothing is fetched for a file: " +
              "add the image files together with it.";

        public byte[]? Find(IReadOnlyList<string> addresses)
        {
            byte[]? found = null;
            foreach (var address in addresses)
            {
                if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    found ??= KeptImages.FromData(address);
                else if (HtmlImage.FileName(address) is { } file)
                {
                    var remote = address.StartsWith("//") || address.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
                        || address.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
                    if (remote) continue;
                    Wanted.Add(file);
                    found ??= picked.GetValueOrDefault(file);
                }
            }
            if (found is null) missing++;
            return found;
        }
    }
}
