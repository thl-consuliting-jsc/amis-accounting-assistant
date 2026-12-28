using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public static class Step5ValidationService
{
    public static Gate2ReportDto Evaluate(
        IReadOnlyList<Step5EntryDto> entries,
        MasterSnapshotDto master,
        IReadOnlyList<ContractRowDto> contracts,
        IReadOnlyList<ContractMilestoneRowDto> milestones,
        IReadOnlyList<Step5MissingInvoiceAlertDto> missingInvoices)
    {
        var checks = new List<Gate2CheckItemDto>();
        var validA3Codes = master.Projects
            .Select(p => p.ProjectCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var activeEntries = entries.Where(e => !e.ExcludeFromAmis).ToList();

        // 1. Mã công trình A3 hợp lệ (không mã tạm CT26xx, không "CR", có trong A3)
        var invalidProjects = activeEntries
            .Where(e =>
                (e.DebitAccount.StartsWith("154", StringComparison.Ordinal) ||
                 (validA3Codes.Count > 0 && e.CreditAccount.StartsWith("511", StringComparison.Ordinal))) &&
                (string.IsNullOrWhiteSpace(e.ProjectCode) ||
                 IsTemporaryProjectCode(e.ProjectCode) ||
                 (validA3Codes.Count > 0 && !validA3Codes.Contains(e.ProjectCode))))
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            1, "XD01_PROJECT_CODE", "Mã công trình (A3)",
            "Mỗi dòng 154x/511x phải gắn mã công trình thật trên A3 AMIS (không dùng mã tạm CT26xx hoặc CR).",
            invalidProjects.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Blocker,
            invalidProjects.Count,
            invalidProjects.Count == 0
                ? "Tất cả dòng doanh thu & chi phí công trình đã gắn mã A3 hợp lệ."
                : $"{invalidProjects.Count} dòng thiếu mã công trình hoặc dùng mã chưa có trong danh mục A3.",
            invalidProjects));

        // 2. Ngày xuất hóa đơn trùng ngày BBNT/QT đầu ra
        var soldEntries = activeEntries.Where(e => e.SourceType == Step5SourceType.InvoiceSold).ToList();
        var missingAcceptance = new List<string>();
        foreach (var se in soldEntries)
        {
            var matched = milestones.Any(m =>
                m.DocDate.HasValue &&
                m.DocDate.Value.ToString("yyyy-MM-dd") == se.DocDate &&
                Math.Abs(m.AcceptedTotal - se.TotalAmount) <= 1000m);
            if (!matched) missingAcceptance.Add(se.EntryId);
        }
        checks.Add(new Gate2CheckItemDto(
            2, "XD02_INVOICE_DATE", "Ngày xuất hóa đơn bán ra",
            "Trùng ngày biên bản nghiệm thu hoặc quyết toán đầu ra (Bước 4).",
            missingAcceptance.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            missingAcceptance.Count,
            missingAcceptance.Count == 0
                ? "Mọi hóa đơn bán ra đều khớp ngày nghiệm thu/quyết toán."
                : $"{missingAcceptance.Count} hóa đơn bán ra chưa tìm thấy BBNT/QT cùng ngày ở Bước 4.",
            missingAcceptance));

        // 3. Nội dung hóa đơn bán ra
        var weakDescSold = soldEntries
            .Where(e =>
            {
                var n = AmisMasterExcelParser.Norm(e.Description);
                return !(n.Contains("NGHIEM THU") || n.Contains("QUYET TOAN") || n.Contains("HD") || n.Contains("HOP DONG"));
            })
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            3, "XD03_INVOICE_DESC", "Nội dung hóa đơn",
            "Ghi rõ lần nghiệm thu/quyết toán, số và ngày hợp đồng.",
            weakDescSold.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            weakDescSold.Count,
            weakDescSold.Count == 0
                ? "Nội dung hóa đơn bán ra đầy đủ tham chiếu."
                : $"{weakDescSold.Count} hóa đơn bán ra nên rà lại nội dung số/ngày hợp đồng.",
            weakDescSold));

        // 4. Tạm ứng khách hàng (Có 131 không kèm hóa đơn)
        var advances = activeEntries
            .Where(e => e.SourceType == Step5SourceType.BankIn && e.CreditAccount == "131" &&
                        AmisMasterExcelParser.Norm(e.Description).Contains("TAM UNG"))
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            4, "XD04_ADVANCES", "Tạm ứng khách hàng",
            "Tiền tạm ứng theo hợp đồng không xuất hóa đơn, ghi Có 131.",
            advances.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            advances.Count,
            advances.Count == 0
                ? "Không có khoản tạm ứng bất thường cần xác nhận."
                : $"{advances.Count} khoản thu ghi Có 131 có dấu hiệu tạm ứng — cần xác nhận không xuất HĐ.",
            advances));

        // 5. Chi phí bắt buộc đi qua 154 (BLOCKER nếu Nợ 632 đối ứng 331/152)
        var direct632 = activeEntries
            .Where(e => e.DebitAccount.StartsWith("632", StringComparison.Ordinal) &&
                        (e.CreditAccount.StartsWith("331", StringComparison.Ordinal) || e.CreditAccount.StartsWith("152", StringComparison.Ordinal)))
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            5, "XD05_NO_DIRECT_632", "Chi phí phải đi qua 154",
            "Tuyệt đối không có bút toán Nợ 632 đối ứng trực tiếp 331 hoặc 152.",
            direct632.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Blocker,
            direct632.Count,
            direct632.Count == 0
                ? "Đạt — không có bút toán ghi thẳng 632 đối ứng 331/152."
                : $"CHẶN: Phát hiện {direct632.Count} dòng ghi thẳng Nợ 632 đối ứng 331/152. Phải sửa sang 1541/1542/1543.",
            direct632));

        // 6. Kết chuyển giá vốn công trình đã xuất hóa đơn quyết toán
        var settledProjects = soldEntries
            .Where(e => !string.IsNullOrWhiteSpace(e.ProjectCode))
            .Select(e => e.ProjectCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var missingCogs = settledProjects
            .Where(pc => !activeEntries.Any(e =>
                e.ProjectCode.Equals(pc, StringComparison.OrdinalIgnoreCase) &&
                e.DebitAccount.StartsWith("632", StringComparison.Ordinal) &&
                e.CreditAccount.StartsWith("1545", StringComparison.Ordinal)))
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            6, "XD06_COGS_TRANSFER", "Kết chuyển giá vốn (632 / 1545)",
            "Công trình đã xuất hóa đơn quyết toán phải kết chuyển 1545 về 0 đúng ngày hóa đơn.",
            missingCogs.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            missingCogs.Count,
            missingCogs.Count == 0
                ? "Các công trình có hóa đơn bán ra đã có bút toán kết chuyển 632/1545."
                : $"Cần sinh bút toán kết chuyển 632/1545 cho {missingCogs.Count} công trình: {string.Join(", ", missingCogs)}.",
            []));

        // 7. Dở dang 1545 chi tiết theo công trình
        var wipWithoutProject = activeEntries
            .Where(e => e.DebitAccount.StartsWith("1545", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(e.ProjectCode))
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            7, "XD07_WIP_1545", "Dở dang 1545 chi tiết",
            "Tổng chi tiết 1545 theo từng công trình phải bằng số dư sổ cái.",
            wipWithoutProject.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            wipWithoutProject.Count,
            wipWithoutProject.Count == 0
                ? "Không có dòng 1545 mồ côi thiếu mã công trình."
                : $"{wipWithoutProject.Count} dòng 1545 chưa gắn mã công trình.",
            wipWithoutProject));

        // 8. Hồ sơ đầu vào khớp Bước 4 CFlow
        checks.Add(new Gate2CheckItemDto(
            8, "XD08_INPUT_DOCS", "Hồ sơ đầu vào (HĐKT / BBNT)",
            "Vật tư có HĐKT/BBGH; thầu phụ có HĐKT, nghiệm thu, thanh lý tương xứng đầu ra.",
            missingInvoices.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            missingInvoices.Count,
            missingInvoices.Count == 0
                ? "Chưa phát hiện thiếu hóa đơn so với BBNT/ĐNTT ở Bước 4."
                : $"{missingInvoices.Count} đợt BBNT/ĐNTT chưa thấy hóa đơn khớp số tiền trong kỳ.",
            []));

        var payrollEntries = activeEntries.Where(e => e.SourceType == Step5SourceType.Payroll).ToList();
        // 9. Khoán nhân công cá nhân phải có khấu trừ TNCN 331/3335
        var personalOuts = activeEntries
            .Where(e => e.SourceType == Step5SourceType.BankOut &&
                        AmisMasterExcelParser.Norm(e.Description) is var text &&
                        (BankPaymentHints.IsSalary(text) || text.Contains("NHAN CONG") || (text.Contains("KHOAN") && !text.Contains("TAI KHOAN") && !text.Contains("CHUYEN KHOAN"))) &&
                        // Trả lương mà tháng này đã hạch toán bảng lương thì không thiếu chứng từ.
                        !(e.DebitAccount.StartsWith("334", StringComparison.Ordinal) && payrollEntries.Count > 0) &&
                        string.IsNullOrWhiteSpace(e.PartnerTaxCode))
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            9, "XD09_PERSONAL_LABOR_PIT", "Khoán nhân công cá nhân",
            "Chi cho cá nhân phải có hợp đồng khoán/bảng lương và khấu trừ TNCN 331/3335.",
            personalOuts.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            personalOuts.Count,
            personalOuts.Count == 0
                ? "Không phát hiện khoản chi cá nhân thiếu chứng từ/TNCN."
                : $"{personalOuts.Count} khoản chi nhân công/cá nhân cần kiểm tra HĐ khoán & khấu trừ TNCN 331/3335.",
            personalOuts));

        // 10. Cơ cấu giá vốn tham chiếu (~95% doanh thu; NVL ~70%, NC ~20%, CPC ~10%)
        var breakdowns = BuildProjectBreakdowns(activeEntries, master.Projects);
        var lowMarginProjects = breakdowns
            .Where(b => b.Revenue > 0m && b.CostToRevenuePct < 70m)
            .Select(b => b.ProjectCode)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            10, "XD10_COST_STRUCTURE", "Cơ cấu giá vốn tham chiếu",
            "Tham chiếu giá vốn ~95% doanh thu (NVL ~70%, NC ~20%, CPC ~10%) để phát hiện thiếu chứng từ.",
            lowMarginProjects.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            lowMarginProjects.Count,
            lowMarginProjects.Count == 0
                ? "Tỷ lệ giá vốn/doanh thu các công trình trong ngưỡng tham chiếu."
                : $"{lowMarginProjects.Count} công trình có chi phí ghi nhận < 70% doanh thu ({string.Join(", ", lowMarginProjects)}) — kiểm tra chứng từ còn thiếu.",
            []));

        // 11. Giá trị hợp đồng đầu ra vs tổng hóa đơn đã xuất
        var saleContractCount = contracts.Count(c => c.Direction == "SALE" && c.Status == "APPROVED");
        checks.Add(new Gate2CheckItemDto(
            11, "XD11_CONTRACT_VS_INV", "Giá trị hợp đồng vs hóa đơn",
            "Tổng hóa đơn đã xuất bằng giá trị hợp đồng; lệch thì phải có quyết toán/phụ lục.",
            saleContractCount == 0 || soldEntries.Count > 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            saleContractCount,
            $"Đang theo dõi {saleContractCount} hợp đồng đầu ra đã duyệt và {soldEntries.Count} hóa đơn bán ra trong kỳ.",
            []));

        // 12. Thuế vãng lai 1% (mẫu 05/GTGT) nếu là thầu chính ngoài tỉnh
        var interProvinceCandidates = soldEntries
            .Where(e =>
            {
                var n = AmisMasterExcelParser.Norm($"{e.Description} {e.ProjectName}");
                return n.Length > 0 && !n.Contains("HA NOI") && !n.Contains("HN");
            })
            .Select(e => e.EntryId)
            .ToList();
        checks.Add(new Gate2CheckItemDto(
            12, "XD12_OUT_OF_PROVINCE_VAT", "Thuế vãng lai 1% (05/GTGT)",
            "Thầu chính có công trình ngoài tỉnh phải khai mẫu 05/GTGT (1% doanh thu chưa thuế).",
            interProvinceCandidates.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            interProvinceCandidates.Count,
            interProvinceCandidates.Count == 0
                ? "Chưa phát hiện hóa đơn bán ra ngoài tỉnh cần xét vãng lai."
                : $"{interProvinceCandidates.Count} hóa đơn bán ra cần xác nhận vai trò thầu chính/thầu phụ & địa điểm công trình.",
            interProvinceCandidates));

        // 13. Phân bổ thuế đầu vào dùng chung (TH02)
        bool hasExemptIncome = activeEntries.Any(e => e.CreditAccount.StartsWith("5153", StringComparison.Ordinal));
        int sharedVatCount = activeEntries.Count(e => e.SourceType == Step5SourceType.InvoicePurchase && e.IsSharedVat);
        bool vatOk = !hasExemptIncome || sharedVatCount > 0;
        checks.Add(new Gate2CheckItemDto(
            13, "XD13_SHARED_VAT_TH02", "Phân bổ thuế đầu vào (TH02)",
            "Có doanh thu không chịu thuế (5153) thì phải gắn cờ DC và phân bổ Nợ 64228 / Có 1331.",
            vatOk ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            hasExemptIncome ? sharedVatCount : 0,
            vatOk
                ? $"Đạt — {sharedVatCount} hóa đơn đầu vào dùng chung (DC) sẵn sàng phân bổ tại tab PB VAT."
                : "Phát hiện doanh thu không chịu thuế (5153) nhưng chưa có hóa đơn đầu vào gắn cờ DC.",
            []));

        // 14. Khoản thu chi chưa rõ: để nguyên là vào sổ theo mặc định 331/131, nên phải có người quyết định
        var unconfirmed = activeEntries.Where(e => (e.SourceType is Step5SourceType.BankIn or Step5SourceType.BankOut) &&
            e.Status == Step5EntryStatus.NeedsReview && (e.MatchOrigin is "DEFAULT" or "BUILTIN")).ToList();
        var unclear = unconfirmed.Where(e => e.MatchOrigin == "DEFAULT").ToList();
        checks.Add(new Gate2CheckItemDto(
            14, "XD14_UNCLEAR_BANK", "Khoản thu chi chưa rõ",
            "Mỗi khoản tiền web chưa rõ phải được kế toán bấm Đúng hoặc Sửa định khoản.",
            unclear.Count > 0 ? GateCheckStatus.Blocker : unconfirmed.Count > 0 ? GateCheckStatus.Warning : GateCheckStatus.Pass,
            unclear.Count > 0 ? unclear.Count : unconfirmed.Count,
            unclear.Count > 0
                ? $"{unclear.Count} khoản thu chi chưa rõ, đang ghi tạm 331 hoặc 131. Bấm Đúng hoặc Sửa từng khoản."
                : unconfirmed.Count > 0
                    ? $"{unconfirmed.Count} khoản web tự nhận ra, kế toán nên xem lại."
                    : "Mọi khoản thu chi đã rõ định khoản.",
            (unclear.Count > 0 ? unclear : unconfirmed).Select(e => e.EntryId).ToList()));

        // 15. Tiền vào phải ghi Nợ 112, tiền ra phải ghi Có 112, ngoại tệ phải có tỷ giá
        var wrongSide = activeEntries.Where(e => !Step5ClassificationService.FitsMoneyDirection(e.DebitAccount, e.CreditAccount, e.SourceType)).ToList();
        var noRate = activeEntries.Where(e => Step5ClassificationService.IsForeignBank(e) && e.ExchangeRate <= 1m).ToList();
        var moneyErrors = wrongSide.Concat(noRate).Select(e => e.EntryId).Distinct().ToList();
        checks.Add(new Gate2CheckItemDto(
            15, "XD15_MONEY_DIRECTION", "Chiều tiền và tỷ giá",
            "Tiền vào ghi Nợ 112, tiền ra ghi Có 112. Giao dịch ngoại tệ phải có tỷ giá.",
            moneyErrors.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Blocker,
            moneyErrors.Count,
            moneyErrors.Count == 0
                ? "Mọi giao dịch ngân hàng ghi đúng chiều tiền."
                : string.Join(" ", new[]
                {
                    wrongSide.Count > 0 ? $"{wrongSide.Count} giao dịch ghi ngược chiều tiền, hãy bấm Chạy phân loại hoặc Sửa." : "",
                    noRate.Count > 0 ? $"{noRate.Count} giao dịch ngoại tệ chưa có tỷ giá." : ""
                }.Where(x => x.Length > 0)),
            moneyErrors));

        // 16. Bảng lương và BHXH
        var payrollReview = payrollEntries.Where(e => e.Status == Step5EntryStatus.NeedsReview).ToList();
        var salaryPaid = activeEntries.Where(e => e.SourceType == Step5SourceType.BankOut && e.DebitAccount.StartsWith("334", StringComparison.Ordinal)).ToList();
        var salaryWithoutSheet = payrollEntries.Count == 0 ? salaryPaid : [];
        checks.Add(new Gate2CheckItemDto(
            16, "XD16_PAYROLL", "Bảng lương và BHXH",
            "Có trả lương thì phải có bảng lương: chi phí 642/334, thuế TNCN 334/3335, BHXH 3383, 3384, 3385.",
            payrollReview.Count == 0 && salaryWithoutSheet.Count == 0 ? GateCheckStatus.Pass : GateCheckStatus.Warning,
            payrollReview.Count + salaryWithoutSheet.Count,
            salaryWithoutSheet.Count > 0
                ? $"Đã trả lương {salaryWithoutSheet.Sum(e => e.TotalAmount):#,##0} đ nhưng chưa hạch toán bảng lương. Gửi bảng lương Excel ở Bước 3 rồi chạy phân loại lại."
                : payrollReview.Count > 0
                    ? $"{payrollReview.Count} bút toán từ bảng lương cần kế toán xem lại."
                    : payrollEntries.Count == 0
                        ? "Kỳ này chưa có bảng lương và không có khoản trả lương."
                        : $"Đã hạch toán {payrollEntries.Count} bút toán từ bảng lương.",
            payrollReview.Concat(salaryWithoutSheet).Select(e => e.EntryId).ToList()));

        int passCount = checks.Count(c => c.Status == GateCheckStatus.Pass);
        int warnCount = checks.Count(c => c.Status == GateCheckStatus.Warning);
        int blockerCount = checks.Count(c => c.Status == GateCheckStatus.Blocker);

        return new Gate2ReportDto(
            PassCount: passCount,
            WarningCount: warnCount,
            BlockerCount: blockerCount,
            CanSubmit: blockerCount == 0 && activeEntries.Count > 0,
            Checks: checks,
            ProjectBreakdowns: breakdowns,
            EvaluatedAtUtc: DateTime.UtcNow);
    }

    public static List<ProjectCostBreakdownDto> BuildProjectBreakdowns(
        IReadOnlyList<Step5EntryDto> entries,
        IReadOnlyList<MasterProjectDto> projects)
    {
        var nameMap = projects.ToDictionary(p => p.ProjectCode, p => p.ProjectName, StringComparer.OrdinalIgnoreCase);
        var groups = entries
            .Where(e => !e.ExcludeFromAmis && !string.IsNullOrWhiteSpace(e.ProjectCode))
            .GroupBy(e => e.ProjectCode, StringComparer.OrdinalIgnoreCase);

        var list = new List<ProjectCostBreakdownDto>();
        foreach (var g in groups)
        {
            var rev = g.Where(e => e.SourceType == Step5SourceType.InvoiceSold || e.CreditAccount.StartsWith("511", StringComparison.Ordinal))
                .Sum(e => e.PreTaxAmount);
            var mat = g.Where(e => e.DebitAccount.StartsWith("1541", StringComparison.Ordinal)).Sum(e => e.PreTaxAmount);
            var lab = g.Where(e => e.DebitAccount.StartsWith("1542", StringComparison.Ordinal)).Sum(e => e.PreTaxAmount);
            var ovh = g.Where(e => e.DebitAccount.StartsWith("1543", StringComparison.Ordinal)).Sum(e => e.PreTaxAmount);
            var total = mat + lab + ovh;
            var pct = rev > 0m ? Math.Round(total * 100m / rev, 1) : 0m;
            nameMap.TryGetValue(g.Key, out var pName);
            list.Add(new ProjectCostBreakdownDto(g.Key, pName ?? g.Key, rev, mat, lab, ovh, total, pct));
        }
        return list.OrderByDescending(x => x.Revenue).ThenByDescending(x => x.TotalCost).ToList();
    }

    private static bool IsTemporaryProjectCode(string code)
    {
        var norm = AmisMasterExcelParser.Norm(code);
        return norm.StartsWith("CT26", StringComparison.Ordinal) ||
               norm == "CR" ||
               norm.Contains("CHUA RO", StringComparison.Ordinal);
    }
}
