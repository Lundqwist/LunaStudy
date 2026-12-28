using System.Net;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public sealed class OllamaTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lunastudy-ollama-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(false, 0, false, OllamaState.NotFound)]
    [InlineData(false, 0, true, OllamaState.NotRunning)]
    [InlineData(false, 0, null, OllamaState.NotFound)]
    [InlineData(true, 0, true, OllamaState.NoModel)]
    [InlineData(true, 0, false, OllamaState.NoModel)]
    [InlineData(true, 0, null, OllamaState.NoModel)]
    [InlineData(true, 1, true, OllamaState.Ready)]
    [InlineData(true, 1, false, OllamaState.Ready)]
    [InlineData(true, 1, null, OllamaState.Ready)]
    public void State_follows_the_answer_and_the_installation(bool running, int models, bool? installed, OllamaState expected)
    {
        var status = new OllamaStatus(running, Enumerable.Repeat("qwen3:14b", models).ToList());

        Assert.Equal(expected, status.State(installed));
    }

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;

    private static string Put(string folder, string name)
    {
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "");
        return file;
    }

    private string Programs() => Folder("local", "Programs", "Ollama");

    private string LocalAppData => Path.Combine(root, "local");

    [Fact]
    public void The_tray_app_is_found_first()
    {
        var app = Put(Programs(), "ollama app.exe");
        Put(Programs(), "ollama.exe");
        var onPath = Folder("path");
        Put(onPath, "ollama.exe");

        Assert.Equal(app, OllamaInstall.Find(LocalAppData, onPath));
    }

    [Fact]
    public void The_program_under_local_app_data_comes_before_the_path()
    {
        var program = Put(Programs(), "ollama.exe");
        var onPath = Folder("path");
        Put(onPath, "ollama.exe");

        Assert.Equal(program, OllamaInstall.Find(LocalAppData, onPath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void The_path_is_searched_without_local_app_data(string? localAppData)
    {
        var onPath = Folder("path");
        var program = Put(onPath, "ollama.exe");
        var path = string.Join(Path.PathSeparator, Folder("empty"), onPath);

        Assert.Equal(program, OllamaInstall.Find(localAppData, path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(";;;")]
    public void Nothing_is_found_when_it_is_nowhere(string? path)
    {
        Assert.Null(OllamaInstall.Find(Folder("local"), path));
        Assert.Null(OllamaInstall.Find(null, path));
    }

    [Fact]
    public void A_folder_named_as_the_program_is_not_the_program()
    {
        var onPath = Folder("path");
        Folder("path", "ollama.exe");

        Assert.Null(OllamaInstall.Find(LocalAppData, onPath));
    }

    [Fact]
    public void A_quoted_path_entry_is_searched()
    {
        var onPath = Folder("with space");
        var program = Put(onPath, "ollama.exe");

        Assert.Equal(program, OllamaInstall.Find(null, $"  \"{onPath}\"  "));
    }

    [Fact]
    public void Invalid_path_entries_are_passed_over()
    {
        var onPath = Folder("path");
        var program = Put(onPath, "ollama.exe");
        var path = string.Join(Path.PathSeparator,
            "", "   ", "\"", "\"\"", "<>|?*", "C:\\bad\0folder", "%NOT_SET%", "Z", "C:relative",
            "C:\\" + new string('a', 40000), onPath);

        Assert.Equal(program, OllamaInstall.Find("<>|", path));
    }

    [Fact]
    public void Empty_and_relative_path_entries_are_not_searched()
    {
        // Both would reach the folder the tests run in, so the program is put there and below it.
        var current = Directory.GetCurrentDirectory();
        var relative = "lunastudy-relative-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(current, relative));
        var here = Path.Combine(current, "ollama.exe");
        var existed = File.Exists(here);
        try
        {
            if (!existed) File.WriteAllText(here, "");
            Put(Path.Combine(current, relative), "ollama.exe");

            Assert.Null(OllamaInstall.Find(null, string.Join(Path.PathSeparator, "", ".", relative, "\"\"")));
        }
        finally
        {
            if (!existed) File.Delete(here);
            Directory.Delete(Path.Combine(current, relative), true);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            answer(request, cancel);
    }

    private static OllamaClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new(new HttpClient(new Handler(answer)) { BaseAddress = new Uri("http://ollama.test/") });

    private static OllamaClient Answering(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        Client((_, _) => Task.FromResult(new HttpResponseMessage(code)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }));

    [Fact]
    public async Task The_models_are_listed_in_order()
    {
        Uri? asked = null;
        var client = Client((request, _) =>
        {
            asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent("""{"models":[{"name":"qwen3:14b","size":1},{"name":"gemma3:12b"}]}"""),
            });
        });

        var status = await client.GetStatusAsync();

        Assert.True(status.Running);
        Assert.Equal(["gemma3:12b", "qwen3:14b"], status.Models);
        Assert.Equal("http://ollama.test/api/tags", asked?.ToString());
    }

    [Fact]
    public async Task No_models_is_running_without_a_model()
    {
        var status = await Answering("""{"models":[]}""").GetStatusAsync();

        Assert.True(status.Running);
        Assert.Empty(status.Models);
        Assert.Equal(OllamaState.NoModel, status.State(true));
    }

    [Fact]
    public async Task Embedding_models_are_left_out()
    {
        var status = await Answering(
            """{"models":[{"name":"nomic-embed-text:latest"},{"name":"qwen3:8b"},{"name":"MXBAI-EMBED-large"}]}""")
            .GetStatusAsync();

        Assert.Equal(["qwen3:8b"], status.Models);
    }

    [Fact]
    public async Task Models_that_run_somewhere_else_are_left_out()
    {
        var status = await Answering(
            """{"models":[{"name":"big:120b-cloud"},{"name":"big:cloud"},{"name":"mine","remote_host":"https://ollama.com:443","remote_model":"big:120b"},{"name":"qwen3:8b"}]}""")
            .GetStatusAsync();

        Assert.Equal(["qwen3:8b"], status.Models);
    }

    [Fact]
    public async Task Only_embedding_models_is_running_without_a_model()
    {
        var status = await Answering("""{"models":[{"name":"nomic-embed-text:latest"}]}""").GetStatusAsync();

        Assert.Equal(OllamaState.NoModel, status.State(true));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task An_error_status_is_not_running(HttpStatusCode code)
    {
        var status = await Answering("""{"models":[{"name":"qwen3:8b"}]}""", code).GetStatusAsync();

        Assert.False(status.Running);
        Assert.Empty(status.Models);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"models":[""")]
    [InlineData("<html><body>Router login</body></html>")]
    public async Task Broken_json_is_not_running(string body)
    {
        var status = await Answering(body).GetStatusAsync();

        Assert.False(status.Running);
        Assert.Empty(status.Models);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"models":null}""")]
    public async Task An_answer_without_a_model_list_does_not_throw(string body)
    {
        var status = await Answering(body).GetStatusAsync();

        Assert.Empty(status.Models);
    }

    [Fact]
    public async Task A_refused_connection_is_not_running()
    {
        var client = Client((_, _) => throw new HttpRequestException("refused"));

        var status = await client.GetStatusAsync();

        Assert.False(status.Running);
    }

    [Fact]
    public async Task No_answer_is_given_up_on()
    {
        var client = Client(async (_, cancel) =>
        {
            await Task.Delay(Timeout.Infinite, cancel);
            return new HttpResponseMessage();
        });

        var status = await client.GetStatusAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.False(status.Running);
    }

    [Fact]
    public async Task Cancelling_is_passed_on_to_the_caller()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });

        var asking = client.GetStatusAsync(cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
    }

    private static readonly TimeSpan Promptly = TimeSpan.FromSeconds(1);

    private static Task<string> Complete(OllamaClient client, CancellationToken cancel = default) =>
        client.CompleteAsync("system", "prompt", new { type = "object" }, 0, cancel);

    private static HttpResponseMessage Reply(HttpContent content, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = content };

    private static Exception Foreign(string kind) => kind switch
    {
        "web" => new System.Net.WebException("Socket closed"),
        "io" => new IOException("Broken pipe"),
        "disposed" => new ObjectDisposedException("socket"),
        _ => new InvalidOperationException("Something of the platform's own"),
    };

    /// <summary>Gives the start of a reply, then breaks or says nothing more. It never looks at the token.</summary>
    private sealed class BadStream(string start, Exception? failure = null) : Stream
    {
        private readonly byte[] bytes = Encoding.UTF8.GetBytes(start);
        private int sent;

        /// <summary>Done when the reader has had the start and asks for the rest.</summary>
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (sent < bytes.Length)
            {
                var count = Math.Min(buffer.Length, bytes.Length - sent);
                bytes.AsMemory(sent, count).CopyTo(buffer);
                sent += count;
                return ValueTask.FromResult(count);
            }
            Waiting.TrySetResult();
            return failure is null
                ? new ValueTask<int>(new TaskCompletionSource<int>().Task)
                : ValueTask.FromException<int>(failure);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) =>
            ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        // A read that blocks would hang the test, so it fails at once instead.
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("web")]
    [InlineData("io")]
    [InlineData("disposed")]
    [InlineData("other")]
    public async Task A_foreign_exception_becomes_a_request_exception(string kind)
    {
        var client = Client((_, _) => Task.FromException<HttpResponseMessage>(Foreign(kind)));

        await Assert.ThrowsAsync<HttpRequestException>(() => Complete(client));
    }

    [Theory]
    [InlineData("web")]
    [InlineData("io")]
    [InlineData("disposed")]
    [InlineData("other")]
    public async Task A_foreign_exception_after_cancelling_is_a_cancellation(string kind)
    {
        using var cancel = new CancellationTokenSource();
        var client = Client((_, _) =>
        {
            cancel.Cancel();
            throw Foreign(kind);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Complete(client, cancel.Token).WaitAsync(Promptly));
    }

    [Fact]
    public async Task Cancelling_ends_a_handler_that_ignores_the_token()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client((_, _) => new TaskCompletionSource<HttpResponseMessage>().Task);
        var asking = Complete(client, cancel.Token);
        Assert.False(asking.IsCompleted);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Promptly));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Cancelling_ends_a_reply_that_ignores_the_token(HttpStatusCode code)
    {
        using var cancel = new CancellationTokenSource();
        var body = new BadStream("""{"message":{"content":"ha""");
        var client = Client((_, _) => Task.FromResult(Reply(new StreamContent(body), code)));
        var asking = Complete(client, cancel.Token);
        await body.Waiting.Task.WaitAsync(Promptly);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Promptly));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_reply_that_breaks_midway_is_a_failed_connection(HttpStatusCode code)
    {
        var body = new BadStream("""{"message":{"content":"ha""", new IOException("unexpected end of stream"));
        var client = Client((_, _) => Task.FromResult(Reply(new StreamContent(body), code)));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Complete(client).WaitAsync(Promptly));

        Assert.Equal("The connection to Ollama failed.", failure.Message);
    }

    [Fact]
    public async Task The_timeout_of_the_client_is_a_request_exception()
    {
        var http = new HttpClient(new Handler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        }))
        { BaseAddress = new Uri("http://ollama.test/"), Timeout = TimeSpan.FromMilliseconds(200) };

        await Assert.ThrowsAsync<HttpRequestException>(() => Complete(new OllamaClient(http)).WaitAsync(Promptly * 2));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"bad format"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"error":"model 'qwen3:14b' not found"}""")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    public async Task An_error_status_says_what_Ollama_answered(HttpStatusCode code, string body)
    {
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Complete(Answering(body, code)));

        Assert.Equal($"Ollama answered {(int)code}: {body}", failure.Message);
    }

    [Fact]
    public async Task The_reply_of_the_model_is_returned()
    {
        var client = Answering("""{"message":{"role":"assistant","content":"{\"answers\":[1]}"},"done":true}""");

        Assert.Equal("""{"answers":[1]}""", await Complete(client));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Router login</body></html>")]
    [InlineData("""{"message":{"content":""")]
    public async Task A_reply_that_cannot_be_read_is_a_json_exception(string body)
    {
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => Complete(Answering(body)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"message":null}""")]
    public async Task A_reply_without_a_message_is_a_request_exception(string body)
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Complete(Answering(body)));
    }

    [Theory]
    [InlineData("web")]
    [InlineData("io")]
    [InlineData("disposed")]
    [InlineData("other")]
    public async Task A_foreign_exception_is_not_running(string kind)
    {
        var client = Client((_, _) => Task.FromException<HttpResponseMessage>(Foreign(kind)));

        var status = await client.GetStatusAsync();

        Assert.False(status.Running);
        Assert.Empty(status.Models);
    }

    [Fact]
    public async Task A_model_list_that_breaks_midway_is_not_running()
    {
        var body = new BadStream("""{"models":[{"name":"qw""", new IOException("unexpected end of stream"));
        var client = Client((_, _) => Task.FromResult(Reply(new StreamContent(body))));

        var status = await client.GetStatusAsync().WaitAsync(Promptly);

        Assert.False(status.Running);
    }

    [Fact]
    public async Task Status_throws_when_cancelled_and_the_exception_is_foreign()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client((_, _) =>
        {
            cancel.Cancel();
            throw Foreign("web");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetStatusAsync(cancel.Token).WaitAsync(Promptly));
    }

    [Fact]
    public async Task Cancelling_the_status_ends_a_handler_that_ignores_the_token()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client((_, _) => new TaskCompletionSource<HttpResponseMessage>().Task);
        var asking = client.GetStatusAsync(cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Promptly));
    }

    [Fact]
    public async Task Cancelling_the_status_ends_a_reply_that_ignores_the_token()
    {
        using var cancel = new CancellationTokenSource();
        var body = new BadStream("""{"models":[""");
        var client = Client((_, _) => Task.FromResult(Reply(new StreamContent(body))));
        var asking = client.GetStatusAsync(cancel.Token);
        await body.Waiting.Task.WaitAsync(Promptly);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Promptly));
    }

    /// <summary>Writes and approves questions like a model would, for <paramref name="good"/> calls.
    /// Every call after that gets what <paramref name="then"/> gives.</summary>
    private static OllamaClient WritingFor(int good, Func<Task<HttpResponseMessage>> then)
    {
        var calls = 0;
        var written = 0;
        return Client(async (request, _) =>
        {
            if (++calls > good) return await then();
            using var sent = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var prompt = sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            object reply = prompt.StartsWith("Write ")
                ? new
                {
                    questions = Enumerable.Range(0, 4).Select(_ => new
                    {
                        question = $"Question {++written}?",
                        correct = "Right",
                        explanation = "Because.",
                        wrong = new[] { "A", "B", "C" }.Select(t => new { text = t, why = "no" }),
                    }),
                }
                : Approval(prompt);
            var content = System.Text.Json.JsonSerializer.Serialize(reply);
            return Reply(new StringContent(System.Text.Json.JsonSerializer.Serialize(new { message = new { content } })));
        });
    }

    private static object Approval(string prompt)
    {
        var right = prompt.Split('\n').Select(l => l.Trim()).Single(l => l.EndsWith(") Right"));
        return new { quote = "Cats purr and dogs bark.", reason = "Because.", answer = int.Parse(right[..right.IndexOf(')')]) };
    }

    private static Task<List<Question>> Generate(OllamaClient client, List<Question> into, CancellationToken cancel = default)
    {
        var pack = ResearchParser.Parse(
            """
            # Sample exam

            ## Only (100%)
            ### Animals
            Cats purr and dogs bark.

            #### Q: Which one purrs?
            - [x] Cat
            - [ ] Dog
            """);
        return new QuestionGenerator(client)
            .GenerateAsync(pack, 8, new PackProgress(), new Random(1), null, cancel, into);
    }

    // Seven calls make one batch of three (one to write, two to check each question), so the model stops in the
    // second or the third batch. After three calls only the first question has been checked.
    [Theory]
    [InlineData(3, 1)]
    [InlineData(7, 3)]
    [InlineData(8, 3)]
    [InlineData(14, 6)]
    public async Task A_model_that_fails_leaves_the_questions_that_were_ready(int good, int expected)
    {
        var ready = new List<Question>();
        var client = WritingFor(good, () => Task.FromException<HttpResponseMessage>(Foreign("web")));

        await Assert.ThrowsAsync<HttpRequestException>(() => Generate(client, ready).WaitAsync(Promptly));

        Assert.Equal(expected, ready.Count);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(7, 3)]
    [InlineData(8, 3)]
    [InlineData(14, 6)]
    public async Task Cancelling_a_silent_model_leaves_the_questions_that_were_ready(int good, int expected)
    {
        using var cancel = new CancellationTokenSource();
        var silent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new List<Question>();
        var client = WritingFor(good, () =>
        {
            silent.SetResult();
            return new TaskCompletionSource<HttpResponseMessage>().Task;
        });
        var writing = Generate(client, ready, cancel.Token);
        await silent.Task.WaitAsync(Promptly);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writing.WaitAsync(Promptly));
        Assert.Equal(expected, ready.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData((HttpStatusCode)599)]
    public async Task An_error_status_sets_the_status_code(HttpStatusCode code)
    {
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Complete(Answering("no", code)));

        Assert.Equal(code, failure.StatusCode);
        Assert.Equal($"Ollama answered {(int)code}: no", failure.Message);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("web")]
    [InlineData("io")]
    [InlineData("disposed")]
    [InlineData("other")]
    public async Task A_connection_failure_has_no_status_code(string kind)
    {
        var client = Client((_, _) => Task.FromException<HttpResponseMessage>(
            kind == "refused" ? new HttpRequestException("refused") : Foreign(kind)));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Complete(client));

        Assert.Null(failure.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_reply_that_breaks_midway_has_no_status_code(HttpStatusCode code)
    {
        var body = new BadStream("""{"message":""", new IOException("unexpected end of stream"));
        var client = Client((_, _) => Task.FromResult(Reply(new StreamContent(body), code)));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Complete(client).WaitAsync(Promptly));

        Assert.Null(failure.StatusCode);
    }

    [Fact]
    public async Task A_model_without_a_name_is_no_model()
    {
        var status = await Answering("""{"models":[{}]}""").GetStatusAsync();

        Assert.Empty(status.Models);
    }
}
