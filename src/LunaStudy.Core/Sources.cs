namespace LunaStudy.Core;

/// <summary>The text of one source, in full.</summary>
/// <param name="Name">The title of the page or file, for headings.</param>
/// <param name="Origin">The web address or the file name.</param>
/// <param name="Text">Markdown or plain text.</param>
public sealed record SourceText(string Name, string Origin, string Text);

/// <summary>What came of one source: its text, or a problem to show. A note may go with the text, such as that some
/// pages were empty.</summary>
public sealed record SourceResult(string Origin, SourceText? Source, string? Problem, string? Note = null)
{
    /// <summary>With fewer characters than this, spaces not counted, there is almost no text to learn from.</summary>
    private const int MinText = 300;

    /// <summary>The text as a source, or <paramref name="tooLittle"/> as the problem if there is almost none.</summary>
    public static SourceResult Of(
        string name, string origin, string text, string? note = null, string tooLittle = "It has almost no text.") =>
        text.Count(c => !char.IsWhiteSpace(c)) < MinText
            ? new SourceResult(origin, null, tooLittle)
            : new SourceResult(origin, new SourceText(name, origin, text), null, note);
}
