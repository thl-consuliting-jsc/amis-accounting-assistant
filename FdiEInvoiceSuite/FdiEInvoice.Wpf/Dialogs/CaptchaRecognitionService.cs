using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FdiEInvoice.Wpf.Dialogs;

internal static class CaptchaRecognitionService
{
    private static readonly HttpClient ScoOcrClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static readonly string DataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FdiEInvoice");

    public static string DatasetDirectory => Path.Combine(DataRoot, "CaptchaDataset");
    public static string DvcDatasetDirectory => Path.Combine(DataRoot, "DvcCaptchaDataset");
    public static string ModelDirectory => Environment.GetEnvironmentVariable("FDI_CAPTCHA_MODEL_DIR")
        ?? Path.Combine(DataRoot, "CaptchaModel");

    public static bool IsValidLabel(string label) =>
        Regex.IsMatch(label, "^[A-Za-z0-9]{4,12}$");

    private static string PythonExecutable()
    {
        string? configured = Environment.GetEnvironmentVariable("FDI_CAPTCHA_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;

        string bundled = Path.Combine(AppContext.BaseDirectory, "CaptchaAi", "Python", "python.exe");
        if (File.Exists(bundled)) return bundled;

        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Python");
        for (int minor = 20; minor >= 8; minor--)
        {
            string executable = Path.Combine(root, $"Python3{minor}", "python.exe");
            if (File.Exists(executable)) return executable;
        }
        return "python";
    }

    public static byte[] CapturePng(Canvas canvas)
    {
        int width = (int)Math.Ceiling(canvas.Width);
        int height = (int)Math.Ceiling(canvas.Height);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Ảnh captcha chưa được hiển thị.");

        // New SVG paths have not been measured or arranged when a fetch completes.
        // RenderTargetBitmap otherwise captures only the white Canvas background.
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        canvas.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        int darkPixels = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] < 220 || pixels[i + 1] < 220 || pixels[i + 2] < 220)
                darkPixels++;
        }
        if (darkPixels < 10)
            throw new InvalidOperationException("Ảnh captcha chụp được đang trống; hãy tải mã mới rồi thử lại.");

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static void SaveVerifiedSample(byte[] png, string answer)
    {
        string label = answer.Trim();
        if (png.Length == 0 || !IsValidLabel(label)) return;
        Directory.CreateDirectory(DatasetDirectory);
        File.WriteAllBytes(Path.Combine(DatasetDirectory, $"{label}--{Guid.NewGuid():N}.png"), png);
    }

    public static string SaveDvcSample(byte[] image, string? verifiedAnswer = null)
    {
        if (image.Length == 0) throw new ArgumentException("Ảnh captcha đang trống.", nameof(image));
        string label = verifiedAnswer?.Trim().ToLowerInvariant() ?? "";
        if (label.Length > 0 && !Regex.IsMatch(label, "^[a-z0-9]{5}$"))
            throw new ArgumentException("Mã captcha Dịch vụ công phải có 5 chữ hoặc số.", nameof(verifiedAnswer));
        Directory.CreateDirectory(DvcDatasetDirectory);
        string path = Path.Combine(DvcDatasetDirectory, $"{label}--{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, image);
        return path;
    }

    public static string SaveNumberedSample(byte[] png, string? answer)
    {
        if (png.Length == 0)
            throw new ArgumentException("Ảnh captcha đang trống.", nameof(png));

        string label = (answer ?? "").Trim();
        if (label.Length > 0 && !IsValidLabel(label))
            throw new ArgumentException("Mã captcha phải có 4–12 chữ hoặc số.", nameof(answer));

        Directory.CreateDirectory(DatasetDirectory);
        int count = 0;
        int lastNumber = 0;
        foreach (string file in Directory.EnumerateFiles(DatasetDirectory, "*.png"))
        {
            count++;
            Match suffix = Regex.Match(Path.GetFileNameWithoutExtension(file), @"--(\d+)$");
            if (suffix.Success && int.TryParse(suffix.Groups[1].Value, out int number))
                lastNumber = Math.Max(lastNumber, number);
        }

        int next = Math.Max(count, lastNumber) + 1;
        while (true)
        {
            string path = Path.Combine(DatasetDirectory, $"{label}--{next:D3}.png");
            try
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(png);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
                next++;
            }
        }
    }

    public static async Task<string> PredictAsync(byte[] png)
    {
        var local = await TryPredictLocalAsync(png);
        return local.Available ? local.Answer : await PredictOnlineAsync(png);
    }

    public static Task<string> PredictDvcAsync(byte[] png) => PredictLocalAsync(png, "dvc");

    private static async Task<(bool Available, string Answer)> TryPredictLocalAsync(byte[] png)
    {
        try
        {
            return (true, await PredictLocalAsync(png));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (false, "");
        }
    }

    private static async Task<string> PredictOnlineAsync(byte[] png)
    {
        try
        {
            string image = "data:image/png;base64," + Convert.ToBase64String(png);
            using var content = new StringContent(JsonSerializer.Serialize(new { image_base64 = image }),
                Encoding.UTF8, "application/json");
            using var response = await ScoOcrClient.PostAsync(
                "https://captcha.thay-duc-ke-toan.com/api/v1/predict", content);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!json.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("captcha", out var captcha) ||
                captcha.ValueKind != JsonValueKind.String)
                return "";
            string answer = captcha.GetString()?.Trim() ?? "";
            return IsValidLabel(answer) ? answer : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new InvalidOperationException(
                "Không dùng được OCR trên máy và dịch vụ OCR trực tuyến. Bạn có thể nhập captcha bằng tay.", ex);
        }
    }

    private static async Task<string> PredictLocalAsync(byte[] png, string profile = "tct")
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"fdi-captcha-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(tempPath, png);
            var start = new ProcessStartInfo
            {
                FileName = PythonExecutable(),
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
            start.ArgumentList.Add("--profile");
            start.ArgumentList.Add(profile);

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
            return IsValidLabel(answer) ? answer : "";
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static async Task<string> PredictScoAsync(byte[] png)
    {
        var local = await TryPredictLocalAsync(png);
        return IsValidLabel(local.Answer) ? local.Answer : await PredictOnlineAsync(png);
    }
}
