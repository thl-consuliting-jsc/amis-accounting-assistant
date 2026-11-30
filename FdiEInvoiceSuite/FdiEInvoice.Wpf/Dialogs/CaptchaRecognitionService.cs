using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FdiEInvoice.Wpf.Dialogs;

internal static class CaptchaRecognitionService
{
    private static readonly string DataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FdiEInvoice");

    public static string DatasetDirectory => Path.Combine(DataRoot, "CaptchaDataset");
    public static string ModelDirectory => Environment.GetEnvironmentVariable("FDI_CAPTCHA_MODEL_DIR")
        ?? Path.Combine(DataRoot, "CaptchaModel");

    public static bool HasModel => File.Exists(Path.Combine(ModelDirectory, "model.keras"))
        && File.Exists(Path.Combine(ModelDirectory, "charset.json"));

    public static byte[] CapturePng(Canvas canvas)
    {
        int width = (int)Math.Ceiling(canvas.ActualWidth);
        int height = (int)Math.Ceiling(canvas.ActualHeight);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Ảnh captcha chưa được hiển thị.");

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static void SaveVerifiedSample(byte[] png, string answer)
    {
        string label = answer.Trim();
        if (png.Length == 0 || !Regex.IsMatch(label, "^[A-Za-z0-9]{4,12}$")) return;
        Directory.CreateDirectory(DatasetDirectory);
        File.WriteAllBytes(Path.Combine(DatasetDirectory, $"{label}--{Guid.NewGuid():N}.png"), png);
    }

    public static async Task<string> PredictAsync(byte[] png)
    {
        if (!HasModel) return "";

        string tempPath = Path.Combine(Path.GetTempPath(), $"fdi-captcha-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(tempPath, png);
            var start = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("FDI_CAPTCHA_PYTHON") ?? "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CaptchaAi", "predict.py"));
            start.ArgumentList.Add("--model-dir");
            start.ArgumentList.Add(ModelDirectory);
            start.ArgumentList.Add("--image");
            start.ArgumentList.Add(tempPath);

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Không khởi động được Python.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw new TimeoutException("Model captcha phản hồi quá 60 giây.");
            }

            string answer = (await stdout).Trim();
            string error = (await stderr).Trim();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error.Length > 300 ? error[^300..] : error);
            return Regex.IsMatch(answer, "^[A-Za-z0-9]{4,12}$") ? answer : "";
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
