using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace LunaStudy.Core;

/// <summary>Keeps the one question job there is: its state in <paramref name="path"/>, and the pack it works on,
/// with the images, in a file beside it that is written only when the job starts.</summary>
public sealed class QuestionJobStore(string path)
{
    private const int Version = 3;

    private readonly string packPath = Path.ChangeExtension(path, ".pack");

    public string? LoadWarning { get; private set; }

    /// <summary>Starts a job on a pack, in place of any earlier one.</summary>
    /// <param name="model">The model that is going to write the questions.</param>
    /// <param name="leftOut">The names of the topics that get no questions, besides those the pack says so of.</param>
    /// <exception cref="InvalidDataException">An image of the pack is missing or has changed.</exception>
    public QuestionJob Start(Pack pack, string model, IReadOnlyList<string>? leftOut = null)
    {
        var (_, data) = PackFile.Write(pack);
        // Read back, so that the job sees the same pack now as after a restart.
        var saved = ReadPack(data);
        var parts = new List<PartState>();
        var without = new HashSet<string>(leftOut ?? [], StringComparer.Ordinal);
        without.UnionWith(saved.Topics.Where(t => t.NoQuestions).Select(t => t.Name));
        foreach (var domain in saved.Domains)
            foreach (var topic in domain.Topics.Where(t => !without.Contains(t.Name)))
            {
                var texts = QuestionGenerator.Chunks(topic, QuestionJob.PartSize);
                foreach (var (text, statements) in texts.Zip(StatementSplitter.Split(texts)))
                    if (statements.Count > 0)
                        parts.Add(new PartState
                        {
                            Domain = domain.Name,
                            Topic = topic.Name,
                            Text = text,
                            Statements = [.. statements.Select(t => new StatementState { Text = t })],
                        });
            }
        var state = new JobState
        {
            Version = Version,
            Model = model,
            PackHash = PackFile.Hash(data),
            Pass = 1,
            Parts = parts,
            LeftOut = [.. without],
        };
        state.Images = Images(saved, state.LeftOut);

        // The old state first: it must never be left beside the new pack.
        Delete();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Replace(packPath, data);
        Save(state);
        return new QuestionJob(state, data, saved, Save);
    }

    /// <summary>The saved job, or null if there is none. One that cannot be read is kept as a backup, and
    /// <see cref="LoadWarning"/> says so.</summary>
    public QuestionJob? Load()
    {
        LoadWarning = null;
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<JobState>(File.ReadAllBytes(path));
            if (state is not { Version: Version } || !state.IsWhole())
                throw new InvalidDataException("Not a job of this version.");
            var data = File.Exists(packPath) ? File.ReadAllBytes(packPath) : [];
            if (PackFile.Hash(data) != state.PackHash) throw new InvalidDataException("The pack of the job is gone.");
            state.Pass = QuestionJob.InRange(state.Pass);
            var pack = ReadPack(data);
            // A job from before images were asked about. A finished one stays finished.
            state.Images ??= Images(pack, state.LeftOut);
            return new QuestionJob(state, data, pack, Save);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or NotSupportedException)
        {
            var backup = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.bak";
            File.Move(path, backup);
            // With its pack, so that the next job does not overwrite it.
            if (File.Exists(packPath)) File.Move(packPath, Path.ChangeExtension(backup, ".pack"));
            LoadWarning = $"The saved question job could not be read and was saved as {backup}.";
            return null;
        }
    }

    /// <summary>The images in the notes that questions are to be made from, each once.</summary>
    private static List<ImageState> Images(Pack pack, List<string> leftOut)
    {
        var found = new List<ImageState>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in pack.Domains)
            foreach (var topic in domain.Topics.Where(t => !t.NoQuestions && !leftOut.Contains(t.Name)))
                foreach (var image in topic.Images.Where(i => seen.Add(i.Hash)))
                {
                    var svg = PackFile.MediaType(image.File) == "image/svg+xml";
                    found.Add(new ImageState
                    {
                        Domain = domain.Name,
                        Topic = topic.Name,
                        File = image.File,
                        Hash = image.Hash,
                        Description = image.Description,
                        Text = QuestionGenerator.ImageNotes(topic, image.File, QuestionJob.PartSize),
                        Unusable = svg ? "Models cannot read SVG drawings." : null,
                        Done = svg,
                    });
                }
        return found;
    }

    /// <summary>Throws the job away. Not to be called while it runs.</summary>
    public void Delete()
    {
        // The state first: without it there is no job.
        foreach (var file in new[] { path, path + ".tmp", packPath, packPath + ".tmp" })
            if (File.Exists(file))
                File.Delete(file);
    }

    private void Save(JobState state) => Replace(path, JsonSerializer.SerializeToUtf8Bytes(state));

    /// <summary>Writes under another name first, so that a file is never left half written.</summary>
    private static void Replace(string file, byte[] data)
    {
        var temp = file + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Reads what <see cref="PackFile.Write"/> wrote, with the images kept in memory.</summary>
    internal static Pack ReadPack(byte[] data)
    {
        if (!data.AsSpan().StartsWith("PK"u8)) return ResearchParser.Parse(Encoding.UTF8.GetString(data));
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            foreach (var entry in zip.Entries)
            {
                using var stream = entry.Open();
                files[entry.FullName] = PackFile.ReadUpTo(stream, int.MaxValue);
            }
        if (!files.TryGetValue(PackFile.MarkdownName, out var markdown))
            throw new InvalidDataException("The pack of the job has no research file.");
        return ResearchParser.Parse(Encoding.UTF8.GetString(markdown), images: files.GetValueOrDefault);
    }
}

