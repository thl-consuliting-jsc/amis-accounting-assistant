using AmisAssistant.Server.Modules.Identity.Contracts;
namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed record Workspace(Guid OrgId, string OrgName, string Role, HashSet<string> Permissions,
    Dictionary<string, HashSet<string>> Companies)
{
    public bool IsDriveRoot { get; init; }

    public bool CanArchive(string mst) => IsDriveRoot && Companies.TryGetValue(mst, out var rights) &&
        rights.Contains("DRIVE:READ") && (rights.Contains("DRIVE:WRITE") || rights.Contains("DRIVE:MANAGE"));
}

public sealed record PendingOrgRequest(Guid OrgId, string OrgName, string Status, DateTime RequestedAtUtc);

public sealed record JoinableOrganization(Guid OrgId, string OrgCode, string OrgName, string OrgType);

public sealed partial class SqlIdentityRepository
{
    public async Task RegisterCompanyAsync(Guid orgId,string taxCode,string name,string actor,CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (Microsoft.Data.SqlClient.SqlTransaction)await conn.BeginTransactionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO core.Companies(OrgId,TaxCode,CompanyName)
            SELECT OrgId,@mst,@name FROM core.Organizations WHERE OrgId=@org AND OrgCode='THL'
            AND NOT EXISTS(SELECT 1 FROM core.Companies WITH(UPDLOCK,HOLDLOCK) WHERE TaxCode=@mst);
            IF @@ROWCOUNT<>1 THROW 51000, 'MST unavailable', 1;
            INSERT iam.MemberCompanies(MemberId,CompanyTaxCode)
            SELECT MemberId,@mst FROM core.OrganizationMembers m WHERE OrgId=@org AND Status='ACTIVE'
              AND PrimaryRoleCode='DRIVE_MANAGER' AND AllClientCompanies=1
              AND NOT EXISTS (SELECT 1 FROM iam.MemberCompanies a WHERE a.MemberId=m.MemberId AND a.CompanyTaxCode=@mst);
            """;
        cmd.Parameters.AddWithValue("@org",orgId);
        cmd.Parameters.AddWithValue("@mst",taxCode);
        cmd.Parameters.AddWithValue("@name",name);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51000)
        { throw new InvalidOperationException("Không thể gán MST này.", ex); }
        await InsertPermissionLogAsync(conn,orgId,taxCode,actor,"REGISTER_COMPANY",taxCode,name,ct,tx);
        await tx.CommitAsync(ct);
    }

    public async Task<List<Workspace>> AccessAsync(AuthUserSessionDto user, bool bindInvite, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SET XACT_ABORT ON;
            IF @bind=1
            BEGIN
              UPDATE core.OrganizationMembers
              SET GoogleSub=@sub,
                  DisplayName=CASE WHEN DisplayName=Email AND LEN(@displayName)>0 THEN @displayName ELSE DisplayName END
              WHERE GoogleSub=CONCAT('invited:',LOWER(@email)) AND LOWER(Email)=LOWER(@email)
                AND Status IN ('PENDING','ACTIVE')
                AND NOT EXISTS (SELECT 1 FROM core.OrganizationMembers other
                                WHERE other.OrgId=core.OrganizationMembers.OrgId AND other.GoogleSub=@sub);
            END
            SELECT m.MemberId,m.OrgId,o.OrgName,m.PrimaryRoleCode,
                   CAST(CASE WHEN m.IsSuperAdmin=1 AND LEN(@email)>0 AND LOWER(m.Email)=LOWER(@email)
                             THEN 1 ELSE 0 END AS bit) AS IsDriveRoot INTO #mine
            FROM core.OrganizationMembers m JOIN core.Organizations o ON o.OrgId=m.OrgId
            WHERE GoogleSub=@sub AND m.Status='ACTIVE' AND o.IsActive=1
              AND (m.ExpiresAtUtc IS NULL OR m.ExpiresAtUtc>SYSUTCDATETIME());
            SELECT OrgId,OrgName,PrimaryRoleCode,IsDriveRoot FROM #mine ORDER BY OrgName;
            SELECT m.OrgId,c.TaxCode FROM #mine m JOIN core.Companies c ON c.OrgId=m.OrgId
            LEFT JOIN iam.MemberCompanies a ON a.MemberId=m.MemberId AND a.CompanyTaxCode=c.TaxCode
              AND (a.ExpiresAtUtc IS NULL OR a.ExpiresAtUtc>SYSUTCDATETIME())
            WHERE c.IsActive=1 AND (
              a.Effect='ALLOW'
              OR (a.Effect IS NULL AND (
                   m.PrimaryRoleCode='OWNER'
                   OR EXISTS(SELECT 1 FROM core.TeamMembers tm JOIN core.TeamCompanies tc ON tc.TeamId=tm.TeamId
                             WHERE tm.MemberId=m.MemberId AND tc.CompanyId=c.CompanyId)
                 ))
            )
              AND NOT EXISTS(SELECT 1 FROM core.Companies d WHERE d.TaxCode=c.TaxCode AND d.OrgId<>c.OrgId);
            SELECT m.OrgId,p.PermissionCode,NULL AS TaxCode,'ALLOW' AS Effect
            FROM #mine m JOIN iam.RolePermissions p ON m.PrimaryRoleCode=p.RoleCode
            UNION ALL SELECT m.OrgId,p.PermissionCode,p.CompanyTaxCode,p.Effect
            FROM #mine m JOIN iam.PermissionOverrides p ON m.MemberId=p.MemberId
            WHERE p.ExpiresAtUtc IS NULL OR p.ExpiresAtUtc>SYSUTCDATETIME()
            ORDER BY Effect;
            """;
        cmd.Parameters.AddWithValue("@sub", user.GoogleSub);
        cmd.Parameters.AddWithValue("@email", user.Email);
        cmd.Parameters.AddWithValue("@displayName", (user.DisplayName ?? "").Trim());
        cmd.Parameters.AddWithValue("@bind", bindInvite);
        var map = new Dictionary<Guid,Workspace>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map.Add(r.GetGuid(0),new Workspace(r.GetGuid(0),r.GetString(1),r.GetString(2),new(),new()) { IsDriveRoot = r.GetBoolean(3) });
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetGuid(0)].Companies[r.GetString(1)] = new();
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var w = map[r.GetGuid(0)];
            var code = r.GetString(1);
            void Apply(HashSet<string> set)
            {
                if (r.GetString(3) == "ALLOW") set.Add(code);
                else set.Remove(code);
            }
            if (r.IsDBNull(2))
            {
                Apply(w.Permissions);
                foreach (var set in w.Companies.Values) Apply(set);
            }
            else if (w.Companies.TryGetValue(r.GetString(2),out var set)) Apply(set);
        }
        return map.Values.ToList();
    }

    public async Task<List<PendingOrgRequest>> GetPendingMembershipsAsync(string googleSub, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.OrgId, o.OrgName, m.Status, m.RequestedAtUtc
            FROM core.OrganizationMembers m
            JOIN core.Organizations o ON o.OrgId = m.OrgId
            WHERE m.GoogleSub = @sub AND m.Status = 'PENDING' AND o.IsActive = 1
            ORDER BY m.RequestedAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@sub", googleSub);
        var rows = new List<PendingOrgRequest>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new PendingOrgRequest(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDateTime(3)));
        }
        return rows;
    }

    public async Task<List<JoinableOrganization>> GetJoinableOrganizationsAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT OrgId, OrgCode, OrgName, OrgType
            FROM core.Organizations
            WHERE IsActive = 1
            ORDER BY CASE WHEN OrgCode = N'THL' THEN 0 ELSE 1 END, OrgName ASC;
            """;
        var rows = new List<JoinableOrganization>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new JoinableOrganization(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        }
        return rows;
    }

    public async Task RequestJoinOrganizationAsync(AuthUserSessionDto user, Guid orgId, CancellationToken ct)
    {
        if (orgId == Guid.Empty) throw new ArgumentException("Vui lòng chọn tổ chức.");
        if (string.IsNullOrWhiteSpace(user.GoogleSub) || string.IsNullOrWhiteSpace(user.Email))
            throw new ArgumentException("Thiếu thông tin tài khoản Google.");

        await using var conn = await OpenAsync(ct);
        await using var tx = (Microsoft.Data.SqlClient.SqlTransaction)await conn.BeginTransactionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM core.Organizations WHERE OrgId = @org AND IsActive = 1)
                THROW 51002, 'Organization not found', 1;

            UPDATE core.OrganizationMembers
            SET GoogleSub = @sub,
                DisplayName = CASE WHEN DisplayName = Email AND LEN(@displayName) > 0 THEN @displayName ELSE DisplayName END
            WHERE OrgId = @org
              AND GoogleSub = CONCAT('invited:', LOWER(@email))
              AND LOWER(Email) = LOWER(@email)
              AND NOT EXISTS (SELECT 1 FROM core.OrganizationMembers o WHERE o.OrgId = @org AND o.GoogleSub = @sub);

            IF NOT EXISTS (SELECT 1 FROM core.OrganizationMembers WITH(UPDLOCK, HOLDLOCK) WHERE OrgId = @org AND GoogleSub = @sub)
            BEGIN
                INSERT INTO core.OrganizationMembers(OrgId, GoogleSub, Email, DisplayName, PrimaryRoleCode, Status, RequestedAtUtc)
                VALUES(@org, @sub, @email, CASE WHEN LEN(@displayName) > 0 THEN @displayName ELSE @email END, 'ACCOUNTANT', 'PENDING', SYSUTCDATETIME());

                INSERT INTO audit.PermissionLogs(OrgId, ActorSub, Action, TargetSub, Detail)
                VALUES(@org, @sub, 'SELF_REGISTER_PENDING', @sub, CONCAT(N'Người dùng chọn tổ chức gửi yêu cầu gia nhập: ', @email));
            END
            ELSE IF EXISTS (SELECT 1 FROM core.OrganizationMembers WITH(UPDLOCK, HOLDLOCK) WHERE OrgId = @org AND GoogleSub = @sub AND Status IN (N'REVOKED', N'REJECTED'))
            BEGIN
                UPDATE core.OrganizationMembers
                SET Status = N'PENDING',
                    Email = @email,
                    DisplayName = CASE WHEN LEN(@displayName) > 0 THEN @displayName ELSE DisplayName END,
                    RequestedAtUtc = SYSUTCDATETIME(),
                    ReviewedAtUtc = NULL,
                    ApprovedBySub = NULL,
                    PermissionVersion = PermissionVersion + 1
                WHERE OrgId = @org AND GoogleSub = @sub AND Status IN (N'REVOKED', N'REJECTED');

                INSERT INTO audit.PermissionLogs(OrgId, ActorSub, Action, TargetSub, Detail)
                VALUES(@org, @sub, 'SELF_REAPPLY_PENDING', @sub, CONCAT(N'Người dùng từng bị thu hồi quyền đã gửi lại yêu cầu gia nhập: ', @email));
            END
            """;
        cmd.Parameters.AddWithValue("@org", orgId);
        cmd.Parameters.AddWithValue("@sub", user.GoogleSub);
        cmd.Parameters.AddWithValue("@email", user.Email);
        cmd.Parameters.AddWithValue("@displayName", (user.DisplayName ?? "").Trim());
        try
        {
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51002)
        {
            throw new KeyNotFoundException("Không tìm thấy công ty / tổ chức đã chọn.");
        }
        await tx.CommitAsync(ct);
    }
}
