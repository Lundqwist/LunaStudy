using System.Text.Json;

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

public sealed record SessionResult(DateTime When, double Percent, int Correct, int Total, bool Passed, bool IsRedo);

public sealed class PackProgress
{
    public Dictionary<string, QuestionStat> Questions { get; set; } = [];
    public Dictionary<string, TopicStat> Topics { get; set; } = [];
    public List<SessionResult> History { get; set; } = [];
    /// <summary>The session in progress, if any.</summary>
    public Session? Active { get; set; }
    /// <summary>Questions of a failed session that must be redone before a new one.</summary>
    public List<Question>? PendingRedo { get; set; }

    /// <summary>Passed new sessions. Redone sessions are left out: they can be memorised.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Passes => History.Count(r => r.Passed && !r.IsRedo);

    public double ErrorRate(string topic) =>
        // Unseen topics count as half wrong, so they come up before mastered ones.
        Topics.TryGetValue(topic, out var s) && s.Seen > 0 ? (double)s.Wrong / s.Seen : 0.5;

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
        History.Add(new SessionResult(when, s.Percent, s.Correct, s.Questions.Count, s.Passed, s.IsRedo));
        PendingRedo = s.Passed ? null : s.Questions;
        Active = null;
    }
}

public sealed class Settings
{
    public int QuestionsPerSession { get; set; } = 30;
    public int PassesNeeded { get; set; } = 3;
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
            return JsonSerializer.Deserialize<SaveData>(File.ReadAllText(path), Json) ?? new SaveData();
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
