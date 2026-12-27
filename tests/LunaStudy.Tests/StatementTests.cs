using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Dividing notes into statements and parts, and above all that no text is lost on the way.</summary>
public partial class StatementTests
{
    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static List<string> Split(string notes) => StatementSplitter.Split([notes]).Single();

    private static List<string> Words(string text) => [.. Word().Matches(text).Select(m => m.Value)];

    /// <summary>The lines that have to be in some statement, without their list marks. Headings, images, links,
    /// code fences, ruled lines and "Fact:" lines are what may be left out.</summary>
    private static IEnumerable<string> Content(string notes) =>
        from line in notes.ReplaceLineEndings("\n").Split('\n')
        where line.Trim().Length > 0
        where !Regex.IsMatch(line, @"^\s*(#{1,6}\s|```|~~~|Fact:|!\[[^\]]*\]\([^)]*\)\s*$|\[Image[^\]]*\]\s*$|<?https?://\S+>?\s*$)")
        where !Regex.IsMatch(line, @"^[\s|:*_-]*$")
        select Regex.Replace(line, @"^\s*([-*+]|\d{1,2}[.)])\s+(\[[ xX]\]\s+)?", "");

    /// <summary>The lines of which some word is not in the statements, in the order of the notes.</summary>
    private static List<string> Lost(string notes, IReadOnlyList<string> parts)
    {
        var said = Words(string.Join(" ", StatementSplitter.Split(parts).SelectMany(p => p)));
        var at = 0;
        var lost = new List<string>();
        foreach (var line in Content(notes))
        {
            var next = at;
            var all = true;
            foreach (var word in Words(line))
            {
                var found = said.IndexOf(word, next);
                if (found < 0) { all = false; break; }
                next = found + 1;
            }
            if (all) at = next;
            else lost.Add(line);
        }
        return lost;
    }

    private static List<string> Lost(string notes) => Lost(notes, [notes]);

