using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LunaStudy.Core;

public enum OllamaState { NotFound, NotRunning, NoModel, Ready }

public sealed record OllamaStatus(bool Running, IReadOnlyList<string> Models)
{
    /// <param name="installed">Whether Ollama is installed here, or null if the device cannot tell. It only
    /// matters when Ollama does not answer.</param>
    public OllamaState State(bool? installed) =>
        !Running ? (installed == true ? OllamaState.NotRunning : OllamaState.NotFound)
        : Models.Count == 0 ? OllamaState.NoModel
        : OllamaState.Ready;

    /// <summary>The wanted model if it is installed, otherwise the suggested one, otherwise any. Empty if there
    /// is none.</summary>
    public string Choose(string wanted) =>
        Models.Contains(wanted) ? wanted
        : Models.Contains(OllamaClient.SuggestedModel) ? OllamaClient.SuggestedModel
        : Models.FirstOrDefault() ?? "";
}

public interface ILanguageModel
{
    /// <summary>Returns the model's reply as JSON that follows <paramref name="schema"/>.</summary>
    Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel);

    /// <summary>The same, with images given to the model.</summary>
    /// <param name="images">The image files as they are.</param>
    /// <param name="model">The model to ask, or null for the chosen one.</param>
    Task<string> CompleteAsync(string system, string prompt, object schema, double temperature,
        IReadOnlyList<byte[]> images, string? model, CancellationToken cancel) =>
        images.Count == 0 && model is null
            ? CompleteAsync(system, prompt, schema, temperature, cancel)
            : throw new NotSupportedException("This model takes text only.");

    /// <summary>The model to give images to, or null if there is none that can see them.</summary>
    Task<string?> ImageModelAsync(CancellationToken cancel) => Task.FromResult<string?>(null);

    /// <summary>Whether it answers at all, so that no model for images is told from no answer.</summary>
    Task<bool> AnswersAsync(CancellationToken cancel) => Task.FromResult(true);
}

/// <summary>Talks to Ollama on this computer, so the notes and questions given to it stay there.</summary>
public sealed class OllamaClient(HttpClient http) : ILanguageModel
{
    public const string DownloadUrl = "https://ollama.com/download";
    public const string SuggestedModel = "qwen3:14b";
    public const string SmallModel = "qwen3:8b";

    /// <summary>Whether each model can see images, as far as Ollama has told.</summary>
    private ConcurrentDictionary<string, bool> sees = new();

    public string Model { get; set; } = "";

    /// <summary>A client of its own for one model, which later choices on this one do not change.</summary>
    public OllamaClient For(string model) => new(http) { Model = model, sees = sees };

    /// <summary>Asks which models there are. What they can do is then asked anew too.</summary>
    public Task<OllamaStatus> GetStatusAsync(CancellationToken cancel = default)
    {
        sees.Clear();
        return ListAsync(cancel);
    }

    /// <summary>The chosen model if it can see images, otherwise the first installed one that can, otherwise
    /// null.</summary>
    public async Task<string?> ImageModelAsync(CancellationToken cancel = default)
    {
        // Only listed models are picked from, so never one that runs somewhere else.
        var models = (await ListAsync(cancel)).Models;
        // A copy, since a new check may clear the answers while the models are being asked.
        var known = new ConcurrentDictionary<string, bool>(sees);
        await Parallel.ForEachAsync(models.Where(m => !known.ContainsKey(m)).ToList(),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel },
            async (model, t) =>
            {
                // No answer is not remembered, so that it is asked again later.
                if (await AskSeesAsync(model, t) is { } answer) known[model] = sees[model] = answer;
            });
        bool Sees(string model) => known.GetValueOrDefault(model);
        return models.Contains(Model) && Sees(Model) ? Model : models.FirstOrDefault(Sees);
    }

    public async Task<bool> AnswersAsync(CancellationToken cancel = default) => (await ListAsync(cancel)).Running;

    private async Task<bool?> AskSeesAsync(string model, CancellationToken cancel)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var show = await CallAsync(async t =>
            {
                using var response = await http.PostAsJsonAsync("api/show", new { model }, t);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<Show>(t);
            }, timeout.Token);
            // An older Ollama gives no list.
            return show is null ? null : show.Capabilities?.Contains("vision") == true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException && !cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<OllamaStatus> ListAsync(CancellationToken cancel)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var tags = await CallAsync(t => http.GetFromJsonAsync<Tags>("api/tags", t), timeout.Token);
            // A model that runs somewhere else would be sent the notes.
            var models = tags?.Models?.Where(m => m is { RemoteHost: null or "", RemoteModel: null or "" }
                    && m.Name?.EndsWith("cloud", StringComparison.OrdinalIgnoreCase) != true)
                .Select(m => m?.Name).OfType<string>()
                .Where(n => !n.Contains("embed", StringComparison.OrdinalIgnoreCase))
                .Order().ToList() ?? [];
            return new OllamaStatus(true, models);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException && !cancel.IsCancellationRequested)
        {
            return new OllamaStatus(false, []);
        }
    }

    public Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel) =>
        CompleteAsync(system, prompt, schema, temperature, [], null, cancel);

    public async Task<string> CompleteAsync(string system, string prompt, object schema, double temperature,
        IReadOnlyList<byte[]> images, string? model, CancellationToken cancel)
    {
        // Ollama takes images as base64 text, which is how bytes are written. A text question has no list.
        object user = images.Count == 0
            ? new { role = "user", content = prompt }
            : new { role = "user", content = prompt, images };
        var request = new
        {
            model = model ?? Model,
            stream = false,
            think = false,
            format = schema,
            options = new { temperature, num_ctx = 8192 },
            messages = new object[]
            {
                new { role = "system", content = system },
                user,
            },
        };
        return await CallAsync(async t =>
        {
            using var response = await http.PostAsJsonAsync("api/chat", request, t);
            if (!response.IsSuccessStatusCode)
                // The status code tells the screen that this message is ours and can be shown.
                throw new HttpRequestException(
                    $"Ollama answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(t)}",
                    null, response.StatusCode);
            var chat = await response.Content.ReadFromJsonAsync<Chat>(t);
            return chat?.Message.Content ?? "";
        }, cancel);
    }

    /// <summary>Every call goes through here, so that it only fails with what .NET promises: an
    /// <see cref="OperationCanceledException"/> when cancelled, otherwise an <see cref="HttpRequestException"/>
    /// (or a <see cref="JsonException"/> for a reply that cannot be read). Some platforms throw their own.</summary>
    private static async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancel)
    {
        try
        {
            // Android goes on reading a reply after it is cancelled, so the wait is ended here too.
            return await call(cancel).WaitAsync(cancel);
        }
        catch (Exception e) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException("The call to Ollama was cancelled.", e, cancel);
        }
        // An IOException inside means the connection broke during the reply, told in words only a developer knows.
        catch (Exception e) when (e is not (JsonException or HttpRequestException { InnerException: not IOException }))
        {
            throw new HttpRequestException("The connection to Ollama failed.", e);
        }
    }

    private sealed record Tags([property: JsonPropertyName("models")] List<Tag?>? Models);
    private sealed record Tag(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("remote_host")] string? RemoteHost = null,
        [property: JsonPropertyName("remote_model")] string? RemoteModel = null);
    private sealed record Show([property: JsonPropertyName("capabilities")] List<string?>? Capabilities);
    private sealed record Chat([property: JsonPropertyName("message")] Message Message);
    private sealed record Message([property: JsonPropertyName("content")] string Content);
}
