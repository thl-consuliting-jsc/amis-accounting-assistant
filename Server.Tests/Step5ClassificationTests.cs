using System.IO.Compression;
using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace Server.Tests;

public sealed class Step5ClassificationTests
{
    [Fact]
    public async Task Step5_Gate2_Gate3_And_Step6Exports_WorkEndToEndForConstruction()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"step5-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            const string mst = "0111192875";
            var masterRepo = new LocalJsonMasterDataRepository(Path.Combine(tmpDir, "master.json"));
            await masterRepo.SeedDefaultRulesAsync(mst);
            await masterRepo.UpsertProjectAsync(mst, new AmisAssistant.Server.Modules.MasterDataV2.Contracts.UpsertProjectRequest("CCTB", "Con Cưng 392 Lý Bôn, Thái Bình", "Thi công", "Đã quyết toán", null, null, 0m, MasterSyncStatus.SyncedAmis));

            var step5Repo = new LocalJsonStep5Repository(Path.Combine(tmpDir, "step5.json"));
            var invRepo = new LocalJsonFdiRepository(Path.Combine(tmpDir, "etax.json"));
            var bankRepo = new LocalJsonBankStatementRepository(Path.Combine(tmpDir, "bank.json"));
            var cflowRepo = new LocalJsonCFlowRepository(Path.Combine(tmpDir, "cflow.json"));

            // Step 1: 1 active material purchase (1541), 1 replaced invoice (KKK/KHT), 1 office shared VAT invoice (DC)
            await invRepo.UpsertInvoicesAsync(mst,
            [
                new FdiInvoiceEntity
                {
                    Id = "inv-1",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "1C26TYY",
                    Shdon = 105,
                    Tthai = 1,
                    Tdlap = new DateTime(2026, 11, 15),
                    Nbmst = "0108887776",
                    Nbten = "CÔNG TY VẬT TƯ THI CÔNG MỚI",
                    Tgtcthue = 10_000_000,
                    Tgtthue = 800_000,
                    Tgtttbso = 10_800_000,
                    GhiChu = "Vật tư thi công công trình CCTB"
                },
                new FdiInvoiceEntity
                {
                    Id = "inv-replaced",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "1C26TYY",
                    Shdon = 99,
                    Tthai = 4, // Bị thay thế -> phải giữ dòng, KKK & KHT
                    Tdlap = new DateTime(2026, 11, 10),
                    Nbmst = "0108887776",
                    Nbten = "CÔNG TY VẬT TƯ THI CÔNG MỚI",
                    Tgtcthue = 5_000_000,
                    Tgtthue = 400_000,
                    Tgtttbso = 5_400_000
                },
                new FdiInvoiceEntity
                {
                    Id = "inv-dc",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "1C26TXX",
                    Shdon = 12,
                    Tthai = 1,
                    Tdlap = new DateTime(2026, 11, 18),
                    Nbmst = "0100109106",
                    Nbten = "VIETTEL",
                    Tgtcthue = 1_000_000,
                    Tgtthue = 100_000,
                    Tgtttbso = 1_100_000,
                    GhiChu = "Cước internet văn phòng"
                }
            ]);

            var acc = new BankAccountRowDto("acc-1", mst, "MB", "MB Bank", "5862568888", "TP", "VND", "11211", true, "{}", "EXCEL", DateTime.UtcNow, DateTime.UtcNow);
            var stmt = new BankStatementRowDto("stmt-1", mst, "acc-1", "MB", "5862568888", new DateTime(2026, 11, 1), new DateTime(2026, 11, 30),
                100_000_000m, 99_945_000m, 55_000m, 0m, 1, "mb.xlsx", null, "{}", "DRIVE", DateTime.UtcNow, DateTime.UtcNow);
            await bankRepo.UpsertStatementPackageAsync(acc, stmt,
            [
                new BankTransactionRowDto("tx-1", "stmt-1", mst, "5862568888", new DateTime(2026, 11, 20), null, "FT2611",
                    55_000m, 0m, 99_945_000m, "VND", "Thu phi quan ly tai khoan thang 11", "MB Bank", "", "MB", "",
                    "UNMATCHED", "", "", "", "EXCEL", DateTime.UtcNow, DateTime.UtcNow)
            ]);

