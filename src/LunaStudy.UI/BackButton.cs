namespace LunaStudy.UI;

/// <summary>The device's back button, for the apps that have one. The screens say what it does on them.</summary>
public sealed class BackButton
{
    private readonly List<Func<bool>> handlers = [];

    public void Add(Func<bool> handler) => handlers.Add(handler);

    public void Remove(Func<bool> handler) => handlers.Remove(handler);

    public void Clear() => handlers.Clear();

    /// <summary>Asks the newest first. False if none had anything to close, so the app can be left.</summary>
    public bool Press() => Enumerable.Reverse(handlers).Any(handler => handler());
}
