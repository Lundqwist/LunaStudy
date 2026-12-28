using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class ResearchBuilderTests
{
    private static SourceText Source(string name, string text, string? origin = null) => new(name, origin ?? $"{name}.txt", text);

    private static Pack Build(params SourceText[] sources) => ResearchBuilder.Build("Test pack", sources);

    private static Pack Reload(Pack pack) => ResearchParser.Parse(ResearchWriter.Write(pack));

    private static string Notes(Topic topic) => topic.Notes.ToString().ReplaceLineEndings("\n").TrimEnd('\n');

    private static string AllNotes(Pack pack) => string.Join('\n', pack.Topics.Select(Notes));

    /// <summary>Every line with text is a line of the notes, or a heading that became a topic name.</summary>
    private static void AssertNothingLost(Pack pack, params string[] texts)
    {
        var lines = pack.Topics.SelectMany(t => Notes(t).Split('\n')).ToList();
        var names = pack.Topics.Select(t => t.Name).ToList();
        foreach (var line in texts.SelectMany(t => t.ReplaceLineEndings("\n").Split('\n')).Select(l => l.TrimEnd()))
        {
            if (line.Length == 0 || lines.Remove(line)) continue;
            var heading = line.TrimStart().TrimStart('#').Trim();
            Assert.True(line.TrimStart().StartsWith('#') && names.Any(n => n.Contains(heading)), $"Lost line: \"{line}\"");
        }
    }

    private static void AssertSame(Pack first, Pack second)
    {
        Assert.Equal(first.Title, second.Title);
        Assert.Equal(first.Intro, second.Intro);
        Assert.Equal(first.Domains.Select(d => (d.Name, d.Weight)), second.Domains.Select(d => (d.Name, d.Weight)));
        Assert.Equal(first.Topics.Select(t => (t.Name, Notes(t))), second.Topics.Select(t => (t.Name, Notes(t))));
    }

    [Fact]
    public void Every_line_survives_writing_and_parsing()
    {
        var text = """
            Before the first heading.

            # Cells
            A cell is the smallest living unit.

            ## Membrane
            - **Membrane**: the outer layer of a cell
            | Part | Job |
            |---|---|
            | Nucleus | Holds the genes |

            > A quoted line.
            \# written with a backslash
            \\## written with two
            #no space after the mark
            ####### seven marks
                indented code line
            """;

        var pack = Build(Source("Biology", text));
        var again = Reload(pack);

        AssertNothingLost(pack, text);
        AssertNothingLost(again, text);
        AssertSame(pack, again);
        Assert.Empty(again.Warnings);
        Assert.Equal(["Biology", "Cells", "Membrane"], again.Topics.Select(t => t.Name));
    }

    [Fact]
    public void Each_source_is_an_area_with_its_origin_first()
    {
        var pack = Build(
            Source("One", "# A\ntext of a", "https://example.com/one"),
            Source("Two", "text of b", "two.pdf"));

        Assert.Equal(["One", "Two"], pack.Domains.Select(d => d.Name));
        Assert.StartsWith("Source: https://example.com/one\n\ntext of a", Notes(pack.Domains[0].Topics[0]));
        Assert.StartsWith("Source: two.pdf\n\ntext of b", Notes(pack.Domains[1].Topics[0]));
        Assert.Contains("https://example.com/one", pack.Intro);
        Assert.Contains("two.pdf", pack.Intro);
    }

    [Fact]
    public void Weight_is_the_percentage_of_the_text_and_at_least_one()
    {
        var pack = Build(Source("Tiny", "a"), Source("Empty", ""), Source("Big", new string('a', 1000) + new string(' ', 5000)));

        Assert.Equal([1, 1, 99.9], pack.Domains.Select(d => d.Weight));

        pack = Build(Source("A", new string('a', 60_000)), Source("B", new string('b', 20_000)));
        Assert.Equal([75, 25], pack.Domains.Select(d => d.Weight));
    }

    [Fact]
    public void Two_sources_with_the_same_name_stay_apart()
    {
        var pack = Reload(Build(Source("Notes", "first text"), Source("notes", "second text")));

        Assert.Equal(["Notes", "notes (2)"], pack.Domains.Select(d => d.Name));
        Assert.Contains("first text", Notes(pack.Domains[0].Topics[0]));
        Assert.Contains("second text", Notes(pack.Domains[1].Topics[0]));
    }

    [Fact]
    public void A_heading_inside_a_closed_code_block_is_not_a_topic()
    {
        var text = "# Real\n```\n## x\n```\n~~~~\n## y\n~~~~\nafter";

        var pack = Build(Source("Code", text));

        Assert.Equal(["Real"], pack.Topics.Select(t => t.Name));
        AssertNothingLost(Reload(pack), text);
    }

    [Theory]
    [InlineData("```")]
    [InlineData("~~~")]
    public void A_fence_that_is_never_closed_hides_no_headings_and_loses_nothing(string fence)
    {
        var text = $"# One\nfirst\n{fence}\n## Two\nsecond\n# Three\nthird";

        var pack = Build(Source("Code", text));

        Assert.Equal(["One", "Two", "Three"], pack.Topics.Select(t => t.Name));
        AssertNothingLost(Reload(pack), text);
    }

    [Fact]
    public void Headings_with_nothing_under_them_are_kept()
    {
        var text = "# Chapter\n## Section\nbody text\n# Appendix\n## Also empty\n";

        var pack = Reload(Build(Source("Book", text)));

        Assert.Equal(["Section"], pack.Topics.Select(t => t.Name));
        Assert.Contains("# Chapter", AllNotes(pack));
        Assert.Contains("# Appendix", AllNotes(pack));
        Assert.Contains("## Also empty", AllNotes(pack));
    }

    [Fact]
    public void A_source_of_headings_only_still_holds_them()
    {
        var pack = Reload(Build(Source("Outline", "# First\n## Second\n### Third")));

        var notes = AllNotes(pack);
        var names = string.Join('\n', pack.Topics.Select(t => t.Name));
        foreach (var heading in new[] { "First", "Second", "Third" })
            Assert.Contains(heading, notes + names);
    }

    [Fact]
    public void Repeated_headings_within_and_across_sources_get_unique_topic_names()
    {
        var one = "# Sweden\n## History\nold kings\n# Norway\n## History\nvikings\n# Summary\nnorth";
        var two = "# Sweden\n## History\nother text\n# Summary\nmore\n# Summary\nstill more";

        var pack = Reload(Build(Source("A", one), Source("B", two)));
        var names = pack.Topics.Select(t => t.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Sweden > History", names);
        Assert.Contains("Norway > History", names);
        foreach (var body in new[] { "old kings", "vikings", "north", "other text", "more", "still more" })
            Assert.Contains(body, AllNotes(pack));
    }

    [Fact]
    public void Lines_that_look_like_pack_format_stay_notes()
    {
        var text = """
            # Format
            ## Area (80%)
            text of the area
            #### Q: Is this a question?
            - [x] yes
            - [ ] no
              - because
            > explanation
            Battery: 3
            Written by: someone
            """;

        var pack = Reload(Build(Source("Format", text)));

        Assert.Single(pack.Domains);
        Assert.Empty(pack.Questions);
        Assert.Empty(pack.Batteries);
        Assert.Empty(pack.Warnings);
        AssertNothingLost(pack, text);
    }

    [Fact]
    public void A_line_that_is_an_image_keeps_its_description_and_causes_no_warning()
    {
        var text = "before\n![A heart](pics/heart.png)\n  ![](x.png)\n![one](a.png) and ![two](b.png)\nafter";

        var pack = Reload(Build(Source("Pictures", text)));

        Assert.Empty(pack.Warnings);
        Assert.Empty(pack.AllImages);
        var notes = AllNotes(pack);
        Assert.Contains("[Image: A heart]", notes);
        Assert.Contains("[Image]", notes);
        Assert.Contains("[one](a.png) and ![two](b.png)", notes);
    }

    [Fact]
    public void Swedish_letters_survive()
    {
        var text = "# Överläkaren på ön\nÅke åt räksmörgås, Örjan äter ägg. ÅÄÖ åäö é";

        var pack = Reload(Build(Source("Läkemedel och vård", text, "läkemedel å.txt")));

        Assert.Equal("Läkemedel och vård", pack.Domains[0].Name);
        Assert.Equal("Överläkaren på ön", pack.Topics.Single().Name);
        Assert.Contains("Åke åt räksmörgås, Örjan äter ägg. ÅÄÖ åäö é", AllNotes(pack));
        Assert.Contains("läkemedel å.txt", AllNotes(pack));
    }

    [Theory]
    [InlineData("word ")]
    [InlineData("x")]
    [InlineData("😀")]
    public void One_very_long_line_is_divided_into_parts_with_all_of_it(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 40_000 / piece.Length));

        var pack = Reload(Build(Source("Long", text)));
        var parts = pack.Topics.Select(Notes).ToList();
        parts[0] = parts[0]["Source: Long.txt\n\n".Length..];

        Assert.True(parts.Count >= 7);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, 6000));
        Assert.Equal(Enumerable.Range(1, parts.Count).Select(n => $"Part {n}"), pack.Topics.Select(t => t.Name));
        static string Bare(string s) => new([.. s.Where(c => !char.IsWhiteSpace(c))]);
        Assert.Equal(Bare(text), Bare(string.Concat(parts)));
    }

    [Fact]
    public void An_empty_name_falls_back_to_the_origin_and_then_to_a_fixed_one()
    {
        var pack = Reload(ResearchBuilder.Build("  ",
            [new SourceText("", "from.txt", "first text"), new SourceText(" \t ", "", "second text")]));

        Assert.Equal("Study pack", pack.Title);
        Assert.Equal(["from.txt", "Source"], pack.Domains.Select(d => d.Name));
        Assert.Contains("second text", AllNotes(pack));
    }

    [Fact]
    public void Names_with_line_breaks_and_brackets_do_not_break_the_file()
    {
        var pack = Reload(ResearchBuilder.Build("A\n## title", [Source("Report (2024)\n### x", "some text", "r.txt")]));

        Assert.Equal("A ## title", pack.Title);
        Assert.Equal("Report (2024) ### x", pack.Domains.Single().Name);
        Assert.Single(pack.Topics);
    }

    [Fact]
    public void No_sources_give_an_empty_pack()
    {
        var pack = Build();

        Assert.Empty(pack.Domains);
        Assert.Equal("Test pack", pack.Title);
    }

    [Fact]
    public void Questions_can_be_drawn_from_the_result()
    {
        var text = "# Cells\n- **Nucleus**: holds the genes\n- **Membrane**: keeps the cell together\n"
            + "- **Ribosome**: makes proteins\n- **Vacuole**: stores water";

        var pack = Build(Source("Biology", text));
        var bank = QuestionBank.Build(pack, new Random(1));
        var drawn = Selection.Draw(pack, bank, 3, new PackProgress(), new Random(1));

        Assert.NotNull(drawn);
        Assert.Equal(3, drawn.Count);
        Assert.All(drawn, q => Assert.Equal("Biology", q.Domain));
    }

    private static List<string> Statements(Pack pack) =>
        StatementSplitter.Split(pack.Topics.Select(Notes).ToList()).SelectMany(s => s).ToList();

    [Theory]
    [InlineData("notes.pdf")]
    [InlineData("My notes (final).DOCX")]
    [InlineData("anteckningar på svenska.txt")]
    [InlineData("page.htm")]
    [InlineData("read.me.markdown")]
    [InlineData("https://example.com/page")]
    public void The_source_line_gives_no_question(string origin)
    {
        var pack = Build(Source("S", "The heart pumps blood through the whole body.", origin));

        Assert.Equal(["The heart pumps blood through the whole body."], Statements(pack));
    }

    [Theory]
    [InlineData("Source: the sun is the source of nearly all energy on earth.")]
    [InlineData("Source: a spring where a river begins high in the mountains")]
    [InlineData("Source: smith.pdf | page 4 | the liver breaks down most medicines")]
    public void Another_line_that_starts_with_source_is_still_asked_about(string line)
    {
        var pack = Reload(Build(Source("S", $"# Energy\n{line}")));

        Assert.Contains(line, AllNotes(pack));
        Assert.Contains(Statements(pack), s => s.Contains(line.Split(' ')[^1]));
    }

    [Fact]
    public void A_sentence_that_starts_with_source_and_ends_with_a_file_name_is_still_asked_about()
    {
        const string line = "Source: the hospital requires that every dose is signed for in the file journal.txt";

        var pack = Build(Source("S", $"# Rules\n{line}"));

        Assert.Contains(line, AllNotes(pack));
        Assert.Contains(Statements(pack), s => s.Contains("every dose is signed for"));
    }

    [Fact]
    public void Old_mac_and_windows_line_breaks_and_a_byte_order_mark_are_handled()
    {
        var pack = Reload(Build(Source("S", "\uFEFF# One\r\nfirst\r# Two\r\nsecond   ")));

        Assert.Equal(["One", "Two"], pack.Topics.Select(t => t.Name));
        Assert.EndsWith("second", AllNotes(pack));
    }

    [Fact]
    public void Half_a_character_does_not_stop_the_pack_from_being_saved()
    {
        var pack = Build(Source("S", "before \uD800 after"));

        var bytes = new UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(ResearchWriter.Write(pack));

        Assert.Contains("before \uFFFD after", Encoding.UTF8.GetString(bytes));
    }
}
