using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public sealed class VisionTests
{
    private const string Sees = """{"capabilities":["completion","vision"]}""";
    private const string Blind = """{"capabilities":["completion","tools"]}""";

    private static readonly TimeSpan Promptly = TimeSpan.FromSeconds(5);

    /// <summary>An Ollama made up of a model list and what api/show and api/chat say. It writes down what it is
    /// asked.</summary>
    private sealed class FakeOllama : HttpMessageHandler
    {
        /// <summary>The names of the installed models.</summary>
        public List<string> Models { get; } = [];

        /// <summary>The model list as it is sent, when names alone are not enough.</summary>
        public string? Tags { get; set; }

        /// <summary>What api/show gives for each model. A model that is not here cannot see.</summary>
        public Dictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> Shows { get; } = [];

        public ConcurrentQueue<string> Shown { get; } = new();

        public ConcurrentQueue<string> Chats { get; } = new();

        public ConcurrentQueue<string> Addresses { get; } = new();

        public OllamaClient Client(string chosen = "") =>
            new(new HttpClient(this) { BaseAddress = new Uri("http://ollama.test/") }) { Model = chosen };

        public FakeOllama With(string model, string show)
        {
            Models.Add(model);
            Shows[model] = _ => Task.FromResult(Json(show));
            return this;
        }

        public int Asked(string model) => Shown.Count(m => m == model);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Addresses.Enqueue($"{request.Method} {request.RequestUri}");
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/tags":
                    return Json(Tags ?? JsonSerializer.Serialize(new { models = Models.Select(name => new { name }) }));
                case "/api/show":
                    using (var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel)))
                    {
                        var model = sent.RootElement.GetProperty("model").GetString()!;
                        Shown.Enqueue(model);
                        return Shows.TryGetValue(model, out var show) ? await show(cancel) : Json(Blind);
                    }
                case "/api/chat":
                    Chats.Enqueue(await request.Content!.ReadAsStringAsync(cancel));
                    return Json("""{"message":{"content":"ok"}}""");
                default:
                    return Json("", HttpStatusCode.NotFound);
            }
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<string?> ImageModel(OllamaClient client) => client.ImageModelAsync().WaitAsync(Promptly);

    [Fact]
    public async Task A_model_that_says_it_has_vision_is_used_and_asked_by_name()
    {
        var ollama = new FakeOllama().With("gemma3:12b", Sees);

        Assert.Equal("gemma3:12b", await ImageModel(ollama.Client()));
        Assert.Equal(["gemma3:12b"], ollama.Shown);
        Assert.Contains("POST http://ollama.test/api/show", ollama.Addresses);
    }

    [Theory]
    [InlineData(Blind)]
    [InlineData("""{"capabilities":[]}""")]
    [InlineData("""{"details":{"family":"llama"}}""")]
    [InlineData("{}")]
    [InlineData("""{"capabilities":null}""")]
    [InlineData("""{"capabilities":[null]}""")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("""{"capabilities":["vis""")]
    [InlineData("""{"capabilities":"vision"}""")]
    [InlineData("<html><body>Router login</body></html>")]
    public async Task A_show_answer_without_vision_in_a_list_means_no(string show)
    {
        var ollama = new FakeOllama().With("some:7b", show);

        Assert.Null(await ImageModel(ollama.Client("some:7b")));
    }

    [Theory]
    [InlineData("llava:13b")]
    [InlineData("llama3.2-vision:11b")]
    public async Task A_name_that_looks_like_it_sees_is_not_enough(string name)
    {
        var ollama = new FakeOllama().With(name, Blind);

        Assert.Null(await ImageModel(ollama.Client(name)));
    }

    [Theory]
    [InlineData("404")]
    [InlineData("500")]
    [InlineData("refused")]
    [InlineData("broken connection")]
    [InlineData("foreign")]
    [InlineData("given up")]
    [InlineData("broken json")]
    public async Task A_failure_for_one_model_does_not_stop_the_others_and_it_is_asked_again(string failure)
    {
        var ollama = new FakeOllama().With("a:1b", Sees).With("b:1b", Sees);
        ollama.Shows["a:1b"] = _ => failure switch
        {
            "404" => Task.FromResult(Json(Sees, HttpStatusCode.NotFound)),
            "500" => Task.FromResult(Json(Sees, HttpStatusCode.InternalServerError)),
            "refused" => throw new HttpRequestException("refused"),
            "broken connection" => throw new IOException("Broken pipe"),
            "foreign" => throw new InvalidOperationException("Something of the platform's own"),
            "given up" => throw new OperationCanceledException(),
            _ => Task.FromResult(Json("""{"capabilities":""")),
        };
        var client = ollama.Client("a:1b");

        Assert.Equal("b:1b", await ImageModel(client));

        ollama.Shows["a:1b"] = _ => Task.FromResult(Json(Sees));
        Assert.Equal("a:1b", await ImageModel(client));
        Assert.Equal(2, ollama.Asked("a:1b"));
        Assert.Equal(1, ollama.Asked("b:1b"));
    }

    [Fact]
    public async Task A_model_that_never_answers_is_given_up_on_after_a_few_seconds()
    {
        var ollama = new FakeOllama().With("a:1b", Sees).With("b:1b", Sees);
        // It does not look at the token either.
        ollama.Shows["a:1b"] = _ => new TaskCompletionSource<HttpResponseMessage>().Task;
        var client = ollama.Client("a:1b");

        Assert.Equal("b:1b", await client.ImageModelAsync().WaitAsync(TimeSpan.FromSeconds(15)));

        ollama.Shows["a:1b"] = _ => Task.FromResult(Json(Sees));
        Assert.Equal("a:1b", await ImageModel(client));
    }

    [Theory]
    [InlineData("c:1b", "c:1b")] // The chosen model can see.
    [InlineData("a:1b", "b:1b")] // The chosen model cannot, so the first one that can.
    [InlineData("gone:1b", "b:1b")] // The chosen model is not installed.
    [InlineData("", "b:1b")]
    [InlineData("C:1B", "b:1b")] // Another spelling is not the chosen model.
    public async Task The_chosen_model_is_used_if_it_can_see_else_the_first_that_can(string chosen, string expected)
    {
        var ollama = new FakeOllama().With("d:1b", Sees).With("c:1b", Sees).With("a:1b", Blind).With("b:1b", Sees);

        Assert.Equal(expected, await ImageModel(ollama.Client(chosen)));
    }

    [Fact]
    public async Task A_chosen_model_that_is_not_installed_is_not_asked_about()
    {
        var ollama = new FakeOllama().With("a:1b", Blind);
        ollama.Shows["gone:1b"] = _ => Task.FromResult(Json(Sees));

        Assert.Null(await ImageModel(ollama.Client("gone:1b")));
        Assert.Equal(0, ollama.Asked("gone:1b"));
    }

    [Fact]
    public async Task No_models_means_none_and_nothing_is_asked()
    {
        var ollama = new FakeOllama();

        Assert.Null(await ImageModel(ollama.Client("gemma3:12b")));
        Assert.Empty(ollama.Shown);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("error")]
    [InlineData("broken")]
    public async Task Ollama_not_answering_means_none(string kind)
    {
        var client = new OllamaClient(new HttpClient(new Failing(kind)) { BaseAddress = new Uri("http://ollama.test/") })
        {
            Model = "gemma3:12b",
        };

        Assert.Null(await ImageModel(client));
    }

    private sealed class Failing(string kind) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            kind switch
            {
                "refused" => throw new HttpRequestException("refused"),
                "error" => Task.FromResult(Json("""{"models":[{"name":"a"}]}""", HttpStatusCode.InternalServerError)),
                _ => Task.FromResult(Json("""{"models":[""")),
            };
    }

    [Theory]
    [InlineData("""{"name":"big:120b-cloud"}""", "big:120b-cloud")]
    [InlineData("""{"name":"big:CLOUD"}""", "big:CLOUD")]
    [InlineData("""{"name":"mine","remote_host":"https://ollama.com:443"}""", "mine")]
    [InlineData("""{"name":"mine","remote_model":"big:120b"}""", "mine")]
    public async Task A_model_that_runs_somewhere_else_is_never_used_or_asked_about(string tag, string name)
    {
        var ollama = new FakeOllama { Tags = $$"""{"models":[{{tag}},{"name":"small:1b"}]}""" };
        ollama.Shows[name] = _ => Task.FromResult(Json(Sees));
        ollama.Shows["small:1b"] = _ => Task.FromResult(Json(Blind));

        Assert.Null(await ImageModel(ollama.Client(name)));
        Assert.Equal(["small:1b"], ollama.Shown);
    }

    [Fact]
    public async Task Each_model_is_asked_once_however_often_the_image_model_is_wanted()
    {
        var ollama = new FakeOllama();
        for (var i = 0; i < 100; i++) ollama.With($"m{i:000}:1b", i == 99 ? Sees : Blind);
        var client = ollama.Client();

        for (var i = 0; i < 3; i++) Assert.Equal("m099:1b", await ImageModel(client));

        Assert.Equal(100, ollama.Shown.Count);
        Assert.Equal(100, ollama.Shown.Distinct().Count());
    }

    [Fact]
    public async Task A_model_installed_later_is_the_only_one_asked_then()
    {
        var ollama = new FakeOllama().With("b:1b", Blind);
        var client = ollama.Client();
        Assert.Null(await ImageModel(client));

        ollama.With("a:1b", Sees);

        Assert.Equal("a:1b", await ImageModel(client));
        Assert.Equal(["b:1b", "a:1b"], ollama.Shown);
    }

    [Fact]
    public async Task Check_again_asks_the_models_anew()
    {
        var ollama = new FakeOllama().With("a:1b", Blind);
        var client = ollama.Client();
        Assert.Null(await ImageModel(client));
        ollama.Shows["a:1b"] = _ => Task.FromResult(Json(Sees));
        Assert.Null(await ImageModel(client));

        await client.GetStatusAsync();

        Assert.Equal("a:1b", await ImageModel(client));
        Assert.Equal(2, ollama.Asked("a:1b"));
    }

    [Fact]
    public async Task A_client_for_one_model_shares_the_answers_and_picks_its_own_model()
    {
        var ollama = new FakeOllama().With("a:1b", Sees).With("b:1b", Sees);
        var client = ollama.Client("a:1b");
        Assert.Equal("a:1b", await ImageModel(client));

        var other = client.For("b:1b");

        Assert.Equal("b:1b", await ImageModel(other));
        Assert.Equal("a:1b", await ImageModel(client));
        Assert.Equal(2, ollama.Shown.Count);
    }

    [Fact]
    public async Task Check_again_reaches_a_client_made_earlier_for_one_model()
    {
        var ollama = new FakeOllama().With("a:1b", Blind);
        var client = ollama.Client();
        var other = client.For("a:1b");
        Assert.Null(await ImageModel(other));
        ollama.Shows["a:1b"] = _ => Task.FromResult(Json(Sees));

        await client.GetStatusAsync();

        Assert.Equal("a:1b", await ImageModel(other));
    }

    // The screens check Ollama again on their own, also while questions are being made in the background.
    [Fact]
    public async Task A_check_while_the_models_are_being_asked_does_not_lose_a_model_that_can_see()
    {
        var ollama = new FakeOllama().With("a:1b", Sees);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lastAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var name in new[] { "b:1b", "c:1b", "d:1b", "e:1b" })
        {
            ollama.Models.Add(name);
            ollama.Shows[name] = async cancel =>
            {
                // Four are asked at a time, so the fifth is only asked when the answer of the first is kept.
                if (name == "e:1b") lastAsked.SetResult();
                await release.Task.WaitAsync(cancel);
                return Json(Blind);
            };
        }
        var client = ollama.Client();
        var asking = client.ImageModelAsync();
        await lastAsked.Task.WaitAsync(Promptly);

        await client.GetStatusAsync();
        release.SetResult();

        Assert.Equal("a:1b", await asking.WaitAsync(Promptly));
    }

    [Fact]
    public async Task Cancelled_before_asking_throws()
    {
        var ollama = new FakeOllama().With("a:1b", Sees);
        var client = ollama.Client();
        await ImageModel(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ImageModelAsync(new CancellationToken(true)).WaitAsync(Promptly));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_while_a_model_is_asked_throws_and_is_not_remembered_as_no(bool handlerSeesTheToken)
    {
        using var cancel = new CancellationTokenSource();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ollama = new FakeOllama().With("a:1b", Sees);
        ollama.Shows["a:1b"] = async token =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, handlerSeesTheToken ? token : CancellationToken.None);
            return Json(Sees);
        };
        var client = ollama.Client();
        var asking = client.ImageModelAsync(cancel.Token);
        await asked.Task.WaitAsync(Promptly);

        await cancel.CancelAsync();

        // Well before the time limit of 3 s, so that it is the cancelling that ends it.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(2)));
        ollama.Shows["a:1b"] = _ => Task.FromResult(Json(Sees));
        Assert.Equal("a:1b", await ImageModel(client));
    }

    private static Task<string> Ask(
        OllamaClient client, IReadOnlyList<byte[]> images, string? model, CancellationToken cancel = default) =>
        client.CompleteAsync("system text", "prompt text", new { type = "object" }, 0.5, images, model, cancel);

    private static JsonElement Sent(FakeOllama ollama) => JsonDocument.Parse(Assert.Single(ollama.Chats)).RootElement;

    private static string[] Properties(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).Order().ToArray();

    [Fact]
    public async Task Images_go_in_the_user_message_as_plain_base64_in_order()
    {
        var ollama = new FakeOllama();
        // The first gives '+' and '/' in base64, the last is as large as a photo.
        byte[][] images = [[0xfb, 0xff, 0xfe], [0x89, 0x50, 0x4e, 0x47], new byte[5_000_000]];
        new Random(1).NextBytes(images[2]);

        Assert.Equal("ok", await Ask(ollama.Client("chosen:1b"), images, "eyes:1b"));

        var sent = Sent(ollama);
        Assert.Equal("eyes:1b", sent.GetProperty("model").GetString());
        Assert.False(sent.TryGetProperty("images", out _));
        var messages = sent.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal(["content", "role"], Properties(messages[0]));
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("system text", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("prompt text", messages[1].GetProperty("content").GetString());
        Assert.Equal(
            images.Select(Convert.ToBase64String),
            messages[1].GetProperty("images").EnumerateArray().Select(i => i.GetString()));
        Assert.DoesNotContain("data:", Assert.Single(ollama.Chats));
        Assert.Equal(["POST http://ollama.test/api/chat"], ollama.Addresses);
    }

    [Fact]
    public async Task The_chosen_model_is_asked_when_no_model_is_given()
    {
        var ollama = new FakeOllama();

        await Ask(ollama.Client("chosen:1b"), [[1, 2, 3]], null);

        Assert.Equal("chosen:1b", Sent(ollama).GetProperty("model").GetString());
    }

    [Theory]
    [InlineData(null, "chosen:1b")]
    [InlineData("other:1b", "other:1b")]
    public async Task A_question_without_images_has_no_images_property_at_all(string? model, string expected)
    {
        var ollama = new FakeOllama();

        await Ask(ollama.Client("chosen:1b"), [], model);

        var sent = Sent(ollama);
        Assert.Equal(expected, sent.GetProperty("model").GetString());
        Assert.DoesNotContain("\"images\"", Assert.Single(ollama.Chats));
    }

    [Fact]
    public async Task A_text_question_is_sent_as_before()
    {
        var ollama = new FakeOllama();

        await ollama.Client("chosen:1b").CompleteAsync("system", "prompt", new { type = "object" }, 0, default);

        var sent = Sent(ollama);
        Assert.Equal("chosen:1b", sent.GetProperty("model").GetString());
        Assert.Equal(["content", "role"], Properties(sent.GetProperty("messages")[1]));
    }

    [Fact]
    public async Task A_cancelled_image_question_throws()
    {
        var ollama = new FakeOllama();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Ask(ollama.Client("a:1b"), [[1]], null, new CancellationToken(true)).WaitAsync(Promptly));
    }

    private sealed class TextOnly : ILanguageModel
    {
        public List<(string System, string Prompt, object Schema, double Temperature, CancellationToken Cancel)> Asked { get; } = [];

        public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
        {
            Asked.Add((system, prompt, schema, temperature, cancel));
            return Task.FromResult("text reply");
        }
    }

    [Fact]
    public async Task A_text_only_model_has_no_image_model()
    {
        ILanguageModel model = new TextOnly();

        Assert.Null(await model.ImageModelAsync(default));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(0, "other:1b")]
    [InlineData(1, "other:1b")]
    [InlineData(0, "")]
    public async Task A_text_only_model_takes_no_images_and_no_other_model(int images, string? name)
    {
        var text = new TextOnly();
        ILanguageModel model = text;

        await Assert.ThrowsAsync<NotSupportedException>(
            () => model.CompleteAsync("s", "p", new { }, 0, Enumerable.Repeat(new byte[] { 1 }, images).ToList(), name, default));
        Assert.Empty(text.Asked);
    }

    [Fact]
    public async Task A_text_only_model_gets_a_question_without_images_as_text()
    {
        var text = new TextOnly();
        ILanguageModel model = text;
        var schema = new { type = "object" };
        using var cancel = new CancellationTokenSource();

        var reply = await model.CompleteAsync("s", "p", schema, 0.7, [], null, cancel.Token);

        Assert.Equal("text reply", reply);
        Assert.Equal(("s", "p", (object)schema, 0.7, cancel.Token), Assert.Single(text.Asked));
    }
}
