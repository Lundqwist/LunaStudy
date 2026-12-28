using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Writes a <see cref="Pack"/> as a research file (see docs/FORMAT.md).</summary>
public static partial class ResearchWriter
{
    [GeneratedRegex(@"^\\*#")]
    private static partial Regex HashLine();

    [GeneratedRegex(@"[ \t\r\n\f\v\u0085\u2028\u2029]+")]
    private static partial Regex Spaces();

    public static string Write(Pack pack)
    {
        var file = new StringBuilder();
        Line($"# {OneLine(pack.Title)}");
        Block(pack.Intro);

        foreach (var domain in pack.Domains)
        {
            Line("");
            Line($"## {OneLine(domain.Name)} ({domain.Weight.ToString("0.###############", CultureInfo.InvariantCulture)}%)");
            foreach (var topic in domain.Topics)
            {
                Line("");
                Line($"### {OneLine(topic.Name)}");
                if (topic.NoQuestions) Line(ResearchParser.NoQuestions);
                Block(topic.Notes.ToString());
                // Term questions are rebuilt from the notes when the file is read.
                foreach (var question in topic.Questions.Where(q => q.Source != QuestionSource.Term))
                    Write(question);
            }
        }
        return file.ToString();

        void Write(Question question)
        {
            Line("");
            Line($"#### Q: {OneLine(question.Text)}");
            foreach (var image in question.Images)
                Line($"![{OneLine(image.Description).Replace("\\", "\\\\").Replace("]", "\\]")}]({image.File})");
            // The made-up answers belong to a session, not to the research.
            foreach (var option in question.Options.Where(o => !o.Silly))
            {
                Line($"- [{(option.Correct ? 'x' : ' ')}] {OneLine(option.Text)}");
                if (OneLine(option.Why) is { Length: > 0 } why) Line($"  - {why}");
            }
            if (OneLine(question.Explanation) is { Length: > 0 } explanation) Line($"> {explanation}");
            if (OneLine(question.Battery) is { Length: > 0 } battery) Line($"Battery: {battery}");
            if (OneLine(question.WrittenBy) is { Length: > 0 } model) Line($"Written by: {model}");
        }

        // Notes and introduction: several lines, none of which may turn into a heading.
        void Block(string text)
        {
            text = text.ReplaceLineEndings("\n").Trim('\n');
            if (text.Length == 0) return;
            Line("");
            foreach (var line in text.Split('\n'))
                Line(HashLine().IsMatch(line) ? "\\" + line : line);
        }

        void Line(string line) => file.Append(line).Append('\n');
    }

    private static string OneLine(string text) => Spaces().Replace(text, " ").Trim();
}
