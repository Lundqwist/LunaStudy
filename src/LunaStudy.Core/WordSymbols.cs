using System.Globalization;
using System.Text;

namespace LunaStudy.Core;

/// <summary>Characters from Word's symbol fonts, which the file has only as a place in the font.</summary>
internal static class WordSymbols
{
    private const string Unknown = "[symbol]";

    /// <summary>The Symbol font from 0x20 to 0x7E and from 0xA0 to 0xFE. A space stands for a place with nothing.</summary>
    private const string First =
        " !∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_‾αβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼";
    private const string Second =
        "€ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊〈®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪ 〉∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭";

    /// <summary>The ones used in running text.</summary>
    private static readonly Dictionary<int, string> Wingdings = new()
    {
        [0x4A] = "☺", [0x4C] = "☹", [0x6C] = "●", [0x6E] = "■", [0x6F] = "□", [0x9F] = "•", [0xA7] = "▪", [0xA8] = "☐",
        [0xDF] = "←", [0xE0] = "→", [0xE1] = "↑", [0xE2] = "↓", [0xE7] = "←", [0xE8] = "→", [0xE9] = "↑", [0xEA] = "↓",
        [0xF0] = "⇒", [0xF3] = "⇔", [0xFB] = "✗", [0xFC] = "✓", [0xFD] = "☒", [0xFE] = "☑",
    };

    /// <summary>A symbol by its number in a font. One not known here is said to be there, rather than left out.</summary>
    public static string Named(string? number, string? font)
    {
        if (!int.TryParse(number, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) || code is < 0x20 or > 0xFFFF)
            return Unknown;
        if (Find(code, font) is { } found) return found;
        return code is >= 0xD800 and < 0xF900 || IsSymbolFont(font) ? Unknown : ((char)code).ToString();
    }

    /// <summary>Text where the characters of a symbol font are the usual ones instead.</summary>
    public static string Plain(string text, string? font)
    {
        if (!text.Any(c => c is >= '\uF020' and <= '\uF0FF')) return text;
        var plain = new StringBuilder();
        foreach (var c in text) plain.Append(c is >= '\uF020' and <= '\uF0FF' ? Find(c, font) ?? Unknown : c.ToString());
        return plain.ToString();
    }

    private static bool IsSymbolFont(string? font) =>
        font is not null && (font.Equals("Symbol", StringComparison.OrdinalIgnoreCase)
            || font.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase)
            || font.Equals("Webdings", StringComparison.OrdinalIgnoreCase));

    private static string? Find(int code, string? font)
    {
        if (code is >= 0xF000 and <= 0xF0FF) code -= 0xF000;
        if ("Symbol".Equals(font, StringComparison.OrdinalIgnoreCase))
        {
            if (code == 0x20) return " ";
            var found = code is > 0x20 and <= 0x7E ? First[code - 0x20] : code is >= 0xA0 and <= 0xFE ? Second[code - 0xA0] : ' ';
            return found == ' ' ? null : found.ToString();
        }
        return "Wingdings".Equals(font, StringComparison.OrdinalIgnoreCase) ? Wingdings.GetValueOrDefault(code) : null;
    }
}
