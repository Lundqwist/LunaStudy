using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Window;
using System.Runtime.Versioning;

namespace LunaStudy.Droid;

// Turning the tablet or attaching a keyboard does not restart the screens, so the place in a session is kept.
[Activity(Theme = "@style/LunaStudy.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.FontScale)]
public class MainActivity : MauiAppCompatActivity
{
    private static TaskCompletionSource startScreenGone = new();

    /// <summary>Done when the system's start screen no longer covers the app. Android 12 and later tell.</summary>
    public static Task StartScreenGone => startScreenGone.Task;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        startScreenGone = new();
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
            SplashScreen.SetOnExitAnimationListener(new StartScreenExit());
        else
            startScreenGone.SetResult();

        base.OnCreate(savedInstanceState);
        var navy = Android.Graphics.Color.ParseColor("#081428");
        // Without effect from Android 15, where the bars are clear and the page's own navy shows behind them.
#pragma warning disable CA1422
        Window!.SetStatusBarColor(navy);
        Window.SetNavigationBarColor(navy);
#pragma warning restore CA1422
    }

    /// <summary>Removes the start screen at once, instead of the system's own way out of it.</summary>
    [SupportedOSPlatform("android31.0")]
    private sealed class StartScreenExit : Java.Lang.Object, ISplashScreenOnExitAnimationListener
    {
        public void OnSplashScreenExit(SplashScreenView view)
        {
            view.Remove();
            startScreenGone.TrySetResult();
        }
    }
}
