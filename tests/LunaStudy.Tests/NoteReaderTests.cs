using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class NoteReaderTests
{
    /// <summary>The blocks written short: **bold**, //italic//, `code`, words{address}.</summary>
    private static string[] Read(string notes, IReadOnlyList<PackImage>? images = null) =>
        NoteReader.Read(notes, images).Select(Short).ToArray();

    private static string Text(IEnumerable<NoteSpan> spans) => string.Concat(spans.Select(s =>
    {
        var text = s.Text;
        if (s.Style.HasFlag(NoteStyle.Code)) text = $"`{text}`";
        if (s.Style.HasFlag(NoteStyle.Italic)) text = $"//{text}//";
        if (s.Style.HasFlag(NoteStyle.Bold)) text = $"**{text}**";
        return s.Link is null ? text : $"{text}{{{s.Link}}}";
    }));

    private static string Short(NoteBlock block) => block switch
    {
        NoteParagraph p => "p:" + Text(p.Text),
        NoteHeading h => $"h{h.Level}:{Text(h.Text)}",
        NoteItem i => $"li{i.Level}[{i.Marker}]:{Text(i.Text)}",
        NoteTerm t => "term:" + Text(t.Text),
        NoteCode c => $"code[{c.Language}]:{string.Concat(c.Text.Select(s => s.Text))}",
        NoteTable t => (t.Header ? "table+:" : "table:")
            + string.Join(" / ", t.Rows.Select(r => string.Join(" ; ", r.Select(Text)))),
        NoteImage i => $"img[{i.Image?.File ?? "missing"}]:{i.Description}",
        _ => "?",
    };

    private static string Inline(string text) => Text(NoteReader.Inline(text));

    [Fact]
    public void Lists_keep_their_levels_and_numbers()
    {
        Assert.Equal(
            ["p:Intro:", "li0[•]:one", "li1[•]:two", "li2[•]:three", "li1[•]:four", "li0[•]:five", "li0[•]:plus"],
            Read("Intro:\n- one\n  - two\n    * three\n  - four\n- five\n+ plus"));
        Assert.Equal(["li0[1.]:first", "li0[2.]:second"],
            Read("1. first\n2. second"));
        Assert.Equal(["li0[7)]:seven", "li0[12.]:twelve"], Read("7) seven\n\n12. twelve"));
    }

    [Fact]
    public void Further_lines_and_paragraphs_stay_with_their_item()
    {
        Assert.Equal(["li0[•]:one goes on", "li0[]:its second paragraph", "p:outside"],
            Read("- one\n  goes on\n\n  its second paragraph\n\noutside"));
    }

    /// <summary>A wrapped sentence can start with a year and a full stop.</summary>
    [Fact]
    public void A_year_at_the_start_of_a_wrapped_line_is_not_a_list()
    {
        Assert.Equal(["p:It was made in 1999. Then it grew."], Read("It was made in\n1999. Then it grew."));
        Assert.Equal(["p:-5 degrees and *bold"], Read("-5 degrees and *bold"));
    }

    [Fact]
    public void Terms_show_the_term_in_bold_before_its_definition()
    {
        Assert.Equal(["term:**Region**: An area with `datacenters`"],
            Read("- **Region**: An area with `datacenters`"));
        Assert.Equal(["term:**Zone**: One building"], Read("- **Zone:** One building"));
        // Indented, it is a list item and not a term of its own.
        Assert.Equal(["li0[•]:a", "li1[•]:**Term**: meaning"], Read("- a\n  - **Term**: meaning"));
    }

    [Theory]
    [InlineData("```sql\nSELECT *\n  FROM t;\n```\nafter", "code[sql]:SELECT *\n  FROM t;")]
    [InlineData("~~~\n```\n- not a list\n~~~\nafter", "code[]:```\n- not a list")]
    [InlineData("````\n```\nx\n````\nafter", "code[]:```\nx")]
    public void Code_between_fences_is_shown_as_written(string notes, string code) =>
        Assert.Equal([code, "p:after"], Read(notes));

    [Theory]
    [InlineData("```\nx\n# not a heading\n| a |", "code[]:x\n# not a heading\n| a |")]
    [InlineData("~~~ py\nprint(1)", "code[py]:print(1)")]
    [InlineData("```", "code[]:")]
    public void A_fence_that_is_never_closed_takes_the_rest(string notes, string code) =>
        Assert.Equal([code], Read(notes));

    [Fact]
    public void Backticks_within_a_line_are_no_fence()
    {
        Assert.Equal(["p:`az group list` lists them"], Read("```az group list``` lists them"));
    }

    [Fact]
    public void Indented_text_after_a_blank_line_is_code()
    {
        Assert.Equal(["p:Run:", "code[]:a = 1\n\n    b = 2", "p:done"],
            Read("Run:\n\n    a = 1\n\n        b = 2\n\ndone"));
    }

    [Fact]
    public void Tables_with_and_without_outer_pipes()
    {
        Assert.Equal(["table+:Name ; Use / VM ; **runs** code"],
            Read("| Name | Use |\n|:-----|----:|\n| VM | **runs** code |"));
        Assert.Equal(["table+:a ; b / 1 ; 2", "p:end"], Read("a | b\n--|--\n1 | 2\n\nend"));
        Assert.Equal(["table:x ; y"], Read("| x | y |"));
    }

    [Fact]
    public void Ragged_tables_keep_every_cell()
    {
        Assert.Equal(["table+:a ; b / 1 / 2 ; 3 ; 4 ;  ; 5 / last ; open"],
            Read("| a | b |\n|---|---|\n| 1 |\n| 2 | 3 | 4 || 5 |\n| last | open"));
    }

    [Fact]
    public void A_pipe_with_a_backslash_is_part_of_the_cell()
    {
        Assert.Equal([@"table:a|b ; `x | y` ; \\server\"], Read(@"| a\|b | `x \| y` | \\server\ |"));
    }

    [Fact]
    public void Long_tables_and_code_are_cut_into_parts_with_nothing_left_out()
    {
        var table = NoteReader.Read("|h|\n|-|\n" + string.Join('\n', Enumerable.Range(0, 120).Select(i => $"|r{i}|")))
            .Cast<NoteTable>().ToList();
        Assert.Equal([true, false, false], table.Select(t => t.Header));
        Assert.Equal(121, table.Sum(t => t.Rows.Count));
        var code = NoteReader.Read("```x\n" + string.Join('\n', Enumerable.Range(0, 250)) + "\n```")
            .Cast<NoteCode>().ToList();
        Assert.Equal(["x", "", ""], code.Select(c => c.Language));
        Assert.Equal(string.Join('\n', Enumerable.Range(0, 250)),
            string.Join('\n', code.Select(c => c.Text.Single().Text)));
    }

    [Fact]
    public void Headings_in_the_notes()
    {
        Assert.Equal(["h4:Four", "h1:C#", "h2:Closed", "p:#hashtag", "p:####### seven"],
            Read("#### Four\n# C#\n## Closed ##\n#hashtag\n\n####### seven"));
    }

    [Fact]
    public void Lines_of_dashes_and_quotes_stay_apart()
    {
        Assert.Equal(["p:a", "p:---", "p:* * *", "p:> quoted", "p:> again", "p:b", "p:Image source: page"],
            Read("a\n---\n* * *\n> quoted\n> again\nb\nImage source: page"));
    }

    [Fact]
    public void Image_lines_become_images_and_missing_ones_say_so()
    {
        var chart = new PackImage("img/chart.png", "A chart", "h");
        Assert.Equal(["img[img/chart.png]:A chart", "img[img/chart.png]:With [brackets]", "img[missing]:Gone"],
            Read("![A chart](./img/chart.png)\n![With \\[brackets\\]](<img/chart.png> \"title\")\n![Gone](x.png)",
                [chart]));
        // Without images, as in the introduction, or within a sentence, the line stays as written.
        Assert.Equal(["p:![A chart](img/chart.png)"], Read("![A chart](img/chart.png)"));
        Assert.Equal(["p:See ![A chart](img/chart.png) here"], Read("See ![A chart](img/chart.png) here", [chart]));
    }

    [Theory]
    [InlineData("**bold** and __also__", "**bold** and **also**")]
    [InlineData("*it* and _too_", "//it// and //too//")]
    [InlineData("***both***", "**//both//**")]
    [InlineData("**bold *and italic* inside**", "**bold ****//and italic//**** inside**")]
    [InlineData("un**believ**able", "un**believ**able")]
    [InlineData("file_name_here and 2*3*4", "file_name_here and 2*3*4")]
    [InlineData("a * b * c", "a * b * c")]
    [InlineData("**never closed", "**never closed")]
    [InlineData("closed** never opened", "closed** never opened")]
    [InlineData("**** and _____", "**** and _____")]
    [InlineData("`**not bold**` ok", "`**not bold**` ok")]
    [InlineData("``a ` tick``", "`a ` tick`")]
    [InlineData("one ` alone", "one ` alone")]
    [InlineData("`` two ` one", "`` two ` one")]
    [InlineData(@"\*stars\* \[x\] \`tick\` \_u\_ \# \| C:\temp \\server\share", @"*stars* [x] `tick` _u_ # | C:\temp \\server\share")]
    [InlineData("[no link] and (brackets)", "[no link] and (brackets)")]
    [InlineData("[open](", "[open](")]
    [InlineData("[open](https://a.com", "[open](https://a.com{https://a.com/}")]
    [InlineData("a] b) [c", "a] b) [c")]
    [InlineData("<b>bold</b> <script>x</script> &amp;", "<b>bold</b> <script>x</script> &amp;")]
    [InlineData("", "")]
    public void Inline_writing(string written, string shown) => Assert.Equal(shown, Inline(written));

    [Theory]
    [InlineData("[docs](https://learn.microsoft.com/a)", "docs{https://learn.microsoft.com/a}")]
    [InlineData("[docs](HTTPS://Example.COM/A \"T\")", "docs{https://example.com/A}")]
    [InlineData("[docs](<http://example.com/a b>)", "docs{http://example.com/a%20b}")]
    [InlineData("[w](https://en.wikipedia.org/wiki/A_(b))", "w{https://en.wikipedia.org/wiki/A_(b)}")]
    [InlineData("[**big** one](http://a.com)", "**big**{http://a.com/} one{http://a.com/}")]
    [InlineData("[](http://a.com)", "http://a.com{http://a.com/}")]
    [InlineData("See http://a.com/x.", "See http://a.com/x{http://a.com/x}.")]
    [InlineData("(see http://a.com/x)", "(see http://a.com/x{http://a.com/x})")]
    [InlineData("<https://a.com/?q=1&r=2>", "https://a.com/?q=1&r=2{https://a.com/?q=1&r=2}")]
    [InlineData("[u](https://user:pw@example.com/)", "u{https://user:pw@example.com/}")]
    public void Web_addresses_become_links(string written, string shown) => Assert.Equal(shown, Inline(written));

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x](  javascript:alert(1)  )")]
    [InlineData("[x](<javascript:alert(1)>)")]
    [InlineData("[x](< javascript:alert(1)>)")]
    [InlineData("[x](java\tscript:alert(1))")]
    [InlineData("[x](java\u0001script:alert(1))")]
    [InlineData("[x](\u0000javascript:alert(1))")]
    [InlineData("[x](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("[x](file:///C:/Windows/notepad.exe)")]
    [InlineData("[x](FILE://server/share)")]
    [InlineData(@"[x](\\server\share\a.exe)")]
    [InlineData(@"[x](C:\Windows\notepad.exe)")]
    [InlineData("[x](//server/share)")]
    [InlineData("[x](ms-settings:display)")]
    [InlineData("[x](mailto:a@example.com)")]
    [InlineData("[x](ftp://example.com/)")]
    [InlineData("[x](www.example.com)")]
    [InlineData("[x](page.html)")]
    [InlineData("[x](#top)")]
    [InlineData("[x](http:)")]
    [InlineData("[x](https://)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<file:///c:/a>")]
    public void No_other_address_becomes_a_link(string written)
    {
        var spans = NoteReader.Inline(written);

        Assert.All(spans, s => Assert.Null(s.Link));
        Assert.Equal(written, string.Concat(spans.Select(s => s.Text)));
    }

    [Fact]
    public void Every_link_in_mixed_text_is_http_or_https()
    {
        string[] parts =
        [
            "[", "]", "(", ")", "<", ">", "http://", "https://", "javascript:", "file:", "data:", "a.com", " ", "\"",
            "'", "*", "_", "`", "\\", "|", "!", "@", ".", "\t", "å",
        ];
        var random = new Random(7);
        for (var n = 0; n < 20000; n++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => parts[random.Next(parts.Length)]));
            foreach (var span in NoteReader.Read(text).SelectMany(b => b.Texts).SelectMany(t => t))
                if (span.Link is { } link)
                    Assert.True(new Uri(link).Scheme is "http" or "https", $"{text} -> {link}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n  \n")]
    public void No_notes_give_no_blocks(string notes) => Assert.Empty(NoteReader.Read(notes));

    [Fact]
    public void Windows_and_old_line_endings_read_the_same()
    {
        Assert.Equal(Read("- a\n- b\n\nc"), Read("- a\r\n- b\r\n\r\nc"));
        Assert.Equal(Read("- a\n- b\n\nc"), Read("- a\r- b\r\rc"));
    }

    /// <summary>The shared helpers of the parser were moved out. Terms and image paths are read as before.</summary>
    [Fact]
    public void The_parser_still_reads_terms_and_image_paths()
    {
        var png = Pictures.Png();
        var pack = ResearchParser.Parse(
            "# T\n## A\n### B\n- **One**: first\n* **Two:** second \n- **Three**:\n  - **Nested**: no\n"
            + "![P](././img/a.png)\n![Q](<img/a.png> \"t\")",
            images: file => file == "img/a.png" ? png : null);
        var topic = pack.Topics.Single();

        Assert.Equal([new Term("One", "first"), new Term("Two", "second")], topic.Terms);
        Assert.Equal(["img/a.png", "img/a.png"], topic.Images.Select(i => i.File));
        Assert.Empty(pack.Warnings);
    }
}
