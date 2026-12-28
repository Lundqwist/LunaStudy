using LunaStudy.Core;

namespace LunaStudy.Tests;

public class NoteBookTests
{
    private const string Research = """
        # Research

        Intro about the exam, see https://example.com.

        ## Compute (30%)

        ### Virtual machines

        A virtual machine is **hard**ware in software. Ångström över ärende.

        ![Zebra diagram](z.png)

        #### Q: Which QUESTIONWORD is right?
        ![QUESTIONIMAGE](q.png)
        - [x] ANSWERWORD
        - [ ] WRONGWORD
          - WHYWORD
        > EXPLAINWORD

        ### Only questions here

        #### Q: Another SECRETWORD?
        - [x] a
        - [ ] b

        ## Storage

        ### Blobs

        - **Blob**: An object in storage
        """;

    private static Pack Parse(string text = Research) =>
        ResearchParser.Parse(text, images: _ => Pictures.Png());

    private static List<string> Titles(NoteBook book, string query) =>
        book.Search(NoteBook.Words(query)).Select(h => book.Sections[h.Section].Title).ToList();

    private static string Everything(NoteBook book) => string.Join('\n', book.Sections.Select(s =>
        s.Area + " " + s.Title + " " + string.Join(' ',
            s.Blocks.SelectMany(b => b.Texts).SelectMany(t => t).Select(x => x.Text + x.Link))
        + string.Join(' ', s.Blocks.OfType<NoteImage>().Select(i => i.Image?.File + i.Image?.Description))));

    [Fact]
    public void The_introduction_comes_first_and_topics_without_notes_are_left_out()
    {
        var book = new NoteBook(Parse());

        Assert.Equal([("", "Introduction"), ("Compute", "Virtual machines"), ("Storage", "Blobs")],
            book.Sections.Select(s => (s.Area, s.Title)));
    }

    [Fact]
    public void No_question_text_or_question_image_is_anywhere()
    {
        var book = new NoteBook(Parse());

        foreach (var secret in new[] { "QUESTIONWORD", "QUESTIONIMAGE", "ANSWERWORD", "WRONGWORD", "WHYWORD",
            "EXPLAINWORD", "SECRETWORD", "q.png" })
        {
            Assert.DoesNotContain(secret, Everything(book));
            Assert.Empty(Titles(book, secret));
        }
        Assert.Contains("z.png", Everything(book));
    }

    [Theory]
    [InlineData("# T\n## A\n### B\n#### Q: x?\n- [x] a\n- [ ] b", false)]
    [InlineData("# T", false)]
    [InlineData("# T\n\n   \n", false)]
    [InlineData("# T\nOnly an introduction", true)]
    [InlineData("# T\n## A\n### B\na note", true)]
    public void Whether_there_are_notes(string research, bool expected) =>
        Assert.Equal(expected, NoteBook.HasNotes(ResearchParser.Parse(research)));

    [Theory]
    [InlineData("HARDWARE", "Virtual machines")]
    [InlineData("ångström ÖVER Ärende", "Virtual machines")]
    [InlineData("software machine", "Virtual machines")]
    [InlineData("zebra", "Virtual machines")]
    [InlineData("example.com", "Introduction")]
    [InlineData("**hard**", null)]
    [InlineData("hardware blob", null)]
    [InlineData("nothinglikeit", null)]
    [InlineData("   \t ", null)]
    [InlineData("", null)]
    [InlineData(".*", null)]
    [InlineData("<script>", null)]
    [InlineData("\\", null)]
    public void Searching(string query, string? found) =>
        Assert.Equal(found is null ? [] : [found], Titles(new NoteBook(Parse()), query));

    [Fact]
    public void Words_in_the_topic_name_count_together_with_words_in_the_text()
    {
        var book = new NoteBook(Parse());

        var hit = Assert.Single(book.Search(["blobs"]));
        Assert.Equal(-1, hit.Block);
        Assert.Contains("object in storage", hit.Snippet);
        Assert.Equal(["Virtual machines"], Titles(book, "virtual ärende"));
    }

    [Fact]
    public void The_hit_names_the_first_block_that_has_a_word()
    {
        var book = new NoteBook(ResearchParser.Parse("# T\n## A\n### B\nfirst\n\nsecond\n\nneedle last"));

        Assert.Equal(2, book.Search(["needle"]).Single().Block);
    }

    [Fact]
    public void The_same_word_twice_is_one_and_there_are_at_most_twenty()
    {
        Assert.Equal(["a", "b"], NoteBook.Words("  a  A b\n a "));
        Assert.Equal(20, NoteBook.Words(string.Join(' ', Enumerable.Range(0, 500))).Count);
    }

