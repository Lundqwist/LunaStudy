using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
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

    public async Task<IReadOnlyList<PickedFile>> PickSourcesAsync()
    {
        // Images too, for the web pages and Markdown files that show them.
        var types = string.Join(";", FileText.Endings.Concat(PackFile.ImageEndings).Select(ending => "*" + ending));
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = $"Text, web pages, PDF, Word and images ({types})|{types}|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return [];
        var paths = dialog.FileNames;
        // Not on the screen's thread, so that large files do not freeze it.
        return await Task.Run(() => paths.Select(path => new PickedFile(Path.GetFileName(path), ReadOrNothing(path))).ToList());
    }

    private static byte[] ReadOrNothing(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public Task<string?> SaveFileAsync(string suggestedName, byte[] data)
    {
        var name = PackFile.SafeFileName(suggestedName);
        var ending = Path.GetExtension(name);
        var dialog = new SaveFileDialog
        {
            FileName = name,
            DefaultExt = ending,
            Filter = $"Research files (*{ending})|*{ending}",
        };
        if (dialog.ShowDialog() != true) return Task.FromResult<string?>(null);
        try
        {
            File.WriteAllBytes(dialog.FileName, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The file could not be saved. Check that there is room and that you may save there.", e);
        }
        return Task.FromResult<string?>(Path.GetFileName(dialog.FileName));
    }

    public Task OpenLinkAsync(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public void KeepScreenAwake(bool on)
    {
        // The setting belongs to the thread that made it, so it is always made and undone on the same one.
        const uint Continuous = 0x80000000, SystemRequired = 0x1, DisplayRequired = 0x2;
        Application.Current.Dispatcher.Invoke(() =>
            SetThreadExecutionState(on ? Continuous | SystemRequired | DisplayRequired : Continuous));
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);

    public bool? OllamaInstalled => FindOllama() is not null;

    public bool MakesQuestions => true;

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
