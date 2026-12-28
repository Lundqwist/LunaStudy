using System.Security.Cryptography;
using System.Text;

namespace LunaStudy.Core;

/// <summary>Picks which questions, or which topics, a new session covers.</summary>
public static class Selection
{
    private const int Attempts = 100;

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

    /// <summary>Tells sets of questions apart, whatever their order.</summary>
    public static string SetKey(IEnumerable<Question> questions) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join(',', questions.Select(q => q.Id).Distinct().Order(StringComparer.Ordinal)))));

    /// <summary>A set of questions that no earlier session had, or null if none was found.
    /// <paramref name="pool"/> is what may be drawn from: the whole bank or a part of it.
    /// <paramref name="written"/> are questions made for this session, topped up from the pool.</summary>
    public static List<Question>? Draw(Pack pack, IReadOnlyList<Question> pool, int count, PackProgress progress,
        Random random, IReadOnlyList<Question>? written = null)
    {
        var kept = (written ?? []).DistinctBy(q => q.Id).Take(count).ToList();
        var keptIds = kept.Select(q => q.Id).ToHashSet();
        var others = pool.DistinctBy(q => q.Id).Where(q => !keptIds.Contains(q.Id)).ToList();
        if (kept.Count + others.Count == 0) return null;

        bool IsNew(List<Question> questions) => !progress.UsedSets.Contains(SetKey(questions));

        List<Question> set = [];
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            set = [.. kept, .. Pick(pack, others, count - kept.Count, progress, random)];
            if (IsNew(set)) return set;
        }

        // Exchange one question at a time: drawn ones before written ones, and within the same area first.
        var outside = QuestionBank.Shuffle(others.Except(set), random);
        foreach (var sameArea in new[] { true, false })
            for (var n = 0; n < set.Count; n++)
            {
                var i = (kept.Count + n) % set.Count;
                foreach (var q in outside.Where(q => q.Domain == set[i].Domain == sameArea))
                {
                    var exchanged = set.ToList();
                    exchanged[i] = q;
                    if (IsNew(exchanged)) return exchanged;
                }
            }
        return null;
    }

    public static List<Question> Pick(Pack pack, IReadOnlyList<Question> bank, int count, PackProgress progress, Random random)
    {
        bank = bank.DistinctBy(q => q.Id).ToList();
        count = Math.Min(count, bank.Count);
        // Unseen questions, then those answered rightly, then missed ones.
        int Fill(Question q) => progress.Questions.TryGetValue(q.Id, out var s) ? (s.LastCorrect ? 1 : 2) : 0;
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
            var rest = inDomain.Except(missed).OrderBy(Fill);
            picked.AddRange(missed.Concat(rest).Take(wanted));
        }
        // A small domain may not have enough questions.
        picked.AddRange(ranked.Except(picked).OrderBy(Fill).Take(count - picked.Count));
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
            var topics = QuestionBank.Shuffle(domain.Topics.Where(t => t.Notes.Length > 0 && !t.NoQuestions), random)
                .OrderByDescending(t => progress.ErrorRate(t.Name))
                .ToList();
            for (var i = 0; i < wanted && topics.Count > 0; i++)
                picked.Add((domain, topics[i / QuestionGenerator.BatchSize % topics.Count]));
        }
        return picked;
    }
}
