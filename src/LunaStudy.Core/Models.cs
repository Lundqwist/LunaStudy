using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LunaStudy.Core;

public enum QuestionSource
{
    /// <summary>Written out in the research file.</summary>
    Written,
    /// <summary>Made from a "**Term**: definition" line.</summary>
    Term,
    /// <summary>Written by the local Ollama model.</summary>
    Generated,
}

public sealed record Option(string Text, bool Correct, string Why = "")
{
    /// <summary>A made-up joke answer, added by <see cref="SillyAnswers"/>.</summary>
    public bool Silly { get; init; }
}

public sealed record Question
{
    public required string Domain { get; init; }
    public required string Topic { get; init; }
    public required string Text { get; init; }
    public required List<Option> Options { get; init; }
    public string Explanation { get; init; } = "";
    public QuestionSource Source { get; init; }
    /// <summary>The battery the question belongs to, or empty.</summary>
    public string Battery { get; init; } = "";
    /// <summary>The model that wrote the question, or empty.</summary>
    public string WrittenBy { get; init; } = "";

    public int CorrectCount => Options.Count(o => o.Correct);

    /// <summary>Stable across runs, so progress survives restarts and reimports.</summary>
    public string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text + "|" +
        string.Join("|", Options.Where(o => o.Correct).Select(o => o.Text).Order(StringComparer.Ordinal)))))[..16];
}

public sealed record Term(string Name, string Definition);

public sealed class Topic
{
    public required string Name { get; init; }
    public StringBuilder Notes { get; } = new();
    public List<Term> Terms { get; } = [];
    public List<Question> Questions { get; } = [];
}

public sealed class Domain
{
    public required string Name { get; init; }
    /// <summary>Share of the exam, in any unit. Only the ratio between domains matters.</summary>
    public double Weight { get; init; } = 1;
    public List<Topic> Topics { get; } = [];
}

public sealed class Pack
{
    public string Title { get; set; } = "";
    /// <summary>Text between the title and the first area, such as source links.</summary>
    public string Intro { get; set; } = "";
    public List<Domain> Domains { get; } = [];
    public List<string> Warnings { get; } = [];

    public IEnumerable<Topic> Topics => Domains.SelectMany(d => d.Topics);
    public IEnumerable<Question> Questions => Topics.SelectMany(t => t.Questions);

    /// <summary>The battery names, with "Battery 10" after "Battery 9".</summary>
    public IReadOnlyList<string> Batteries => Questions.Select(q => q.Battery)
        .Where(b => b.Length > 0)
        .Distinct()
        .Order(StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering))
        .ToList();
}
