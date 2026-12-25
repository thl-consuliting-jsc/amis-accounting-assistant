using System.IO.Compression;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed class Step6ExportService(
    IStep5Repository step5Repo,
    IMasterDataRepository masterRepo,
    SqlIdentityRepository? identityRepo = null,
    IGoogleDriveStorageClient? driveStorage = null,
    IDataProtectionProvider? dataProtection = null)
{
    private const int Step6FolderIndex = 5; // "Bước 6 - File nhập AMIS" in AccountingDrive.Steps

    public async Task<(byte[] Bytes, string FileName)> BuildVatWorkbookAsync(
        string taxCode, int month, int year, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại Bước 5 cho kỳ này.");

        var bytes = RenderThlVatWorkbook(snap);
        return (bytes, $"THL-Bang_ke_thue_{mst}_T{month:D2}.{year:D4}.xlsx");
    }

    public async Task<(byte[] ZipBytes, string ZipFileName, List<string> EntryNames)> BuildAmisPackageZipAsync(
        string taxCode, int month, int year, CancellationToken ct = default)
    {
        var files = await BuildPackageFilesAsync(taxCode.Trim(), month, year, ct);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await stream.WriteAsync(content, ct);
            }
        }
        var zipName = $"Bo_File_AMIS_{taxCode.Trim()}_T{month:D2}.{year:D4}.zip";
        return (ms.ToArray(), zipName, files.Select(f => f.Name).ToList());
    }

    public async Task<Step6PublishResultDto> PublishToDriveAsync(
        Guid orgId, string taxCode, int month, int year, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var periodKey = $"T{month:D2}.{year:D4}";
        var files = await BuildPackageFilesAsync(mst, month, year, ct);
        var names = files.Select(f => f.Name).ToList();

        if (orgId == Guid.Empty || identityRepo == null || driveStorage == null || dataProtection == null)
        {
            return new Step6PublishResultDto(periodKey, 0, names, false,
                "Chưa cấu hình kết nối Google Drive trên máy chủ. Bạn vẫn có thể tải trọn bộ ZIP về máy.");
        }

        try
        {
            var resolved = await identityRepo.ResolveDrive(orgId, mst, null, ct);
            if (resolved == null)
            {
                return new Step6PublishResultDto(periodKey, 0, names, false,
                    $"MST {mst} chưa được gắn kho Google Drive. Hãy gắn kho hoặc tải trọn bộ ZIP.");
            }

            var refresh = dataProtection.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(resolved.Value.Key.Cipher);
            var token = await driveStorage.RefreshAccessTokenAsync(refresh, ct);
            var baseFolder = await driveStorage.EnsureStepBaseFolderAsync(token, resolved.Value.Key.Root, mst, Step6FolderIndex, ct);
            var yearFolder = await driveStorage.EnsureChildFolderAsync(token, baseFolder, $"Năm {year}", ct);
            var monthFolder = await driveStorage.EnsureChildFolderAsync(token, yearFolder, $"Tháng {month:D2}", ct);

            int uploaded = 0;
            foreach (var (name, content) in files)
            {
                using var ms = new MemoryStream(content, writable: false);
                await driveStorage.UpsertManagedFileAsync(
                    token,
                    monthFolder,
                    category: "Step6_AMIS",
                    appPropertyKey: "thlStep6File",
                    appPropertyValue: $"{mst}_{periodKey}_{name}",
                    fileName: name,
                    contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    data: ms,
                    ct: ct);
                uploaded++;
            }

            return new Step6PublishResultDto(periodKey, uploaded, names, true,
                $"Đã lưu {uploaded} tệp vào Google Drive: Bước 6 - File nhập AMIS/Năm {year}/Tháng {month:D2}.");
        }
        catch (Exception ex)
        {
            return new Step6PublishResultDto(periodKey, 0, names, false,
                $"Không thể đẩy lên Google Drive: {ex.Message}");
        }
    }

    private async Task<List<(string Name, byte[] Content)>> BuildPackageFilesAsync(
        string mst, int month, int year, CancellationToken ct)
    {
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại Bước 5 cho kỳ này.");
        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var periodTag = $"T{month:D2}";
        var active = snap.Entries.Where(e => !e.ExcludeFromAmis).ToList();

        var files = new List<(string Name, byte[] Content)>
        {
            ($"0. Ghi_chu_doi_chieu_{periodTag}.xlsx", RenderControlNotesWorkbook(snap)),
            ($"1. Phieu_thu_tien_gui_{periodTag}.xlsx", RenderBankVoucherWorkbook("Phieu thu tien gui", active.Where(e => e.SourceType == Step5SourceType.BankIn).ToList(), isIn: true)),
            ($"2. Phieu_chi_tien_gui_{periodTag}.xlsx", RenderBankVoucherWorkbook("Phieu chi tien gui", active.Where(e => e.SourceType == Step5SourceType.BankOut).ToList(), isIn: false)),
            ($"3. Mua_dich_vu_{periodTag}.xlsx", RenderInvoiceVoucherWorkbook("Mua dich vu", active.Where(e => e.SourceType == Step5SourceType.InvoicePurchase).ToList(), isSold: false)),
            ($"4. Ban_dich_vu_{periodTag}.xlsx", RenderInvoiceVoucherWorkbook("Ban dich vu", active.Where(e => e.SourceType == Step5SourceType.InvoiceSold).ToList(), isSold: true)),
            ($"5. Chung_tu_NVK_{periodTag}.xlsx", RenderNvkWorkbook(snap)),
            ($"THL-Bang_ke_thue_{mst}_{periodTag}.{year}.xlsx", RenderThlVatWorkbook(snap))
        };

        var (pendingPartners, pendingProjects) = await masterRepo.GetPendingDeltasAsync(mst, ct: ct);
        if (pendingPartners.Count > 0 || pendingProjects.Count > 0)
        {
            var deltaBytes = AmisDeltaExcelWriter.BuildPendingDeltaWorkbook(mst, snap.PeriodKey, pendingPartners, pendingProjects);
            files.Add(($"7. Danh_muc_doi_tuong_can_them_{periodTag}.xlsx", deltaBytes));
        }

        return files;
    }

    public static byte[] RenderThlVatWorkbook(Step5PeriodSnapshotDto snap)
    {
        using var wb = new XLWorkbook();
        var purchases = snap.Entries.Where(e => e.SourceType == Step5SourceType.InvoicePurchase).ToList();
        var sales = snap.Entries.Where(e => e.SourceType == Step5SourceType.InvoiceSold).ToList();
        var currentQuarter = ((snap.Month - 1) / 3) + 1;

        // Tab 1: Đầu vào
        var wsIn = wb.AddWorksheet("Đầu vào");
        wsIn.Cell(1, 1).Value = $"BẢNG KÊ HÓA ĐƠN MUA VÀO — MST {snap.CompanyTaxCode} (Kỳ {snap.PeriodKey})";
        wsIn.Cell(1, 1).Style.Font.Bold = true;
        wsIn.Cell(1, 1).Style.Font.FontSize = 12;
        wsIn.Cell(2, 1).Value = "Ghi chú: Hóa đơn bị thay thế/hủy giữ nguyên dòng, cột B ghi KKK, cột V ghi KHT. Hóa đơn dùng chung phân bổ VAT ghi cột F = DC.";

        string[] inHeaders =
        [
            "Năm KK", "Quý KK", "Năm HĐ", "Quý HĐ", "STT", "Phân loại (DC)",
            "Số HĐ", "Ngày HĐ", "Tên người bán", "MST người bán", "Nội dung",
            "Chưa thuế", "Thuế suất", "Tiền thuế", "Tổng tiền",
            "Trạng thái HĐ", "HĐ liên quan", "Ngày HĐ gốc",
            "Mã công trình (A3)", "Ghi chú", "Đối tượng (A2)", "TK hạch toán", "TK thuế"
        ];
        WriteHeaderRow(wsIn, 4, inHeaders, "#DBEAFE");
        int r = 5;
        for (int i = 0; i < purchases.Count; i++)
        {
            var e = purchases[i];
            wsIn.Cell(r, 1).Value = int.TryParse(e.DeclarationYear, out var dy) ? dy : snap.Year;
            wsIn.Cell(r, 2).Value = e.DeclarationQuarter;
            wsIn.Cell(r, 3).Value = e.DocDate.Length >= 4 && int.TryParse(e.DocDate[..4], out var iy) ? iy : snap.Year;
            wsIn.Cell(r, 4).Value = ParseQuarterFromDate(e.DocDate, currentQuarter);
            wsIn.Cell(r, 5).Value = i + 1;
            wsIn.Cell(r, 6).Value = e.IsSharedVat ? "DC" : "";
            wsIn.Cell(r, 7).Value = e.DocNumber;
            wsIn.Cell(r, 8).Value = e.DocDate;
            wsIn.Cell(r, 9).Value = e.PartnerName;
            wsIn.Cell(r, 10).Value = e.PartnerTaxCode;
            wsIn.Cell(r, 11).Value = e.Description;
            wsIn.Cell(r, 12).Value = e.PreTaxAmount;
            wsIn.Cell(r, 13).Value = e.VatRateText;
            wsIn.Cell(r, 14).Value = e.VatAmount;
            wsIn.Cell(r, 15).Value = e.TotalAmount;
            wsIn.Cell(r, 16).Value = e.InvoiceStatusText;
            wsIn.Cell(r, 17).Value = e.RelatedInvoiceRef;
            wsIn.Cell(r, 18).Value = e.RelatedInvoiceDate;
            wsIn.Cell(r, 19).Value = e.ProjectCode;
            wsIn.Cell(r, 20).Value = e.ReviewReason;
            wsIn.Cell(r, 21).Value = e.PartnerCode;
            wsIn.Cell(r, 22).Value = e.DebitAccount;
            wsIn.Cell(r, 23).Value = e.VatAccount;
            r++;
        }
        wsIn.Range(5, 12, Math.Max(5, r - 1), 15).Style.NumberFormat.Format = "#,##0";
        wsIn.Columns().AdjustToContents();

        // Tab 2: Đầu ra
        var wsOut = wb.AddWorksheet("Đầu ra");
        wsOut.Cell(1, 1).Value = $"BẢNG KÊ HÓA ĐƠN BÁN RA — MST {snap.CompanyTaxCode} (Kỳ {snap.PeriodKey})";
        wsOut.Cell(1, 1).Style.Font.Bold = true;
        wsOut.Cell(1, 1).Style.Font.FontSize = 12;

        string[] outHeaders =
        [
            "Năm KK", "Quý KK", "Năm HĐ", "Quý HĐ", "STT",
            "Số HĐ", "Ngày HĐ", "Tên khách hàng", "MST khách hàng", "Nội dung",
            "Chưa thuế", "Thuế suất", "Tiền thuế", "Tổng tiền",
            "Trạng thái HĐ", "HĐ liên quan", "Mã công trình (A3)", "TK doanh thu", "TK thuế"
        ];
        WriteHeaderRow(wsOut, 4, outHeaders, "#DCFCE7");
        int ro = 5;
        for (int i = 0; i < sales.Count; i++)
        {
            var e = sales[i];
            wsOut.Cell(ro, 1).Value = int.TryParse(e.DeclarationYear, out var dy) ? dy : snap.Year;
            wsOut.Cell(ro, 2).Value = e.DeclarationQuarter;
            wsOut.Cell(ro, 3).Value = e.DocDate.Length >= 4 && int.TryParse(e.DocDate[..4], out var iy) ? iy : snap.Year;
            wsOut.Cell(ro, 4).Value = ParseQuarterFromDate(e.DocDate, currentQuarter);
            wsOut.Cell(ro, 5).Value = i + 1;
            wsOut.Cell(ro, 6).Value = e.DocNumber;
            wsOut.Cell(ro, 7).Value = e.DocDate;
            wsOut.Cell(ro, 8).Value = e.PartnerName;
            wsOut.Cell(ro, 9).Value = e.PartnerTaxCode;
            wsOut.Cell(ro, 10).Value = e.Description;
            wsOut.Cell(ro, 11).Value = e.PreTaxAmount;
            wsOut.Cell(ro, 12).Value = e.VatRateText;
            wsOut.Cell(ro, 13).Value = e.VatAmount;
            wsOut.Cell(ro, 14).Value = e.TotalAmount;
            wsOut.Cell(ro, 15).Value = e.InvoiceStatusText;
            wsOut.Cell(ro, 16).Value = e.RelatedInvoiceRef;
            wsOut.Cell(ro, 17).Value = e.ProjectCode;
            wsOut.Cell(ro, 18).Value = e.CreditAccount;
            wsOut.Cell(ro, 19).Value = e.VatAccount;
            ro++;
        }
        wsOut.Range(5, 11, Math.Max(5, ro - 1), 14).Style.NumberFormat.Format = "#,##0";
        wsOut.Columns().AdjustToContents();

        // Tab 3: PB VAT (Quy tắc TH02: Nợ 64228 / Có 1331)
        var wsPb = wb.AddWorksheet("PB VAT");
        wsPb.Cell(1, 1).Value = $"PHÂN BỔ THUẾ GTGT ĐẦU VÀO DÙNG CHUNG (TH02) — {snap.CompanyTaxCode}";
        wsPb.Cell(1, 1).Style.Font.Bold = true;
        wsPb.Cell(1, 1).Style.Font.FontSize = 12;

        string[] pbHeaders =
        [
            "Kỳ", "Doanh thu chịu thuế", "Doanh thu không chịu thuế (5153)",
            "Tổng doanh thu", "Tỷ lệ không chịu thuế",
            "Thuế đầu vào dùng chung (DC)", "Thuế được khấu trừ", "Thuế không được khấu trừ (64228/1331)"
        ];
        WriteHeaderRow(wsPb, 3, pbHeaders, "#FEF3C7");
        decimal taxableRev = sales.Where(e => !e.ExcludeFromAmis && e.VatRateText != "KCT").Sum(e => e.PreTaxAmount);
        decimal exemptRev = snap.Entries
            .Where(e => !e.ExcludeFromAmis && e.CreditAccount.StartsWith("5153", StringComparison.Ordinal))
            .Sum(e => e.PreTaxAmount);
        int lastInRow = Math.Max(5, r - 1);

        wsPb.Cell(4, 1).Value = $"Q{currentQuarter}/{snap.Year}";
        wsPb.Cell(4, 2).Value = taxableRev;
        wsPb.Cell(4, 3).Value = exemptRev;
        wsPb.Cell(4, 4).FormulaA1 = "B4+C4";
        wsPb.Cell(4, 5).FormulaA1 = "IF(D4=0,0,C4/D4)";
        wsPb.Cell(4, 6).FormulaA1 = $"SUMIFS('Đầu vào'!N5:N{lastInRow},'Đầu vào'!F5:F{lastInRow},\"DC\",'Đầu vào'!B5:B{lastInRow},\"<>KKK\")";
        wsPb.Cell(4, 7).FormulaA1 = "F4-H4";
        wsPb.Cell(4, 8).FormulaA1 = "ROUND(F4*E4,0)";
        wsPb.Range(4, 2, 4, 4).Style.NumberFormat.Format = "#,##0";
        wsPb.Cell(4, 5).Style.NumberFormat.Format = "0.00%";
        wsPb.Range(4, 6, 4, 8).Style.NumberFormat.Format = "#,##0";
        wsPb.Columns().AdjustToContents();

        // Tab 4: THUẾ GTGT (VATTH)
        var wsVat = wb.AddWorksheet("THUẾ GTGT");
        wsVat.Cell(1, 1).Value = $"TỔNG HỢP & ĐỐI CHIẾU THUẾ GTGT (VATTH) — MST {snap.CompanyTaxCode}";
        wsVat.Cell(1, 1).Style.Font.Bold = true;
        wsVat.Cell(1, 1).Style.Font.FontSize = 12;
        wsVat.Cell(2, 1).Value = $"Kỳ lập: {snap.PeriodKey} · Dòng 'Check' tự cộng từ tab Đầu vào & Đầu ra (loại bỏ dòng KKK).";

        string[] vatHeaders =
        [
            "Năm", "Quý", "Loại dòng", "[23] Giá trị mua vào", "[24] Thuế GTGT mua vào",
            "[26] DT KCT", "[32] DT chịu thuế", "[33] Thuế GTGT đầu ra",
            "[37] Điều chỉnh giảm", "[38] Điều chỉnh tăng", "Số AMIS 1331", "Chênh lệch", "Ghi chú"
        ];
        WriteHeaderRow(wsVat, 4, vatHeaders, "#E2E8F0");
        int lastOutRow = Math.Max(5, ro - 1);

        for (int q = 1; q <= 4; q++)
        {
            int rowCt = 5 + (q - 1) * 2;
            int rowChk = rowCt + 1;

            wsVat.Cell(rowCt, 1).Value = snap.Year;
            wsVat.Cell(rowCt, 2).Value = q;
            wsVat.Cell(rowCt, 3).Value = "CT";
            wsVat.Cell(rowCt, 13).Value = "Nhập số tờ khai chính thức (hoặc thêm dòng BS1 nếu bổ sung)";

            wsVat.Cell(rowChk, 1).Value = snap.Year;
            wsVat.Cell(rowChk, 2).Value = q;
            wsVat.Cell(rowChk, 3).Value = "Check";
            wsVat.Cell(rowChk, 4).FormulaA1 = $"SUMIFS('Đầu vào'!L5:L{lastInRow},'Đầu vào'!A5:A{lastInRow},A{rowChk},'Đầu vào'!B5:B{lastInRow},\"{q}\")";
            wsVat.Cell(rowChk, 5).FormulaA1 = $"SUMIFS('Đầu vào'!N5:N{lastInRow},'Đầu vào'!A5:A{lastInRow},A{rowChk},'Đầu vào'!B5:B{lastInRow},\"{q}\")";
            wsVat.Cell(rowChk, 6).FormulaA1 = $"SUMIFS('Đầu ra'!K5:K{lastOutRow},'Đầu ra'!A5:A{lastOutRow},A{rowChk},'Đầu ra'!B5:B{lastOutRow},\"{q}\",'Đầu ra'!L5:L{lastOutRow},\"KCT\")";
            wsVat.Cell(rowChk, 7).FormulaA1 = $"SUMIFS('Đầu ra'!K5:K{lastOutRow},'Đầu ra'!A5:A{lastOutRow},A{rowChk},'Đầu ra'!B5:B{lastOutRow},\"{q}\",'Đầu ra'!L5:L{lastOutRow},\"<>KCT\")";
            wsVat.Cell(rowChk, 8).FormulaA1 = $"SUMIFS('Đầu ra'!M5:M{lastOutRow},'Đầu ra'!A5:A{lastOutRow},A{rowChk},'Đầu ra'!B5:B{lastOutRow},\"{q}\")";
            wsVat.Cell(rowChk, 12).FormulaA1 = $"E{rowChk}-K{rowChk}";
            wsVat.Range(rowCt, 1, rowChk, 13).Style.NumberFormat.Format = "#,##0";
            wsVat.Cell(rowCt, 1).Style.NumberFormat.Format = "0";
            wsVat.Cell(rowCt, 2).Style.NumberFormat.Format = "0";
            wsVat.Cell(rowChk, 1).Style.NumberFormat.Format = "0";
            wsVat.Cell(rowChk, 2).Style.NumberFormat.Format = "0";
            wsVat.Row(rowChk).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }
        wsVat.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderControlNotesWorkbook(Step5PeriodSnapshotDto snap)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Ghi_chu_doi_chieu");
        ws.Cell(1, 1).Value = $"GHI CHÚ ĐỐI CHIẾU & 13 KIỂM TRA XÂY DỰNG — MST {snap.CompanyTaxCode} ({snap.PeriodKey})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 12;

        ws.Cell(3, 1).Value = "Trạng thái duyệt Cổng 3:";
        ws.Cell(3, 2).Value = snap.Approval?.Status ?? PeriodApprovalStatus.Draft;
        ws.Cell(3, 3).Value = snap.Approval?.ReviewedBy != null ? $"Người duyệt: {snap.Approval.ReviewedBy}" : "";

        string[] headers = ["#", "Mã kiểm tra", "Nội dung kiểm tra", "Trạng thái", "Số dòng ảnh hưởng", "Chi tiết"];
        WriteHeaderRow(ws, 5, headers, "#E2E8F0");
        int r = 6;
        foreach (var c in snap.Gate2?.Checks ?? [])
        {
            ws.Cell(r, 1).Value = c.Index;
            ws.Cell(r, 2).Value = c.Code;
            ws.Cell(r, 3).Value = c.Title;
            ws.Cell(r, 4).Value = c.Status;
            ws.Cell(r, 5).Value = c.AffectedCount;
            ws.Cell(r, 6).Value = c.Detail;
            if (c.Status == GateCheckStatus.Blocker)
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#FEE2E2");
            else if (c.Status == GateCheckStatus.Warning)
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#FEF3C7");
            else
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#DCFCE7");
            r++;
        }

        if (snap.Gate2?.ProjectBreakdowns.Count > 0)
        {
            r += 2;
            ws.Cell(r, 1).Value = "CƠ CẤU GIÁ VỐN THEO CÔNG TRÌNH (THAM CHIẾU ~95% DOANH THU; NVL 70%, NC 20%, CPC 10%)";
            ws.Cell(r, 1).Style.Font.Bold = true;
            r++;
            WriteHeaderRow(ws, r, ["Mã CT (A3)", "Tên công trình", "Doanh thu", "NVL (1541)", "NC (1542)", "CPC (1543)", "Tổng giá vốn", "% Giá vốn / DT"], "#DBEAFE");
            r++;
            foreach (var b in snap.Gate2.ProjectBreakdowns)
            {
                ws.Cell(r, 1).Value = b.ProjectCode;
                ws.Cell(r, 2).Value = b.ProjectName;
                ws.Cell(r, 3).Value = b.Revenue;
                ws.Cell(r, 4).Value = b.Material1541;
                ws.Cell(r, 5).Value = b.Labor1542;
                ws.Cell(r, 6).Value = b.Overhead1543;
                ws.Cell(r, 7).Value = b.TotalCost;
                ws.Cell(r, 8).Value = b.CostToRevenuePct / 100m;
                ws.Range(r, 3, r, 7).Style.NumberFormat.Format = "#,##0";
                ws.Cell(r, 8).Style.NumberFormat.Format = "0.0%";
                r++;
            }
        }
        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderBankVoucherWorkbook(string title, List<Step5EntryDto> items, bool isIn)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Du_lieu");
        ws.Cell(1, 1).Value = title.ToUpperInvariant() + " — MẪU NHẬP MISA AMIS";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Ngày chứng từ", "Số chứng từ", "Mã đối tượng", "Tên đối tượng", "Diễn giải", "TK Nợ", "TK Có", "Số tiền", "Mã công trình"];
        WriteHeaderRow(ws, 8, headers, "#E2E8F0");
        int r = 9;
        foreach (var e in items)
        {
            ws.Cell(r, 1).Value = e.DocDate;
            ws.Cell(r, 2).Value = e.DocDate;
            ws.Cell(r, 3).Value = e.DocNumber;
            ws.Cell(r, 4).Value = e.PartnerCode;
            ws.Cell(r, 5).Value = e.PartnerName;
            ws.Cell(r, 6).Value = e.Description;
            ws.Cell(r, 7).Value = isIn ? e.DebitAccount : e.DebitAccount;
            ws.Cell(r, 8).Value = e.CreditAccount;
            ws.Cell(r, 9).Value = e.TotalAmount;
            ws.Cell(r, 10).Value = e.ProjectCode;
            r++;
        }
        ws.Range(9, 9, Math.Max(9, r - 1), 9).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderInvoiceVoucherWorkbook(string title, List<Step5EntryDto> items, bool isSold)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Du_lieu");
        ws.Cell(1, 1).Value = title.ToUpperInvariant() + " — MẪU NHẬP MISA AMIS";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Số chứng từ", "Số hóa đơn", "Mã đối tượng", "Tên đối tượng", "Diễn giải", "TK Nợ", "TK Có", "Tiền hàng", "TK Thuế", "Tiền thuế", "Tổng tiền", "Mã công trình (A3)", "HĐ gốc (nếu TT/ĐC)"];
        WriteHeaderRow(ws, 3, headers, "#E2E8F0");
        int r = 4;
        foreach (var e in items)
        {
            ws.Cell(r, 1).Value = e.DocDate;
            ws.Cell(r, 2).Value = e.DocNumber;
            ws.Cell(r, 3).Value = e.DocNumber;
            ws.Cell(r, 4).Value = e.PartnerCode;
            ws.Cell(r, 5).Value = e.PartnerName;
            ws.Cell(r, 6).Value = e.Description;
            ws.Cell(r, 7).Value = isSold ? e.DebitAccount : e.DebitAccount;
            ws.Cell(r, 8).Value = e.CreditAccount;
            ws.Cell(r, 9).Value = e.PreTaxAmount;
            ws.Cell(r, 10).Value = e.VatAccount;
            ws.Cell(r, 11).Value = e.VatAmount;
            ws.Cell(r, 12).Value = e.TotalAmount;
            ws.Cell(r, 13).Value = e.ProjectCode;
            ws.Cell(r, 14).Value = e.RelatedInvoiceRef;
            r++;
        }
        ws.Range(4, 9, Math.Max(4, r - 1), 9).Style.NumberFormat.Format = "#,##0";
        ws.Range(4, 11, Math.Max(4, r - 1), 12).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderNvkWorkbook(Step5PeriodSnapshotDto snap)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Chung_tu_NVK");
        ws.Cell(1, 1).Value = $"CHỨNG TỪ NGHIỆP VỤ KHÁC (NVK) — MST {snap.CompanyTaxCode} ({snap.PeriodKey})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Số CT", "Diễn giải", "TK Nợ", "TK Có", "Số tiền", "Mã công trình (A3)", "Ghi chú"];
        WriteHeaderRow(ws, 3, headers, "#E2E8F0");
        var endDate = new DateTime(snap.Year, snap.Month, DateTime.DaysInMonth(snap.Year, snap.Month)).ToString("yyyy-MM-dd");
        int r = 4;

        // Suggest GV08: 1545 / 1541, 1542, 1543 per project
        foreach (var b in snap.Gate2?.ProjectBreakdowns ?? [])
        {
            if (b.Material1541 > 0m)
            {
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí NVL công trình {b.ProjectCode}", "1545", "1541", b.Material1541, b.ProjectCode, "GV08");
            }
            if (b.Labor1542 > 0m)
            {
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí nhân công công trình {b.ProjectCode}", "1545", "1542", b.Labor1542, b.ProjectCode, "GV08");
            }
            if (b.Overhead1543 > 0m)
            {
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí chung công trình {b.ProjectCode}", "1545", "1543", b.Overhead1543, b.ProjectCode, "GV08");
            }
            if (b.Revenue > 0m && b.TotalCost > 0m)
            {
                WriteNvkRow(ws, r++, endDate, $"GV09-{snap.Month:D2}", $"Kết chuyển giá vốn công trình {b.ProjectCode}", "632", "1545", b.TotalCost, b.ProjectCode, "GV09");
            }
        }

        ws.Range(4, 6, Math.Max(4, r - 1), 6).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteNvkRow(IXLWorksheet ws, int r, string date, string no, string desc, string dr, string cr, decimal amt, string projectCode, string note)
    {
        ws.Cell(r, 1).Value = date;
        ws.Cell(r, 2).Value = no;
        ws.Cell(r, 3).Value = desc;
        ws.Cell(r, 4).Value = dr;
        ws.Cell(r, 5).Value = cr;
        ws.Cell(r, 6).Value = amt;
        ws.Cell(r, 7).Value = projectCode;
        ws.Cell(r, 8).Value = note;
    }

    private static void WriteHeaderRow(IXLWorksheet ws, int row, string[] headers, string bgHex)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(row, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(bgHex);
        }
    }

    private static int ParseQuarterFromDate(string docDate, int fallback)
    {
        if (docDate.Length >= 7 && int.TryParse(docDate.Substring(5, 2), out var m) && m is >= 1 and <= 12)
            return ((m - 1) / 3) + 1;
        return fallback;
    }
}
