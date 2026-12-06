using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

    public static void EnsureRunning(WpfAppConfig appConfig)
    {
        PostgresConfig config = appConfig.Postgres;
        if (!IsLocal(config.Host)) return;
        int port = config.Port > 0 ? config.Port : 5432;
        if (IsListening(port)) return;

        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FdiEInvoice", "PostgreSQL", Version);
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
            using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(20) })
            using (var source = http.GetStreamAsync(DownloadUrl).GetAwaiter().GetResult())
            using (var destination = File.Create(zipPath))
                source.CopyTo(destination);

            using (var stream = File.OpenRead(zipPath))
            {
                string actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                if (!string.Equals(actual, DownloadSha256, StringComparison.Ordinal))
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
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    private static void Run(string executable, TimeSpan timeout, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Không thể chạy " + Path.GetFileName(executable));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("PostgreSQL khởi động quá thời gian chờ.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(executable)} lỗi: " + stderr.GetAwaiter().GetResult());
        _ = stdout.GetAwaiter().GetResult();
    }
}
