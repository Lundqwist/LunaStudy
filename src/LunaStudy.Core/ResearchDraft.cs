using System.Security.Cryptography;

namespace LunaStudy.Core;

/// <summary>How a text's length is for making questions.</summary>
public enum TextLength { Short, Enough, Long }

/// <summary>One source of new research, a web address or a file, and what came of reading it.</summary>
public sealed class DraftSource
{
    internal DraftSource(string origin, string key, string? fileHash, byte[] data) =>
        (Origin, Key, FileHash, Data) = (origin, key, fileHash, data);

    /// <summary>The web address or the file name.</summary>
    public string Origin { get; }
    public bool IsFile => FileHash is not null;
    /// <summary>Null until it has been read.</summary>
    public SourceResult? Result
    {
        get => result;
        internal set
        {
            read = value;
            Show();
        }
    }

    /// <summary>The images of its text, without those taken away.</summary>
    public IReadOnlyList<SourceImage> Images => result?.Source?.Images ?? [];

    /// <summary>The parts of its text, each ticked if it is to get questions. None until it has been read.</summary>
    public IReadOnlyList<SourcePart> Parts { get; private set; } = [];

    private SourceResult? result;
    /// <summary>As it was read, with all images.</summary>
    private SourceResult? read;
    private readonly HashSet<string> takenAway = new(StringComparer.Ordinal);

    internal void TakeAway(SourceImage image)
    {
        if (takenAway.Add(image.File)) Show();
    }

    private void Show()
    {
        var source = read?.Source;
        foreach (var image in source?.Images.Where(i => takenAway.Contains(i.File)).ToList() ?? [])
            source = source!.Without(image);
        result = source is null ? read : read! with { Source = source };

        // The ticks stay with the headings they were set on.
        var earlier = Parts.GroupBy(p => p.Heading).ToDictionary(g => g.Key, g => new Queue<bool>(g.Select(p => p.Ticked)));
        Parts = source is null ? [] : ResearchBuilder.Parts(source);
        foreach (var part in Parts)
            if (earlier.TryGetValue(part.Heading, out var ticks) && ticks.TryDequeue(out var ticked))
                part.Ticked = ticked;
    }

    /// <summary>The length of its text in the ticked parts: all of it when every part is ticked.</summary>
    internal int Characters =>
        Result?.Source is { } source && Parts.Any(p => p.Ticked)
            ? Math.Max(0, source.Length - Parts.Where(p => !p.Ticked).Sum(p => p.Characters))
            : 0;

    /// <summary>Tells addresses that are the same page, or files with the same name.</summary>
    internal string Key { get; }
    internal string? FileHash { get; }
    /// <summary>The bytes of a file, until its text has been read.</summary>
    internal byte[] Data { get; set; }
}

/// <summary>
/// New research that is being put together: its title and sources. Kept apart from the screens, so that what is
/// added and read is still there when the user comes back. Used from the screen's thread.
/// </summary>
/// <param name="drawer">Draws the figures of PDF files, where that can be done.</param>
public sealed class ResearchDraft(IPdfDrawer? drawer = null)
{
    /// <summary>With fewer characters than this in all, the text may not be enough for all the questions.</summary>
    public const int ShortText = 20_000;
    /// <summary>From this many characters on, the first pass alone can take hours.</summary>
    public const int LongText = 60_000;

    private readonly List<DraftSource> sources = [];
    /// <summary>The image files picked, for own web pages and Markdown files that show them.</summary>
    private readonly Dictionary<string, byte[]> pictures = new(StringComparer.OrdinalIgnoreCase);

    public string Title { get; set; } = "";
    /// <summary>Addresses that are typed and not yet added, one per line.</summary>
    public string NewAddresses { get; set; } = "";
    public IReadOnlyList<DraftSource> Sources => sources;

    /// <summary>The names of the image files that have been added. They are no sources of their own.</summary>
    public IReadOnlyCollection<string> ImageFiles => pictures.Keys;
    /// <summary>The image files that no file asks for. None while something is not read, as that may.</summary>
    public IReadOnlyList<string> UnusedImageFiles =>
        Unread > 0 ? [] : [.. pictures.Keys.Where(name => !sources.Any(s => s.Result?.Wanted.Contains(name) == true))];

    /// <summary>The texts that have been read, in full.</summary>
    public IReadOnlyList<SourceText> Texts => [.. sources.Select(s => s.Result?.Source).OfType<SourceText>()];
    /// <summary>The length of the text that questions are made from.</summary>
    public int Characters => sources.Sum(s => s.Characters);
    /// <summary>Whether any part of the texts is to get questions.</summary>
    public bool AnyTicked => sources.Any(s => s.Parts.Any(p => p.Ticked));
    /// <summary>The texts that have been read, each with the places of the parts that are not ticked, as
    /// <see cref="ResearchBuilder.BuildChosen"/> takes them. A copy, which later ticks do not change.</summary>
    public IReadOnlyList<(SourceText Source, IReadOnlySet<int> LeftOut)> Chosen =>
    [
        .. from source in sources
           where source.Result?.Source is not null
           select (source.Result!.Source!, (IReadOnlySet<int>)source.Parts.Index()
               .Where(p => !p.Item.Ticked).Select(p => p.Index).ToHashSet()),
    ];
    /// <summary>The number of sources not yet read.</summary>
    public int Unread => sources.Count(s => s.Result is null);
    public int Failed => sources.Count(s => s.Result is { Source: null });
    /// <summary>Whether there is something to make research from, and nothing added that would be left out.</summary>
    public bool Complete => string.IsNullOrWhiteSpace(NewAddresses) && Unread == 0 && Texts.Count > 0;

