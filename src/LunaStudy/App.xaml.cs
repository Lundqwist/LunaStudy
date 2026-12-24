using System.Configuration;
using System.Data;
using System.Windows;

namespace LunaStudy;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var splash = new SplashScreen("Assets/splash.png");
        splash.Show(autoClose: false);
        await Task.Delay(TimeSpan.FromSeconds(4));
        MainWindow = new MainWindow();
        MainWindow.Show();
        splash.Close(TimeSpan.FromMilliseconds(300));
    }
}

