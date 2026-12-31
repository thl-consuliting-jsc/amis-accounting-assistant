using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using Microsoft.Extensions.Logging;

namespace FdiEInvoice.Core.Services.OriginalInvoice
{
    public sealed record OriginalPdfBatchSummary(
        int TotalCandidates,
        int Downloaded,
        int SkippedExisting,
        int Unsupported,
        int Failed);

    /// <summary>
    /// Điều phối tải PDF hóa đơn gốc từ cổng nhà cung cấp (chạy thuần HTTP trên Server Linux, không CAPTCHA).
    /// </summary>
    public sealed class OriginalInvoiceDownloadService
    {
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

        private readonly IHttpClientFactory _httpFactory;
        private readonly Dictionary<string, IOriginalInvoiceProvider> _providers;
        private readonly ILogger<OriginalInvoiceDownloadService>? _logger;

        public OriginalInvoiceDownloadService(
            IHttpClientFactory httpFactory,
            IEnumerable<IOriginalInvoiceProvider>? providers = null,
            ILogger<OriginalInvoiceDownloadService>? logger = null)
        {
            _httpFactory = httpFactory;
            _logger = logger;
            // Máy chủ tự truyền danh sách rỗng (không phải null) khi chưa đăng ký nhà cung cấp nào.
            var list = providers?.ToList() is { Count: > 0 } given ? given : CreateDefaultProviders();
            _providers = list.ToDictionary(p => p.ProviderKey, StringComparer.OrdinalIgnoreCase);
        }

        public static List<IOriginalInvoiceProvider> CreateDefaultProviders() =>
        [
            new MisaOriginalInvoiceProvider(),
            new BkavOriginalInvoiceProvider(),
            new Ts24OriginalInvoiceProvider(),
            new VietInvoiceOriginalInvoiceProvider(),
            new WinTechOriginalInvoiceProvider(),
            new SapoOriginalInvoiceProvider(),
            new VetcOriginalInvoiceProvider(),
            new GrabOriginalInvoiceProvider(),
            new NacencommOriginalInvoiceProvider(),
            new EpassOriginalInvoiceProvider(),
            new DalatHasfarmOriginalInvoiceProvider(),
            new WinMartOriginalInvoiceProvider()
        ];

        public bool IsAutoSupported(string? providerKey) =>
            !string.IsNullOrWhiteSpace(providerKey) && _providers.ContainsKey(providerKey.Trim());

        public IReadOnlyCollection<string> SupportedProviderKeys => _providers.Keys;

        public async Task<OriginalPdfDownloadResult> DownloadSingleAsync(FdiInvoiceEntity invoice, CancellationToken ct = default)
        {
            OriginalInvoiceMetadataExtractor.RefreshFromStoredXml(invoice);
            string? providerKey = OriginalInvoiceMetadataExtractor.ResolveProviderKey(
                invoice.Tvandnkntt, invoice.Nbmst, invoice.Ngcnhat, invoice.TraCuuUrl)
                ?? (!string.IsNullOrWhiteSpace(invoice.OriginalPdfProvider) ? invoice.OriginalPdfProvider.Trim() : null);

            if (string.IsNullOrWhiteSpace(providerKey))
            {
                return new OriginalPdfDownloadResult(
                    false, null, null, null,
                    "Chưa nhận diện được nhà cung cấp HĐĐT để tải hóa đơn gốc.",
                    Unsupported: true);
            }

            if (!_providers.TryGetValue(providerKey, out var provider))
            {
                string label = OriginalInvoiceMetadataExtractor.GetProviderDisplayName(providerKey);
                return new OriginalPdfDownloadResult(
                    false, null, providerKey, null,
                    $"Nhà cung cấp {label} yêu cầu xác thực trên cổng tra cứu — vui lòng mở link tra cứu hoặc tải lên PDF gốc.",
                    Unsupported: true);
            }

            using var http = _httpFactory.CreateClient("OriginalInvoiceProvider");
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.UserAgent.Clear();
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

            try
            {
                return await provider.DownloadPdfAsync(invoice, http, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning("Download original PDF failed for {Mst}/{Shdon} via {Provider}: {Error}",
                    invoice.CompanyTaxCode, invoice.Shdon, providerKey, ex.Message);
                return new OriginalPdfDownloadResult(
                    false, null, providerKey, null,
                    $"Không tải được PDF gốc từ {provider.DisplayName}: {ex.Message}");
            }
        }

        public async Task<OriginalPdfBatchSummary> DownloadBatchAsync(
            IEnumerable<FdiInvoiceEntity> invoices,
            Func<FdiInvoiceEntity, OriginalPdfDownloadResult, Task> onResult,
            bool forceRedownload = false,
            int maxParallelism = 4,
            CancellationToken ct = default)
        {
            var list = invoices.ToList();
            int downloaded = 0, skipped = 0, unsupported = 0, failed = 0;

            using var sem = new SemaphoreSlim(Math.Clamp(maxParallelism, 1, 6));
            var tasks = list.Select(async inv =>
            {
                if (!forceRedownload &&
                    (string.Equals(inv.OriginalPdfStatus, OriginalPdfStatuses.Downloaded, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(inv.OriginalPdfStatus, OriginalPdfStatuses.ManualUploaded, StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrWhiteSpace(inv.OriginalPdfDriveFileId))
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                await sem.WaitAsync(ct);
                try
                {
                    var result = await DownloadSingleAsync(inv, ct);
                    await onResult(inv, result);
                    if (result.Success) Interlocked.Increment(ref downloaded);
                    else if (result.Unsupported) Interlocked.Increment(ref unsupported);
                    else Interlocked.Increment(ref failed);
                }
                finally
                {
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);
            return new OriginalPdfBatchSummary(list.Count, downloaded, skipped, unsupported, failed);
        }
    }
}