            var service = new Step5ClassificationService(step5Repo, masterRepo, invRepo, bankRepo, cflowRepo);
            var snap = await service.RunClassificationAsync(mst, 11, 2026);

            // 3 invoices (including replaced!) + 1 bank tx = 4 entries
            Assert.Equal(4, snap.Summary.TotalEntries);

            var replaced = snap.Entries.Single(e => e.SourceId == "inv-replaced");
            Assert.Equal("KKK", replaced.DeclarationQuarter);
            Assert.Equal("KHT", replaced.DebitAccount);
            Assert.True(replaced.ExcludeFromAmis);

            var matEntry = snap.Entries.Single(e => e.SourceId == "inv-1");
            Assert.Equal("1541", matEntry.DebitAccount);
            Assert.Equal("CCTB", matEntry.ProjectCode);

            var dcEntry = snap.Entries.Single(e => e.SourceId == "inv-dc");
            Assert.True(dcEntry.IsSharedVat);
            Assert.Equal("6422", dcEntry.DebitAccount);

            // Gate 2 has 13 construction checks
            Assert.NotNull(snap.Gate2);
            Assert.Equal(14, snap.Gate2!.Checks.Count);
            Assert.True(snap.Gate2.CanSubmit);

            // Direct 632/331 edit MUST trigger BLOCKER and lock Gate 3 submission
            await service.UpdateEntryAsync(mst, 11, 2026, matEntry.EntryId, new UpdateStep5EntryRequest(
                DebitAccount: "632", CreditAccount: "331", VatAccount: "1331",
                PartnerCode: matEntry.PartnerCode, PartnerName: matEntry.PartnerName,
                ProjectCode: "CCTB", AmisVoucherType: "Mua dịch vụ", Description: null));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitForApprovalAsync(mst, 11, 2026, "nv@thl.vn"));

            // Fix back to 1541 -> Gate 2 clears blocker -> Submit -> Approve (Gate 3)
            await service.UpdateEntryAsync(mst, 11, 2026, matEntry.EntryId, new UpdateStep5EntryRequest(
                DebitAccount: "1541", CreditAccount: "331", VatAccount: "1331",
                PartnerCode: matEntry.PartnerCode, PartnerName: matEntry.PartnerName,
                ProjectCode: "CCTB", AmisVoucherType: "Mua dịch vụ", Description: null));

            var submitted = await service.SubmitForApprovalAsync(mst, 11, 2026, "nv@thl.vn");
            Assert.Equal(PeriodApprovalStatus.Submitted, submitted.Approval!.Status);

            var approved = await service.ApprovePeriodAsync(mst, 11, 2026, "ktt@thl.vn", "Đạt chuẩn xây dựng");
            Assert.Equal(PeriodApprovalStatus.Approved, approved.Approval!.Status);

            // Step 6: 4-tab VAT workbook + AMIS ZIP package
            var exporter = new Step6ExportService(step5Repo, masterRepo);
            var (vatBytes, _) = await exporter.BuildVatWorkbookAsync(mst, 11, 2026);
            using (var ms = new MemoryStream(vatBytes))
            using (var wb = new XLWorkbook(ms))
            {
                Assert.Equal(4, wb.Worksheets.Count);
                Assert.Contains(wb.Worksheets, w => w.Name == "Đầu vào");
                Assert.Contains(wb.Worksheets, w => w.Name == "Đầu ra");
                Assert.Contains(wb.Worksheets, w => w.Name == "PB VAT");
                Assert.Contains(wb.Worksheets, w => w.Name == "THUẾ GTGT");
            }

            var (zipBytes, _, names) = await exporter.BuildAmisPackageZipAsync(mst, 11, 2026);
            Assert.True(zipBytes.Length > 2000);
            Assert.Contains(names, n => n.StartsWith("0. Ghi_chu_doi_chieu"));
            Assert.Contains(names, n => n.StartsWith("4. Mua_dich_vu"));
            Assert.Contains(names, n => n.StartsWith("6. Chung_tu_NVK"));
            Assert.Contains(names, n => n.StartsWith("THL-Bang_ke_thue"));
            Assert.Contains(names, n => n.StartsWith("7. Danh_muc_doi_tuong_can_them"));
            using var zms = new MemoryStream(zipBytes);
            using var zip = new ZipArchive(zms, ZipArchiveMode.Read);
            Assert.Equal(names.Count, zip.Entries.Count);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task AnnualVatWorkbook_MatchesReferenceSchema_SanitizesRules_ParsesUsd_CrossQuarter_Fct_And_01Gtgt()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"step5-annual-vat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            const string mst = "0317999888";
            var masterRepo = new LocalJsonMasterDataRepository(Path.Combine(tmpDir, "master.json"));
            // Cố tình nạp 1 quy tắc bẩn giống file Excel cũ ("153 → 242 / 242" và từ khóa chung "MUA, CONG, HANG")
            await masterRepo.UpsertRuleAsync(mst, new UpsertRuleRequest(
                RuleCode: "DIRTY_CCDC",
                GroupName: "Mua hàng",
                TransactionName: "Mua công cụ dụng cụ",
                DetectionHint: "HĐ mua hàng công ty",
                AmisVoucherType: "Mua hàng",
                DebitAccount: "153 → 242 / 242",
                CreditAccount: "331 → 153",
                PartnerType: "Nhà cung cấp",
                Keywords: "MUA, CONG, HANG, BAN GHE NOI THAT",
                Notes: null,
                IsActive: true));

            var step5Repo = new LocalJsonStep5Repository(Path.Combine(tmpDir, "step5.json"));
            var fdiRepo = new LocalJsonFdiRepository(Path.Combine(tmpDir, "etax.json"));
            var bankRepo = new LocalJsonBankStatementRepository(Path.Combine(tmpDir, "bank.json"));
            var cflowRepo = new LocalJsonCFlowRepository(Path.Combine(tmpDir, "cflow.json"));

            await fdiRepo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                TaxCode = mst,
                CompanyName = $"MST {mst}" // Giả lập tên placeholder trong DB -> phải fallback sang Nbten/Nmten!
            });

            // Nạp lịch sử Sổ NKC có bút toán trả tiền ngân hàng Nợ 331 / Có 1121 của Google Việt Nam -> KHÔNG được đè vào HĐ mua!
            var nkcParsed = new AmisAssistant.Server.Modules.MasterDataV2.Application.ParsedMasterImport
            {
                Kind = MasterImportKind.A5LedgerHistory
            };
            nkcParsed.LedgerHints.Add(new MasterLedgerHintDto(
                PatternKey: "THANH TOAN TIEN CHO CONG TY TNHH GOOGLE VIET NAM|331|1121",
                SampleDescription: "Thanh toán tiền cho CÔNG TY TNHH GOOGLE VIỆT NAM",
                DebitAccount: "331",
                CreditAccount: "1121",
                Occurrences: 10,
                TotalAmount: 100_000_000m,
                LastSeenDate: "2026-01-15"));
            await masterRepo.ApplyImportAsync(mst, nkcParsed);

            await fdiRepo.UpsertInvoicesAsync(mst,
            [
                // Q1: Google Ads -> phải ra 64217 (KHÔNG bị dính "153 → 242 / 242"!)
                new FdiInvoiceEntity
                {
                    Id = "p-q1-ads",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "C26TGG",
                    Shdon = 491426,
                    Tthai = 1,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 2, 12),
                    Nbmst = "0317860332",
                    Nbten = "CÔNG TY TNHH GOOGLE VIỆT NAM",
                    Tgtcthue = 11_944_444,
                    Tgtthue = 955_556,
                    Tgtttbso = 12_900_000,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Dịch vụ quảng cáo Google Ads", Ltsuat = "8%" }]
                },
                // Q3: HĐ gốc Google Ads tháng 9
                new FdiInvoiceEntity
                {
                    Id = "p-q3-orig",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "C26TGG",
                    Shdon = 2894281,
                    Tthai = 5,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 9, 8),
                    Nbmst = "0317860332",
                    Nbten = "CÔNG TY TNHH GOOGLE VIỆT NAM",
                    Tgtcthue = 37_238_325,
                    Tgtthue = 2_979_066,
                    Tgtttbso = 40_217_391,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Dịch vụ quảng cáo Google Ads", Ltsuat = "8%" }]
                },
                // Q4 (02/10/2026): HĐ điều chỉnh giảm cho HĐ 2894281 tháng 9 -> Quý đúng = 4, Quý KK = 3!
                new FdiInvoiceEntity
                {
                    Id = "p-q4-adj-q3",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "C26TGG",
                    Shdon = 3158928,
                    Tthai = 3,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 10, 2),
                    Nbmst = "0317860332",
                    Nbten = "CÔNG TY TNHH GOOGLE VIỆT NAM",
                    Khhdgoc = "C26TGG",
                    Shdgoc = 2894281,
                    Tgtcthue = -1075,
                    Tgtthue = -86,
                    Tgtttbso = -1161,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Dịch vụ quảng cáo Google Ads", Ltsuat = "8%" }]
                },
                // Q2: Hóa đơn HKD / KCT chỉ có tổng tiền thanh toán (Tgtcthue = 0, Tgtthue = 0, Tgtttbso = 1,785,000)
                new FdiInvoiceEntity
                {
                    Id = "p-q2-hkd",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "C26MTN",
                    Shdon = 388,
                    Tthai = 1,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 5, 10),
                    Nbmst = "034188001234",
                    Nbten = "HỘ KINH DOANH HOÀNG THỊ THANH NGA",
                    Tgtcthue = 0,
                    Tgtthue = 0,
                    Tgtttbso = 1_785_000,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Tấm ốp nhôm nhựa 3mm", Ltsuat = "10%" }]
                },
                // Q1 Đầu ra: Doanh thu Apple USD ghi trong nội dung
                new FdiInvoiceEntity
                {
                    Id = "s-q1-usd",
                    CompanyTaxCode = mst,
                    InvoiceType = "SOLD",
                    Khhdon = "C26TCR",
                    Shdon = 35,
                    Tthai = 1,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 3, 31),
                    Nbten = "CÔNG TY CỔ PHẦN COROCHTI TEST",
                    Nbdchi = "Quận 8, TP.HCM",
                    Nmten = "Apple Inc.",
                    Tgtcthue = 55_611_877,
                    Tgtthue = 4_448_950,
                    Tgtttbso = 60_060_827,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Doanh thu trên nền tảng App Store Connect tháng 02/2026; Tổng 2313,15 USD, tỷ giá 1 USD = 25.965 VNĐ", Ltsuat = "8%" }]
                },
                // Q1 Đầu ra KCT: Lãi cho vay -> 5153
                new FdiInvoiceEntity
                {
                    Id = "s-q1-kct",
                    CompanyTaxCode = mst,
                    InvoiceType = "SOLD",
                    Khhdon = "C26TCR",
                    Shdon = 34,
                    Tthai = 1,
                    Ttxly = 5,
                    Tdlap = new DateTime(2026, 3, 31),
                    Nmmst = "0111154196",
                    Nmten = "CÔNG TY CỔ PHẦN ZFUND",
                    Tgtcthue = 4_287_671,
                    Tgtthue = 0,
                    Tgtttbso = 4_287_671,
                    Lines = [new HdHhdVuEntity { Stt = 1, Ten = "Lãi vay tháng 03/2026 theo hợp đồng nguyên tắc số 1401/2026-VV/HĐNT", Ltsuat = "KCT" }]
                }
            ]);

            // Sao kê tháng 7 có giao dịch thẻ quốc tế MOTO tai CURSOR (Thuế nhà thầu)
            var acc = new BankAccountRowDto("acc-fct", mst, "VTB", "VietinBank", "113002999", "HCM", "VND", "1121", true, "{}", "EXCEL", DateTime.UtcNow, DateTime.UtcNow);
            var stmt = new BankStatementRowDto("stmt-jul", mst, "acc-fct", "VTB", "113002999", new DateTime(2026, 7, 1), new DateTime(2026, 7, 31),
                50_000_000m, 44_544_624m, 5_455_376m, 0m, 1, "vtb.xlsx", null, "{}", "DRIVE", DateTime.UtcNow, DateTime.UtcNow);
            await bankRepo.UpsertStatementPackageAsync(acc, stmt,
            [
                new BankTransactionRowDto("tx-cursor", "stmt-jul", mst, "113002999", new DateTime(2026, 7, 23), null, "MOTO0723",
                    5_455_376m, 0m, 44_544_624m, "VND", "MOTO tai CURSOR", "CURSOR", "", "", "",
                    "UNMATCHED", "", "", "", "EXCEL", DateTime.UtcNow, DateTime.UtcNow)
            ]);

            // Tờ khai 01/GTGT Q1 chính thức (CT) lưu XML trực tiếp trong attachment
            const string q1Xml = """
                <?xml version="1.0" encoding="UTF-8"?>
                <HSoThueDTu>
                  <HSoKhaiThue>
                    <TTinChung>
                      <TTinTKhaiThue>
                        <TKhaiThue>
                          <maTKhai>842</maTKhai>
                          <tenTKhai>TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (Mẫu số 01/GTGT)</tenTKhai>
                          <kieuKy>Q</kieuKy>
                          <kyKKhai>01/2026</kyKKhai>
                          <loaiTKhai>C</loaiTKhai>
                          <soLan>0</soLan>
                          <ngayLapTKhai>2026-04-20</ngayLapTKhai>
                        </TKhaiThue>
                        <NNT><mst>0317999888</mst><tenNNT>COROCHTI</tenNNT></NNT>
                      </TTinTKhaiThue>
                    </TTinChung>
                    <CTieuTKhaiChinh>
                      <ct22>0</ct22>
                      <GiaTriVaThueGTGTHHDVMuaVao><ct23>313947760</ct23><ct24>27837773</ct24></GiaTriVaThueGTGTHHDVMuaVao>
                      <ct25>27589449</ct25>
                      <ct26>10424658</ct26>
                      <HHDVBRaChiuTSuat10><ct32>1158206628</ct32><ct33>92701656</ct33></HHDVBRaChiuTSuat10>
                      <TongDThuVaThueGTGTHHDVBRa><ct34>1168631286</ct34><ct35>92701656</ct35></TongDThuVaThueGTGTHHDVBRa>
                    </CTieuTKhaiChinh>
                  </HSoKhaiThue>
                </HSoThueDTu>
                """;
            await fdiRepo.UpsertToKhaiAsync(mst,
            [
                new ToKhaiMainEntity
                {
                    Id = "tk-q1-ct",
                    ToKhaiId = "tk-q1-ct",
                    UserName = mst,
                    ToKhai = "01/GTGT - Tờ khai thuế giá trị gia tăng",
                    KyTinhThue = "Q1/2026",
                    LoaiToKhai = "Chính thức",
                    LanBoSung = "0",
                    NgayNop = new DateTime(2026, 4, 20),
                    TrangThai = "Cơ quan thuế chấp nhận hồ sơ khai thuế điện tử của NNT",
                    ToKhaiAttachments = [new ToKhaiAttachmentEntity { Id = "att-1", NoiDungTep = q1Xml }]
                }
            ]);

            var classifier = new Step5ClassificationService(step5Repo, masterRepo, fdiRepo, bankRepo, cflowRepo);
            // Chỉ chạy phân loại lẻ tháng 2, còn các tháng 3, 7, 9, 10 để exporter tự gom lũy kế cả năm!
            var febSnap = await classifier.RunClassificationAsync(mst, 2, 2026);
            var adsEntry = Assert.Single(febSnap.Entries);
            Assert.Equal("64217", adsEntry.DebitAccount);
            Assert.Equal("Dịch vụ quảng cáo Google Ads", adsEntry.Description);
            Assert.Equal("C26TGG", adsEntry.InvoiceSymbol);
            Assert.Equal("491426", adsEntry.InvoiceNo);
            Assert.Equal("0.08", adsEntry.VatRateText);
            Assert.Equal("Đã cấp mã hoá đơn", adsEntry.InspectionResult);

            var exporter = new Step6ExportService(
                step5Repo, masterRepo,
                invoiceRepo: fdiRepo, taxRepo: fdiRepo, bankRepo: bankRepo, classifier: classifier);

            // Đứng ở tháng 12 xuất file VAT -> vẫn phải gom đủ cả năm Q1..Q4!
            var (vatBytes, fileName) = await exporter.BuildVatWorkbookAsync(mst, 12, 2026);
            Assert.Equal($"THL-Bang_ke_thue_{mst}_2026.xlsx", fileName);

            using var ms = new MemoryStream(vatBytes);
            using var wb = new XLWorkbook(ms);

            var wsVat = wb.Worksheet("THUẾ GTGT");
            var wsPb = wb.Worksheet("PB VAT");
            var wsIn = wb.Worksheet("Đầu vào");
            var wsOut = wb.Worksheet("Đầu ra");

            // 1. Kiểm tra đủ số cột chuẩn mẫu THL: 34 / 9 / 27 / 28 cột
            Assert.Equal("Ghi chú", wsVat.Cell(8, 34).GetString());
            Assert.Equal("VAT được KT", wsPb.Cell(7, 9).GetString());
            Assert.Equal("Thanh toán (111/112)", wsIn.Cell(8, 27).GetString());
            Assert.Equal("Diễn giải", wsOut.Cell(9, 28).GetString());

            // 2. Kiểm tra tờ khai 01/GTGT Q1 CT đã tự động đổ vào dòng 10 của THUẾ GTGT
            Assert.Equal("CT", wsVat.Cell(10, 3).GetString());
            Assert.Equal(313_947_760d, wsVat.Cell(10, 5).GetDouble());
            Assert.Equal(27_589_449d, wsVat.Cell(10, 9).GetDouble());
            Assert.Equal(92_701_656d, wsVat.Cell(10, 15).GetDouble());

            // 3. Kiểm tra Đầu vào: 4 hóa đơn + 1 dòng Thuế nhà thầu (MOTO tai CURSOR) = 5 dòng (rows 9..13)
            Assert.Equal("C26TGG", wsIn.Cell(9, 7).GetString());
            Assert.Equal(491426d, wsIn.Cell(9, 8).GetDouble());
            Assert.Equal("64217", wsIn.Cell(9, 22).GetString());

            // HĐ HKD bán hàng trực tiếp (row 10): phải lấy Tiền hàng = Tổng tiền = 1,785,000 và Thuế suất = KCT
            Assert.Equal(1_785_000d, wsIn.Cell(10, 13).GetDouble());
            Assert.Equal("KCT", wsIn.Cell(10, 14).GetString());

            // Dòng điều chỉnh ngày 02/10/2026 (row 12) phải tự gán Quý KK = 3, HĐ liên quan = 2894281
            Assert.Equal(3d, wsIn.Cell(12, 2).GetDouble());
            Assert.Equal("2894281", wsIn.Cell(12, 19).GetString());

            // Dòng cuối Đầu vào (row 13) là Thuế nhà thầu từ sao kê ngân hàng
            Assert.Equal("Thuế nhà thầu", wsIn.Cell(13, 17).GetString());
            Assert.Equal("KHT", wsIn.Cell(13, 22).GetString());

            // 4. Kiểm tra Đầu ra: tách USD & tỷ giá của HĐ Apple + TK 5153 của HĐ lãi vay
            Assert.Equal(2313.15, wsOut.Cell(11, 16).GetDouble(), 2);
            Assert.Equal(25965d, wsOut.Cell(11, 17).GetDouble());
            Assert.Equal("5113", wsOut.Cell(11, 24).GetString());
            Assert.Equal("5153", wsOut.Cell(10, 24).GetString());

            // 5. Kiểm tra tên công ty fallback từ hóa đơn (không giữ placeholder "MST ...")
            Assert.Equal("CÔNG TY CỔ PHẦN COROCHTI TEST", wsVat.Cell(1, 2).GetString());

            // 6. Kiểm tra giữ nguyên format template gốc (merge, ẩn gridlines, màu tab, cột gọn, SUBTOTAL, cached formula values)
            Assert.False(wsVat.ShowGridLines);
            Assert.False(wsIn.ShowGridLines);
            Assert.False(wsOut.ShowGridLines);
            Assert.False(wsPb.ShowGridLines);
            Assert.Contains(wsVat.MergedRanges, r => r.RangeAddress.ToString() == "A7:A8");
            Assert.Contains(wsVat.MergedRanges, r => r.RangeAddress.ToString() == "B7:B8");
            Assert.Contains(wsVat.MergedRanges, r => r.RangeAddress.ToString() == "C7:C8");
            Assert.Contains(wsVat.MergedRanges, r => r.RangeAddress.ToString() == "AC7:AG7");
            Assert.Equal(146, wsVat.TabColor.Color.R);
            Assert.Equal(208, wsVat.TabColor.Color.G);
            Assert.Equal(80, wsVat.TabColor.Color.B);
            Assert.StartsWith("SUBTOTAL(9,", wsIn.Cell(7, 13).FormulaA1);
            Assert.StartsWith("SUBTOTAL(9,", wsOut.Cell(8, 12).FormulaA1);
            Assert.StartsWith("ROUND(", wsPb.Cell(8, 6).FormulaA1);
            Assert.True(wsIn.Column(12).Width < 60, $"Độ rộng cột Hàng hóa Đầu vào phải theo mẫu gọn, thực tế={wsIn.Column(12).Width}");

            // 7. Cached value phải ĐƯỢC TÍNH SẴN ngay trong file byte tải về (không cần gọi RecalculateAllFormulas sau khi mở)
            Assert.Equal(11_944_444d, wsVat.Cell(11, 5).CachedValue.GetNumber());
            Assert.Equal(955_556d, wsPb.Cell(8, 3).CachedValue.GetNumber());
            Assert.True(wsIn.Cell(7, 13).CachedValue.GetNumber() > 0d);
            Assert.True(wsOut.Cell(8, 12).CachedValue.GetNumber() > 0d);
            foreach (var ws in wb.Worksheets)
            {
                foreach (var cell in ws.CellsUsed())
                {
                    if (cell.HasFormula)
                    {
                        var valStr = cell.CachedValue.ToString();
                        Assert.DoesNotContain("#VALUE!", valStr);
                        Assert.DoesNotContain("#REF!", valStr);
                    }
                }
            }

            // 8. Xuất lọc theo tháng đã chọn (T02) -> chỉ chứa chứng từ tháng 2, không lẫn tháng 3/7/9/10
            var (febBytes, febFileName) = await exporter.BuildVatWorkbookAsync(mst, 2, 2026, selectedMonths: [2]);
            Assert.Equal($"THL-Bang_ke_thue_{mst}_T02.2026.xlsx", febFileName);
            using (var msFeb = new MemoryStream(febBytes))
            using (var wbFeb = new XLWorkbook(msFeb))
            {
                var wsInFeb = wbFeb.Worksheet("Đầu vào");
                Assert.Equal("C26TGG", wsInFeb.Cell(9, 7).GetString());
                Assert.Equal(491426d, wsInFeb.Cell(9, 8).GetDouble());
                Assert.True(wsInFeb.Cell(10, 7).IsEmpty(), "Khi chỉ chọn T02 thì không được xuất thêm dòng của tháng khác.");
            }

            // 9. Xuất lọc theo quý đã chọn (Q1: T1,T2,T3) -> tên file theo Q1
            var (_, q1FileName) = await exporter.BuildVatWorkbookAsync(mst, 1, 2026, selectedMonths: [1, 2, 3]);
            Assert.Equal($"THL-Bang_ke_thue_{mst}_Q1.2026.xlsx", q1FileName);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
