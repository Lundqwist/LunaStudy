using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Reads a research file (see docs/FORMAT.md) into a <see cref="Pack"/>.</summary>
public static partial class ResearchParser
{
    [GeneratedRegex(@"^##\s+(?<name>.+?)\s*(\((?<weight>\d+(\.\d+)?)\s*%?\))?\s*$")]
    private static partial Regex DomainLine();

    [GeneratedRegex(@"^[-*]\s+\*\*(?<term>[^*]+?):?\*\*\s*:?\s+(?<def>\S.*)$")]
    private static partial Regex TermLine();

    [GeneratedRegex(@"^[-*]\s+\[(?<mark>[ xX])\]\s+(?<text>.+)$")]
    private static partial Regex OptionLine();

    [GeneratedRegex(@"^\s+[-*]\s+(?<why>.+)$")]
    private static partial Regex WhyLine();

    public static Pack Parse(string markdown, string fallbackTitle = "Study pack")
    {
        var pack = new Pack();
        Domain? domain = null;
        Topic? topic = null;
        Draft? draft = null;
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();

            if (line.StartsWith("#### "))
            {
                Finish();
                var text = line[5..].Trim();
                if (text.StartsWith("Q:", StringComparison.OrdinalIgnoreCase)) text = text[2..].Trim();
                draft = new Draft(text, i + 1);
            }
            else if (line.StartsWith("### "))
            {
                Finish();
                topic = AddTopic(line[4..].Trim());
            }
            else if (line.StartsWith("## "))
            {
                Finish();
                var m = DomainLine().Match(line);
                var weight = m.Groups["weight"].Success
                    ? double.Parse(m.Groups["weight"].Value, System.Globalization.CultureInfo.InvariantCulture)
                    : 1;
                domain = new Domain { Name = m.Groups["name"].Value, Weight = weight };
                pack.Domains.Add(domain);
                topic = null;
            }
            else if (line.StartsWith("# "))
            {
                if (pack.Title.Length == 0) pack.Title = line[2..].Trim();
            }
            else if (draft is not null)
            {
                draft.Read(line);
            }
            else if (line.Length > 0 && domain is not null)
            {
                topic ??= AddTopic(domain.Name);
                var term = TermLine().Match(line);
                if (term.Success)
                    topic.Terms.Add(new Term(term.Groups["term"].Value.Trim(), term.Groups["def"].Value.Trim()));
                topic.Notes.AppendLine(line);
            }
        }

        Finish();
        if (pack.Title.Length == 0) pack.Title = fallbackTitle;
        foreach (var d in pack.Domains)
            d.Topics.RemoveAll(t => t.Notes.Length == 0 && t.Questions.Count == 0);
        pack.Domains.RemoveAll(d => d.Topics.Count == 0);
        return pack;

        Topic AddTopic(string name)
        {
            domain ??= AddDefaultDomain();
            var t = new Topic { Name = name };
            domain.Topics.Add(t);
            return t;
        }

        Domain AddDefaultDomain()
        {
            var d = new Domain { Name = "General" };
            pack.Domains.Add(d);
            return d;
        }

        void Finish()
        {
            if (draft is null) return;
            var d = draft;
            draft = null;
            topic ??= AddTopic(domain?.Name ?? "General");
            if (d.Options.Count < 2 || d.Options.All(o => !o.Correct) || d.Options.All(o => o.Correct))
            {
                pack.Warnings.Add($"Line {d.Line}: skipped \"{d.Text}\". A question needs at least two options, " +
                                  "one marked [x] and one marked [ ].");
                return;
            }
            topic.Questions.Add(new Question
            {
                Domain = domain!.Name,
                Topic = topic.Name,
                Text = d.Text,
                Options = d.Options,
                Explanation = string.Join(" ", d.Explanation),
                Source = QuestionSource.Written,
            });
        }
    }

    private sealed class Draft(string text, int line)
    {
        public string Text { get; private set; } = text;
        public int Line { get; } = line;
        public List<Option> Options { get; } = [];
        public List<string> Explanation { get; } = [];

        public void Read(string line)
        {
            if (line.Length == 0) return;
            var option = OptionLine().Match(line);
            if (option.Success)
            {
                Options.Add(new Option(option.Groups["text"].Value.Trim(), option.Groups["mark"].Value != " "));
                return;
            }
            var why = WhyLine().Match(line);
            if (why.Success && Options.Count > 0)
            {
                Options[^1] = Options[^1] with { Why = why.Groups["why"].Value.Trim() };
                return;
            }
            if (line.StartsWith('>')) Explanation.Add(line.TrimStart('>', ' '));
            // Text before the first option continues the question.
            else if (Options.Count == 0) Text += " " + line.Trim();
        }
    }
}
