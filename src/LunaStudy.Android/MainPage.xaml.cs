using LunaStudy.UI;

namespace LunaStudy.Droid;

public partial class MainPage : ContentPage
{
    private readonly BackButton back;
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
    }

    protected override bool OnBackButtonPressed() => back.Press() || base.OnBackButtonPressed();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true;
        await Task.Delay(TimeSpan.FromSeconds(4));
        await Intro.FadeToAsync(0, 300);
        Intro.IsVisible = false;
    }
}
