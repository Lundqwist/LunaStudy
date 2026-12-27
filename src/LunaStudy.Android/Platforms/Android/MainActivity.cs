using Android.App;
using Android.Content.PM;
using Android.OS;

namespace LunaStudy.Droid;

// Turning the tablet or attaching a keyboard does not restart the screens, so the place in a session is kept.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.FontScale)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var navy = Android.Graphics.Color.ParseColor("#081428");
        // Without effect from Android 15, where the bars are clear and the page's own navy shows behind them.
#pragma warning disable CA1422
        Window!.SetStatusBarColor(navy);
        Window.SetNavigationBarColor(navy);
#pragma warning restore CA1422
    }
}
