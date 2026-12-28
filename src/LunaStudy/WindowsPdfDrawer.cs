using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using LunaStudy.Core;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LunaStudy;

/// <summary>Draws PDF pages with what Windows has for it. Not to be used on the screen's thread, since it waits.
/// </summary>
internal sealed class WindowsPdfDrawer : IPdfDrawer
{
    public IPdfPages? Open(byte[] data, CancellationToken cancel)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            stream.WriteAsync(data.AsBuffer()).AsTask(cancel).GetAwaiter().GetResult();
            stream.Seek(0);
            return new Pages(PdfDocument.LoadFromStreamAsync(stream).AsTask(cancel).GetAwaiter().GetResult(), stream);
        }
        // Damaged, protected by a password, or of a kind that Windows does not read.
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            stream.Dispose();
            return null;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private sealed class Pages(PdfDocument document, InMemoryRandomAccessStream stream) : IPdfPages
    {
        public byte[]? Png(int number, PagePart part, int width, CancellationToken cancel)
        {
            try
            {
                using var page = document.GetPage((uint)(number - 1));
                var size = page.Size;
                var options = new PdfPageRenderOptions
                {
                    SourceRect = new Rect(part.Left * size.Width, part.Top * size.Height,
                        part.Width * size.Width, part.Height * size.Height),
                    DestinationWidth = (uint)width,
                };
                using var drawn = new InMemoryRandomAccessStream();
                page.RenderToStreamAsync(drawn, options).AsTask(cancel).GetAwaiter().GetResult();
                var png = new byte[drawn.Size];
                drawn.Seek(0);
                drawn.ReadAsync(png.AsBuffer(), (uint)png.Length, InputStreamOptions.None).AsTask(cancel)
                    .GetAwaiter().GetResult();
                // A picture of one colour takes very few bytes, so only a small one is looked at.
                return png.Length < 20_000 && OneColour(drawn, cancel) ? [] : png;
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                return null;
            }
        }

        private static bool OneColour(InMemoryRandomAccessStream png, CancellationToken cancel)
        {
            png.Seek(0);
            var decoder = BitmapDecoder.CreateAsync(png).AsTask(cancel).GetAwaiter().GetResult();
            var pixels = decoder.GetPixelDataAsync().AsTask(cancel).GetAwaiter().GetResult().DetachPixelData();
            for (var i = 4; i < pixels.Length; i++)
                if (Math.Abs(pixels[i] - pixels[i % 4]) > 8)
                    return false;
            return true;
        }

        public void Dispose() => stream.Dispose();
    }
}
