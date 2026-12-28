using System.Text.RegularExpressions;

namespace LunaStudy.Core;

/// <summary>Reads a file that others have made, where a fault in it must not take the app with it.</summary>
internal static partial class DocumentRead
{
    [GeneratedRegex(@"^(?=#{1,6}(\s|$))", RegexOptions.Multiline)]
    private static partial Regex LikeHeading();

    /// <summary>Text with a "\" before what would be taken for a heading, such as "# of planets".</summary>
    public static string NotHeading(string text) => LikeHeading().Replace(text, @"\");

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    /// <summary>More than usual, since some files nest their parts very deeply.</summary>
    private const int StackBytes = 16 * 1024 * 1024;

    /// <param name="read">Does the reading. It should stop when its token is cancelled.</param>
    /// <param name="damaged">The problem to show if the reading fails.</param>
    /// <param name="cancel">Stops the waiting, and the reading as soon as it looks.</param>
    /// <exception cref="OperationCanceledException">It was cancelled.</exception>
    public static SourceResult Run(string origin, string damaged, Func<CancellationToken, SourceResult> read,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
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
        try
        {
            if (finished.Wait(Patience, cancel)) return result!;
        }
        catch (OperationCanceledException)
        {
            stop.Cancel();
            throw;
        }
        // A library that is stuck cannot be stopped, only left behind.
        stop.Cancel();
        return new SourceResult(origin, null, "It takes too long to read.");
    }
}
