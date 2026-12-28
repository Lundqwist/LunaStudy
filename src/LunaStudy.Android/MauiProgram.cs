using LunaStudy.Core;
using LunaStudy.UI;

namespace LunaStudy.Droid;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        var data = FileSystem.AppDataDirectory;
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton<IDevice, AndroidDevice>();
        builder.Services.AddSingleton<BackButton>();
        builder.Services.AddSingleton(new ProgressStore(Path.Combine(data, "progress.json")));
        builder.Services.AddSingleton(new PackLibrary(
            CopyShippedResearch(Path.Combine(data, "builtin")), Path.Combine(data, "research")));
        builder.Services.AddSingleton(new OllamaClient(new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:11434/"),
            Timeout = TimeSpan.FromMinutes(5),
        }));
        builder.Services.AddSingleton(new QuestionJobStore(Path.Combine(data, "question-job.json")));
        builder.Services.AddSingleton<QuestionRun>();
        builder.Services.AddSingleton(new WebPages());
        builder.Services.AddSingleton<ResearchDraft>();
        builder.Services.AddTransient<MainPage>();
        return builder.Build();
    }

    /// <summary>The research files shipped with the app are inside the APK, and the library reads folders. They
    /// are copied out at every start, so that an update replaces them.</summary>
    private static string CopyShippedResearch(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var assets = Android.App.Application.Context.Assets!;
        foreach (var name in assets.List("research") ?? [])
        {
            using var from = assets.Open($"research/{name}");
            using var to = File.Create(Path.Combine(folder, name));
            from.CopyTo(to);
        }
        return folder;
    }
}
