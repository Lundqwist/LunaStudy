namespace LunaStudy.Droid;

public sealed class App : Application
{
    private readonly IServiceProvider services;

    public App(IServiceProvider services)
    {
        this.services = services;
        // The screens are dark whatever the tablet is set to.
        UserAppTheme = AppTheme.Dark;
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(services.GetRequiredService<MainPage>());
}
