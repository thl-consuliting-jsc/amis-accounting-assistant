using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services.OriginalInvoice
{
    public sealed record OriginalPdfDownloadResult(
        bool Success,
        byte[]? PdfBytes,
        string? ProviderKey,
        string? FileName,
        string? Error,
        bool Unsupported = false);

    public interface IOriginalInvoiceProvider
    {
        string ProviderKey { get; }
        string DisplayName { get; }
        Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct);
    }

    public static class OriginalPdfValidation
    {
        public static bool IsPdf(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= 5 &&
            bytes[0] == (byte)'%' &&
            bytes[1] == (byte)'P' &&
            bytes[2] == (byte)'D' &&
            bytes[3] == (byte)'F' &&
            bytes[4] == (byte)'-';

        public static bool IsZip(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= 4 &&
            bytes[0] == (byte)'P' &&
            bytes[1] == (byte)'K';

        /// <summary>
        /// Xác thực dữ liệu trả về là PDF hợp lệ (%PDF-), hoặc tự giải nén ZIP để lấy tệp .pdf bên trong.
        /// </summary>
        public static (byte[]? PdfBytes, string? Error) ExtractPdfBytes(byte[] raw, string providerName)
        {
            if (raw == null || raw.Length < 5)
                return (null, $"Cổng {providerName} trả về dữ liệu rỗng.");

            if (IsPdf(raw))
                return (raw, null);

            if (IsZip(raw))
            {
                try
                {
                    using var ms = new MemoryStream(raw, writable: false);
                    using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                    var pdfEntry = zip.Entries.FirstOrDefault(e =>
                        !string.IsNullOrEmpty(e.Name) &&
                        e.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
                    if (pdfEntry == null)
                        return (null, $"Không tìm thấy tệp PDF trong gói ZIP của {providerName}.");

                    using var entryStream = pdfEntry.Open();
                    using var outMs = new MemoryStream();
                    entryStream.CopyTo(outMs);
                    var pdfBytes = outMs.ToArray();
                    if (!IsPdf(pdfBytes))
                        return (null, $"Tệp PDF trong gói ZIP của {providerName} không hợp lệ.");
                    return (pdfBytes, null);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    return (null, $"Gói ZIP hóa đơn của {providerName} không đọc được.");
                }
            }

            return (null, $"Cổng {providerName} không trả về tệp PDF hợp lệ.");
        }
    }
}
