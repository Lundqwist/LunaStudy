using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using LunaStudy.Core;
using LunaStudy.UI;
using Microsoft.Win32;

namespace LunaStudy;

public sealed class WindowsDevice : IDevice
{
    public Task<PickedFile?> PickResearchAsync()
    {
        var dialog = new OpenFileDialog { Filter = "Research files (*.md;*.zip)|*.md;*.zip" };
        var picked = dialog.ShowDialog() == true
            ? new PickedFile(Path.GetFileName(dialog.FileName), File.ReadAllBytes(dialog.FileName))
            : null;
        return Task.FromResult(picked);
    }

    public Task OpenLinkAsync(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public bool? OllamaInstalled => FindOllama() is not null;

    public bool CanInstallOllama => true;

    public Task<bool> StartOllamaAsync()
    {
        if (FindOllama() is not { } program) return Task.FromResult(false);
        // "ollama app.exe" starts the server by itself. "ollama.exe" has to be told to, and gets no console window.
        var start = Path.GetFileName(program).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo(program, "serve") { CreateNoWindow = true }
            : new ProcessStartInfo(program) { UseShellExecute = true };
        try
        {
            using var process = Process.Start(start);
            return Task.FromResult(true);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return Task.FromResult(false);
        }
    }

    private static string? FindOllama() => OllamaInstall.Find(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("PATH"));
}
