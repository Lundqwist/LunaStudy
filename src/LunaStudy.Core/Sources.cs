namespace LunaStudy.Core;

/// <summary>An image of a source.</summary>
/// <param name="File">Its path in the pack, named after what is in it, so that the same image is stored once.</param>
/// <param name="Description">One line, without brackets.</param>
/// <param name="Origin">Its address, or the name of the document it is in.</param>
public sealed record SourceImage(string File, byte[] Bytes, string Description, string Origin)
{
    private const string SourceMark = "Image source: ";
    /// <summary>Starts the line with the words that are in a drawing. It goes after <see cref="SourceLine"/>.
    /// </summary>
    internal const string WordsMark = "Text in the image: ";

    public string MediaType => PackFile.MediaType(File) ?? "application/octet-stream";
    /// <summary>The line that shows it in a text.</summary>
    public string Line => $"![{Description}]({File})";
    /// <summary>The line that says where it is from. It goes after <see cref="Line"/>.</summary>
    public string SourceLine => SourceMark + Origin;

    /// <summary>The text without the lines of these images, as if it never had them.</summary>
    /// <param name="keepWords">Keeps what they say, for images that are left out though nobody asked for it.</param>
    internal static string Without(string text, IReadOnlyCollection<SourceImage> images, bool keepWords = false)
    {
        if (images.Count == 0) return text;
        var byFile = images.ToDictionary(i => i.File, StringComparer.Ordinal);
        var kept = new List<string>();
        // The source lines still to come for images that have been taken out.
        var waiting = new Dictionary<string, int>(StringComparer.Ordinal);
        var removed = false;
        var afterSource = false;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            var words = afterSource && trimmed.StartsWith(WordsMark, StringComparison.Ordinal);
            afterSource = false;
            if (words)
            {
                if (keepWords) kept.Add(line);
            }
            else if (FileOf(trimmed) is { } file && byFile.TryGetValue(file, out var image))
            {
                waiting[image.SourceLine] = waiting.GetValueOrDefault(image.SourceLine) + 1;
                removed = !keepWords;
                if (keepWords) kept.Add($"[Image: {DescriptionOf(trimmed)}]");
            }
            else if (waiting.GetValueOrDefault(trimmed) > 0)
            {
                waiting[trimmed]--;
                removed = true;
                afterSource = true;
            }
            // Not two blank lines where the image stood between two.
            else if (!(removed && trimmed.Length == 0 && (kept.Count == 0 || kept[^1].Trim().Length == 0)))
            {
                kept.Add(line);
                removed = false;
            }
        }
        if (removed && kept.Count > 0 && kept[^1].Trim().Length == 0) kept.RemoveAt(kept.Count - 1);
        return string.Join('\n', kept);
    }

    private static string DescriptionOf(string line) => line[2..line.LastIndexOf("](", StringComparison.Ordinal)];

    /// <summary>The path of a line that is an image with a path, or null.</summary>
    internal static string? FileOf(string line)
    {
        var start = line.LastIndexOf("](", StringComparison.Ordinal);
        return start >= 0 && line.StartsWith("![", StringComparison.Ordinal) && line.EndsWith(')')
            ? line[(start + 2)..^1]
            : null;
    }
}

/// <summary>The text of one source, in full.</summary>
/// <param name="Name">The title of the page or file, for headings.</param>
/// <param name="Origin">The web address or the file name.</param>
/// <param name="Text">Markdown or plain text, with the lines of <see cref="Images"/> where they stood.</param>
public sealed record SourceText(string Name, string Origin, string Text)
{
    /// <summary>The images the text shows, each file once.</summary>
    public IReadOnlyList<SourceImage> Images { get; init; } = [];

    /// <summary>The length of the text, without the lines of the images.</summary>
    public int Length => SourceImage.Without(Text, Images).Length;

    /// <summary>The source without one of its images and the lines that show it.</summary>
    public SourceText Without(SourceImage image) => this with
    {
        Text = SourceImage.Without(Text, [image]),
        Images = [.. Images.Where(i => i.File != image.File)],
    };
}

/// <summary>What came of one source: its text, or a problem to show. A note may go with the text, such as that some
/// pages were empty.</summary>
public sealed record SourceResult(string Origin, SourceText? Source, string? Problem, string? Note = null)
{
    /// <summary>With fewer characters than this, spaces not counted, there is almost no text to learn from.</summary>
    private const int MinText = 300;

    /// <summary>The names of the image files a local file asks for, whether they were there or not.</summary>
    internal IReadOnlySet<string> Wanted { get; init; } = None;

    /// <summary>One for all, so that two results of the same file are equal.</summary>
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    internal SourceResult Asking(IReadOnlySet<string> wanted) => wanted.Count == 0 ? this : this with { Wanted = wanted };

    /// <summary>The text as a source, or <paramref name="tooLittle"/> as the problem if there is almost none.</summary>
    /// <param name="imagesEnough">A file that has images is worth taking with little text, unlike a web page, which
    /// then likely only asks for a login.</param>
    public static SourceResult Of(
        string name, string origin, string text, string? note = null, string tooLittle = "It has almost no text.",
        IReadOnlyList<SourceImage>? images = null, bool imagesEnough = true) =>
        !(imagesEnough && images is { Count: > 0 })
            && SourceImage.Without(text, images ?? []).Count(c => !char.IsWhiteSpace(c)) < MinText
            ? new SourceResult(origin, null, tooLittle)
            : new SourceResult(origin, new SourceText(name, origin, text) { Images = images is { Count: > 0 } ? images : [] }, null, note);
}
