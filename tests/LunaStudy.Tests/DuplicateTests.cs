using LunaStudy.Core;

namespace LunaStudy.Tests;

public class DuplicateTests
{
    private static Question Q(string text, params string[] right) => new()
    {
        Domain = "Area",
        Topic = "Topic",
        Text = text,
        Options = [.. (right.Length > 0 ? right : ["Answer"]).Select(a => new Option(a, true)), new("Wrong", false)],
    };

    private static Question Pictured(string text, params string[] hashes) =>
        Q(text) with { Images = [.. hashes.Select(h => new PackImage(h + ".png", "Picture", h))] };

    private static bool Same(Question a, Question b)
    {
        var result = Duplicates.IsDuplicate(a, [b]);
        Assert.Equal(result, Duplicates.IsDuplicate(b, [a]));
        return result;
    }

    // Not digits, since a word with a number in it is a rule of its own.
    private static string Letters(int n) => $"{(char)('a' + n / 26)}{(char)('a' + n % 26)}";

    /// <summary>Two questions of which <paramref name="shared"/> words are in both, out of
    /// <paramref name="all"/> different words.</summary>
    private static (string, string) Sharing(int shared, int all)
    {
        var both = Enumerable.Range(0, shared).Select(n => "both" + Letters(n)).ToList();
        var half = (all - shared) / 2;
        var first = Enumerable.Range(0, half).Select(n => "first" + Letters(n));
        var second = Enumerable.Range(0, all - shared - half).Select(n => "second" + Letters(n));
        return (string.Join(' ', both.Concat(first)), string.Join(' ', both.Concat(second)));
    }

    [Theory]
    [InlineData("What is a VNet?", "what is a vnet")]
    [InlineData("What is a VNet?", "  WHAT   is, a \"VNet\"!  ")]
    [InlineData("What is a VNet?", "What\tis\na\u00A0VNet?")]
    [InlineData("Is it \u201Cserverless\u201D \u2013 yes?", "is it serverless yes")]
    public void Case_punctuation_and_spaces_do_not_count(string first, string second) =>
        Assert.True(Same(Q(first, "One"), Q(second, "Two")));

    [Theory]
    [InlineData(3, 5)]
    [InlineData(6, 10)]
    [InlineData(9, 15)]
    [InlineData(60, 100)]
    [InlineData(5, 8)]
    [InlineData(2, 3)]
    public void The_same_answer_and_at_least_60_percent_shared_words_is_a_duplicate(int shared, int all)
    {
        var (first, second) = Sharing(shared, all);

        Assert.True(Same(Q(first), Q(second)));
        Assert.False(Same(Q(first, "One"), Q(second, "Two")));
    }

    [Theory]
    [InlineData(4, 7)]
    [InlineData(7, 12)]
    [InlineData(59, 100)]
    [InlineData(0, 6)]
    public void Under_60_percent_shared_words_is_not_a_duplicate(int shared, int all)
    {
        var (first, second) = Sharing(shared, all);

        Assert.False(Same(Q(first), Q(second)));
    }

    [Theory]
    [InlineData("What is Azure Policy?", "What is Azure Advisor?")]
    [InlineData("Which port does HTTP use?", "Does HTTP use which port?")]
    public void Different_answers_keep_differently_worded_questions_apart(string first, string second) =>
        Assert.False(Same(Q(first, "One"), Q(second, "Two")));

    [Theory]
    [InlineData("How many copies of your data does LRS keep?", "How many copies of your data does ZRS keep?", "3")]
    [InlineData("What is the SLA for two VMs in one availability set?", "What is the SLA for one VM in an availability set?", "99.95%")]
    [InlineData("Which port does HTTPS use by default?", "Which port does HTTPS not use by default?", "443")]
    [InlineData("Which port isn't open by default?", "Which port is open by default?", "443")]
    [InlineData("Is A larger than B?", "Is B larger than A?", "Yes")]
    [InlineData("Can a resource group hold other resource groups?", "Can a management group hold other management groups?", "No")]
    public void The_same_answer_does_not_join_questions_about_different_things(string first, string second, string answer) =>
        Assert.False(Same(Q(first, answer), Q(second, answer)));

