namespace LunaStudy.UI;

public sealed record PickedFile(string Name, byte[] Data);

/// <summary>What the screens need from the device they run on. Each app has its own.</summary>
public interface IDevice
{
    Task<PickedFile?> PickResearchAsync();   // null when cancelled
    Task OpenLinkAsync(string url);
}
