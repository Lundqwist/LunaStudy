using System.Globalization;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class FormatTests
{
    private const string Sample =
        """
        # Sample exam

        Made from two sources.

        Source: https://example.org/guide

        ## First (72.5%)
        ### Animals
        Some notes.

        A second paragraph.
        - **Cat**: A small pet that purrs
        - **Dog**: A pet that barks
        - **Cow**: A farm animal that gives milk

        #### Q: Which one purrs?
        - [x] Cat
        - [ ] Dog
          - Dogs bark.
        > Cats purr.
        Battery: Battery 1
        Written by: qwen3:14b

        #### Q: Which one barks?
        - [x] Dog
        - [ ] Cat
        Battery: Battery 10

        ## Second (27.5%)
        ### Colours
        #### Q: Pick TWO warm colours
        - [x] Red
        - [x] Orange
          - Orange is warm.
        - [ ] Blue
        Battery: Battery 9
        """;

    private static Pack Parsed() => ResearchParser.Parse(Sample);

    private static string RealResearch()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "research")))
            folder = folder.Parent;
        return File.ReadAllText(Path.Combine(folder!.FullName, "research", "AZ-900.md"));
    }

    private static Pack RoundTrip(Pack pack) => ResearchParser.Parse(ResearchWriter.Write(pack), "Fallback");

    /// <summary>Everything a research file holds, one line per item, so two packs can be compared.</summary>
    private static List<string> Contents(Pack pack)
    {
        var lines = new List<string> { $"title={pack.Title}", $"intro={pack.Intro.ReplaceLineEndings("\n")}" };
        foreach (var domain in pack.Domains)
        {
            lines.Add($"area={domain.Name}|{domain.Weight.ToString("R", CultureInfo.InvariantCulture)}");
            foreach (var topic in domain.Topics)
            {
                lines.Add($"topic={topic.Name}");
                lines.Add($"notes={topic.Notes.ToString().ReplaceLineEndings("\n")}");
                lines.AddRange(topic.Terms.Select(t => $"term={t.Name}|{t.Definition}"));
                foreach (var q in topic.Questions)
                {
                    lines.Add($"question={q.Id}|{q.Domain}|{q.Topic}|{q.Text}|{q.Explanation}|{q.Battery}|{q.WrittenBy}|{q.Source}");
                    lines.AddRange(q.Options.Select(o => $"option={o.Text}|{o.Correct}|{o.Why}"));
                }
            }
        }
        return lines;
    }

    [Fact]
    public void A_pack_with_batteries_round_trips()
    {
        var pack = Parsed();

        var again = RoundTrip(pack);

        Assert.Empty(pack.Warnings);
        Assert.Empty(again.Warnings);
        Assert.Equal(Contents(pack), Contents(again));
        Assert.Equal("Sample exam", again.Title);
        Assert.Equal([72.5, 27.5], again.Domains.Select(d => d.Weight));
        Assert.Equal(3, again.Domains[0].Topics[0].Terms.Count);
        Assert.Equal(3, again.Questions.Count());
        Assert.Equal("Battery 1", again.Questions.First().Battery);
        Assert.Equal(pack.Questions.Select(q => q.Id), again.Questions.Select(q => q.Id));
        Assert.Equal(ResearchWriter.Write(pack), ResearchWriter.Write(again));
    }

    [Fact]
    public void Battery_and_writer_lines_leave_the_question_and_its_id_alone()
    {
        var with = Parsed().Questions.First();
        var without = ResearchParser.Parse(Sample.Replace("Battery: Battery 1\n", "").Replace("Battery: Battery 1\r\n", "")
            .Replace("Written by: qwen3:14b", "")).Questions.First();

        Assert.Equal("Which one purrs?", with.Text);
        Assert.Equal("Cats purr.", with.Explanation);
        Assert.Equal(2, with.Options.Count);
        Assert.Equal(without.Id, with.Id);
    }

    [Fact]
    public void Batteries_are_distinct_and_ten_comes_after_nine()
    {
        Assert.Equal(["Battery 1", "Battery 9", "Battery 10"], Parsed().Batteries);
    }

    [Fact]
    public void The_model_name_survives_a_round_trip()
    {
        var again = RoundTrip(Parsed());

        Assert.Equal(["qwen3:14b", "", ""], again.Questions.Select(q => q.WrittenBy));
    }

    [Fact]
    public void A_file_without_batteries_has_none()
    {
        var pack = ResearchParser.Parse("## A\n### T\n#### Q: One?\n- [x] Yes\n- [ ] No\n");

        Assert.Empty(pack.Batteries);
        Assert.Equal("", Assert.Single(pack.Questions).Battery);
        Assert.DoesNotContain("Battery:", ResearchWriter.Write(pack));
        Assert.DoesNotContain("Written by:", ResearchWriter.Write(pack));
    }

    [Fact]
    public void A_battery_line_before_the_options_is_part_of_the_question()
    {
        var pack = ResearchParser.Parse("## A\n### T\n#### Q: What does this mean?\nBattery: low\n- [x] Charge\n- [ ] Wait\n");

        var question = Assert.Single(pack.Questions);
        Assert.Equal("What does this mean? Battery: low", question.Text);
        Assert.Empty(pack.Batteries);
    }

    [Fact]
    public void The_shipped_research_round_trips_with_the_same_ids()
    {
        var pack = ResearchParser.Parse(RealResearch());

        var again = RoundTrip(pack);

        Assert.Empty(again.Warnings);
        Assert.NotEmpty(again.Questions);
        Assert.Equal(Contents(pack), Contents(again));
        Assert.Equal(
            QuestionBank.Build(pack, new Random(1)).Select(q => q.Id),
            QuestionBank.Build(again, new Random(1)).Select(q => q.Id));
    }

    // The expected ids in the two tests below come from the parser as it was before batteries (commit aac892c).
    // Saved progress is stored under them.

    [Fact]
    public void Question_ids_are_the_same_as_the_earlier_reader_gave()
    {
        var pack = ResearchParser.Parse(
            """
            # Pinned sample

            ## Area (100%)
            ### Topic

            - **Cat**: A small pet that purrs

            - **Dog**: A pet that barks
            - **Cow**: A farm animal that gives milk

            #### Q: Which of these
            are   warm colours?

            - [x] Red
            - [x] Orange
              - It is warm.
            - [ ] Blue
            > Warm ones.

            #### Q: Which one purrs?
            - [x] Cat
            - [ ] Dog
            """);

        Assert.Equal(
            ["44781967D25FEB23", "2D425B021493A314", "2D4DFD2ACD14AF9E", "B259E2218C3A98F6", "635388E032306851"],
            QuestionBank.Build(pack, new Random(1)).Select(q => q.Id));
    }

    [Fact]
    public void Shipped_questions_keep_the_ids_the_earlier_reader_gave()
    {
        var bank = QuestionBank.Build(ResearchParser.Parse(RealResearch()), new Random(1));
        var ids = bank.Select(q => q.Id).ToHashSet();

        Assert.Contains("0D49FCBF75856CEA", ids);
        Assert.Contains("68C1A24B255BC9E9", ids);
        Assert.Contains("9624D59220116524", ids);
        Assert.Contains("D73A04332B2FFACE", ids);
        Assert.Contains("15CDC34448D2E524", ids);
    }

    [Theory]
    [InlineData("# x")]
    [InlineData("## x")]
    [InlineData("### x")]
    [InlineData("#### Q: x")]
    [InlineData(@"\# x")]
    [InlineData(@"\\## x")]
    [InlineData("#hashtag")]
    public void Notes_that_look_like_headings_come_back_unchanged(string line)
    {
        var pack = Parsed();
        var topic = pack.Domains[0].Topics[0];
        topic.Notes.Clear().Append("Before.\n").Append(line).Append("\nAfter.\n");
        pack.Intro = $"Before.\n{line}\nAfter.";

        var again = RoundTrip(pack);

        Assert.Equal($"Before.\n{line}\nAfter.\n", again.Domains[0].Topics[0].Notes.ToString().ReplaceLineEndings("\n"));
        Assert.Equal($"Before.\n{line}\nAfter.", again.Intro);
        Assert.Equal("Sample exam", again.Title);
        Assert.Equal(pack.Domains.Select(d => d.Name), again.Domains.Select(d => d.Name));
        Assert.Equal(pack.Questions.Select(q => q.Id), again.Questions.Select(q => q.Id));
        Assert.Empty(again.Warnings);
    }

    [Fact]
    public void Blank_lines_inside_notes_are_kept_and_those_around_them_are_not()
    {
        var pack = ResearchParser.Parse("# T\n\n## A\n### One\n\n\nFirst.\n\n\nSecond.\n   \n\n### Two\n\nThird.\n\n");

        var topics = RoundTrip(pack).Topics.ToList();

        Assert.Equal("First.\n\n\nSecond.\n", topics[0].Notes.ToString().ReplaceLineEndings("\n"));
        Assert.Equal("Third.\n", topics[1].Notes.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_topic_with_only_blank_lines_is_empty()
    {
        var pack = ResearchParser.Parse("## A\n### Empty\n\n   \n\t\n\n### Full\nA note.\n## B\n### Nothing\n\n\n");

        Assert.Equal("Full", Assert.Single(pack.Topics).Name);
        Assert.Equal("A", Assert.Single(pack.Domains).Name);
    }

    [Fact]
    public void The_introduction_is_kept()
    {
        var again = RoundTrip(Parsed());

        Assert.Equal("Made from two sources.\n\nSource: https://example.org/guide", again.Intro);
    }

    [Fact]
    public void Areas_with_the_same_name_become_one_and_the_first_weight_counts()
    {
        var pack = ResearchParser.Parse(
            """
            ## Same (30%)
            ### One
            - **Cat**: A small pet that purrs
            - **Dog**: A pet that barks
            - **Cow**: A farm animal that gives milk
            ## Other (10%)
            ### Two
            A note.
            #### Q: Two?
            - [x] Yes
            - [ ] No
            ## Same (70%)
            ### Three
            A note.
            #### Q: Three?
            - [x] Yes
            - [ ] No
            """);

        Assert.Equal(["Same", "Other"], pack.Domains.Select(d => d.Name));
        Assert.Equal([30, 10], pack.Domains.Select(d => d.Weight));
        Assert.Equal(["One", "Three"], pack.Domains[0].Topics.Select(t => t.Name));

        var bank = QuestionBank.Build(pack, new Random(1));
        var picked = Selection.Pick(pack, bank, 4, new PackProgress(), new Random(2));
        Assert.Equal(4, Session.Create(picked, new Random(3)).Questions.Count);
        Assert.NotEmpty(Selection.PickTopics(pack, 4, new PackProgress(), new Random(4)));
    }

    [Theory]
    [InlineData("sv-SE")]
    [InlineData("de-DE")]
    public void Weights_are_written_with_a_point_under_a_comma_culture(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            Assert.Equal(",", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);

            var file = ResearchWriter.Write(Parsed());

            Assert.Contains("## Second (27.5%)", file);
            Assert.DoesNotContain("27,5", file);
            Assert.Equal([72.5, 27.5], ResearchParser.Parse(file).Domains.Select(d => d.Weight));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Silly_options_and_term_questions_are_not_written()
    {
        var pack = Parsed();
        var topic = pack.Domains[0].Topics[0];
        var terms = QuestionBank.Build(pack, new Random(1)).Where(q => q.Source == QuestionSource.Term).ToList();
        var asked = Session.Create(topic.Questions, new Random(2)).Questions;
        var silly = asked.SelectMany(q => q.Options).Where(o => o.Silly).Select(o => o.Text).ToList();
        topic.Questions.Clear();
        topic.Questions.AddRange(asked.Concat(terms));

        var file = ResearchWriter.Write(pack);

        Assert.Equal(2, silly.Count);
        Assert.Equal(3, terms.Count);
        Assert.All(silly, text => Assert.DoesNotContain(text, file));
        Assert.DoesNotContain("Which term matches", file);
        var again = ResearchParser.Parse(file);
        Assert.Equal(3, again.Questions.Count());
        Assert.Equal(3, QuestionBank.Build(again, new Random(1)).Count(q => q.Source == QuestionSource.Term));
    }

    [Theory]
    [InlineData("> quoted")]
    [InlineData(">= 10 is enough")]
    [InlineData("Battery: not a battery")]
    [InlineData("# not a heading")]
    [InlineData("- [x] not an option")]
    public void An_explanation_that_looks_like_markup_survives(string explanation)
    {
        var pack = Parsed();
        var questions = pack.Domains[0].Topics[0].Questions;
        questions[0] = questions[0] with { Explanation = explanation };

        var again = RoundTrip(pack).Questions.First();

        Assert.Equal(explanation, again.Explanation);
        Assert.Equal(2, again.Options.Count);
        Assert.Equal("Battery 1", again.Battery);
    }

    [Fact]
    public void Line_breaks_in_generated_texts_are_collapsed_to_one_line()
    {
        var pack = Parsed();
        pack.Domains[0].Topics[0].Questions.Add(new Question
        {
            Domain = "First",
            Topic = "Animals",
            Text = "Which one\r\n## gives   milk?",
            Options = [new Option("A\ncow", true), new Option("A cat", false, "Cats\r\n\r\ndo not.")],
            Explanation = "Cows\ngive milk.",
            Source = QuestionSource.Generated,
            Battery = "Battery\n2",
            WrittenBy = "model",
        });

        var again = RoundTrip(pack);
        var question = Assert.Single(again.Questions, q => q.WrittenBy == "model");

        Assert.Empty(again.Warnings);
        Assert.Equal(2, again.Domains.Count);
        Assert.Equal("Which one ## gives milk?", question.Text);
        Assert.Equal("A cow", question.Options[0].Text);
        Assert.Equal("Cats do not.", question.Options[1].Why);
        Assert.Equal("Cows give milk.", question.Explanation);
        Assert.Equal("Battery 2", question.Battery);
    }

    [Fact]
    public void A_very_large_pack_round_trips()
    {
        var domain = new Domain { Name = "Big", Weight = 100 };
        var topic = new Topic { Name = "Many" };
        topic.Notes.Append(new string('a', 100_000)).Append('\n');
        topic.Questions.AddRange(Enumerable.Range(1, 5000).Select(i => new Question
        {
            Domain = "Big",
            Topic = "Many",
            Text = $"Question {i}?",
            Options = [new Option("Yes", true), new Option("No", false)],
            Battery = $"Battery {(i - 1) / 100 + 1}",
        }));
        domain.Topics.Add(topic);
        var pack = new Pack { Title = "Large" };
        pack.Domains.Add(domain);

        var again = RoundTrip(pack);

        Assert.Empty(again.Warnings);
        Assert.Equal(topic.Questions.Select(q => q.Id), again.Questions.Select(q => q.Id));
        Assert.Equal(Enumerable.Range(1, 50).Select(i => $"Battery {i}"), again.Batteries);
    }

    [Fact]
    public void Text_can_be_imported_with_a_fallback_title()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var imported = Path.Combine(root, "imported");
            var library = new PackLibrary(Path.Combine(root, "shipped"), imported);
            const string text = "## A\n### T\nA note.\n";

            var pack = library.Import(text, "From the tablet");

            Assert.Equal("From the tablet", pack.Title);
            Assert.Equal(text, File.ReadAllText(Path.Combine(imported, "From the tablet.md")));
            Assert.Equal("From the tablet", Assert.Single(library.Load()).Title);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n\t\n")]
    [InlineData("just text")]
    [InlineData("# Only a title\n\nAn introduction.\n")]
    [InlineData("# Headings\n## Area (50%)\n### Topic\n\n\n")]
    [InlineData("\0\u0001\u0002PK\u0003\u0004 not a text file")]
    public void Text_with_no_research_is_rejected_and_nothing_is_saved(string text)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var imported = Path.Combine(root, "imported");
            var library = new PackLibrary(Path.Combine(root, "shipped"), imported);

            var error = Assert.Throws<InvalidDataException>(() => library.Import(text, "Title"));

            Assert.Contains("No research found", error.Message);
            Assert.False(Directory.Exists(imported));
        }
        finally { Directory.Delete(root, true); }
    }
}
