using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>The questions a pack offers without a model: written ones and ones made from terms.</summary>
public static class QuestionBank
{
    private const int Distractors = 3;

    public static List<Question> Build(Pack pack, Random random)
    {
        var questions = pack.Questions.ToList();
        foreach (var domain in pack.Domains)
        {
            var topics = domain.Topics.Where(t => !t.NoQuestions).ToList();
            var domainTerms = topics.SelectMany(t => t.Terms).ToList();
            foreach (var topic in topics)
                foreach (var term in topic.Terms)
                {
                    // Prefer wrong answers from the same topic: they are the ones easily mixed up.
                    var others = Shuffle(topic.Terms, random)
                        .Concat(Shuffle(domainTerms, random))
                        .Where(t => !t.Name.Equals(term.Name, StringComparison.OrdinalIgnoreCase))
                        .DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .Take(Distractors)
                        .ToList();
                    if (others.Count < 2) continue;

                    questions.Add(new Question
                    {
                        Domain = domain.Name,
                        Topic = topic.Name,
                        Text = $"Which term matches this description? \"{Mask(term)}\"",
                        Options =
                        [
                            new Option(term.Name, true),
                            .. others.Select(o => new Option(o.Name, false, $"{o.Name} means: {o.Definition}.")),
                        ],
                        Explanation = $"{term.Name}: {term.Definition}.",
                        Source = QuestionSource.Term,
                    });
                }
        }
        return questions;
    }

    /// <summary>Hides the term where its own definition gives it away.</summary>
    private static string Mask(Term term)
    {
        var bare = Regex.Replace(term.Name, @"\s*\(.*?\)", "").Trim();
        return Regex.Replace(term.Definition, Regex.Escape(bare), "___", RegexOptions.IgnoreCase);
    }

    /// <summary>What a session on <paramref name="battery"/> is drawn from: its questions, or the whole bank if it is empty.</summary>
    public static List<Question> FromBattery(IEnumerable<Question> bank, string battery) =>
        bank.Where(q => battery.Length == 0 || q.Battery == battery).DistinctBy(q => q.Id).ToList();

    public static List<T> Shuffle<T>(IEnumerable<T> items, Random random)
    {
        var array = items.ToArray();
        random.Shuffle(array);
        return [.. array];
    }
}
