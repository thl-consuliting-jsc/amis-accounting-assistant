using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class FdiRetryQueueItem
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "FAILED_SLICE"; // FAILED_SLICE | MISSING_XML
    public string CompanyTaxCode { get; set; } = "";
    public string Stream { get; set; } = "";
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public int InvoiceCount { get; set; }
    public string LastError { get; set; } = "";
    public string Status { get; set; } = "PENDING"; // PENDING | RUNNING | WAITING_AUTH | EXHAUSTED
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 8;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? NextRetryAtUtc { get; set; }
}

/// <summary>
/// Hàng đợi bền vững lưu các lỗi đồng bộ tạm thời (HTTP 429, lỗi mạng theo lát ngày, hoặc hóa đơn thiếu XML gốc)
/// ra tệp JSON trong thư mục Data (được giữ nguyên qua mỗi lần deploy) và tự động chạy nền thử lại giãn cách
/// đến khi thành công, đồng thời tự dừng khi gặp lỗi hết phiên đăng nhập (401) để bảo vệ tài khoản Thuế.
/// </summary>
public sealed class FdiSyncRetryQueueService : BackgroundService
{
    private static readonly int[] BackoffMinutes = [3, 8, 15, 30, 60, 120, 240, 360];
    private static readonly Regex SliceWarningRegex = new(
        @"(?<ep>sco-query|query)/invoices/(?<dir>sold|purchase)\s*\((?<from>\d{2}/\d{2}/\d{4})-(?<to>\d{2}/\d{2}/\d{4})\)\s*:\s*(?<err>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly FdiCompanySyncGate _syncGate;
    private readonly ILogger<FdiSyncRetryQueueService> _logger;
    private readonly string _storagePath;
    private readonly object _lock = new();
    private readonly List<FdiRetryQueueItem> _items = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);

    public FdiSyncRetryQueueService(
        IServiceScopeFactory scopeFactory,
        FdiCompanySyncGate syncGate,
        ILogger<FdiSyncRetryQueueService> logger,
        string? storagePath = null)
    {
        _scopeFactory = scopeFactory;
        _syncGate = syncGate;
        _logger = logger;
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? Path.Combine(AppContext.BaseDirectory, "Data", "etax_retry_queue.json")
            : storagePath;
        LoadFromDisk();
    }

