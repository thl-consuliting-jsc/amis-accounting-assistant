using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace FdiEInvoice.Core.Services
{
    public class FdiPdfBatchService
    {
        private const int MaxConcurrency = 6;

        public static string? FindBrowserExecutable()
        {
            string[] candidates =
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public async Task<(int RenderedCount, string? MergedPdfPath, List<string> Warnings)> GenerateAndMergePdfsAsync(
            List<FdiInvoiceDto> invoices,
            string companyTaxCode,
            string invoiceType,
            string targetTypeDir,
            bool renderMissingHtmlFromDb = true,
            Action<int>? onFileDone = null,
            CancellationToken ct = default)
        {
            string? browserExe = FindBrowserExecutable();
            if (browserExe == null)
            {
                return (0, null, new List<string> { "Không tìm thấy Microsoft Edge hoặc Google Chrome trên máy để render PDF." });
            }

            string pdfOutDir = Path.Combine(targetTypeDir, "pdf");
            Directory.CreateDirectory(pdfOutDir);

            string tempHtmlDir = Path.Combine(Path.GetTempPath(), "fdi-wpf-pdf-html-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempHtmlDir);

            var warnings = new List<string>();
            var verified = new List<string>();
            var renderedPaths = new ConcurrentBag<string>();

            try
            {
                var jobs = new List<(string HtmlPath, string PdfPath)>();
                foreach (var inv in invoices.DistinctBy(x => string.IsNullOrWhiteSpace(x.FileName) ? x.Id : x.FileName))
                {
                    string fileKey = string.IsNullOrWhiteSpace(inv.FileName)
                        ? FdiInvoiceHtmlRenderer.BuildCanonicalFileName(inv)
                        : inv.FileName!;

                    // Check if HTML already rendered in targetTypeDir\html\
                    string existingHtml = Path.Combine(targetTypeDir, "html", fileKey + ".html");
                    string srcHtml;
                    if (File.Exists(existingHtml))
                    {
                        srcHtml = existingHtml;
                    }
                    else
                    {
                        if (!renderMissingHtmlFromDb)
                        {
                            warnings.Add($"Bỏ qua PDF (không có HTML): {fileKey}.html");
                            continue;
                        }
                        srcHtml = Path.Combine(tempHtmlDir, fileKey + ".html");
                        await File.WriteAllTextAsync(srcHtml, FdiInvoiceHtmlRenderer.RenderInvoiceHtml(inv), System.Text.Encoding.UTF8, ct);
                    }

                    string dstPdf = Path.Combine(tempHtmlDir, Path.GetFileName(fileKey) + ".pdf");
                    jobs.Add((srcHtml, dstPdf));
                }

                using var gate = new SemaphoreSlim(MaxConcurrency);
                var tasks = jobs.Select(async job =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        bool ok = await PrintHtmlToPdfAsync(browserExe, job.HtmlPath, job.PdfPath, ct);
                        if (ok)
                        {
                            renderedPaths.Add(job.PdfPath);
                        }
                        else
                            lock (warnings) warnings.Add($"Render PDF thất bại: {Path.GetFileName(job.PdfPath)}");
                    }
                    finally
                    {
                        onFileDone?.Invoke(1);
                        gate.Release();
                    }
                });

                await Task.WhenAll(tasks);

                ct.ThrowIfCancellationRequested();
                string? mergedPath = MergeFolderPdfs(pdfOutDir, "0.Tat_ca_hoa_don.pdf", renderedPaths, warnings, verified);
                foreach (var path in verified)
                    File.Copy(path, Path.Combine(pdfOutDir, Path.GetFileName(path)), overwrite: true);
                return (verified.Count, mergedPath, warnings);
            }
            finally
            {
                try { Directory.Delete(tempHtmlDir, recursive: true); } catch { }
            }
        }

        private static async Task<bool> PrintHtmlToPdfAsync(string browserExe, string htmlPath, string pdfPath, CancellationToken ct)
        {
            string userDataDir = Path.Combine(Path.GetTempPath(), "fdi-wpf-edge-" + Guid.NewGuid().ToString("N"));
            try
            {
                string fileUrl = new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri;
                var psi = new ProcessStartInfo
                {
                    FileName = browserExe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.ArgumentList.Add("--headless=new");
                psi.ArgumentList.Add("--disable-gpu");
                psi.ArgumentList.Add("--disable-extensions");
                psi.ArgumentList.Add("--no-first-run");
                psi.ArgumentList.Add("--no-default-browser-check");
                psi.ArgumentList.Add("--no-pdf-header-footer");
                psi.ArgumentList.Add($"--user-data-dir={userDataDir}");
                psi.ArgumentList.Add($"--print-to-pdf={Path.GetFullPath(pdfPath)}");
                psi.ArgumentList.Add(fileUrl);

                using var proc = Process.Start(psi);
                if (proc == null) return false;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
                var stdout = proc.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                var stderr = proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
                try
                {
                    await Task.WhenAll(proc.WaitForExitAsync(timeoutCts.Token), stdout, stderr).WaitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                    throw;
                }

                if (proc.ExitCode != 0) return false;
                // Edge's launcher can exit before its print worker opens the output.
                // Keep the profile and source HTML alive through the last PDF write.
                while (!IsPdfComplete(pdfPath))
                    await Task.Delay(100, timeoutCts.Token);
                return true;
            }
            catch when (!ct.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                try { Directory.Delete(userDataDir, recursive: true); } catch { }
            }
        }

        private static bool IsPdfComplete(string path)
        {
            try
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < 10) return false;
                Span<byte> tail = stackalloc byte[(int)Math.Min(64, stream.Length)];
                stream.Seek(-tail.Length, SeekOrigin.End);
                stream.ReadExactly(tail);
                return tail.IndexOf("%%EOF"u8) >= 0;
            }
            catch (IOException) { return false; } // Not created yet, or the writer still holds it.
        }

        /// <summary>
        /// Tái tạo chuẩn hàm xve() của FDI: Ghép tất cả PDF đơn lẻ thành 0.Tat_ca_hoa_don.pdf,
        /// tự động chèn trang trắng sau hóa đơn có số trang lẻ để phục vụ in 2 mặt (duplex).
        /// </summary>
        public static string? MergeFolderPdfs(string pdfFolder, string mergedFileName, IEnumerable<string>? currentPdfFiles = null,
            List<string>? warnings = null, List<string>? verified = null)
        {
            string outPath = Path.Combine(pdfFolder, mergedFileName);
            var pdfFiles = (currentPdfFiles ?? Directory.GetFiles(pdfFolder, "*.pdf"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !Path.GetFileName(f).Equals(mergedFileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (pdfFiles.Count == 0) return null;

            using var outputDoc = new PdfDocument();
            foreach (var file in pdfFiles)
            {
                int before = outputDoc.PageCount;
                try
                {
                    using var inputDoc = PdfReader.Open(file, PdfDocumentOpenMode.Import);
                    int count = inputDoc.PageCount;
                    if (count == 0) throw new InvalidDataException("PDF không có trang.");
                    for (int i = 0; i < count; i++)
                    {
                        outputDoc.AddPage(inputDoc.Pages[i]);
                    }
                    if (count % 2 != 0)
                    {
                        var blank = outputDoc.AddPage();
                        blank.Width = inputDoc.Pages[0].Width;
                        blank.Height = inputDoc.Pages[0].Height;
                    }
                    verified?.Add(file);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && warnings != null)
                {
                    while (outputDoc.PageCount > before) outputDoc.Pages.RemoveAt(outputDoc.PageCount - 1);
                    warnings.Add($"Không ghép được PDF: {Path.GetFileName(file)}");
                }
            }

            if (outputDoc.PageCount == 0) return null;
            outputDoc.Save(outPath);
            return outPath;
        }
    }
}
