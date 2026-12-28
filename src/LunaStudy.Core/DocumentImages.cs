namespace LunaStudy.Core;

/// <summary>The images kept of one PDF or Word file, each content once, within the limits for one file.</summary>
internal sealed class DocumentImages
{
    private const int MaxImages = 300;

    /// <summary>What to say about a graph or picture that cannot be taken along.</summary>
    public const string Suggestion =
        "To include one, save it as an image and add it together with a .md or .html file that shows it.";

    private readonly Dictionary<string, SourceImage> files = new(StringComparer.Ordinal);
    private long bytes;

    public List<SourceImage> All { get; } = [];

    /// <summary>How many more can be kept.</summary>
    public int Room => MaxImages - All.Count;

    /// <summary>The image to show, or null if there is no room for it.</summary>
    public SourceImage? Keep(SourceImage image)
    {
        if (files.TryGetValue(image.File, out var first)) return image with { Origin = first.Origin };
        if (All.Count >= MaxImages || bytes + image.Bytes.Length > PackFile.MaxUnpackedBytes) return null;
        bytes += image.Bytes.Length;
        files.Add(image.File, image);
        All.Add(image);
        return image;
    }

    public static string Block(SourceImage image) => $"{image.Line}\n{image.SourceLine}";

    /// <summary>Such as "3 pictures are not included.", or nothing when there are none.</summary>
    public static void Tell(List<string> notes, int count, string one, string many)
    {
        if (count > 0) notes.Add($"{count} {(count == 1 ? one : many)}");
    }
}
