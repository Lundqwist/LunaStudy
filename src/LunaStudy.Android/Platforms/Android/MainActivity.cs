using Android.App;
using Android.Content;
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

    private const int CreateDocumentRequest = 1001;

    // Static, so that the answer reaches the caller also if Android has made a new activity meanwhile.
    private static TaskCompletionSource<Android.Net.Uri?>? documentPicked;

    // Whether this activity, or the one it replaced, has the screen open. There can be a second activity on top.
    private const string SavingKey = "saving";
    private bool saving;

    /// <summary>Opens the system's screen for saving a new file. The place picked, or null when cancelled.</summary>
    public Task<Android.Net.Uri?> CreateDocumentAsync(string name, string mimeType)
    {
        // Nobody is left waiting for an earlier screen.
        documentPicked?.TrySetResult(null);
        documentPicked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        intent.PutExtra(Intent.ExtraTitle, name);
        StartActivityForResult(intent, CreateDocumentRequest);
        saving = true;
        return documentPicked.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != CreateDocumentRequest) return;
        saving = false;
        var place = resultCode == Result.Ok ? data?.Data : null;
        if (documentPicked is { } waiting)
            waiting.TrySetResult(place);
        // Android ended the app while the screen was open, and has now started it again.
        else
            _ = AndroidDevice.SaveAfterRestartAsync(place);
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(SavingKey, saving);
    }

    protected override void OnDestroy()
    {
        // The app is closing with the screen still open.
        if (IsFinishing && saving) documentPicked?.TrySetResult(null);
        // With no screen left, a run of question making would go on unseen. What it has made is saved.
        if (IsFinishing) IPlatformApplication.Current?.Services.GetService<LunaStudy.Core.QuestionRun>()?.Stop();
        base.OnDestroy();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        startScreenGone = new();
        saving = savedInstanceState?.GetBoolean(SavingKey) ?? false;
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
