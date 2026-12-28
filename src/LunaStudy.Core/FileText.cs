namespace LunaStudy.Core;

/// <summary>Reads the user's own files. The file name's ending says how.</summary>
public static class FileText
{
    private static readonly Dictionary<string, Func<string, byte[], SourceResult>> Readers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = Plain,
        [".markdown"] = Plain,
        [".txt"] = Plain,
        [".html"] = Html,
        [".htm"] = Html,
        [".pdf"] = PdfText.Read,
        [".docx"] = WordText.Read,
        // Only to say that it must be saved as .docx first.
        [".doc"] = WordText.Read,
    };

    /// <summary>The endings that can be read, each with its dot.</summary>
    public static IReadOnlyCollection<string> Endings { get; } = [.. Readers.Keys.Where(ending => ending != ".doc")];

    /// <param name="data">The whole file, or nothing if the device could not read it.</param>
    public static SourceResult Read(string name, byte[] data)
    {
        if (!Readers.TryGetValue(Path.GetExtension(name), out var reader))
            return new SourceResult(name, null, $"This type of file cannot be read. These can: {string.Join(", ", Endings)}.");
        if (data.Length == 0) return new SourceResult(name, null, "The file is empty or could not be read.");
        try
        {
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

    private static SourceResult Html(string name, byte[] data)
    {
        var (title, text) = HtmlText.Read(TextBytes.Decode(data, html: true, oldIfNotUtf8: true));
        return SourceResult.Of(title.Length > 0 ? title : Path.GetFileNameWithoutExtension(name), name, text);
    }
}
