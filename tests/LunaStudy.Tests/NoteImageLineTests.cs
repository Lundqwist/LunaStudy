using System.Diagnostics;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public sealed class NoteImageLineTests
{
    /// <summary>A line that starts as an image and goes on is not only an image, so its words must stay.</summary>
    [Theory]
    [InlineData("![Logo](a.png) Figure 1 shows the portal (see below)")]
    [InlineData("![Logo](a.png) and ![Other](b.png)")]
    [InlineData("![Logo](a.png) is explained [here](https://example.com/page)")]
    public void Words_after_an_image_on_the_same_line_are_kept(string line)
    {
        var blocks = NoteReader.Read(line, [new PackImage("a.png", "Logo", "h"), new PackImage("b.png", "Other", "i")]);
        var shown = string.Join(' ', blocks.SelectMany(b => b.Texts).Select(t => string.Concat(t.Select(s => s.Text))));
        var last = line.Contains("Figure") ? "below" : line.Contains("Other") ? "Other" : "explained";
        Assert.Contains(last, shown);
    }

    /// <summary>A file name may hold brackets and spaces, and a missing one is still told of.</summary>
    [Theory]
    [InlineData("![Logo](my logo (1).png)")]
    [InlineData("![Logo](gone.png \"A title\")")]
    [InlineData("![Logo](a) b.png)")]
    public void A_line_that_is_only_an_image_stays_one(string line)
    {
        var block = Assert.Single(NoteReader.Read(line, [new PackImage("a) b.png", "Logo", "h")]));
        Assert.Equal("Logo", Assert.IsType<NoteImage>(block).Description);
    }

    /// <summary>Only a colon makes a term. Bold words that begin a sentence are left as they are.</summary>
    [Fact]
    public void A_list_line_that_begins_in_bold_is_shown_as_written()
    {
        var blocks = NoteReader.Read("- **Never** share keys\n- **Key**: a secret\n- **Lock:** a door");
        Assert.Equal(["Never share keys", "Key: a secret", "Lock: a door"],
            blocks.Select(b => string.Concat(b.Texts.Single().Select(s => s.Text))));
        Assert.IsType<NoteItem>(blocks[0]);
        Assert.All(blocks[1..], b => Assert.IsType<NoteTerm>(b));
    }

    /// <summary>A short line that starts as an image and never ends as one. The parser reads it the same way.</summary>
    [Fact]
    public async Task A_short_line_that_starts_as_an_image_is_read_at_once()
    {
        var line = "![](" + new string(' ', 2000) + "x";
        var watch = Stopwatch.StartNew();
        await Task.Run(() => NoteReader.Read(line, []));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }
}

public sealed partial class NotesScreenTests
{
    /// <summary>One picture file shown twice, the first time without a description.</summary>
    [Fact]
    public async Task The_same_image_twice_keeps_each_description()
    {
        var page = await Page.Show(Parse("# T\n## A\n### Pictures\n![](a.png)\n\ntext\n\n![The second caption](a.png)"));

        await page.Open("Pictures");

        Assert.Equal(2, page.Elements("img").Count());
        Assert.Contains("The second caption", page.Content);
    }
}
