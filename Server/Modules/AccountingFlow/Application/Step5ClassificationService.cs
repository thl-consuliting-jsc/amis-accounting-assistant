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

public sealed class Step5ClassificationService(
    IStep5Repository step5Repo,
    IMasterDataRepository masterRepo,
    IEInvoiceRepository invoiceRepo,
    IBankStatementRepository bankRepo,
    ICFlowRepository cflowRepo)
{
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

    public async Task<Step5PeriodSnapshotDto> RunClassificationAsync(
        string taxCode,
        int month,
        int year,
        bool preserveManualEdits = true,
        CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var startDate = new DateTime(year, month, 1);
        var endDate = startDate.AddMonths(1).AddDays(-1);

        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var existingSnap = preserveManualEdits ? await step5Repo.GetSnapshotAsync(mst, month, year, ct) : null;
        var manualOverrides = existingSnap?.Entries
            .Where(e => e.Status == Step5EntryStatus.ManuallyEdited)
            .ToDictionary(e => e.EntryId, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, Step5EntryDto>(StringComparer.OrdinalIgnoreCase);

        var (purchaseInvoices, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = startDate, DateTo = endDate, Limit = 2000
        }, includeLines: false);
        var (soldInvoices, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
        {
            CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = startDate, DateTo = endDate, Limit = 2000
        }, includeLines: false);

        var bankTxs = await bankRepo.GetTransactionsAsync(mst, year: year, month: month, limit: 2000, ct: ct);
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
            if (manualOverrides.TryGetValue(entryId, out var manual))
            {
                entries.Add(manual);
                continue;
            }
            entries.Add(await BuildInvoiceEntryAsync(mst, entryId, Step5SourceType.InvoicePurchase, inv, master, links, contracts, projectLookup, now, ct));
        }

        // 2. Giữ nguyên 1 dòng cho MỌI hóa đơn bán ra
        foreach (var inv in soldInvoices)
        {
            var entryId = $"INV_S:{inv.Id}";
            if (manualOverrides.TryGetValue(entryId, out var manual))
            {
                entries.Add(manual);
                continue;
            }
            entries.Add(await BuildInvoiceEntryAsync(mst, entryId, Step5SourceType.InvoiceSold, inv, master, links, contracts, projectLookup, now, ct));
        }

        // 3. Giao dịch sao kê ngân hàng
        foreach (var tx in bankTxs)
        {
            var isIn = tx.CreditAmount > 0m && tx.DebitAmount <= 0m;
            var sourceType = isIn ? Step5SourceType.BankIn : Step5SourceType.BankOut;
            var entryId = $"BANK:{tx.Id}";
            if (manualOverrides.TryGetValue(entryId, out var manual))
            {
                entries.Add(manual);
                continue;
            }
            entries.Add(await BuildBankEntryAsync(mst, entryId, sourceType, tx, master, contracts, projectLookup, now, ct));
        }

        var missing = DetectMissingInvoices(startDate, endDate, contracts, milestones, purchaseInvoices, soldInvoices);

        var ordered = entries
            .OrderBy(e => e.DocDate, StringComparer.Ordinal)
            .ThenBy(e => e.SourceType, StringComparer.Ordinal)
            .ThenBy(e => e.DocNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var gate2 = Step5ValidationService.Evaluate(ordered, master, contracts, milestones, missing);
        var approval = existingSnap?.Approval ?? new PeriodApprovalDto(PeriodApprovalStatus.Draft, null, null, null, null, null);

        var snap = new Step5PeriodSnapshotDto(
            CompanyTaxCode: mst,
            Month: month,
            Year: year,
            PeriodKey: $"T{month:D2}.{year:D4}",
            Summary: LocalJsonStep5Repository.RecomputeSummary(ordered, missing.Count),
            Entries: ordered,
            MissingInvoices: missing,
            GeneratedAtUtc: now,
            Gate2: gate2,
            Approval: approval);

        await step5Repo.SaveSnapshotAsync(snap, ct);
        return snap;
    }

    public async Task<Gate2ReportDto> EvaluateGate2Async(string taxCode, int month, int year, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await GetOrEmptyAsync(mst, month, year, ct);
        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var contracts = await cflowRepo.GetContractsAsync(mst, ct);
        var milestones = await cflowRepo.GetMilestonesAsync(mst, null, ct);

        var gate2 = Step5ValidationService.Evaluate(snap.Entries, master, contracts, milestones, snap.MissingInvoices);
        if (snap.GeneratedAtUtc.HasValue)
        {
            await step5Repo.SaveSnapshotAsync(snap with { Gate2 = gate2 }, ct);
        }
        return gate2;
    }

    public async Task<Step5PeriodSnapshotDto> SubmitForApprovalAsync(string taxCode, int month, int year, string actor, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại Bước 5 cho kỳ này.");

        var gate2 = await EvaluateGate2Async(mst, month, year, ct);
        if (!gate2.CanSubmit)
            throw new InvalidOperationException($"Không thể trình Kế toán trưởng duyệt: còn {gate2.BlockerCount} lỗi CHẶN tại Cổng 2.");

        var updated = snap with
        {
            Gate2 = gate2,
            Approval = new PeriodApprovalDto(
                Status: PeriodApprovalStatus.Submitted,
                SubmittedBy: actor,
                SubmittedAtUtc: DateTime.UtcNow,
                ReviewedBy: null,
                ReviewedAtUtc: null,
                ReviewNote: null)
        };
        await step5Repo.SaveSnapshotAsync(updated, ct);
        return updated;
    }

    public async Task<Step5PeriodSnapshotDto> ApprovePeriodAsync(string taxCode, int month, int year, string actor, string? note, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại Bước 5 cho kỳ này.");

        var gate2 = await EvaluateGate2Async(mst, month, year, ct);
        if (!gate2.CanSubmit)
            throw new InvalidOperationException($"Không thể phê duyệt: còn {gate2.BlockerCount} lỗi CHẶN tại Cổng 2.");

        var cur = snap.Approval;
        var updated = snap with
        {
            Gate2 = gate2,
            Approval = new PeriodApprovalDto(
                Status: PeriodApprovalStatus.Approved,
                SubmittedBy: cur?.SubmittedBy ?? actor,
                SubmittedAtUtc: cur?.SubmittedAtUtc ?? DateTime.UtcNow,
                ReviewedBy: actor,
                ReviewedAtUtc: DateTime.UtcNow,
                ReviewNote: note?.Trim())
        };
        await step5Repo.SaveSnapshotAsync(updated, ct);
        return updated;
    }

    public async Task<Step5PeriodSnapshotDto> RejectPeriodAsync(string taxCode, int month, int year, string actor, string? note, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại Bước 5 cho kỳ này.");

        var cur = snap.Approval;
        var updated = snap with
        {
            Approval = new PeriodApprovalDto(
                Status: PeriodApprovalStatus.Rejected,
                SubmittedBy: cur?.SubmittedBy,
                SubmittedAtUtc: cur?.SubmittedAtUtc,
                ReviewedBy: actor,
                ReviewedAtUtc: DateTime.UtcNow,
                ReviewNote: string.IsNullOrWhiteSpace(note) ? "Trả lại nhân viên rà soát bổ sung." : note.Trim())
        };
        await step5Repo.SaveSnapshotAsync(updated, ct);
        return updated;
    }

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
            await masterRepo.UpsertRuleAsync(mst, new UpsertRuleRequest(
                RuleCode: null,
                GroupName: string.IsNullOrWhiteSpace(req.RuleGroupName) ? GuessGroupFromSource(updated.SourceType) : req.RuleGroupName.Trim(),
                TransactionName: updated.Description.Length > 60 ? updated.Description[..60] : updated.Description,
                DetectionHint: $"Học từ Bước 5 ({updated.PartnerName})",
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

    private async Task<Step5EntryDto> BuildInvoiceEntryAsync(
        string companyTaxCode,
        string entryId,
        string sourceType,
        FdiInvoiceEntity inv,
        MasterSnapshotDto master,
        IReadOnlyList<DocumentProjectLinkRowDto> links,
        IReadOnlyList<ContractRowDto> contracts,
        Dictionary<string, string> projectLookup,
        DateTime now,
        CancellationToken ct)
    {
        bool isSold = sourceType == Step5SourceType.InvoiceSold;
        var partnerTax = (isSold ? inv.Nmmst : inv.Nbmst)?.Trim() ?? "";
        var partnerName = (isSold ? inv.Nmten : inv.Nbten)?.Trim() ?? "";
        var desiredKind = isSold ? MasterPartnerKind.Customer : MasterPartnerKind.Supplier;

        var invDate = inv.Tdlap ?? DateTime.Today;
        var invYear = invDate.Year.ToString();
        var invQuarter = (((invDate.Month - 1) / 3) + 1).ToString();
        var statusText = InvoiceStatusLabel(inv.Tthai);
        var relRef = !string.IsNullOrWhiteSpace(inv.Khhdgoc) || inv.Shdgoc.HasValue
            ? $"{inv.Khhdgoc}-{inv.Shdgoc}"
            : "";

        var preTax = Convert.ToDecimal(inv.Tgtcthue ?? 0);
        var vat = Convert.ToDecimal(inv.Tgtthue ?? 0);
        var total = Convert.ToDecimal(inv.Tgtttbso ?? (double)(preTax + vat));
        var vatRateText = preTax > 0m ? $"{Math.Round(vat * 100m / preTax, 0)}%" : (vat == 0m ? "KCT" : "");

        var desc = isSold
            ? $"Bán hàng theo HĐ {inv.Khhdon}-{inv.Shdon} ({partnerName})"
            : $"Mua hàng/DV theo HĐ {inv.Khhdon}-{inv.Shdon} ({partnerName})";

        // NĐ 254/2026: HĐ bị thay thế (4) hoặc bị hủy (6) -> giữ nguyên dòng trên bảng kê, gán KKK & KHT
        if (inv.Tthai is 4 or 6)
        {
            return new Step5EntryDto(
                EntryId: entryId,
                SourceType: sourceType,
                SourceId: inv.Id,
                DocDate: invDate.ToString("yyyy-MM-dd"),
                DocNumber: $"{inv.Khhdon}-{inv.Shdon}",
                Description: desc,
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
                    : "HĐ đã hủy — giữ trên bảng kê (KKK), không hạch toán AMIS (KHT).",
                UpdatedAtUtc: now,
                InvoiceStatusCode: inv.Tthai,
                InvoiceStatusText: statusText,
                DeclarationYear: invYear,
                DeclarationQuarter: "KKK",
                RelatedInvoiceRef: relRef,
                RelatedInvoiceDate: "",
                IsSharedVat: false,
                ExcludeFromAmis: true,
                VatRateText: vatRateText,
                CostBucket: "NONE");
        }

        var (partnerCode, pendingAmis) = await ResolveOrCreatePartnerAsync(
            companyTaxCode, desiredKind, partnerTax, partnerName, master, ct);

        // Project resolution: CFlow link -> CFlow contract by partner tax -> description text match (NEVER guess temporary codes)
        var projectCode = links.FirstOrDefault(l => l.SourceId == inv.Id)?.ProjectCode ?? "";
        if (string.IsNullOrEmpty(projectCode) && !string.IsNullOrEmpty(partnerTax))
        {
            projectCode = contracts
                .FirstOrDefault(c => c.PartnerTaxCode.Equals(partnerTax, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(c.ProjectCode))
                ?.ProjectCode ?? "";
        }
        if (string.IsNullOrEmpty(projectCode))
            projectCode = MatchProjectFromText($"{desc} {inv.GhiChu}", projectLookup);

        projectLookup.TryGetValue(projectCode, out var projectName);

        var (ruleCode, origin, debit, credit, voucher) = MatchRuleOrLedger(
            sourceType, $"{desc} {inv.GhiChu}", partnerName, master.Rules, master.LedgerHints);

        var vatAcc = vat > 0m ? (isSold ? "33311" : "1331") : "";
        bool isSharedVat = !isSold && debit.StartsWith("642", StringComparison.Ordinal) && vat > 0m;
        bool isDirect632 = debit.StartsWith("632", StringComparison.Ordinal) &&
                           (credit.StartsWith("331", StringComparison.Ordinal) || credit.StartsWith("152", StringComparison.Ordinal));

        var reasons = new List<string>();
        if (isDirect632) reasons.Add("CHẶN: Không được ghi thẳng Nợ 632 đối ứng 331/152");
        if (string.IsNullOrEmpty(partnerCode)) reasons.Add("Thiếu mã đối tượng A2");
        if (pendingAmis) reasons.Add("Đối tượng mới (Chờ nhập AMIS)");
        if ((debit.StartsWith("154", StringComparison.Ordinal) || credit.StartsWith("5113", StringComparison.Ordinal)) && string.IsNullOrEmpty(projectCode))
            reasons.Add("Chưa gắn mã công trình A3 (để dòng chờ KTT)");
        if (inv.Tthai is 2 or 3 && !string.IsNullOrEmpty(relRef))
            reasons.Add($"Tham chiếu HĐ gốc {relRef}");
        if (origin == "DEFAULT") reasons.Add("Chưa khớp quy tắc A5");

        var status = isDirect632
            ? Step5EntryStatus.Blocked
            : (reasons.Count == 0 ? Step5EntryStatus.AutoMatched : Step5EntryStatus.NeedsReview);

        return new Step5EntryDto(
            EntryId: entryId,
            SourceType: sourceType,
            SourceId: inv.Id,
            DocDate: invDate.ToString("yyyy-MM-dd"),
            DocNumber: $"{inv.Khhdon}-{inv.Shdon}",
            Description: desc,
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
            DeclarationYear: invYear,
            DeclarationQuarter: invQuarter,
            RelatedInvoiceRef: relRef,
            RelatedInvoiceDate: "",
            IsSharedVat: isSharedVat,
            ExcludeFromAmis: false,
            VatRateText: vatRateText,
            CostBucket: InferCostBucket(debit, credit));
    }

    private async Task<Step5EntryDto> BuildBankEntryAsync(
        string companyTaxCode,
        string entryId,
        string sourceType,
        BankTransactionRowDto tx,
        MasterSnapshotDto master,
        IReadOnlyList<ContractRowDto> contracts,
        Dictionary<string, string> projectLookup,
        DateTime now,
        CancellationToken ct)
    {
        bool isIn = sourceType == Step5SourceType.BankIn;
        var amount = isIn ? tx.CreditAmount : tx.DebitAmount;
        var partnerTax = tx.CounterpartyTaxCode?.Trim() ?? "";
        var partnerName = tx.CounterpartyName?.Trim() ?? "";

        string partnerCode = "";
        bool pendingAmis = false;
        if (!string.IsNullOrEmpty(partnerTax) || !string.IsNullOrEmpty(partnerName))
        {
            (partnerCode, pendingAmis) = await ResolveOrCreatePartnerAsync(
                companyTaxCode,
                isIn ? MasterPartnerKind.Customer : MasterPartnerKind.Supplier,
                partnerTax,
                partnerName,
                master,
                ct);
        }

        var (ruleCode, origin, debit, credit, voucher) = MatchRuleOrLedger(
            sourceType, tx.Description, partnerName, master.Rules, master.LedgerHints);

        if (!string.IsNullOrWhiteSpace(tx.DebitGlAccount)) debit = tx.DebitGlAccount;
        if (!string.IsNullOrWhiteSpace(tx.CreditGlAccount)) credit = tx.CreditGlAccount;

        var projectCode = MatchProjectFromText(tx.Description, projectLookup);
        if (string.IsNullOrEmpty(projectCode) && !string.IsNullOrEmpty(partnerTax))
        {
            projectCode = contracts
                .FirstOrDefault(c => c.PartnerTaxCode.Equals(partnerTax, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(c.ProjectCode))
                ?.ProjectCode ?? "";
        }
        projectLookup.TryGetValue(projectCode, out var projectName);

        var reasons = new List<string>();
        if (origin == "DEFAULT") reasons.Add("Chưa khớp quy tắc A5");
        if ((debit is "131" or "331" || credit is "131" or "331") && string.IsNullOrEmpty(partnerCode))
            reasons.Add("Thiếu mã đối tượng công nợ");
        if (pendingAmis) reasons.Add("Đối tượng mới (Chờ nhập AMIS)");

        var status = reasons.Count == 0 ? Step5EntryStatus.AutoMatched : Step5EntryStatus.NeedsReview;

        return new Step5EntryDto(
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
            CostBucket: InferCostBucket(debit, credit));
    }

    private async Task<(string PartnerCode, bool PendingAmis)> ResolveOrCreatePartnerAsync(
        string companyTaxCode,
        string kind,
        string taxCode,
        string name,
        MasterSnapshotDto master,
        CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(taxCode))
        {
            var byTax = master.Partners.FirstOrDefault(p =>
                p.Kind == kind &&
                (p.TaxCodeOrIdentity.Equals(taxCode, StringComparison.OrdinalIgnoreCase) ||
                 p.AmisCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase)));
            if (byTax != null)
                return (byTax.AmisCode, byTax.SyncStatus == MasterSyncStatus.PendingAmis);
        }

        if (!string.IsNullOrEmpty(name))
        {
            var normName = AmisMasterExcelParser.Norm(name);
            var byName = master.Partners.FirstOrDefault(p =>
                p.Kind == kind && AmisMasterExcelParser.Norm(p.Name) == normName);
            if (byName != null)
                return (byName.AmisCode, byName.SyncStatus == MasterSyncStatus.PendingAmis);
        }

        if (string.IsNullOrEmpty(taxCode) && string.IsNullOrEmpty(name))
            return ("", false);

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
        return (created.AmisCode, true);
    }

    private static (string RuleCode, string Origin, string Debit, string Credit, string VoucherType) MatchRuleOrLedger(
        string sourceType,
        string description,
        string partnerName,
        IReadOnlyList<MasterAccountingRuleDto> rules,
        IReadOnlyList<MasterLedgerHintDto> hints)
    {
        var haystack = AmisMasterExcelParser.Norm($"{description} {partnerName}");
        foreach (var r in rules.Where(x => x.IsActive))
        {
            if (!IsRuleCompatibleWithSource(r, sourceType)) continue;
            var kws = (r.Keywords ?? "")
                .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries)
                .Select(k => AmisMasterExcelParser.Norm(k))
                .Where(k => k.Length >= 3)
                .ToList();
            if (kws.Count > 0 && kws.Any(k => haystack.Contains(k, StringComparison.Ordinal)))
                return (r.RuleCode, "RULE_A5", r.DebitAccount, r.CreditAccount, r.AmisVoucherType);
        }

        foreach (var h in hints)
        {
            var sampleNorm = AmisMasterExcelParser.Norm(h.SampleDescription);
            if (!string.IsNullOrEmpty(sampleNorm) && sampleNorm.Length >= 8 &&
                (haystack.Contains(sampleNorm[..Math.Min(16, sampleNorm.Length)], StringComparison.Ordinal) ||
                 (!string.IsNullOrEmpty(partnerName) && sampleNorm.Contains(AmisMasterExcelParser.Norm(partnerName), StringComparison.Ordinal))))
            {
                return ("NKC", "LEDGER_HINT", h.DebitAccount, h.CreditAccount, DefaultVoucherType(sourceType));
            }
        }

        return sourceType switch
        {
            Step5SourceType.InvoicePurchase => ("", "DEFAULT", "6422", "331", "Mua dịch vụ"),
            Step5SourceType.InvoiceSold => ("", "DEFAULT", "131", "5113", "Bán dịch vụ (DV)"),
            Step5SourceType.BankIn => ("", "DEFAULT", "1121", "131", "Thu tiền gửi (BC)"),
            Step5SourceType.BankOut => ("", "DEFAULT", "331", "1121", "Chi tiền gửi (UNC)"),
            _ => ("", "DEFAULT", "6422", "334", "Chứng từ NVK")
        };
    }

    private static bool IsRuleCompatibleWithSource(MasterAccountingRuleDto r, string sourceType)
    {
        var grp = AmisMasterExcelParser.Norm(r.GroupName);
        return sourceType switch
        {
            Step5SourceType.InvoicePurchase => grp.Contains("MUA") || grp.Contains("CHI PHI") || grp.Contains("CCDC"),
            Step5SourceType.InvoiceSold => grp.Contains("BAN") || grp.Contains("DOANH THU"),
            Step5SourceType.BankIn or Step5SourceType.BankOut => grp.Contains("NGAN HANG") || grp.Contains("TIEN"),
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
        foreach (var kv in projects)
        {
            if (norm.Contains(AmisMasterExcelParser.Norm(kv.Key), StringComparison.Ordinal))
                return kv.Key;
        }
        return "";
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
            return AmisMasterExcelParser.Norm(entry.PartnerName);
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
