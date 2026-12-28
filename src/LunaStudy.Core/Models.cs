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

/// <summary>An image of a pack. The bytes are not kept here, see <see cref="Pack.ReadImage"/>.</summary>
/// <param name="File">The path relative to the research file, with "/" between folders.</param>
/// <param name="Hash">SHA-256 of the file's bytes.</param>
public sealed record PackImage(string File, string Description, string Hash);

public sealed record ImageData(byte[] Bytes, string MediaType);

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
    /// <summary>What the question is based on, shown with it.</summary>
    public List<PackImage> Images { get; init; } = [];

    public int CorrectCount => Options.Count(o => o.Correct);

    /// <summary>Stable across runs, so progress survives restarts and reimports.</summary>
    public string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text + "|" +
        string.Join("|", Options.Where(o => o.Correct).Select(o => o.Text).Order(StringComparer.Ordinal)) +
        // Nothing is added without images, so questions saved before there were any keep their ids.
        string.Concat(Images.Select(i => i.Hash).Order(StringComparer.Ordinal).Select(h => "|image:" + h)))))[..16];
}

public sealed record Term(string Name, string Definition);

public sealed class Topic
{
    public required string Name { get; init; }
    /// <summary>Whether no questions are to be made from its notes and terms. Those written in the file are asked.</summary>
    public bool NoQuestions { get; set; }
    public StringBuilder Notes { get; } = new();
    public List<Term> Terms { get; } = [];
    public List<Question> Questions { get; } = [];
    /// <summary>The images shown by lines in the notes.</summary>
    public List<PackImage> Images { get; } = [];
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
    /// <summary>Questions in the file that were left out. <see cref="Warnings"/> says why.</summary>
    public int SkippedQuestions { get; set; }
    /// <summary>Gives the bytes of an image file, or null if there is no such file.</summary>
    public Func<string, byte[]?> ImageSource { get; set; } = _ => null;

    /// <summary>The number of different image files in questions and notes.</summary>
    public int ImageCount => AllImages.Select(i => i.File).Distinct(StringComparer.Ordinal).Count();
    public IEnumerable<PackImage> AllImages => Topics.SelectMany(t => t.Images.Concat(t.Questions.SelectMany(q => q.Images)));

    public IEnumerable<Topic> Topics => Domains.SelectMany(d => d.Topics);
    public IEnumerable<Question> Questions => Topics.SelectMany(t => t.Questions);

    /// <summary>The battery names, with "Battery 10" after "Battery 9".</summary>
    public IReadOnlyList<string> Batteries => Questions.Select(q => q.Battery)
        .Where(b => b.Length > 0)
        .Distinct()
        .Order(StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering))
        .ToList();

    /// <summary>Reads one image when it is needed. Null if it is missing or has changed since
    /// <paramref name="image"/> was made, as when a saved session is older than the pack.</summary>
    public ImageData? ReadImage(PackImage image)
    {
        if (!PackFile.IsSafePath(image.File) || PackFile.MediaType(image.File) is not { } type) return null;
        var bytes = ImageSource(image.File);
        return bytes is not null && bytes.Length <= PackFile.MaxImageBytes && PackFile.Hash(bytes) == image.Hash
            ? new ImageData(bytes, type)
            : null;
    }
}
