using LunaStudy.UI;

namespace LunaStudy.Droid;

public sealed class AndroidDevice : IDevice
{
    public async Task<PickedFile?> PickResearchAsync()
    {
        try
        {
            // Every file is offered, as Android often does not know ".md". The import refuses the wrong ones.
            if (await FilePicker.Default.PickAsync() is not { } file) return null;
            using var stream = await file.OpenReadAsync();
            var data = new MemoryStream();
            await stream.CopyToAsync(data);
            return new PickedFile(file.FileName, data.ToArray());
        }
        catch (Java.Lang.Exception e)
        {
            // The screen shows the message of this kind as it is.
            throw new InvalidDataException("The file could not be read.", e);
        }
    }

    public Task OpenLinkAsync(string url) => Launcher.Default.OpenAsync(url);

    // An app cannot see what another has installed or start it. An answer from Ollama is the check.
    public bool? OllamaInstalled => null;

    public bool CanInstallOllama => false;

    public Task<bool> StartOllamaAsync() => Task.FromResult(false);
}
