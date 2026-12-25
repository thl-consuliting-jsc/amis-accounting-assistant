using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace Server.Tests;

public sealed class Step5ClassificationTests
{
    [Fact]
    public async Task Step5_ClassifiesInvoicesAndBank_DetectsMissingInvoice_AndLearnsRuleOnManualEdit()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"step5-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            const string mst = "0111192875";
            var masterRepo = new LocalJsonMasterDataRepository(Path.Combine(tmpDir, "master.json"));
            await masterRepo.SeedDefaultRulesAsync(mst);

            var step5Repo = new LocalJsonStep5Repository(Path.Combine(tmpDir, "step5.json"));
            var invRepo = new LocalJsonFdiRepository(Path.Combine(tmpDir, "etax.json"));
            var bankRepo = new LocalJsonBankStatementRepository(Path.Combine(tmpDir, "bank.json"));
            var cflowRepo = new LocalJsonCFlowRepository(Path.Combine(tmpDir, "cflow.json"));

            // Step 1: 1 purchase invoice in Oct 2026 (new supplier not yet in A2)
            await invRepo.UpsertInvoicesAsync(mst,
            [
                new FdiInvoiceEntity
                {
                    Id = "inv-1",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khhdon = "1C26TYY",
                    Shdon = 105,
                    Tdlap = new DateTime(2026, 10, 15),
                    Nbmst = "0108887776",
                    Nbten = "CÔNG TY VẬT TƯ THI CÔNG MỚI",
                    Tgtcthue = 10_000_000,
                    Tgtthue = 800_000,
                    Tgtttbso = 10_800_000,
                    GhiChu = "Vật tư thi công công trình CT01"
                }
            ]);

            // Step 2: 1 bank fee transaction in Oct 2026
            var acc = new BankAccountRowDto("acc-1", mst, "MB", "MB Bank", "5862568888", "TP", "VND", "11211", true, "{}", "EXCEL", DateTime.UtcNow, DateTime.UtcNow);
            var stmt = new BankStatementRowDto("stmt-1", mst, "acc-1", "MB", "5862568888", new DateTime(2026, 10, 1), new DateTime(2026, 10, 31),
                100_000_000m, 99_945_000m, 55_000m, 0m, 1, "mb.xlsx", null, "{}", "DRIVE", DateTime.UtcNow, DateTime.UtcNow);
            await bankRepo.UpsertStatementPackageAsync(acc, stmt,
            [
                new BankTransactionRowDto("tx-1", "stmt-1", mst, "5862568888", new DateTime(2026, 10, 20), null, "FT2610",
                    55_000m, 0m, 99_945_000m, "VND", "Thu phi quan ly tai khoan thang 10", "MB Bank", "", "MB", "",
                    "UNMATCHED", "", "", "", "EXCEL", DateTime.UtcNow, DateTime.UtcNow)
            ]);

            // Step 4 CFlow: 1 approved contract + milestone in Oct 2026 without matching sold invoice
            await cflowRepo.UpsertProjectAsync(new ProjectRowDto("CT01", mst, "Showroom TP", "0106603350", "SUPERLIGHT", "HN", 2026, "dang thi cong", 0m, "", DateTime.UtcNow, DateTime.UtcNow));
            await cflowRepo.UpsertContractAsync(new ContractRowDto("c-1", mst, "CT01", "SALE", "HDKT", "HD-01/2026", "Thi cong",
                new DateTime(2026, 10, 1), "0106603350", "SUPERLIGHT", "", "", "HN", 50_000_000m, 8m, 4_000_000m, 54_000_000m,
                "VND", "", 12, "APPROVED", null, "hd.pdf", "sha", "LOCAL_RULE", "HIGH", "{}", "[]", "ktt", DateTime.UtcNow, DateTime.UtcNow, DateTime.UtcNow));
            await cflowRepo.UpsertMilestoneAsync(new ContractMilestoneRowDto("m-1", "c-1", mst, "BBNT", "Nghiệm thu đợt 1",
                new DateTime(2026, 10, 25), null, 50_000_000m, 4_000_000m, 54_000_000m, null, null, null, "bbnt.pdf", "APPROVED", DateTime.UtcNow, DateTime.UtcNow));

            var service = new Step5ClassificationService(step5Repo, masterRepo, invRepo, bankRepo, cflowRepo);
            var snap = await service.RunClassificationAsync(mst, 10, 2026);

            Assert.Equal(2, snap.Summary.TotalEntries);
            Assert.Single(snap.MissingInvoices);
            Assert.Equal("HD-01/2026", snap.MissingInvoices[0].ContractNo);

            var invEntry = snap.Entries.Single(e => e.SourceType == Step5SourceType.InvoicePurchase);
            Assert.Equal("0108887776", invEntry.PartnerCode);
            Assert.True(invEntry.PartnerPendingAmis);
            Assert.Equal("CT01", invEntry.ProjectCode);
            Assert.Equal("154", invEntry.DebitAccount);

            var bankEntry = snap.Entries.Single(e => e.SourceType == Step5SourceType.BankOut);
            Assert.Equal("6422", bankEntry.DebitAccount);
            Assert.Equal("1121", bankEntry.CreditAccount);

            // Manual edit + SaveAsRule -> creates a new A5 rule and marks entry MANUALLY_EDITED
            var edited = await service.UpdateEntryAsync(mst, 10, 2026, invEntry.EntryId, new UpdateStep5EntryRequest(
                DebitAccount: "1541",
                CreditAccount: "331",
                VatAccount: "1331",
                PartnerCode: invEntry.PartnerCode,
                PartnerName: invEntry.PartnerName,
                ProjectCode: "CT01",
                AmisVoucherType: "Mua dịch vụ",
                Description: null,
                SaveAsRule: true,
                RuleGroupName: "Mua hàng",
                RuleKeywords: "VAT TU THI CONG MOI"));
            Assert.NotNull(edited);
            Assert.Equal(Step5EntryStatus.ManuallyEdited, edited!.Status);
            Assert.Equal("1541", edited.DebitAccount);

            var masterAfter = await masterRepo.GetSnapshotAsync(mst);
            Assert.Contains(masterAfter.Rules, r => r.DebitAccount == "1541" && r.Keywords.Contains("VAT TU THI CONG MOI"));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
