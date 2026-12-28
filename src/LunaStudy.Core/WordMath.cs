using System.Text;
using DocumentFormat.OpenXml;

namespace LunaStudy.Core;

/// <summary>Word's equations on one line, so that a half is 1/2 and not 12.</summary>
internal static class WordMath
{
    /// <param name="before">The text it is added to: "2 1/2" must not become "21/2".</param>
    public static string Text(OpenXmlElement equation, StringBuilder before)
    {
        var text = new StringBuilder();
        if (before.Length > 0 && char.IsDigit(before[^1])) text.Append(before[^1]);
        var known = text.Length;
        Add(equation, text);
        return text.ToString(known, text.Length - known);
    }

    private static void Add(OpenXmlElement parent, StringBuilder to)
    {
        foreach (var child in parent.ChildElements)
        {
            switch (child.LocalName)
            {
                case "t": to.Append(child.InnerText); break;
                case "sym": to.Append(WordSymbols.Named(Value(child, "char"), Value(child, "font"))); break;
                case "del" or "moveFrom": break;
                case "f":
                    if (to.Length > 0 && char.IsDigit(to[^1])) to.Append(' ');
                    to.Append(Group(Part(child, "num"))).Append('/').Append(Group(Part(child, "den")));
                    break;
                case "sSup": to.Append($"{Group(Part(child, "e"))}^{Group(Part(child, "sup"))}"); break;
                case "sSub": to.Append($"{Group(Part(child, "e"))}_{Group(Part(child, "sub"))}"); break;
                case "sSubSup":
                    to.Append($"{Group(Part(child, "e"))}_{Group(Part(child, "sub"))}^{Group(Part(child, "sup"))}");
                    break;
                case "sPre":
                    to.Append($"_{Group(Part(child, "sub"))}^{Group(Part(child, "sup"))} {Part(child, "e")}");
                    break;
                case "rad":
                    var degree = Part(child, "deg");
                    to.Append(degree.Length > 0 ? $"root {degree} of ({Part(child, "e")})" : $"√({Part(child, "e")})");
                    break;
                case "nary":
                    to.Append(Setting(child, "chr") ?? "∫");
                    if (Part(child, "sub") is { Length: > 0 } from) to.Append('_').Append(Group(from));
                    if (Part(child, "sup") is { Length: > 0 } until) to.Append('^').Append(Group(until));
                    to.Append(' ').Append(Part(child, "e"));
                    break;
                case "d":
                    to.Append(Setting(child, "begChr") ?? "(");
                    to.AppendJoin(Setting(child, "sepChr") ?? "|", Parts(child, "e"));
                    to.Append(Setting(child, "endChr") ?? ")");
                    break;
                case "func": to.Append($"{Part(child, "fName")} {Part(child, "e")}"); break;
                case "limLow" or "limUpp": to.Append($"{Part(child, "e")}[{Part(child, "lim")}]"); break;
                case "acc" or "bar" or "groupChr":
                    // The mark over it, or a line if it does not say which.
                    to.Append(Part(child, "e")).Append(Setting(child, "chr") ?? (child.LocalName == "acc" ? "\u0302" : "\u0305"));
                    break;
                case "eqArr": to.AppendJoin("; ", Parts(child, "e")); break;
                case "m": to.Append('[').AppendJoin("; ", child.ChildElements.Where(c => c.LocalName == "mr")
                    .Select(row => string.Join(", ", Parts(row, "e")))).Append(']'); break;
                default:
                    if (!child.LocalName.EndsWith("Pr", StringComparison.Ordinal)) Add(child, to);
                    break;
            }
        }
    }

    private static IEnumerable<string> Parts(OpenXmlElement element, string name) =>
        element.ChildElements.Where(c => c.LocalName == name).Select(part =>
        {
            var text = new StringBuilder();
            Add(part, text);
            return text.ToString().Trim();
        });

    private static string Part(OpenXmlElement element, string name) => Parts(element, name).FirstOrDefault() ?? "";

    /// <summary>In brackets if it is more than one number or name.</summary>
    private static string Group(string text) =>
        text.All(c => char.IsLetterOrDigit(c) || c is '.' or ',') ? text : $"({text})";

    /// <summary>A setting such as which bracket is used. It may be there and be empty.</summary>
    private static string? Setting(OpenXmlElement element, string name) =>
        element.ChildElements.FirstOrDefault(c => c.LocalName == element.LocalName + "Pr")?
            .ChildElements.FirstOrDefault(c => c.LocalName == name) is { } setting ? Value(setting, "val") ?? "" : null;

    private static string? Value(OpenXmlElement element, string name) =>
        element.GetAttributes().FirstOrDefault(a => a.LocalName == name).Value;
}
