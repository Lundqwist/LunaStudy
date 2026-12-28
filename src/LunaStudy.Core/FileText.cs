namespace LunaStudy.Core;

/// <summary>Reads the user's own files. The file name's ending says how. No image is fetched for them: those inside
/// a file and those picked with it are used.</summary>
public static class FileText
{
    private static readonly IReadOnlyDictionary<string, byte[]> NoImages = new Dictionary<string, byte[]>();

    private static readonly Dictionary<string, Func<string, byte[], SourceResult>> Readers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = (name, data) => Markdown(name, data, NoImages),
        [".markdown"] = (name, data) => Markdown(name, data, NoImages),
        [".txt"] = Plain,
        [".html"] = (name, data) => Html(name, data, NoImages),
        [".htm"] = (name, data) => Html(name, data, NoImages),
        [".pdf"] = (name, data) => PdfText.Read(name, data),
        [".docx"] = WordText.Read,
        // Only to say that it must be saved as .docx first.
        [".doc"] = WordText.Read,
    };

    /// <summary>The endings that can be read, each with its dot.</summary>
    public static IReadOnlyCollection<string> Endings { get; } = [.. Readers.Keys.Where(ending => ending != ".doc")];

    /// <param name="data">The whole file, or nothing if the device could not read it.</param>
    /// <param name="images">The image files picked together with it, by name. Only web pages and Markdown use them.
    /// </param>
    /// <param name="drawer">Draws the figures of a PDF, where that can be done.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    public static SourceResult Read(string name, byte[] data, IReadOnlyDictionary<string, byte[]>? images = null,
        IPdfDrawer? drawer = null, CancellationToken cancel = default)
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
            if (Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                return PdfText.Read(name, data, drawer, cancel);
            return reader(name, data);
        }
        // Whatever is wrong with one file, the others are still to be read.
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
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
            if ((image.Drawing ?? files.Find(image.Addresses)) is { } bytes && !kept.Add(image, bytes, name))
                files.Rejected(bytes);
        var (title, text) = page.Read(kept.Of);
        return SourceResult.Of(title.Length > 0 ? title : Path.GetFileNameWithoutExtension(name), name, text,
            files.Note, images: kept.All).Asking(files.Wanted);
    }

    private static SourceResult Markdown(string name, byte[] data, IReadOnlyDictionary<string, byte[]> picked)
    {
        var files = new Files(picked);
        var images = new MarkdownImages(name, files);
        var text = images.Place(TextBytes.Decode(data, oldIfNotUtf8: true));
        return SourceResult.Of(Path.GetFileNameWithoutExtension(name), name, text, files.Note, images: images.All)
            .Asking(files.Wanted);
    }

    /// <summary>Finds the images of one file, and counts those that are not there or cannot be used.</summary>
    internal sealed class Files(IReadOnlyDictionary<string, byte[]> picked)
    {
        private int missing;
        private int unusable;

        public HashSet<string> Wanted { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Note
        {
            get
            {
                List<string> notes = [];
                if (missing > 0)
                    notes.Add($"{missing} {(missing == 1 ? "image is" : "images are")} not included. Nothing is fetched " +
                        "for a file: add the image files together with it.");
                if (unusable > 0)
                    notes.Add($"{unusable} {(unusable == 1 ? "image" : "images")} could not be used: larger than 10 MB, " +
                        "or not an image that can be shown.");
                return notes.Count == 0 ? null : string.Join(' ', notes);
            }
        }

        public byte[]? Find(IReadOnlyList<string> addresses)
        {
            byte[]? found = null;
            var broken = false;
            foreach (var address in addresses)
            {
                if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    found ??= KeptImages.FromData(address);
                    broken = found is null;
                }
                else if (HtmlImage.FileName(address) is { } file)
                {
                    var remote = address.StartsWith("//") || address.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
                        || address.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
                    if (remote) continue;
                    Wanted.Add(file);
                    found ??= picked.GetValueOrDefault(file);
                }
            }
            if (found is null)
                if (broken) unusable++;
                else missing++;
            return found;
        }

        /// <summary>Told of an image that was found and not taken.</summary>
        public void Rejected(byte[] data)
        {
            if (ImageFilter.Unusable(data)) unusable++;
        }
    }
}
