using System.Globalization;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>Đã tìm bảng lương của tháng. Month null là tháng này không có file nào.</summary>
public sealed record PayrollInput(PayrollMonth? Month);

public sealed class Step5ClassificationService(
    IStep5Repository step5Repo,
    IMasterDataRepository masterRepo,
    IEInvoiceRepository invoiceRepo,
    IBankStatementRepository bankRepo,
    ICFlowRepository cflowRepo,
    ITaxDocumentRepository? taxRepo = null)
{
    /// <summary>Kỳ chưa chốt thì chấm lại đối chiếu theo quy tắc hiện tại, để màn hình không hiện kết quả cũ.</summary>
    public async Task<Step5PeriodSnapshotDto> GetCurrentAsync(string taxCode, int month, int year, CancellationToken ct = default)
    {
        var snap = await GetOrEmptyAsync(taxCode, month, year, ct);
        return snap.GeneratedAtUtc == null || AnswerMemory.Locked(snap)
            ? snap
            : snap with { Gate2 = (await PrepareGate2Async(taxCode.Trim(), ct))(snap) };
    }

    public async Task<Step5PeriodSnapshotDto> GetOrEmptyAsync(string taxCode, int month, int year, CancellationToken ct = default)
    {
        var existing = await step5Repo.GetSnapshotAsync(taxCode, month, year, ct);
        if (existing != null) return existing;
        return new Step5PeriodSnapshotDto(
            CompanyTaxCode: taxCode.Trim(),
            Month: month,
            Year: year,
            PeriodKey: $"T{month:D2}.{year:D4}",
            Summary: new Step5SummaryDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            Entries: [],
            MissingInvoices: [],
            GeneratedAtUtc: null,
            Gate2: null,
            Approval: new PeriodApprovalDto(PeriodApprovalStatus.Draft, null, null, null, null, null));
    }

    /// <summary>Đủ cho mọi công ty dịch vụ. Cắt bớt ở đây là mất chứng từ mà không ai biết.</summary>
    internal const int MaxRows = 200_000;

    public async Task<Step5PeriodSnapshotDto> RunClassificationAsync(
        string taxCode,
        int month,
        int year,
        bool preserveManualEdits = true,
        CancellationToken ct = default,
        PayrollInput? payroll = null)
    {
        var mst = taxCode.Trim();
        var startDate = new DateTime(year, month, 1);
        var endDate = startDate.AddMonths(1).AddDays(-1);

        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var previousSnap = await step5Repo.GetSnapshotAsync(mst, month, year, ct);
        var existingSnap = preserveManualEdits ? previousSnap : null;
        var manualIds = (existingSnap?.Entries ?? [])
            .Where(e => e.Status == Step5EntryStatus.ManuallyEdited)
            .Select(e => e.EntryId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var (purchaseInvoices, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = startDate, DateTo = endDate, Limit = MaxRows
        }, includeLines: true);
        var (soldInvoices, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = startDate, DateTo = endDate, Limit = MaxRows
        }, includeLines: true);

        // Nạp danh sách hóa đơn cả năm (nhẹ, không cần lines) để tra cứu chéo ngày HĐ gốc & chuỗi thay thế/điều chỉnh chéo quý
        var yearStart = new DateTime(year - 1, 1, 1);
        var yearEnd = new DateTime(year, 12, 31);
        var (allPurchasePool, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = yearStart, DateTo = yearEnd, Limit = MaxRows
        }, includeLines: false);
        var (allSoldPool, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = yearStart, DateTo = yearEnd, Limit = MaxRows
        }, includeLines: false);

        var bankTxs = await bankRepo.GetTransactionsAsync(mst, year: year, month: month, limit: MaxRows, ct: ct);
        var contracts = await cflowRepo.GetContractsAsync(mst, ct);
        var milestones = await cflowRepo.GetMilestonesAsync(mst, null, ct);
        var links = await cflowRepo.GetLinksAsync(mst, ct);
        var cflowProjects = await cflowRepo.GetProjectsAsync(mst, ct);

        var projectLookup = BuildProjectLookup(master.Projects, cflowProjects);
        var now = DateTime.UtcNow;
        var entries = new List<Step5EntryDto>();

        // 1. Giữ nguyên 1 dòng cho MỌI hóa đơn mua vào (bao gồm bị thay thế = KKK / KHT theo NĐ 254/2026)
        foreach (var inv in purchaseInvoices)
        {
            var entryId = $"INV_P:{inv.Id}";
            entries.Add(await BuildInvoiceEntryAsync(mst, entryId, Step5SourceType.InvoicePurchase, inv, allPurchasePool, master, links, contracts, projectLookup, now, ct,
                createPartner: !manualIds.Contains(entryId)));
        }

        // 2. Giữ nguyên 1 dòng cho MỌI hóa đơn bán ra
        foreach (var inv in soldInvoices)
        {
            var entryId = $"INV_S:{inv.Id}";
            entries.Add(await BuildInvoiceEntryAsync(mst, entryId, Step5SourceType.InvoiceSold, inv, allSoldPool, master, links, contracts, projectLookup, now, ct,
                createPartner: !manualIds.Contains(entryId)));
        }

        // 3. Giao dịch sao kê ngân hàng
        var paidInvoices = allPurchasePool.ToLookup(i => i.Shdon);
        var collectedInvoices = allSoldPool.ToLookup(i => i.Shdon);
        var receipts = taxRepo == null ? [] : BankPaymentHints.Receipts(await taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
        {
            UserName = mst, NgayLapGNTFrom = startDate.AddDays(-31), NgayLapGNTTo = endDate.AddDays(1).AddSeconds(-1)
        }));
        var paidTaxes = BankPaymentHints.Match(receipts, bankTxs);
        foreach (var tx in bankTxs)
        {
            var isIn = tx.CreditAmount > 0m && tx.DebitAmount <= 0m;
            entries.Add(await BuildBankEntryAsync(mst, $"BANK:{tx.Id}", isIn ? Step5SourceType.BankIn : Step5SourceType.BankOut, tx, master,
                contracts, projectLookup, isIn ? collectedInvoices : paidInvoices, paidTaxes.GetValueOrDefault(tx.Id), now, ct));
        }

        // 4. Bảng lương và BHXH của tháng
        var notes = new List<string>();
        var keepPayroll = payroll == null || payroll.Month?.Problem == PayrollReader.Unavailable;
        if (payroll?.Month is { } sheet)
        {
            var people = new Dictionary<string, (string, bool)>();
            foreach (var p in sheet.People.Where(p => p.Contractor))
            {
                var (code, pending, _) = await ResolvePartnerAsync(mst, MasterPartnerKind.Supplier, p.TaxCode, p.Name, master,
                    !manualIds.Contains($"{PayrollPosting.Prefix}KHOAN:{PayrollPosting.KeyOf(p)}"), ct);
                people[PayrollPosting.KeyOf(p)] = (code, pending);
            }
            entries.AddRange(PayrollPosting.Build(sheet, master, month, year, now, p => people.GetValueOrDefault(PayrollPosting.KeyOf(p), ("", false))));
            if (PayrollPosting.NoteFor(sheet, month) is { Length: > 0 } note) notes.Add(note);
        }
        else if (payroll == null && previousSnap?.Notes is { } old)
            notes.AddRange(old.Where(n => n.StartsWith(PayrollPosting.NotePrefix, StringComparison.Ordinal)));

        // Chỉ nhắc khi tháng này đã có sao kê, chưa gửi sao kê thì đương nhiên chưa ghép được.
        if (bankTxs.Count > 0)
            notes.AddRange(receipts.Where(r => r.PaidOn >= startDate && r.PaidOn <= endDate && !paidTaxes.Values.Contains(r))
                .Select(r => $"Giấy nộp tiền thuế {r.Number} ngày {r.PaidOn:dd/MM/yyyy} số tiền {r.Amount:#,##0} đ chưa thấy trên sao kê."));

        var missing = DetectMissingInvoices(startDate, endDate, contracts, milestones, purchaseInvoices, soldInvoices);

        var thisMonth = new DateTime(year, month, 1);
        var answered = (await AnswerMemory.LoadAsync(step5Repo, mst, thisMonth.AddMonths(-AnswerMemory.Months), thisMonth.AddMonths(-1), ct))
            .Values.SelectMany(s => s.Entries).ToList();

        // Chạy phân loại mất vài giây. Lấy lại bản mới nhất lúc ghi để không đè câu trả lời hay dòng vừa sửa trong lúc đó.
        var saved = await step5Repo.UpdateSnapshotAsync(mst, month, year, latest =>
        {
            var fresh = keepPayroll
                ? entries.Where(e => e.SourceType != Step5SourceType.Payroll)
                    .Concat((latest?.Entries ?? []).Where(e => e.SourceType == Step5SourceType.Payroll)).ToList()
                : entries;
            var ordered = CarryOver(fresh, latest, preserveManualEdits)
                .OrderBy(e => e.DocDate, StringComparer.Ordinal)
                .ThenBy(e => e.SourceType, StringComparer.Ordinal)
                .ThenBy(e => e.DocNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var same = SameEntries(latest?.Entries, ordered);
            // Kỳ đã trình hoặc duyệt mà số liệu không đổi thì để nguyên, tự điền thêm là phải duyệt lại.
            if (!preserveManualEdits || !same || !AnswerMemory.Locked(latest)) AnswerMemory.Fill(ordered, answered);
            return new Step5PeriodSnapshotDto(
                CompanyTaxCode: mst,
                Month: month,
                Year: year,
                PeriodKey: $"T{month:D2}.{year:D4}",
                Summary: LocalJsonStep5Repository.RecomputeSummary(ordered, missing.Count),
                Entries: ordered,
                MissingInvoices: missing,
                GeneratedAtUtc: now,
                Gate2: Step5ValidationService.Evaluate(ordered, master, contracts, milestones, missing),
                Approval: (!preserveManualEdits ? null : same ? latest?.Approval : IStep5Repository.Reopen(latest?.Approval))
                    ?? new PeriodApprovalDto(PeriodApprovalStatus.Draft, null, null, null, null, null),
                Notes: notes);
        }, ct);
        return saved!;
    }

    private static bool SameEntries(IReadOnlyList<Step5EntryDto>? before, IReadOnlyList<Step5EntryDto> after)
    {
        if (before == null || before.Count != after.Count) return false;
        var old = before.ToDictionary(e => e.EntryId, StringComparer.OrdinalIgnoreCase);
        return after.All(e => old.TryGetValue(e.EntryId, out var o) && o with { UpdatedAtUtc = e.UpdatedAtUtc } == e);
    }

    private const string InvoiceChanged = "Hóa đơn đã đổi trên cổng thuế sau khi sửa tay, kế toán xem lại";
    private const string PayrollChanged = "Bảng lương đã đổi sau khi sửa tay, kế toán xem lại";

    /// <summary>Giữ phần kế toán sửa, nhưng số tiền và trạng thái luôn theo hóa đơn mới nhất.</summary>
    private static Step5EntryDto KeepInvoiceEdit(Step5EntryDto fresh, Step5EntryDto edited)
    {
        // Hóa đơn vừa bị thay thế hoặc hủy thì không còn được hạch toán, kể cả khi đã sửa tay.
        if (fresh.InvoiceStatusCode is 4 or 6 && edited.InvoiceStatusCode != fresh.InvoiceStatusCode) return fresh;
        if ((edited.InvoiceStatusCode, edited.PreTaxAmount, edited.VatAmount, edited.TotalAmount) ==
            (fresh.InvoiceStatusCode, fresh.PreTaxAmount, fresh.VatAmount, fresh.TotalAmount)) return edited;
        return edited with
        {
            InvoiceStatusCode = fresh.InvoiceStatusCode, InvoiceStatusText = fresh.InvoiceStatusText,
            PreTaxAmount = fresh.PreTaxAmount, VatAmount = fresh.VatAmount, TotalAmount = fresh.TotalAmount,
            VatRateText = fresh.VatRateText, Currency = fresh.Currency, ExchangeRate = fresh.ExchangeRate,
            OriginalTotal = fresh.OriginalTotal, OriginalPreTax = fresh.OriginalPreTax, OriginalVat = fresh.OriginalVat,
            InspectionResult = fresh.InspectionResult, InformationNote = fresh.InformationNote,
            ReviewReason = fresh.SourceType == Step5SourceType.Payroll ? PayrollChanged : InvoiceChanged
        };
    }

    /// <summary>Giữ dòng kế toán đã sửa, xác nhận của kế toán và câu trả lời của khách khi phân loại lại.</summary>
    private static IEnumerable<Step5EntryDto> CarryOver(List<Step5EntryDto> fresh, Step5PeriodSnapshotDto? latest, bool preserveManualEdits)
    {
        if (latest == null) return fresh;
        static bool IsBank(Step5EntryDto e) => e.SourceType is Step5SourceType.BankIn or Step5SourceType.BankOut;
        var bank = BankEntryMatcher.Match(fresh.Where(IsBank).ToList(), latest.Entries.Where(e => IsBank(e) &&
            (e.Status == Step5EntryStatus.ManuallyEdited || e.CustomerAnswer.Length > 0 || e.AutoFillOff || e.ConfirmedBy.Length > 0)));
        var manualInvoices = latest.Entries.Where(e => !IsBank(e) && e.Status == Step5EntryStatus.ManuallyEdited)
            .ToDictionary(e => e.EntryId, StringComparer.OrdinalIgnoreCase);
        var confirmed = latest.Entries.Where(e => !IsBank(e) && e.ConfirmedBy.Length > 0).ToDictionary(e => e.EntryId, StringComparer.OrdinalIgnoreCase);

        return fresh.Select(e =>
        {
            if (!IsBank(e))
            {
                if (!preserveManualEdits) return e;
                if (manualInvoices.TryGetValue(e.EntryId, out var edited)) return KeepInvoiceEdit(e, edited);
                // Đã bấm Đúng mà số tiền, tài khoản không đổi thì khỏi hỏi lại.
                return e.Status == Step5EntryStatus.NeedsReview && confirmed.TryGetValue(e.EntryId, out var ok) &&
                       (ok.DebitAccount, ok.CreditAccount, ok.TotalAmount, ok.InvoiceStatusCode) == (e.DebitAccount, e.CreditAccount, e.TotalAmount, e.InvoiceStatusCode)
                    ? Confirmed(e, ok.ConfirmedBy) : e;
            }
            if (!bank.TryGetValue(e.EntryId, out var old)) return e;
            if (preserveManualEdits && old.Status == Step5EntryStatus.ManuallyEdited)
            {
                var kept = old with { EntryId = e.EntryId, SourceId = e.SourceId, BankKey = e.BankKey };
                // Dòng sửa tay từ trước khi web nhận biết ngoại tệ: vẫn phải nhập tỷ giá.
                return IsForeignBank(e) && !IsForeignBank(old)
                    ? kept with { Currency = e.Currency, OriginalTotal = e.OriginalTotal, OriginalPreTax = e.OriginalPreTax, ReviewReason = e.ReviewReason }
                    : kept;
            }
            if (preserveManualEdits && old.ConfirmedBy.Length > 0 && (old.DebitAccount, old.CreditAccount) == (e.DebitAccount, e.CreditAccount))
                e = Confirmed(e, old.ConfirmedBy);
            if (old.AutoFillOff) e = e with { AutoFillOff = true };
            return old.CustomerAnswer.Length > 0
                ? MonthOverviewService.WithAnswer(e, old.CustomerAnswer, old.AnsweredBy, old.AnsweredAtUtc, old.AutoAnswered)
                : e;
        });
    }

    private static Step5EntryDto Confirmed(Step5EntryDto e, string actor) =>
        e with { Status = Step5EntryStatus.AutoMatched, ReviewReason = "", ConfirmedBy = actor };

    /// <summary>
    /// Kế toán bấm "Đúng" khi định khoản web đề xuất đã đúng. Khác với sửa tay: không đổi MatchOrigin,
    /// để bộ xuất AMIS vẫn tự chọn TK 112 con, tách phí thẻ và ghép chuyển tiền nội bộ.
    /// </summary>
    public async Task<Step5EntryDto?> ConfirmEntryAsync(string taxCode, int month, int year, string entryId, string actor, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var updated = await step5Repo.UpdateEntryAsync(mst, month, year, entryId, cur => cur.Status == Step5EntryStatus.NeedsReview
            ? Confirmed(cur, actor) with { UpdatedAtUtc = DateTime.UtcNow }
            : cur, ct);
        if (updated != null) await EvaluateGate2Async(mst, month, year, ct);
        return updated;
    }

    /// <summary>Các tháng đã phân loại mà vẫn còn lỗi chặn, để hỏi lại trước khi xuất file nhập AMIS.</summary>
    public async Task<List<string>> BlockedMonthsAsync(string taxCode, int year, IEnumerable<int> months, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var evaluate = await PrepareGate2Async(mst, ct);
        var blocked = new List<string>();
        foreach (var m in months.Distinct().Order())
        {
            var snap = await step5Repo.GetSnapshotAsync(mst, m, year, ct);
            if (snap?.GeneratedAtUtc == null) continue;
            var count = evaluate(snap).Checks.Where(c => c.Status == GateCheckStatus.Blocker).Sum(c => c.AffectedCount);
            if (count > 0) blocked.Add($"T{m:D2} ({count} dòng)");
        }
        return blocked;
    }

    public async Task<Gate2ReportDto> EvaluateGate2Async(string taxCode, int month, int year, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var evaluate = await PrepareGate2Async(mst, ct);
        var saved = await step5Repo.UpdateSnapshotAsync(mst, month, year,
            snap => snap?.GeneratedAtUtc == null ? null : snap with { Gate2 = evaluate(snap) }, ct);
        return saved?.Gate2 ?? evaluate(await GetOrEmptyAsync(mst, month, year, ct));
    }

    private async Task<Func<Step5PeriodSnapshotDto, Gate2ReportDto>> PrepareGate2Async(string mst, CancellationToken ct)
    {
        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var contracts = await cflowRepo.GetContractsAsync(mst, ct);
        var milestones = await cflowRepo.GetMilestonesAsync(mst, null, ct);
        return snap => Step5ValidationService.Evaluate(snap.Entries, master, contracts, milestones, snap.MissingInvoices);
    }

    private const string NoData = "Chưa có dữ liệu phân loại Bước 5 cho kỳ này.";

    public async Task<Step5PeriodSnapshotDto> SubmitForApprovalAsync(string taxCode, int month, int year, string actor, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var evaluate = await PrepareGate2Async(mst, ct);
        return (await step5Repo.UpdateSnapshotAsync(mst, month, year, snap =>
        {
            if (snap == null) throw new InvalidOperationException(NoData);
            if (snap.Approval?.Status == PeriodApprovalStatus.Approved)
                throw new InvalidOperationException("Kỳ này Kế toán trưởng đã duyệt, không cần trình lại.");
            var gate2 = evaluate(snap);
            if (!gate2.CanSubmit)
                throw new InvalidOperationException($"Không thể trình Kế toán trưởng duyệt: {BlockedBy(gate2)}");
            return snap with
            {
                Gate2 = gate2,
                Approval = new PeriodApprovalDto(PeriodApprovalStatus.Submitted, actor, DateTime.UtcNow, null, null, null)
            };
        }, ct))!;
    }

    public async Task<Step5PeriodSnapshotDto> ApprovePeriodAsync(string taxCode, int month, int year, string actor, string? note, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var evaluate = await PrepareGate2Async(mst, ct);
        return (await step5Repo.UpdateSnapshotAsync(mst, month, year, snap =>
        {
            if (snap == null) throw new InvalidOperationException(NoData);
            var gate2 = evaluate(snap);
            if (!gate2.CanSubmit)
                throw new InvalidOperationException($"Không thể phê duyệt: {BlockedBy(gate2)}");
            return snap with
            {
                Gate2 = gate2,
                Approval = new PeriodApprovalDto(PeriodApprovalStatus.Approved, snap.Approval?.SubmittedBy ?? actor,
                    snap.Approval?.SubmittedAtUtc ?? DateTime.UtcNow, actor, DateTime.UtcNow, note?.Trim())
            };
        }, ct))!;
    }

    private static string BlockedBy(Gate2ReportDto gate2)
    {
        var blockers = gate2.Checks.Where(c => c.Status == GateCheckStatus.Blocker).Select(c => c.Detail).ToList();
        return blockers.Count == 0 ? "kỳ này chưa có chứng từ nào." : $"còn {blockers.Count} lỗi CHẶN tại Cổng 2. {string.Join(" ", blockers)}";
    }

    public async Task<Step5PeriodSnapshotDto> RejectPeriodAsync(string taxCode, int month, int year, string actor, string? note, CancellationToken ct = default) =>
        (await step5Repo.UpdateSnapshotAsync(taxCode.Trim(), month, year, snap => snap == null
            ? throw new InvalidOperationException(NoData)
            : snap with
            {
                Approval = new PeriodApprovalDto(PeriodApprovalStatus.Rejected, snap.Approval?.SubmittedBy, snap.Approval?.SubmittedAtUtc,
                    actor, DateTime.UtcNow, string.IsNullOrWhiteSpace(note) ? "Trả lại nhân viên rà soát bổ sung." : note.Trim())
            }, ct))!;

    public async Task<Step5EntryDto?> UpdateEntryAsync(
        string taxCode,
        int month,
        int year,
        string entryId,
        UpdateStep5EntryRequest req,
        CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct);
        if (snap == null) return null;

        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var projectName = "";
        var pCode = (req.ProjectCode ?? "").Trim();
        if (!string.IsNullOrEmpty(pCode))
            projectName = master.Projects.FirstOrDefault(p => p.ProjectCode.Equals(pCode, StringComparison.OrdinalIgnoreCase))?.ProjectName ?? "";

        var updated = await step5Repo.UpdateEntryAsync(mst, month, year, entryId, cur =>
        {
            var debit = string.IsNullOrWhiteSpace(req.DebitAccount) ? cur.DebitAccount : req.DebitAccount.Trim();
            var credit = string.IsNullOrWhiteSpace(req.CreditAccount) ? cur.CreditAccount : req.CreditAccount.Trim();
            var vat = req.VatAccount != null ? req.VatAccount.Trim() : cur.VatAccount;
            var partnerCode = req.PartnerCode != null ? req.PartnerCode.Trim() : cur.PartnerCode;
            var partnerName = req.PartnerName != null ? req.PartnerName.Trim() : cur.PartnerName;
            var voucherType = !string.IsNullOrWhiteSpace(req.AmisVoucherType) ? req.AmisVoucherType.Trim() : cur.AmisVoucherType;
            var desc = !string.IsNullOrWhiteSpace(req.Description) ? req.Description.Trim() : cur.Description;
            var isShared = req.IsSharedVat ?? cur.IsSharedVat;
            var foreignBank = IsForeignBank(cur);
            var rate = foreignBank && req.ExchangeRate is > 1m ? req.ExchangeRate.Value : cur.ExchangeRate;
            var total = foreignBank && rate > 1m ? Math.Round(cur.OriginalTotal * rate, 0, MidpointRounding.AwayFromZero) : cur.TotalAmount;
            var declYear = !string.IsNullOrWhiteSpace(req.DeclarationYear) ? req.DeclarationYear.Trim() : cur.DeclarationYear;
            var declQuarter = !string.IsNullOrWhiteSpace(req.DeclarationQuarter) ? req.DeclarationQuarter.Trim() : cur.DeclarationQuarter;
            var relRef = req.RelatedInvoiceRef != null ? req.RelatedInvoiceRef.Trim() : cur.RelatedInvoiceRef;
            var relDate = req.RelatedInvoiceDate != null ? req.RelatedInvoiceDate.Trim() : cur.RelatedInvoiceDate;
            var costBucket = !string.IsNullOrWhiteSpace(req.CostBucket) ? req.CostBucket.Trim() : InferCostBucket(debit, credit);

            bool isDirect632 = debit.StartsWith("632", StringComparison.Ordinal) &&
                               (credit.StartsWith("331", StringComparison.Ordinal) || credit.StartsWith("152", StringComparison.Ordinal));
            bool exclude = declQuarter.Equals("KKK", StringComparison.OrdinalIgnoreCase) ||
                           debit.Equals("KHT", StringComparison.OrdinalIgnoreCase);

            return cur with
            {
                DebitAccount = debit,
                CreditAccount = credit,
                VatAccount = vat,
                PartnerCode = partnerCode,
                PartnerName = partnerName,
                ProjectCode = pCode,
                ProjectName = projectName,
                AmisVoucherType = voucherType,
                Description = desc,
                IsSharedVat = isShared,
                SharedVatChosen = cur.SharedVatChosen || isShared != cur.IsSharedVat,
                ExchangeRate = rate,
                TotalAmount = total,
                PreTaxAmount = foreignBank ? total : cur.PreTaxAmount,
                DeclarationYear = declYear,
                DeclarationQuarter = declQuarter,
                RelatedInvoiceRef = relRef,
                RelatedInvoiceDate = relDate,
                ExcludeFromAmis = exclude,
                CostBucket = costBucket,
                MatchOrigin = "MANUAL",
                Status = isDirect632 ? Step5EntryStatus.Blocked : Step5EntryStatus.ManuallyEdited,
                ReviewReason = isDirect632 ? "CHẶN: Không được ghi thẳng Nợ 632 đối ứng 331/152 (phải đi qua 154)." : "",
                UpdatedAtUtc = DateTime.UtcNow
            };
        }, ct);

        if (updated != null && req.SaveAsRule && !string.IsNullOrWhiteSpace(updated.DebitAccount) &&
            !string.IsNullOrWhiteSpace(updated.CreditAccount) && !updated.ExcludeFromAmis)
        {
            var keywords = !string.IsNullOrWhiteSpace(req.RuleKeywords)
                ? req.RuleKeywords.Trim()
                : BuildRuleKeywordFromEntry(updated);
            var group = string.IsNullOrWhiteSpace(req.RuleGroupName) ? GuessGroupFromSource(updated.SourceType) : req.RuleGroupName.Trim();
            // Sửa lại cùng đối tác thì cập nhật quy tắc đã học, không đẻ thêm quy tắc trái ngược.
            var learned = master.Rules.FirstOrDefault(r => IsLearned(r) &&
                AmisMasterExcelParser.Norm(r.Keywords) == AmisMasterExcelParser.Norm(keywords) &&
                AmisMasterExcelParser.Norm(r.GroupName) == AmisMasterExcelParser.Norm(group) &&
                FitsMoneyDirection(r.DebitAccount, r.CreditAccount, updated.SourceType));
            await masterRepo.UpsertRuleAsync(mst, new UpsertRuleRequest(
                RuleCode: learned?.RuleCode,
                GroupName: group,
                TransactionName: updated.Description.Length > 60 ? updated.Description[..60] : updated.Description,
                DetectionHint: $"{LearnedPrefix} ({updated.PartnerName})",
                AmisVoucherType: updated.AmisVoucherType,
                DebitAccount: updated.DebitAccount,
                CreditAccount: updated.CreditAccount,
                PartnerType: updated.SourceType is Step5SourceType.InvoiceSold or Step5SourceType.BankIn ? "Khách hàng" : "Nhà cung cấp",
                Keywords: keywords,
                Notes: "Tự động lưu từ Bước 5",
                IsActive: true), ct);
        }

        // Re-evaluate Gate 2 after every edit
        await EvaluateGate2Async(mst, month, year, ct);
        return updated;
    }

    public async Task<Step5EntryDto> BuildInvoiceEntryAsync(
        string companyTaxCode,
        string entryId,
        string sourceType,
        FdiInvoiceEntity inv,
        IReadOnlyList<FdiInvoiceEntity> invoicePool,
        MasterSnapshotDto master,
        IReadOnlyList<DocumentProjectLinkRowDto> links,
        IReadOnlyList<ContractRowDto> contracts,
        Dictionary<string, string> projectLookup,
        DateTime now,
        CancellationToken ct,
        bool createPartner = true)
    {
        bool isSold = sourceType == Step5SourceType.InvoiceSold;
        var partnerTax = (isSold ? inv.Nmmst : inv.Nbmst)?.Trim() ?? "";
        var partnerName = (isSold ? inv.Nmten : inv.Nbten)?.Trim() ?? "";
        var desiredKind = isSold ? MasterPartnerKind.Customer : MasterPartnerKind.Supplier;

        var invDate = inv.Tdlap ?? DateTime.Today;
        var invYear = invDate.Year.ToString();
        var invQuarter = (((invDate.Month - 1) / 3) + 1).ToString();
        var statusText = InvoiceStatusLabel(inv.Tthai);
        var inspectionText = FdiInvoiceAuditEngine.GetInvoiceProcessingStatusText(inv.Ttxly);
        var invSymbol = (inv.Khhdon ?? "").Trim();
        var invNo = inv.Shdon > 0 ? inv.Shdon.ToString(CultureInfo.InvariantCulture) : "";
        var docNumber = !string.IsNullOrEmpty(invSymbol) && !string.IsNullOrEmpty(invNo)
            ? $"{invSymbol}-{invNo}"
            : $"{invSymbol}{invNo}";

        var (relRef, relDate, infoNote, origDate) = ResolveRelatedInvoiceMetadata(inv, invoicePool, isSold);

        // Xử lý tiền nguyên tệ (USD) và tiền quy đổi (VNĐ)
        var (preTax, vat, total, currency, exchangeRate, origPreTax, origVat, origTotal, itemDescription, lineVatRateHint) =
            ExtractAmountsAndItemDescription(inv, isSold, docNumber, partnerName);

        var vatRateText = ResolveVatRateText(preTax, vat, lineVatRateHint);

        // Kỳ kê khai: nếu là HĐ thay thế / điều chỉnh cho HĐ gốc ở quý trước -> kê khai vào kỳ gốc (chuẩn NĐ 126 / mẫu VAT THL)
        var declYear = invYear;
        var declQuarter = invQuarter;
        if (inv.Tthai is 2 or 3 && origDate.HasValue)
        {
            var oYear = origDate.Value.Year.ToString();
            var oQuarter = (((origDate.Value.Month - 1) / 3) + 1).ToString();
            if (oYear != invYear || oQuarter != invQuarter)
            {
                declYear = oYear;
                declQuarter = oQuarter;
            }
        }

        // HĐ bị thay thế (4), bị hủy (6), hoặc HĐ điều chỉnh thông tin 0 đồng -> giữ nguyên dòng trên bảng kê, gán KKK & KHT
        bool isZeroInfoAdjustment = inv.Tthai == 3 && preTax == 0m && vat == 0m && total == 0m;
        if (inv.Tthai is 4 or 6 || isZeroInfoAdjustment)
        {
            var kkkQuarter = inv.Tthai is 4 or 6 ? "KKK" : declQuarter;
            return new Step5EntryDto(
                EntryId: entryId,
                SourceType: sourceType,
                SourceId: inv.Id,
                DocDate: invDate.ToString("yyyy-MM-dd"),
                DocNumber: docNumber,
                Description: itemDescription,
                PartnerTaxCode: partnerTax,
                PartnerName: partnerName,
                PartnerCode: "",
                PartnerPendingAmis: false,
                ProjectCode: "",
                ProjectName: "",
                DebitAccount: "KHT",
                CreditAccount: "KHT",
                VatAccount: "",
                PreTaxAmount: preTax,
                VatAmount: vat,
                TotalAmount: total,
                AmisVoucherType: "Không hạch toán (KHT)",
                MatchedRuleCode: "ND254",
                MatchOrigin: "INV_REPLACED",
                Status: Step5EntryStatus.AutoMatched,
                ReviewReason: inv.Tthai == 4
                    ? "HĐ bị thay thế — giữ trên bảng kê (KKK), không hạch toán AMIS (KHT)."
                    : inv.Tthai == 6
                        ? "HĐ đã hủy — giữ trên bảng kê (KKK), không hạch toán AMIS (KHT)."
                        : "HĐ điều chỉnh thông tin 0đ — giữ trên bảng kê, không sinh bút toán số tiền (KHT).",
                UpdatedAtUtc: now,
                InvoiceStatusCode: inv.Tthai,
                InvoiceStatusText: statusText,
                DeclarationYear: declYear,
                DeclarationQuarter: kkkQuarter,
                RelatedInvoiceRef: relRef,
                RelatedInvoiceDate: relDate,
                IsSharedVat: !isSold,
                ExcludeFromAmis: true,
                VatRateText: vatRateText,
                CostBucket: "NONE",
                InvoiceSymbol: invSymbol,
                InvoiceNo: invNo,
                InspectionResult: inspectionText,
                InformationNote: infoNote,
                Currency: currency,
                ExchangeRate: exchangeRate,
                OriginalTotal: origTotal,
                OriginalPreTax: origPreTax,
                OriginalVat: origVat,
                IsContractorTax: false);
        }

        var (partnerCode, pendingAmis, partnerNote) = await ResolvePartnerAsync(
            companyTaxCode, desiredKind, partnerTax, partnerName, master, createPartner, ct);

        var semanticText = $"{itemDescription} {inv.GhiChu}".Trim();

        // Project resolution: CFlow link -> CFlow contract by partner tax -> description text match (NEVER guess temporary codes)
        var projectCode = links.FirstOrDefault(l => l.SourceId == inv.Id)?.ProjectCode ?? "";
        if (string.IsNullOrEmpty(projectCode))
            projectCode = MatchProjectFromText(semanticText, projectLookup);
        var contractProjects = ProjectsOf(contracts, partnerTax);
        if (string.IsNullOrEmpty(projectCode) && contractProjects.Count == 1)
            projectCode = contractProjects[0];

        projectLookup.TryGetValue(projectCode, out var projectName);

        var (ruleCode, origin, debit, credit, voucher) = MatchRuleOrLedger(
            sourceType, semanticText, partnerName, partnerTax, master.Rules, master.LedgerHints);

        var vatAcc = vat != 0m ? (isSold ? "33311" : "1331") : "";
        bool isSharedVat = !isSold && string.IsNullOrEmpty(projectCode) &&
                           (debit.StartsWith("642", StringComparison.Ordinal) ||
                            debit.StartsWith("242", StringComparison.Ordinal) ||
                            debit.StartsWith("153", StringComparison.Ordinal) ||
                            debit.StartsWith("156", StringComparison.Ordinal) ||
                            debit.StartsWith("635", StringComparison.Ordinal));
        bool isDirect632 = debit.StartsWith("632", StringComparison.Ordinal) &&
                           (credit.StartsWith("331", StringComparison.Ordinal) || credit.StartsWith("152", StringComparison.Ordinal));

        var reasons = new List<string>();
        if (isDirect632) reasons.Add("CHẶN: Không được ghi thẳng Nợ 632 đối ứng 331/152");
        if (string.IsNullOrEmpty(partnerCode) && !isSold) reasons.Add("Thiếu mã đối tượng");
        if (pendingAmis) reasons.Add("Đối tượng mới (Chờ nhập AMIS)");
        if (partnerNote.Length > 0) reasons.Add(partnerNote);
        if (debit.StartsWith("154", StringComparison.Ordinal) && string.IsNullOrEmpty(projectCode))
            reasons.Add(contractProjects.Count > 1
                ? $"Đối tác có {contractProjects.Count} công trình ({string.Join(", ", contractProjects)}), chọn đúng mã"
                : "Chưa gắn mã công trình (để dòng chờ KTT)");
        if (credit.StartsWith("5113", StringComparison.Ordinal) && master.Projects.Count > 0 && string.IsNullOrEmpty(projectCode))
            reasons.Add("Chưa gắn mã công trình (để dòng chờ KTT)");
        if (inv.Tthai is 2 or 3 && !string.IsNullOrEmpty(relRef))
            reasons.Add($"Tham chiếu HĐ gốc {relRef}{(string.IsNullOrEmpty(relDate) ? "" : $" ({relDate})")}");
        if (origin == "DEFAULT") reasons.Add("Chưa khớp quy tắc hạch toán");

        var status = isDirect632
            ? Step5EntryStatus.Blocked
            : (reasons.Count == 0 ? Step5EntryStatus.AutoMatched : Step5EntryStatus.NeedsReview);

        return new Step5EntryDto(
            EntryId: entryId,
            SourceType: sourceType,
            SourceId: inv.Id,
            DocDate: invDate.ToString("yyyy-MM-dd"),
            DocNumber: docNumber,
            Description: itemDescription,
            PartnerTaxCode: partnerTax,
            PartnerName: partnerName,
            PartnerCode: partnerCode,
            PartnerPendingAmis: pendingAmis,
            ProjectCode: projectCode,
            ProjectName: projectName ?? "",
            DebitAccount: debit,
            CreditAccount: credit,
            VatAccount: vatAcc,
            PreTaxAmount: preTax,
            VatAmount: vat,
            TotalAmount: total,
            AmisVoucherType: voucher,
            MatchedRuleCode: ruleCode,
            MatchOrigin: origin,
            Status: status,
            ReviewReason: string.Join(" · ", reasons),
            UpdatedAtUtc: now,
            InvoiceStatusCode: inv.Tthai,
            InvoiceStatusText: statusText,
            DeclarationYear: declYear,
            DeclarationQuarter: declQuarter,
            RelatedInvoiceRef: relRef,
            RelatedInvoiceDate: relDate,
            IsSharedVat: isSharedVat,
            ExcludeFromAmis: false,
            VatRateText: vatRateText,
            CostBucket: InferCostBucket(debit, credit),
            InvoiceSymbol: invSymbol,
            InvoiceNo: invNo,
            InspectionResult: inspectionText,
            InformationNote: infoNote,
            Currency: currency,
            ExchangeRate: exchangeRate,
            OriginalTotal: origTotal,
            OriginalPreTax: origPreTax,
            OriginalVat: origVat,
            IsContractorTax: false);
    }

    private async Task<Step5EntryDto> BuildBankEntryAsync(
        string companyTaxCode,
        string entryId,
        string sourceType,
        BankTransactionRowDto tx,
        MasterSnapshotDto master,
        IReadOnlyList<ContractRowDto> contracts,
        Dictionary<string, string> projectLookup,
        ILookup<int, FdiInvoiceEntity> invoicesByNo,
        TaxReceipt? taxReceipt,
        DateTime now,
        CancellationToken ct)
    {
        bool isIn = sourceType == Step5SourceType.BankIn;
        var amount = isIn ? tx.CreditAmount : tx.DebitAmount;
        var partnerTax = tx.CounterpartyTaxCode?.Trim() ?? "";
        var partnerName = tx.CounterpartyName?.Trim() ?? "";

        var (ruleCode, origin, debit, credit, voucher) = MatchRuleOrLedger(
            sourceType, tx.Description, partnerName, partnerTax, master.Rules, master.LedgerHints);

        // Nội dung ghi rõ số hóa đơn, trùng cả tiền lẫn đối tác: chắc chắn là thanh toán hóa đơn đó.
        if (origin == "DEFAULT" && BankEntryMatcher.FindPaidInvoice(tx, isIn, invoicesByNo) is { } paid)
        {
            (ruleCode, origin) = ($"HD_{paid.Shdon}", "BUILTIN");
            partnerTax = (isIn ? paid.Nmmst : paid.Nbmst)?.Trim() ?? partnerTax;
            partnerName = (isIn ? paid.Nmten : paid.Nbten)?.Trim() ?? partnerName;
        }

        if (!string.IsNullOrWhiteSpace(tx.DebitGlAccount)) debit = AmisMasterExcelParser.SanitizeRuleAccountCode(tx.DebitGlAccount, debit);
        if (!string.IsNullOrWhiteSpace(tx.CreditGlAccount)) credit = AmisMasterExcelParser.SanitizeRuleAccountCode(tx.CreditGlAccount, credit);

        // Phí ngân hàng, lãi, thuế và chuyển nội bộ không theo dõi công nợ nên không sinh đối tượng mới.
        var counterAccount = isIn ? credit : debit;
        var needsPartner = ruleCode != InternalTransferCode && counterAccount.Length > 0 &&
            counterAccount[0] is '1' or '3' or '4' && !counterAccount.StartsWith("11", StringComparison.Ordinal) &&
            !counterAccount.StartsWith("333", StringComparison.Ordinal) && !counterAccount.StartsWith("334", StringComparison.Ordinal);
        var (partnerCode, pendingAmis, partnerNote) = await ResolvePartnerAsync(
            companyTaxCode, isIn ? MasterPartnerKind.Customer : MasterPartnerKind.Supplier, partnerTax, partnerName, master, needsPartner, ct);

        bool isContractorTax = !isIn && DetectForeignContractorCardPayment(tx.Description, partnerName);

        var projectCode = MatchProjectFromText(tx.Description, projectLookup);
        if (string.IsNullOrEmpty(projectCode) && ProjectsOf(contracts, partnerTax) is [var onlyProject])
            projectCode = onlyProject;
        projectLookup.TryGetValue(projectCode, out var projectName);

        var reasons = new List<string>();
        if (origin == "DEFAULT") reasons.Add("Chưa khớp quy tắc hạch toán");
        if (BuiltInBankReasons.TryGetValue(ruleCode, out var guess)) reasons.Add(guess);
        if (taxReceipt != null && (ruleCode == "AUTO_NOP_THUE" || origin == "DEFAULT"))
            reasons.Add($"Khớp giấy nộp tiền thuế {taxReceipt.Number}" + (origin == "DEFAULT" ? ", chọn 33311, 3335 hoặc 3334" : ""));
        if (ruleCode != InternalTransferCode && (debit is "131" or "331" || credit is "131" or "331") && string.IsNullOrEmpty(partnerCode))
            reasons.Add("Thiếu mã đối tượng công nợ");
        if (pendingAmis) reasons.Add("Đối tượng mới (Chờ nhập AMIS)");
        if (partnerNote.Length > 0) reasons.Add(partnerNote);
        var currency = string.IsNullOrWhiteSpace(tx.CurrencyCode) ? "VND" : tx.CurrencyCode.Trim().ToUpperInvariant();
        var foreign = currency != "VND";
        if (foreign) reasons.Add($"Tiền {currency}, bấm Sửa để nhập tỷ giá");

        var status = reasons.Count == 0 ? Step5EntryStatus.AutoMatched : Step5EntryStatus.NeedsReview;

        var entry = new Step5EntryDto(
            EntryId: entryId,
            SourceType: sourceType,
            SourceId: tx.Id,
            DocDate: tx.TxDate.ToString("yyyy-MM-dd"),
            DocNumber: string.IsNullOrWhiteSpace(tx.RefNo) ? tx.Id[..Math.Min(8, tx.Id.Length)] : tx.RefNo,
            Description: tx.Description,
            PartnerTaxCode: partnerTax,
            PartnerName: partnerName,
            PartnerCode: partnerCode,
            PartnerPendingAmis: pendingAmis,
            ProjectCode: projectCode,
            ProjectName: projectName ?? "",
            DebitAccount: debit,
            CreditAccount: credit,
            VatAccount: "",
            PreTaxAmount: amount,
            VatAmount: 0m,
            TotalAmount: amount,
            AmisVoucherType: voucher,
            MatchedRuleCode: ruleCode,
            MatchOrigin: origin,
            Status: status,
            ReviewReason: string.Join(" · ", reasons),
            UpdatedAtUtc: now,
            CostBucket: InferCostBucket(debit, credit),
            Currency: currency,
            OriginalTotal: foreign ? amount : 0m,
            OriginalPreTax: foreign ? amount : 0m,
            IsContractorTax: isContractorTax);
        return entry with { BankKey = BankEntryMatcher.KeyOf(entry) };
    }

    /// <summary>Giao dịch ngân hàng ngoại tệ. Chưa có tỷ giá thì TotalAmount vẫn là số nguyên tệ.</summary>
    public static bool IsForeignBank(Step5EntryDto e) =>
        e.SourceType is Step5SourceType.BankIn or Step5SourceType.BankOut && e.Currency is not ("" or "VND");

    private async Task<(string PartnerCode, bool PendingAmis, string Note)> ResolvePartnerAsync(
        string companyTaxCode,
        string kind,
        string taxCode,
        string name,
        MasterSnapshotDto master,
        bool create,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(taxCode) && string.IsNullOrEmpty(name))
            return ("", false, "");

        static (string, bool, string) Found(MasterPartnerDto p, string note = "") =>
            (p.AmisCode, p.SyncStatus == MasterSyncStatus.PendingAmis, note);
        var nameKey = AmisMasterExcelParser.PartnerNameKey(name);

        if (!string.IsNullOrEmpty(taxCode))
        {
            var byTax = master.Partners.Where(p => p.Kind == kind &&
                (p.TaxCodeOrIdentity.Equals(taxCode, StringComparison.OrdinalIgnoreCase) ||
                 p.AmisCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(p => p.SyncStatus == MasterSyncStatus.PendingAmis).ToList();
            if (byTax.Count == 1) return Found(byTax[0]);
            if (byTax.Count > 1)
            {
                var sameName = byTax.Where(p => AmisMasterExcelParser.PartnerNameKey(p.Name) == nameKey).ToList();
                return sameName.Count == 1
                    ? Found(sameName[0])
                    : Found(byTax[0], $"MST {taxCode} có {byTax.Count} mã đối tượng, kiểm tra lại mã");
            }
        }

        if (nameKey.Length > 0)
        {
            // Trùng tên mà khác MST là hai công ty khác nhau.
            var byName = master.Partners.Where(p => p.Kind == kind && AmisMasterExcelParser.PartnerNameKey(p.Name) == nameKey &&
                (string.IsNullOrEmpty(taxCode) || string.IsNullOrWhiteSpace(p.TaxCodeOrIdentity)))
                .OrderBy(p => p.SyncStatus == MasterSyncStatus.PendingAmis).ToList();
            if (byName.Count == 1) return Found(byName[0]);
            if (byName.Count > 1)
                return Found(byName[0], $"Có {byName.Count} đối tượng cùng tên, kiểm tra lại mã");
        }

        if (!create) return ("", false, "");

        var created = await masterRepo.UpsertPartnerAsync(companyTaxCode, new UpsertPartnerRequest(
            Kind: kind,
            AmisCode: null,
            Name: string.IsNullOrEmpty(name) ? taxCode : name,
            TaxCodeOrIdentity: taxCode,
            Address: null,
            Phone: null,
            Department: null,
            BankAccount: null,
            BankName: null,
            SyncStatus: MasterSyncStatus.PendingAmis), ct);

        master.Partners.Add(created);
        return (created.AmisCode, true, "");
    }

    private static (string RuleCode, string Origin, string Debit, string Credit, string VoucherType) MatchRuleOrLedger(
        string sourceType,
        string description,
        string partnerName,
        string partnerTaxCode,
        IReadOnlyList<MasterAccountingRuleDto> rules,
        IReadOnlyList<MasterLedgerHintDto> hints)
    {
        var (defDebit, defCredit, defVoucher) = DefaultAccountTuple(sourceType);
        var normDesc = AmisMasterExcelParser.Norm(description);
        var normPartner = AmisMasterExcelParser.Norm(partnerName);
        var haystack = $"{normDesc} {normPartner} {partnerTaxCode}".Trim();

        // 1. Ưu tiên khớp Sổ Nhật ký chung lịch sử theo đối tác hoặc mẫu diễn giải sát nhất, trừ khi kế toán đã tự lưu quy tắc
        MasterLedgerHintDto? bestHint = null;
        int bestHintScore = 0;
        foreach (var h in hints)
        {
            if (!IsHintCompatibleWithSource(h.DebitAccount, h.CreditAccount, sourceType)) continue;
            var sampleNorm = AmisMasterExcelParser.Norm(h.SampleDescription);
            if (string.IsNullOrEmpty(sampleNorm) || sampleNorm.Length < 8) continue;

            int score = 0;
            if (!string.IsNullOrEmpty(normPartner) && normPartner.Length >= 6 && sampleNorm.Contains(normPartner, StringComparison.Ordinal))
                score += 50 + Math.Min(20, h.Occurrences);
            var prefixLen = Math.Min(20, sampleNorm.Length);
            if (!string.IsNullOrEmpty(normDesc) && normDesc.Contains(sampleNorm[..prefixLen], StringComparison.Ordinal))
                score += 35 + Math.Min(15, h.Occurrences);

            if (score > bestHintScore)
            {
                bestHintScore = score;
                bestHint = h;
            }
        }
        // 2. Chấm điểm toàn bộ quy tắc đang bật (bỏ qua từ dừng chung như MUA, CONG, HANG để không bắt nhầm 100% HĐ)
        MasterAccountingRuleDto? bestRule = null;
        int bestRuleScore = 0;
        foreach (var r in rules.Where(x => x.IsActive))
        {
            if (!IsRuleCompatibleWithSource(r, sourceType)) continue;
            // Quy tắc tiền ra (331/112) không được dùng cho tiền vào, và ngược lại.
            if (!FitsMoneyDirection(AmisMasterExcelParser.SanitizeRuleAccountCode(r.DebitAccount, defDebit),
                    AmisMasterExcelParser.SanitizeRuleAccountCode(r.CreditAccount, defCredit), sourceType)) continue;
            // A payment rule (331/112) is not a cost. The bank entry already records the payment.
            var ruleDebit = AmisMasterExcelParser.SanitizeRuleAccountCode(r.DebitAccount, defDebit);
            if (sourceType == Step5SourceType.InvoicePurchase &&
                (ruleDebit.StartsWith("331", StringComparison.Ordinal) || ruleDebit.StartsWith("111", StringComparison.Ordinal) ||
                 ruleDebit.StartsWith("112", StringComparison.Ordinal))) continue;
            var kws = (r.Keywords ?? "")
                .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries)
                .Select(k => AmisMasterExcelParser.Norm(k))
                .Where(k => !AmisMasterExcelParser.IsGenericRuleKeyword(k))
                .ToList();

            int ruleScore = 0;
            foreach (var k in kws)
            {
                if (!ContainsWholePhrase(haystack, k)) continue;
                int wordCount = k.Count(c => c == ' ') + 1;
                ruleScore += wordCount * 15;
            }

            // Bằng điểm thì quy tắc của kế toán thắng quy tắc mẫu, quy tắc mới thắng quy tắc cũ.
            if (ruleScore > bestRuleScore || (ruleScore > 0 && ruleScore == bestRuleScore &&
                (!r.IsTemplate, r.UpdatedAtUtc).CompareTo((!bestRule!.IsTemplate, bestRule.UpdatedAtUtc)) > 0))
            {
                bestRuleScore = ruleScore;
                bestRule = r;
            }
        }

        if (bestHint != null && bestHintScore >= 40 && !(bestRule != null && IsLearned(bestRule)))
        {
            var hDebit = AmisMasterExcelParser.SanitizeRuleAccountCode(bestHint.DebitAccount, defDebit);
            var hCredit = AmisMasterExcelParser.SanitizeRuleAccountCode(bestHint.CreditAccount, defCredit);
            return ("NKC", "LEDGER_HINT", hDebit, hCredit, defVoucher);
        }

        if (bestRule != null && bestRuleScore > 0)
        {
            var rDebit = AmisMasterExcelParser.SanitizeRuleAccountCode(bestRule.DebitAccount, defDebit);
            var rCredit = AmisMasterExcelParser.SanitizeRuleAccountCode(bestRule.CreditAccount, defCredit);
            if (sourceType == Step5SourceType.InvoicePurchase && rCredit.StartsWith("112", StringComparison.Ordinal))
                rCredit = defCredit;
            var rVoucher = string.IsNullOrWhiteSpace(bestRule.AmisVoucherType) ? defVoucher : bestRule.AmisVoucherType;
            return (bestRule.RuleCode, "RULE_A5", rDebit, rCredit, rVoucher);
        }

        // 3. Bộ nhận diện chuẩn nghiệp vụ kế toán Việt Nam (khi chưa nạp hoặc chưa khớp quy tắc riêng)
        var builtin = MatchBuiltInAccountingSemantics(sourceType, normDesc, normPartner);
        if (builtin.HasValue)
            return builtin.Value;

        return ("", "DEFAULT", defDebit, defCredit, defVoucher);
    }

    private static (string RuleCode, string Origin, string Debit, string Credit, string VoucherType)? MatchBuiltInAccountingSemantics(
        string sourceType, string normDesc, string normPartner)
    {
        var combined = $"{normDesc} {normPartner}";
        if (sourceType == Step5SourceType.InvoicePurchase)
        {
            if (ContainsAnyPhrase(combined, "LAI VAY", "TIEN LAI VAY", "CHI PHI LAI VAY"))
                return ("AUTO_6352", "BUILTIN", "6352", "331", "Mua dịch vụ");
            if (ContainsAnyPhrase(combined, "GOOGLE ADS", "QUANG CAO", "ZALO BUSINESS", "FACEBOOK ADS", "TIEP THI", "MARKETING"))
                return ("AUTO_64217", "BUILTIN", "64217", "331", "Mua dịch vụ");
            if (ContainsAnyPhrase(combined, "MAN HINH VI TINH", "O CUNG", "PHAN MEM 1 NAM", "DUY TRI 1 NAM", "AO PHONG"))
                return ("AUTO_242", "BUILTIN", "242", "331", "Mua dịch vụ");
            if (ContainsAnyPhrase(combined, "IN TAI LIEU", "IN AN", "KHAC DAU", "DAU TEN", "BAO THU", "GIAY PHOTO", "VAN PHONG PHAM", "NHA SACH", "FAHASA", "RIO BOOK", "PIN AA", "PIN 2A"))
                return ("AUTO_64223", "BUILTIN", "64223", "331", "Mua dịch vụ");
            if (ContainsAnyPhrase(combined, "DICH VU AN UONG", "CUOC PHI VAN CHUYEN", "CUOC VAN CHUYEN", "GRAB", "THUE VAN PHONG", "PHONG HOP", "THUE MAY CHU", "VPS", "ENTERPRISE CLOUD", "TEN MIEN", "VE MAY BAY", "PHONG NGHI", "DICH VU TU VAN", "VIEN THONG", "ESIM", "DICH THUAT", "Y TE", "QUA TANG", "DU LICH"))
                return ("AUTO_64227", "BUILTIN", "64227", "331", "Mua dịch vụ");
        }
        else if (sourceType == Step5SourceType.InvoiceSold)
        {
            if (ContainsAnyPhrase(combined, "LAI VAY", "LAI CHO VAY", "HDNT"))
                return ("AUTO_5153", "BUILTIN", "131", "5153", "Bán dịch vụ (DV)");
            if (ContainsAnyPhrase(combined, "QUA TANG TET NHAN VIEN", "QUA TANG NHAN VIEN"))
                return ("AUTO_642", "BUILTIN", "642", "5113", "Bán dịch vụ (DV)");
            if (ContainsAnyPhrase(combined, "DOANH THU", "DICH VU", "NGHIEM THU", "QUYET TOAN"))
                return ("AUTO_5113", "BUILTIN", "131", "5113", "Bán dịch vụ (DV)");
        }
        else
        {
            var (debit, credit, voucher) = DefaultAccountTuple(sourceType);
            if (ContainsAnyPhrase(normDesc, "CHUYEN TIEN NOI BO", "CHUYEN KHOAN NOI BO", "CHUYEN NOI BO", "CTNB"))
                return (InternalTransferCode, "BUILTIN", debit, credit, voucher);
            if (sourceType == Step5SourceType.BankOut)
            {
                if (ContainsAnyPhrase(normPartner, "BAO HIEM XA HOI", "BHXH") || normDesc.StartsWith("+BHXH+", StringComparison.Ordinal))
                    return ("AUTO_BHXH", "BUILTIN", "3383", credit, voucher);
                if (ContainsAnyPhrase(normDesc, "RT NOP QUY", "RUT TIEN NOP QUY", "RUT TIEN MAT", "RUT TIEN VE QUY", "RUT TM NOP QUY"))
                    return ("AUTO_RUT_QUY", "BUILTIN", "1111", credit, voucher);
                if (BankPaymentHints.TaxAccount(normDesc) is { Length: > 0 } tax)
                    return ("AUTO_NOP_THUE", "BUILTIN", tax, credit, voucher);
                if (BankPaymentHints.IsSalary(normDesc))
                    return ("AUTO_TRA_LUONG", "BUILTIN", "334", credit, voucher);
            }
        }
        return null;
    }

    private const string InternalTransferCode = "AUTO_NOI_BO";

    /// <summary>Web nhận ra loại giao dịch nên không hỏi khách nữa, nhưng vẫn để kế toán xác nhận.</summary>
    private static readonly Dictionary<string, string> BuiltInBankReasons = new()
    {
        [InternalTransferCode] = "Chuyển tiền nội bộ, web tự ghép hai đầu khi xuất AMIS",
        ["AUTO_BHXH"] = "Web nhận là nộp BHXH, kế toán xác nhận",
        ["AUTO_RUT_QUY"] = "Web nhận là rút tiền nộp quỹ, kế toán xác nhận",
        ["AUTO_NOP_THUE"] = "Web nhận là nộp thuế, kế toán xác nhận",
        ["AUTO_TRA_LUONG"] = "Web nhận là trả lương, kế toán xác nhận"
    };

    private static bool ContainsWholePhrase(string haystack, string phrase)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(phrase)) return false;
        int idx = 0;
        while ((idx = haystack.IndexOf(phrase, idx, StringComparison.Ordinal)) >= 0)
        {
            bool startOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
            int endPos = idx + phrase.Length;
            bool endOk = endPos >= haystack.Length || !char.IsLetterOrDigit(haystack[endPos]);
            if (startOk && endOk) return true;
            idx += 1;
        }
        return false;
    }

    private static bool ContainsAnyPhrase(string haystack, params string[] phrases) =>
        phrases.Any(p => ContainsWholePhrase(haystack, p));

    private static bool IsHintCompatibleWithSource(string debit, string credit, string sourceType)
    {
        var d = AmisMasterExcelParser.SanitizeRuleAccountCode(debit);
        var c = AmisMasterExcelParser.SanitizeRuleAccountCode(credit);
        return sourceType switch
        {
            Step5SourceType.InvoicePurchase =>
                !string.IsNullOrEmpty(d) &&
                !d.StartsWith("111", StringComparison.Ordinal) &&
                !d.StartsWith("112", StringComparison.Ordinal) &&
                !d.StartsWith("131", StringComparison.Ordinal) &&
                !d.StartsWith("331", StringComparison.Ordinal) &&
                !d.StartsWith("333", StringComparison.Ordinal) &&
                !c.StartsWith("111", StringComparison.Ordinal) &&
                !c.StartsWith("112", StringComparison.Ordinal) &&
                !c.StartsWith("511", StringComparison.Ordinal) &&
                !c.StartsWith("515", StringComparison.Ordinal),
            Step5SourceType.InvoiceSold => c.StartsWith("511", StringComparison.Ordinal) || c.StartsWith("515", StringComparison.Ordinal) || d.StartsWith("642", StringComparison.Ordinal),
            Step5SourceType.BankIn => d.StartsWith("112", StringComparison.Ordinal),
            Step5SourceType.BankOut => c.StartsWith("112", StringComparison.Ordinal),
            _ => true
        };
    }

    private static (string Debit, string Credit, string Voucher) DefaultAccountTuple(string sourceType) => sourceType switch
    {
        Step5SourceType.InvoicePurchase => ("6422", "331", "Mua dịch vụ"),
        Step5SourceType.InvoiceSold => ("131", "5113", "Bán dịch vụ (DV)"),
        Step5SourceType.BankIn => ("1121", "131", "Thu tiền gửi (BC)"),
        Step5SourceType.BankOut => ("331", "1121", "Chi tiền gửi (UNC)"),
        _ => ("6422", "334", "Chứng từ NVK")
    };

    private static readonly Regex UsdDescRegex = new(
        @"(?:Tổng(?:\s+doanh\s+thu)?|Doanh\s+thu)\s*[:\s]*([\d\.,]+)\s*USD[^;\)\n]*?tỷ\s*giá\s*[:\s]*(?:1\s*USD\s*=\s*)?([\d\.,]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static (
        decimal PreTaxVnd,
        decimal VatVnd,
        decimal TotalVnd,
        string Currency,
        decimal ExchangeRate,
        decimal OrigPreTax,
        decimal OrigVat,
        decimal OrigTotal,
        string ItemDescription,
        string LineVatRateHint) ExtractAmountsAndItemDescription(
            FdiInvoiceEntity inv, bool isSold, string docNumber, string partnerName)
    {
        var lineNames = (inv.Lines ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l.Ten) && l.Tchat != 4)
            .Select(l => l.Ten!.Trim())
            .ToList();

        string itemDesc;
        if (lineNames.Count == 1)
            itemDesc = lineNames[0];
        else if (lineNames.Count > 1)
            itemDesc = string.Join("; ", lineNames.Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
        else if (!string.IsNullOrWhiteSpace(inv.GhiChu))
            itemDesc = inv.GhiChu!.Trim();
        else
            itemDesc = isSold
                ? $"Bán hàng/DV theo HĐ {docNumber} ({partnerName})"
                : $"Mua hàng/DV theo HĐ {docNumber} ({partnerName})";

        string lineRateHint = (inv.Lines ?? [])
            .Select(l => l.Ltsuat?.Trim() ?? "")
            .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "";
        if (string.IsNullOrEmpty(lineRateHint))
        {
            var firstNumRate = (inv.Lines ?? []).Select(l => l.Tsuat).FirstOrDefault(t => t.HasValue);
            if (firstNumRate.HasValue)
            {
                var rVal = firstNumRate.Value > 1 ? firstNumRate.Value / 100.0 : firstNumRate.Value;
                lineRateHint = rVal.ToString(CultureInfo.InvariantCulture);
            }
        }

        var rawPreTax = Convert.ToDecimal(inv.Tgtcthue ?? 0);
        var rawVat = Convert.ToDecimal(inv.Tgtthue ?? 0);
        var rawTotal = Convert.ToDecimal(inv.Tgtttbso ?? (double)(rawPreTax + rawVat));
        if (rawPreTax == 0m && rawVat == 0m && rawTotal > 0m)
        {
            // Hóa đơn bán hàng trực tiếp (HKD) hoặc không chịu thuế (bệnh viện...) thường chỉ có tổng tiền thanh toán, Tgtcthue để trống/0
            rawPreTax = rawTotal;
            if (!string.Equals(lineRateHint, "0%", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(lineRateHint, "0", StringComparison.OrdinalIgnoreCase))
            {
                lineRateHint = "KCT";
            }
        }
        var currency = string.IsNullOrWhiteSpace(inv.Dvtte) ? "VND" : inv.Dvtte!.Trim().ToUpperInvariant();
        var tgia = Convert.ToDecimal(inv.Tgia ?? 1.0);
        if (tgia <= 0m) tgia = 1m;

        decimal preTaxVnd = rawPreTax;
        decimal vatVnd = rawVat;
        decimal totalVnd = rawTotal;
        decimal origPreTax = 0m;
        decimal origVat = 0m;
        decimal origTotal = 0m;

        if (!currency.Equals("VND", StringComparison.OrdinalIgnoreCase) && tgia > 1m)
        {
            // Hóa đơn XML ngoại tệ: Tgtcthue / Tgtttbso đang ở nguyên tệ (USD) -> quy đổi ra VNĐ theo tỷ giá
            origPreTax = rawPreTax;
            origVat = rawVat;
            origTotal = rawTotal;
            preTaxVnd = Math.Round(rawPreTax * tgia, 0);
            vatVnd = Math.Round(rawVat * tgia, 0);
            totalVnd = Math.Round(rawTotal * tgia, 0);
        }
        else if (isSold)
        {
            // Hóa đơn xuất bằng VNĐ nhưng ghi chú doanh thu USD + tỷ giá trong nội dung (Apple, Google, AppLovin, Meta, Unity...)
            var m = UsdDescRegex.Match(itemDesc);
            if (m.Success &&
                TryParseFlexibleDecimal(m.Groups[1].Value, isUsdAmount: true, out var parsedUsd) &&
                TryParseFlexibleDecimal(m.Groups[2].Value, isUsdAmount: false, out var parsedRate) &&
                parsedUsd > 0m && parsedRate >= 1000m)
            {
                currency = "USD";
                tgia = parsedRate;
                origTotal = parsedUsd;
                if (totalVnd != 0m && preTaxVnd != 0m)
                {
                    origPreTax = Math.Round(parsedUsd * (preTaxVnd / totalVnd), 6);
                    origVat = Math.Round(parsedUsd - origPreTax, 6);
                }
                else
                {
                    origPreTax = parsedUsd;
                    origVat = 0m;
                }
            }
        }

        return (preTaxVnd, vatVnd, totalVnd, currency, tgia, origPreTax, origVat, origTotal, itemDesc, lineRateHint);
    }

    private static bool TryParseFlexibleDecimal(string raw, bool isUsdAmount, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (isUsdAmount)
        {
            // Kiểu VN cho USD: "3.353,62" hoặc "2313,15" hoặc "2,313.15"
            if (s.Contains(',') && s.Contains('.'))
            {
                s = s.LastIndexOf(',') > s.LastIndexOf('.')
                    ? s.Replace(".", "").Replace(',', '.')
                    : s.Replace(",", "");
            }
            else if (s.Contains(','))
            {
                s = s.Replace(',', '.');
            }
        }
        else
        {
            // Tỷ giá VNĐ: "25.965" hoặc "25,965" -> 25965
            if (Regex.IsMatch(s, @"^\d{2}[\.,]\d{3}$"))
                s = s.Replace(".", "").Replace(",", "");
            else
                s = s.Replace(",", "");
        }
        return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }

    public static string ResolveVatRateText(decimal preTax, decimal vat, string lineHint = "")
    {
        var h = (lineHint ?? "").Trim().ToUpperInvariant();
        if (h is "KCT" or "KKKNT") return "KCT";
        if (h == "-") return "-";

        if (preTax != 0m && vat != 0m)
        {
            var ratio = Math.Abs(vat / preTax);
            if (Math.Abs(ratio - 0.10m) <= 0.006m) return "0.1";
            if (Math.Abs(ratio - 0.08m) <= 0.006m) return "0.08";
            if (Math.Abs(ratio - 0.05m) <= 0.006m) return "0.05";
            return Math.Round(ratio, 6).ToString(CultureInfo.InvariantCulture);
        }

        if (h is "0%" or "0" or "0.0") return "0";
        if (h is "5%" or "0.05") return "0.05";
        if (h is "8%" or "0.08") return "0.08";
        if (h is "10%" or "0.1") return "0.1";
        if (preTax == 0m && vat == 0m) return string.IsNullOrEmpty(h) ? "0" : h;
        return "KCT";
    }

    private static (string RelRef, string RelDate, string InfoNote, DateTime? OrigDate) ResolveRelatedInvoiceMetadata(
        FdiInvoiceEntity inv, IReadOnlyList<FdiInvoiceEntity> pool, bool isSold)
    {
        string relRef = "";
        string relDate = "";
        string infoNote = "";
        DateTime? origDate = null;

        if (inv.Shdgoc.HasValue && inv.Shdgoc.Value > 0)
        {
            relRef = inv.Shdgoc.Value.ToString(CultureInfo.InvariantCulture);
            var orig = pool.FirstOrDefault(x =>
                x.Shdon == inv.Shdgoc.Value &&
                (string.IsNullOrWhiteSpace(inv.Khhdgoc) || string.Equals(x.Khhdon, inv.Khhdgoc, StringComparison.OrdinalIgnoreCase)) &&
                (isSold || string.Equals(x.Nbmst, inv.Nbmst, StringComparison.OrdinalIgnoreCase)));
            if (orig?.Tdlap != null)
            {
                origDate = orig.Tdlap.Value;
                relDate = orig.Tdlap.Value.ToString("yyyy-MM-dd");
            }
        }
        else if (!string.IsNullOrWhiteSpace(inv.Khhdgoc))
        {
            relRef = inv.Khhdgoc.Trim();
        }

        if (inv.RelativeInvoices is { Count: > 0 })
        {
            var refs = inv.RelativeInvoices
                .Where(r => r.Shdon > 0)
                .Select(r =>
                {
                    var dStr = "";
                    if (r.Tdlap.HasValue)
                    {
                        var dt = r.Tdlap.Value;
                        dStr = $" ngày {dt:dd-MM-yyyy}";
                        origDate ??= dt;
                        if (string.IsNullOrEmpty(relDate)) relDate = dt.ToString("yyyy-MM-dd");
                    }
                    return $"{r.Shdon}{dStr}";
                })
                .ToList();

            if (string.IsNullOrEmpty(relRef) && inv.Tthai is 2 or 3 or 4 && inv.RelativeInvoices[0].Shdon > 0)
                relRef = inv.RelativeInvoices[0].Shdon.ToString(CultureInfo.InvariantCulture);

            if (inv.Tthai == 5 && refs.Count > 0)
                infoNote = $"Bị điều chỉnh bởi các hóa đơn {string.Join(", ", refs)}";
        }

        return (relRef, relDate, infoNote, origDate);
    }

    public static bool DetectForeignContractorCardPayment(string? description, string? counterparty)
    {
        var norm = AmisMasterExcelParser.Norm($"{description} {counterparty}");
        if (string.IsNullOrEmpty(norm)) return false;
        return ContainsAnyPhrase(norm,
            "MOTO", "ATLASSIAN", "UNITY", "CURSOR", "CLICKUP", "APPLE COM",
            "SCENARIO", "OPENAI", "CHATGPT", "GITHUB", "FIGMA", "CLOUDFLARE",
            "DIGITALOCEAN", "JETBRAINS", "NOTION", "CANVA", "ADOBE");
    }

    private const string LearnedPrefix = "Học từ Bước 5";

    private static bool IsLearned(MasterAccountingRuleDto r) => r.DetectionHint.StartsWith(LearnedPrefix, StringComparison.Ordinal);

    /// <summary>Tiền vào phải ghi Nợ 112, tiền ra phải ghi Có 112. Hóa đơn thì không xét.</summary>
    public static bool FitsMoneyDirection(string debit, string credit, string sourceType) => sourceType switch
    {
        Step5SourceType.BankIn => debit.StartsWith("112", StringComparison.Ordinal),
        Step5SourceType.BankOut => credit.StartsWith("112", StringComparison.Ordinal),
        _ => true
    };

    private static List<string> ProjectsOf(IReadOnlyList<ContractRowDto> contracts, string partnerTax) =>
        string.IsNullOrEmpty(partnerTax) ? [] : contracts
            .Where(c => c.PartnerTaxCode.Equals(partnerTax, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(c.ProjectCode))
            .Select(c => c.ProjectCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsRuleCompatibleWithSource(MasterAccountingRuleDto r, string sourceType)
    {
        var grp = AmisMasterExcelParser.Norm(r.GroupName);
        return sourceType switch
        {
            Step5SourceType.InvoicePurchase => grp.Contains("MUA") || grp.Contains("CHI PHI") || grp.Contains("CCDC"),
            Step5SourceType.InvoiceSold => grp.Contains("BAN") || grp.Contains("DOANH THU"),
            Step5SourceType.BankIn or Step5SourceType.BankOut => grp.Contains("NGAN HANG") || grp.Contains("TIEN") || ContainsWholePhrase(grp, "NH"),
            _ => true
        };
    }

    private static string DefaultVoucherType(string sourceType) => sourceType switch
    {
        Step5SourceType.InvoicePurchase => "Mua dịch vụ",
        Step5SourceType.InvoiceSold => "Bán dịch vụ (DV)",
        Step5SourceType.BankIn => "Thu tiền gửi (BC)",
        Step5SourceType.BankOut => "Chi tiền gửi (UNC)",
        _ => "Chứng từ NVK"
    };

    private static string InvoiceStatusLabel(int tthai) => tthai switch
    {
        2 => "Hóa đơn thay thế",
        3 => "Hóa đơn điều chỉnh",
        4 => "Hóa đơn bị thay thế",
        5 => "Hóa đơn bị điều chỉnh",
        6 => "Hóa đơn bị hủy",
        _ => "Hóa đơn mới"
    };

    private static string InferCostBucket(string debit, string credit)
    {
        if (debit.StartsWith("1541", StringComparison.Ordinal)) return "MAT_1541";
        if (debit.StartsWith("1542", StringComparison.Ordinal)) return "LABOR_1542";
        if (debit.StartsWith("1543", StringComparison.Ordinal)) return "CPC_1543";
        if (debit.StartsWith("1545", StringComparison.Ordinal)) return "WIP_1545";
        if (debit.StartsWith("642", StringComparison.Ordinal)) return "OPEX_6422";
        if (credit.StartsWith("511", StringComparison.Ordinal)) return "REV_511";
        return "NONE";
    }

    private static Dictionary<string, string> BuildProjectLookup(
        IReadOnlyList<MasterProjectDto> masterProjects,
        IReadOnlyList<ProjectRowDto> cflowProjects)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in masterProjects)
            dict[p.ProjectCode] = p.ProjectName;
        foreach (var p in cflowProjects)
            if (!dict.ContainsKey(p.ProjectCode)) dict[p.ProjectCode] = p.ProjectName;
        return dict;
    }

    private static string MatchProjectFromText(string text, Dictionary<string, string> projects)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var norm = AmisMasterExcelParser.Norm(text);
        // Mã phải đứng riêng thành một từ. HN1 không được khớp vào HN12.
        return projects.Keys.Where(code => ContainsWholePhrase(norm, AmisMasterExcelParser.Norm(code)))
            .MaxBy(code => code.Length) ?? "";
    }

    private static List<Step5MissingInvoiceAlertDto> DetectMissingInvoices(
        DateTime startDate,
        DateTime endDate,
        IReadOnlyList<ContractRowDto> contracts,
        IReadOnlyList<ContractMilestoneRowDto> milestones,
        IReadOnlyList<FdiInvoiceEntity> purchaseInvoices,
        IReadOnlyList<FdiInvoiceEntity> soldInvoices)
    {
        var alerts = new List<Step5MissingInvoiceAlertDto>();
        var contractById = contracts.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var m in milestones)
        {
            if (m.DocDate is null || m.DocDate < startDate || m.DocDate > endDate) continue;
            if (!string.IsNullOrWhiteSpace(m.LinkedInvoiceId)) continue;
            if (!contractById.TryGetValue(m.ContractId, out var c)) continue;

            var pool = c.Direction == "SALE" ? soldInvoices : purchaseInvoices;
            bool hasMatchingInvoice = pool.Any(inv =>
                inv.Tthai is not (4 or 6) &&
                ((c.Direction == "SALE" ? inv.Nmmst : inv.Nbmst) ?? "").Equals(c.PartnerTaxCode, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(Convert.ToDecimal(inv.Tgtttbso ?? 0) - m.AcceptedTotal) <= 1000m);

            if (!hasMatchingInvoice)
            {
                alerts.Add(new Step5MissingInvoiceAlertDto(
                    ContractId: c.Id,
                    ContractNo: c.ContractNo,
                    Direction: c.Direction,
                    PartnerTaxCode: c.PartnerTaxCode,
                    PartnerName: c.PartnerName,
                    ProjectCode: c.ProjectCode,
                    StageName: m.StageName,
                    DocDate: m.DocDate.Value.ToString("yyyy-MM-dd"),
                    ExpectedTotal: m.AcceptedTotal,
                    Reason: c.Direction == "SALE"
                        ? "Đã có BBNT/ĐNTT đầu ra nhưng chưa thấy hóa đơn bán ra khớp số tiền trong kỳ."
                        : "Đã có BBNT/ĐNTT nhà thầu nhưng chưa thấy hóa đơn đầu vào khớp số tiền trong kỳ."));
            }
        }
        return alerts;
    }

    private static string BuildRuleKeywordFromEntry(Step5EntryDto entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.PartnerName))
            // Dấu phẩy ngăn các từ khóa, nên tên có phẩy chỉ lấy đoạn dài nhất.
            return AmisMasterExcelParser.Norm(entry.PartnerName).Split([',', ';', '|']).MaxBy(x => x.Length)!.Trim();
        var words = AmisMasterExcelParser.Norm(entry.Description)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 3)
            .Take(4);
        return string.Join(", ", words);
    }

    private static string GuessGroupFromSource(string sourceType) => sourceType switch
    {
        Step5SourceType.InvoicePurchase => "Mua hàng",
        Step5SourceType.InvoiceSold => "Bán hàng",
        Step5SourceType.BankIn or Step5SourceType.BankOut => "Ngân hàng",
        _ => "Lương & BHXH"
    };
}
