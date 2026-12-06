using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace FdiEInvoice.Wpf;

internal static class PortableOneFileAssets
{
    private const string PayloadName = "FdiEInvoice.OneFilePayload.zip";
    private const string HashName = "FdiEInvoice.OneFilePayload.sha256";

    public static bool IsPackaged => Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadName) != null;

    public static bool RelocateToUserProfile()
    {
        if (!IsPackaged) return false;
        string source = Environment.ProcessPath ?? throw new InvalidOperationException("Không xác định được đường dẫn ứng dụng.");
        string appDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FdiEInvoice", "App");
        string appPrefix = Path.GetFullPath(appDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(source).StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        Directory.CreateDirectory(appDirectory);
        using var stream = File.OpenRead(source);
        string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        string installed = Path.Combine(appDirectory, $"FdiEInvoiceWpf-{hash[..12]}.exe");
        if (!File.Exists(installed))
        {
            string pending = installed + ".tmp";
            File.Copy(source, pending, overwrite: true);
            File.Move(pending, installed, overwrite: true);
        }
        if (Process.Start(new ProcessStartInfo(installed) { UseShellExecute = true }) == null)
            throw new InvalidOperationException("Không mở được ứng dụng trong thư mục người dùng.");
        return true;
    }

    public static void EnsureInstalled()
    {
        if (!IsPackaged) return;
        Assembly assembly = Assembly.GetExecutingAssembly();
        using var hashStream = assembly.GetManifestResourceStream(HashName)
            ?? throw new InvalidDataException("Gói phát hành thiếu mã kiểm tra tài nguyên.");
        using var hashReader = new StreamReader(hashStream, Encoding.ASCII);
        string expected = hashReader.ReadToEnd().Trim();
        string root = Path.GetFullPath(AppContext.BaseDirectory);
        string marker = Path.Combine(root, "assets.sha256");
        string python = Path.Combine(root, "CaptchaAi", "Python", "python.exe");
        string model = Path.Combine(root, "CaptchaAi", "Python", "Lib", "site-packages", "rapidocr", "models", "PP-OCRv6_rec_small.onnx");
        string script = Path.Combine(root, "CaptchaAi", "predict.py");
        string template = Path.Combine(root, "Templates", "Excel", "SummarySold.xlsx");
        if (File.Exists(marker) && File.ReadAllText(marker).Trim() == expected &&
            File.Exists(python) && File.Exists(model) && File.Exists(script) && File.Exists(template)) return;

        using var payload = assembly.GetManifestResourceStream(PayloadName)
            ?? throw new InvalidDataException("Gói phát hành thiếu tài nguyên OCR.");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (!relative.StartsWith("CaptchaAi" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !relative.StartsWith("Templates" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tài nguyên phát hành chứa đường dẫn không hợp lệ.");
            string destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tài nguyên phát hành vượt khỏi thư mục ứng dụng.");
            if (entry.Name.Length == 0)
                Directory.CreateDirectory(destination);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }
        if (!File.Exists(python) || !File.Exists(model) || !File.Exists(script) || !File.Exists(template))
            throw new InvalidDataException("Giải nén OCR hoặc mẫu hóa đơn chưa đầy đủ.");
        File.WriteAllText(marker, expected);
    }
}
