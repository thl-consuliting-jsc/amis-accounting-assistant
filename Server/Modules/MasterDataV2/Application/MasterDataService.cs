using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.MasterDataV2.Application;

public sealed class MasterDataService(
    IMasterDataRepository repo,
    SqlIdentityRepository? identityRepo = null,
    IGoogleDriveStorageClient? driveStorage = null,
    IDataProtectionProvider? dataProtection = null)
{
    private const int NhomAStepIndex = 9; // "Nhóm A - Dữ liệu nền" in AccountingDrive.Steps

    public Task<MasterSnapshotDto> GetSnapshotAsync(string taxCode, CancellationToken ct = default) =>
        repo.GetSnapshotAsync(taxCode, ct);

    public async Task<MasterImportResultDto> ImportExcelAsync(
        Guid orgId,
        string taxCode,
        string fileName,
        byte[] content,
        string? requestedKind,
        CancellationToken ct = default)
    {
        ParsedMasterImport parsed;
        try { parsed = AmisMasterExcelParser.Parse(content, fileName, requestedKind); }
        catch (Exception ex) when (ex is FileFormatException or InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidOperationException($"Tệp \"{fileName}\" bị hỏng hoặc không phải Excel (.xlsx). Hãy xuất lại từ AMIS.");
        }
        if (parsed.RowCount == 0)
            throw new InvalidOperationException($"Tệp \"{fileName}\" không có dòng dữ liệu nào đọc được. Kiểm tra lại loại danh mục và nội dung tệp.");
        var stats = await repo.ApplyImportAsync(taxCode, parsed, ct);

        bool driveArchived = await TryArchiveToDriveAsync(
            orgId,
            taxCode,
            subFolder: parsed.Kind == MasterImportKind.A5Rules ? "02_Quy_tac_A5" : "01_Goc_AMIS",
            fileName: fileName,
            content: content,
            ct: ct);

        return new MasterImportResultDto(
            DetectedKind: parsed.Kind,
            FileName: fileName,
            Inserted: stats.Inserted,
            Updated: stats.Updated,
            PromotedFromPending: stats.PromotedFromPending,
            TotalAfterImport: stats.TotalAfterImport,
            DriveArchived: driveArchived,
            Warnings: parsed.Warnings);
    }

    public async Task<(byte[] Bytes, string FileName, int Count)> ExportPendingDeltaExcelAsync(
        string taxCode,
        string? period,
        DateTime? before = null,
        CancellationToken ct = default)
    {
        var cleanPeriod = string.IsNullOrWhiteSpace(period) ? $"T{DateTime.Now:MM.yyyy}" : period.Trim();
        var (partners, projects) = await repo.GetPendingDeltasAsync(taxCode, before: before, ct: ct);
        var bytes = AmisDeltaExcelWriter.BuildPendingDeltaWorkbook(taxCode.Trim(), cleanPeriod, partners, projects);
        var fileName = $"{cleanPeriod}_DanhMuc_BoSung_AMIS_{taxCode.Trim()}.xlsx";
        return (bytes, fileName, partners.Count + projects.Count);
    }

    public async Task<ConfirmAmisDeltaResultDto> ConfirmAmisDeltaAsync(
        Guid orgId,
        string taxCode,
        string actor,
        ConfirmAmisDeltaRequest req,
        CancellationToken ct = default)
    {
        var period = string.IsNullOrWhiteSpace(req.Period) ? $"T{DateTime.Now:MM.yyyy}" : req.Period.Trim();
        var (partners, projects) = await repo.GetPendingDeltasAsync(taxCode, req.PartnerCodes, req.ProjectCodes, req.Before, ct);

        string? driveFileName = null;
        bool driveArchived = false;
        if (partners.Count > 0 || projects.Count > 0)
        {
            var markedPartners = partners.Select(p => p with { SyncStatus = MasterSyncStatus.SyncedAmis }).ToList();
            var markedProjects = projects.Select(p => p with { SyncStatus = MasterSyncStatus.SyncedAmis }).ToList();
            var bytes = AmisDeltaExcelWriter.BuildPendingDeltaWorkbook(taxCode.Trim(), period, markedPartners, markedProjects);
            driveFileName = $"{period}_BoSung_DaNhapAMIS_{taxCode.Trim()}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.xlsx"; // Mỗi lần chốt một tệp, không đè lần trước
            driveArchived = await TryArchiveToDriveAsync(orgId, taxCode, "03_Bo_sung_AMIS", driveFileName, bytes, ct);
        }

        return await repo.ConfirmPendingDeltasAsync(
            taxCode,
            period,
            actor,
            req.PartnerCodes,
            req.ProjectCodes,
            driveFileName,
            driveArchived,
            req.Before,
            ct);
    }

    private async Task<bool> TryArchiveToDriveAsync(
        Guid orgId,
        string taxCode,
        string subFolder,
        string fileName,
        byte[] content,
        CancellationToken ct)
    {
        if (orgId == Guid.Empty || identityRepo == null || driveStorage == null || dataProtection == null)
            return false;
        try
        {
            var resolved = await identityRepo.ResolveDrive(orgId, taxCode.Trim(), null, ct);
            if (resolved == null) return false;
            var refresh = dataProtection.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(resolved.Value.Key.Cipher);
            var token = await driveStorage.RefreshAccessTokenAsync(refresh, ct);
            var nhomAFolder = await driveStorage.EnsureStepBaseFolderAsync(token, resolved.Value.Key.Root, taxCode.Trim(), NhomAStepIndex, ct);
            var targetFolder = await driveStorage.EnsureChildFolderAsync(token, nhomAFolder, subFolder, ct);
            using var ms = new MemoryStream(content, writable: false);
            await driveStorage.UpsertManagedFileAsync(
                token,
                targetFolder,
                category: "NhomA_DuLieuNen",
                appPropertyKey: "thlMasterFile",
                appPropertyValue: fileName,
                fileName: fileName,
                contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                data: ms,
                ct: ct);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
