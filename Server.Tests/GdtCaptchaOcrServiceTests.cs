using AmisAssistant.Server.Modules.FdiEInvoice;
using SkiaSharp;
using Xunit;

namespace Server.Tests;

public sealed class GdtCaptchaOcrServiceTests
{
    [Fact]
    public void ScoSvgRendersVisiblePathsToPng()
    {
        const string svg = "<svg width='200' height='40' xmlns='http://www.w3.org/2000/svg'>" +
            "<path d='M10 5 L30 5 L30 25 Z' fill='#111111'/>" +
            "<path d='M45 5 L70 25' fill='none' stroke='#222222' stroke-width='2'/>" +
            "</svg>";

        byte[] png = GdtCaptchaOcrService.RenderSvg(svg);
        using var bitmap = SKBitmap.Decode(png);

        Assert.NotNull(bitmap);
        Assert.Equal(200, bitmap.Width);
        Assert.Equal(40, bitmap.Height);
        Assert.NotEqual(SKColors.White, bitmap.GetPixel(20, 10));
        Assert.NotEqual(SKColors.White, bitmap.GetPixel(58, 17));
    }

    [Fact]
    public void ScoSvgWithoutPathsIsRejected()
    {
        Assert.Throws<FormatException>(() => GdtCaptchaOcrService.RenderSvg("<svg width='200' height='40'/>"));
    }
}
