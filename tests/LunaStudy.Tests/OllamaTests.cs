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
}