    public IReadOnlyList<FdiRetryQueueItem> ListForCompany(string taxCode)
    {
        string norm = NormalizeMst(taxCode);
        lock (_lock)
        {
            return _items
                .Where(x => x.CompanyTaxCode.Equals(norm, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Status == "RUNNING" ? 0 : x.Status == "PENDING" ? 1 : x.Status == "WAITING_AUTH" ? 2 : 3)
                .ThenBy(x => x.NextRetryAtUtc ?? DateTime.MaxValue)
                .Select(Clone)
                .ToList();
        }
    }

    public void RecordSyncResult(
        string taxCode,
        DateTime reqFrom,
        DateTime reqTo,
        bool wantXml,
        bool wantLines,
        GdtDetailedFetchResult detailed)
    {
        string norm = NormalizeMst(taxCode);
        if (string.IsNullOrWhiteSpace(norm)) return;

        var now = DateTime.UtcNow;
        bool changed = false;

        // 1. Phát hiện lỗi hết phiên (HTTP 401): đánh dấu WAITING_AUTH, không retry mù
        bool anyAuthError = detailed.Warnings.Any(w =>
            w.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
            w.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ||
            w.Contains("hết hạn", StringComparison.OrdinalIgnoreCase));

        lock (_lock)
        {
            if (anyAuthError)
            {
                foreach (var item in _items.Where(x => x.CompanyTaxCode == norm && x.Status == "PENDING"))
                {
                    item.Status = "WAITING_AUTH";
                    item.NextRetryAtUtc = null;
                    item.LastError = "Phiên đăng nhập GDT hết hạn — chờ đăng nhập lại để tự động thử lại.";
                    changed = true;
                }
            }

            // 2. Gỡ các lát FAILED_SLICE cũ đã đồng bộ thành công trong lượt này
            var succeededStreams = detailed.StreamOutcomes
                .Where(o => o.Succeeded)
                .Select(o => o.Stream)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (succeededStreams.Count > 0)
            {
                int removed = _items.RemoveAll(x =>
                    x.CompanyTaxCode == norm &&
                    x.Kind == "FAILED_SLICE" &&
                    succeededStreams.Contains(x.Stream) &&
                    x.DateFrom.Date >= reqFrom.Date &&
                    x.DateTo.Date <= reqTo.Date);
                if (removed > 0) changed = true;
            }

            // 3. Ghi nhận từng lát ngày lỗi (HTTP 429, lỗi mạng, timeout...) vào hàng đợi retry
            foreach (var warning in detailed.Warnings)
            {
                if (string.IsNullOrWhiteSpace(warning) || warning.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
                    continue;

                var m = SliceWarningRegex.Match(warning.Trim());
                if (!m.Success) continue;

                string errPart = m.Groups["err"].Value.Trim();
                if (errPart.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
                    errPart.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!DateTime.TryParseExact(m.Groups["from"].Value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var sliceFrom) ||
                    !DateTime.TryParseExact(m.Groups["to"].Value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var sliceTo))
                {
                    continue;
                }

                bool isSco = m.Groups["ep"].Value.Equals("sco-query", StringComparison.OrdinalIgnoreCase);
                bool isSold = m.Groups["dir"].Value.Equals("sold", StringComparison.OrdinalIgnoreCase);
                string stream = isSold
                    ? (isSco ? FdiSyncStreamConstants.SoldSco : FdiSyncStreamConstants.SoldRegular)
                    : (isSco ? FdiSyncStreamConstants.PurchaseSco : FdiSyncStreamConstants.PurchaseRegular);

                string key = $"SLICE:{norm}:{stream}:{sliceFrom:yyyyMMdd}:{sliceTo:yyyyMMdd}";
                UpsertItemLocked(key, "FAILED_SLICE", norm, stream, sliceFrom.Date, sliceTo.Date, 0, warning.Trim(), now);
                changed = true;
            }

            // 4. Ghi nhận nhóm hóa đơn thiếu XML gốc hoặc thiếu chi tiết dòng hàng (nếu có yêu cầu tải XML/chi tiết)
            bool hasXmlOrLineWarning = (wantXml || wantLines) && detailed.Warnings.Any(w =>
                w.Contains("Không tải được XML gốc", StringComparison.OrdinalIgnoreCase) ||
                w.Contains("Không tải được chi tiết dòng hàng", StringComparison.OrdinalIgnoreCase));

            if (hasXmlOrLineWarning)
            {
                var missingByMonth = detailed.Invoices
                    .Where(inv =>
                        (wantXml && (string.IsNullOrWhiteSpace(inv.FolderUrl) || string.IsNullOrWhiteSpace(inv.FileName) || !File.Exists(Path.Combine(inv.FolderUrl, inv.FileName)))) ||
                        (wantLines && (inv.Lines == null || inv.Lines.Count == 0)))
                    .GroupBy(inv => new
                    {
                        Type = string.Equals(inv.InvoiceType, "SOLD", StringComparison.OrdinalIgnoreCase) ? "SOLD" : "PURCHASE",
                        (inv.Tdlap ?? reqFrom).Year,
                        (inv.Tdlap ?? reqFrom).Month
                    })
                    .ToList();

                string xmlWarn = detailed.Warnings.FirstOrDefault(w =>
                    w.Contains("Không tải được XML gốc", StringComparison.OrdinalIgnoreCase) ||
                    w.Contains("Không tải được chi tiết dòng hàng", StringComparison.OrdinalIgnoreCase)) ?? "Thiếu XML gốc / chi tiết hóa đơn.";

                foreach (var grp in missingByMonth)
                {
                    var minDate = grp.Min(x => (x.Tdlap ?? reqFrom).Date);
                    var maxDate = grp.Max(x => (x.Tdlap ?? reqTo).Date);
                    string stream = grp.Key.Type == "SOLD" ? "SOLD_ALL" : "PURCHASE_ALL";
                    string key = $"XML:{norm}:{stream}:{grp.Key.Year:D4}{grp.Key.Month:D2}";
                    UpsertItemLocked(key, "MISSING_XML", norm, stream, minDate, maxDate, grp.Count(),
                        $"{xmlWarn} ({grp.Count()} HĐ tháng {grp.Key.Month:D2}/{grp.Key.Year})", now);
                    changed = true;
                }
            }
            else if (wantXml && !anyAuthError)
            {
                // Nếu lượt này tải XML không lỗi trong khoảng ngày, gỡ các mục MISSING_XML đã khắc phục xong
                int removedXml = _items.RemoveAll(x =>
                    x.CompanyTaxCode == norm &&
                    x.Kind == "MISSING_XML" &&
                    x.DateFrom.Date >= reqFrom.Date &&
                    x.DateTo.Date <= reqTo.Date);
                if (removedXml > 0) changed = true;
            }

            if (changed) SaveToDiskLocked();
        }
    }

    public void NotifyTokenRefreshed(string taxCode)
    {
        string norm = NormalizeMst(taxCode);
        if (string.IsNullOrWhiteSpace(norm)) return;

        bool woke = false;
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            foreach (var item in _items.Where(x => x.CompanyTaxCode == norm && x.Status == "WAITING_AUTH"))
            {
                item.Status = "PENDING";
                item.NextRetryAtUtc = now.AddSeconds(15);
                woke = true;
            }
            if (woke) SaveToDiskLocked();
        }
        if (woke) SignalWake();
    }

    public int TriggerRetryNow(string taxCode)
    {
        string norm = NormalizeMst(taxCode);
        int count = 0;
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            foreach (var item in _items.Where(x => x.CompanyTaxCode == norm && x.Status != "RUNNING"))
            {
                item.Status = "PENDING";
                if (item.AttemptCount >= item.MaxAttempts) item.AttemptCount = Math.Max(0, item.MaxAttempts - 2);
                item.NextRetryAtUtc = now;
                count++;
            }
            if (count > 0) SaveToDiskLocked();
        }
        if (count > 0) SignalWake();
        return count;
    }

