using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Wpf;

internal static class PortablePostgresRuntime
{
    private const string Version = "18.7";
    private const string DownloadUrl = "https://get.enterprisedb.com/postgresql/postgresql-18.7-3-windows-x64-binaries.zip";
    private const string DownloadSha256 = "94467cc84fef454fd38706fe22596065bf3deab6e45e3514e8aeae5111db6523";
    private const long DownloadLength = 389502595;

    public static void EnsureRunning(WpfAppConfig appConfig)
    {
        PostgresConfig config = appConfig.Postgres;
        if (!IsLocal(config.Host)) return;
        int port = config.Port > 0 ? config.Port : 5432;
        if (IsListening(port)) return;

        string runtimeFolder = port == 5432 ? Version : Version + "-p" + port;
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FdiEInvoice", "PostgreSQL", runtimeFolder);
        string bin = Path.Combine(root, "pgsql", "bin");
        string data = Path.Combine(root, "pgdata");
        if (string.IsNullOrWhiteSpace(config.Password))
        {
            if (File.Exists(Path.Combine(data, "PG_VERSION")))
                throw new InvalidOperationException("Cần mật khẩu của cụm PostgreSQL đã có trên máy.");
            config.Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            WpfConfigStore.Save(appConfig);
        }
        Directory.CreateDirectory(root);
        EnsureBinaries(root, bin);

        if (!File.Exists(Path.Combine(data, "PG_VERSION")))
        {
            string passwordFile = Path.Combine(root, "initdb-password.tmp");
            try
            {
                File.WriteAllText(passwordFile, config.Password, new UTF8Encoding(false));
                Run(Path.Combine(bin, "initdb.exe"), TimeSpan.FromMinutes(5),
                    "-D", data, "-U", config.Username, "--pwfile=" + passwordFile,
                    "-A", "scram-sha-256", "--encoding=UTF8", "--no-instructions");
            }
            finally
            {
                if (File.Exists(passwordFile)) File.Delete(passwordFile);
            }
        }

        Run(Path.Combine(bin, "pg_ctl.exe"), TimeSpan.FromMinutes(1),
            "start", "-D", data, "-l", Path.Combine(root, "postgres.log"),
            "-o", $"-h 127.0.0.1 -p {port}", "-w");
        if (!IsListening(port))
            throw new InvalidOperationException("PostgreSQL đã khởi chạy nhưng không mở cổng " + port + ".");
    }

    private static bool IsLocal(string? host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    private static bool IsListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            client.ConnectAsync("127.0.0.1", port, timeout.Token).GetAwaiter().GetResult();
            return client.Connected;
        }
        catch { return false; }
    }

    private static void EnsureBinaries(string root, string bin)
    {
        string ready = Path.Combine(root, "runtime.ready");
        if (File.Exists(ready) && File.Exists(Path.Combine(bin, "pg_ctl.exe"))) return;
        // A preinstalled runtime is accepted after checking its core executables.
        if (File.Exists(Path.Combine(bin, "pg_ctl.exe")) &&
            File.Exists(Path.Combine(bin, "initdb.exe")) &&
            Directory.Exists(Path.Combine(root, "pgsql", "share")))
        {
            File.WriteAllText(ready, Version);
            return;
        }

        string zipPath = Path.Combine(root, "postgres-download.tmp");
        try
        {
            DownloadPackage(zipPath);

            string actual;
            using (var stream = File.OpenRead(zipPath))
                actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, DownloadSha256, StringComparison.Ordinal))
            {
                File.Delete(zipPath);
                throw new InvalidDataException("Gói PostgreSQL tải về không khớp mã SHA-256 chính thức.");
            }

            using var archive = ZipFile.OpenRead(zipPath);
            string safeRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                if (!relative.StartsWith("pgsql" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                if (!relative.StartsWith("pgsql" + Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !relative.StartsWith("pgsql" + Path.DirectorySeparatorChar + "lib" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !relative.StartsWith("pgsql" + Path.DirectorySeparatorChar + "share" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.GetFullPath(Path.Combine(root, relative));
                if (!target.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Đường dẫn trong gói PostgreSQL không hợp lệ.");
                if (entry.Name.Length == 0)
                    Directory.CreateDirectory(target);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }
            if (!File.Exists(Path.Combine(bin, "pg_ctl.exe")) || !File.Exists(Path.Combine(bin, "initdb.exe")))
                throw new InvalidDataException("Gói PostgreSQL thiếu chương trình máy chủ.");
            File.WriteAllText(ready, Version);
        }
        finally
        {
            if (File.Exists(ready) && File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    private static void DownloadPackage(string zipPath)
    {
        using var http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long current = File.Exists(zipPath) ? new FileInfo(zipPath).Length : 0;
            if (current == DownloadLength) return;
            if (current > DownloadLength) File.Delete(zipPath);
            current = File.Exists(zipPath) ? new FileInfo(zipPath).Length : 0;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl);
                if (current > 0) request.Headers.Range = new RangeHeaderValue(current, null);
                using var headerTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var response = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    headerTimeout.Token).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                bool resuming = response.StatusCode == HttpStatusCode.PartialContent && current > 0;
                if (resuming && response.Content.Headers.ContentRange?.From != current)
                    throw new InvalidDataException("Máy chủ trả về đoạn tải tiếp không đúng vị trí.");

                using var source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                using var destination = new FileStream(zipPath, resuming ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.Read);
                byte[] buffer = new byte[128 * 1024];
                while (true)
                {
                    using var readTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(25));
                    int read = source.ReadAsync(buffer, readTimeout.Token).AsTask().GetAwaiter().GetResult();
                    if (read == 0) break;
                    destination.Write(buffer, 0, read);
                }
                if (destination.Length == DownloadLength) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                if (attempt == 4) throw;
            }
        }
        throw new IOException("Không tải đủ gói PostgreSQL sau 5 lần thử.");
    }

    private static void Run(string executable, TimeSpan timeout, params string[] arguments)
    {
        bool captureOutput = !Path.GetFileName(executable).Equals("pg_ctl.exe", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = captureOutput,
            RedirectStandardError = captureOutput
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Không thể chạy " + Path.GetFileName(executable));
        var stdout = captureOutput ? process.StandardOutput.ReadToEndAsync() : null;
        var stderr = captureOutput ? process.StandardError.ReadToEndAsync() : null;
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("PostgreSQL khởi động quá thời gian chờ.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(executable)} lỗi: " + (stderr?.GetAwaiter().GetResult() ?? "xem postgres.log"));
        _ = stdout?.GetAwaiter().GetResult();
    }
}
