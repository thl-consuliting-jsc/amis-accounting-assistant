using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed partial class SqlIdentityRepository
{
    private readonly string _connectionString;
    private readonly ILogger<SqlIdentityRepository> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public SqlIdentityRepository(IConfiguration configuration, ILogger<SqlIdentityRepository> logger)
    {
        _connectionString = configuration.GetConnectionString("IdentityDb")
            ?? throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:IdentityDb cho HUNG_DB3.");
        _logger = logger;
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            var builder = new SqlConnectionStringBuilder(_connectionString);
            string targetDb = builder.InitialCatalog;
            if (!string.Equals(targetDb, "HUNG_DB3", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("IdentityDb phải dùng HUNG_DB3.");
            if (!string.IsNullOrWhiteSpace(targetDb))
            {
                var masterBuilder = new SqlConnectionStringBuilder(_connectionString)
                {
                    InitialCatalog = "master"
                };
                await using var masterConn = new SqlConnection(masterBuilder.ConnectionString);
                await masterConn.OpenAsync(ct);
                await using var dbCmd = masterConn.CreateCommand();
                dbCmd.CommandText = $"IF DB_ID(@dbName) IS NULL CREATE DATABASE [{targetDb.Replace("]", "]]")}];";
                dbCmd.Parameters.AddWithValue("@dbName", targetDb);
                await dbCmd.ExecuteNonQueryAsync(ct);
            }

            string sqlPath = ResolveInitScriptPath("001_init_hung_db3.sql");
            if (File.Exists(sqlPath))
            {
                string script = await File.ReadAllTextAsync(sqlPath, ct);
                var batches = Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                await using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                foreach (var batch in batches)
                {
                    if (string.IsNullOrWhiteSpace(batch)) continue;
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = batch;
                    cmd.CommandTimeout = 60;
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                string roleSeedPath = ResolveInitScriptPath("002_role_permissions.sql");
                if (File.Exists(roleSeedPath))
                {
                    string seedSql = await File.ReadAllTextAsync(roleSeedPath, ct);
                    if (!string.IsNullOrWhiteSpace(seedSql))
                    {
                        await using var seedCmd = conn.CreateCommand();
                        seedCmd.CommandText = seedSql;
                        seedCmd.CommandTimeout = 30;
                        await seedCmd.ExecuteNonQueryAsync(ct);
                    }
                }
            }

            _initialized = true;
            _logger.LogInformation("Đã khởi tạo schema Identity/IAM trên SQL Server database {Db}.", targetDb);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static string ResolveInitScriptPath(string fileName)
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Modules", "Identity", "Infrastructure", "Sql", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "Modules", "Identity", "Infrastructure", "Sql", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "Server", "Modules", "Identity", "Infrastructure", "Sql", fileName)
        };
        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        await EnsureInitializedAsync(ct);
        var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task<IReadOnlyList<OrganizationDto>> GetOrganizationsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT OrgId, OrgCode, OrgName, OrgType, MaxSeats, IsActive, CreatedAtUtc
            FROM core.Organizations
            WHERE IsActive = 1
            ORDER BY CreatedAtUtc ASC;";
        var result = new List<OrganizationDto>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            result.Add(new OrganizationDto(
                rd.GetGuid(0), rd.GetString(1), rd.GetString(2), rd.GetString(3),
                rd.GetInt32(4), rd.GetBoolean(5), rd.GetDateTime(6)));
        }
        return result;
    }

    public async Task<OrganizationDto> GetDefaultOrganizationAsync(CancellationToken ct = default)
    {
        var orgs = await GetOrganizationsAsync(ct);
        return orgs.FirstOrDefault() ?? throw new InvalidOperationException("Chưa có tổ chức mặc định trong HUNG_DB3.");
    }

    public async Task<IamDashboardDto> GetDashboardAsync(Guid orgId, CancellationToken ct = default,bool showVaults=false)
    {
        await using var conn = await OpenAsync(ct);
        OrganizationDto? org = null;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT OrgId, OrgCode, OrgName, OrgType, MaxSeats, IsActive, CreatedAtUtc FROM core.Organizations WHERE OrgId = @orgId;";
            cmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            {
                org = new OrganizationDto(
                    rd.GetGuid(0), rd.GetString(1), rd.GetString(2), rd.GetString(3),
                    rd.GetInt32(4), rd.GetBoolean(5), rd.GetDateTime(6));
            }
        }
        if (org == null) throw new KeyNotFoundException("Không tìm thấy tổ chức.");

        int activeMembers = 0, pendingMembers = 0, companiesCount = 0;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT
                    SUM(CASE WHEN Status = N'ACTIVE' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN Status = N'PENDING' THEN 1 ELSE 0 END)
                FROM core.OrganizationMembers WHERE OrgId = @orgId;
                SELECT COUNT(1) FROM core.Companies WHERE OrgId = @orgId AND IsActive = 1;";
            cmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            {
                activeMembers = rd.IsDBNull(0) ? 0 : rd.GetInt32(0);
                pendingMembers = rd.IsDBNull(1) ? 0 : rd.GetInt32(1);
            }
            if (await rd.NextResultAsync(ct) && await rd.ReadAsync(ct))
            {
                companiesCount = rd.GetInt32(0);
            }
        }

        IReadOnlyList<DriveVaultSummaryDto> vaults = showVaults ? await GetDriveVaultsAsync(orgId, ct) : [];
        var pendingList = await GetMembersAsync(orgId, IamMemberStatuses.Pending, ct);

        return new IamDashboardDto(org, activeMembers, pendingMembers, companiesCount, vaults.Count, vaults, pendingList);
    }

    public async Task<IReadOnlyList<OrgMemberDto>> GetMembersAsync(Guid orgId, string? statusFilter = null, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        var members = new List<OrgMemberDto>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MemberId, OrgId, GoogleSub, Email, DisplayName, CASE WHEN IsSuperAdmin=1 THEN 'SUPER_ADMIN' ELSE PrimaryRoleCode END, Status,
                   PermissionVersion, ExpiresAtUtc, ApprovedBySub, RequestedAtUtc, ReviewedAtUtc
            FROM core.OrganizationMembers
            WHERE OrgId = @orgId
              AND (@status IS NULL OR Status = @status)
            ORDER BY CASE Status WHEN N'PENDING' THEN 0 WHEN N'ACTIVE' THEN 1 ELSE 2 END, RequestedAtUtc DESC;";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@status", (object?)statusFilter ?? DBNull.Value);

        var raw = new List<(Guid MemberId, Guid OrgId, string GoogleSub, string Email, string DisplayName, string Role, string Status, int PermVer, DateTime? Exp, string? ApprovedBy, DateTime ReqAt, DateTime? RevAt)>();
        await using (var rd = await cmd.ExecuteReaderAsync(ct))
        {
            while (await rd.ReadAsync(ct))
            {
                raw.Add((
                    rd.GetGuid(0), rd.GetGuid(1), rd.GetString(2), rd.GetString(3), rd.GetString(4),
                    rd.GetString(5), rd.GetString(6), rd.GetInt32(7),
                    rd.IsDBNull(8) ? null : rd.GetDateTime(8),
                    rd.IsDBNull(9) ? null : rd.GetString(9),
                    rd.GetDateTime(10),
                    rd.IsDBNull(11) ? null : rd.GetDateTime(11)));
            }
        }

        foreach (var r in raw)
        {
            var teamIds = new List<Guid>();
            var teamNames = new List<string>();
            await using (var tCmd = conn.CreateCommand())
            {
                tCmd.CommandText = @"
                    SELECT t.TeamId, t.TeamName
                    FROM core.TeamMembers tm
                    INNER JOIN core.Teams t ON t.TeamId = tm.TeamId
                    WHERE tm.MemberId = @memberId;";
                tCmd.Parameters.AddWithValue("@memberId", r.MemberId);
                await using var rd = await tCmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    teamIds.Add(rd.GetGuid(0));
                    teamNames.Add(rd.GetString(1));
                }
            }

            var vaultIds = new List<Guid>();
            await using (var vCmd = conn.CreateCommand())
            {
                vCmd.CommandText = "SELECT VaultId FROM storage.VaultManagers WHERE MemberId = @memberId;";
                vCmd.Parameters.AddWithValue("@memberId", r.MemberId);
                await using var rd = await vCmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) vaultIds.Add(rd.GetGuid(0));
            }

            var permOverrides = new List<PermissionOverrideDto>();
            await using (var pCmd = conn.CreateCommand())
            {
                pCmd.CommandText = @"
                    SELECT PermissionCode, Effect, CompanyTaxCode, ExpiresAtUtc
                    FROM iam.PermissionOverrides
                    WHERE MemberId = @memberId;";
                pCmd.Parameters.AddWithValue("@memberId", r.MemberId);
                await using var rd = await pCmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    permOverrides.Add(new PermissionOverrideDto(
                        rd.GetString(0), rd.GetString(1),
                        rd.IsDBNull(2) ? null : rd.GetString(2),
                        rd.IsDBNull(3) ? null : rd.GetDateTime(3)));
                }
            }

            var compOverrides = new List<MemberCompanyAccessDto>();
            await using (var cCmd = conn.CreateCommand())
            {
                cCmd.CommandText = @"
                    SELECT CompanyTaxCode, Effect, ExpiresAtUtc
                    FROM iam.MemberCompanies
                    WHERE MemberId = @memberId;";
                cCmd.Parameters.AddWithValue("@memberId", r.MemberId);
                await using var rd = await cCmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    compOverrides.Add(new MemberCompanyAccessDto(
                        rd.GetString(0), rd.GetString(1),
                        rd.IsDBNull(2) ? null : rd.GetDateTime(2)));
                }
            }

            members.Add(new OrgMemberDto(
                r.MemberId, r.OrgId, r.GoogleSub, r.Email, r.DisplayName, r.Role, r.Status,
                r.PermVer, r.Exp, r.ApprovedBy, r.ReqAt, r.RevAt,
                teamIds, teamNames, vaultIds, permOverrides, compOverrides));
        }

        return members;
    }

    public async Task<OrgMemberDto> InviteMemberAsync(Guid orgId, InviteOrgMemberRequest req, string actorSub, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Email)) throw new ArgumentException("Thiếu email thành viên.");
        await using var conn = await OpenAsync(ct);
        var memberId = Guid.NewGuid();
        string pseudoSub = $"invited:{req.Email.Trim().ToLowerInvariant()}";
        string role = string.IsNullOrWhiteSpace(req.PrimaryRoleCode) ? IamRoleCodes.Accountant : req.PrimaryRoleCode.Trim().ToUpperInvariant();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                INSERT INTO core.OrganizationMembers
                    (MemberId, OrgId, GoogleSub, Email, DisplayName, PrimaryRoleCode, Status, ExpiresAtUtc, ApprovedBySub, ReviewedAtUtc)
                SELECT @memberId, @orgId, @sub, @email, @name, @role, N'PENDING', @exp, @actor, NULL
                WHERE NOT EXISTS (SELECT 1 FROM core.OrganizationMembers WITH(UPDLOCK,HOLDLOCK)
                                  WHERE OrgId=@orgId AND LOWER(Email)=LOWER(@email));";
            cmd.Parameters.AddWithValue("@memberId", memberId);
            cmd.Parameters.AddWithValue("@orgId", orgId);
            cmd.Parameters.AddWithValue("@sub", pseudoSub);
            cmd.Parameters.AddWithValue("@email", req.Email.Trim());
            cmd.Parameters.AddWithValue("@name", string.IsNullOrWhiteSpace(req.DisplayName) ? req.Email.Trim() : req.DisplayName.Trim());
            cmd.Parameters.AddWithValue("@role", role);
            cmd.Parameters.AddWithValue("@exp", (object?)req.ExpiresAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@actor", actorSub);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ArgumentException("Gmail đã có trong tổ chức. Hãy chỉnh quyền trên thành viên hiện có.");
        }

        if (req.TeamId.HasValue)
        {
            await using var tmCmd = conn.CreateCommand();
            tmCmd.CommandText = "INSERT INTO core.TeamMembers (TeamId, MemberId) SELECT TeamId,@memberId FROM core.Teams WHERE TeamId=@teamId AND OrgId=@org;";
            tmCmd.Parameters.AddWithValue("@org",orgId);
            tmCmd.Parameters.AddWithValue("@teamId", req.TeamId.Value);
            tmCmd.Parameters.AddWithValue("@memberId", memberId);
            await tmCmd.ExecuteNonQueryAsync(ct);
        }

        await InsertPermissionLogAsync(conn, orgId, null, actorSub, "INVITE_MEMBER", req.Email.Trim(), $"Mời thành viên với vai trò {role}", ct);
        return (await GetMembersAsync(orgId, null, ct)).First(m => m.MemberId == memberId);
    }

    public async Task<OrgMemberDto> UpdateMemberPermissionsAsync(
        Guid orgId,
        Guid memberId,
        UpdateOrgMemberPermissionsRequest req,
        string actorSub,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        try
        {
            // Lock the organization before any member rows so simultaneous approvals serialize.
            await using(var orgLock=conn.CreateCommand())
            {
                orgLock.Transaction=tx;
                orgLock.CommandText="SELECT MaxSeats FROM core.Organizations WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@org";
                orgLock.Parameters.AddWithValue("@org",orgId);
                await orgLock.ExecuteScalarAsync(ct);
            }
            string currentRole = "";
            bool ownerActor=false;
            bool expired=false;
            string currentStatus = "";
            string targetEmail = "";
            await using (var getCmd = conn.CreateCommand())
            {
                getCmd.Transaction = tx;
                getCmd.CommandText = "SELECT PrimaryRoleCode, Status, Email, PermissionVersion,GoogleSub, CASE WHEN EXISTS(SELECT 1 FROM core.OrganizationMembers WHERE OrgId=@orgId AND GoogleSub=@actor AND Status='ACTIVE' AND PrimaryRoleCode='OWNER') THEN 1 ELSE 0 END, CASE WHEN ExpiresAtUtc<=SYSUTCDATETIME() THEN 1 ELSE 0 END,IsSuperAdmin FROM core.OrganizationMembers WITH(UPDLOCK,HOLDLOCK) WHERE OrgId = @orgId AND MemberId = @memberId;";
                getCmd.Parameters.AddWithValue("@orgId", orgId);
                getCmd.Parameters.AddWithValue("@memberId", memberId);
                getCmd.Parameters.AddWithValue("@actor",actorSub);
                await using var rd = await getCmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) throw new KeyNotFoundException("Không tìm thấy thành viên.");
                if (rd.GetBoolean(7)) throw new InvalidOperationException("Không thể thay đổi Super Admin qua giao diện phân quyền.");
                currentRole = rd.GetString(0);
                currentStatus = rd.GetString(1);
                targetEmail = rd.GetString(2);
                if(req.ExpectedVersion.HasValue && req.ExpectedVersion!=rd.GetInt32(3))
                    throw new InvalidOperationException("Quyền đã thay đổi. Tải lại danh sách trước khi lưu.");
                ownerActor=rd.GetInt32(5)==1;
                expired=rd.GetInt32(6)==1;
                if(!ownerActor && (rd.GetString(4)==actorSub || currentRole=="OWNER" ||
                    req.PrimaryRoleCode?.Trim().ToUpperInvariant()=="OWNER" || req.ManagedVaultIds!=null ||
                    req.PermissionOverrides?.Any(o=>o.PermissionCode.StartsWith("IAM:",StringComparison.OrdinalIgnoreCase) || o.PermissionCode.StartsWith("DRIVE:",StringComparison.OrdinalIgnoreCase))==true))
                    throw new InvalidOperationException("Chỉ chủ tổ chức được cấp quyền này.");
            }

            string nextRole = string.IsNullOrWhiteSpace(req.PrimaryRoleCode) ? currentRole : req.PrimaryRoleCode.Trim().ToUpperInvariant();
            string nextStatus = string.IsNullOrWhiteSpace(req.Status) ? currentStatus : req.Status.Trim().ToUpperInvariant();

            if (nextRole == "OWNER" && (req.ExpiresAtUtc != null || req.PermissionOverrides?.Any(x => x.PermissionCode.Equals("IAM:MANAGE",StringComparison.OrdinalIgnoreCase) && x.Effect.Equals("DENY",StringComparison.OrdinalIgnoreCase)) == true))
                throw new InvalidOperationException("Chủ tổ chức phải giữ quyền quản trị và không đặt ngày hết hạn.");
            if (nextStatus is not ("PENDING" or "ACTIVE" or "REVOKED"))
                throw new InvalidOperationException("Trạng thái không hợp lệ.");
            if (nextStatus == "ACTIVE" && (expired || currentStatus != "ACTIVE"))
            {
                await using var seats = conn.CreateCommand();
                seats.Transaction = tx;
                seats.CommandText = "SELECT MaxSeats-(SELECT COUNT(*) FROM core.OrganizationMembers WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@org AND Status='ACTIVE' AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc>SYSUTCDATETIME())) FROM core.Organizations WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@org";
                seats.Parameters.AddWithValue("@org",orgId);
                if (Convert.ToInt32(await seats.ExecuteScalarAsync(ct)) <= 0)
                    throw new InvalidOperationException("Tổ chức đã đạt giới hạn thành viên.");
            }
            // Last-Owner protection
            if (currentRole == IamRoleCodes.Owner && currentStatus == IamMemberStatuses.Active &&
                (nextRole != IamRoleCodes.Owner || nextStatus != IamMemberStatuses.Active))
            {
                await using var cntCmd = conn.CreateCommand();
                cntCmd.Transaction = tx;
                cntCmd.CommandText = "SELECT COUNT(1) FROM core.OrganizationMembers WHERE OrgId = @orgId AND PrimaryRoleCode = N'OWNER' AND Status = N'ACTIVE';";
                cntCmd.Parameters.AddWithValue("@orgId", orgId);
                int ownerCount = Convert.ToInt32(await cntCmd.ExecuteScalarAsync(ct));
                if (ownerCount <= 1)
                {
                    throw new InvalidOperationException("Không cho phép thu hồi hoặc hạ quyền Chủ sở hữu (OWNER) cuối cùng khi chưa bàn giao.");
                }
            }

            await using (var updCmd = conn.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = @"
                    UPDATE core.OrganizationMembers
                    SET PrimaryRoleCode = @role,
                        Status = @status,
                        PermissionVersion = PermissionVersion + 1,
                        ExpiresAtUtc = @exp,
                        ApprovedBySub = @actor,
                        ReviewedAtUtc = SYSUTCDATETIME()
                    WHERE OrgId = @orgId AND MemberId = @memberId;";
                updCmd.Parameters.AddWithValue("@role", nextRole);
                updCmd.Parameters.AddWithValue("@status", nextStatus);
                updCmd.Parameters.AddWithValue("@exp", (object?)req.ExpiresAtUtc ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("@actor", actorSub);
                updCmd.Parameters.AddWithValue("@orgId", orgId);
                updCmd.Parameters.AddWithValue("@memberId", memberId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            if (req.TeamIds != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM core.TeamMembers WHERE MemberId = @memberId;";
                del.Parameters.AddWithValue("@memberId", memberId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var teamId in req.TeamIds.Distinct())
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO core.TeamMembers (TeamId, MemberId) SELECT TeamId,@memberId FROM core.Teams WHERE TeamId=@teamId AND OrgId=@org;";
                    ins.Parameters.AddWithValue("@org",orgId);
                    ins.Parameters.AddWithValue("@teamId", teamId);
                    ins.Parameters.AddWithValue("@memberId", memberId);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            if (req.ManagedVaultIds != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM storage.VaultManagers WHERE MemberId = @memberId;";
                del.Parameters.AddWithValue("@memberId", memberId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var vaultId in req.ManagedVaultIds.Distinct())
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO storage.VaultManagers (VaultId, MemberId, AssignedBySub) SELECT VaultId,@memberId,@actor FROM storage.DriveVaults WHERE VaultId=@vaultId AND OrgId=@org AND IsActive=1;";
                    ins.Parameters.AddWithValue("@org",orgId);
                    ins.Parameters.AddWithValue("@vaultId", vaultId);
                    ins.Parameters.AddWithValue("@memberId", memberId);
                    ins.Parameters.AddWithValue("@actor", actorSub);
                    if(await ins.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Kho không thuộc tổ chức.");
                }
            }

            if (req.PermissionOverrides != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM iam.PermissionOverrides WHERE MemberId = @memberId" + (ownerActor ? "" : " AND PermissionCode NOT LIKE 'IAM:%' AND PermissionCode NOT LIKE 'DRIVE:%'");
                del.Parameters.AddWithValue("@memberId", memberId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var ov in req.PermissionOverrides)
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO iam.PermissionOverrides (MemberId, CompanyTaxCode, PermissionCode, Effect, ExpiresAtUtc, UpdatedBySub)
                        VALUES (@memberId, @taxCode, @permCode, @effect, @exp, @actor);";
                    ins.Parameters.AddWithValue("@memberId", memberId);
                    ins.Parameters.AddWithValue("@taxCode", (object?)ov.CompanyTaxCode ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@permCode", ov.PermissionCode);
                    ins.Parameters.AddWithValue("@effect", ov.Effect.Equals("DENY", StringComparison.OrdinalIgnoreCase) ? "DENY" : "ALLOW");
                    ins.Parameters.AddWithValue("@exp", (object?)ov.ExpiresAtUtc ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@actor", actorSub);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            if (req.CompanyOverrides != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM iam.MemberCompanies WHERE MemberId = @memberId;";
                del.Parameters.AddWithValue("@memberId", memberId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var co in req.CompanyOverrides)
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO iam.MemberCompanies (MemberId, CompanyTaxCode, Effect, ExpiresAtUtc)
                        VALUES (@memberId, @taxCode, @effect, @exp);";
                    ins.Parameters.AddWithValue("@memberId", memberId);
                    ins.Parameters.AddWithValue("@taxCode", co.CompanyTaxCode.Trim());
                    ins.Parameters.AddWithValue("@effect", co.Effect.Equals("DENY", StringComparison.OrdinalIgnoreCase) ? "DENY" : "ALLOW");
                    ins.Parameters.AddWithValue("@exp", (object?)co.ExpiresAtUtc ?? DBNull.Value);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            await InsertPermissionLogAsync(
                conn, orgId, null, actorSub, "UPDATE_MEMBER_PERMISSIONS", targetEmail,
                $"Role={nextRole}, Status={nextStatus}, Overrides={req.PermissionOverrides?.Count ?? 0}, Vaults={string.Join(",",req.ManagedVaultIds??Array.Empty<Guid>())}", ct, tx);

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return (await GetMembersAsync(orgId, null, ct)).First(m => m.MemberId == memberId);
    }

    public async Task OffboardMemberAsync(Guid orgId, Guid memberId, OffboardMemberRequest req, string actorSub, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        try
        {
            // Transfer explicit ALLOW company assignments to target member
            await using (var transferCmd = conn.CreateCommand())
            {
                transferCmd.Transaction = tx;
                transferCmd.CommandText = @"
                    IF EXISTS(SELECT 1 FROM storage.VaultManagers WHERE MemberId=@fromId)
                      AND NOT EXISTS(SELECT 1 FROM core.OrganizationMembers s
                        WHERE s.MemberId=@toId AND s.OrgId=@orgId AND
                        (EXISTS(SELECT 1 FROM iam.RolePermissions p WHERE p.RoleCode=s.PrimaryRoleCode AND p.PermissionCode='DRIVE:MANAGE')
                         OR EXISTS(SELECT 1 FROM iam.PermissionOverrides o WHERE o.MemberId=s.MemberId AND o.PermissionCode='DRIVE:MANAGE' AND o.Effect='ALLOW' AND o.CompanyTaxCode IS NULL AND (o.ExpiresAtUtc IS NULL OR o.ExpiresAtUtc>SYSUTCDATETIME())))
                        AND NOT EXISTS(SELECT 1 FROM iam.PermissionOverrides o WHERE o.MemberId=s.MemberId AND o.PermissionCode='DRIVE:MANAGE' AND o.Effect='DENY' AND o.CompanyTaxCode IS NULL AND (o.ExpiresAtUtc IS NULL OR o.ExpiresAtUtc>SYSUTCDATETIME())))
                      THROW 50001,'Drive manager required',1;
                    IF @fromId=@toId OR NOT EXISTS(SELECT 1 FROM core.OrganizationMembers WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@orgId AND MemberId=@fromId AND Status='ACTIVE' AND PrimaryRoleCode<>'OWNER')
                      OR NOT EXISTS(SELECT 1 FROM core.OrganizationMembers WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@orgId AND MemberId=@toId AND Status='ACTIVE' AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc>SYSUTCDATETIME()))
                      THROW 50001,'Invalid handover',1;
                    MERGE iam.MemberCompanies AS tgt
                    USING (SELECT CompanyTaxCode, Effect, ExpiresAtUtc FROM iam.MemberCompanies WHERE MemberId = @fromId AND Effect = N'ALLOW') AS src
                    ON tgt.MemberId = @toId AND tgt.CompanyTaxCode = src.CompanyTaxCode
                    WHEN NOT MATCHED THEN
                        INSERT (MemberId, CompanyTaxCode, Effect, ExpiresAtUtc) VALUES (@toId, src.CompanyTaxCode, src.Effect, src.ExpiresAtUtc);
                    DELETE FROM iam.MemberCompanies WHERE MemberId = @fromId;
                    DELETE FROM core.TeamMembers WHERE MemberId = @fromId;
                    INSERT storage.VaultManagers(VaultId,MemberId,AssignedBySub)
                    SELECT vm.VaultId,@toId,@actor FROM storage.VaultManagers vm JOIN storage.DriveVaults v ON v.VaultId=vm.VaultId AND v.OrgId=@orgId
                    WHERE vm.MemberId=@fromId AND NOT EXISTS(SELECT 1 FROM storage.VaultManagers x WHERE x.MemberId=@toId AND x.VaultId=vm.VaultId);
                    DELETE FROM storage.VaultManagers WHERE MemberId = @fromId;
                    UPDATE core.OrganizationMembers SET PermissionVersion=PermissionVersion+1 WHERE MemberId=@toId;
                    UPDATE core.OrganizationMembers
                    SET Status = N'REVOKED', PermissionVersion = PermissionVersion + 1, ReviewedAtUtc = SYSUTCDATETIME(), ApprovedBySub = @actor
                    WHERE OrgId = @orgId AND MemberId = @fromId;";
                transferCmd.Parameters.AddWithValue("@fromId", memberId);
                transferCmd.Parameters.AddWithValue("@toId", req.HandoverToMemberId);
                transferCmd.Parameters.AddWithValue("@orgId", orgId);
                transferCmd.Parameters.AddWithValue("@actor", actorSub);
                await transferCmd.ExecuteNonQueryAsync(ct);
            }

            await InsertPermissionLogAsync(
                conn, orgId, null, actorSub, "OFFBOARD_HANDOVER", memberId.ToString(),
                $"Bàn giao sang {req.HandoverToMemberId}. Lý do: {req.Reason ?? "Nghỉ việc"}", ct, tx);

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<TeamSummaryDto>> GetTeamsAsync(Guid orgId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT t.TeamId, t.OrgId, t.TeamName, t.LeadMemberId, t.DefaultRoleCode,
                   (SELECT COUNT(1) FROM core.TeamMembers tm WHERE tm.TeamId = t.TeamId) AS MemberCount,
                   (SELECT COUNT(1) FROM core.TeamCompanies tc WHERE tc.TeamId = t.TeamId) AS CompanyCount
            FROM core.Teams t
            WHERE t.OrgId = @orgId
            ORDER BY t.TeamName ASC;";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        var list = new List<TeamSummaryDto>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            list.Add(new TeamSummaryDto(
                rd.GetGuid(0), rd.GetGuid(1), rd.GetString(2),
                rd.IsDBNull(3) ? null : rd.GetGuid(3),
                rd.GetString(4), rd.GetInt32(5), rd.GetInt32(6)));
        }
        return list;
    }

    public async Task<TeamSummaryDto> CreateTeamAsync(Guid orgId, CreateTeamRequest req, string actorSub, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.TeamName)) throw new ArgumentException("Thiếu tên nhóm.");
        await using var conn = await OpenAsync(ct);
        var teamId = Guid.NewGuid();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                INSERT INTO core.Teams (TeamId, OrgId, TeamName, LeadMemberId, DefaultRoleCode)
                VALUES (@id, @orgId, @name, @lead, @role);";
            cmd.Parameters.AddWithValue("@id", teamId);
            cmd.Parameters.AddWithValue("@orgId", orgId);
            cmd.Parameters.AddWithValue("@name", req.TeamName.Trim());
            cmd.Parameters.AddWithValue("@lead", (object?)req.LeadMemberId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(req.DefaultRoleCode) ? IamRoleCodes.Accountant : req.DefaultRoleCode.Trim().ToUpperInvariant());
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await InsertPermissionLogAsync(conn, orgId, null, actorSub, "CREATE_TEAM", req.TeamName.Trim(), "Tạo nhóm nhân sự mới", ct);
        return new TeamSummaryDto(teamId, orgId, req.TeamName.Trim(), req.LeadMemberId, req.DefaultRoleCode, 0, 0);
    }

    public async Task<TeamDetailDto?> GetTeamDetailAsync(Guid orgId, Guid teamId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        string? name = null;
        Guid? lead = null;
        string role = IamRoleCodes.Accountant;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT TeamName, LeadMemberId, DefaultRoleCode FROM core.Teams WHERE OrgId=@orgId AND TeamId=@teamId;";
            cmd.Parameters.AddWithValue("@orgId", orgId);
            cmd.Parameters.AddWithValue("@teamId", teamId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return null;
            name = rd.GetString(0);
            lead = rd.IsDBNull(1) ? null : rd.GetGuid(1);
            role = rd.GetString(2);
        }

        var memberIds = new List<Guid>();
        await using (var mCmd = conn.CreateCommand())
        {
            mCmd.CommandText = "SELECT tm.MemberId FROM core.TeamMembers tm JOIN core.OrganizationMembers m ON m.MemberId=tm.MemberId WHERE tm.TeamId=@teamId AND m.OrgId=@orgId;";
            mCmd.Parameters.AddWithValue("@teamId", teamId);
            mCmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await mCmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) memberIds.Add(rd.GetGuid(0));
        }

        var taxCodes = new List<string>();
        await using (var cCmd = conn.CreateCommand())
        {
            cCmd.CommandText = "SELECT c.TaxCode FROM core.TeamCompanies tc JOIN core.Companies c ON c.CompanyId=tc.CompanyId WHERE tc.TeamId=@teamId AND c.OrgId=@orgId AND c.IsActive=1 ORDER BY c.TaxCode;";
            cCmd.Parameters.AddWithValue("@teamId", teamId);
            cCmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await cCmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) taxCodes.Add(rd.GetString(0));
        }

        return new TeamDetailDto(teamId, orgId, name!, lead, role, memberIds, taxCodes);
    }

    public async Task<TeamDetailDto> UpdateTeamAsync(Guid orgId, Guid teamId, UpdateTeamMembershipRequest req, string actorSub, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = "SELECT COUNT(1) FROM core.Teams WITH(UPDLOCK,HOLDLOCK) WHERE OrgId=@orgId AND TeamId=@teamId;";
                chk.Parameters.AddWithValue("@orgId", orgId);
                chk.Parameters.AddWithValue("@teamId", teamId);
                if (Convert.ToInt32(await chk.ExecuteScalarAsync(ct)) == 0)
                    throw new KeyNotFoundException("Không tìm thấy nhóm nhân sự.");
            }

            if (!string.IsNullOrWhiteSpace(req.TeamName) || !string.IsNullOrWhiteSpace(req.DefaultRoleCode))
            {
                await using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = @"
                    UPDATE core.Teams
                    SET TeamName = COALESCE(@name, TeamName),
                        DefaultRoleCode = COALESCE(@role, DefaultRoleCode)
                    WHERE OrgId=@orgId AND TeamId=@teamId;";
                upd.Parameters.AddWithValue("@name", string.IsNullOrWhiteSpace(req.TeamName) ? DBNull.Value : req.TeamName.Trim());
                upd.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(req.DefaultRoleCode) ? DBNull.Value : req.DefaultRoleCode.Trim().ToUpperInvariant());
                upd.Parameters.AddWithValue("@orgId", orgId);
                upd.Parameters.AddWithValue("@teamId", teamId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            if (req.MemberIds != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM core.TeamMembers WHERE TeamId=@teamId;";
                del.Parameters.AddWithValue("@teamId", teamId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var mid in req.MemberIds.Distinct())
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO core.TeamMembers(TeamId, MemberId)
                        SELECT @teamId, MemberId FROM core.OrganizationMembers WHERE OrgId=@orgId AND MemberId=@mid;
                        UPDATE core.OrganizationMembers SET PermissionVersion = PermissionVersion + 1 WHERE OrgId=@orgId AND MemberId=@mid;";
                    ins.Parameters.AddWithValue("@teamId", teamId);
                    ins.Parameters.AddWithValue("@orgId", orgId);
                    ins.Parameters.AddWithValue("@mid", mid);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            if (req.CompanyTaxCodes != null)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM core.TeamCompanies WHERE TeamId=@teamId;";
                del.Parameters.AddWithValue("@teamId", teamId);
                await del.ExecuteNonQueryAsync(ct);

                foreach (var code in req.CompanyTaxCodes.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"
                        INSERT INTO core.TeamCompanies(TeamId, CompanyId)
                        SELECT @teamId, CompanyId FROM core.Companies WHERE OrgId=@orgId AND TaxCode=@code AND IsActive=1;";
                    ins.Parameters.AddWithValue("@teamId", teamId);
                    ins.Parameters.AddWithValue("@orgId", orgId);
                    ins.Parameters.AddWithValue("@code", code);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            await InsertPermissionLogAsync(
                conn, orgId, null, actorSub, "UPDATE_TEAM", teamId.ToString(),
                $"Cập nhật nhóm: {req.MemberIds?.Count ?? 0} thành viên, {req.CompanyTaxCodes?.Count ?? 0} MST", ct, tx);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return (await GetTeamDetailAsync(orgId, teamId, ct))!;
    }

    public async Task<IReadOnlyList<OrgCompanySummaryDto>> GetOrgCompaniesAsync(Guid orgId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        var raw = new List<(Guid CompanyId, Guid OrgId, string TaxCode, string CompanyName, Guid? VaultId, string? VaultName, string? OwnerEmail, string? QuotaStatus, long? FreeBytes, int DocCount, long DocBytes)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT
                    c.CompanyId,
                    c.OrgId,
                    c.TaxCode,
                    c.CompanyName,
                    v.VaultId,
                    v.VaultName,
                    a.OwnerEmail,
                    a.QuotaStatus,
                    a.FreeBytes,
                    (SELECT COUNT(1) FROM storage.FileManifests f WHERE f.OrgId=c.OrgId AND f.CompanyTaxCode=c.TaxCode AND f.ArchiveRequestedAtUtc IS NULL) AS DocCount,
                    ISNULL((SELECT SUM(f.SizeBytes) FROM storage.FileManifests f WHERE f.OrgId=c.OrgId AND f.CompanyTaxCode=c.TaxCode AND f.ArchiveRequestedAtUtc IS NULL), 0) AS DocBytes
                FROM core.Companies c
                LEFT JOIN storage.CompanyVaults cv ON cv.OrgId=c.OrgId AND cv.CompanyTaxCode=c.TaxCode AND cv.Status=N'ACTIVE'
                LEFT JOIN storage.DriveVaults v ON v.OrgId=c.OrgId AND v.VaultId=cv.VaultId AND v.IsActive=1
                LEFT JOIN storage.DriveAccounts a ON a.OrgId=c.OrgId AND a.DriveAccountId=v.DriveAccountId AND a.IsActive=1
                WHERE c.OrgId=@orgId AND c.IsActive=1
                ORDER BY c.TaxCode ASC;";
            cmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                raw.Add((
                    rd.GetGuid(0), rd.GetGuid(1), rd.GetString(2), rd.GetString(3),
                    rd.IsDBNull(4) ? null : rd.GetGuid(4),
                    rd.IsDBNull(5) ? null : rd.GetString(5),
                    rd.IsDBNull(6) ? null : rd.GetString(6),
                    rd.IsDBNull(7) ? null : rd.GetString(7),
                    rd.IsDBNull(8) ? null : rd.GetInt64(8),
                    rd.GetInt32(9), rd.GetInt64(10)));
            }
        }

        var result = new List<OrgCompanySummaryDto>();
        foreach (var r in raw)
        {
            var teams = new List<string>();
            await using var tCmd = conn.CreateCommand();
            tCmd.CommandText = @"
                SELECT t.TeamName
                FROM core.TeamCompanies tc
                JOIN core.Teams t ON t.TeamId=tc.TeamId
                WHERE tc.CompanyId=@cid AND t.OrgId=@orgId
                ORDER BY t.TeamName;";
            tCmd.Parameters.AddWithValue("@cid", r.CompanyId);
            tCmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await tCmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) teams.Add(rd.GetString(0));

            result.Add(new OrgCompanySummaryDto(
                r.CompanyId, r.OrgId, r.TaxCode, r.CompanyName,
                r.VaultId, r.VaultName, r.OwnerEmail, r.QuotaStatus, r.FreeBytes,
                r.DocCount, r.DocBytes, teams));
        }
        return result;
    }

    public async Task<IReadOnlyList<DriveVaultSummaryDto>> GetDriveVaultsAsync(Guid orgId, CancellationToken ct = default, string? manager = null)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT v.VaultId, v.OrgId, v.DriveAccountId, v.VaultName, a.OwnerEmail, v.DriveRootFolderId,
                   a.StorageQuotaLimitBytes, a.StorageQuotaUsageBytes, a.FreeBytes, a.QuotaStatus, a.UpdatedAtUtc,
                   (SELECT COUNT(1) FROM storage.CompanyVaults cv WHERE cv.VaultId = v.VaultId AND cv.Status = N'ACTIVE') AS AssignedCount
            FROM storage.DriveVaults v
            INNER JOIN storage.DriveAccounts a ON a.DriveAccountId = v.DriveAccountId AND a.OrgId=v.OrgId AND a.IsActive=1
            WHERE v.OrgId = @orgId AND v.IsActive = 1
              AND (@manager IS NULL OR EXISTS (
                SELECT 1 FROM storage.VaultManagers vm JOIN core.OrganizationMembers m ON vm.MemberId=m.MemberId
                WHERE vm.VaultId=v.VaultId AND m.OrgId=v.OrgId AND m.GoogleSub=@manager))
            ORDER BY v.CreatedAtUtc ASC;";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@manager", (object?)manager ?? DBNull.Value);
        var list = new List<DriveVaultSummaryDto>();
        var raw = new List<(Guid VaultId, Guid OrgId, Guid AccId, string Name, string Email, string RootId, long? Limit, long Usage, long? Free, string Status, DateTime Updated, int Assigned)>();
        await using (var rd = await cmd.ExecuteReaderAsync(ct))
        {
            while (await rd.ReadAsync(ct))
            {
                raw.Add((
                    rd.GetGuid(0), rd.GetGuid(1), rd.GetGuid(2), rd.GetString(3), rd.GetString(4), rd.GetString(5),
                    rd.IsDBNull(6) ? null : rd.GetInt64(6), rd.GetInt64(7),
                    rd.IsDBNull(8) ? null : rd.GetInt64(8), rd.GetString(9), rd.GetDateTime(10), rd.GetInt32(11)));
            }
        }

        foreach (var r in raw)
        {
            var mgrs = new List<string>();
            await using var mCmd = conn.CreateCommand();
            mCmd.CommandText = @"
                SELECT m.Email
                FROM storage.VaultManagers vm
                INNER JOIN core.OrganizationMembers m ON m.MemberId = vm.MemberId
                WHERE vm.VaultId = @vaultId;";
            mCmd.Parameters.AddWithValue("@vaultId", r.VaultId);
            await using var rd = await mCmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) mgrs.Add(rd.GetString(0));

            list.Add(new DriveVaultSummaryDto(
                r.VaultId, r.OrgId, r.AccId, r.Name, r.Email, r.RootId,
                r.Limit, r.Usage, r.Free, r.Status, r.Assigned, mgrs,
                DateTime.SpecifyKind(r.Updated, DateTimeKind.Utc)));
        }

        return list;
    }

    public async Task<IReadOnlyList<CompanyPeriodLockDto>> GetPeriodLocksAsync(Guid orgId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT LockId, OrgId, CompanyTaxCode, LockBeforeDate, Reason, LockedBySub, LockedAtUtc
            FROM core.CompanyPeriodLocks
            WHERE OrgId = @orgId
            ORDER BY LockedAtUtc DESC;";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        var list = new List<CompanyPeriodLockDto>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            list.Add(new CompanyPeriodLockDto(
                rd.GetGuid(0), rd.GetGuid(1), rd.GetString(2),
                DateOnly.FromDateTime(rd.GetDateTime(3)),
                rd.IsDBNull(4) ? null : rd.GetString(4),
                rd.GetString(5), rd.GetDateTime(6)));
        }
        return list;
    }

    public async Task SetPeriodLockAsync(Guid orgId, SetPeriodLockRequest req, string actorSub, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            MERGE core.CompanyPeriodLocks AS tgt
            USING (SELECT @orgId AS OrgId, @taxCode AS CompanyTaxCode) AS src
            ON tgt.OrgId = src.OrgId AND tgt.CompanyTaxCode = src.CompanyTaxCode
            WHEN MATCHED THEN
                UPDATE SET LockBeforeDate = @lockDate, Reason = @reason, LockedBySub = @actor, LockedAtUtc = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (OrgId, CompanyTaxCode, LockBeforeDate, Reason, LockedBySub)
                VALUES (@orgId, @taxCode, @lockDate, @reason, @actor);";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@taxCode", req.CompanyTaxCode.Trim());
        cmd.Parameters.AddWithValue("@lockDate", req.LockBeforeDate.ToDateTime(TimeOnly.MinValue));
        cmd.Parameters.AddWithValue("@reason", (object?)req.Reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@actor", actorSub);
        await cmd.ExecuteNonQueryAsync(ct);

        await InsertPermissionLogAsync(conn, orgId, req.CompanyTaxCode.Trim(), actorSub, "SET_PERIOD_LOCK", req.CompanyTaxCode.Trim(), $"Khóa kỳ trước ngày {req.LockBeforeDate:yyyy-MM-dd}", ct);
    }

    public async Task<IReadOnlyList<IdentityAuditLogDto>> GetAuditLogsAsync(Guid orgId, string? sourceTable = null, int limit = 100, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT TOP (@limit) LogId, SourceTable, CompanyTaxCode, ActorSub, Action, TargetSub, Detail, CreatedAtUtc
            FROM (
                SELECT LogId, N'PermissionLogs' AS SourceTable, CompanyTaxCode, ActorSub, Action, TargetSub, Detail, CreatedAtUtc
                FROM audit.PermissionLogs WHERE OrgId = @orgId
                UNION ALL
                SELECT LogId, N'StorageLogs' AS SourceTable, CompanyTaxCode, ActorSub, Action, CAST(VaultId AS NVARCHAR(128)) AS TargetSub, Detail, CreatedAtUtc
                FROM audit.StorageLogs WHERE OrgId = @orgId
            ) x
            WHERE (@source IS NULL OR SourceTable = @source)
            ORDER BY CreatedAtUtc DESC;";
        cmd.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 500));
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@source", (object?)sourceTable ?? DBNull.Value);

        var list = new List<IdentityAuditLogDto>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            list.Add(new IdentityAuditLogDto(
                rd.GetGuid(0), rd.GetString(1),
                rd.IsDBNull(2) ? null : rd.GetString(2),
                rd.GetString(3), rd.GetString(4),
                rd.IsDBNull(5) ? null : rd.GetString(5),
                rd.IsDBNull(6) ? null : rd.GetString(6),
                rd.GetDateTime(7)));
        }
        return list;
    }

    public async Task DeleteMemberAsync(Guid orgId, Guid memberId, string actorSub, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        try
        {
            string? targetSub = null, targetEmail = null, targetRole = null, targetStatus = null;
            bool isSuperAdmin = false;
            await using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = """
                    SELECT GoogleSub, Email, PrimaryRoleCode, Status, IsSuperAdmin
                    FROM core.OrganizationMembers WITH(UPDLOCK, HOLDLOCK)
                    WHERE OrgId = @orgId AND MemberId = @memberId;
                    """;
                chk.Parameters.AddWithValue("@orgId", orgId);
                chk.Parameters.AddWithValue("@memberId", memberId);
                await using var rd = await chk.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct))
                    throw new KeyNotFoundException("Không tìm thấy tài khoản thành viên cần xóa.");
                targetSub = rd.GetString(0);
                targetEmail = rd.GetString(1);
                targetRole = rd.GetString(2);
                targetStatus = rd.GetString(3);
                isSuperAdmin = rd.GetBoolean(4);
            }

            if (isSuperAdmin)
                throw new InvalidOperationException("Không thể xóa tài khoản Super Admin.");
            if (string.Equals(targetSub, actorSub, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Không thể tự xóa tài khoản đang đăng nhập.");

            if (targetRole == IamRoleCodes.Owner && targetStatus == IamMemberStatuses.Active)
            {
                await using var ownerCnt = conn.CreateCommand();
                ownerCnt.Transaction = tx;
                ownerCnt.CommandText = """
                    SELECT COUNT(1) FROM core.OrganizationMembers WITH(UPDLOCK, HOLDLOCK)
                    WHERE OrgId = @orgId AND PrimaryRoleCode = N'OWNER' AND Status = N'ACTIVE' AND MemberId <> @memberId;
                    """;
                ownerCnt.Parameters.AddWithValue("@orgId", orgId);
                ownerCnt.Parameters.AddWithValue("@memberId", memberId);
                if (Convert.ToInt32(await ownerCnt.ExecuteScalarAsync(ct)) == 0)
                    throw new InvalidOperationException("Không thể xóa Chủ công ty đang hoạt động cuối cùng của tổ chức.");
            }

            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    UPDATE core.Teams SET LeadMemberId = NULL WHERE OrgId = @orgId AND LeadMemberId = @memberId;
                    DELETE FROM core.OrganizationMembers WHERE OrgId = @orgId AND MemberId = @memberId;
                    """;
                del.Parameters.AddWithValue("@orgId", orgId);
                del.Parameters.AddWithValue("@memberId", memberId);
                await del.ExecuteNonQueryAsync(ct);
            }

            await InsertPermissionLogAsync(
                conn, orgId, null, actorSub, "DELETE_MEMBER", targetSub,
                $"Xóa tài khoản thành viên {targetEmail} ({targetRole}/{targetStatus})", ct, tx);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task DeleteCompanyAsync(Guid orgId, string taxCode, string actorSub, CancellationToken ct = default)
    {
        var mst = (taxCode ?? "").Trim();
        if (string.IsNullOrWhiteSpace(mst))
            throw new KeyNotFoundException("Thiếu mã số thuế doanh nghiệp cần xóa.");

        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        try
        {
            string? companyName = null;
            await using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = """
                    SELECT CompanyName FROM core.Companies WITH(UPDLOCK, HOLDLOCK)
                    WHERE OrgId = @orgId AND TaxCode = @mst;
                    """;
                chk.Parameters.AddWithValue("@orgId", orgId);
                chk.Parameters.AddWithValue("@mst", mst);
                var obj = await chk.ExecuteScalarAsync(ct);
                if (obj == null || obj == DBNull.Value)
                    throw new KeyNotFoundException($"Không tìm thấy doanh nghiệp MST {mst} trong tổ chức.");
                companyName = Convert.ToString(obj);
            }

            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM iam.MemberCompanies
                    WHERE CompanyTaxCode = @mst
                      AND MemberId IN (SELECT MemberId FROM core.OrganizationMembers WHERE OrgId = @orgId);
                    DELETE FROM iam.PermissionOverrides
                    WHERE CompanyTaxCode = @mst
                      AND MemberId IN (SELECT MemberId FROM core.OrganizationMembers WHERE OrgId = @orgId);
                    DELETE FROM core.CompanyPeriodLocks WHERE OrgId = @orgId AND CompanyTaxCode = @mst;
                    DELETE FROM storage.CompanyVaults WHERE OrgId = @orgId AND CompanyTaxCode = @mst;
                    DELETE FROM storage.FileManifests WHERE OrgId = @orgId AND CompanyTaxCode = @mst;
                    DELETE FROM core.Companies WHERE OrgId = @orgId AND TaxCode = @mst;
                    """;
                del.Parameters.AddWithValue("@orgId", orgId);
                del.Parameters.AddWithValue("@mst", mst);
                await del.ExecuteNonQueryAsync(ct);
            }

            await InsertPermissionLogAsync(
                conn, orgId, mst, actorSub, "DELETE_COMPANY", mst,
                $"Xóa doanh nghiệp MST {mst} ({companyName}) khỏi tổ chức", ct, tx);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task DeleteDriveVaultAsync(Guid orgId, Guid vaultId, string actorSub, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        try
        {
            Guid accountId;
            string ownerEmail;
            await using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = """
                    SELECT v.DriveAccountId, a.OwnerEmail
                    FROM storage.DriveVaults v WITH(UPDLOCK, HOLDLOCK)
                    INNER JOIN storage.DriveAccounts a ON a.DriveAccountId = v.DriveAccountId AND a.OrgId = v.OrgId
                    WHERE v.OrgId = @orgId AND v.VaultId = @vaultId;
                    """;
                chk.Parameters.AddWithValue("@orgId", orgId);
                chk.Parameters.AddWithValue("@vaultId", vaultId);
                await using var rd = await chk.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct))
                    throw new KeyNotFoundException("Không tìm thấy kho Google Drive cần xóa.");
                accountId = rd.GetGuid(0);
                ownerEmail = rd.GetString(1);
            }

            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM storage.CompanyVaults WHERE OrgId = @orgId AND VaultId = @vaultId;
                    DELETE FROM storage.FileManifests WHERE OrgId = @orgId AND VaultId = @vaultId;
                    DELETE FROM storage.DriveVaults WHERE OrgId = @orgId AND VaultId = @vaultId;
                    IF NOT EXISTS (SELECT 1 FROM storage.DriveVaults WHERE OrgId = @orgId AND DriveAccountId = @accountId)
                    BEGIN
                        DELETE FROM storage.DriveAccounts WHERE OrgId = @orgId AND DriveAccountId = @accountId;
                    END
                    INSERT INTO audit.StorageLogs(OrgId, CompanyTaxCode, VaultId, ActorSub, Action, Detail)
                    VALUES(@orgId, NULL, @vaultId, @actor, 'DELETE_DRIVE_VAULT', CONCAT(N'Xóa tài khoản kho Google Drive ', @email));
                    """;
                del.Parameters.AddWithValue("@orgId", orgId);
                del.Parameters.AddWithValue("@vaultId", vaultId);
                del.Parameters.AddWithValue("@accountId", accountId);
                del.Parameters.AddWithValue("@actor", actorSub);
                del.Parameters.AddWithValue("@email", ownerEmail);
                await del.ExecuteNonQueryAsync(ct);
            }

            await InsertPermissionLogAsync(
                conn, orgId, null, actorSub, "DELETE_DRIVE_VAULT", vaultId.ToString(),
                $"Xóa tài khoản kho Google Drive {ownerEmail}", ct, tx);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private static async Task InsertPermissionLogAsync(
        SqlConnection conn,
        Guid orgId,
        string? taxCode,
        string actorSub,
        string action,
        string? targetSub,
        string? detail,
        CancellationToken ct,
        SqlTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT INTO audit.PermissionLogs (OrgId, CompanyTaxCode, ActorSub, Action, TargetSub, Detail)
            VALUES (@orgId, @taxCode, @actor, @action, @target, @detail);";
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@taxCode", (object?)taxCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@actor", actorSub);
        cmd.Parameters.AddWithValue("@action", action);
        cmd.Parameters.AddWithValue("@target", (object?)targetSub ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@detail", (object?)detail ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
