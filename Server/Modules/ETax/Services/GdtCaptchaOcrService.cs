using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

/// <summary>Runs the same local RapidOCR predictor used by the desktop GDT login.</summary>
public sealed class GdtCaptchaOcrService
{
    private static readonly Regex ValidAnswer = new("^[A-Z0-9]{6}$", RegexOptions.Compiled);

    public async Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken)
    {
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
            start.ArgumentList.Add("tct");

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Không khởi động được RapidOCR.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                string answer = (await output).Trim().ToUpperInvariant();
                await error;
                return process.ExitCode == 0 && ValidAnswer.IsMatch(answer) ? answer : "";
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
        string[] bundled =
        [
            Path.Combine(AppContext.BaseDirectory, "CaptchaAi", "Python", "python.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Debug", "net10.0-windows", "CaptchaAi", "Python", "python.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "..", "FdiEInvoiceSuite", "FdiEInvoice.Wpf",
                "bin", "Debug", "net10.0-windows", "CaptchaAi", "Python", "python.exe")
        ];
        return bundled.FirstOrDefault(File.Exists) ?? "python";
    }
}
