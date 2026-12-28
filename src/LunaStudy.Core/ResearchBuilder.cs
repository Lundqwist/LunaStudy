using System.Text;
using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>A part of a source, which becomes one topic of the pack.</summary>
public sealed class SourcePart
{
    internal SourcePart(string heading, int characters, string start, bool ticked) =>
        (Heading, Characters, Start, Ticked) = (heading, characters, start, ticked);

    /// <summary>The headings it is under, or the name or number it goes by without them.</summary>
    public string Heading { get; }
    /// <summary>The length of its text.</summary>
    public int Characters { get; }
    /// <summary>The first words of its text.</summary>
    public string Start { get; }
    /// <summary>Whether questions are made for it. The text is in the notes either way.</summary>
    public bool Ticked { get; set; }
}

/// <summary>New research: the pack, and the topics in it that get no questions.</summary>
public sealed record ResearchPack(Pack Pack, IReadOnlyList<string> LeftOut)
{
    /// <summary>What to tell about the research, such as that images did not fit, or null.</summary>
    public string? Note { get; init; }
}

/// <summary>Sorts the text of sources into a pack: one exam area per source and one topic per heading. No model is
/// used, and the text goes into the notes as it is.</summary>
public static partial class ResearchBuilder
{
    /// <summary>How long a part of a text without headings is at most.</summary>
    private const int PartLength = 6000;
    private const int StartLength = 90;
    /// <summary>Room left below what a zip may hold for the questions that are added to the research.</summary>
    private const int ForQuestions = 2 * 1024 * 1024;

    /// <summary>Headings that never hold subject matter, in small letters without numbers and punctuation. Short on
    /// purpose: one such as "Notes", "Media" or "Sources" can be the subject itself.</summary>
    private static readonly HashSet<string> NeverSubject =
    [
        "references", "notes and references", "references and notes", "citations", "external links", "further reading",
        "see also", "related pages", "related resources", "related articles", "media credits", "credits",
        "terms of service", "terms of use", "user permissions", "share", "share this article", "you might like",
        "you may also like", "last updated",
        "referenser", "källor", "källförteckning", "noter", "externa länkar", "se även", "vidare läsning", "läs mer",
        "relaterade artiklar", "relaterade sidor", "dela", "senast uppdaterad",
    ];

