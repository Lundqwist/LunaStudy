using System.Text.Json;
using System.Text.RegularExpressions;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Which questions the pool takes from the model: the rules of
/// <c>QuestionGenerator.WriteForStatementsAsync</c>, tried through a job with a model that says what it is told.
/// Its checker always agrees, so a question that is left out was left out by a rule.</summary>
public sealed class PoolRuleTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-rules-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    /// <summary>The pass that writes plain questions, and the one that asks about things by name.</summary>
    private const int Plain = 1, Named = 3;

    private sealed record Draft(string Question, string Correct)
    {
        public string? Name { get; init; }
        public string[] Wrong { get; init; } = ["Alpha", "Bravo", "Charlie"];
        public string Explanation { get; init; } = "It is so.";
        public string Why { get; init; } = "It is something else.";
    }

    /// <summary>Gives statement number i of the pack the i:th draft, in the passes asked for.</summary>
    private sealed class Scripted(Draft?[] drafts, int[] passes) : ILanguageModel
    {
        private readonly HashSet<string> right = [];

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            var lines = prompt.ReplaceLineEndings("\n").Split('\n');
            if (!prompt.StartsWith("Write ")) return Task.FromResult(Approve(lines));

            var pass = lines[2].StartsWith("Ask for") ? 1 : lines[2].StartsWith("Write a short") ? 2 : 3;
            var statements = lines.SkipWhile(l => l != "Statements:")
                .Select(l => Regex.Match(l, @"^(\d+)\. .*?number (\d+) is")).Where(m => m.Success);
            var questions = new List<object>();
            foreach (var m in statements)
            {
                if (!passes.Contains(pass) || drafts[int.Parse(m.Groups[2].Value)] is not { } d) continue;
                right.Add(OneLine(d.Correct));
                questions.Add(new
                {
                    statement = int.Parse(m.Groups[1].Value),
                    name = d.Name,
                    question = d.Question,
                    correct = d.Correct,
                    explanation = d.Explanation,
                    wrong = d.Wrong.Select(t => new { text = t, why = d.Why }),
                });
            }
            return Task.FromResult(JsonSerializer.Serialize(new { questions }));
        }

        private string Approve(string[] lines)
        {
            var at = Array.FindIndex(lines, l => l.StartsWith("Question: "));
            var option = lines.Skip(at).Select(l => Regex.Match(l, @"^\s*(\d)\) (.*)$"))
                .First(m => m.Success && right.Contains(m.Groups[2].Value));
            return JsonSerializer.Serialize(new
            {
                quote = lines.Take(at).MaxBy(l => l.Length),
                reason = "r",
                answer = int.Parse(option.Groups[1].Value),
            });
        }

        private static string OneLine(string text) =>
            string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Item(int i) => $"- **Item** number {i} is kept in the `box` with number {i} in the cellar";

    /// <summary>Runs a whole job on a pack with one statement per draft, and returns the new questions.</summary>
    private async Task<List<Question>> Make(int[] passes, Draft?[] drafts, params Question[] existing)
    {
        var topic = new Topic { Name = "Boxes" };
        topic.Notes.Append(string.Join('\n', Enumerable.Range(0, drafts.Length).Select(Item)));
        topic.Questions.AddRange(existing);
        var domain = new Domain { Name = "Only" };
        domain.Topics.Add(topic);
        var pack = new Pack { Title = "Boxes" };
        pack.Domains.Add(domain);

        var job = new QuestionJobStore(Path.Combine(root, Guid.NewGuid().ToString("N"), "job.json"))
            .Start(pack, "test:1b");
        Assert.Equal(drafts.Length, job.Total);
        await job.RunAsync(new Scripted(drafts, passes), new Random(3));
        Assert.True(job.Finished);
        return job.Finish(new Random(1)).Questions.Where(q => q.WrittenBy == "test:1b").ToList();
    }

    private async Task<bool> Takes(int pass, Draft draft) => (await Make([pass], [draft])).Count == 1;

    private static Draft About(string name, string question, string correct = "Keeps things dry") =>
        new(question, correct) { Name = name };

    // ---- The name rules ----

    [Theory]
    [InlineData("Blob Storage", "What is Blob Storage used for?", true)]
    [InlineData("blob storage", "What is BLOB Storage used for?", true)]
    // Either name of a thing with an abbreviation.
    [InlineData("Single sign-on (SSO)", "What does SSO let a user do?", true)]
    [InlineData("Single sign-on (SSO)", "What does single sign-on let a user do?", true)]
    [InlineData(null, "What is Blob Storage used for?", false)]
    [InlineData("", "What is Blob Storage used for?", false)]
    [InlineData("   ", "What is Blob Storage used for?", false)]
    [InlineData("--- ()", "What is --- () used for?", false)]
    [InlineData("Blob Storage", "What is this service used for?", false)]
    // Several of it are still it.
    [InlineData("Blob", "What are Blobs used for?", true)]
    [InlineData("Management groups", "What is a management group used for?", true)]
    // A part of a longer word is not the name.
    [InlineData("Blob", "What are Blobfish used for?", false)]
    public async Task A_question_by_name_must_contain_the_name(string? name, string question, bool taken)
    {
        Assert.Equal(taken, await Takes(Named, new Draft(question, "Keeps things dry") { Name = name }));
    }

    [Theory]
    [InlineData(16, true)]
    [InlineData(17, false)]
    [InlineData(10_000, false)]
    public async Task A_question_by_name_has_at_most_16_words(int words, bool taken)
    {
        var question = "What is Vault " + string.Join(' ', Enumerable.Repeat("so", words - 3)) + "?";

        Assert.Equal(taken, await Takes(Named, About("Vault", question)));
    }

    [Theory]
    [InlineData("one two three four five", true)]
    [InlineData("one two three four five six", false)]
    public async Task A_name_has_at_most_five_words(string name, bool taken)
    {
        Assert.Equal(taken, await Takes(Named, About(name, $"What is {name} for?")));
    }

    [Theory]
    [InlineData("Keeps the Vault dry", "Alpha", false)]
    [InlineData("Keeps things dry", "A vault of its own", false)]
    [InlineData("Keeps things dry", "Several vaults", false)]
    [InlineData("Keeps things dry", "Vaulted ceilings", true)]
    public async Task No_option_of_a_question_by_name_contains_the_name(string correct, string wrong, bool taken)
    {
        var draft = About("Vault", "What is Vault used for?", correct) with { Wrong = [wrong, "Bravo", "Charlie"] };

        Assert.Equal(taken, await Takes(Named, draft));
    }

    [Fact]
    public async Task The_name_rules_are_only_for_the_pass_that_asks_by_name()
    {
        var long20 = string.Join(' ', Enumerable.Repeat("so", 20)) + "?";

        Assert.True(await Takes(Plain, new Draft(long20, "Keeps things dry")));
        Assert.False(await Takes(Named, new Draft(long20, "Keeps things dry")));
    }

    // ---- The same question again ----

    [Theory]
    [InlineData("Where is it kept?")]
    [InlineData("WHERE is it  kept")]
    [InlineData("Where, is it kept ?")]
    public async Task The_same_text_is_never_taken_twice_whatever_the_options(string again)
    {
        var made = await Make([1, 2, 3],
        [
            About("it", "Where is it kept?", "In the cellar"),
            About("it", again, "Under the roof") with { Wrong = ["Delta", "Echo", "Foxtrot"] },
        ]);

        Assert.Equal("In the cellar", Assert.Single(made).Options.Single(o => o.Correct).Text);
    }

    [Fact]
    public async Task A_question_the_pack_already_has_is_not_made_again_with_other_options()
    {
        var old = new Question
        {
            Domain = "Only",
            Topic = "Boxes",
            Text = "Where is it kept?",
            Options = [new("Upstairs", true), new("One", false), new("Two", false), new("Three", false)],
        };

        Assert.Empty(await Make([Plain], [new Draft("where is it kept", "In the cellar")], old));
    }

    [Theory]
    // The same or nearly the same answer.
    [InlineData("Vault", "Vault", "Stores secret keys safely", "Stores secret keys safely.", 1)]
    [InlineData("Vault", "Vault", "Stores secret keys safely", "Stores secret keys securely", 1)]
    // The name is in both answers and does not make them the same.
    [InlineData("Key Vault", "key vault", "In a vault are our passwords", "In a vault are our certificates", 2)]
    // Half of the words shared is not clearly different.
    [InlineData("Vault", "Vault", "Keeps passwords", "Keeps certificates", 1)]
    // A clearly different answer.
    [InlineData("Vault", "Vault", "Stores secret keys safely", "Costs nothing while idle", 2)]
    // A name inside the other is the same thing.
    [InlineData("Vault", "Key Vault", "Stores secret keys safely", "Stores secret keys safely", 1)]
    // Two things may have the same answer.
    [InlineData("Vault", "Locker", "Stores secret keys safely", "Stores secret keys safely", 2)]
    // Answers without a long word are the same only when they are equal.
    [InlineData("Vault", "Vault", "Yes, it is", "No, it is", 2)]
    public async Task The_same_name_comes_again_only_with_a_clearly_different_answer(
        string first, string second, string answer, string other, int taken)
    {
        var made = await Make([Named],
        [
            About(first, $"What is {first} used for?", answer),
            About(second, $"Which is true of {second}?", other),
        ]);

        Assert.Equal(taken, made.Count);
    }

    [Theory]
    [InlineData("In the cellar", "in the cellar.", 1)]
    [InlineData("In the cellar", "Down in the cellar", 2)]
    public async Task A_plain_question_is_not_taken_with_an_answer_the_topic_has_had(string answer, string other, int taken)
    {
        var made = await Make([Plain], [new Draft("Where is the lamp?", answer), new Draft("Where do the jars go?", other)]);

        Assert.Equal(taken, made.Count);
    }

    // ---- An answer that stands out ----

    private static string Letters(string start, int length) => start.PadRight(length, 'x');

    [Theory]
    // Seven words, against wrong answers of 50 characters at most: 70 is just allowed.
    [InlineData("a b c d e f ", 70, true)]
    [InlineData("a b c d e f ", 71, false)]
    // Six words may be as long as they like.
    [InlineData("a b c d e ", 500, true)]
    [InlineData("a b c d e f ", 100_000, false)]
    public async Task The_right_option_of_several_words_is_not_much_longer_than_the_others(
        string start, int length, bool taken)
    {
        foreach (var pass in new[] { Plain, Named })
        {
            var draft = About("Vault", "What is Vault used for?", Letters(start, length))
                with { Wrong = ["Alpha", Letters("Bravo ", 50), "Charlie"] };

            Assert.Equal(taken, await Takes(pass, draft));
        }
    }

    // ---- Which fact ----

    [Theory]
    [InlineData("Which fact about Vault is correct?", false)]
    [InlineData("WHAT FACT describes Vault?", false)]
    [InlineData("Vilket faktum stämmer om Vault?", false)]
    [InlineData("Vilka faktum gäller Vault?", false)]
    [InlineData("Which factor decides what Vault costs?", true)]
    [InlineData("Which factory makes Vault?", true)]
    public async Task A_question_about_which_fact_is_not_taken(string question, bool taken)
    {
        Assert.Equal(taken, await Takes(Plain, new Draft(question, "Keeps things dry")));
        Assert.Equal(taken, await Takes(Named, About("Vault", question)));
    }

    // ---- Words about the notes ----

    private const string FirstStatement = "Item number 0 is kept in the box with number 0 in the cellar";

    [Theory]
    [InlineData("The notes say that it is dry.")]
    [InlineData("This statement says that it is dry.")]
    [InlineData("As the second statement shows, it is dry.")]
    [InlineData("According to the text, it is dry.")]
    [InlineData("It matches the description.")]
    [InlineData("Det framgår av anteckningarna.")]
    public async Task An_explanation_that_speaks_of_the_notes_is_replaced_by_the_statement(string explanation)
    {
        var draft = new Draft("Where is it?", "In the cellar") { Explanation = explanation, Why = explanation };

        var q = Assert.Single(await Make([Plain], [draft]));

        Assert.Equal(FirstStatement, q.Explanation);
        Assert.All(q.Options, o => Assert.Equal("", o.Why));
    }

    [Theory]
    [InlineData("A billing statement lists what was used.")]
    [InlineData("The billing statement is sent every month.")]
    [InlineData("An if statement chooses between two paths.")]
    [InlineData("The if statement runs only when the test is true.")]
    [InlineData("Speech to text turns talk into writing.")]
    [InlineData("The description field holds a note to yourself.")]
    public async Task An_explanation_about_other_statements_and_texts_is_kept(string explanation)
    {
        var draft = new Draft("Where is it?", "In the cellar") { Explanation = explanation, Why = explanation };

        var q = Assert.Single(await Make([Plain], [draft]));

        Assert.Equal(explanation, q.Explanation);
        Assert.All(q.Options.Where(o => !o.Correct), o => Assert.Equal(explanation, o.Why));
    }

    // ---- A question that gives its answer away ----

    [Theory]
    // Says what the answer does.
    [InlineData("Which service stores messages for later?", "It is the service that stores messages for later", false)]
    // Under seven in ten of the answer's words.
    [InlineData("Which service stores messages?", "Holds messages until somebody wants them", true)]
    public async Task A_question_that_says_what_its_answer_does_is_not_taken(string question, string answer, bool taken)
    {
        var wrong = new[] { "Sends mail to many people", "Draws charts of the spending", "Hosts web pages for visitors" };

        Assert.Equal(taken, await Takes(Plain, new Draft(question, answer) { Wrong = wrong }));
        Assert.Equal(taken, await Takes(Named, new Draft(question, answer) { Wrong = wrong, Name = "service" }));
    }

    [Theory]
    // Only the right answer takes up the words of the question, in other forms of them.
    [InlineData("How does Queue help with storing incoming orders during busy periods?",
        "Stored orders wait out the busiest period safely", "Sends mail to many people", false)]
    // A wrong answer takes up as many, so the words tell nothing.
    [InlineData("How does Queue help with storing incoming orders during busy periods?",
        "Stored orders wait out the busiest period safely", "Storing of incoming orders is refused when busy", true)]
    // One word is enough in a short answer.
    [InlineData("How does Queue help with storing incoming orders during busy periods?",
        "Stored orders wait safely", "Sends mail to many people", false)]
    public async Task A_right_answer_that_alone_echoes_the_question_is_not_taken(
        string question, string answer, string wrong, bool taken)
    {
        var draft = new Draft(question, answer) { Wrong = [wrong, "Draws charts of spending", "Hosts web pages"] };

        Assert.Equal(taken, await Takes(Plain, draft));
        Assert.Equal(taken, await Takes(Named, draft with { Name = "Queue" }));
    }

    [Theory]
    [InlineData("Which tool has PowerShell modules?", "Remote PowerShell", "Remote desktop", false)]
    // In another form of the word.
    [InlineData("What lets people sign in without a password?", "Passwordless entry", "Single entry", false)]
    // A wrong answer has the word too, so it tells nothing.
    [InlineData("Which storage keeps messages?", "Queue storage", "Table storage", true)]
    // As has the name of the exam area, which is in everything.
    [InlineData("What does the only room need?", "Only lamps", "Candles", true)]
    // Nothing shared.
    [InlineData("What keeps passwords?", "A vault", "A lamp", true)]
    // Short words are in any sentence.
    [InlineData("Who can use the key?", "The one who can", "Nobody", true)]
    public async Task A_short_answer_may_not_be_the_only_one_with_a_word_of_the_question(
        string question, string answer, string wrong, bool taken)
    {
        var draft = new Draft(question, answer) { Wrong = [wrong, "Bravo", "Charlie"] };

        Assert.Equal(taken, await Takes(Plain, draft));
    }

    [Theory]
    [InlineData("a subnet", "Subnets")]
    [InlineData("Only lamps", "Lamp")]
    public async Task The_same_answer_in_another_form_is_not_taken_twice_in_a_pass(string answer, string other)
    {
        var made = await Make([Plain], [new Draft("What splits it?", answer), new Draft("Which part is smaller?", other)]);

        Assert.Single(made);
    }
}