    [Fact]
    public void A_name_on_one_side_only_is_still_a_duplicate() =>
        Assert.True(Same(Q("In Azure, what does a region pair protect against?"), Q("What does a region pair protect against?")));

    [Theory]
    [InlineData("What is C#?", "What is C?")]
    [InlineData("What is C++?", "What is C?")]
    [InlineData("What is F#?", "What is F?")]
    [InlineData("What is 50% of the total?", "What is 50 of the total?")]
    [InlineData("What does the && operator do?", "What does the ! operator do?")]
    [InlineData("What does the ?? operator do?", "What does the & operator do?")]
    [InlineData("What is the absolute value of -5?", "What is the absolute value of 5?")]
    [InlineData("What does @ mean in PowerShell?", "What does * mean in PowerShell?")]
    public void Signs_that_carry_the_meaning_keep_questions_apart(string first, string second) =>
        Assert.False(Same(Q(first, "One"), Q(second, "Two")));

    [Theory]
    [InlineData("!", "?")]
    [InlineData("#", "%")]
    public void Answers_that_are_only_punctuation_stay_different(string first, string second) =>
        Assert.False(Same(Q("Which sign negates in C#?", first), Q("In C#, which sign negates a value?", second)));

    [Fact]
    public void Texts_that_are_only_punctuation_are_compared_as_written()
    {
        Assert.False(Same(Q("?"), Q("!")));
        Assert.False(Same(Q("...", "One"), Q("???", "Two")));
        Assert.True(Same(Q(" ?! "), Q("?!")));
        Assert.False(Same(Q("?"), Q("What is a VNet?")));
    }

    [Theory]
    [InlineData("Vad \u00E4r ett moln?", "VAD \u00C4R ETT MOLN")]
    // One character, and a letter followed by a ring or dots.
    [InlineData("Hur m\u00E5nga \u00E5r?", "Hur ma\u030Anga a\u030Ar?")]
    [InlineData("\u00C5R \u00C4R \u00D6?", "a\u030Ar a\u0308r o\u0308")]
    public void Swedish_text_is_compared(string first, string second) =>
        Assert.True(Same(Q(first, "One"), Q(second, "Two")));

    [Fact]
    public void Swedish_answers_are_the_same_as_one_or_two_characters()
    {
        Assert.True(Same(Q("Vilken tj\u00E4nst lagrar filer i molnet?", "L\u00E5ngtidslagring"),
            Q("Vilken tj\u00E4nst lagrar stora filer i molnet?", "la\u030Angtidslagring.")));
        Assert.False(Same(Q("Vad \u00E4r en \u00F6?", "One"), Q("Vad \u00E4r en o?", "Two")));
    }

    [Fact]
    public void Several_right_answers_may_come_in_another_order()
    {
        var first = Q("Pick two warm colours", "Red", "Orange");

        Assert.True(Same(first, Q("Pick two of the warm colours", "orange.", "RED")));
        Assert.False(Same(first, Q("Pick two of the warm colours", "Red", "Yellow")));
        Assert.False(Same(first, Q("Pick two of the warm colours", "Red")));
    }

    [Fact]
    public void Images_tell_questions_apart()
    {
        var one = Pictured("What does the picture show?", "A");

        Assert.False(Same(one, Pictured("What does the picture show?", "B")));
        Assert.False(Same(one, Q("What does the picture show?")));
        Assert.False(Same(one, Pictured("What does the picture show?", "A", "B")));
        Assert.True(Same(one, Pictured("what does the picture show", "A")));
        Assert.True(Same(Pictured("Compare them", "A", "B"), Pictured("Compare them", "B", "A")));
    }

    [Fact]
    public void Looks_through_the_whole_list()
    {
        var question = Q("What is a VNet?");

        Assert.False(Duplicates.IsDuplicate(question, []));
        Assert.False(Duplicates.IsDuplicate(question, [Q("Which port does HTTP use?", "80")]));
        Assert.True(Duplicates.IsDuplicate(question, [Q("Which port does HTTP use?", "80"), Q("what is a vnet")]));
    }
}
