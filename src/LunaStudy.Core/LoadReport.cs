namespace LunaStudy.Core;

/// <summary>What the user is told about a research file that is loaded, or about to be.</summary>
public static class LoadReport
{
    private const int ProblemsShown = 3;

    /// <param name="perSession">The questions a session takes.</param>
    /// <param name="ollamaReady">Whether a model can write questions now.</param>
    /// <param name="canMakeBatteries">Whether "Make question batteries" is offered.</param>
    /// <param name="makesQuestions">Whether questions can ever be made on this device.</param>
    public static string Loaded(Pack pack, int perSession, bool ollamaReady, bool canMakeBatteries, bool makesQuestions = true)
    {
        var (finished, fromTerms) = Sizes(pack);
        var lines = new List<string>();
        if (finished == 0)
        {
            lines.Add($"Loaded \"{pack.Title}\". It has notes but no finished questions.");
            if (fromTerms > 0) lines.Add($"{Count(fromTerms, "question")} can be asked from its terms.");
            lines.Add(canMakeBatteries ? "Ollama can write questions from the notes: see \"Make question batteries\" below."
                : ollamaReady ? "Ollama can write questions from the notes."
                : !makesQuestions ? "Use a file with finished questions."
                : "To have questions written from the notes, Ollama is needed. Without it, use a file with finished questions.");
        }
        else
        {
            lines.Add($"Loaded \"{pack.Title}\": {Contents(pack)}.");
        }

        var repeated = pack.Questions.Count() - finished;
        if (repeated > 0)
            lines.Add($"{Count(repeated, "question")} {(repeated == 1 ? "repeats another and is" : "repeat others and are")} counted once.");

        var total = finished + fromTerms;
        if (total > 0 && total < perSession && !(finished == 0 && ollamaReady))
            lines.Add($"That is fewer than the {perSession} questions of a session. " + (ollamaReady
                ? "Ollama can write the rest."
                : "Only one session can be made from them: choose fewer questions per session, or use more questions."));

        if (pack.SkippedQuestions > 0)
            lines.Add($"{Count(pack.SkippedQuestions, "question")} {(pack.SkippedQuestions == 1 ? "was" : "were")} skipped.");
        if (pack.Warnings.Count > 0) lines.Add(Problems(pack.Warnings));
        return string.Join("\n", lines);
    }

    /// <summary>What to ask before <paramref name="added"/> takes the place of <paramref name="current"/>.</summary>
    public static string Replacing(Pack current, Pack added)
    {
        var skipped = added.SkippedQuestions;
        return $"\"{current.Title}\" is already here, with {Contents(current)}.\n"
            + $"The new file has {Contents(added)}."
            + (skipped == 0 ? "" : $" {Count(skipped, "question")} in it {(skipped == 1 ? "is" : "are")} skipped.")
            + "\nYour progress is kept if you replace it.";
    }

    /// <summary>The first few problems, one to a line, and how many more there are.</summary>
    public static string Problems(IReadOnlyList<string> warnings)
    {
        var rest = warnings.Count - ProblemsShown;
        var shown = string.Join("\n", warnings.Take(ProblemsShown));
        return rest > 0 ? $"{shown}\nAnd {rest} more." : shown;
    }

    private static string Contents(Pack pack)
    {
        var (finished, fromTerms) = Sizes(pack);
        var batteries = pack.Batteries.Count;
        var images = pack.ImageCount;
        return Count(finished, "finished question")
            + (fromTerms == 0 ? "" : $", {fromTerms} more made from terms")
            + $", {(batteries == 0 ? "no batteries" : Count(batteries, "battery", "batteries"))}"
            + (images == 0 ? "" : $", {Count(images, "image")}");
    }

    /// <summary>The different questions written in the file, and those made from its terms.</summary>
    private static (int Finished, int FromTerms) Sizes(Pack pack)
    {
        var bank = QuestionBank.Build(pack, new Random()).DistinctBy(q => q.Id).ToList();
        var fromTerms = bank.Count(q => q.Source == QuestionSource.Term);
        return (bank.Count - fromTerms, fromTerms);
    }

    private static string Count(int count, string one, string? many = null) =>
        $"{count} {(count == 1 ? one : many ?? one + "s")}";
}
