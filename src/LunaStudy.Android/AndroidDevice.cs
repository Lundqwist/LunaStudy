using LunaStudy.Core;
using LunaStudy.UI;

namespace LunaStudy.Droid;

public sealed class AndroidDevice : IDevice
{
    private const string NotSaved = "The file could not be saved. Check that there is room and that you may save there.";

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

    public async Task<IReadOnlyList<PickedFile>> PickSourcesAsync()
    {
        try
        {
            var files = (await FilePicker.Default.PickMultipleAsync())?.OfType<FileResult>().ToList() ?? [];
            // Not on the screen's thread, so that large files do not freeze it.
            return await Task.Run(async () =>
            {
                var picked = new List<PickedFile>();
                foreach (var file in files) picked.Add(new PickedFile(file.FileName, await ReadOrNothingAsync(file)));
                return picked;
            });
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("The files could not be read.", e);
        }
    }

    private static async Task<byte[]> ReadOrNothingAsync(FileResult file)
    {
        try
        {
            using var stream = await file.OpenReadAsync();
            var data = new MemoryStream();
            await stream.CopyToAsync(data);
            return data.ToArray();
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public async Task<string?> SaveFileAsync(string suggestedName, byte[] data)
    {
        var name = PackFile.SafeFileName(suggestedName);
        if (Platform.CurrentActivity is not MainActivity activity) throw new IOException(NotSaved);
        KeepForRestart(data);
        try
        {
            // Not back on the screen's thread, so that a large file is not written on it.
            var place = await activity.CreateDocumentAsync(name, MimeType(name)).ConfigureAwait(false);
            if (place is null) return null;
            Write(place, data);
            return DisplayName(place) ?? name;
        }
        catch (Java.Lang.Exception e)
        {
            throw new IOException(NotSaved, e);
        }
        finally
        {
            File.Delete(Kept);
        }
    }

    /// <summary>Writes the file when its place was picked after Android had ended the app. Nobody waits for it then.</summary>
    internal static async Task SaveAfterRestartAsync(Android.Net.Uri? place)
    {
        try
        {
            if (place is not null)
            {
                if (!File.Exists(Kept)) throw new IOException(NotSaved);
                await Task.Run(() => Write(place, File.ReadAllBytes(Kept)));
            }
            File.Delete(Kept);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Android.Widget.Toast.MakeText(Android.App.Application.Context, NotSaved, Android.Widget.ToastLength.Long)!.Show();
        }
    }

    /// <summary>A copy of what is being saved, in case Android ends the app while the user picks the place.</summary>
    private static string Kept => Path.Combine(FileSystem.CacheDirectory, "unsaved");

    private static void KeepForRestart(byte[] data)
    {
        try
        {
            File.WriteAllBytes(Kept, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Saving may still work, elsewhere. A half copy must not be taken for the file.
            File.Delete(Kept);
        }
    }

    private static void Write(Android.Net.Uri place, byte[] data)
    {
        try
        {
            // "t" empties a file that is being replaced.
            using var stream = Android.App.Application.Context.ContentResolver!.OpenOutputStream(place, "wt")
                ?? throw new IOException(NotSaved);
            new MemoryStream(data).CopyTo(stream);
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            throw new IOException(NotSaved, e);
        }
    }

    /// <summary>The name the file got, which the user may have changed. Null if the place does not tell.</summary>
    private static string? DisplayName(Android.Net.Uri place)
    {
        try
        {
            using var found = Android.App.Application.Context.ContentResolver!.Query(
                place, [Android.Provider.IOpenableColumns.DisplayName], null, null, null);
            return found?.MoveToFirst() == true ? found.GetString(0) : null;
        }
        catch (Java.Lang.Exception)
        {
            // The file is saved all the same.
            return null;
        }
    }

    // The type Android itself gives the ending, or it may add another ending to the name.
    private static string MimeType(string name) =>
        Android.Webkit.MimeTypeMap.Singleton!.GetMimeTypeFromExtension(Path.GetExtension(name).TrimStart('.').ToLowerInvariant())
        ?? "application/octet-stream";

    public Task OpenLinkAsync(string url) => Launcher.Default.OpenAsync(url);

    public void KeepScreenAwake(bool on) => MainThread.BeginInvokeOnMainThread(() =>
    {
        var window = Platform.CurrentActivity?.Window;
        if (on) window?.AddFlags(Android.Views.WindowManagerFlags.KeepScreenOn);
        else window?.ClearFlags(Android.Views.WindowManagerFlags.KeepScreenOn);
    });

    // An app cannot see what another has installed or start it. An answer from Ollama is the check.
    public bool? OllamaInstalled => null;

    public bool CanInstallOllama => false;

    public Task<bool> StartOllamaAsync() => Task.FromResult(false);
}
