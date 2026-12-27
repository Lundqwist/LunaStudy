using System.Text.Json;
using System.Text.Json.Serialization;

namespace LunaStudy.Core;

public sealed class QuestionStat
{
    public bool LastCorrect { get; set; }
    public int LastSeenSession { get; set; }
}

public sealed class TopicStat
{
    public int Seen { get; set; }
    public int Wrong { get; set; }
}

public sealed record SessionResult(DateTime When, double Percent, int Correct, int Total, bool Passed, bool IsRedo, string Battery = "");

public sealed class PackProgress
{
    public Dictionary<string, QuestionStat> Questions { get; set; } = [];
    public Dictionary<string, TopicStat> Topics { get; set; } = [];
    public List<SessionResult> History { get; set; } = [];
    /// <summary>The session in progress, if any.</summary>
    public Session? Active { get; set; }
    /// <summary>The sets of questions of every session started, finished or not. None is used again.</summary>
    public HashSet<string> UsedSets { get; set; } = [];
    /// <summary>Only read from older files, where a failed session had to be redone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Question>? PendingRedo { get; set; }

    /// <summary>Passed sessions: all of them, or only those since the latest failed one.
    /// Redone sessions from older versions are neither passes nor fails: they can be memorised.</summary>
    public int Passes(bool inARow)
    {
        var counted = History.Where(r => !r.IsRedo);
        if (inARow) counted = counted.Reverse().TakeWhile(r => r.Passed);
        return counted.Count(r => r.Passed);
    }

    public double ErrorRate(string topic) =>
        // Unseen topics count as half wrong, so they come up before mastered ones.
        Topics.TryGetValue(topic, out var s) && s.Seen > 0 ? (double)s.Wrong / s.Seen : 0.5;

    /// <summary>Starts a session and remembers its set of questions.</summary>
    public void Start(IReadOnlyList<Question> questions, Random random, string battery = "")
    {
        UsedSets.Add(Selection.SetKey(questions));
        Active = Session.Create(questions, random);
        Active.Battery = battery;
    }

    /// <summary>Brings progress saved by an older version up to date.</summary>
    internal void Upgrade()
    {
        if (PendingRedo is { Count: > 0 }) UsedSets.Add(Selection.SetKey(PendingRedo));
        PendingRedo = null;
        if (Active is not null) UsedSets.Add(Selection.SetKey(Active.Questions));
    }

    public void Record(Question question, bool correct)
    {
        Questions[question.Id] = new QuestionStat { LastCorrect = correct, LastSeenSession = History.Count + 1 };
        if (!Topics.TryGetValue(question.Topic, out var topic)) Topics[question.Topic] = topic = new TopicStat();
        topic.Seen++;
        if (!correct) topic.Wrong++;
    }

    public void Complete(DateTime when)
    {
        if (Active is not { Finished: true } s) return;
        History.Add(new SessionResult(when, s.Percent, s.Correct, s.Questions.Count, s.Passed, s.IsRedo, s.Battery));
        Active = null;
    }
}

public sealed class Settings
{
    public int QuestionsPerSession { get; set; } = 30;
    public int PassesNeeded { get; set; } = 3;
    /// <summary>Whether a failed session sets the count of passed ones back to zero.</summary>
    public bool PassesInARow { get; set; }
    public bool UseOllama { get; set; } = true;
    public string Model { get; set; } = "";
    public string Pack { get; set; } = "";
}

public sealed class SaveData
{
    public Settings Settings { get; set; } = new();
    public Dictionary<string, PackProgress> Packs { get; set; } = [];

    public PackProgress For(Pack pack)
    {
        if (!Packs.TryGetValue(pack.Title, out var progress)) Packs[pack.Title] = progress = new PackProgress();
        return progress;
    }
}

public sealed class ProgressStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string? LoadWarning { get; private set; }

    public SaveData Load()
    {
        if (!File.Exists(path)) return new SaveData();
        try
        {
            var data = JsonSerializer.Deserialize<SaveData>(File.ReadAllText(path), Json) ?? new SaveData();
            foreach (var progress in data.Packs.Values) progress.Upgrade();
            return data;
        }
        catch (JsonException)
        {
            // Keep the unreadable file instead of overwriting it.
            var backup = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Move(path, backup);
            LoadWarning = $"The progress file could not be read and was saved as {backup}.";
            return new SaveData();
        }
    }

    public void Save(SaveData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
        File.Move(temp, path, overwrite: true);
    }
}