    private static Pack Research()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "research", "AZ-900.md"))) folder = folder.Parent!;
        return ResearchParser.Parse(File.ReadAllText(Path.Combine(folder.FullName, "research", "AZ-900.md")));
    }

    [Fact]
    public void No_word_of_the_AZ_900_notes_is_lost()
    {
        var pack = Research();
        var total = 0;
        foreach (var topic in pack.Topics)
        {
            var notes = string.Concat(QuestionGenerator.Chunks(topic));
            var parts = NoteChunker.Split(notes, 2000);

            Assert.Equal([], Lost(notes, parts));
            var statements = StatementSplitter.Split(parts).SelectMany(p => p).ToList();
            var said = Words(string.Join(" ", statements)).CountBy(w => w).ToDictionary();
            Assert.All(Words(string.Join("\n", Content(notes))).CountBy(w => w),
                w => Assert.True(said.GetValueOrDefault(w.Key) >= w.Value, $"{topic.Name}: {w.Key}"));
            total += statements.Count;
        }
        Assert.InRange(total, 150, 260);
    }

    [Theory]
    [InlineData("- Alpha bravo charlie delta echo foxtrot golf hotel\n- Requirements for india juliett kilo:\n\nLima mike november oscar papa quebec romeo.")]
    [InlineData("Lima mike november oscar papa quebec romeo sierra.\n\n- Remember the india juliett kilo:")]
    [InlineData("1. Alpha bravo charlie delta echo foxtrot golf hotel\n2. Open the india juliett menu and choose:\n\n## Next\nLima mike november oscar papa quebec romeo.")]
    public void A_list_item_ending_in_a_colon_with_nothing_under_it_is_kept(string notes) =>
        Assert.Equal([], Lost(notes));

    [Theory]
    [InlineData("| Alphaservice | Bravotier |\n|---|---|\n\nLima mike november oscar papa quebec romeo.")]
    [InlineData("Lima mike november oscar papa quebec romeo.\n\n| Alphaservice | Bravotier |\n|:--|--:|")]
    public void A_table_header_without_rows_is_kept(string notes) => Assert.Equal([], Lost(notes));

    [Fact]
    public void A_wrapped_line_that_starts_with_a_year_keeps_the_year()
    {
        const string notes = "The alpha service was first launched by bravo in the year\n" +
                             "2010. It has grown a great deal since then.";

        Assert.Equal([], Lost(notes));
        Assert.Contains(Split(notes), s => s.Contains("2010"));
    }

    [Fact]
    public void A_comment_line_in_a_code_block_is_kept()
    {
        const string notes = "Run the alpha command to sign in to bravo.\n\n```\naz login\n" +
                             "# Always sign out afterwards on shared computers\n```";

        Assert.Contains(Split(notes), s => s.Contains("sign out afterwards"));
    }

    [Fact]
    public void Text_between_two_images_on_one_line_is_kept()
    {
        const string notes = "![a](a.png) Encryption at rest is always turned on ![b](b.png)";

        Assert.Contains(Split(notes), s => s.Contains("Encryption at rest"));
    }

    [Fact]
    public void A_short_sentence_before_a_link_is_kept()
    {
        const string notes = "Never open port 3389 to all: [guidance](https://example.com/a)";

        Assert.Contains(Split(notes), s => s.Contains("Never open port 3389"));
    }

    [Fact]
    public void Headings_images_and_links_on_their_own_are_no_statements()
    {
        const string notes = "## Heading alone\n\n![a chart](img/a.png)\n\n[Image: a chart]\n\n" +
                             "https://example.com/page\n\n- [Read more](https://example.com)\n\n" +
                             "Source: https://example.com\n\n---\n\n## Another heading";

        Assert.Empty(Split(notes));
    }

    [Fact]
    public void Empty_notes_and_notes_of_only_signs_give_nothing()
    {
        Assert.Empty(StatementSplitter.Split([]));
        Assert.All(new[] { "", " \r\n\r\n ", "```\n```", "|||", "- \n- \n", "***" },
            notes => Assert.Empty(Split(notes)));
    }

    [Fact]
    public void Each_list_item_is_a_statement_with_its_heading_and_lead_in()
    {
        const string notes = "## Storage\nThe redundancy options are:\n\n" +
                             "- Locally redundant storage keeps three copies\n" +
                             "- [ ] Zone redundant storage spreads copies over zones\n" +
                             "* Geo redundant storage copies to a second region";

        Assert.Equal(
            [
                "Storage - The redundancy options are: Locally redundant storage keeps three copies",
                "Storage - The redundancy options are: Zone redundant storage spreads copies over zones",
                "Storage - The redundancy options are: Geo redundant storage copies to a second region",
            ],
            Split(notes));
    }

    [Fact]
    public void A_nested_item_stands_under_the_items_it_is_inside()
    {
        const string notes = "- Compute services that you can rent:\n" +
                             "  - Containers, which share the operating system:\n" +
                             "    - Container Instances runs one container quickly\n" +
                             "  - Functions run code when an event happens\n" +
                             "- Storage is billed by the amount that is kept";

        Assert.Equal(
            [
                "Compute services that you can rent - Containers, which share the operating system: " +
                "Container Instances runs one container quickly",
                "Compute services that you can rent: Functions run code when an event happens",
                "Storage is billed by the amount that is kept",
            ],
            Split(notes));
        Assert.Equal([], Lost(notes));
    }

    [Fact]
    public void Numbered_items_lose_only_their_numbers_and_a_wrapped_item_stays_whole()
    {
        const string notes = "1. Create a resource group for the application\n" +
                             "2) Create a virtual network inside that group,\n   with one subnet for each tier\n" +
                             "3. Deploy the virtual machines into the subnets";

        var statements = Split(notes);

        Assert.Equal(3, statements.Count);
        Assert.Equal("Create a virtual network inside that group, with one subnet for each tier", statements[1]);
        Assert.Equal([], Lost(notes));
    }

    [Fact]
    public void Each_table_row_is_a_statement_under_the_header()
    {
        const string notes = "| Access tier | Minimum days |\n|---|---|\n| Cool access tier | 30 days at least |\n" +
                             "| Archive access tier | 180 days at least |";

        Assert.Equal(
            [
                "Access tier | Minimum days: Cool access tier | 30 days at least",
                "Access tier | Minimum days: Archive access tier | 180 days at least",
            ],
            Split(notes));
    }

    [Theory]
    [InlineData("A service can, e.g. Azure Files, be reached over the network.")]
    [InlineData("The tier that is offline, i.e. Archive, is cheapest to store in.")]
    [InlineData("Hot costs more to store vs. Cool but less to read from.")]
    [InlineData("The minimum is approx. 30 Days for data kept in Cool.")]
    [InlineData("The promised uptime is 99.95 percent, or 4.38 Hours of downtime a year.")]
    [InlineData("Man kan t.ex. Azure Files använda för delade mappar på nätet.")]
    [InlineData("Flera tjänster, bl.a. Azure Functions, körs utan egna servrar.")]
    public void An_abbreviation_or_a_decimal_does_not_end_a_sentence(string sentence) =>
        Assert.Equal([sentence], Split(sentence));

    [Fact]
    public void A_paragraph_is_divided_into_its_sentences_also_in_Swedish()
    {
        const string notes = "Molnet ger tillgång till datorkraft över internet. Åtkomsten styrs med roller i " +
                             "Entra ID.\nÖverföring ut ur Azure kostar pengar! Är det gratis att ladda upp data?";

        Assert.Equal(
            [
                "Molnet ger tillgång till datorkraft över internet.",
                "Åtkomsten styrs med roller i Entra ID.",
                "Överföring ut ur Azure kostar pengar!",
                "Är det gratis att ladda upp data?",
            ],
            Split(notes));
    }

    [Fact]
    public void A_lead_in_with_nothing_under_it_is_kept()
    {
        Assert.Equal([], Lost("Alpha bravo charlie delta echo foxtrot golf hotel:"));
        Assert.Equal([], Lost("Alpha bravo charlie delta echo foxtrot golf:\n\nHotel india juliett kilo lima mike:\n\n## X"));
    }

    [Fact]
    public void Windows_line_endings_give_the_same_statements()
    {
        const string notes = "## Storage\nBlob storage keeps unstructured data such as video.\n\n" +
                             "The options are:\n- Hot is for data that is read often\n- Cool is for data read less\n\n" +
                             "| Name | Days |\n|---|---|\n| Cold access tier | 90 days at least |\n";

        Assert.Equal(Split(notes), Split(notes.Replace("\n", "\r\n")));
        Assert.DoesNotContain(Split(notes.Replace("\n", "\r\n")), s => s.Contains('\r'));
    }

    [Fact]
    public void A_list_cut_at_a_part_border_keeps_its_heading_and_lead_in_in_both_parts()
    {
        var parts = StatementSplitter.Split(
        [
            "## Zones\nZones give you:\n- Separate power for each group of datacenters\n",
            "- Separate cooling for each group of datacenters\n",
        ]);

        Assert.Equal(["Zones - Zones give you: Separate power for each group of datacenters"], parts[0]);
        Assert.Equal(["Zones - Zones give you: Separate cooling for each group of datacenters"], parts[1]);
    }

    [Fact]
    public void A_table_cut_at_a_part_border_keeps_its_header_in_the_next_part()
    {
        // As NoteChunker cuts: at a line break, which stays with the part before it.
        const string header = "| Access tier | Minimum days |\n|---|---|\n";

        var cutBeforeRows = StatementSplitter.Split([header, "| Cool access tier | 30 days at least |"]);
        var cutBetweenRows = StatementSplitter.Split(
            [header + "| Cool access tier | 30 days at least |\n", "| Cold access tier | 90 days at least |"]);

        Assert.Equal("Access tier | Minimum days: Cool access tier | 30 days at least", Assert.Single(cutBeforeRows[1]));
        Assert.Equal("Access tier | Minimum days: Cold access tier | 90 days at least", Assert.Single(cutBetweenRows[1]));
    }

    [Fact]
    public void A_short_statement_is_joined_only_within_its_part()
    {
        var parts = StatementSplitter.Split(["A region is a set of datacenters.\n\nShort one.", "Tiny.", "Also tiny."]);

        Assert.Equal(["A region is a set of datacenters. Short one."], parts[0]);
        Assert.Equal(["Tiny."], parts[1]);
        Assert.Equal(["Also tiny."], parts[2]);
    }

    [Fact]
    public void A_fact_line_is_left_out_only_when_the_notes_already_say_it()
    {
        const string notes = "A reservation is a discount for committing to one or three years.\n" +
                             "Fact: A reservation is a discount for committing to one or three years.\n" +
                             "Fact: Spot machines can be taken back by Azure at short notice.\n" +
                             "Fact: A reservation is a discount for committing to 5 years.";

        Assert.Equal(
            [
                "A reservation is a discount for committing to one or three years.",
                "Spot machines can be taken back by Azure at short notice.",
                "A reservation is a discount for committing to 5 years.",
            ],
            Split(notes));
    }

    /// <summary>Made-up notes in which every word is different, so that a lost one cannot hide.</summary>
    [Fact]
    public void No_word_is_lost_from_two_thousand_made_up_notes_in_parts()
    {
        var random = new Random(44);
        for (var round = 0; round < 2000; round++)
        {
            var number = 0;
            string Text() => string.Join(' ', Enumerable.Range(0, random.Next(1, 9)).Select(_ => $"w{number++}"));
            var blocks = Enumerable.Range(0, random.Next(1, 9)).Select(_ => random.Next(8) switch
            {
                0 => $"{Text()}. A{Text()}. Å{Text()}!",
                1 => $"- {Text()}\n- {Text()}\n  - {Text()}",
                2 => $"{Text()}:\n- {Text()}\n- {Text()}",
                3 => $"- {Text()}:\n  - {Text()}\n  - {Text()}",
                4 => $"| {Text()} | {Text()} |\n|---|---|\n| {Text()} | {Text()} |",
                5 => $"## {Text()}\n{Text()}\n{Text()}",
                6 => $"{Text()}:",
                _ => $"1. {Text()}\n   {Text()}\n2. {Text()}",
            }).ToList();
            var notes = string.Join(random.Next(2) == 0 ? "\n\n" : "\r\n\r\n", blocks);

            var lost = Lost(notes, NoteChunker.Split(notes, random.Next(40, 300)));

            // A part border may cut a word in two only when there is nowhere else to cut, which there always is here.
            Assert.True(lost.Count == 0, $"Round {round}: lost \"{string.Join("\", \"", lost)}\" from:\n{notes}");
        }
    }

    [Theory]
    [InlineData("## Heading\n\n")]
    [InlineData("## Heading\r\n\r\n")]
    [InlineData("# A rather longer heading about storage\n\n")]
    public void A_heading_is_not_left_as_a_part_of_its_own(string heading)
    {
        var text = heading + string.Concat(Enumerable.Repeat("This sentence is under the heading. ", 100));

        var parts = NoteChunker.Split(text, 2000);

        Assert.Equal(text, string.Concat(parts));
        Assert.StartsWith(heading, parts[0]);
        Assert.True(parts[0].Length > 500, $"The first part has {parts[0].Length} characters.");
    }

    [Fact]
    public void The_parts_of_the_AZ_900_notes_give_the_notes_back()
    {
        foreach (var topic in Research().Topics)
        {
            var notes = string.Concat(QuestionGenerator.Chunks(topic));
            foreach (var max in new[] { 50, 200, 500, 2000 })
            {
                var parts = NoteChunker.Split(notes, max);
                Assert.Equal(notes, string.Concat(parts));
                Assert.All(parts, p => Assert.InRange(p.Length, 1, max));
            }
        }
    }
}
