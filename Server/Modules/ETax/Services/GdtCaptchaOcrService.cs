using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SkiaSharp;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

/// <summary>Runs the same local RapidOCR predictor used by the desktop GDT login.</summary>
public class GdtCaptchaOcrService
{
    private static readonly Regex ValidTctAnswer = new("^[A-Z0-9]{6}$", RegexOptions.Compiled);
    private static readonly Regex ValidDvcAnswer = new("^[a-z0-9]{5}$", RegexOptions.Compiled);
    private static readonly Regex ValidTaxAnswer = new("^[A-Z0-9]{5}$", RegexOptions.Compiled);

    public Task<string> RecognizeSvgAsync(string svg, CancellationToken cancellationToken = default)
        => RecognizeAsync(RenderSvg(svg), cancellationToken);

    public static byte[] RenderSvg(string svg)
    {
        if (string.IsNullOrWhiteSpace(svg) || svg.Length > 100_000)
            throw new FormatException("Ảnh CAPTCHA SCO không hợp lệ.");
        var root = XDocument.Parse(svg).Root ?? throw new FormatException("Ảnh CAPTCHA SCO trống.");
        static float Dimension(XElement element, string name, float fallback) =>
            float.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture,
                out float value) && value > 0 && value <= 1000 ? value : fallback;
        int width = (int)Math.Ceiling(Dimension(root, "width", 200));
        int height = (int)Math.Ceiling(Dimension(root, "height", 40));
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        int paths = 0;
        foreach (var element in root.Descendants().Where(x => x.Name.LocalName == "path"))
        {
            string? data = (string?)element.Attribute("d");
            if (string.IsNullOrWhiteSpace(data)) continue;
            using var path = SKPath.ParseSvgPathData(data);
            if (path == null) continue;
            string? fill = (string?)element.Attribute("fill");
            string? stroke = (string?)element.Attribute("stroke");
            if (fill != null && fill != "none" && SKColor.TryParse(fill, out var fillColor))
            {
                using var paint = new SKPaint { Color = fillColor, Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawPath(path, paint);
            }
            if (stroke != null && stroke != "none" && SKColor.TryParse(stroke, out var strokeColor))
            {
                using var paint = new SKPaint { Color = strokeColor, Style = SKPaintStyle.Stroke, IsAntialias = true,
                    StrokeWidth = Dimension(element, "stroke-width", 1) };
                canvas.DrawPath(path, paint);
            }
            paths++;
        }
        if (paths == 0) throw new FormatException("CAPTCHA SCO không có nét chữ.");
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    public virtual async Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken, string profile = "tct")
    {
        if (profile is not ("tct" or "dvc" or "thuedientu" or "canhan"))
            throw new ArgumentException("Cổng CAPTCHA không hợp lệ.", nameof(profile));
        string script = Path.Combine(AppContext.BaseDirectory, "CaptchaAi", "predict.py");
        if (!File.Exists(script))
            throw new InvalidOperationException("Chưa cài đặt bộ nhận diện CAPTCHA.");

        string imagePath = Path.Combine(Path.GetTempPath(), $"gdt-captcha-{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(imagePath, png, cancellationToken);
            string python = PythonExecutable();
            string modelDir = Environment.GetEnvironmentVariable("FDI_CAPTCHA_MODEL_DIR")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FdiEInvoice", "CaptchaModel");
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add("--model-dir");
            start.ArgumentList.Add(modelDir);
            start.ArgumentList.Add("--image");
            start.ArgumentList.Add(imagePath);
            start.ArgumentList.Add("--profile");
            start.ArgumentList.Add(profile);

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Không khởi động được RapidOCR.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                string answer = (await output).Trim();
                await error;
                bool valid = profile switch
                {
                    "tct" => ValidTctAnswer.IsMatch(answer),
                    "dvc" => ValidDvcAnswer.IsMatch(answer),
                    _ => ValidTaxAnswer.IsMatch(answer)
                };
                return process.ExitCode == 0 && valid ? answer : "";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw new TimeoutException("RapidOCR phản hồi quá 30 giây.");
            }
            catch
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw;
            }
        }
        finally
        {
            try { File.Delete(imagePath); } catch (IOException) { }
        }
    }

    private static string PythonExecutable()
    {
        string? configured = Environment.GetEnvironmentVariable("FDI_CAPTCHA_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        string baseDir = AppContext.BaseDirectory;
        string currentDir = Directory.GetCurrentDirectory();
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "CaptchaAi", "Python", "python.exe"),
            Path.Combine(currentDir, "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Debug", "net10.0-windows", "CaptchaAi", "Python", "python.exe"),
            Path.Combine(currentDir, "..", "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Debug", "net10.0-windows", "CaptchaAi", "Python", "python.exe")
        };

        string? probe = baseDir;
        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(probe); depth++)
        {
            candidates.Add(Path.Combine(probe, "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Debug", "net10.0-windows", "CaptchaAi", "Python", "python.exe"));
            candidates.Add(Path.Combine(probe, "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Release", "net10.0-windows", "CaptchaAi", "Python", "python.exe"));
            probe = Directory.GetParent(probe.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
        }

        return candidates.FirstOrDefault(File.Exists) ?? "python";
    }
}
