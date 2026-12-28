using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Images in Markdown files in other places than on a line of their own, and drawings without a size.</summary>
public class MarkdownImageTests
{
    private static readonly string Words = string.Join(' ', Enumerable.Repeat("Plants turn light into sugar.", 20));

    private static byte[] Png(int side = 300)
    {
        var data = new byte[60];
        ((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]).CopyTo(data, 0);
        "IHDR"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), side);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), side);
        return data;
    }

    private static SourceText Read(string markdown)
    {
        var result = FileText.Read("notes.md", Encoding.UTF8.GetBytes(markdown + "\n\n" + Words),
            new Dictionary<string, byte[]> { ["chart.png"] = Png() });
        return result.Source ?? throw new InvalidOperationException(result.Problem);
    }

    /// <summary>The text before the closing words, with the image lines written short.</summary>
    private static string Short(SourceText source)
    {
        var text = source.Text.ReplaceLineEndings("\n");
        text = text[..text.IndexOf(Words, StringComparison.Ordinal)].TrimEnd();
        foreach (var image in source.Images) text = text.Replace($"]({image.File})\n{image.SourceLine}", "]<IMAGE>");
        return text;
    }

    [Theory]
    [InlineData("See ![A](chart.png) here.\nMore.", "See here.\nMore.\n\n![A]<IMAGE>")]
    [InlineData("See ![A][c] here.\n\n[c]: chart.png", "See here.\n\n![A]<IMAGE>\n\n[c]: chart.png")]
    [InlineData("See ![c][] here.\n\n[c]: chart.png", "See here.\n\n![c]<IMAGE>\n\n[c]: chart.png")]
    [InlineData("[![A](chart.png)](https://example.org) End.", "End.\n\n![A]<IMAGE>")]
    [InlineData("- One ![A](chart.png)\n- Two", "- One\n- Two\n\n![A]<IMAGE>")]
    [InlineData("| a | b |\n|---|---|\n| 1 | ![A](chart.png) |\n| 2 | x |",
        "| a | b |\n|---|---|\n| 1 | |\n| 2 | x |\n\n![A]<IMAGE>")]
    [InlineData("Use `![A](chart.png)` for it.", "Use `![A](chart.png)` for it.")]
    [InlineData("```\n![A](chart.png)\n```", "```\n![A](chart.png)\n```")]
    public void An_image_goes_after_what_it_is_in(string markdown, string expected) =>
        Assert.Equal(expected, Short(Read(markdown)));

    [Fact]
    public void Lines_that_end_as_on_Windows_give_the_same()
    {
        const string markdown = "# Title\nSee ![A](chart.png) here.\nMore.\n\n![B](chart.png)\n\n- x ![C](chart.png)\n- y";
        Assert.Equal(Short(Read(markdown)), Short(Read(markdown.Replace("\n", "\r\n"))));
    }

    [Theory]
    [InlineData("![")]
    [InlineData("![a](")]
    [InlineData("![a](b \"")]
    [InlineData("[![a](chart.png)](")]
    [InlineData("`")]
    [InlineData("``` ")]
    [InlineData("> ")]
    [InlineData("data:image/png;base64,")]
    [InlineData("![a](<")]
    [InlineData("((")]
    public void A_strange_line_does_not_take_long(string piece)
    {
        var clock = Stopwatch.StartNew();
        Read(string.Concat(Enumerable.Repeat(piece, 100_000 / piece.Length)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"It took {clock.Elapsed}.");
    }

    [Theory]
    // A sign, unless something is said of it or in it.
    [InlineData("0 0 24 24", "", "", false)]
    [InlineData("0 0 64 64", "", "", false)]
    [InlineData("0 0 24 24", "A cell", "", true)]
    [InlineData("0 0 24 24", "", "<text>pH</text>", true)]
    [InlineData("0 0 65 24", "", "", true)]
    [InlineData("0 0 150 150", "", "", true)]
    public void A_drawing_without_a_size_is_kept_unless_it_looks_like_a_sign(
        string box, string description, string inside, bool kept)
    {
        var svg = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='{box}'><path d='M0 0L9 9'/>{inside}</svg>";
        Assert.Equal(kept, ImageFilter.Take(Encoding.UTF8.GetBytes(svg), description, "x") is not null);
    }
}
