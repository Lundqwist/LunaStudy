using LunaStudy.UI;

namespace LunaStudy.Droid;

public partial class MainPage : ContentPage
{
    private readonly BackButton back;
    private readonly TaskCompletionSource emblemDrawn = new();
    private bool started;

    public MainPage(BackButton back)
    {
        InitializeComponent();
        this.back = back;
        // The screens of a window that was closed no longer answer.
        back.Clear();

        Intro.SizeChanged += (_, _) =>
        {
            if (Intro.Width <= 0) return;
            var width = Math.Min(Intro.Width, 768);
            Emblem.WidthRequest = width;
            Emblem.HeightRequest = width * 572 / 1024;
        };
        Emblem.SizeChanged += (_, _) => ShowEmblem();
    }

    private void ShowEmblem()
    {
        if (Emblem.Width <= 0 || Emblem.Opacity > 0) return;
        var view = (Android.Views.View)Emblem.Handler!.PlatformView!;
        view.ViewTreeObserver!.RegisterFrameCommitCallback(new Java.Lang.Runnable(() => emblemDrawn.TrySetResult()));
        Emblem.Opacity = 1;
    }

    protected override bool OnBackButtonPressed() => back.Press() || base.OnBackButtonPressed();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true;
        // The 4 seconds count from when the emblem is on screen: drawn, and no longer behind the system's start
        // screen. Not every start has one, so that is not waited for long.
        await emblemDrawn.Task;
        await Task.WhenAny(MainActivity.StartScreenGone, Task.Delay(TimeSpan.FromSeconds(2)));
        await Task.Delay(TimeSpan.FromSeconds(4));
        await Intro.FadeToAsync(0, 300);
        Intro.IsVisible = false;
    }
}
