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
            Assert.Equal(13, snap.Gate2!.Checks.Count);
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
            Assert.Contains(names, n => n.StartsWith("3. Mua_dich_vu"));
            Assert.Contains(names, n => n.StartsWith("5. Chung_tu_NVK"));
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
}
