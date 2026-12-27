using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace LunaStudy.Core;

/// <summary>Keeps the one question job there is: its state in <paramref name="path"/>, and the pack it works on,
/// with the images, in a file beside it that is written only when the job starts.</summary>
public sealed class QuestionJobStore(string path)
{
    private const int Version = 1;

    private readonly string packPath = Path.ChangeExtension(path, ".pack");

    public string? LoadWarning { get; private set; }

    /// <summary>Starts a job on a pack, in place of any earlier one.</summary>
    /// <param name="model">The model that is going to write the questions.</param>
    /// <exception cref="InvalidDataException">An image of the pack is missing or has changed.</exception>
    public QuestionJob Start(Pack pack, string model)
    {
        var (_, data) = PackFile.Write(pack);
        // Read back, so that the job sees the same pack now as after a restart.
        var saved = ReadPack(data);
        var state = new JobState
        {
            Version = Version,
            Model = model,
            PackHash = PackFile.Hash(data),
            Pass = 1,
            Parts =
            [
                .. from domain in saved.Domains
                   from topic in domain.Topics
                   from text in QuestionGenerator.Chunks(topic, QuestionJob.PartSize)
                   where !string.IsNullOrWhiteSpace(text)
                   select new PartState { Domain = domain.Name, Topic = topic.Name, Text = text },
            ],
        };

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
            return new QuestionJob(state, data, ReadPack(data), Save);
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

    /// <summary>Whether nothing needed is null, as it can be in a damaged or changed file.</summary>
    public bool IsWhole() => Model is not null && Parts is not null && Parts.All(p =>
        p is { Domain: not null, Topic: not null, Text: not null, Questions: not null }
        && p.Questions.All(q => q is { Domain: not null, Topic: not null, Text: not null, Images: not null }
            && q.Options is not null && q.Options.All(o => o?.Text is not null) && q.Images.All(i => i?.Hash is not null)));
}

/// <summary>A part of the notes, kept with the job so that it stays the same when the app is updated.</summary>
internal sealed class PartState
{
    public string Domain { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Text { get; set; } = "";
    public List<Question> Questions { get; set; } = [];
    /// <summary>Questions kept in this pass.</summary>
    public int PassCount { get; set; }
    /// <summary>Rounds in a row without a new question.</summary>
    public int Empty { get; set; }
    public bool PassDone { get; set; }
    /// <summary>A whole pass gave nothing, so it is not tried again.</summary>
    public bool Dry { get; set; }
}
