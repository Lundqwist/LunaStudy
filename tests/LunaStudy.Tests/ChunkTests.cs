using System.Text;
using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class ChunkTests
{
    private const string LastSentence = "The very last sentence mentions the purple zebra.";

    private static string Repeat(string part, int times) => string.Concat(Enumerable.Repeat(part, times));

    private static string Kind(string kind) => kind switch
    {
        "no breaks" => new string('a', 20000),
        "swedish" => Repeat("Räksmörgåsen åt öring på ön. ", 700),
        "emoji" => Repeat("😀", 5000),
        "emoji off by one" => "x" + Repeat("😀", 5000),
        "windows lines" => Repeat("A line of notes.\r\n", 900) + "\r\n" + Repeat("More notes\r\n", 900),
        "only line breaks" => Repeat("\r\n", 5000),
        "only spaces" => new string(' ', 15000),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [InlineData("no breaks")]
    [InlineData("swedish")]
    [InlineData("emoji")]
    [InlineData("emoji off by one")]
    [InlineData("windows lines")]
    [InlineData("only line breaks")]
    [InlineData("only spaces")]
    public void Joined_parts_equal_the_input_and_none_is_too_long(string kind)
    {
        var text = Kind(kind);

        foreach (var max in new[] { 2, 3, 17, 100, 5999, 6000 })
        {
            var parts = NoteChunker.Split(text, max);

            Assert.Equal(text, string.Concat(parts));
            Assert.All(parts, p => Assert.InRange(p.Length, 1, max));
            Assert.All(parts, p => Assert.False(char.IsHighSurrogate(p[^1]) || char.IsLowSurrogate(p[0])));
        }
    }

    [Fact]
    public void Random_text_is_never_lost()
    {
        string[] pieces = ["a", "å", "Ö", "😀", " ", ". ", "\n", "\r\n", "\n\n", "! ", "?"];
        var random = new Random(5);
        for (var round = 0; round < 2000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(200)).Select(_ => pieces[random.Next(pieces.Length)]));
            var max = random.Next(2, 30);

            var parts = NoteChunker.Split(text, max);

            Assert.Equal(text, string.Concat(parts));
            Assert.All(parts, p => Assert.InRange(p.Length, 1, max));
            Assert.All(parts, p => Assert.False(char.IsHighSurrogate(p[^1]) || char.IsLowSurrogate(p[0])));
        }
    }

    [Theory]
    [InlineData("aaaa\n\nbb cc. dd\neeeeeeeeee", "aaaa\n\n")]
    [InlineData("aaaa\r\n\r\nbb cc. dd\r\neeeeeeeeee", "aaaa\r\n\r\n")]
    [InlineData("aaaa bb. c\ndd eeeeeeeeeeeeeee", "aaaa bb. c\n")]
    [InlineData("aaaa. bb cc dd eeeeeeeeeeeeeee", "aaaa. ")]
    [InlineData("aaaa bb cc ddeeeeeeeeeeeeeeeee", "aaaa bb cc ")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "aaaaaaaaaaaaaaaa")]
    public void The_cut_is_at_the_best_break_that_fits(string text, string first)
    {
        Assert.Equal(first, NoteChunker.Split(text, 16)[0]);
    }

    [Fact]
    public void Short_notes_are_one_part_and_empty_notes_are_none()
    {
        Assert.Equal(["Short."], NoteChunker.Split("Short.", 6));
        Assert.Empty(NoteChunker.Split("", 6000));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-6000)]
    public void A_limit_too_small_for_one_character_is_refused(int max)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NoteChunker.Split("text", max));
    }

    /// <summary>Notes of at least <paramref name="length"/> characters, every line different, ending in
    /// <see cref="LastSentence"/>.</summary>
    private static string LongNotes(int length)
    {
        var notes = new StringBuilder();
        for (var i = 0; notes.Length < length; i++) notes.Append($"Fact number {i} is that item {i} is stored in box {i}.\n");
        return notes.Append(LastSentence).ToString();
    }

    private static Pack PackWith(string notes)
    {
        var domain = new Domain { Name = "Only" };
        var topic = new Topic { Name = "Boxes" };
        topic.Notes.Append(notes);
        domain.Topics.Add(topic);
        var pack = new Pack { Title = "Long" };
        pack.Domains.Add(domain);
        return pack;
    }

    private static Question Fact(string explanation, string writtenBy = "") => new()
    {
        Domain = "Only",
        Topic = "Boxes",
        Text = "Old question " + explanation,
        Options = [new("Yes", true), new("No", false)],
        Explanation = explanation,
        WrittenBy = writtenBy,
    };

    /// <summary>Writes numbered questions, approves them all and records every prompt.</summary>
    private sealed class Recorder : ILanguageModel
    {
        private int _written;
        public List<string> Writes { get; } = [];
        public List<string> Checks { get; } = [];

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            if (prompt.StartsWith("Write "))
            {
                Writes.Add(prompt);
                var questions = Enumerable.Range(0, 4).Select(_ => new
                {
                    question = $"Question {++_written}?",
                    correct = "Right",
                    explanation = "Because.",
                    wrong = new[] { "A", "B", "C" }.Select(t => new { text = t, why = "no" }),
                });
                return Task.FromResult(JsonSerializer.Serialize(new { questions }));
            }
            Checks.Add(prompt);
            var lines = prompt.Split('\n').Select(l => l.Trim()).ToList();
            var right = lines.Single(l => l.EndsWith(") Right"));
            var quote = lines.TakeWhile(l => !l.StartsWith("Question: ")).MaxBy(l => l.Length);
            return Task.FromResult(JsonSerializer.Serialize(
                new { quote, reason = "r", answer = int.Parse(right[..right.IndexOf(')')]) }));
        }
    }

    [Fact]
    public async Task A_session_on_a_topic_of_20000_characters_reaches_the_last_sentence()
    {
        var notes = LongNotes(20000);
        var chunks = QuestionGenerator.Chunks(PackWith(notes).Topics.Single());
        Assert.Equal(notes, string.Concat(chunks));
        Assert.Equal(4, chunks.Count);
        var model = new Recorder();

        var questions = await new QuestionGenerator(model).GenerateAsync(PackWith(notes), 12, new PackProgress(), new Random(1));

        Assert.Equal(12, questions.Count);
        Assert.Contains(model.Writes, p => p.Contains(LastSentence));
        Assert.Contains(model.Checks, p => p.Contains(LastSentence));
        // Each round took the next part, so every part was used once.
        Assert.All(chunks, c => Assert.Single(model.Writes, p => p.Contains(c)));
        var used = model.Writes.Select(p => chunks.ToList().FindIndex(p.Contains)).ToList();
        Assert.All(used.Zip(used.Skip(1)), pair => Assert.Equal((pair.First + 1) % chunks.Count, pair.Second));
    }

    [Fact]
    public async Task A_question_is_checked_against_the_part_it_was_written_from()
    {
        var pack = PackWith(LongNotes(20000));
        var chunks = QuestionGenerator.Chunks(pack.Topics.Single());
        var model = new Recorder();

        await new QuestionGenerator(model).GenerateAsync(pack, 3, new PackProgress(), new Random(1));

        var written = Assert.Single(chunks, model.Writes[0].Contains);
        Assert.Equal(6, model.Checks.Count);
        Assert.All(model.Checks, p => Assert.Contains(written, p));
        Assert.All(chunks.Where(c => c != written), c => Assert.DoesNotContain(model.Checks, p => p.Contains(c)));
    }

    [Fact]
    public async Task Sessions_do_not_always_start_at_the_same_part()
    {
        var pack = PackWith(LongNotes(20000));
        var chunks = QuestionGenerator.Chunks(pack.Topics.Single()).ToList();
        var starts = new HashSet<int>();

        for (var seed = 0; seed < 40; seed++)
        {
            var model = new Recorder();
            await new QuestionGenerator(model).GenerateAsync(pack, 1, new PackProgress(), new Random(seed));
            starts.Add(chunks.FindIndex(model.Writes[0].Contains));
        }

        Assert.Equal(chunks.Count, starts.Count);
    }

    [Fact]
    public void Facts_from_the_file_are_added_but_not_those_a_model_wrote()
    {
        var topic = PackWith("Notes.\n").Topics.Single();
        topic.Questions.Add(Fact("A person wrote this."));
        topic.Questions.Add(Fact("A model wrote this.", "qwen3:14b"));
        topic.Questions.Add(Fact(""));

        Assert.Equal("Notes.\nFact: A person wrote this.\n", string.Concat(QuestionGenerator.Chunks(topic)));
    }

    [Fact]
    public void Many_facts_are_split_with_the_notes()
    {
        var topic = PackWith(LongNotes(5000)).Topics.Single();
        for (var i = 0; i < 400; i++) topic.Questions.Add(Fact($"Fact from question {i} about the boxes."));

        var chunks = QuestionGenerator.Chunks(topic);

        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 6000));
        Assert.Contains("Fact from question 399 ", chunks[^1]);
        Assert.Equal(400, string.Concat(chunks).Split("Fact: ").Length - 1);
    }

    [Fact]
    public async Task Writing_one_part_gives_checked_questions_with_the_angle_and_the_model_name()
    {
        var pack = PackWith("Item 1 is stored in box 1, always.");
        var topic = pack.Topics.Single();
        var model = new Recorder();

        var kept = await new QuestionGenerator(model, "test-model:1b").WriteCheckedAsync(
            pack.Domains[0], topic, QuestionGenerator.Chunks(topic)[0], 4, "Ask with a scenario.", [], new Random(1));

        Assert.Equal(4, kept.Count);
        Assert.All(kept, q => Assert.Equal("test-model:1b", q.WrittenBy));
        Assert.Contains("Ask with a scenario.", model.Writes[0]);
        Assert.Equal(8, model.Checks.Count);
    }

    [Fact]
    public async Task Only_the_40_latest_earlier_questions_are_listed()
    {
        var pack = PackWith("Item 1 is stored in box 1, always.");
        var topic = pack.Topics.Single();
        var earlier = Enumerable.Range(1, 500)
            .Select(i => Fact($"<{i}>")).ToList();
        var model = new Recorder();

        await new QuestionGenerator(model).WriteCheckedAsync(
            pack.Domains[0], topic, QuestionGenerator.Chunks(topic)[0], 1, "", earlier, new Random(1));

        var listed = model.Writes[0].Split('\n').Count(l => l.StartsWith("Old question <"));
        Assert.Equal(40, listed);
        Assert.Contains("<461>", model.Writes[0]);
        Assert.Contains("<500>", model.Writes[0]);
        Assert.DoesNotContain("<460>", model.Writes[0]);
    }

    [Fact]
    public async Task A_repeat_of_an_earlier_question_is_dropped()
    {
        var pack = PackWith("Item 1 is stored in box 1, always.");
        var topic = pack.Topics.Single();

        var kept = await new QuestionGenerator(new Recorder()).WriteCheckedAsync(
            pack.Domains[0], topic, QuestionGenerator.Chunks(topic)[0], 4, "",
            [Fact("x") with { Text = "QUESTION 2?" }], new Random(1));

        Assert.Equal(["Question 1?", "Question 3?", "Question 4?"], kept.Select(q => q.Text));
    }
}
