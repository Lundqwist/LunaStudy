using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>What is thrown away of what the writing model gives, before anything is shown.</summary>
public class WriterTests
{
    private const string Notes = "Azure role based access control grants each person the permissions needed.";

    /// <summary>Gives one draft and approves it.</summary>
    private sealed class OneDraft(string question, string correct, string[] wrong) : ILanguageModel
    {
        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            if (prompt.StartsWith("Write "))
                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    questions = new[]
                    {
                        new
                        {
                            question, correct, explanation = "Because.",
                            wrong = wrong.Select(text => new { text, why = "no" }),
                        },
                    },
                }));
            var line = prompt.Split('\n').Select(l => l.Trim()).First(l => l.EndsWith(") " + correct));
            return Task.FromResult(JsonSerializer.Serialize(
                new { quote = Notes, reason = "r", answer = int.Parse(line[..line.IndexOf(')')]) }));
        }
    }

    private static async Task<bool> Kept(string question, string correct, params string[] wrong)
    {
        var domain = new Domain { Name = "Only" };
        var topic = new Topic { Name = "Access" };
        var kept = await new QuestionGenerator(new OneDraft(question, correct, wrong))
            .WriteCheckedAsync(domain, topic, Notes, 1, "", [], new Random(1));
        return kept.Count == 1;
    }

    [Theory]
    [InlineData("All of the above")]
    [InlineData("all of the above.")]
    [InlineData("None of the above")]
    [InlineData("Any of the above")]
    [InlineData("Both of the above")]
    [InlineData("Neither of the above")]
    [InlineData("All the above")]
    [InlineData("All of these")]
    [InlineData("None of them")]
    [InlineData("All of the options")]
    [InlineData("None of the other answers")]
    [InlineData("All of these are correct")]
    [InlineData("Both A and B")]
    [InlineData("Neither A nor B")]
    [InlineData("A and C")]
    [InlineData("All options are correct")]
    [InlineData("All answers are correct")]
    [InlineData("All are correct")]
    [InlineData("Each of the above")]
    public async Task An_English_option_about_the_other_options_is_dropped(string option)
    {
        Assert.False(await Kept("Which fits?", "A budget", "A lock", "A tag", option));
        Assert.False(await Kept("Which fits?", option, "A lock", "A tag", "A budget"));
    }

    [Theory]
    [InlineData("Alla ovanstående")]
    [InlineData("Alla ovan")]
    [InlineData("Allt ovanstående")]
    [InlineData("Inget av ovanstående")]
    [InlineData("Ingen av de ovanstående")]
    [InlineData("Samtliga ovan")]
    [InlineData("Båda ovanstående")]
    [InlineData("Alla dessa")]
    [InlineData("Alla alternativen är rätt")]
    [InlineData("Ingen av alternativen")]
    [InlineData("Både A och B")]
    [InlineData("Varken A eller B")]
    [InlineData("A och B")]
    [InlineData("Alla svar är rätt")]
    [InlineData("Alla är rätt")]
    public async Task A_Swedish_option_about_the_other_options_is_dropped(string option) =>
        Assert.False(await Kept("Vilket passar?", "En budget", "Ett lås", "En tagg", option));

    [Theory]
    [InlineData("Both regions")]
    [InlineData("All regions")]
    [InlineData("None")]
    [InlineData("Both")]
    [InlineData("All of the resources are deleted")]
    [InlineData("All of these regions")]
    [InlineData("None of them is billed until it runs")]
    [InlineData("Both the primary and the secondary region")]
    [InlineData("A and AAAA records")]
    [InlineData("Any device with a browser")]
    [InlineData("Alla regioner")]
    [InlineData("Ingen")]
    [InlineData("Båda regionerna")]
    [InlineData("Alla resurser i gruppen tas bort")]
    public async Task A_real_answer_that_looks_like_one_is_kept(string option)
    {
        Assert.True(await Kept("Which fits?", "A budget", "A lock", "A tag", option));
        Assert.True(await Kept("Which fits?", option, "A lock", "A tag", "A budget"));
    }

    [Theory]
    [InlineData("What is Azure Virtual Desktop used for?", "Azure Virtual Desktop")]
    [InlineData("Which gives access, Azure RBAC or Azure Policy?", "Azure RBAC")]
    [InlineData("Is data kept by locally redundant storage in one datacenter?", "Locally redundant storage")]
    [InlineData("Which is meant by infrastructure as code?", "Infrastructure as code")]
    [InlineData("What does single sign-on give a user?", "Single sign-on")]
    [InlineData("What are Azure Virtual Machine Scale Sets for?", "Azure Virtual Machines")]
    public async Task A_name_of_up_to_three_words_may_be_in_the_question(string question, string correct) =>
        Assert.True(await Kept(question, correct, "One thing", "Another thing", "A third thing"));

    [Theory]
    [InlineData("Which service stores messages for later?", "It is the service that stores messages for later")]
    [InlineData("Which model means paying only for the resources you actually use?",
        "Paying only for the resources actually used, which you use")]
    [InlineData("What delivers Windows desktops and applications to users on any device?",
        "A service that delivers Windows desktops and applications to users")]
    [InlineData("Vilken tjänst sparar meddelanden som väntar på att läsas senare?",
        "Tjänsten som sparar meddelanden som väntar")]
    public async Task A_question_that_says_the_answer_is_dropped(string question, string correct) =>
        Assert.False(await Kept(question, correct, "One thing", "Another thing", "A third thing"));

    [Theory]
    [InlineData("Which? ", "Right")]
    public async Task A_draft_with_two_options_of_the_same_text_is_dropped(string question, string correct) =>
        Assert.False(await Kept(question, correct, "right", "Another", "A third"));

    [Fact]
    public async Task A_draft_with_fewer_than_three_wrong_answers_is_dropped()
    {
        Assert.False(await Kept("Which?", "Right", "One", "Two"));
        Assert.False(await Kept("Which?", "Right", "One", "Two", "   "));
        Assert.False(await Kept("", "Right", "One", "Two", "Three"));
        Assert.False(await Kept("Which?", "  ", "One", "Two", "Three"));
    }
}
