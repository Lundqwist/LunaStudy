using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class AnswerCheckTests
{
    private const string Sentence = "Locally redundant storage keeps three copies in a single datacenter.";

    private const string Notes =
        """
        ## Storage
        - **LRS**: Locally redundant storage keeps three copies in a
          single datacenter.
        1. Zone-redundant storage spreads copies over *availability zones*.
        See the [redundancy overview](https://example.test/r) for `more` details.
        """;

    private static Question Sample() => new()
    {
        Domain = "Storage",
        Topic = "Redundancy",
        Text = "Which option keeps every copy in one datacenter?",
        Options =
        [
            new("Alpha storage", true),
            new("Bravo storage", false, "WHY-BRAVO"),
            new("Charlie storage", false, "WHY-CHARLIE"),
            new("Delta storage", false, "WHY-DELTA"),
        ],
        Explanation = "EXPLANATION-TEXT",
    };

    /// <summary>The number the option has in this prompt.</summary>
    private static int Number(string prompt, string option)
    {
        var line = prompt.Split('\n').Select(l => l.Trim()).Single(l => l.EndsWith(") " + option));
        return int.Parse(line[..line.IndexOf(')')]);
    }

    private static string Reply(string? quote, int? answer) =>
        JsonSerializer.Serialize(new { quote, reason = "Because.", answer });

    private static string Right(string prompt, string quote = Sentence) => Reply(quote, Number(prompt, "Alpha storage"));

    private sealed class Fake(Func<int, string, string> answer) : ILanguageModel
    {
        public List<(string System, string Prompt, string Schema, double Temperature)> Calls { get; } = [];

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Calls.Add((system, prompt, JsonSerializer.Serialize(schema), temperature));
            return Task.FromResult(answer(Calls.Count, prompt));
        }
    }

    private static Task<CheckResult> Check(Fake model, Question? question = null, int seed = 1) =>
        AnswerCheck.CheckAsync(question ?? Sample(), Notes, model, new Random(seed));

    [Fact]
    public async Task Right_twice_is_kept()
    {
        var model = new Fake((_, p) => Right(p));

        Assert.Equal(CheckResult.Kept, await Check(model));
        Assert.Equal(2, model.Calls.Count);
        Assert.All(model.Calls, c => Assert.Equal(0, c.Temperature));
    }

    [Fact]
    public async Task Right_then_wrong_is_thrown_away()
    {
        var model = new Fake((call, p) => call == 1 ? Right(p) : Reply(Sentence, Number(p, "Bravo storage")));

        Assert.Equal(CheckResult.SecondRoundDiffered, await Check(model));
        Assert.Equal(2, model.Calls.Count);
    }

    [Fact]
    public async Task A_wrong_first_answer_skips_the_second_round()
    {
        var model = new Fake((_, p) => Reply(Sentence, Number(p, "Bravo storage")));

        Assert.Equal(CheckResult.WrongAnswer, await Check(model));
        Assert.Single(model.Calls);
    }

    [Theory]
    [InlineData("Locally redundant storage keeps copies in three datacenters.")]
    [InlineData("This sentence was made up by the model entirely.")]
    public async Task A_made_up_quote_is_thrown_away(string quote)
    {
        Assert.Equal(CheckResult.QuoteNotFound, await Check(new Fake((_, p) => Right(p, quote))));
    }

    [Theory]
    [InlineData("three copies")]
    [InlineData("single datacen")]
    [InlineData("\"single datacen.\"")]
    [InlineData("**  single    datacen  **")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_quote_under_15_characters_does_not_count(string? quote)
    {
        var model = new Fake((_, p) => Reply(quote, Number(p, "Alpha storage")));

        Assert.Equal(CheckResult.NoQuote, await Check(model));
    }

    [Fact]
    public async Task A_quote_of_15_characters_counts()
    {
        Assert.Equal(CheckResult.Kept, await Check(new Fake((_, p) => Right(p, "single datacent"))));
    }

    [Theory]
    [InlineData("LOCALLY REDUNDANT STORAGE KEEPS THREE COPIES IN A SINGLE DATACENTER")]
    [InlineData("  Locally   redundant storage keeps three\r\ncopies in a single datacenter.  ")]
    [InlineData("- **LRS**: Locally redundant storage keeps three copies in a single datacenter.")]
    [InlineData("Zone-redundant storage spreads copies over availability zones")]
    [InlineData("“Zone-redundant storage spreads copies over availability zones.”")]
    [InlineData("See the redundancy overview for more details.")]
    public async Task A_quote_is_compared_without_case_spaces_list_marks_and_Markdown(string quote)
    {
        Assert.Equal(CheckResult.Kept, await Check(new Fake((_, p) => Right(p, quote))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    [InlineData(null)]
    public async Task No_usable_answer_number_is_thrown_away(int? answer)
    {
        Assert.Equal(CheckResult.WrongAnswer, await Check(new Fake((_, _) => Reply(Sentence, answer))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("I think it is number 1.")]
    [InlineData("{\"quote\":\"Locally redundant")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("{}")]
    [InlineData("""{"quote":"Locally redundant storage keeps three copies","reason":"r","answer":"one"}""")]
    [InlineData("""{"quote":5,"reason":"r","answer":1}""")]
    public async Task A_broken_reply_is_thrown_away_without_failing(string reply)
    {
        Assert.NotEqual(CheckResult.Kept, await Check(new Fake((_, _) => reply)));
    }

    [Fact]
    public async Task A_question_with_two_right_options_cannot_pass_and_is_not_asked_about()
    {
        var question = Sample();
        question = question with { Options = [.. question.Options.Select((o, i) => o with { Correct = i < 2 })] };
        var model = new Fake((_, p) => Right(p));

        Assert.NotEqual(CheckResult.Kept, await Check(model, question));
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task The_marked_option_changes_place_between_the_rounds()
    {
        var places = new HashSet<int>();
        for (var seed = 0; seed < 200; seed++)
        {
            var model = new Fake((_, p) => Right(p));

            Assert.Equal(CheckResult.Kept, await Check(model, seed: seed));

            var (first, second) = (Number(model.Calls[0].Prompt, "Alpha storage"), Number(model.Calls[1].Prompt, "Alpha storage"));
            Assert.NotEqual(first, second);
            places.Add(first);
        }
        Assert.Equal([1, 2, 3, 4], places.Order());
    }

    [Fact]
    public async Task The_checker_sees_neither_the_key_nor_the_explanation_nor_the_reasons()
    {
        var question = Sample();
        var flipped = question with { Options = [.. question.Options.Select(o => o with { Correct = o.Text == "Delta storage" })] };
        var model = new Fake((_, p) => Right(p));
        var other = new Fake((_, p) => Reply(Sentence, Number(p, "Delta storage")));

        await Check(model, question);
        await Check(other, flipped);

        foreach (var (system, prompt, _, _) in model.Calls.Concat(other.Calls))
        {
            var all = system + prompt;
            Assert.DoesNotContain("EXPLANATION-TEXT", all);
            Assert.DoesNotContain("WHY-", all);
            Assert.Contains(question.Text, prompt);
            Assert.Contains("redundancy overview", prompt);
        }
        // Whichever option is marked, the first round reads the same.
        Assert.Equal(model.Calls[0].Prompt, other.Calls[0].Prompt);
    }

    [Fact]
    public async Task The_reply_is_asked_for_as_quote_reason_answer_in_that_order()
    {
        var model = new Fake((_, p) => Right(p));

        await Check(model);

        var schema = JsonDocument.Parse(model.Calls[0].Schema).RootElement;
        Assert.Equal(["quote", "reason", "answer"], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["quote", "reason", "answer"], schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task Cancelling_is_passed_on()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AnswerCheck.CheckAsync(Sample(), Notes, new Fake((_, p) => Right(p)), new Random(1), new CancellationToken(true)));
    }
}
