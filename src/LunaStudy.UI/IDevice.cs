namespace LunaStudy.UI;

public sealed record PickedFile(string Name, byte[] Data);

/// <summary>What the screens need from the device they run on. Each app has its own.</summary>
public interface IDevice
{
    /// <summary>Whether research and question-making belong on this device. If not, it is only for taking tests:
    /// Ollama is never looked for, and nothing about it is shown.</summary>
    bool MakesQuestions { get; }

    Task<PickedFile?> PickResearchAsync();   // null when cancelled
    /// <summary>Lets the user pick files to make research from. Empty when cancelled. A file that could not be read
    /// has no data. Throws <see cref="InvalidDataException"/>, with a message to show, if none can be picked.</summary>
    Task<IReadOnlyList<PickedFile>> PickSourcesAsync();
    /// <summary>Asks the user where to save <paramref name="data"/>. The chosen file name, or null when
    /// cancelled. Throws <see cref="IOException"/>, with a message to show, if it cannot be written.</summary>
    Task<string?> SaveFileAsync(string suggestedName, byte[] data);
    Task OpenLinkAsync(string url);
    /// <summary>Keeps the screen on, or lets it turn off as usual again.</summary>
    void KeepScreenAwake(bool on);

    /// <summary>Null if the device cannot tell.</summary>
    bool? OllamaInstalled { get; }
    /// <summary>Starts an installed Ollama. False if it could not be started.</summary>
    Task<bool> StartOllamaAsync();
}
