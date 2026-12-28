using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Divides questions into batteries: pools that sessions are drawn from.</summary>
public static partial class BatteryDivider
{
    private const int MaxBatteries = 8;

    [GeneratedRegex(@"^\s*Battery\s+([0-9]{1,9})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedName();

    /// <summary>The same questions in the same order, each with its battery set.</summary>
    public static List<Question> Divide(IReadOnlyList<Question> questions, IEnumerable<string> existingNames,
        Random random)
    {
        var count = Count(questions.Count);
        var first = existingNames.Select(name => NumberedName().Match(name))
            .Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value))
            .DefaultIfEmpty()
            .Max() + 1;

        // Dealt out in turn with each topic's questions next to each other, both the batteries and each topic's
        // share of them differ by at most one. Those on images are dealt first, each topic's next to each other, so
        // that they too are spread evenly.
        var order = QuestionBank.Shuffle(Enumerable.Range(0, questions.Count), random)
            .GroupBy(i => (Pictured: questions[i].Images.Count > 0, questions[i].Domain, questions[i].Topic))
            .OrderByDescending(group => group.Key.Pictured)
            .SelectMany(group => group);
        var result = questions.ToList();
        foreach (var (turn, i) in order.Index())
            result[i] = result[i] with { Battery = $"Battery {first + turn % count}" };
        return result;
    }

    /// <summary>A battery has to be well above a session of 30, or its sessions would be much alike.</summary>
    private static int Count(int questions) => questions switch
    {
        < 120 => 1,
        < 180 => 2,
        < 400 => 3,
        _ => Math.Min(questions / 100, MaxBatteries),
    };
}
