using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LunaStudy.Core;

public sealed record OllamaStatus(bool Running, IReadOnlyList<string> Models);

public interface ILanguageModel
{
    /// <summary>Returns the model's reply as JSON that follows <paramref name="schema"/>.</summary>
    Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel);
}

/// <summary>Talks to Ollama on this computer. Nothing leaves the machine.</summary>
public sealed class OllamaClient(HttpClient http) : ILanguageModel
{
    public const string DownloadUrl = "https://ollama.com/download";
    public const string SuggestedModel = "qwen3:14b";
    public const string SmallModel = "qwen3:8b";

    public string Model { get; set; } = "";

    public async Task<OllamaStatus> GetStatusAsync(CancellationToken cancel = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var tags = await http.GetFromJsonAsync<Tags>("api/tags", timeout.Token);
            var models = tags?.Models.Select(m => m.Name)
                .Where(n => !n.Contains("embed", StringComparison.OrdinalIgnoreCase))
                .Order().ToList() ?? [];
            return new OllamaStatus(true, models);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !cancel.IsCancellationRequested)
        {
            return new OllamaStatus(false, []);
        }
    }

    public async Task<string> CompleteAsync(string system, string prompt, object schema, double temperature, CancellationToken cancel)
    {
        var request = new
        {
            model = Model,
            stream = false,
            think = false,
            format = schema,
            options = new { temperature, num_ctx = 8192 },
            messages = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = prompt },
            },
        };
        using var response = await http.PostAsJsonAsync("api/chat", request, cancel);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Ollama answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(cancel)}");
        var chat = await response.Content.ReadFromJsonAsync<Chat>(cancel);
        return chat?.Message.Content ?? "";
    }

    private sealed record Tags([property: JsonPropertyName("models")] List<Tag> Models);
    private sealed record Tag([property: JsonPropertyName("name")] string Name);
    private sealed record Chat([property: JsonPropertyName("message")] Message Message);
    private sealed record Message([property: JsonPropertyName("content")] string Content);
}
