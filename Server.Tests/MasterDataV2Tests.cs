using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using Xunit;

namespace Server.Tests;

public sealed class MasterDataV2Tests
{
    private static byte[] BuildSampleA2Suppliers(params (string Code, string Name, string Tax)[] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Danh sách nhà cung cấp");
        ws.Cell(1, 1).Value = "Danh sách nhà cung cấp";
        ws.Cell(3, 1).Value = "STT";
        ws.Cell(3, 2).Value = "Mã nhà cung cấp";
        ws.Cell(3, 3).Value = "Tên nhà cung cấp";
        ws.Cell(3, 4).Value = "Địa chỉ";
        ws.Cell(3, 5).Value = "Số tiền nợ";
        ws.Cell(3, 6).Value = "Mã số thuế/CCCD chủ hộ";
        int r = 4;
        for (int i = 0; i < rows.Length; i++)
        {
            ws.Cell(r, 1).Value = i + 1;
            ws.Cell(r, 2).Value = rows[i].Code;
            ws.Cell(r, 3).Value = rows[i].Name;
            ws.Cell(r, 4).Value = "Hà Nội";
            ws.Cell(r, 5).Value = 0;
            ws.Cell(r, 6).Value = rows[i].Tax;
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task SnapshotAndDeltaLifecycle_AutoGeneratesCodesPromotesOnConfirmAndPreventsDuplicates()
    {
        var storePath = Path.Combine(Path.GetTempPath(), $"master-v2-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new LocalJsonMasterDataRepository(storePath);
            var service = new MasterDataService(repo);
            const string mst = "0111192875";

            // 1. Initial AMIS import (A2 Suppliers)
            var bytes = BuildSampleA2Suppliers(("0100107564", "PETROLIMEX HÀ NỘI", "0100107564"));
            var imp1 = await service.ImportExcelAsync(Guid.Empty, mst, "A2_Danh_sach_nha_cung_cap.xlsx", bytes, "AUTO");
            Assert.Equal(MasterImportKind.A2Suppliers, imp1.DetectedKind);
            Assert.Equal(1, imp1.Inserted);
            Assert.Equal(0, imp1.Updated);

            // 2. Add new company supplier (uses MST as AmisCode) and new individual customer (sequential KH00001)
            var newSupp = await repo.UpsertPartnerAsync(mst, new UpsertPartnerRequest(
                MasterPartnerKind.Supplier, null, "CÔNG TY VẬT LIỆU XÂY DỰNG ABC", "0109998887", "Hà Nội", null, null, null, null, null));
            Assert.Equal("0109998887", newSupp.AmisCode);
            Assert.Equal(MasterSyncStatus.PendingAmis, newSupp.SyncStatus);

            var newInd = await repo.UpsertPartnerAsync(mst, new UpsertPartnerRequest(
                MasterPartnerKind.Customer, null, "NGUYỄN VĂN A", "", "Hà Nội", null, null, null, null, null));
            Assert.Equal("KH00001", newInd.AmisCode);
            Assert.Equal(MasterSyncStatus.PendingAmis, newInd.SyncStatus);

            var newProj = await repo.UpsertProjectAsync(mst, new UpsertProjectRequest(
                null, "Công trình ShowRoom Cầu Giấy", "Thi công", null, null, null, 500_000_000m, null));
            Assert.Equal("CT00001", newProj.ProjectCode);
            Assert.Equal(MasterSyncStatus.PendingAmis, newProj.SyncStatus);

            // 3. Export pending Delta workbook
            var (deltaBytes, _, deltaCount) = await service.ExportPendingDeltaExcelAsync(mst, "T10.2026");
            Assert.Equal(3, deltaCount);
            Assert.True(deltaBytes.Length > 1000);

            // 4. Confirm AMIS import -> promotes PENDING_AMIS to SYNCED_AMIS so next period won't re-export them
            var confirmed = await service.ConfirmAmisDeltaAsync(Guid.Empty, mst, "ketoan@thlconsulting.vn",
                new ConfirmAmisDeltaRequest("T10.2026", null, null));
            Assert.Equal(2, confirmed.PromotedPartners);
            Assert.Equal(1, confirmed.PromotedProjects);

            var snapAfter = await service.GetSnapshotAsync(mst);
            Assert.Equal(0, snapAfter.PendingAmisCount);
            Assert.Single(snapAfter.DeltaHistory);
            Assert.All(snapAfter.Partners, p => Assert.Equal(MasterSyncStatus.SyncedAmis, p.SyncStatus));

            // 5. Re-importing AMIS A2 with a pending supplier promotes it without duplicating
            await repo.UpsertPartnerAsync(mst, new UpsertPartnerRequest(
                MasterPartnerKind.Supplier, null, "NCC TẠM", "0105554443", "", null, null, null, null, null));
            var reimportBytes = BuildSampleA2Suppliers(
                ("0100107564", "PETROLIMEX HÀ NỘI (UPDATED)", "0100107564"),
                ("0105554443", "CÔNG TY CHÍNH THỨC TRÊN AMIS", "0105554443"));
            var imp2 = await service.ImportExcelAsync(Guid.Empty, mst, "A2_Danh_sach_nha_cung_cap.xlsx", reimportBytes, "AUTO");
            Assert.Equal(0, imp2.Inserted);
            Assert.Equal(2, imp2.Updated);
            Assert.Equal(1, imp2.PromotedFromPending);
        }
        finally
        {
            if (File.Exists(storePath)) File.Delete(storePath);
        }
    }

    [Fact]
    public async Task RealTpConstructionNhomAFiles_ParseCleanlyWhenPresentOnDisk()
    {
        var dir = Path.Combine(
            @"d:\2026\1.Work\9.PHUONG",
            "docs",
            "01. Lập báo cáo kế toán hàng tháng-20261221T042931Z-1-001",
            "01. Lập báo cáo kế toán hàng tháng",
            "Nhóm A - Dữ liệu nền");
        if (!Directory.Exists(dir)) return; // Skip gracefully in CI without local docs

        var storePath = Path.Combine(Path.GetTempPath(), $"tp-master-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new LocalJsonMasterDataRepository(storePath);
            var service = new MasterDataService(repo);
            var files = Directory.GetFiles(dir, "*.xlsx");
            Assert.True(files.Length >= 8);

            foreach (var file in files)
            {
                var bytes = await File.ReadAllBytesAsync(file);
                var res = await service.ImportExcelAsync(Guid.Empty, "0111192875", Path.GetFileName(file), bytes, "AUTO");
                Assert.True(res.TotalAfterImport > 0, $"Expected rows from {Path.GetFileName(file)} ({res.DetectedKind})");
            }

            var snap = await service.GetSnapshotAsync("0111192875");
            Assert.NotEmpty(snap.Accounts);
            Assert.NotEmpty(snap.Partners);
            Assert.NotEmpty(snap.Projects);
            Assert.NotEmpty(snap.BankAccounts);
            Assert.NotEmpty(snap.FixedAssets);
            Assert.NotEmpty(snap.Rules);
            Assert.NotEmpty(snap.LedgerHints);
            Assert.Equal(0, snap.PendingAmisCount);
        }
        finally
        {
            if (File.Exists(storePath)) File.Delete(storePath);
        }
    }
}
