using System.Text.Json.Serialization;

namespace LunaStudy.Core;

public sealed class Answer
{
    public List<int> Chosen { get; set; } = [];
    public bool Correct { get; set; }
}

/// <summary>One test round. Saved after every answer, so closing the app cannot undo a bad run.</summary>
public sealed class Session
{
    public const double PassPercent = 90;

    public List<Question> Questions { get; set; } = [];
    public List<Answer> Answers { get; set; } = [];
    /// <summary>A repeat of a failed session, started by an older version. It does not count as a pass.</summary>
    public bool IsRedo { get; set; }
    /// <summary>The battery the questions were drawn from, or empty for all questions.</summary>
    public string Battery { get; set; } = "";

    [JsonIgnore]
    public bool Finished => Answers.Count >= Questions.Count;
    [JsonIgnore]
    public Question Current => Questions[Answers.Count];
    [JsonIgnore]
    public int Correct => Answers.Count(a => a.Correct);
    [JsonIgnore]
    public double Percent => Questions.Count == 0 ? 0 : 100.0 * Correct / Questions.Count;
    [JsonIgnore]
    public bool Passed => Finished && Percent >= PassPercent;

    /// <summary>Questions and options in a new random order.</summary>
    public static Session Create(IEnumerable<Question> questions, Random random) => new()
    {
        Questions = SillyAnswers.AddTo(QuestionBank.Shuffle(questions, random), random)
            .Select(q => q with { Options = QuestionBank.Shuffle(q.Options, random) })
            .ToList(),
    };

    public Answer Submit(IEnumerable<int> chosen)
    {
        var question = Current;
        var picks = chosen.Distinct().Order().ToList();
        var right = question.Options.Index().Where(o => o.Item.Correct).Select(o => o.Index);
        var answer = new Answer { Chosen = picks, Correct = picks.SequenceEqual(right) };
        Answers.Add(answer);
        return answer;
    }

    [JsonIgnore]
    public IEnumerable<(Question Question, Answer Answer)> Answered => Questions.Zip(Answers);

    public IEnumerable<(string Domain, int Correct, int Total)> ByDomain() => Answered
        .GroupBy(a => a.Question.Domain)
        .Select(g => (g.Key, g.Count(a => a.Answer.Correct), g.Count()))
        .OrderBy(g => g.Key);

    public static string Rank(double percent) => percent switch
    {
        >= 100 => "Full moon: flawless",
        >= PassPercent => "Gibbous moon: exam ready",
        >= 75 => "Half moon: close",
        >= 50 => "Crescent: keep going",
        _ => "New moon: read the notes again",
    };
}
