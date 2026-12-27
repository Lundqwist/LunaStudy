namespace LunaStudy.Core;

/// <summary>Cuts long notes into parts that each fit in the model's memory.</summary>
public static class NoteChunker
{
    /// <summary>Parts of at most <paramref name="max"/> characters, which joined give back the notes. Each part ends
    /// at a blank line if possible, else a line break, the end of a sentence, a space, or else at the limit. A break
    /// that leaves a part under a quarter of the limit is only taken if no later one is found, so that a heading does
    /// not become a part of its own.</summary>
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
        var enough = max / 4;

        var blank = 0;
        for (var i = max - 1; i > 0 && blank == 0; i--)
            if (part[i] == '\n' && (part[i - 1] == '\n' || (i > 1 && part[i - 1] == '\r' && part[i - 2] == '\n')))
                blank = i + 1;
        if (blank > 0 && blank >= enough) return blank;

        var line = part.LastIndexOf('\n') + 1;
        if (line > 0 && line >= enough) return line;

        var sentence = 0;
        for (var i = max - 1; i > 0 && sentence == 0; i--)
            if (char.IsWhiteSpace(part[i]) && part[i - 1] is '.' or '!' or '?')
                sentence = i + 1;
        if (sentence > 0 && sentence >= enough) return sentence;

        var space = part.LastIndexOf(' ') + 1;
        if (space > 0 && space >= enough) return space;

        // All breaks are early: the latest of them.
        var latest = Math.Max(Math.Max(blank, line), Math.Max(sentence, space));
        if (latest > 0) return latest;

        // Not between the two halves of a character or of a line break.
        return char.IsHighSurrogate(text[max - 1]) || (text[max - 1] == '\r' && text[max] == '\n') ? max - 1 : max;
    }
}
