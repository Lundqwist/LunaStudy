namespace LunaStudy.Core;

/// <summary>Finds an installed Ollama.</summary>
public static class OllamaInstall
{
    /// <summary>Returns the program that starts Ollama, or null if it is not found.</summary>
    /// <param name="localAppData">The user's local application data folder.</param>
    /// <param name="pathVariable">The value of the PATH variable.</param>
    public static string? Find(string? localAppData, string? pathVariable)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var folder = Path.Combine(localAppData, "Programs", "Ollama");
            candidates.Add(Path.Combine(folder, "ollama app.exe"));
            candidates.Add(Path.Combine(folder, "ollama.exe"));
        }
        foreach (var entry in (pathVariable ?? "").Split(Path.PathSeparator))
        {
            var folder = entry.Trim().Trim('"');
            // A relative entry would depend on the folder the app was started from.
            if (Path.IsPathFullyQualified(folder)) candidates.Add(Path.Combine(folder, "ollama.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }
}
