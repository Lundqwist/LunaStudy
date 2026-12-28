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

    /// <summary>A "#" line in the notes, kept from being a heading by a backslash.</summary>
    [GeneratedRegex(@"^\\+#")]
    private static partial Regex EscapedHash();

    [GeneratedRegex(@"\\([\[\]\\])")]
    private static partial Regex EscapedInDescription();

    private const string DefaultTitle = "Study pack";
    /// <summary>The line straight under a topic's heading that says to make no questions from it.</summary>
    internal const string NoQuestions = "Questions: none";

    /// <summary>The description of a line that is only an image, or null for any other line.</summary>
    internal static string? ImageDescription(string line) =>
        ImageOf(line)?.Description;

    /// <summary>The file and description of a line that is only an image, or null for any other line. A "]" in the
    /// description has a backslash before it, and a title in quotes after the file is left out.</summary>
    internal static (string File, string Description)? ImageOf(string line)
    {
        var text = line.TrimStart();
        if (!text.StartsWith("![", StringComparison.Ordinal) || text[^1] != ')') return null;
        var end = 2;
        while (end + 1 < text.Length && !(text[end] == ']' && text[end + 1] == '(')) end += text[end] == '\\' ? 2 : 1;
        if (end + 1 >= text.Length) return null;

        var path = text[(end + 2)..^1].TrimEnd();
        if (path.Length > 1 && path[^1] == '"' && path.LastIndexOf('"', path.Length - 2) is > 0 and var title
            && char.IsWhiteSpace(path[title - 1]))
            path = path[..title];
        path = path.Trim().Trim('<', '>').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return (path, EscapedInDescription().Replace(text[2..end], "$1").Trim());
    }

    /// <summary>The term and definition of a term line, or null for any other line.</summary>
    internal static Term? TermOf(string line) =>
        TermLine().Match(line) is { Success: true } term
            ? new Term(term.Groups["term"].Value.Trim(), term.Groups["def"].Value.Trim())
            : null;

    /// <param name="images">Gives the bytes of an image file, or null. Without it no image is found.</param>
    public static Pack Parse(string markdown, string fallbackTitle = DefaultTitle, Func<string, byte[]?>? images = null)
    {
        var pack = new Pack();
        if (images is not null) pack.ImageSource = images;
        // Each file is read and checked once, however many lines show it.
        var checkedFiles = new Dictionary<string, (string Hash, string? Problem)>(StringComparer.Ordinal);
        Domain? domain = null;
        Topic? topic = null;
        Draft? draft = null;
        var intro = new List<string>();
        // Blank lines are only kept once more notes follow them.
        var blanks = 0;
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
                // Only here: with a blank line before it, it is a note like any other.
                if (i + 1 < lines.Length && lines[i + 1].Trim().Equals(NoQuestions, StringComparison.OrdinalIgnoreCase))
                {
                    topic.NoQuestions = true;
                    i++;
                }
            }
            else if (line.StartsWith("## "))
            {
                Finish();
                var m = DomainLine().Match(line);
                var weight = m.Groups["weight"].Success
                    ? double.Parse(m.Groups["weight"].Value, System.Globalization.CultureInfo.InvariantCulture)
                    : 1;
                var name = m.Groups["name"].Value;
                // A repeated area continues the first one, and keeps its weight.
                domain = pack.Domains.FirstOrDefault(d => d.Name == name);
                if (domain is null)
                {
                    domain = new Domain { Name = name, Weight = weight };
                    pack.Domains.Add(domain);
                }
                topic = null;
            }
            else if (line.StartsWith("# "))
            {
                if (pack.Title.Length == 0) pack.Title = line[2..].Trim();
            }
            else if (draft is not null)
            {
                if (ImageOf(line) is not { } image) draft.Read(line);
                else
                {
                    var (found, problem) = ReadImageLine(image);
                    if (found is not null) draft.Images.Add(found);
                    else draft.ImageProblems.Add((i + 1, problem));
                }
            }
            else if (domain is null)
            {
                intro.Add(Unescape(line));
            }
            else if (line.Length == 0)
            {
                blanks++;
            }
            else
            {
                topic ??= AddTopic(domain.Name);
                if (TermOf(line) is { } term) topic.Terms.Add(term);
                if (topic.Notes.Length > 0)
                    for (var b = 0; b < blanks; b++) topic.Notes.AppendLine();
                blanks = 0;
                topic.Notes.AppendLine(Unescape(line));
                if (ImageOf(line) is { } image)
                {
                    var (found, problem) = ReadImageLine(image);
                    if (found is not null) topic.Images.Add(found);
                    else pack.Warnings.Add($"Line {i + 1}: {problem}.");
                }
            }
        }

        Finish();
        pack.Intro = string.Join("\n", intro).Trim('\n');
        // Cleaned as a "# " line is, so that a title from a file name is the same after a reload.
        if (pack.Title.Length == 0) pack.Title = fallbackTitle.Trim();
        if (pack.Title.Length == 0) pack.Title = DefaultTitle;
        foreach (var d in pack.Domains)
            d.Topics.RemoveAll(t => t.Notes.Length == 0 && t.Questions.Count == 0);
        pack.Domains.RemoveAll(d => d.Topics.Count == 0);
        return pack;

        static string Unescape(string line) => EscapedHash().IsMatch(line) ? line[1..] : line;

        (PackImage? Image, string Problem) ReadImageLine((string File, string Description) line)
        {
            var file = line.File;
            if (!checkedFiles.TryGetValue(file, out var result))
                checkedFiles[file] = result = PackFile.Check(file, pack.ImageSource);
            if (result.Problem is not null)
            {
                // An address can be very long, such as a whole image after "data:".
                var name = file.Length > 80 ? file[..80] + "..." : file;
                return (null, $"the image \"{name}\" {result.Problem}");
            }
            return (new PackImage(file, line.Description, result.Hash), "");
        }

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
                pack.SkippedQuestions++;
                return;
            }
            // Without its image the question may be impossible to answer.
            if (d.ImageProblems.Count > 0)
            {
                foreach (var (at, problem) in d.ImageProblems)
                    pack.Warnings.Add($"Line {at}: skipped \"{d.Text}\", since {problem}.");
                pack.SkippedQuestions++;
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
                Battery = d.Battery,
                WrittenBy = d.WrittenBy,
                Images = d.Images,
            });
        }
    }

    private sealed class Draft(string text, int line)
    {
        public string Text { get; private set; } = text;
        public int Line { get; } = line;
        public List<Option> Options { get; } = [];
        public List<string> Explanation { get; } = [];
        public string Battery { get; private set; } = "";
        public string WrittenBy { get; private set; } = "";
        public List<PackImage> Images { get; } = [];
        public List<(int Line, string Problem)> ImageProblems { get; } = [];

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
            if (line.StartsWith('>')) Explanation.Add(line[1..].TrimStart());
            else if (Options.Count > 0 && line.StartsWith("Battery:", StringComparison.OrdinalIgnoreCase))
                Battery = line["Battery:".Length..].Trim();
            else if (Options.Count > 0 && line.StartsWith("Written by:", StringComparison.OrdinalIgnoreCase))
                WrittenBy = line["Written by:".Length..].Trim();
            // Text before the first option continues the question.
            else if (Options.Count == 0) Text += " " + line.Trim();
        }
    }
}
