using Microsoft.Data.SqlClient;
using AmisAssistant.Server.Modules.Identity.Contracts;
namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public record VaultKey(Guid Id,string Root,string Cipher);
public record StoredDocument(Guid Id,string Name,long Bytes,DateTime Created,string Category="01_DuLieuRaw",string? UploadedBy=null,bool CanArchive=false);
public record ActiveVaultRefreshTarget(Guid OrgId,Guid VaultId,string RootFolderId,string Cipher,DateTime UpdatedAtUtc,
    string? OrganizationName = null, string? SingleTaxCode = null, string? CompanyName = null);
public record ManagedSnapshotManifestRow(Guid ManifestId,string DriveFileId,string FileName,long SizeBytes,string? Sha256,DateTime UploadedAtUtc,string? UploadedBy);
public sealed partial class SqlIdentityRepository
{
    private async Task ChangeDrive(Guid org,string actor,string mst,string action,string sql,
        CancellationToken ct,params (string,object)[] args)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText=sql;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@actor",actor);
        cmd.Parameters.AddWithValue("@mst",mst);
        foreach(var (key,value) in args) cmd.Parameters.AddWithValue(key,value);
        if(await cmd.ExecuteNonQueryAsync(ct)<1) throw new InvalidOperationException("Không thể cập nhật kho.");
        string? logMst = string.IsNullOrWhiteSpace(mst) ? null : mst;
        await InsertPermissionLogAsync(db,org,logMst,actor,action,logMst ?? "ORG_VAULT",action,ct,tx);
        await tx.CommitAsync(ct);
    }

    public async Task<string?> GetCompanyNameAsync(Guid org, string mst, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT TOP 1 CompanyName FROM core.Companies WHERE OrgId = @org AND TaxCode = @mst AND IsActive = 1;";
        cmd.Parameters.AddWithValue("@org", org);
        cmd.Parameters.AddWithValue("@mst", mst);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    }

    public async Task<string?> GetOrganizationNameAsync(Guid org, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT TOP 1 OrgName FROM core.Organizations WHERE OrgId = @org AND IsActive = 1;";
        cmd.Parameters.AddWithValue("@org", org);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    }

    public Task LinkDrive(Guid org,string actor,string mst,AuthUserSessionDto account,string cipher,
        string root,QuotaEvaluationResult quota,CancellationToken ct) =>
        ChangeDrive(org,actor,mst ?? "","LINK_DRIVE","""
            DECLARE @account uniqueidentifier,@vault uniqueidentifier;
            SELECT TOP 1 @account=DriveAccountId FROM storage.DriveAccounts WITH(UPDLOCK)
              WHERE OrgId=@org AND (GoogleSub=@sub OR LOWER(OwnerEmail)=LOWER(@email));
            IF @account IS NULL BEGIN
              SET @account=NEWID();
              INSERT storage.DriveAccounts(DriveAccountId,OrgId,GoogleSub,OwnerEmail,DisplayName)
                VALUES(@account,@org,@sub,@email,@displayName);
            END;
            UPDATE storage.DriveAccounts SET GoogleSub=@sub,EncryptedRefreshToken=@cipher,OwnerEmail=@email,
              DisplayName=COALESCE(@displayName,DisplayName),
              StorageQuotaLimitBytes=@lim,StorageQuotaUsageBytes=@used,FreeBytes=@free,
              QuotaStatus=@status,IsActive=1,UpdatedAtUtc=SYSUTCDATETIME() WHERE DriveAccountId=@account;
            SELECT @vault=VaultId FROM storage.DriveVaults WITH(UPDLOCK)
              WHERE OrgId=@org AND DriveAccountId=@account AND DriveRootFolderId=@root;
            IF @vault IS NULL BEGIN
              SET @vault=NEWID();
              INSERT storage.DriveVaults(VaultId,OrgId,DriveAccountId,VaultName,DriveRootFolderId)
                VALUES(@vault,@org,@account,@email,@root);
            END;
            INSERT storage.VaultManagers(VaultId,MemberId,AssignedBySub)
            SELECT @vault,m.MemberId,@actor FROM core.OrganizationMembers m
            WHERE m.OrgId=@org AND m.GoogleSub=@sub AND m.PrimaryRoleCode='DRIVE_MANAGER'
              AND m.Status='ACTIVE' AND NOT EXISTS(SELECT 1 FROM storage.VaultManagers
                 WHERE VaultId=@vault AND MemberId=m.MemberId);
            IF LEN(@mst)>0 BEGIN
              UPDATE storage.CompanyVaults SET VaultId=@vault,DriveRootFolderId=@root,Status='ACTIVE',
                UpdatedAtUtc=SYSUTCDATETIME() WHERE OrgId=@org AND CompanyTaxCode=@mst;
              IF @@ROWCOUNT=0 INSERT storage.CompanyVaults(OrgId,CompanyTaxCode,VaultId,DriveRootFolderId)
                VALUES(@org,@mst,@vault,@root);
            END;
            INSERT audit.StorageLogs(OrgId,CompanyTaxCode,VaultId,ActorSub,Action,Detail)
              VALUES(@org,NULLIF(@mst,''),@vault,@actor,'LINK_DRIVE',CONCAT(N'Liên kết kho Drive ',@email));
            """,
            ct,
            ("@sub",account.GoogleSub),
            ("@email",account.Email),
            ("@displayName",(object?)account.DisplayName??DBNull.Value),
            ("@cipher",cipher),
            ("@root",root),
            ("@lim",(object?)quota.LimitBytes??DBNull.Value),
            ("@used",quota.UsageBytes),
            ("@free",(object?)quota.FreeBytes??DBNull.Value),
            ("@status",quota.QuotaStatus));

    public Task AssignCompanyToVaultAsync(Guid org,string actor,string mst,Guid vaultId,CancellationToken ct) =>
        ChangeDrive(org,actor,mst,"ASSIGN_COMPANY_VAULT","""
            DECLARE @root nvarchar(256);
            SELECT @root=v.DriveRootFolderId
            FROM storage.DriveVaults v WITH(UPDLOCK)
            JOIN storage.DriveAccounts a ON a.DriveAccountId=v.DriveAccountId AND a.OrgId=v.OrgId
            JOIN core.Companies c ON c.OrgId=v.OrgId AND c.TaxCode=@mst AND c.IsActive=1
            WHERE v.OrgId=@org AND v.VaultId=@vault AND v.IsActive=1 AND a.IsActive=1
              AND a.EncryptedRefreshToken IS NOT NULL;
            IF @root IS NULL THROW 50002,'Invalid vault or company',1;
            UPDATE storage.CompanyVaults SET VaultId=@vault,DriveRootFolderId=@root,Status='ACTIVE',
              UpdatedAtUtc=SYSUTCDATETIME() WHERE OrgId=@org AND CompanyTaxCode=@mst;
            IF @@ROWCOUNT=0 INSERT storage.CompanyVaults(OrgId,CompanyTaxCode,VaultId,DriveRootFolderId)
              VALUES(@org,@mst,@vault,@root);
            INSERT audit.StorageLogs(OrgId,CompanyTaxCode,VaultId,ActorSub,Action,Detail)
              VALUES(@org,@mst,@vault,@actor,'ASSIGN_COMPANY_VAULT',CONCAT(N'Gán MST ',@mst,N' vào kho Drive'));
            """,ct,("@vault",vaultId));

    public async Task<CompanyDriveStatusDto> GetCompanyDriveStatusAsync(Guid org,string mst,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT
                c.Status,
                v.VaultId,
                v.VaultName,
                a.OwnerEmail,
                a.StorageQuotaLimitBytes,
                a.StorageQuotaUsageBytes,
                a.FreeBytes,
                a.QuotaStatus,
                a.UpdatedAtUtc,
                (SELECT COUNT(1) FROM storage.FileManifests f WHERE f.OrgId=@org AND f.CompanyTaxCode=@mst AND f.ArchiveRequestedAtUtc IS NULL) AS DocCount,
                ISNULL((SELECT SUM(f.SizeBytes) FROM storage.FileManifests f WHERE f.OrgId=@org AND f.CompanyTaxCode=@mst AND f.ArchiveRequestedAtUtc IS NULL),0) AS TotalBytes
            FROM storage.CompanyVaults c
            JOIN storage.DriveVaults v ON v.OrgId=c.OrgId AND v.VaultId=c.VaultId AND v.IsActive=1
            JOIN storage.DriveAccounts a ON a.OrgId=v.OrgId AND a.DriveAccountId=v.DriveAccountId AND a.IsActive=1
            WHERE c.OrgId=@org AND c.CompanyTaxCode=@mst AND c.Status='ACTIVE';
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        await using var r=await cmd.ExecuteReaderAsync(ct);
        if(await r.ReadAsync(ct))
        {
            return new CompanyDriveStatusDto(
                mst,
                true,
                r.GetGuid(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4)?null:r.GetInt64(4),
                r.GetInt64(5),
                r.IsDBNull(6)?null:r.GetInt64(6),
                r.GetString(7),
                r.GetInt32(9),
                r.GetInt64(10),
                DateTime.SpecifyKind(r.GetDateTime(8), DateTimeKind.Utc));
        }
        await r.CloseAsync();
        await using var cntCmd=db.CreateCommand();
        cntCmd.CommandText="SELECT COUNT(1),ISNULL(SUM(SizeBytes),0) FROM storage.FileManifests WHERE OrgId=@org AND CompanyTaxCode=@mst AND ArchiveRequestedAtUtc IS NULL;";
        cntCmd.Parameters.AddWithValue("@org",org);
        cntCmd.Parameters.AddWithValue("@mst",mst);
        await using var r2=await cntCmd.ExecuteReaderAsync(ct);
        int docCnt=0; long docBytes=0;
        if(await r2.ReadAsync(ct)){ docCnt=r2.GetInt32(0); docBytes=r2.GetInt64(1); }
        return new CompanyDriveStatusDto(mst,false,null,null,null,null,0,null,null,docCnt,docBytes,null);
    }

    public async Task SaveQuota(Guid org,Guid vault,QuotaEvaluationResult value,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            UPDATE a SET StorageQuotaLimitBytes=@lim, StorageQuotaUsageBytes=@used,
              FreeBytes=@free, QuotaStatus=@status, UpdatedAtUtc=SYSUTCDATETIME()
            FROM storage.DriveAccounts a JOIN storage.DriveVaults v ON v.DriveAccountId=a.DriveAccountId
            WHERE a.OrgId=@org AND v.OrgId=@org AND v.VaultId=@vault
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@vault",vault);
        cmd.Parameters.AddWithValue("@lim",(object?)value.LimitBytes??DBNull.Value);
        cmd.Parameters.AddWithValue("@used",value.UsageBytes);
        cmd.Parameters.AddWithValue("@free",(object?)value.FreeBytes??DBNull.Value);
        cmd.Parameters.AddWithValue("@status",value.QuotaStatus);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public Task UnlinkDrive(Guid org,string actor,string mst,CancellationToken ct) =>
        ChangeDrive(org,actor,mst,"UNLINK_DRIVE","""
            UPDATE storage.CompanyVaults SET Status='DISABLED', UpdatedAtUtc=SYSUTCDATETIME()
            WHERE OrgId=@org AND CompanyTaxCode=@mst AND Status='ACTIVE'
            """,ct);

    public async Task<(VaultKey Key,string FileId)?> ResolveDrive(Guid org,string mst,Guid? document,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT v.VaultId,v.DriveRootFolderId,a.EncryptedRefreshToken,ISNULL(f.DriveFileId,'')
            FROM storage.CompanyVaults c LEFT JOIN storage.FileManifests f ON f.OrgId=c.OrgId
              AND f.CompanyTaxCode=c.CompanyTaxCode AND f.ManifestId=@doc AND f.ArchiveRequestedAtUtc IS NULL
            JOIN storage.DriveVaults v ON v.OrgId=c.OrgId AND v.VaultId=COALESCE(f.VaultId,c.VaultId)
            JOIN storage.DriveAccounts a ON a.OrgId=v.OrgId AND a.DriveAccountId=v.DriveAccountId
            WHERE c.OrgId=@org AND c.CompanyTaxCode=@mst AND c.Status='ACTIVE'
              AND v.IsActive=1 AND a.IsActive=1 AND a.EncryptedRefreshToken IS NOT NULL
              AND (@doc IS NULL OR f.ManifestId IS NOT NULL)
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        cmd.Parameters.Add("@doc",System.Data.SqlDbType.UniqueIdentifier).Value=(object?)document??DBNull.Value;
        await using var r=await cmd.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        return (new(r.GetGuid(0),r.GetString(1),r.GetString(2)),r.GetString(3));
    }

    public async Task<List<StoredDocument>> Documents(Guid org,string mst,CancellationToken ct,string? category=null)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT f.ManifestId,f.FileName,f.SizeBytes,f.UploadedAtUtc,f.FolderCategory,
                   COALESCE(m.Email,f.UploadedBySub)
            FROM storage.FileManifests f
            LEFT JOIN core.OrganizationMembers m ON m.OrgId=f.OrgId AND m.GoogleSub=f.UploadedBySub
            WHERE f.OrgId=@org AND f.CompanyTaxCode=@mst
              AND f.ArchiveRequestedAtUtc IS NULL AND (@cat IS NULL OR f.FolderCategory=@cat)
            ORDER BY f.UploadedAtUtc DESC
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        cmd.Parameters.AddWithValue("@cat",string.IsNullOrWhiteSpace(category)?DBNull.Value:DriveVaultCategories.Normalize(category));
        var rows=new List<StoredDocument>();
        await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))
            rows.Add(new(r.GetGuid(0),r.GetString(1),r.GetInt64(2),r.GetDateTime(3),r.GetString(4),r.IsDBNull(5)?null:r.GetString(5)));
        return rows;
    }

    public async Task<List<StoredFileRef>> StoredFilesAsync(Guid org,string mst,string category,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT ManifestId,FileName,DriveFileId,Sha256Checksum,UploadedAtUtc
            FROM storage.FileManifests
            WHERE OrgId=@org AND CompanyTaxCode=@mst AND FolderCategory=@cat AND ArchiveRequestedAtUtc IS NULL
            ORDER BY UploadedAtUtc DESC
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        cmd.Parameters.AddWithValue("@cat",DriveVaultCategories.Normalize(category));
        var rows=new List<StoredFileRef>();
        await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))
            rows.Add(new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.IsDBNull(3)?"":r.GetString(3),r.GetDateTime(4)));
        return rows;
    }

    public async Task<bool> Exists(Guid org,string mst,string hash,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT TOP 1 1 FROM storage.FileManifests WHERE OrgId=@org AND CompanyTaxCode=@mst AND Sha256Checksum=@hash AND ArchivedAtUtc IS NULL";
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        cmd.Parameters.AddWithValue("@hash",hash);
        return await cmd.ExecuteScalarAsync(ct)!=null;
    }

    public Task RecordDocument(Guid org,string actor,string mst,Guid vault,DriveVaultFileDto file,string hash,CancellationToken ct) =>
        ChangeDrive(org,actor,mst,"UPLOAD_FILE","""
            INSERT storage.FileManifests(OrgId,CompanyTaxCode,VaultId,DriveFileId,FileName,FolderCategory,SizeBytes,Sha256Checksum,UploadedBySub)
            SELECT @org,@mst,@vault,@file,@name,@category,@size,@hash,@actor
            WHERE NOT EXISTS(SELECT 1 FROM storage.FileManifests WITH(UPDLOCK) WHERE OrgId=@org AND CompanyTaxCode=@mst
              AND ((Sha256Checksum=@hash AND ArchivedAtUtc IS NULL) OR (DriveFileId=@file AND ArchiveRequestedAtUtc IS NOT NULL)))
            """,ct,("@vault",vault),("@file",file.FileId),("@name",file.Name),("@category",file.FolderCategory),("@size",file.SizeBytes),("@hash",hash));

    public async Task<List<ActiveVaultRefreshTarget>> ListActiveVaultRefreshTargetsAsync(CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT v.OrgId, v.VaultId, v.DriveRootFolderId, a.EncryptedRefreshToken, a.UpdatedAtUtc,
                CASE WHEN NOT EXISTS (
                    SELECT 1 FROM storage.DriveVaults other
                    WHERE other.DriveRootFolderId = v.DriveRootFolderId AND other.OrgId <> v.OrgId
                ) THEN o.OrgName END, linked.TaxCode, linked.CompanyName
            FROM storage.DriveVaults v
            JOIN storage.DriveAccounts a ON a.OrgId = v.OrgId AND a.DriveAccountId = v.DriveAccountId
            JOIN core.Organizations o ON o.OrgId = v.OrgId AND o.IsActive = 1
            OUTER APPLY (
                SELECT CASE WHEN COUNT(*) = 1 THEN MAX(c.TaxCode) END AS TaxCode,
                       CASE WHEN COUNT(*) = 1 THEN MAX(c.CompanyName) END AS CompanyName
                FROM storage.CompanyVaults cv
                JOIN core.Companies c ON c.OrgId = cv.OrgId AND c.TaxCode = cv.CompanyTaxCode AND c.IsActive = 1
                WHERE cv.OrgId = v.OrgId AND cv.VaultId = v.VaultId AND cv.Status = 'ACTIVE'
            ) linked
            WHERE v.IsActive = 1 AND a.IsActive = 1 AND a.EncryptedRefreshToken IS NOT NULL
            ORDER BY a.UpdatedAtUtc ASC;
            """;
        var rows = new List<ActiveVaultRefreshTarget>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new ActiveVaultRefreshTarget(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetString(2),
                r.GetString(3),
                r.GetDateTime(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7)));
        }
        return rows;
    }

    public async Task<ManagedSnapshotManifestRow?> GetManagedSnapshotManifestAsync(
        Guid org, string mst, string fileName, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT TOP 1
                f.ManifestId, f.DriveFileId, f.FileName, f.SizeBytes,
                f.Sha256Checksum, f.UploadedAtUtc, COALESCE(m.Email, f.UploadedBySub)
            FROM storage.FileManifests f
            LEFT JOIN core.OrganizationMembers m ON m.OrgId = f.OrgId AND m.GoogleSub = f.UploadedBySub
            WHERE f.OrgId = @org AND f.CompanyTaxCode = @mst
              AND f.ArchiveRequestedAtUtc IS NULL AND f.FolderCategory = @cat AND LOWER(f.FileName) = LOWER(@name)
            ORDER BY f.UploadedAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@org", org);
        cmd.Parameters.AddWithValue("@mst", mst);
        cmd.Parameters.AddWithValue("@cat", DriveVaultCategories.PgliteSnapshots);
        cmd.Parameters.AddWithValue("@name", fileName);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new ManagedSnapshotManifestRow(
            r.GetGuid(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt64(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.GetDateTime(5),
            r.IsDBNull(6) ? null : r.GetString(6));
    }

    public Task UpsertManagedSnapshotDocumentAsync(
        Guid org, string actor, string mst, Guid vault, DriveVaultFileDto file, string hash, CancellationToken ct) =>
        ChangeDrive(org, actor, mst, "UPSERT_PGLITE_SNAPSHOT", """
            DECLARE @existing uniqueidentifier;
            SELECT TOP 1 @existing = ManifestId
            FROM storage.FileManifests WITH(UPDLOCK)
            WHERE OrgId = @org AND CompanyTaxCode = @mst AND FolderCategory = @category
              AND (DriveFileId = @file OR LOWER(FileName) = LOWER(@name))
            ORDER BY UploadedAtUtc DESC;
            IF @existing IS NOT NULL
            BEGIN
                UPDATE storage.FileManifests
                SET VaultId = @vault,
                    DriveFileId = @file,
                    FileName = @name,
                    SizeBytes = @size,
                    Sha256Checksum = @hash,
                    UploadedBySub = @actor,
                    UploadedAtUtc = SYSUTCDATETIME()
                WHERE ManifestId = @existing;
            END
            ELSE
            BEGIN
                INSERT storage.FileManifests(OrgId,CompanyTaxCode,VaultId,DriveFileId,FileName,FolderCategory,SizeBytes,Sha256Checksum,UploadedBySub)
                VALUES(@org,@mst,@vault,@file,@name,@category,@size,@hash,@actor);
            END
            INSERT audit.StorageLogs(OrgId,CompanyTaxCode,VaultId,ActorSub,Action,Detail)
              VALUES(@org,@mst,@vault,@actor,'UPSERT_PGLITE_SNAPSHOT',CONCAT(N'Cập nhật gói đồng bộ PGlite ',@name,N' (',@size,N' bytes)'));
            """,
            ct,
            ("@vault", vault),
            ("@file", file.FileId),
            ("@name", file.Name),
            ("@category", file.FolderCategory),
            ("@size", file.SizeBytes),
            ("@hash", hash));

    public Task UpsertManagedDocumentAsync(
        Guid org, string actor, string mst, Guid vault, DriveVaultFileDto file, string hash, string auditAction, string auditDetail, CancellationToken ct) =>
        ChangeDrive(org, actor, mst, auditAction, """
            IF EXISTS(SELECT 1 FROM storage.FileManifests WITH(UPDLOCK)
                      WHERE OrgId=@org AND CompanyTaxCode=@mst AND DriveFileId=@file AND ArchiveRequestedAtUtc IS NOT NULL)
                THROW 51000, 'Cannot update archived document', 1;
            DECLARE @existing uniqueidentifier;
            SELECT TOP 1 @existing = ManifestId
            FROM storage.FileManifests WITH(UPDLOCK)
            WHERE OrgId = @org AND CompanyTaxCode = @mst AND FolderCategory = @category
              AND ArchiveRequestedAtUtc IS NULL
              AND (DriveFileId = @file OR LOWER(FileName) = LOWER(@name))
            ORDER BY UploadedAtUtc DESC;
            IF @existing IS NOT NULL
            BEGIN
                UPDATE storage.FileManifests
                SET VaultId = @vault,
                    DriveFileId = @file,
                    FileName = @name,
                    SizeBytes = @size,
                    Sha256Checksum = @hash,
                    UploadedBySub = @actor,
                    UploadedAtUtc = SYSUTCDATETIME()
                WHERE ManifestId = @existing;
            END
            ELSE
            BEGIN
                INSERT storage.FileManifests(OrgId,CompanyTaxCode,VaultId,DriveFileId,FileName,FolderCategory,SizeBytes,Sha256Checksum,UploadedBySub)
                VALUES(@org,@mst,@vault,@file,@name,@category,@size,@hash,@actor);
            END
            INSERT audit.StorageLogs(OrgId,CompanyTaxCode,VaultId,ActorSub,Action,Detail)
              VALUES(@org,@mst,@vault,@actor,@auditAction,@auditDetail);
            """,
            ct,
            ("@vault", vault),
            ("@file", file.FileId),
            ("@name", file.Name),
            ("@category", file.FolderCategory),
            ("@size", file.SizeBytes),
            ("@hash", hash),
            ("@auditAction", auditAction),
            ("@auditDetail", auditDetail));
}
