namespace LunaStudy.Core;

/// <summary>Draws parts of the pages of PDF files, which only some systems can. Without one, graphs and drawings made
/// of lines are only told of.</summary>
public interface IPdfDrawer
{
    /// <summary>How long all the drawing for one file may take.</summary>
    TimeSpan Time => TimeSpan.FromSeconds(60);

    /// <summary>The file, ready to be drawn, or null if it cannot be. The data is not trusted.</summary>
    IPdfPages? Open(byte[] data, CancellationToken cancel);
}

/// <summary>A PDF file that is being drawn. Used by one thread at a time.</summary>
public interface IPdfPages : IDisposable
{
    /// <summary>A part of a page as a PNG on white, empty if there is only one colour there, or null if it cannot be
    /// drawn.</summary>
    /// <param name="page">From 1.</param>
    /// <param name="part">The part, of the page as it is shown.</param>
    /// <param name="width">The width of the picture in pixels.</param>
    byte[]? Png(int page, PagePart part, int width, CancellationToken cancel);
}

/// <summary>A rectangle of a page, in parts of its width and height from the top left corner.</summary>
public readonly record struct PagePart(double Left, double Top, double Width, double Height);