    public static TextLength LengthOf(int characters) =>
        characters < ShortText ? TextLength.Short : characters < LongText ? TextLength.Enough : TextLength.Long;

    /// <summary>The pack that research with this title would replace, or null. As in the library, a title that
    /// differs only in letter case is the same.</summary>
    public static Pack? Replaced(string title, IEnumerable<Pack> packs)
    {
        var wanted = ResearchBuilder.OneLine(title);
        return wanted.Length == 0 ? null
            : packs.FirstOrDefault(p => p.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Moves the typed addresses to the sources. One that failed before is to be read again.</summary>
    /// <returns>The addresses that were already there.</returns>
    public IReadOnlyList<string> AddAddresses()
    {
        var already = new List<string>();
        foreach (var (key, address) in WebPages.Addresses(NewAddresses))
        {
            var at = sources.FindIndex(s => !s.IsFile && s.Key == key);
            if (at < 0) sources.Add(new DraftSource(address, key, null, []));
            else if (sources[at].Result is { Source: null }) sources[at].Result = null;
            else already.Add(address);
        }
        NewAddresses = "";
        return already;
    }

    /// <summary>Adds files. A file with the name of one that failed takes its place. Image files are kept for the
    /// web pages and Markdown files that show them, also those already read.</summary>
    /// <returns>The names of the files that were already there, with the same content.</returns>
    public IReadOnlyList<string> AddFiles(IEnumerable<(string Name, byte[] Data)> files)
    {
        var already = new List<string>();
        var newImages = new List<string>();
        foreach (var (name, data) in files)
        {
            if (PackFile.MediaType(name) is not null)
            {
                if (pictures.TryGetValue(name, out var old) && old.AsSpan().SequenceEqual(data)) already.Add(name);
                else
                {
                    pictures[name] = data;
                    newImages.Add(name);
                }
                continue;
            }
            var hash = Convert.ToHexString(SHA256.HashData(data));
            var key = name.ToUpperInvariant();
            var added = new DraftSource(name, key, hash, data);
            var same = sources.FindIndex(s => s.IsFile && s.Key == key && s.FileHash == hash);
            if (same >= 0)
            {
                if (sources[same].Result is { Source: null }) sources[same] = added;
                else already.Add(name);
                continue;
            }
            var failed = sources.FindIndex(s => s.IsFile && s.Key == key && s.Result is { Source: null });
            if (failed >= 0) sources[failed] = added;
            else sources.Add(added);
        }
        ReadAgain(newImages);
        return already;
    }

    public void RemoveImageFile(string name)
    {
        if (pictures.Remove(name)) ReadAgain([name]);
    }

    /// <summary>Takes one image out of a source, with its lines.</summary>
    public void RemoveImage(DraftSource source, SourceImage image) => source.TakeAway(image);

    /// <summary>Reads the files that ask for any of these image files once more.</summary>
    private void ReadAgain(IReadOnlyList<string> names)
    {
        foreach (var source in sources.Where(s => s.Data.Length > 0 && s.Result is { } r && names.Any(r.Wanted.Contains)))
            source.Result = FileText.Read(source.Origin, source.Data, pictures);
    }

    public void Remove(DraftSource source) => sources.Remove(source);

    public void Clear()
    {
        sources.Clear();
        pictures.Clear();
        Title = "";
        NewAddresses = "";
    }

    /// <summary>Reads the sources not yet read, one at a time, so that a cancel keeps what was read before it.
    /// A good source is never read again.</summary>
    /// <param name="failedToo">Also reads those that failed before.</param>
    /// <param name="progress">Told before each source is read.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    public async Task ReadAsync(
        WebPages pages, bool failedToo = false, IProgress<(int Number, int Count, string Origin)>? progress = null,
        CancellationToken cancel = default)
    {
        var wanted = sources.Where(s => s.Result is null || failedToo && s.Result.Source is null).ToList();
        for (var i = 0; i < wanted.Count; i++)
        {
            var source = wanted[i];
            cancel.ThrowIfCancellationRequested();
            progress?.Report((i + 1, wanted.Count, source.Origin));
            var data = source.Data;
            var images = new Dictionary<string, byte[]>(pictures, StringComparer.OrdinalIgnoreCase);
            source.Result = source.IsFile
                // Reading a long PDF takes a while. A cancel does not wait for it.
                ? await Task.Run(() => FileText.Read(source.Origin, data, images, drawer, cancel), cancel)
                    .WaitAsync(cancel)
                : (await pages.FetchAsync(source.Origin, cancel: cancel))[0];
            // The text is kept, so the file is not needed any more, unless image files may still be added for it.
            if (source.Result.Source is not null && source.Result.Wanted.Count == 0) source.Data = [];
        }
    }
}