    [GeneratedRegex(@"^ {0,3}(?<marks>#{1,6})[ \t]+(?<text>.*?)([ \t]+#+)?[ \t]*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex Fence();

    /// <summary>A line that is one image and nothing else.</summary>
    [GeneratedRegex(@"^\s*!\[(?<alt>(?:\\.|[^\]\\])*)\]\(\s*(<[^<>]*>|(?:[^()\s]|\([^()\s]*\))*)(\s+""[^""]*"")?\s*\)$")]
    private static partial Regex OneImage();

    /// <param name="Headed">Whether the path is of headings of the text.</param>
    private sealed record Section(List<string> Path, string Body, bool Headed = false);

    /// <summary>The parts of a source as <see cref="Build"/> makes them, in the same order. Those under a heading
    /// that never holds subject matter are not ticked.</summary>
    public static IReadOnlyList<SourcePart> Parts(SourceText source) =>
    [
        .. Sections(source).Select(s => (Section: s, Text: SourceImage.Without(s.Body, source.Images)))
            .Select(s => new SourcePart(
                string.Join(" > ", s.Section.Path), s.Text.Length, FirstWords(s.Text),
                !(s.Section.Headed && s.Section.Path.Any(IsNeverSubject)))),
    ];

    private static bool IsNeverSubject(string heading) => NeverSubject.Contains(string.Join(' ',
        new string([.. heading.Select(c => char.IsLetter(c) ? char.ToLowerInvariant(c) : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)));

    private static string FirstWords(string body)
    {
        // Without the signs of the headings that are kept in the text.
        var text = OneLine(string.Join(' ', body.Split('\n').Take(20).Select(line => line.TrimStart().TrimStart('#'))));
        if (text.Length <= StartLength) return text;
        var space = text.LastIndexOf(' ', StartLength);
        var length = space > 0 ? space : char.IsHighSurrogate(text[StartLength - 1]) ? StartLength - 1 : StartLength;
        return text[..length] + "...";
    }

    public static Pack Build(string title, IReadOnlyList<SourceText> sources) =>
        BuildChosen(title, [.. sources.Select(s => (s, (IReadOnlySet<int>)new HashSet<int>()))]).Pack;

    /// <summary>As <see cref="Build"/>, and also tells which topics the unticked parts became.</summary>
    /// <param name="chosen">Each source with the places in <see cref="Parts"/> of those that are not ticked.</param>
    public static ResearchPack BuildChosen(
        string title, IReadOnlyList<(SourceText Source, IReadOnlySet<int> LeftOut)> chosen)
    {
        var sources = chosen.Select(c => c.Source).ToList();
        var areas = sources.Select(source => (Source: source, Sections: Sections(source))).ToList();
        var headings = areas.SelectMany(a => a.Sections).CountBy(s => s.Path[^1], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(StringComparer.OrdinalIgnoreCase);

        var pack = new Pack { Title = OneLine(title) is { Length: > 0 } t ? t : "Study pack" };
        var images = sources.SelectMany(s => s.Images).DistinctBy(i => i.File).ToDictionary(i => i.File, i => i.Bytes);
        var tooMany = TooMany(sources, images);
        var areaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var topicNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var intro = new StringBuilder();
        var total = Math.Max(1, sources.Sum(Characters));
        foreach (var (area, (source, sections)) in areas.Index())
        {
            var origin = OneLine(source.Origin);
            var domain = new Domain
            {
                Name = Unused(areaNames, NameOf(source)),
                // Its share of all the text in percent, as the file shows it. A very short one still gets questions.
                Weight = Math.Max(1, Math.Round(100.0 * Characters(source) / total, 1)),
            };
            pack.Domains.Add(domain);
            intro.Append($"- {domain.Name}: {origin}\n");

            foreach (var (part, section) in sections.Index())
            {
                // A heading that is used more than once says too little on its own.
                var name = section.Path[^1];
                if (headings[name] > 1) name = string.Join(" > ", section.Path);
                // Progress is kept by topic name, so two areas do not share one.
                if (headings[section.Path[^1]] > 1 && areas.Count > 1 && (section.Path.Count == 1 || topicNames.Contains(name)))
                    name = $"{domain.Name} > {name}";
                var topic = new Topic { Name = Unused(topicNames, name) };
                // The blank line keeps the address out of the first sentence.
                if (domain.Topics.Count == 0) topic.Notes.Append($"Source: {origin}\n\n");
                // After the sections are made, so that their places stay as in Parts.
                topic.Notes.Append(SourceImage.Without(
                    section.Body, [.. source.Images.Where(i => tooMany.Contains(i.File))], keepWords: true));
                domain.Topics.Add(topic);
                topic.NoQuestions = chosen[area].LeftOut.Contains(part);
            }
        }
        pack.Intro = intro.ToString();
        // Read as the saved file will be, so that terms and everything else are the same after a reload.
        pack = ResearchParser.Parse(ResearchWriter.Write(pack), images: file => images.GetValueOrDefault(file));
        return new ResearchPack(pack, [.. pack.Topics.Where(t => t.NoQuestions).Select(t => t.Name)])
        {
            Note = tooMany.Count == 0 ? null
                : $"{tooMany.Count} {(tooMany.Count == 1 ? "image was" : "images were")} left out, the largest first, " +
                  "since research with its images can be 100 MB at most.",
        };
    }

    /// <summary>The largest images, as many as must be left out for the pack to be loaded again.</summary>
    private static HashSet<string> TooMany(List<SourceText> sources, Dictionary<string, byte[]> images)
    {
        var size = images.Values.Sum(b => (long)b.Length) + sources.Sum(s => (long)Encoding.UTF8.GetByteCount(s.Text));
        var left = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, bytes) in images.OrderByDescending(i => i.Value.Length))
        {
            if (size <= PackFile.MaxUnpackedBytes - ForQuestions) break;
            left.Add(file);
            size -= bytes.Length;
        }
        foreach (var file in left) images.Remove(file);
        return left;
    }

    /// <summary>The length of a source, spaces not counted.</summary>
    private static long Characters(SourceText source) =>
        SourceImage.Without(source.Text, source.Images).Count(c => !char.IsWhiteSpace(c));

    private static string NameOf(SourceText source) =>
        OneLine(source.Name) is { Length: > 0 } name ? name
        : OneLine(source.Origin) is { Length: > 0 } origin ? origin : "Source";

    /// <summary>The topics of a source, each with the headings it is under. There is at least one.</summary>
    private static List<Section> Sections(SourceText source)
    {
        // Lone halves of a character would not survive being saved.
        var text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(source.Text)).TrimStart('\uFEFF').ReplaceLineEndings("\n");
        var lines = text.Split('\n');
        var headings = FindHeadings(lines);
        var name = NameOf(source);
        var images = source.Images.Select(i => i.File).ToHashSet(StringComparer.Ordinal);
        string Body(string part) => ResearchBuilder.Body(part, images);

        if (headings.Count == 0)
        {
            var cut = KeepingImages(text, NoteChunker.Split(text, PartLength), source.Images);
            var parts = cut.Select(Body).Where(p => p.Length > 0)
                .Select((body, i) => new Section([$"Part {i + 1}"], body))
                .ToList();
            return parts.Count > 0 ? parts : [new Section([name], "")];
        }

        var sections = new List<Section>();
        var path = new List<(int Level, string Text)>();
        // Headings with nothing under them go with the next text, or they would be lost with their empty topics.
        var waiting = new List<string>();
        var first = headings.Keys.Min();
        var before = Body(string.Join('\n', lines.Take(first)));
        if (before.Length > 0) sections.Add(new Section([name], before));

        var starts = headings.Keys.Order().ToList();
        for (var i = 0; i < starts.Count; i++)
        {
            var (level, heading) = headings[starts[i]];
            path.RemoveAll(p => p.Level >= level);
            path.Add((level, heading));
            var end = i + 1 < starts.Count ? starts[i + 1] : lines.Length;
            var body = Body(string.Join('\n', lines[(starts[i] + 1)..end]));
            if (body.Length == 0)
            {
                waiting.Add(lines[starts[i]].Trim());
                continue;
            }
            if (waiting.Count > 0) body = string.Join('\n', waiting) + "\n\n" + body;
            waiting.Clear();
            sections.Add(new Section([.. path.Select(p => p.Text)], body, true));
        }
        if (waiting.Count > 0)
        {
            var rest = string.Join('\n', waiting);
            if (sections.Count > 0) sections[^1] = sections[^1] with { Body = $"{sections[^1].Body}\n\n{rest}" };
            else sections.Add(new Section([.. path.Select(p => p.Text)], rest, true));
        }
        return sections;
    }

    /// <summary>Moves the cuts that fall between an image's lines, so that the line that says where it is from and
    /// the words of a drawing stay with it. Those words would else be taken for text in the next part.</summary>
    private static List<string> KeepingImages(string text, List<string> cut, IReadOnlyList<SourceImage> images)
    {
        if (images.Count == 0) return cut;
        var files = images.Select(i => i.File).ToHashSet(StringComparer.Ordinal);
        var sources = images.Select(i => i.SourceLine).ToHashSet(StringComparer.Ordinal);
        // From an image line, past its caption, to the end of its source and words.
        var blocks = new List<(int Start, int End)>();
        var lines = text.Split('\n');
        int at = 0, start = -1, waiting = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var from = at;
            at += lines[i].Length + 1;
            // A caption is not longer than a part.
            if (start >= 0 && from - start > PartLength) (start, waiting) = (-1, 0);
            if (SourceImage.FileOf(lines[i]) is { } file && files.Contains(file))
            {
                if (start < 0) start = from;
                waiting++;
            }
            else if (sources.Contains(lines[i]))
            {
                if (start < 0) start = from;
                while (i + 1 < lines.Length && lines[i + 1].StartsWith(SourceImage.WordsMark, StringComparison.Ordinal))
                    at += lines[++i].Length + 1;
                if (--waiting > 0) continue;
                blocks.Add((start, Math.Min(at, text.Length)));
                (start, waiting) = (-1, 0);
            }
        }

        var parts = new List<string>();
        int done = 0, end = 0, block = 0;
        foreach (var part in cut)
        {
            end += part.Length;
            while (block < blocks.Count && blocks[block].End <= end) block++;
            var here = block < blocks.Count && blocks[block].Start < end ? blocks[block].End : end;
            if (here <= done) continue;
            parts.Add(text[done..here]);
            done = here;
        }
        return parts;
    }

    /// <summary>The heading lines by line number. A "#" line in a code block is not one.</summary>
    private static Dictionary<int, (int Level, string Text)> FindHeadings(string[] lines)
    {
        var headings = new Dictionary<int, (int, string)>();
        // A fence that is never closed starts no code block, or one stray line would hide every later heading.
        var closing = new Dictionary<char, int>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (Fence().Match(lines[i]) is { Success: true } fence)
            {
                var mark = fence.Groups["fence"].Value;
                if (closing.GetValueOrDefault(mark[0], -1) != int.MaxValue)
                {
                    var end = i + 1;
                    while (end < lines.Length && !Closes(lines[end], mark)) end++;
                    if (end < lines.Length)
                    {
                        i = end;
                        continue;
                    }
                    // No later fence of this kind can be closed either, unless it is shorter.
                    if (mark.Length == 3) closing[mark[0]] = int.MaxValue;
                }
            }
            else if (Heading().Match(lines[i]) is { Success: true } heading && OneLine(heading.Groups["text"].Value) is { Length: > 0 } text)
                headings[i] = (heading.Groups["marks"].Length, text);
        }
        return headings;

        static bool Closes(string line, string mark)
        {
            var trimmed = line.Trim();
            return trimmed.Length >= mark.Length && trimmed.All(c => c == mark[0]) && line.Length - line.TrimStart().Length <= 3;
        }
    }

    /// <summary>The lines of a topic, without blank ones at the start and end. A line that the file would take for
    /// an image there is none of keeps its description as text.</summary>
    /// <param name="images">The paths of the images of the source.</param>
    private static string Body(string text, HashSet<string> images)
    {
        var lines = text.Split('\n').Select(line =>
        {
            line = line.TrimEnd();
            var start = line.TrimStart();
            if (!start.StartsWith("![", StringComparison.Ordinal) || !line.EndsWith(')')) return line;
            if (OneImage().Match(line) is not { Success: true } image)
                return line[..^start.Length] + start[1..];
            if (SourceImage.FileOf(start) is { } file && images.Contains(file)) return line;
            var description = image.Groups["alt"].Value.Trim();
            return description.Length > 0 ? $"[Image: {description}]" : "[Image]";
        });
        return string.Join('\n', lines).Trim('\n');
    }

    internal static string OneLine(string text) => string.Join(' ',
        new string([.. text.Select(c => char.IsControl(c) || c == '\uFEFF' ? ' ' : c)])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The name, with a number if it has been used.</summary>
    private static string Unused(HashSet<string> used, string name)
    {
        var result = name;
        for (var number = 2; !used.Add(result); number++) result = $"{name} ({number})";
        return result;
    }
}
