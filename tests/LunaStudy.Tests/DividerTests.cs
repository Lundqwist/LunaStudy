using LunaStudy.Core;

namespace LunaStudy.Tests;

public class DividerTests
{
    /// <summary>Topics of very different sizes, mixed in the input, two of them with the same name in two areas.</summary>
    private static List<Question> Questions(int count) => Enumerable.Range(0, count).Select(n =>
    {
        var (domain, topic) = (n % 11) switch
        {
            0 or 1 or 2 or 3 or 4 => ("First", "Large"),
            5 or 6 or 7 => ("First", "Shared name"),
            8 or 9 => ("Second", "Shared name"),
            _ => ("Second", n % 7 == 0 ? $"Rare {n}" : "Small"),
        };
        return new Question
        {
            Domain = domain,
            Topic = topic,
            Text = $"Question {n}?",
            Options = [new($"Right {n}", true, "Because."), new($"Wrong {n}", false)],
            Explanation = $"Explanation {n}",
            Source = QuestionSource.Generated,
            WrittenBy = "model",
            Battery = n % 3 == 0 ? "Old" : "",
            Images = [new($"{n}.png", "Picture", $"HASH{n}")],
        };
    }).ToList();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(119, 1)]
    [InlineData(120, 2)]
    [InlineData(179, 2)]
    [InlineData(180, 3)]
    [InlineData(300, 3)]
    [InlineData(399, 3)]
    [InlineData(400, 4)]
    [InlineData(499, 4)]
    [InlineData(500, 5)]
    [InlineData(800, 8)]
    [InlineData(1000, 8)]
    [InlineData(5000, 8)]
    public void Divides_into_even_batteries_without_changing_the_questions(int count, int batteries)
    {
        var questions = Questions(count);
        var before = questions.ToList();

        var result = BatteryDivider.Divide(questions, [], new Random(1));

        Assert.Equal(before, questions);
        Assert.Equal(count, result.Count);
        // Every question once, in the input order, with nothing but the battery changed.
        Assert.All(result.Zip(before), p => Assert.Equal(p.Second with { Battery = p.First.Battery }, p.First));
        var names = Enumerable.Range(1, batteries).Select(n => $"Battery {n}").ToList();
        Assert.Equal(names, result.Select(q => q.Battery).Distinct().Order(StringComparer.Ordinal));
        if (count == 0) return;

        var sizes = names.Select(name => result.Count(q => q.Battery == name)).ToList();
        Assert.True(sizes.Max() - sizes.Min() <= 1, $"Sizes: {string.Join(", ", sizes)}");
        foreach (var topic in result.GroupBy(q => (q.Domain, q.Topic)))
        {
            var shares = names.Select(name => topic.Count(q => q.Battery == name)).ToList();
            Assert.True(shares.Max() - shares.Min() <= 1, $"{topic.Key}: {string.Join(", ", shares)}");
        }
    }

    [Theory]
    [InlineData(new[] { "Battery 2" }, 3)]
    [InlineData(new[] { "battery 4", "BATTERY 12", "Battery 3" }, 13)]
    [InlineData(new[] { "  bAtTeRy   7  " }, 8)]
    [InlineData(new[] { "Battery 9", "Battery 10" }, 11)]
    [InlineData(new[] { "Battery 007" }, 8)]
    [InlineData(new[] { "", "Extra", "Battery", "Battery 7b", "My Battery 9", "Battery -5", "Battery 2.5", "Batteri 4" }, 1)]
    [InlineData(new[] { "Battery 99999999999999999999" }, 1)]
    public void Numbers_after_the_highest_existing_battery(string[] existing, int first)
    {
        var result = BatteryDivider.Divide(Questions(180), existing, new Random(1));

        Assert.Equal(Enumerable.Range(first, 3).Select(n => $"Battery {n}").Order(StringComparer.Ordinal),
            result.Select(q => q.Battery).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_name_with_digits_of_another_script_does_not_stop_the_division()
    {
        // A battery name comes from the pack file, so it can be anything.
        var result = BatteryDivider.Divide(Questions(1), ["Battery \u0663"], new Random(1));

        Assert.StartsWith("Battery ", Assert.Single(result).Battery);
    }

    [Fact]
    public void The_same_seed_gives_the_same_batteries_and_another_seed_does_not()
    {
        var questions = Questions(400);
        List<string> Divided(int seed) =>
            BatteryDivider.Divide(questions, [], new Random(seed)).Select(q => q.Battery).ToList();

        Assert.Equal(Divided(7), Divided(7));
        Assert.NotEqual(Divided(7), Divided(8));
    }
}