/// <summary>What is saved of a job.</summary>
internal sealed class JobState
{
    public int Version { get; set; }
    public string Model { get; set; } = "";
    /// <summary>Tells that the pack file beside is the one the job was started with.</summary>
    public string PackHash { get; set; } = "";
    public int Pass { get; set; }
    public bool Finished { get; set; }
    public List<PartState> Parts { get; set; } = [];
    /// <summary>The topics the user chose to make no questions for. Missing in older files.</summary>
    public List<string> LeftOut { get; set; } = [];

    /// <summary>Whether all passes over the statements are made, so that the images are next. Missing in older
    /// files.</summary>
    public bool TextDone { get; set; }
    /// <summary>Null in files from before images were asked about.</summary>
    public List<ImageState>? Images { get; set; }
    /// <summary>The model that was last given images, or null.</summary>
    public string? ImageModel { get; set; }

    /// <summary>Whether nothing needed is null, as it can be in a damaged or changed file.</summary>
    public bool IsWhole() => Model is not null && LeftOut is not null && Parts is not null && Parts.All(p =>
        p is { Domain: not null, Topic: not null, Text: not null, Statements: not null, Given: not null }
        && p.Given.All(g => g is { Name: not null, Answer: not null })
        && p.Statements.All(s => s is { Text: not null, Questions: not null } && s.Questions.All(IsWhole)))
        && (Images is null || Images.All(i =>
            i is { Domain: not null, Topic: not null, File: not null, Hash: not null, Description: not null,
                Text: not null, Questions: not null, Reviewed: not null }
            && i.Questions.All(IsWhole)));

    private static bool IsWhole(Question q) => q is { Domain: not null, Topic: not null, Text: not null, Images: not null }
        && q.Options is not null && q.Options.All(o => o?.Text is not null) && q.Images.All(i => i?.Hash is not null);
}

/// <summary>A part of the notes and its statements, kept with the job so that they stay the same when the app is
/// updated.</summary>
internal sealed class PartState
{
    public string Domain { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Text { get; set; } = "";
    public List<StatementState> Statements { get; set; } = [];
    /// <summary>The right answers of this pass, which are not asked for again in the topic.</summary>
    public List<Given> Given { get; set; } = [];
}

/// <summary>An image of the notes and the questions made from it.</summary>
internal sealed class ImageState
{
    /// <summary>The first topic it stands in that gets questions.</summary>
    public string Domain { get; set; } = "";
    public string Topic { get; set; } = "";
    public string File { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The part of the notes it stands in.</summary>
    public string Text { get; set; } = "";
    public List<Question> Questions { get; set; } = [];
    /// <summary>The user's choices by the id of the question: true if approved, false if dropped. A question that
    /// is not here waits, as all do in files from before there were choices.</summary>
    public Dictionary<string, bool> Reviewed { get; set; } = [];
    /// <summary>Why it could not be given to a model, or null.</summary>
    public string? Unusable { get; set; }
    public bool Done { get; set; }
}

internal sealed class StatementState
{
    public string Text { get; set; } = "";
    public List<Question> Questions { get; set; } = [];
    /// <summary>Times it has been asked about in this pass without a question.</summary>
    public int Tries { get; set; }
    /// <summary>Words that gave the answer away in the latest try of this pass. Missing in older files.</summary>
    public string? Avoid { get; set; }
    /// <summary>Whether this pass is over for it.</summary>
    public bool Done { get; set; }
}
