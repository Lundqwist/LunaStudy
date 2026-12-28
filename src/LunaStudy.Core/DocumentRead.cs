namespace LunaStudy.Core;

/// <summary>Reads a file that others have made, where a fault in it must not take the app with it.</summary>
internal static class DocumentRead
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    /// <summary>More than usual, since some files nest their parts very deeply.</summary>
    private const int StackBytes = 16 * 1024 * 1024;

    /// <param name="read">Does the reading. It should stop when its token is cancelled.</param>
    /// <param name="damaged">The problem to show if the reading fails.</param>
    public static SourceResult Run(string origin, string damaged, Func<CancellationToken, SourceResult> read)
    {
        SourceResult? result = null;
        using var finished = new ManualResetEventSlim();
        var stop = new CancellationTokenSource();
        var thread = new Thread(() =>
        {
            try
            {
                result = read(stop.Token);
            }
            // Libraries throw all kinds of exceptions for a damaged file, and each means the same here.
            catch (Exception)
            {
                result = new SourceResult(origin, null, damaged);
            }
            finally
            {
                // Gone if the wait has given up.
                try { finished.Set(); }
                catch (ObjectDisposedException) { }
            }
        }, StackBytes)
        { IsBackground = true };
        thread.Start();
        if (finished.Wait(Patience)) return result!;
        // A library that is stuck cannot be stopped, only left behind.
        stop.Cancel();
        return new SourceResult(origin, null, "It takes too long to read.");
    }
}
