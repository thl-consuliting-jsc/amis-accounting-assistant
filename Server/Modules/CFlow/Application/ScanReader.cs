using PDFtoImage;
using SkiaSharp;
using Tesseract;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public static class ScanReader
{
    private static readonly SemaphoreSlim Gate = new(1);
    public static async Task<string> ReadAsync(byte[] bytes, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        await Gate.WaitAsync(ct);
        try
        {
            var pages = Conversion.GetPageCount(bytes);
            if (pages > 12) throw new InvalidDataException("PDF quá 12 trang.");
            using var engine = new TesseractEngine(Path.Combine(AppContext.BaseDirectory, "tessdata"), "vie", EngineMode.LstmOnly);
            var result = new System.Text.StringBuilder();
            for (int i = 0; i < pages; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var image = Conversion.ToImage(bytes, page: i, options: new RenderOptions(Width: 1750, Height: 2475));
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var pix = Pix.LoadFromMemory(data.ToArray());
                using var page = engine.Process(pix, PageSegMode.SingleBlock);
                result.AppendLine(page.GetText());
            }
            return result.ToString();
        }
        finally { Gate.Release(); }
    }
}
