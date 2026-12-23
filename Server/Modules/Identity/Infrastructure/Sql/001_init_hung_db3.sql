-- ============================================================================
-- THL Accounting Assistant — Multi-tenant SaaS IAM & Drive Storage Schema
-- Target Database: SQL Server HUNG_DB3
-- Schemas: core, iam, storage, audit
-- Idempotent script (safe to run multiple times)
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'core')
    EXEC(N'CREATE SCHEMA [core]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'iam')
    EXEC(N'CREATE SCHEMA [iam]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'storage')
    EXEC(N'CREATE SCHEMA [storage]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'audit')
    EXEC(N'CREATE SCHEMA [audit]');
GO

-- ============================================================================
-- 1. SCHEMA: core (Users, Organizations, Members, Companies, Teams, PeriodLocks)
-- ============================================================================

IF OBJECT_ID(N'core.Users', N'U') IS NULL
BEGIN
    CREATE TABLE core.Users (
        UserId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_Users PRIMARY KEY DEFAULT NEWID(),
        GoogleSub       NVARCHAR(128)    NOT NULL,
        Email           NVARCHAR(256)    NOT NULL,
        DisplayName     NVARCHAR(256)    NOT NULL,
        PictureUrl      NVARCHAR(1024)   NULL,
        IsSuperAdmin    BIT              NOT NULL CONSTRAINT DF_core_Users_IsSuperAdmin DEFAULT (0),
        IsActive        BIT              NOT NULL CONSTRAINT DF_core_Users_IsActive DEFAULT (1),
        CreatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_core_Users_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
        LastLoginAtUtc  DATETIME2(3)     NULL,
        CONSTRAINT UQ_core_Users_GoogleSub UNIQUE (GoogleSub),
        CONSTRAINT UQ_core_Users_Email UNIQUE (Email)
    );
END;
GO

IF OBJECT_ID(N'core.Organizations', N'U') IS NULL
BEGIN
    CREATE TABLE core.Organizations (
        OrgId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_Organizations PRIMARY KEY DEFAULT NEWID(),
        OrgCode         NVARCHAR(64)     NOT NULL,
        OrgName         NVARCHAR(256)    NOT NULL,
        OrgType         NVARCHAR(32)     NOT NULL CONSTRAINT DF_core_Organizations_OrgType DEFAULT (N'ACCOUNTING_FIRM'), -- ACCOUNTING_FIRM | ENTERPRISE
        MaxSeats        INT              NOT NULL CONSTRAINT DF_core_Organizations_MaxSeats DEFAULT (50),
        IsActive        BIT              NOT NULL CONSTRAINT DF_core_Organizations_IsActive DEFAULT (1),
        CreatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_core_Organizations_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_core_Organizations_OrgCode UNIQUE (OrgCode)
    );
END;
GO

IF OBJECT_ID(N'core.OrganizationMembers', N'U') IS NULL
BEGIN
    CREATE TABLE core.OrganizationMembers (
        MemberId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_OrganizationMembers PRIMARY KEY DEFAULT NEWID(),
        OrgId             UNIQUEIDENTIFIER NOT NULL,
        UserId            UNIQUEIDENTIFIER NULL,
        GoogleSub         NVARCHAR(128)    NOT NULL,
        Email             NVARCHAR(256)    NOT NULL,
        DisplayName       NVARCHAR(256)    NOT NULL,
        PrimaryRoleCode   NVARCHAR(64)     NOT NULL CONSTRAINT DF_core_OrgMembers_Role DEFAULT (N'ACCOUNTANT'),
        Status            NVARCHAR(32)     NOT NULL CONSTRAINT DF_core_OrgMembers_Status DEFAULT (N'PENDING'), -- PENDING | ACTIVE | REVOKED
        PermissionVersion INT              NOT NULL CONSTRAINT DF_core_OrgMembers_PermVer DEFAULT (1),
        ExpiresAtUtc      DATETIME2(3)     NULL,
        ApprovedBySub     NVARCHAR(128)    NULL,
        RequestedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_core_OrgMembers_RequestedAt DEFAULT SYSUTCDATETIME(),
        ReviewedAtUtc     DATETIME2(3)     NULL,
        CONSTRAINT FK_core_OrgMembers_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT FK_core_OrgMembers_User FOREIGN KEY (UserId) REFERENCES core.Users(UserId),
        CONSTRAINT UQ_core_OrgMembers_Org_Sub UNIQUE (OrgId, GoogleSub)
    );
    CREATE INDEX IX_core_OrgMembers_Email ON core.OrganizationMembers(Email);
END;
GO

IF OBJECT_ID(N'core.Companies', N'U') IS NULL
BEGIN
    CREATE TABLE core.Companies (
        CompanyId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_Companies PRIMARY KEY DEFAULT NEWID(),
        OrgId           UNIQUEIDENTIFIER NOT NULL,
        TaxCode         NVARCHAR(32)     NOT NULL,
        CompanyName     NVARCHAR(512)    NOT NULL,
        IsActive        BIT              NOT NULL CONSTRAINT DF_core_Companies_IsActive DEFAULT (1),
        CreatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_core_Companies_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_core_Companies_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT UQ_core_Companies_Org_TaxCode UNIQUE (OrgId, TaxCode)
    );
END;
GO

IF OBJECT_ID(N'core.Teams', N'U') IS NULL
BEGIN
    CREATE TABLE core.Teams (
        TeamId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_Teams PRIMARY KEY DEFAULT NEWID(),
        OrgId           UNIQUEIDENTIFIER NOT NULL,
        TeamName        NVARCHAR(256)    NOT NULL,
        LeadMemberId    UNIQUEIDENTIFIER NULL,
        DefaultRoleCode NVARCHAR(64)     NOT NULL CONSTRAINT DF_core_Teams_DefaultRole DEFAULT (N'ACCOUNTANT'),
        CreatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_core_Teams_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_core_Teams_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT UQ_core_Teams_Org_Name UNIQUE (OrgId, TeamName)
    );
END;
GO

IF OBJECT_ID(N'core.TeamMembers', N'U') IS NULL
BEGIN
    CREATE TABLE core.TeamMembers (
        TeamId          UNIQUEIDENTIFIER NOT NULL,
        MemberId        UNIQUEIDENTIFIER NOT NULL,
        AssignedAtUtc   DATETIME2(3)     NOT NULL CONSTRAINT DF_core_TeamMembers_AssignedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_core_TeamMembers PRIMARY KEY (TeamId, MemberId),
        CONSTRAINT FK_core_TeamMembers_Team FOREIGN KEY (TeamId) REFERENCES core.Teams(TeamId) ON DELETE CASCADE,
        CONSTRAINT FK_core_TeamMembers_Member FOREIGN KEY (MemberId) REFERENCES core.OrganizationMembers(MemberId) ON DELETE CASCADE
    );
END;
GO

IF OBJECT_ID(N'core.TeamCompanies', N'U') IS NULL
BEGIN
    CREATE TABLE core.TeamCompanies (
        TeamId          UNIQUEIDENTIFIER NOT NULL,
        CompanyId       UNIQUEIDENTIFIER NOT NULL,
        AssignedAtUtc   DATETIME2(3)     NOT NULL CONSTRAINT DF_core_TeamCompanies_AssignedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_core_TeamCompanies PRIMARY KEY (TeamId, CompanyId),
        CONSTRAINT FK_core_TeamCompanies_Team FOREIGN KEY (TeamId) REFERENCES core.Teams(TeamId) ON DELETE CASCADE,
        CONSTRAINT FK_core_TeamCompanies_Company FOREIGN KEY (CompanyId) REFERENCES core.Companies(CompanyId) ON DELETE CASCADE
    );
END;
GO

IF OBJECT_ID(N'core.CompanyPeriodLocks', N'U') IS NULL
BEGIN
    CREATE TABLE core.CompanyPeriodLocks (
        LockId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_core_CompanyPeriodLocks PRIMARY KEY DEFAULT NEWID(),
        OrgId           UNIQUEIDENTIFIER NOT NULL,
        CompanyTaxCode  NVARCHAR(32)     NOT NULL,
        LockBeforeDate  DATE             NOT NULL,
        Reason          NVARCHAR(512)    NULL,
        LockedBySub     NVARCHAR(128)    NOT NULL,
        LockedAtUtc     DATETIME2(3)     NOT NULL CONSTRAINT DF_core_PeriodLocks_LockedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_core_PeriodLocks_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT UQ_core_PeriodLocks_Org_TaxCode UNIQUE (OrgId, CompanyTaxCode)
    );
END;
GO

-- ============================================================================
-- 2. SCHEMA: iam (Roles, Permissions, Overrides, MemberCompanies, Sessions)
-- ============================================================================

IF OBJECT_ID(N'iam.Roles', N'U') IS NULL
BEGIN
    CREATE TABLE iam.Roles (
        RoleCode        NVARCHAR(64)     NOT NULL CONSTRAINT PK_iam_Roles PRIMARY KEY,
        RoleName        NVARCHAR(128)    NOT NULL,
        Description     NVARCHAR(512)    NULL,
        IsSystem        BIT              NOT NULL CONSTRAINT DF_iam_Roles_IsSystem DEFAULT (1)
    );
END;
GO

IF OBJECT_ID(N'iam.Permissions', N'U') IS NULL
BEGIN
    CREATE TABLE iam.Permissions (
        PermissionCode  NVARCHAR(128)    NOT NULL CONSTRAINT PK_iam_Permissions PRIMARY KEY,
        ModuleCode      NVARCHAR(64)     NOT NULL,
        ActionCode      NVARCHAR(64)     NOT NULL,
        DisplayName     NVARCHAR(256)    NOT NULL
    );
END;
GO

IF OBJECT_ID(N'iam.RolePermissions', N'U') IS NULL
BEGIN
    CREATE TABLE iam.RolePermissions (
        RoleCode        NVARCHAR(64)     NOT NULL,
        PermissionCode  NVARCHAR(128)    NOT NULL,
        CONSTRAINT PK_iam_RolePermissions PRIMARY KEY (RoleCode, PermissionCode),
        CONSTRAINT FK_iam_RolePermissions_Role FOREIGN KEY (RoleCode) REFERENCES iam.Roles(RoleCode) ON DELETE CASCADE,
        CONSTRAINT FK_iam_RolePermissions_Perm FOREIGN KEY (PermissionCode) REFERENCES iam.Permissions(PermissionCode) ON DELETE CASCADE
    );
END;
GO

IF OBJECT_ID(N'iam.MemberCompanies', N'U') IS NULL
BEGIN
    CREATE TABLE iam.MemberCompanies (
        MemberId        UNIQUEIDENTIFIER NOT NULL,
        CompanyTaxCode  NVARCHAR(32)     NOT NULL,
        Effect          NVARCHAR(16)     NOT NULL CONSTRAINT DF_iam_MemberCompanies_Effect DEFAULT (N'ALLOW'), -- ALLOW | DENY
        ExpiresAtUtc    DATETIME2(3)     NULL,
        UpdatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_iam_MemberCompanies_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_iam_MemberCompanies PRIMARY KEY (MemberId, CompanyTaxCode),
        CONSTRAINT FK_iam_MemberCompanies_Member FOREIGN KEY (MemberId) REFERENCES core.OrganizationMembers(MemberId) ON DELETE CASCADE
    );
END;
GO

IF OBJECT_ID(N'iam.PermissionOverrides', N'U') IS NULL
BEGIN
    CREATE TABLE iam.PermissionOverrides (
        OverrideId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_iam_PermissionOverrides PRIMARY KEY DEFAULT NEWID(),
        MemberId        UNIQUEIDENTIFIER NOT NULL,
        CompanyTaxCode  NVARCHAR(32)     NULL, -- NULL = áp dụng toàn tổ chức cho thành viên
        PermissionCode  NVARCHAR(128)    NOT NULL,
        Effect          NVARCHAR(16)     NOT NULL CONSTRAINT DF_iam_PermOverrides_Effect DEFAULT (N'ALLOW'), -- ALLOW | DENY
        ExpiresAtUtc    DATETIME2(3)     NULL,
        UpdatedBySub    NVARCHAR(128)    NULL,
        UpdatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_iam_PermOverrides_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_iam_PermOverrides_Member FOREIGN KEY (MemberId) REFERENCES core.OrganizationMembers(MemberId) ON DELETE CASCADE,
        CONSTRAINT FK_iam_PermOverrides_Perm FOREIGN KEY (PermissionCode) REFERENCES iam.Permissions(PermissionCode) ON DELETE CASCADE
    );
    CREATE INDEX IX_iam_PermOverrides_Member ON iam.PermissionOverrides(MemberId, CompanyTaxCode);
END;
GO

IF OBJECT_ID(N'iam.Sessions', N'U') IS NULL
BEGIN
    CREATE TABLE iam.Sessions (
        SessionId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_iam_Sessions PRIMARY KEY DEFAULT NEWID(),
        UserId            UNIQUEIDENTIFIER NOT NULL,
        OrgId             UNIQUEIDENTIFIER NULL,
        PermissionVersion INT              NOT NULL CONSTRAINT DF_iam_Sessions_PermVer DEFAULT (1),
        IsRevoked         BIT              NOT NULL CONSTRAINT DF_iam_Sessions_IsRevoked DEFAULT (0),
        CreatedAtUtc      DATETIME2(3)     NOT NULL CONSTRAINT DF_iam_Sessions_CreatedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAtUtc      DATETIME2(3)     NOT NULL,
        CONSTRAINT FK_iam_Sessions_User FOREIGN KEY (UserId) REFERENCES core.Users(UserId) ON DELETE CASCADE
    );
END;
GO

-- ============================================================================
-- 3. SCHEMA: storage (DriveAccounts, DriveVaults, VaultManagers, CompanyVaults, FileManifests)
-- ============================================================================

IF OBJECT_ID(N'storage.DriveAccounts', N'U') IS NULL
BEGIN
    CREATE TABLE storage.DriveAccounts (
        DriveAccountId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_storage_DriveAccounts PRIMARY KEY DEFAULT NEWID(),
        OrgId                  UNIQUEIDENTIFIER NOT NULL,
        GoogleSub              NVARCHAR(128)    NOT NULL,
        OwnerEmail             NVARCHAR(256)    NOT NULL,
        DisplayName            NVARCHAR(256)    NULL,
        EncryptedRefreshToken  NVARCHAR(MAX)    NULL,
        StorageQuotaLimitBytes BIGINT           NULL,
        StorageQuotaUsageBytes BIGINT           NOT NULL CONSTRAINT DF_storage_DriveAcc_Usage DEFAULT (0),
        FreeBytes              BIGINT           NULL,
        QuotaStatus            NVARCHAR(64)     NOT NULL CONSTRAINT DF_storage_DriveAcc_Quota DEFAULT (N'SHARED_OR_UNLIMITED_UNVERIFIED'),
        IsActive               BIT              NOT NULL CONSTRAINT DF_storage_DriveAcc_IsActive DEFAULT (1),
        UpdatedAtUtc           DATETIME2(3)     NOT NULL CONSTRAINT DF_storage_DriveAcc_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_storage_DriveAccounts_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT UQ_storage_DriveAccounts_Org_Email UNIQUE (OrgId, OwnerEmail)
    );
END;
GO

IF OBJECT_ID(N'storage.DriveVaults', N'U') IS NULL
BEGIN
    CREATE TABLE storage.DriveVaults (
        VaultId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_storage_DriveVaults PRIMARY KEY DEFAULT NEWID(),
        OrgId             UNIQUEIDENTIFIER NOT NULL,
        DriveAccountId    UNIQUEIDENTIFIER NOT NULL,
        VaultName         NVARCHAR(256)    NOT NULL,
        DriveRootFolderId NVARCHAR(256)    NOT NULL,
        IsActive          BIT              NOT NULL CONSTRAINT DF_storage_DriveVaults_IsActive DEFAULT (1),
        CreatedAtUtc      DATETIME2(3)     NOT NULL CONSTRAINT DF_storage_DriveVaults_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_storage_DriveVaults_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT FK_storage_DriveVaults_Acc FOREIGN KEY (DriveAccountId) REFERENCES storage.DriveAccounts(DriveAccountId)
    );
END;
GO

IF OBJECT_ID(N'storage.VaultManagers', N'U') IS NULL
BEGIN
    CREATE TABLE storage.VaultManagers (
        VaultId        UNIQUEIDENTIFIER NOT NULL,
        MemberId       UNIQUEIDENTIFIER NOT NULL,
        AssignedBySub  NVARCHAR(128)    NULL,
        AssignedAtUtc  DATETIME2(3)     NOT NULL CONSTRAINT DF_storage_VaultManagers_AssignedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_storage_VaultManagers PRIMARY KEY (VaultId, MemberId),
        CONSTRAINT FK_storage_VaultManagers_Vault FOREIGN KEY (VaultId) REFERENCES storage.DriveVaults(VaultId) ON DELETE CASCADE,
        CONSTRAINT FK_storage_VaultManagers_Member FOREIGN KEY (MemberId) REFERENCES core.OrganizationMembers(MemberId) ON DELETE CASCADE
    );
END;
GO

IF OBJECT_ID(N'storage.CompanyVaults', N'U') IS NULL
BEGIN
    CREATE TABLE storage.CompanyVaults (
        CompanyVaultId    UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_storage_CompanyVaults PRIMARY KEY DEFAULT NEWID(),
        OrgId             UNIQUEIDENTIFIER NOT NULL,
        CompanyTaxCode    NVARCHAR(32)     NOT NULL,
        VaultId           UNIQUEIDENTIFIER NOT NULL,
        DriveRootFolderId NVARCHAR(256)    NOT NULL,
        Status            NVARCHAR(32)     NOT NULL CONSTRAINT DF_storage_CompanyVaults_Status DEFAULT (N'ACTIVE'), -- ACTIVE | MIGRATING | ARCHIVED
        MaxSeats          INT              NOT NULL CONSTRAINT DF_storage_CompanyVaults_MaxSeats DEFAULT (20),
        UpdatedAtUtc      DATETIME2(3)     NOT NULL CONSTRAINT DF_storage_CompanyVaults_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_storage_CompanyVaults_Org FOREIGN KEY (OrgId) REFERENCES core.Organizations(OrgId),
        CONSTRAINT FK_storage_CompanyVaults_Vault FOREIGN KEY (VaultId) REFERENCES storage.DriveVaults(VaultId),
        CONSTRAINT UQ_storage_CompanyVaults_Org_TaxCode UNIQUE (OrgId, CompanyTaxCode)
    );
END;
GO

IF OBJECT_ID(N'storage.FileManifests', N'U') IS NULL
BEGIN
    CREATE TABLE storage.FileManifests (
        ManifestId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_storage_FileManifests PRIMARY KEY DEFAULT NEWID(),
        OrgId           UNIQUEIDENTIFIER NOT NULL,
        CompanyTaxCode  NVARCHAR(32)     NOT NULL,
        VaultId         UNIQUEIDENTIFIER NOT NULL,
        DriveFileId     NVARCHAR(256)    NOT NULL,
        FileName        NVARCHAR(512)    NOT NULL,
        FolderCategory  NVARCHAR(64)     NOT NULL,
        SizeBytes       BIGINT           NOT NULL CONSTRAINT DF_storage_FileManifests_Size DEFAULT (0),
        Sha256Checksum  NVARCHAR(128)    NULL,
        UploadedBySub   NVARCHAR(128)    NULL,
        UploadedAtUtc   DATETIME2(3)     NOT NULL CONSTRAINT DF_storage_FileManifests_UploadedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_storage_FileManifests_Vault FOREIGN KEY (VaultId) REFERENCES storage.DriveVaults(VaultId)
    );
    CREATE INDEX IX_storage_FileManifests_Company ON storage.FileManifests(OrgId, CompanyTaxCode, FolderCategory);
END;
GO

-- A durable intent reserves the original manifest before any external move.
IF COL_LENGTH('storage.FileManifests','ArchiveRequestedAtUtc') IS NULL
    ALTER TABLE storage.FileManifests ADD
        ArchiveRequestedAtUtc DATETIME2(3) NULL,
        ArchivedAtUtc DATETIME2(3) NULL,
        ArchivedBySub NVARCHAR(128) NULL,
        ArchiveFolderId NVARCHAR(256) NULL,
        ArchiveOriginalParent NVARCHAR(256) NULL,
        ArchiveError NVARCHAR(64) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'storage.FileManifests') AND name='IX_storage_PendingArchive')
    CREATE INDEX IX_storage_PendingArchive ON storage.FileManifests(ArchiveRequestedAtUtc)
        WHERE ArchiveRequestedAtUtc IS NOT NULL AND ArchivedAtUtc IS NULL;
GO

-- ============================================================================
-- 4. SCHEMA: audit (LoginLogs, PermissionLogs, StorageLogs)
-- ============================================================================

IF OBJECT_ID(N'audit.LoginLogs', N'U') IS NULL
BEGIN
    CREATE TABLE audit.LoginLogs (
        LogId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_audit_LoginLogs PRIMARY KEY DEFAULT NEWID(),
        GoogleSub     NVARCHAR(128)    NULL,
        Email         NVARCHAR(256)    NULL,
        IpAddress     NVARCHAR(64)     NULL,
        UserAgent     NVARCHAR(512)    NULL,
        Outcome       NVARCHAR(64)     NOT NULL,
        Detail        NVARCHAR(1024)   NULL,
        CreatedAtUtc  DATETIME2(3)     NOT NULL CONSTRAINT DF_audit_LoginLogs_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'audit.PermissionLogs', N'U') IS NULL
BEGIN
    CREATE TABLE audit.PermissionLogs (
        LogId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_audit_PermissionLogs PRIMARY KEY DEFAULT NEWID(),
        OrgId          UNIQUEIDENTIFIER NULL,
        CompanyTaxCode NVARCHAR(32)     NULL,
        ActorSub       NVARCHAR(128)    NOT NULL,
        Action         NVARCHAR(64)     NOT NULL,
        TargetSub      NVARCHAR(128)    NULL,
        Detail         NVARCHAR(1024)   NULL,
        CreatedAtUtc   DATETIME2(3)     NOT NULL CONSTRAINT DF_audit_PermissionLogs_CreatedAt DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_audit_PermissionLogs_Created ON audit.PermissionLogs(CreatedAtUtc DESC);
END;
GO

IF OBJECT_ID(N'audit.StorageLogs', N'U') IS NULL
BEGIN
    CREATE TABLE audit.StorageLogs (
        LogId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_audit_StorageLogs PRIMARY KEY DEFAULT NEWID(),
        OrgId          UNIQUEIDENTIFIER NULL,
        CompanyTaxCode NVARCHAR(32)     NULL,
        VaultId        UNIQUEIDENTIFIER NULL,
        ActorSub       NVARCHAR(128)    NOT NULL,
        Action         NVARCHAR(64)     NOT NULL,
        Detail         NVARCHAR(1024)   NULL,
        CreatedAtUtc   DATETIME2(3)     NOT NULL CONSTRAINT DF_audit_StorageLogs_CreatedAt DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_audit_StorageLogs_Created ON audit.StorageLogs(CreatedAtUtc DESC);
END;
GO

-- ============================================================================
-- 5. SEED DEFAULT ROLES, PERMISSIONS & DEFAULT ORGANIZATION (THL)
-- ============================================================================

MERGE iam.Roles AS tgt
USING (VALUES
    (N'OWNER',            N'Chủ công ty',          N'Toàn quyền tổ chức, duyệt thành viên, phân quyền và quản lý Drive', 1),
    (N'CHIEF_ACCOUNTANT', N'Kế toán trưởng',       N'Quản lý nhóm kế toán, khóa kỳ kế toán, duyệt nghiệp vụ và xem báo cáo', 1),
    (N'ACCOUNTANT',       N'Kế toán viên',         N'Thực hiện nghiệp vụ Hóa đơn, Tờ khai, GNT, Ngân hàng theo phân quyền', 1),
    (N'DRIVE_MANAGER',    N'Quản lý Drive',        N'Quản lý tài khoản Google Drive, dung lượng 10GB và phân bổ kho lưu trữ', 1),
    (N'VIEWER',           N'Người xem / Kiểm toán',N'Chỉ xem và tra cứu dữ liệu được cấp phép', 1),
    (N'CLIENT_GUEST',     N'Khách hàng doanh nghiệp', N'Cổng tra cứu chỉ đọc cho 1 MST của khách hàng', 1)
) AS src(RoleCode, RoleName, Description, IsSystem)
ON tgt.RoleCode = src.RoleCode
WHEN NOT MATCHED THEN
    INSERT (RoleCode, RoleName, Description, IsSystem) VALUES (src.RoleCode, src.RoleName, src.Description, src.IsSystem);
GO

MERGE iam.Permissions AS tgt
USING (VALUES
    (N'EINVOICE:VIEW',   N'EINVOICE', N'VIEW',   N'Hóa đơn điện tử - Xem'),
    (N'EINVOICE:CREATE', N'EINVOICE', N'CREATE', N'Hóa đơn điện tử - Thêm'),
    (N'EINVOICE:EDIT',   N'EINVOICE', N'EDIT',   N'Hóa đơn điện tử - Sửa'),
    (N'EINVOICE:DELETE', N'EINVOICE', N'DELETE', N'Hóa đơn điện tử - Xóa'),
    (N'EINVOICE:EXPORT', N'EINVOICE', N'EXPORT', N'Hóa đơn điện tử - Xuất'),
    (N'EINVOICE:SYNC',   N'EINVOICE', N'SYNC',   N'Hóa đơn điện tử - Đồng bộ GDT'),
    (N'ETAX:VIEW',       N'ETAX',     N'VIEW',   N'Tờ khai thuế - Xem'),
    (N'ETAX:EXPORT',     N'ETAX',     N'EXPORT', N'Tờ khai thuế - Xuất'),
    (N'ETAX:SYNC',       N'ETAX',     N'SYNC',   N'Tờ khai thuế - Đồng bộ'),
    (N'GNT:VIEW',        N'GNT',      N'VIEW',   N'Giấy nộp tiền - Xem'),
    (N'GNT:EXPORT',      N'GNT',      N'EXPORT', N'Giấy nộp tiền - Xuất'),
    (N'GNT:SYNC',        N'GNT',      N'SYNC',   N'Giấy nộp tiền - Đồng bộ'),
    (N'BANK:VIEW',       N'BANK',     N'VIEW',   N'Ngân hàng - Xem'),
    (N'BANK:CREATE',     N'BANK',     N'CREATE', N'Ngân hàng - Thêm'),
    (N'BANK:EDIT',       N'BANK',     N'EDIT',   N'Ngân hàng - Sửa'),
    (N'BANK:EXPORT',     N'BANK',     N'EXPORT', N'Ngân hàng - Xuất'),
    (N'AMIS:VIEW',       N'AMIS',     N'VIEW',   N'MISA AMIS - Xem'),
    (N'AMIS:SYNC',       N'AMIS',     N'SYNC',   N'MISA AMIS - Đồng bộ'),
    (N'REPORT:VIEW',     N'REPORT',   N'VIEW',   N'Báo cáo - Xem'),
    (N'REPORT:EXPORT',   N'REPORT',   N'EXPORT', N'Báo cáo - Xuất'),
    (N'RISK:VIEW',       N'RISK',     N'VIEW',   N'Kiểm soát rủi ro - Xem'),
    (N'DRIVE:MANAGE',    N'DRIVE',    N'MANAGE', N'Kho Drive - Quản lý tài khoản & dung lượng'),
    (N'DRIVE:READ',      N'DRIVE',    N'READ',   N'Kho Drive - Xem & tải file'),
    (N'DRIVE:WRITE',     N'DRIVE',    N'WRITE',  N'Kho Drive - Tải tệp lên'),
    (N'IAM:MANAGE',      N'IAM',      N'MANAGE', N'Quản trị - Duyệt thành viên & phân quyền'),
    (N'PERIOD:LOCK',     N'PERIOD',   N'LOCK',   N'Kế toán - Khóa / Mở khóa kỳ kế toán'),
    (N'SECRET:MANAGE',   N'SECRET',   N'MANAGE', N'Bảo mật - Quản lý mật khẩu cổng Thuế/MISA')
) AS src(PermissionCode, ModuleCode, ActionCode, DisplayName)
ON tgt.PermissionCode = src.PermissionCode
WHEN MATCHED AND tgt.PermissionCode=N'DRIVE:WRITE' AND tgt.DisplayName=N'Kho Drive - Tải lên & xóa file' THEN
    UPDATE SET DisplayName=src.DisplayName
WHEN NOT MATCHED THEN
    INSERT (PermissionCode, ModuleCode, ActionCode, DisplayName) VALUES (src.PermissionCode, src.ModuleCode, src.ActionCode, src.DisplayName);
GO

IF NOT EXISTS (SELECT 1 FROM core.Organizations WHERE OrgCode = N'THL')
BEGIN
    INSERT INTO core.Organizations (OrgCode, OrgName, OrgType, MaxSeats)
    VALUES (N'THL', N'THL Consulting', N'ACCOUNTING_FIRM', 100);
END;
GO

IF COL_LENGTH('core.OrganizationMembers','IsSuperAdmin') IS NULL
    ALTER TABLE core.OrganizationMembers ADD IsSuperAdmin bit NOT NULL DEFAULT 0;
IF COL_LENGTH('core.OrganizationMembers','AllClientCompanies') IS NULL
    ALTER TABLE core.OrganizationMembers ADD AllClientCompanies bit NOT NULL DEFAULT 0;
GO