    public bool DismissItem(string taxCode, string itemId)
    {
        string norm = NormalizeMst(taxCode);
        lock (_lock)
        {
            int removed = _items.RemoveAll(x =>
                x.CompanyTaxCode.Equals(norm, StringComparison.OrdinalIgnoreCase) &&
                x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveToDiskLocked();
                return true;
            }
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueItemsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Lỗi nền khi xử lý hàng đợi retry đồng bộ eTax.");
            }

            try
            {
                await _wakeSignal.WaitAsync(TimeSpan.FromSeconds(60), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal async Task ProcessDueItemsAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        List<FdiRetryQueueItem> due;
        lock (_lock)
        {
            // Lấy tối đa 1 mục mỗi công ty ở mỗi lượt để tránh dồn request gây HTTP 429
            due = _items
                .Where(x => x.Status == "PENDING" && (!x.NextRetryAtUtc.HasValue || x.NextRetryAtUtc.Value <= now))
                .GroupBy(x => x.CompanyTaxCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(x => x.NextRetryAtUtc ?? DateTime.MinValue).First())
                .Select(Clone)
                .ToList();
        }

        foreach (var item in due)
        {
            ct.ThrowIfCancellationRequested();
            await ExecuteSingleRetryAsync(item, ct);
        }
    }

    private async Task ExecuteSingleRetryAsync(FdiRetryQueueItem snapshot, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IEInvoiceRepository>();
        var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();

        var company = (await repo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(snapshot.CompanyTaxCode, StringComparison.OrdinalIgnoreCase));
        if (company == null || string.IsNullOrWhiteSpace(company.SavedToken))
        {
            MarkWaitingAuth(snapshot.CompanyTaxCode, "Chưa có token GDT hoạt động — chờ đăng nhập lại cổng Thuế để tự thử lại.");
            return;
        }

        // Nhường cho đồng bộ thủ công / lịch đồng bộ đang chạy trên cùng MST
        if (_syncGate.IsBusy(snapshot.CompanyTaxCode)) return;
        using var lease = await _syncGate.AcquireAsync(snapshot.CompanyTaxCode, "RETRY_QUEUE", ct);

        try
        {
            SetStatus(snapshot.Id, "RUNNING", null, null);
            var req = BuildRetryRequest(snapshot, company.SavedToken);
            var (_, _, _, warnings, fetchResult) = await suite.SyncDetailedAsync(
                snapshot.CompanyTaxCode, req, progress: null, ct: ct);

            bool authFailed = warnings.Any(w =>
                w.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
                w.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase));
            if (authFailed)
            {
                MarkWaitingAuth(snapshot.CompanyTaxCode, "Token GDT đã hết hạn (HTTP 401) — chờ đăng nhập lại để tự thử lại.");
                return;
            }

            bool stillHasError = snapshot.Kind == "FAILED_SLICE"
                ? fetchResult.StreamOutcomes.Any(o => !o.Succeeded)
                : warnings.Any(w =>
                    w.Contains("Không tải được XML gốc", StringComparison.OrdinalIgnoreCase) ||
                    w.Contains("Không tải được chi tiết dòng hàng", StringComparison.OrdinalIgnoreCase));

            if (!stillHasError)
            {
                DismissItem(snapshot.CompanyTaxCode, snapshot.Id);
                _logger.LogInformation("Retry queue hoàn tất thành công {Id} cho MST {Mst}.", snapshot.Id, snapshot.CompanyTaxCode);
            }
            else
            {
                string firstErr = warnings.FirstOrDefault(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
                    ?? snapshot.LastError;
                ScheduleNextBackoff(snapshot.Id, firstErr);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SetStatus(snapshot.Id, "PENDING", null, DateTime.UtcNow.AddMinutes(2));
            throw;
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("401", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("hết hạn", StringComparison.OrdinalIgnoreCase))
            {
                MarkWaitingAuth(snapshot.CompanyTaxCode, "Token GDT đã hết hạn — chờ đăng nhập lại để tự thử lại.");
            }
            else
            {
                ScheduleNextBackoff(snapshot.Id, ex.Message);
            }
        }
    }

    private static FdiSyncRequest BuildRetryRequest(FdiRetryQueueItem item, string token)
    {
        bool soldReg = false, soldSco = false, purReg = false, purSco = false;
        switch (item.Stream.ToUpperInvariant())
        {
            case "SOLD_REGULAR": soldReg = true; break;
            case "SOLD_SCO": soldSco = true; break;
            case "PURCHASE_REGULAR": purReg = true; break;
            case "PURCHASE_SCO": purSco = true; break;
            case "SOLD_ALL": soldReg = true; soldSco = true; break;
            case "PURCHASE_ALL": purReg = true; purSco = true; break;
            default: soldReg = true; soldSco = true; purReg = true; purSco = true; break;
        }

        return new FdiSyncRequest
        {
            Token = token.Trim(),
            From = item.DateFrom.Date,
            To = item.DateTo.Date,
            Type = (soldReg || soldSco) && (purReg || purSco) ? "ALL" : (soldReg || soldSco ? "SOLD" : "PURCHASE"),
            SoldRegular = soldReg,
            SoldSco = soldSco,
            PurchaseRegular = purReg,
            PurchaseSco = purSco,
            SyncDepth = FdiSyncDepthConstants.Full,
            IncludeLines = true,
            DownloadXml = true,
            ForceRefresh = false,
            AutoVerifySuppliers = false
        };
    }

    private void UpsertItemLocked(
        string id,
        string kind,
        string taxCode,
        string stream,
        DateTime from,
        DateTime to,
        int invoiceCount,
        string error,
        DateTime nowUtc)
    {
        var existing = _items.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.DateFrom = from < existing.DateFrom ? from : existing.DateFrom;
            existing.DateTo = to > existing.DateTo ? to : existing.DateTo;
            if (invoiceCount > 0) existing.InvoiceCount = invoiceCount;
            existing.LastError = TrimError(error);
            if (existing.Status != "RUNNING")
            {
                existing.Status = "PENDING";
                existing.NextRetryAtUtc ??= nowUtc.AddMinutes(BackoffMinutes[0]);
            }
            return;
        }

        _items.Add(new FdiRetryQueueItem
        {
            Id = id,
            Kind = kind,
            CompanyTaxCode = taxCode,
            Stream = stream,
            DateFrom = from,
            DateTo = to,
            InvoiceCount = invoiceCount,
            LastError = TrimError(error),
            Status = "PENDING",
            AttemptCount = 0,
            MaxAttempts = 8,
            CreatedAtUtc = nowUtc,
            NextRetryAtUtc = nowUtc.AddMinutes(BackoffMinutes[0])
        });
    }

    private void SetStatus(string id, string status, string? error, DateTime? nextRetryUtc)
    {
        lock (_lock)
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            item.Status = status;
            if (status == "RUNNING") item.LastAttemptAtUtc = DateTime.UtcNow;
            if (error != null) item.LastError = TrimError(error);
            if (nextRetryUtc.HasValue) item.NextRetryAtUtc = nextRetryUtc;
            SaveToDiskLocked();
        }
    }

    private void ScheduleNextBackoff(string id, string error)
    {
        lock (_lock)
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) return;
            item.AttemptCount++;
            item.LastAttemptAtUtc = DateTime.UtcNow;
            item.LastError = TrimError(error);
            if (item.AttemptCount >= item.MaxAttempts)
            {
                item.Status = "EXHAUSTED";
                item.NextRetryAtUtc = null;
            }
            else
            {
                int idx = Math.Min(item.AttemptCount, BackoffMinutes.Length - 1);
                item.Status = "PENDING";
                item.NextRetryAtUtc = DateTime.UtcNow.AddMinutes(BackoffMinutes[idx]);
            }
            SaveToDiskLocked();
        }
    }

    private void MarkWaitingAuth(string taxCode, string message)
    {
        string norm = NormalizeMst(taxCode);
        lock (_lock)
        {
            bool changed = false;
            foreach (var item in _items.Where(x => x.CompanyTaxCode == norm && x.Status is "PENDING" or "RUNNING"))
            {
                item.Status = "WAITING_AUTH";
                item.NextRetryAtUtc = null;
                item.LastError = TrimError(message);
                changed = true;
            }
            if (changed) SaveToDiskLocked();
        }
    }

    private void SignalWake()
    {
        try { _wakeSignal.Release(); } catch (SemaphoreFullException) { }
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_storagePath)) return;
            var json = File.ReadAllText(_storagePath);
            var loaded = JsonSerializer.Deserialize<List<FdiRetryQueueItem>>(json, JsonOpts);
            if (loaded == null) return;
            lock (_lock)
            {
                _items.Clear();
                foreach (var it in loaded)
                {
                    if (it.Status == "RUNNING")
                    {
                        it.Status = "PENDING";
                        it.NextRetryAtUtc = DateTime.UtcNow.AddMinutes(1);
                    }
                    _items.Add(it);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không đọc được tệp hàng đợi retry {Path}.", _storagePath);
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var tmp = _storagePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, JsonOpts));
            File.Move(tmp, _storagePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không lưu được tệp hàng đợi retry {Path}.", _storagePath);
        }
    }

    private static string NormalizeMst(string taxCode) => (taxCode ?? "").Trim().ToUpperInvariant();

    private static string TrimError(string error)
    {
        var s = (error ?? "").Trim();
        return s.Length > 360 ? s[..360] + "…" : s;
    }

    private static FdiRetryQueueItem Clone(FdiRetryQueueItem x) => new()
    {
        Id = x.Id,
        Kind = x.Kind,
        CompanyTaxCode = x.CompanyTaxCode,
        Stream = x.Stream,
        DateFrom = x.DateFrom,
        DateTo = x.DateTo,
        InvoiceCount = x.InvoiceCount,
        LastError = x.LastError,
        Status = x.Status,
        AttemptCount = x.AttemptCount,
        MaxAttempts = x.MaxAttempts,
        CreatedAtUtc = DateTime.SpecifyKind(x.CreatedAtUtc, DateTimeKind.Utc),
        LastAttemptAtUtc = x.LastAttemptAtUtc.HasValue ? DateTime.SpecifyKind(x.LastAttemptAtUtc.Value, DateTimeKind.Utc) : null,
        NextRetryAtUtc = x.NextRetryAtUtc.HasValue ? DateTime.SpecifyKind(x.NextRetryAtUtc.Value, DateTimeKind.Utc) : null
    };
}
