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
    public SourceResult? Result { get; internal set; }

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
public sealed class ResearchDraft
{
    /// <summary>With fewer characters than this in all, the text may not be enough for all the questions.</summary>
    public const int ShortText = 20_000;
    /// <summary>From this many characters on, the first pass alone can take hours.</summary>
    public const int LongText = 60_000;

    private readonly List<DraftSource> sources = [];

    public string Title { get; set; } = "";
    /// <summary>Addresses that are typed and not yet added, one per line.</summary>
    public string NewAddresses { get; set; } = "";
    public IReadOnlyList<DraftSource> Sources => sources;

    /// <summary>The texts that have been read, in full.</summary>
    public IReadOnlyList<SourceText> Texts => [.. sources.Select(s => s.Result?.Source).OfType<SourceText>()];
    public int Characters => Texts.Sum(t => t.Text.Length);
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

    /// <summary>Adds files. A file with the name of one that failed takes its place.</summary>
    /// <returns>The names of the files that were already there, with the same content.</returns>
    public IReadOnlyList<string> AddFiles(IEnumerable<(string Name, byte[] Data)> files)
    {
        var already = new List<string>();
        foreach (var (name, data) in files)
        {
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
        return already;
    }

    public void Remove(DraftSource source) => sources.Remove(source);

    public void Clear()
    {
        sources.Clear();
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
            source.Result = source.IsFile
                // Reading a long PDF takes a while. A cancel does not wait for it.
                ? await Task.Run(() => FileText.Read(source.Origin, data), cancel).WaitAsync(cancel)
                : (await pages.FetchAsync(source.Origin, cancel: cancel))[0];
            // The text is kept, so the file is not needed any more.
            if (source.Result.Source is not null) source.Data = [];
        }
    }
}