    [Fact]
    public void A_snippet_is_short_whole_words_around_the_hit()
    {
        var long_ = string.Join(' ', Enumerable.Range(0, 100).Select(i => "word" + i));
        var book = new NoteBook(ResearchParser.Parse($"# T\n## A\n### B\n{long_} NEEDLE {long_}"));

        var snippet = book.Search(["needle"]).Single().Snippet;

        Assert.Contains("NEEDLE", snippet);
        Assert.StartsWith("...word", snippet);
        Assert.EndsWith("...", snippet);
        Assert.InRange(snippet.Length, 100, 200);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(101)]
    public void A_snippet_never_breaks_a_character_of_two_halves(int around)
    {
        foreach (var shift in new[] { "", "x" })
        {
            var emoji = string.Concat(Enumerable.Repeat("\U0001F600", around));
            var book = new NoteBook(ResearchParser.Parse($"# T\n## A\n### B\n{shift}{emoji}hit{shift}{emoji}"));

            var snippet = book.Search(["hit"]).Single().Snippet;

            Assert.Contains("hit", snippet);
            for (var i = 0; i < snippet.Length; i++)
                if (char.IsSurrogate(snippet[i]))
                    Assert.True(char.IsSurrogatePair(snippet, i++), snippet);
        }
    }

    private static string Marked(IReadOnlyList<NoteSpan> spans, params string[] words) =>
        string.Concat(NoteBook.Mark(spans, words).Select(p => p.Hit ? $"[{p.Span.Text}]" : p.Span.Text));

    [Fact]
    public void A_word_is_marked_also_across_formatting()
    {
        Assert.Equal("[hard][ware] in [soft]ware", Marked(NoteReader.Inline("**hard**ware in software"), "HARDWARE", "soft"));
        var parts = NoteBook.Mark(NoteReader.Inline("**hard**ware"), ["rdwa"]);
        Assert.Equal([("ha", false, NoteStyle.Bold), ("rd", true, NoteStyle.Bold),
                ("wa", true, NoteStyle.None), ("re", false, NoteStyle.None)],
            parts.Select(p => (p.Span.Text, p.Hit, p.Span.Style)));
    }

    [Theory]
    [InlineData("aaaa", "aa", "[aaaa]")]
    [InlineData("aaa", "aa", "[aa]a")]
    [InlineData("abc", "abcd", "abc")]
    [InlineData("abc", "", "abc")]
    [InlineData("", "a", "")]
    [InlineData("Åke åker", "åke", "[Åke] [åke]r")]
    public void Marking_edges(string text, string word, string marked) =>
        Assert.Equal(marked, Marked([new NoteSpan(text)], word));

    [Fact]
    public void A_short_topic_is_one_piece_and_so_is_an_empty_one()
    {
        var section = new NoteBook(ResearchParser.Parse("# T\n## A\n### B\nshort\n\nnotes")).Sections.Single();

        Assert.Equal([0], section.Pieces);
        Assert.Equal(2, section.EndOf(0));
        Assert.Equal(0, section.PieceOf(1));
        var blank = new NoteBook(ResearchParser.Parse("# T\n## A\n### B\n   x")).Sections.Single();
        Assert.Equal([0], blank.Pieces);
    }

    [Fact]
    public void A_long_topic_is_cut_into_pieces_that_cover_every_block_once()
    {
        var notes = string.Join("\n\n", Enumerable.Range(0, 300).Select(i => $"Paragraph {i} " + new string('x', 200)));
        var section = new NoteBook(ResearchParser.Parse("# T\n## A\n### B\n" + notes)).Sections.Single();
        var pieces = section.Pieces;

        Assert.True(pieces.Count > 5);
        var blocks = Enumerable.Range(0, pieces.Count)
            .SelectMany(p => Enumerable.Range(pieces[p], section.EndOf(p) - pieces[p]).Select(b => (p, b))).ToList();
        Assert.Equal(Enumerable.Range(0, 300), blocks.Select(x => x.b));
        Assert.All(blocks, x => Assert.Equal(x.p, section.PieceOf(x.b)));
    }

    [Fact]
    public void A_piece_has_at_most_four_images()
    {
        var notes = string.Join('\n', Enumerable.Range(0, 11).Select(i => $"![I{i}](a.png)"));
        var section = new NoteBook(Parse("# T\n## A\n### B\n" + notes)).Sections.Single();

        Assert.Equal([0, 4, 8], section.Pieces);
        Assert.Equal(11, section.EndOf(2));
    }
}
