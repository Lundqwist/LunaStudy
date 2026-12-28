using System.Diagnostics;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Huge and hostile notes of about 1 MB. Linear work takes well under a second, and quadratic work many
/// minutes, so the limit is wide and does not depend on how busy the computer is.</summary>
public class NoteSpeedTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private const int Size = 1_000_000;

    private static string Times(string part) => string.Concat(Enumerable.Repeat(part, Size / part.Length));

    /// <summary>Reads, divides, searches and marks, as the page does.</summary>
    private static async Task InTime(string notes, params string[] words)
    {
        var watch = Stopwatch.StartNew();
        await Task.Run(() =>
        {
            var pack = new Pack { Domains = { new Domain { Name = "A", Topics = { new Topic { Name = "T" } } } } };
            pack.Topics.Single().Notes.Append(notes);
            var book = new NoteBook(pack);
            var section = book.Sections.Single();
            _ = section.Pieces;
            var search = words.Length > 0 ? words.ToList() : ["a", "*", "_", "[", "|", "`", "absent"];
            foreach (var word in search) book.Search([word]);
            foreach (var block in section.Blocks)
                foreach (var text in block.Texts)
                    NoteBook.Mark(text, search);
        }).WaitAsync(Limit);
        Assert.True(watch.Elapsed < Limit, $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData("*")]
    [InlineData("_")]
    [InlineData("[")]
    [InlineData("]")]
    [InlineData("(")]
    [InlineData("|")]
    [InlineData("`")]
    [InlineData("\\")]
    [InlineData("#")]
    [InlineData(">")]
    [InlineData("*a")]
    [InlineData("a* ")]
    [InlineData(" *a")]
    [InlineData("**a_ ")]
    [InlineData("[a")]
    [InlineData("[](")]
    [InlineData("[](a")]
    [InlineData("[](<")]
    [InlineData("[](a \"")]
    [InlineData("[](a '")]
    [InlineData("[]( ")]
    [InlineData("![](")]
    [InlineData("](")]
    [InlineData("<http://")]
    [InlineData("http://")]
    [InlineData(" http://a")]
    [InlineData("http://a)")]
    [InlineData("` `` ")]
    [InlineData("| a ")]
    [InlineData("- ")]
    public async Task One_long_line(string part) => await InTime("x " + Times(part));

    [Theory]
    [InlineData("http://", ".")]
    [InlineData("http://a", ")")]
    [InlineData("- **a**", " ")]
    [InlineData("- **", "a ")]
    [InlineData("-", " ")]
    [InlineData("#", "#")]
    [InlineData("```", "`")]
    [InlineData("[", "[")]
    public async Task One_long_line_with_a_start(string start, string part) => await InTime(start + Times(part) + "x");

    [Fact]
    public async Task Backtick_runs_of_every_length()
    {
        var text = new StringBuilder("x ");
        for (var i = 1; text.Length < Size; i++) text.Append('`', i).Append('a');
        await InTime(text.ToString());
    }

    [Theory]
    [InlineData("short\n")]
    [InlineData("- item\n")]
    [InlineData("a\n\n")]
    [InlineData("| a | b |\n")]
    [InlineData("a|b\n-|-\n")]
    [InlineData("> q\n")]
    [InlineData("```\n")]
    [InlineData("    code\n\n")]
    [InlineData("- a\n\n  b\n")]
    public async Task A_hundred_thousand_short_lines(string line) =>
        await InTime(string.Concat(Enumerable.Repeat(line, 100_000)));

    [Fact]
    public async Task Lists_nested_very_deep()
    {
        var text = new StringBuilder();
        for (var i = 0; text.Length < Size; i++) text.Append(' ', i).Append("- a\n");
        await InTime(text.ToString());
    }

    [Fact]
    public async Task One_paragraph_of_a_hundred_thousand_lines_with_marks() =>
        await InTime(string.Concat(Enumerable.Repeat("**a [b `c\n", 100_000)));

    [Fact]
    public async Task Searching_many_words_in_many_topics()
    {
        var domain = new Domain { Name = "A" };
        for (var i = 0; i < 2000; i++)
        {
            var topic = new Topic { Name = $"Topic {i}" };
            topic.Notes.Append(string.Concat(Enumerable.Repeat("some words of notes here\n", 40)));
            domain.Topics.Add(topic);
        }
        var book = new NoteBook(new Pack { Domains = { domain } });
        var watch = Stopwatch.StartNew();
        var hits = await Task.Run(() =>
        {
            for (var i = 0; i < 20; i++) book.Search(["words", "here"]);
            return book.Search(NoteBook.Words("some words of notes here"));
        }).WaitAsync(Limit);

        Assert.Equal(2000, hits.Count);
        Assert.True(watch.Elapsed < Limit, $"{watch.Elapsed}");
    }
}
