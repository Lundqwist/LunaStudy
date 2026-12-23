namespace LunaStudy.Core;

/// <summary>Picks which questions, or which topics, a new session covers.</summary>
public static class Selection
{
    /// <summary>Splits a session over the domains in proportion to their exam weight.</summary>
    public static Dictionary<string, int> PerDomain(IReadOnlyList<Domain> domains, int count)
    {
        var total = domains.Sum(d => d.Weight);
        var shares = domains.Select(d => (d.Name, Exact: count * d.Weight / total)).ToList();
        var result = shares.ToDictionary(s => s.Name, s => (int)s.Exact);
        // Largest remainder, so the parts add up to the whole.
        foreach (var s in shares.OrderByDescending(s => s.Exact - (int)s.Exact).Take(count - result.Values.Sum()))
            result[s.Name]++;
        return result;
    }

    public static List<Question> Pick(Pack pack, IReadOnlyList<Question> bank, int count, PackProgress progress, Random random)
    {
        count = Math.Min(count, bank.Count);
        // Missed questions first, then unseen ones, then the longest unseen.
        var ranked = QuestionBank.Shuffle(bank, random)
            .OrderBy(q => progress.Questions.TryGetValue(q.Id, out var s) ? (s.LastCorrect ? 2 : 0) : 1)
            .ThenBy(q => progress.Questions.TryGetValue(q.Id, out var s) ? s.LastSeenSession : 0)
            .ToList();

        var picked = new List<Question>();
        foreach (var (domain, wanted) in PerDomain(pack.Domains, count))
        {
            var inDomain = ranked.Where(q => q.Domain == domain).ToList();
            // Keep missed questions to at most half, so a session is never only old mistakes.
            var missed = inDomain.Where(q => progress.Questions.TryGetValue(q.Id, out var s) && !s.LastCorrect)
                .Take((wanted + 1) / 2).ToList();
            var rest = inDomain.Except(missed)
                .OrderBy(q => progress.Questions.ContainsKey(q.Id) ? 1 : 0);
            picked.AddRange(missed.Concat(rest).Take(wanted));
        }
        // A small domain may not have enough questions.
        picked.AddRange(ranked.Except(picked).Take(count - picked.Count));
        return QuestionBank.Shuffle(picked, random);
    }

    /// <summary>A topic per question, following domain weights and leaning towards weak topics.
    /// Each topic is used a few times in a row, so the model can write its questions in one go.</summary>
    public static List<(Domain Domain, Topic Topic)> PickTopics(Pack pack, int count, PackProgress progress, Random random)
    {
        var picked = new List<(Domain, Topic)>();
        foreach (var (name, wanted) in PerDomain(pack.Domains, count))
        {
            var domain = pack.Domains.First(d => d.Name == name);
            var topics = QuestionBank.Shuffle(domain.Topics.Where(t => t.Notes.Length > 0), random)
                .OrderByDescending(t => progress.ErrorRate(t.Name))
                .ToList();
            for (var i = 0; i < wanted && topics.Count > 0; i++)
                picked.Add((domain, topics[i / QuestionGenerator.BatchSize % topics.Count]));
        }
        return picked;
    }
}
