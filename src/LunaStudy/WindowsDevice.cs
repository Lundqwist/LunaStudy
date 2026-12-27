using System.Diagnostics;
using System.IO;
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
}
