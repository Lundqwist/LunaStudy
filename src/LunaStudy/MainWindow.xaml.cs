using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LunaStudy.Core;
using LunaStudy.UI;
using Microsoft.Extensions.DependencyInjection;

namespace LunaStudy;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // LUNASTUDY_DATA lets a test run use its own folder instead of the real progress.
        var data = Environment.GetEnvironmentVariable("LUNASTUDY_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LunaStudy");

        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
        services.AddSingleton<IDevice, WindowsDevice>();
        services.AddSingleton<BackButton>();
        services.AddSingleton(new ProgressStore(Path.Combine(data, "progress.json")));
        services.AddSingleton(new PackLibrary(
            Path.Combine(AppContext.BaseDirectory, "research"), Path.Combine(data, "research")));
        services.AddSingleton(new OllamaClient(new HttpClient
        {
            BaseAddress = new Uri(Environment.GetEnvironmentVariable("LUNASTUDY_OLLAMA") ?? "http://127.0.0.1:11434/"),
            Timeout = TimeSpan.FromMinutes(5),
        }));
        services.AddSingleton(new QuestionJobStore(Path.Combine(data, "question-job.json")));
        services.AddSingleton<QuestionRun>();
        var drawer = new WindowsPdfDrawer();
        services.AddSingleton<IPdfDrawer>(drawer);
        services.AddSingleton(new WebPages(drawer: drawer));
        services.AddSingleton<ResearchDraft>();
        View.Services = services.BuildServiceProvider();

        // Keep the browser's cache out of the program folder, which may be read-only.
        View.BlazorWebViewInitializing += (_, e) => e.UserDataFolder = Path.Combine(data, "WebView2");

        SourceInitialized += (_, _) => UseDarkTitleBar();
    }

    private void UseDarkTitleBar()
    {
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
