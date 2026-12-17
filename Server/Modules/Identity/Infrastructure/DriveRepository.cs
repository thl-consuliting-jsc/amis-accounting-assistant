using Microsoft.Data.SqlClient;
using AmisAssistant.Server.Modules.Identity.Contracts;
namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public record VaultKey(Guid Id,string Root,string Cipher);
public record StoredDocument(Guid Id,string Name,long Bytes,DateTime Created);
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
        await InsertPermissionLogAsync(db,org,mst,actor,action,mst,action,ct,tx);
        await tx.CommitAsync(ct);
    }

    public Task LinkDrive(Guid org,string actor,string mst,AuthUserSessionDto account,string cipher,
        string root,QuotaEvaluationResult quota,CancellationToken ct) =>
        ChangeDrive(org,actor,mst,"LINK_DRIVE","""
            DECLARE @account uniqueidentifier,@vault uniqueidentifier;
            SELECT @account=DriveAccountId FROM storage.DriveAccounts WITH(UPDLOCK)
              WHERE OrgId=@org AND GoogleSub=@sub;
            IF @account IS NULL BEGIN
              SET @account=NEWID();
              INSERT storage.DriveAccounts(DriveAccountId,OrgId,GoogleSub,OwnerEmail)
                VALUES(@account,@org,@sub,@email);
            END;
            UPDATE storage.DriveAccounts SET EncryptedRefreshToken=@cipher,OwnerEmail=@email,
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
            UPDATE storage.CompanyVaults SET VaultId=@vault,DriveRootFolderId=@root,Status='ACTIVE',
              UpdatedAtUtc=SYSUTCDATETIME() WHERE OrgId=@org AND CompanyTaxCode=@mst;
            IF @@ROWCOUNT=0 INSERT storage.CompanyVaults(OrgId,CompanyTaxCode,VaultId,DriveRootFolderId)
              VALUES(@org,@mst,@vault,@root);
            """,ct,("@sub",account.GoogleSub),("@email",account.Email),("@cipher",cipher),("@root",root),
            ("@lim",quota.LimitBytes!.Value),("@used",quota.UsageBytes),("@free",quota.FreeBytes!.Value),("@status",quota.QuotaStatus));

    public async Task<string?> QuotaKey(Guid org,Guid vault,string? manager,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT a.EncryptedRefreshToken FROM storage.DriveAccounts a
            JOIN storage.DriveVaults v ON v.DriveAccountId=a.DriveAccountId AND v.OrgId=a.OrgId
            WHERE v.VaultId=@vault AND v.OrgId=@org AND a.IsActive=1 AND v.IsActive=1
            AND (@manager IS NULL OR EXISTS(
              SELECT 1 FROM storage.VaultManagers vm JOIN core.OrganizationMembers m ON vm.MemberId=m.MemberId
              WHERE m.OrgId=v.OrgId AND v.VaultId=vm.VaultId AND m.GoogleSub=@manager AND m.Status='ACTIVE'))
            """;
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@vault",vault);
        cmd.Parameters.AddWithValue("@manager",(object?)manager??DBNull.Value);
        return await cmd.ExecuteScalarAsync(ct) as string;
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
        ChangeDrive(org,actor,mst,"UNLINK_DRIVE","UPDATE storage.CompanyVaults SET Status='DISABLED' WHERE OrgId=@org AND CompanyTaxCode=@mst AND Status='ACTIVE'",ct);

    public async Task<(VaultKey Key,string FileId)?> ResolveDrive(Guid org,string mst,Guid? document,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT v.VaultId,v.DriveRootFolderId,a.EncryptedRefreshToken,ISNULL(f.DriveFileId,'')
            FROM storage.CompanyVaults c LEFT JOIN storage.FileManifests f ON f.OrgId=c.OrgId
              AND f.CompanyTaxCode=c.CompanyTaxCode AND f.ManifestId=@doc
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

    public async Task<List<StoredDocument>> Documents(Guid org,string mst,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT ManifestId,FileName,SizeBytes,UploadedAtUtc FROM storage.FileManifests WHERE OrgId=@org AND CompanyTaxCode=@mst ORDER BY UploadedAtUtc DESC";
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        var rows=new List<StoredDocument>();
        await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))rows.Add(new(r.GetGuid(0),r.GetString(1),r.GetInt64(2),r.GetDateTime(3)));
        return rows;
    }

    public async Task<bool> Exists(Guid org,string mst,string hash,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT TOP 1 1 FROM storage.FileManifests WHERE OrgId=@org AND CompanyTaxCode=@mst AND Sha256Checksum=@hash";
        cmd.Parameters.AddWithValue("@org",org);
        cmd.Parameters.AddWithValue("@mst",mst);
        cmd.Parameters.AddWithValue("@hash",hash);
        return await cmd.ExecuteScalarAsync(ct)!=null;
    }

    public Task RecordDocument(Guid org,string actor,string mst,Guid vault,DriveVaultFileDto file,string hash,CancellationToken ct) =>
        ChangeDrive(org,actor,mst,"UPLOAD_FILE","""
            INSERT storage.FileManifests(OrgId,CompanyTaxCode,VaultId,DriveFileId,FileName,FolderCategory,SizeBytes,Sha256Checksum,UploadedBySub)
            SELECT @org,@mst,@vault,@file,@name,@category,@size,@hash,@actor
            WHERE NOT EXISTS(SELECT 1 FROM storage.FileManifests WITH(UPDLOCK) WHERE OrgId=@org AND CompanyTaxCode=@mst AND Sha256Checksum=@hash)
            """,ct,("@vault",vault),("@file",file.FileId),("@name",file.Name),("@category",file.FolderCategory),("@size",file.SizeBytes),("@hash",hash));
}
