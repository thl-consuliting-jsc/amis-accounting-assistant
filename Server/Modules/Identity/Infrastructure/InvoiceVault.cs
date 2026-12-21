using Microsoft.Data.SqlClient;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed partial class SqlIdentityRepository
{
    // Web and scheduled sync share the same repository. Require an unambiguous active
    // company and keep the vault mapping stable until both workbooks are written.
    public async Task<bool> WithInvoiceVaultAsync(string mst,
        Func<Guid,VaultKey,Task> write, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 150;
        cmd.CommandText = """
            DECLARE @lock int, @resource nvarchar(255)=CONCAT('invoice-drive:',@mst);
            EXEC @lock=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockTimeout=120000;
            IF @lock<0 THROW 51001,'Invoice Drive busy',1;
            SELECT c.OrgId,v.VaultId,v.DriveRootFolderId,a.EncryptedRefreshToken
            FROM core.Companies c
            JOIN core.Organizations o ON o.OrgId=c.OrgId AND o.IsActive=1
            JOIN storage.CompanyVaults cv WITH(HOLDLOCK) ON cv.OrgId=c.OrgId AND cv.CompanyTaxCode=c.TaxCode
            JOIN storage.DriveVaults v ON v.OrgId=c.OrgId AND v.VaultId=cv.VaultId
            JOIN storage.DriveAccounts a ON a.OrgId=v.OrgId AND a.DriveAccountId=v.DriveAccountId
            WHERE c.TaxCode=@mst AND c.IsActive=1 AND cv.Status='ACTIVE'
              AND v.IsActive=1 AND a.IsActive=1 AND a.EncryptedRefreshToken IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM core.Companies d WHERE d.TaxCode=@mst AND d.OrgId<>c.OrgId)
            """;
        cmd.Parameters.AddWithValue("@mst", mst);
        Guid org;
        VaultKey key;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return false;
            org = r.GetGuid(0);
            key = new(r.GetGuid(1), r.GetString(2), r.GetString(3));
            if (await r.ReadAsync(ct)) throw new InvalidOperationException("Nhiều kho đang hoạt động cho một MST.");
        }
        await write(org,key);
        await tx.CommitAsync(ct);
        return true;
    }
}
