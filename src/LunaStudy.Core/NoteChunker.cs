namespace LunaStudy.Core;

/// <summary>Cuts long notes into parts that each fit in the model's memory.</summary>
public static class NoteChunker
{
    /// <summary>Parts of at most <paramref name="max"/> characters, which joined give back the notes. Each part ends
    /// at a blank line if possible, else a line break, the end of a sentence, a space, or else at the limit.</summary>
    public static List<string> Split(string notes, int max)
    {
        // Two, so that a surrogate pair always fits.
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 2);
        var parts = new List<string>();
        var start = 0;
        while (notes.Length - start > max)
        {
            var length = Cut(notes.AsSpan(start, max + 1));
            parts.Add(notes.Substring(start, length));
            start += length;
        }
        if (start < notes.Length) parts.Add(notes[start..]);
        return parts;
    }

    /// <summary>The length of the next part. <paramref name="text"/> is one character longer than a part may be.</summary>
    private static int Cut(ReadOnlySpan<char> text)
    {
        var max = text.Length - 1;
        var part = text[..max];

        for (var i = max - 1; i > 0; i--)
            if (part[i] == '\n' && (part[i - 1] == '\n' || (i > 1 && part[i - 1] == '\r' && part[i - 2] == '\n')))
                return i + 1;

        var line = part.LastIndexOf('\n');
        if (line >= 0) return line + 1;

        for (var i = max - 1; i > 0; i--)
            if (char.IsWhiteSpace(part[i]) && part[i - 1] is '.' or '!' or '?')
                return i + 1;

        var space = part.LastIndexOf(' ');
        if (space >= 0) return space + 1;

        // Not between the two halves of a character or of a line break.
        return char.IsHighSurrogate(text[max - 1]) || (text[max - 1] == '\r' && text[max] == '\n') ? max - 1 : max;
    }
}
