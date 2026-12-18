-- ============================================================================
-- THL Accounting Assistant — Server Master Schema & Module Blueprint Database
-- Target Database: SQL Server HUNG_DB4 (main(server))
-- Role:
--   1. Lưu trữ danh mục phân hệ (meta.Modules), kịch bản nâng cấp PostgreSQL
--      cho PGlite máy khách (meta.ClientSchemaMigrations), danh mục bảng/cột
--      chuẩn (meta.SchemaTableCatalog, meta.SchemaColumnCatalog) và luồng đồng
--      bộ (meta.SyncStreamCatalog).
--   2. Lưu trữ cấu trúc bảng gốc (canonical blueprint) của toàn bộ 7 phân hệ
--      theo ADR-001: core, etax, bank, amis, audit, cflow, portal.
--   3. Khi bảng/cột mới hoặc migration mới được cập nhật tại HUNG_DB4, Server
--      tự động tăng X-Schema-Version và phát tín hiệu để mọi máy khách tự nâng
--      cấp cấu trúc DB PGlite cục bộ ở ổ C: mà không mất dữ liệu cũ.
-- Idempotent script (an toàn khi chạy lại nhiều lần).
-- ============================================================================

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'meta')   EXEC(N'CREATE SCHEMA [meta]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'core')   EXEC(N'CREATE SCHEMA [core]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'etax')   EXEC(N'CREATE SCHEMA [etax]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'bank')   EXEC(N'CREATE SCHEMA [bank]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'amis')   EXEC(N'CREATE SCHEMA [amis]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'audit')  EXEC(N'CREATE SCHEMA [audit]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'cflow')  EXEC(N'CREATE SCHEMA [cflow]');
GO
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'portal') EXEC(N'CREATE SCHEMA [portal]');
GO

-- ============================================================================
-- 1. SCHEMA: meta (Master Schema Registry & Version Control)
-- ============================================================================

IF OBJECT_ID(N'meta.SystemState', N'U') IS NULL
BEGIN
    CREATE TABLE meta.SystemState (
        MasterKey        NVARCHAR(32)  NOT NULL CONSTRAINT PK_meta_SystemState PRIMARY KEY,
        MasterDbName     NVARCHAR(128) NOT NULL CONSTRAINT DF_meta_SystemState_Db DEFAULT (N'HUNG_DB4'),
        DbSchemaVersion  INT           NOT NULL CONSTRAINT DF_meta_SystemState_SchemaVer DEFAULT (1),
        RuleVersion      INT           NOT NULL CONSTRAINT DF_meta_SystemState_RuleVer DEFAULT (1),
        UpdatedAtUtc     DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_SystemState_Updated DEFAULT SYSUTCDATETIME(),
        UpdatedBy        NVARCHAR(128) NOT NULL CONSTRAINT DF_meta_SystemState_By DEFAULT (N'SYSTEM'),
        Notes            NVARCHAR(512) NULL
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM meta.SystemState WHERE MasterKey = N'MAIN')
BEGIN
    INSERT INTO meta.SystemState (MasterKey, MasterDbName, DbSchemaVersion, RuleVersion, Notes)
    VALUES (N'MAIN', DB_NAME(), 4, 1, N'Bản main(server) quản lý cấu trúc đa phân hệ và kịch bản nâng cấp PGlite máy khách');
END;
GO

IF OBJECT_ID(N'meta.Modules', N'U') IS NULL
BEGIN
    CREATE TABLE meta.Modules (
        ModuleId                    NVARCHAR(32)  NOT NULL CONSTRAINT PK_meta_Modules PRIMARY KEY,
        SchemaName                  NVARCHAR(32)  NOT NULL,
        DisplayName                 NVARCHAR(256) NOT NULL,
        ModuleVersion               NVARCHAR(32)  NOT NULL CONSTRAINT DF_meta_Modules_Ver DEFAULT (N'2.0.0'),
        RequiredClientSchemaVersion INT           NOT NULL CONSTRAINT DF_meta_Modules_ReqVer DEFAULT (1),
        CapabilitiesJson            NVARCHAR(MAX) NOT NULL CONSTRAINT DF_meta_Modules_Cap DEFAULT (N'[]'),
        IsEnabled                   BIT           NOT NULL CONSTRAINT DF_meta_Modules_Enabled DEFAULT (1),
        SortOrder                   INT           NOT NULL CONSTRAINT DF_meta_Modules_Sort DEFAULT (100),
        UpdatedAtUtc                DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_Modules_Updated DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'meta.ClientSchemaMigrations', N'U') IS NULL
BEGIN
    CREATE TABLE meta.ClientSchemaMigrations (
        Version          INT           NOT NULL CONSTRAINT PK_meta_ClientSchemaMigrations PRIMARY KEY,
        ModuleId         NVARCHAR(32)  NOT NULL,
        MigrationName    NVARCHAR(128) NOT NULL,
        Description      NVARCHAR(512) NULL,
        PostgresSql      NVARCHAR(MAX) NOT NULL,
        ChecksumSha256   NVARCHAR(64)  NOT NULL,
        Origin           NVARCHAR(32)  NOT NULL CONSTRAINT DF_meta_Migrations_Origin DEFAULT (N'CODE_SEED'), -- CODE_SEED | MASTER_DIFF | ADMIN_SQL
        IsActive         BIT           NOT NULL CONSTRAINT DF_meta_Migrations_Active DEFAULT (1),
        CreatedAtUtc     DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_Migrations_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc     DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_Migrations_Updated DEFAULT SYSUTCDATETIME(),
        CreatedBy        NVARCHAR(128) NOT NULL CONSTRAINT DF_meta_Migrations_By DEFAULT (N'SYSTEM'),
        CONSTRAINT UQ_meta_ClientSchemaMigrations_Name UNIQUE (MigrationName)
    );
END;
GO

IF OBJECT_ID(N'meta.SchemaTableCatalog', N'U') IS NULL
BEGIN
    CREATE TABLE meta.SchemaTableCatalog (
        SchemaName          NVARCHAR(32)  NOT NULL,
        TableName           NVARCHAR(128) NOT NULL,
        ModuleId            NVARCHAR(32)  NOT NULL,
        IntroducedInVersion INT           NOT NULL CONSTRAINT DF_meta_TableCatalog_Ver DEFAULT (1),
        PrimaryKeyColumns   NVARCHAR(256) NOT NULL,
        Purpose             NVARCHAR(512) NOT NULL,
        IsExtensible        BIT           NOT NULL CONSTRAINT DF_meta_TableCatalog_Ext DEFAULT (1),
        UpdatedAtUtc        DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_TableCatalog_Updated DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_meta_SchemaTableCatalog PRIMARY KEY (SchemaName, TableName)
    );
END;
GO

IF OBJECT_ID(N'meta.SchemaColumnCatalog', N'U') IS NULL
BEGIN
    CREATE TABLE meta.SchemaColumnCatalog (
        SchemaName          NVARCHAR(32)  NOT NULL,
        TableName           NVARCHAR(128) NOT NULL,
        ColumnName          NVARCHAR(128) NOT NULL,
        PostgresType        NVARCHAR(128) NOT NULL,
        IsNullable          BIT           NOT NULL CONSTRAINT DF_meta_ColCatalog_Null DEFAULT (1),
        IntroducedInVersion INT           NOT NULL CONSTRAINT DF_meta_ColCatalog_Ver DEFAULT (1),
        SyncedAtUtc         DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_ColCatalog_Synced DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_meta_SchemaColumnCatalog PRIMARY KEY (SchemaName, TableName, ColumnName)
    );
END;
GO

IF OBJECT_ID(N'meta.SyncStreamCatalog', N'U') IS NULL
BEGIN
    CREATE TABLE meta.SyncStreamCatalog (
        StreamKey          NVARCHAR(64)  NOT NULL CONSTRAINT PK_meta_SyncStreamCatalog PRIMARY KEY,
        ModuleId           NVARCHAR(32)  NOT NULL,
        TargetSchema       NVARCHAR(32)  NOT NULL,
        TargetTable        NVARCHAR(128) NOT NULL,
        RequiredPermission NVARCHAR(64)  NOT NULL,
        MinSchemaVersion   INT           NOT NULL CONSTRAINT DF_meta_SyncStream_Ver DEFAULT (2),
        IsActive           BIT           NOT NULL CONSTRAINT DF_meta_SyncStream_Active DEFAULT (1),
        Description        NVARCHAR(512) NOT NULL,
        UpdatedAtUtc       DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_SyncStream_Updated DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'meta.ClientNodeTelemetry', N'U') IS NULL
BEGIN
    CREATE TABLE meta.ClientNodeTelemetry (
        CompanyTaxCode      NVARCHAR(32)  NOT NULL,
        ActorKey            NVARCHAR(128) NOT NULL,
        ClientSchemaVersion INT           NOT NULL,
        LastSequence        BIGINT        NOT NULL CONSTRAINT DF_meta_Telemetry_Seq DEFAULT (0),
        ReportedAtUtc       DATETIME2(3)  NOT NULL CONSTRAINT DF_meta_Telemetry_At DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_meta_ClientNodeTelemetry PRIMARY KEY (CompanyTaxCode, ActorKey)
    );
END;
GO

-- ============================================================================
-- 2. SCHEMA: core (Hồ sơ công ty, Trạng thái phân hệ, Watermark & Kho tác vụ mở rộng)
-- ============================================================================

IF OBJECT_ID(N'core.company_profiles', N'U') IS NULL
BEGIN
    CREATE TABLE core.company_profiles (
        company_tax_code        NVARCHAR(32)   NOT NULL CONSTRAINT PK_core_company_profiles PRIMARY KEY,
        company_name            NVARCHAR(512)  NOT NULL DEFAULT (N''),
        short_name              NVARCHAR(256)  NOT NULL DEFAULT (N''),
        company_type            NVARCHAR(32)   NOT NULL DEFAULT (N'DN'),
        accounting_regime       NVARCHAR(32)   NOT NULL DEFAULT (N'TT200'),
        base_currency           NVARCHAR(16)   NOT NULL DEFAULT (N'VND'),
        fiscal_year_start_month INT            NOT NULL DEFAULT (1),
        address                 NVARCHAR(1024) NOT NULL DEFAULT (N''),
        tax_authority_name      NVARCHAR(256)  NOT NULL DEFAULT (N''),
        drive_vault_id          NVARCHAR(128)  NULL,
        extra_json              NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type             NVARCHAR(32)   NOT NULL DEFAULT (N'SYSTEM'),
        created_at              DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at              DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'core.module_states', N'U') IS NULL
BEGIN
    CREATE TABLE core.module_states (
        module_id          NVARCHAR(32)  NOT NULL,
        company_tax_code   NVARCHAR(32)  NOT NULL,
        schema_version     INT           NOT NULL DEFAULT (4),
        is_enabled         BIT           NOT NULL DEFAULT (1),
        row_count          INT           NOT NULL DEFAULT (0),
        last_synced_at_utc DATETIME2(3)  NULL,
        config_json        NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        updated_at         DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_core_module_states PRIMARY KEY (module_id, company_tax_code)
    );
END;
GO

IF OBJECT_ID(N'core.sync_watermarks', N'U') IS NULL
BEGIN
    CREATE TABLE core.sync_watermarks (
        module_id        NVARCHAR(32)  NOT NULL,
        stream_key       NVARCHAR(64)  NOT NULL,
        company_tax_code NVARCHAR(32)  NOT NULL,
        revision         NVARCHAR(128) NOT NULL DEFAULT (N''),
        last_sequence    BIGINT        NOT NULL DEFAULT (0),
        row_count        INT           NOT NULL DEFAULT (0),
        synced_at_utc    DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_core_sync_watermarks PRIMARY KEY (module_id, stream_key, company_tax_code)
    );
END;
GO

IF OBJECT_ID(N'core.task_workspaces', N'U') IS NULL
BEGIN
    CREATE TABLE core.task_workspaces (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_core_task_workspaces PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        module_id        NVARCHAR(32)  NOT NULL,
        task_code        NVARCHAR(64)  NOT NULL,
        title            NVARCHAR(512) NOT NULL DEFAULT (N''),
        period_key       NVARCHAR(32)  NOT NULL DEFAULT (N''),
        status           NVARCHAR(32)  NOT NULL DEFAULT (N'DRAFT'),
        payload_json     NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        result_json      NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        created_by       NVARCHAR(256) NOT NULL DEFAULT (N''),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'USER'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 3. SCHEMA: etax (Đầy đủ 100% bảng và cột Hóa đơn, Dòng hàng, Tờ khai, Thông báo,
--                  Đính kèm, Giấy nộp tiền, Nhà cung cấp, Lịch sử & Lịch đồng bộ)
-- ============================================================================

IF OBJECT_ID(N'etax.invoice_relation_groups', N'U') IS NULL
BEGIN
    CREATE TABLE etax.invoice_relation_groups (
        id               NVARCHAR(64) NOT NULL CONSTRAINT PK_etax_invoice_relation_groups PRIMARY KEY,
        company_tax_code NVARCHAR(32) NOT NULL,
        root_invoice_id  NVARCHAR(64) NULL,
        group_type       NVARCHAR(32) NOT NULL DEFAULT (N'REPLACEMENT_OR_ADJUSTMENT'),
        invoice_count    INT          NOT NULL DEFAULT (0),
        source_type      NVARCHAR(32) NOT NULL DEFAULT (N'GDT_API'),
        created_at       DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.invoices', N'U') IS NULL
BEGIN
    CREATE TABLE etax.invoices (
        id                       NVARCHAR(64)   NOT NULL CONSTRAINT PK_etax_invoices PRIMARY KEY,
        company_tax_code         NVARCHAR(32)   NOT NULL,
        direction                NVARCHAR(16)   NOT NULL,
        khmshdon                 NVARCHAR(16)   NOT NULL DEFAULT (N''),
        khhdon                   NVARCHAR(32)   NOT NULL DEFAULT (N''),
        shdon                    INT            NOT NULL DEFAULT (0),
        invoice_date             DATE           NULL,
        tdlap                    DATETIME2(3)   NOT NULL,
        nky                      NVARCHAR(64)   NULL,
        mhdon                    NVARCHAR(128)  NULL,
        cqt                      NVARCHAR(64)   NULL,
        cqtcks                   NVARCHAR(MAX)  NULL,
        ladhddt                  INT            NULL,
        counterparty_tax_code    NVARCHAR(32)   NOT NULL DEFAULT (N''),
        counterparty_name        NVARCHAR(512)  NOT NULL DEFAULT (N''),
        seller_tax_code          NVARCHAR(32)   NOT NULL DEFAULT (N''),
        seller_name              NVARCHAR(512)  NOT NULL DEFAULT (N''),
        seller_address           NVARCHAR(1024) NOT NULL DEFAULT (N''),
        seller_bank_account      NVARCHAR(128)  NOT NULL DEFAULT (N''),
        seller_bank_name         NVARCHAR(256)  NOT NULL DEFAULT (N''),
        seller_phone             NVARCHAR(64)   NOT NULL DEFAULT (N''),
        seller_website           NVARCHAR(256)  NOT NULL DEFAULT (N''),
        buyer_tax_code           NVARCHAR(32)   NOT NULL DEFAULT (N''),
        buyer_name               NVARCHAR(512)  NOT NULL DEFAULT (N''),
        buyer_contact_name       NVARCHAR(256)  NOT NULL DEFAULT (N''),
        buyer_address            NVARCHAR(1024) NOT NULL DEFAULT (N''),
        buyer_bank_account       NVARCHAR(128)  NOT NULL DEFAULT (N''),
        buyer_cccd               NVARCHAR(64)   NOT NULL DEFAULT (N''),
        amount_before_tax        DECIMAL(18,2)  NOT NULL DEFAULT (0),
        tax_amount               DECIMAL(18,2)  NOT NULL DEFAULT (0),
        discount_amount          DECIMAL(18,2)  NOT NULL DEFAULT (0),
        fee_amount               DECIMAL(18,2)  NOT NULL DEFAULT (0),
        total_amount             DECIMAL(18,2)  NOT NULL DEFAULT (0),
        total_amount_words       NVARCHAR(512)  NOT NULL DEFAULT (N''),
        payment_method           NVARCHAR(128)  NOT NULL DEFAULT (N''),
        currency_code            NVARCHAR(16)   NOT NULL DEFAULT (N'VND'),
        exchange_rate            DECIMAL(18,4)  NOT NULL DEFAULT (1),
        invoice_status           NVARCHAR(64)   NOT NULL DEFAULT (N''),
        tthai                    INT            NOT NULL DEFAULT (1),
        ttxly                    INT            NOT NULL DEFAULT (5),
        tchat                    INT            NOT NULL DEFAULT (1),
        orig_template_code       NVARCHAR(32)   NULL,
        orig_symbol              NVARCHAR(32)   NULL,
        orig_invoice_no          INT            NULL,
        relative_group_id        NVARCHAR(64)   NULL,
        relative_invoices_json   NVARCHAR(MAX)  NOT NULL DEFAULT (N'[]'),
        tra_cuu_url              NVARCHAR(512)  NULL,
        tra_cuu_key              NVARCHAR(256)  NULL,
        ngcnhat                  NVARCHAR(128)  NULL,
        file_name                NVARCHAR(256)  NULL,
        folder_url               NVARCHAR(512)  NULL,
        supplier_tax_status      NVARCHAR(256)  NOT NULL DEFAULT (N''),
        is_tu_choi_ke_khai       BIT            NOT NULL DEFAULT (0),
        is_khong_du_dk_khau_tru  BIT            NOT NULL DEFAULT (0),
        is_not_for_declaration   BIT            NOT NULL DEFAULT (0),
        is_error_invoice         BIT            NOT NULL DEFAULT (0),
        notes                    NVARCHAR(1024) NULL,
        declared_period          NVARCHAR(32)   NULL,
        drive_xml_file_id        NVARCHAR(128)  NULL,
        drive_pdf_file_id        NVARCHAR(128)  NULL,
        local_relative_path      NVARCHAR(512)  NULL,
        source_type              NVARCHAR(32)   NOT NULL DEFAULT (N'GDT_API'),
        created_at               DATETIME2(3)   NULL,
        updated_at               DATETIME2(3)   NULL,
        metadata_json            NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        synced_at_utc            DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.invoice_items', N'U') IS NULL
BEGIN
    CREATE TABLE etax.invoice_items (
        line_id             NVARCHAR(96)   NOT NULL CONSTRAINT PK_etax_invoice_items PRIMARY KEY,
        invoice_id          NVARCHAR(64)   NOT NULL,
        company_tax_code    NVARCHAR(32)   NOT NULL,
        line_number         INT            NOT NULL DEFAULT (1),
        tchat               INT            NOT NULL DEFAULT (1),
        item_code           NVARCHAR(128)  NOT NULL DEFAULT (N''),
        item_name           NVARCHAR(1024) NOT NULL DEFAULT (N''),
        unit_name           NVARCHAR(128)  NOT NULL DEFAULT (N''),
        quantity            DECIMAL(18,4)  NOT NULL DEFAULT (0),
        unit_price          DECIMAL(18,4)  NOT NULL DEFAULT (0),
        discount_rate       DECIMAL(18,4)  NOT NULL DEFAULT (0),
        discount_amount     DECIMAL(18,2)  NOT NULL DEFAULT (0),
        line_amount         DECIMAL(18,2)  NOT NULL DEFAULT (0),
        vat_rate_text       NVARCHAR(32)   NOT NULL DEFAULT (N''),
        vat_rate_num        DECIMAL(18,4)  NULL,
        vat_amount          DECIMAL(18,2)  NOT NULL DEFAULT (0),
        currency_code       NVARCHAR(16)   NOT NULL DEFAULT (N'VND'),
        exchange_rate       DECIMAL(18,4)  NOT NULL DEFAULT (1),
        sort_order          INT            NULL,
        extra_fields_json   NVARCHAR(MAX)  NOT NULL DEFAULT (N'[]'),
        special_fields_json NVARCHAR(MAX)  NOT NULL DEFAULT (N'[]'),
        source_type         NVARCHAR(32)   NOT NULL DEFAULT (N'GDT_API'),
        created_at          DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at          DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.tax_declarations', N'U') IS NULL
BEGIN
    CREATE TABLE etax.tax_declarations (
        id                 NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_tax_declarations PRIMARY KEY,
        company_tax_code   NVARCHAR(32)  NOT NULL,
        to_khai_id         NVARCHAR(128) NOT NULL DEFAULT (N''),
        user_name          NVARCHAR(64)  NOT NULL DEFAULT (N''),
        source             NVARCHAR(32)  NOT NULL DEFAULT (N'DICH_VU_CONG'),
        ten_tthc           NVARCHAR(512) NOT NULL DEFAULT (N''),
        ma_giao_dich       NVARCHAR(128) NOT NULL DEFAULT (N''),
        to_khai            NVARCHAR(512) NOT NULL DEFAULT (N''),
        ky_tinh_thue       NVARCHAR(64)  NOT NULL DEFAULT (N''),
        loai_to_khai       NVARCHAR(64)  NOT NULL DEFAULT (N''),
        lan_nop            NVARCHAR(32)  NOT NULL DEFAULT (N''),
        lan_bo_sung        NVARCHAR(32)  NOT NULL DEFAULT (N''),
        filing_date        DATE          NULL,
        ngay_nop           DATETIME2(3)  NULL,
        noi_nop            NVARCHAR(256) NOT NULL DEFAULT (N''),
        trang_thai         NVARCHAR(256) NOT NULL DEFAULT (N''),
        file_url           NVARCHAR(512) NOT NULL DEFAULT (N''),
        has_file           BIT           NOT NULL DEFAULT (0),
        notification_count INT           NOT NULL DEFAULT (0),
        attachment_count   INT           NOT NULL DEFAULT (0),
        drive_file_id      NVARCHAR(128) NULL,
        source_type        NVARCHAR(32)  NOT NULL DEFAULT (N'ETAX_PORTAL'),
        created_at         DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at         DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        metadata_json      NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        synced_at_utc      DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.tax_notifications', N'U') IS NULL
BEGIN
    CREATE TABLE etax.tax_notifications (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_tax_notifications PRIMARY KEY,
        declaration_id   NVARCHAR(64)  NOT NULL,
        company_tax_code NVARCHAR(32)  NOT NULL,
        stt              NVARCHAR(32)  NOT NULL DEFAULT (N''),
        so_thong_bao     NVARCHAR(128) NOT NULL DEFAULT (N''),
        tieu_de          NVARCHAR(512) NOT NULL DEFAULT (N''),
        ngay_gui         NVARCHAR(64)  NOT NULL DEFAULT (N''),
        nguoi_gui        NVARCHAR(256) NOT NULL DEFAULT (N''),
        file_url         NVARCHAR(512) NOT NULL DEFAULT (N''),
        has_file         BIT           NOT NULL DEFAULT (0),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.tax_attachments', N'U') IS NULL
BEGIN
    CREATE TABLE etax.tax_attachments (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_tax_attachments PRIMARY KEY,
        declaration_id   NVARCHAR(64)  NOT NULL,
        company_tax_code NVARCHAR(32)  NOT NULL,
        ma_tep           NVARCHAR(128) NOT NULL DEFAULT (N''),
        ma_hso           NVARCHAR(128) NOT NULL DEFAULT (N''),
        ten_tep          NVARCHAR(512) NOT NULL DEFAULT (N''),
        dinh_dang_tep    NVARCHAR(32)  NOT NULL DEFAULT (N''),
        noi_dung_tep     NVARCHAR(MAX) NULL,
        ecm_id           NVARCHAR(128) NOT NULL DEFAULT (N''),
        file_url         NVARCHAR(512) NOT NULL DEFAULT (N''),
        has_file         BIT           NOT NULL DEFAULT (0),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.payment_vouchers', N'U') IS NULL
BEGIN
    CREATE TABLE etax.payment_vouchers (
        id                   NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_payment_vouchers PRIMARY KEY,
        company_tax_code     NVARCHAR(32)  NOT NULL,
        user_name            NVARCHAR(64)  NOT NULL DEFAULT (N''),
        ma_giao_dich         NVARCHAR(128) NOT NULL DEFAULT (N''),
        ma_giao_dich_ds      NVARCHAR(128) NOT NULL DEFAULT (N''),
        lan_nop              NVARCHAR(32)  NOT NULL DEFAULT (N''),
        so_gnt               NVARCHAR(128) NOT NULL DEFAULT (N''),
        so_chung_tu          NVARCHAR(128) NOT NULL DEFAULT (N''),
        so_tien              NVARCHAR(64)  NOT NULL DEFAULT (N'0'),
        so_tien_num          DECIMAL(18,2) NOT NULL DEFAULT (0),
        loai_tien            NVARCHAR(16)  NOT NULL DEFAULT (N'VND'),
        trang_thai           NVARCHAR(256) NOT NULL DEFAULT (N''),
        voucher_date         DATE          NULL,
        ngay_lap_gnt         DATETIME2(3)  NULL,
        ngay_gui_gnt         NVARCHAR(64)  NOT NULL DEFAULT (N''),
        ngay_nop_thue        NVARCHAR(64)  NOT NULL DEFAULT (N''),
        ngay_nop_ds_chi_tiet NVARCHAR(64)  NOT NULL DEFAULT (N''),
        hinh_thuc_nop        NVARCHAR(128) NOT NULL DEFAULT (N''),
        ngan_hang            NVARCHAR(256) NOT NULL DEFAULT (N''),
        tai_khoan_ngan_hang  NVARCHAR(128) NOT NULL DEFAULT (N''),
        ctu_id               NVARCHAR(128) NULL,
        file_url             NVARCHAR(512) NOT NULL DEFAULT (N''),
        has_file             BIT           NOT NULL DEFAULT (0),
        drive_file_id        NVARCHAR(128) NULL,
        source_type          NVARCHAR(32)  NOT NULL DEFAULT (N'ETAX_PORTAL'),
        created_at           DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at           DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        metadata_json        NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        synced_at_utc        DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.suppliers', N'U') IS NULL
BEGIN
    CREATE TABLE etax.suppliers (
        company_tax_code   NVARCHAR(32)   NOT NULL,
        mst                NVARCHAR(32)   NOT NULL,
        id                 NVARCHAR(64)   NOT NULL DEFAULT (N''),
        new_mst            NVARCHAR(32)   NOT NULL DEFAULT (N''),
        name               NVARCHAR(512)  NOT NULL DEFAULT (N''),
        international_name NVARCHAR(512)  NOT NULL DEFAULT (N''),
        short_name         NVARCHAR(256)  NOT NULL DEFAULT (N''),
        address            NVARCHAR(1024) NOT NULL DEFAULT (N''),
        status             NVARCHAR(256)  NOT NULL DEFAULT (N''),
        status_checked     BIT            NOT NULL DEFAULT (0),
        invoice_count      INT            NOT NULL DEFAULT (0),
        total_amount       DECIMAL(18,2)  NOT NULL DEFAULT (0),
        source_type        NVARCHAR(32)   NOT NULL DEFAULT (N'GDT_LOOKUP'),
        created_at         DATETIME2(3)   NULL,
        updated_at         DATETIME2(3)   NULL,
        metadata_json      NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        synced_at_utc      DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_etax_suppliers PRIMARY KEY (company_tax_code, mst)
    );
END;
GO

IF OBJECT_ID(N'etax.sync_histories', N'U') IS NULL
BEGIN
    CREATE TABLE etax.sync_histories (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_sync_histories PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        date_from        DATETIME2(3)  NULL,
        date_to          DATETIME2(3)  NULL,
        description      NVARCHAR(512) NOT NULL DEFAULT (N''),
        total_document   INT           NOT NULL DEFAULT (0),
        synced_document  INT           NOT NULL DEFAULT (0),
        status           NVARCHAR(32)  NOT NULL DEFAULT (N'COMPLETED'),
        document_type    NVARCHAR(64)  NOT NULL DEFAULT (N'PURCHASE_INVOICE'),
        sync_type        NVARCHAR(32)  NOT NULL DEFAULT (N'HDDT'),
        created_at       DATETIME2(3)  NULL,
        metadata_json    NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        synced_at_utc    DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.sync_schedules', N'U') IS NULL
BEGIN
    CREATE TABLE etax.sync_schedules (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_sync_schedules PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        schedule_name    NVARCHAR(256) NOT NULL DEFAULT (N''),
        target_group     NVARCHAR(32)  NOT NULL DEFAULT (N'ALL'),
        enabled          BIT           NOT NULL DEFAULT (1),
        frequency        NVARCHAR(32)  NOT NULL DEFAULT (N'DAILY'),
        connection_state NVARCHAR(32)  NOT NULL DEFAULT (N'READY'),
        last_run_status  NVARCHAR(32)  NOT NULL DEFAULT (N'IDLE'),
        last_run_at      DATETIME2(3)  NULL,
        next_scheduled_at DATETIME2(3) NULL,
        config_json      NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.sync_coverage_ledger', N'U') IS NULL
BEGIN
    CREATE TABLE etax.sync_coverage_ledger (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_sync_coverage_ledger PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        stream           NVARCHAR(64)  NOT NULL,
        date_from        DATE          NOT NULL,
        date_to          DATE          NOT NULL,
        sync_depth       NVARCHAR(32)  NOT NULL DEFAULT (N'FULL'),
        status           NVARCHAR(32)  NOT NULL DEFAULT (N'COMPLETED'),
        fetched_count    INT           NOT NULL DEFAULT (0),
        error_message    NVARCHAR(512) NULL,
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'etax.sync_watermarks', N'U') IS NULL
BEGIN
    CREATE TABLE etax.sync_watermarks (
        stream_key       NVARCHAR(64)  NOT NULL CONSTRAINT PK_etax_sync_watermarks PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        revision         NVARCHAR(128) NOT NULL DEFAULT (N''),
        last_sequence    BIGINT        NOT NULL DEFAULT (0),
        row_count        INT           NOT NULL DEFAULT (0),
        synced_at_utc    DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 4. SCHEMA: bank (Sao kê ngân hàng & Đối chiếu dòng tiền)
-- ============================================================================

IF OBJECT_ID(N'bank.bank_accounts', N'U') IS NULL
BEGIN
    CREATE TABLE bank.bank_accounts (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_bank_bank_accounts PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        bank_code        NVARCHAR(32)  NOT NULL DEFAULT (N''),
        bank_name        NVARCHAR(256) NOT NULL DEFAULT (N''),
        account_number   NVARCHAR(64)  NOT NULL,
        account_holder   NVARCHAR(256) NOT NULL DEFAULT (N''),
        currency_code    NVARCHAR(16)  NOT NULL DEFAULT (N'VND'),
        gl_account_code  NVARCHAR(32)  NOT NULL DEFAULT (N'1121'),
        is_active        BIT           NOT NULL DEFAULT (1),
        extra_json       NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'IMPORT'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'bank.bank_statements', N'U') IS NULL
BEGIN
    CREATE TABLE bank.bank_statements (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_bank_bank_statements PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        bank_account_id  NVARCHAR(64)  NULL,
        bank_code        NVARCHAR(32)  NOT NULL DEFAULT (N''),
        account_number   NVARCHAR(64)  NOT NULL DEFAULT (N''),
        period_from      DATE          NULL,
        period_to        DATE          NULL,
        opening_balance  DECIMAL(18,2) NOT NULL DEFAULT (0),
        closing_balance  DECIMAL(18,2) NOT NULL DEFAULT (0),
        total_debit      DECIMAL(18,2) NOT NULL DEFAULT (0),
        total_credit     DECIMAL(18,2) NOT NULL DEFAULT (0),
        tx_count         INT           NOT NULL DEFAULT (0),
        file_name        NVARCHAR(256) NOT NULL DEFAULT (N''),
        drive_file_id    NVARCHAR(128) NULL,
        extra_json       NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'EXCEL_IMPORT'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'bank.bank_transactions', N'U') IS NULL
BEGIN
    CREATE TABLE bank.bank_transactions (
        id                    NVARCHAR(64)   NOT NULL CONSTRAINT PK_bank_bank_transactions PRIMARY KEY,
        statement_id          NVARCHAR(64)   NOT NULL,
        company_tax_code      NVARCHAR(32)   NOT NULL,
        account_number        NVARCHAR(64)   NOT NULL DEFAULT (N''),
        tx_date               DATETIME2(3)   NOT NULL,
        value_date            DATE           NULL,
        ref_no                NVARCHAR(128)  NOT NULL DEFAULT (N''),
        debit_amount          DECIMAL(18,2)  NOT NULL DEFAULT (0),
        credit_amount         DECIMAL(18,2)  NOT NULL DEFAULT (0),
        running_balance       DECIMAL(18,2)  NULL,
        currency_code         NVARCHAR(16)   NOT NULL DEFAULT (N'VND'),
        description           NVARCHAR(1024) NOT NULL DEFAULT (N''),
        counterparty_name     NVARCHAR(512)  NOT NULL DEFAULT (N''),
        counterparty_account  NVARCHAR(128)  NOT NULL DEFAULT (N''),
        counterparty_bank     NVARCHAR(256)  NOT NULL DEFAULT (N''),
        counterparty_tax_code NVARCHAR(32)   NOT NULL DEFAULT (N''),
        matched_status        NVARCHAR(32)   NOT NULL DEFAULT (N'UNMATCHED'),
        debit_gl_account      NVARCHAR(32)   NOT NULL DEFAULT (N''),
        credit_gl_account     NVARCHAR(32)   NOT NULL DEFAULT (N''),
        extra_json            NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type           NVARCHAR(32)   NOT NULL DEFAULT (N'EXCEL_IMPORT'),
        created_at            DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at            DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'bank.reconciliations', N'U') IS NULL
BEGIN
    CREATE TABLE bank.reconciliations (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_bank_reconciliations PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        bank_tx_id       NVARCHAR(64)  NOT NULL,
        target_module    NVARCHAR(32)  NOT NULL DEFAULT (N'etax'),
        target_entity_id NVARCHAR(64)  NOT NULL,
        matched_amount   DECIMAL(18,2) NOT NULL DEFAULT (0),
        confidence_score DECIMAL(5,2)  NOT NULL DEFAULT (100),
        match_method     NVARCHAR(32)  NOT NULL DEFAULT (N'RULE_ENGINE'),
        notes            NVARCHAR(512) NOT NULL DEFAULT (N''),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'AUTO'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 5. SCHEMA: amis (Danh mục đối tượng, Quy tắc hạch toán & Lập chứng từ AMIS)
-- ============================================================================

IF OBJECT_ID(N'amis.partner_mappings', N'U') IS NULL
BEGIN
    CREATE TABLE amis.partner_mappings (
        id                    NVARCHAR(64)   NOT NULL CONSTRAINT PK_amis_partner_mappings PRIMARY KEY,
        company_tax_code      NVARCHAR(32)   NOT NULL,
        partner_code          NVARCHAR(64)   NOT NULL,
        partner_type          NVARCHAR(32)   NOT NULL DEFAULT (N'SUPPLIER'),
        partner_name          NVARCHAR(512)  NOT NULL DEFAULT (N''),
        tax_code              NVARCHAR(32)   NOT NULL DEFAULT (N''),
        address               NVARCHAR(1024) NOT NULL DEFAULT (N''),
        bank_account          NVARCHAR(128)  NOT NULL DEFAULT (N''),
        gl_receivable_account NVARCHAR(32)   NOT NULL DEFAULT (N'131'),
        gl_payable_account    NVARCHAR(32)   NOT NULL DEFAULT (N'331'),
        extra_json            NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type           NVARCHAR(32)   NOT NULL DEFAULT (N'AMIS_SYNC'),
        created_at            DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at            DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'amis.accounting_rules', N'U') IS NULL
BEGIN
    CREATE TABLE amis.accounting_rules (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_amis_accounting_rules PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        rule_scope       NVARCHAR(32)  NOT NULL DEFAULT (N'BANK_AND_INVOICE'),
        keyword_pattern  NVARCHAR(256) NOT NULL DEFAULT (N''),
        partner_tax_code NVARCHAR(32)  NOT NULL DEFAULT (N''),
        voucher_type     NVARCHAR(64)  NOT NULL DEFAULT (N'UNC'),
        debit_account    NVARCHAR(32)  NOT NULL DEFAULT (N''),
        credit_account   NVARCHAR(32)  NOT NULL DEFAULT (N''),
        tax_account      NVARCHAR(32)  NOT NULL DEFAULT (N''),
        priority         INT           NOT NULL DEFAULT (100),
        is_active        BIT           NOT NULL DEFAULT (1),
        extra_json       NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'RULE_CONFIG'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'amis.voucher_batches', N'U') IS NULL
BEGIN
    CREATE TABLE amis.voucher_batches (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_amis_voucher_batches PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        batch_code       NVARCHAR(64)  NOT NULL,
        voucher_category NVARCHAR(64)  NOT NULL DEFAULT (N'GENERAL'),
        period_key       NVARCHAR(32)  NOT NULL DEFAULT (N''),
        voucher_count    INT           NOT NULL DEFAULT (0),
        total_amount     DECIMAL(18,2) NOT NULL DEFAULT (0),
        status           NVARCHAR(32)  NOT NULL DEFAULT (N'GENERATED'),
        export_file_name NVARCHAR(256) NOT NULL DEFAULT (N''),
        drive_file_id    NVARCHAR(128) NULL,
        extra_json       NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'ENGINE'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'amis.voucher_lines', N'U') IS NULL
BEGIN
    CREATE TABLE amis.voucher_lines (
        id               NVARCHAR(64)   NOT NULL CONSTRAINT PK_amis_voucher_lines PRIMARY KEY,
        batch_id         NVARCHAR(64)   NOT NULL,
        company_tax_code NVARCHAR(32)   NOT NULL,
        voucher_no       NVARCHAR(64)   NOT NULL DEFAULT (N''),
        accounting_date  DATE           NOT NULL,
        voucher_date     DATE           NOT NULL,
        description      NVARCHAR(1024) NOT NULL DEFAULT (N''),
        debit_account    NVARCHAR(32)   NOT NULL DEFAULT (N''),
        credit_account   NVARCHAR(32)   NOT NULL DEFAULT (N''),
        amount           DECIMAL(18,2)  NOT NULL DEFAULT (0),
        currency_code    NVARCHAR(16)   NOT NULL DEFAULT (N'VND'),
        exchange_rate    DECIMAL(18,4)  NOT NULL DEFAULT (1),
        partner_code     NVARCHAR(64)   NOT NULL DEFAULT (N''),
        source_module    NVARCHAR(32)   NOT NULL DEFAULT (N'etax'),
        source_entity_id NVARCHAR(64)   NOT NULL DEFAULT (N''),
        extra_json       NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)   NOT NULL DEFAULT (N'ENGINE'),
        created_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 6. SCHEMA: audit (Kiểm soát rủi ro Thuế, Hóa đơn & Đối chiếu chéo)
-- ============================================================================

IF OBJECT_ID(N'audit.risk_rules', N'U') IS NULL
BEGIN
    CREATE TABLE audit.risk_rules (
        rule_code   NVARCHAR(64)  NOT NULL CONSTRAINT PK_audit_risk_rules PRIMARY KEY,
        module_id   NVARCHAR(32)  NOT NULL DEFAULT (N'audit'),
        severity    NVARCHAR(16)  NOT NULL DEFAULT (N'WARN'),
        title       NVARCHAR(256) NOT NULL,
        description NVARCHAR(512) NOT NULL DEFAULT (N''),
        config_json NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        is_enabled  BIT           NOT NULL DEFAULT (1),
        updated_at  DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'audit.risk_findings', N'U') IS NULL
BEGIN
    CREATE TABLE audit.risk_findings (
        id                NVARCHAR(64)   NOT NULL CONSTRAINT PK_audit_risk_findings PRIMARY KEY,
        company_tax_code  NVARCHAR(32)   NOT NULL,
        period_key        NVARCHAR(32)   NOT NULL DEFAULT (N''),
        rule_code         NVARCHAR(64)   NOT NULL,
        severity          NVARCHAR(16)   NOT NULL DEFAULT (N'WARN'),
        target_module     NVARCHAR(32)   NOT NULL DEFAULT (N'etax'),
        target_entity_id  NVARCHAR(64)   NOT NULL DEFAULT (N''),
        title             NVARCHAR(512)  NOT NULL DEFAULT (N''),
        detail_text       NVARCHAR(2048) NOT NULL DEFAULT (N''),
        resolution_status NVARCHAR(32)   NOT NULL DEFAULT (N'OPEN'),
        resolved_note     NVARCHAR(512)  NULL,
        extra_json        NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type       NVARCHAR(32)   NOT NULL DEFAULT (N'AUDIT_ENGINE'),
        created_at        DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at        DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 7. SCHEMA: cflow (Hợp đồng kinh tế & Dự kiến dòng tiền)
-- ============================================================================

IF OBJECT_ID(N'cflow.contracts', N'U') IS NULL
BEGIN
    CREATE TABLE cflow.contracts (
        id                    NVARCHAR(64)  NOT NULL CONSTRAINT PK_cflow_contracts PRIMARY KEY,
        company_tax_code      NVARCHAR(32)  NOT NULL,
        contract_no           NVARCHAR(128) NOT NULL,
        contract_type         NVARCHAR(32)  NOT NULL DEFAULT (N'SERVICE'),
        counterparty_tax_code NVARCHAR(32)  NOT NULL DEFAULT (N''),
        counterparty_name     NVARCHAR(512) NOT NULL DEFAULT (N''),
        signed_date           DATE          NULL,
        effective_from        DATE          NULL,
        effective_to          DATE          NULL,
        contract_value        DECIMAL(18,2) NOT NULL DEFAULT (0),
        currency_code         NVARCHAR(16)  NOT NULL DEFAULT (N'VND'),
        status                NVARCHAR(32)  NOT NULL DEFAULT (N'ACTIVE'),
        drive_file_id         NVARCHAR(128) NULL,
        extra_json            NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type           NVARCHAR(32)  NOT NULL DEFAULT (N'USER'),
        created_at            DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at            DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'cflow.cash_forecasts', N'U') IS NULL
BEGIN
    CREATE TABLE cflow.cash_forecasts (
        id               NVARCHAR(64)  NOT NULL CONSTRAINT PK_cflow_cash_forecasts PRIMARY KEY,
        company_tax_code NVARCHAR(32)  NOT NULL,
        contract_id      NVARCHAR(64)  NULL,
        expected_date    DATE          NOT NULL,
        flow_direction   NVARCHAR(16)  NOT NULL DEFAULT (N'OUTFLOW'),
        category         NVARCHAR(64)  NOT NULL DEFAULT (N'OPERATING'),
        expected_amount  DECIMAL(18,2) NOT NULL DEFAULT (0),
        actual_amount    DECIMAL(18,2) NOT NULL DEFAULT (0),
        currency_code    NVARCHAR(16)  NOT NULL DEFAULT (N'VND'),
        status           NVARCHAR(32)  NOT NULL DEFAULT (N'PLANNED'),
        notes            NVARCHAR(512) NOT NULL DEFAULT (N''),
        extra_json       NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)  NOT NULL DEFAULT (N'FORECAST'),
        created_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)  NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

-- ============================================================================
-- 8. SCHEMA: portal (Cổng khách hàng & Yêu cầu bổ sung chứng từ)
-- ============================================================================

IF OBJECT_ID(N'portal.document_requests', N'U') IS NULL
BEGIN
    CREATE TABLE portal.document_requests (
        id               NVARCHAR(64)   NOT NULL CONSTRAINT PK_portal_document_requests PRIMARY KEY,
        company_tax_code NVARCHAR(32)   NOT NULL,
        period_key       NVARCHAR(32)   NOT NULL DEFAULT (N''),
        request_type     NVARCHAR(64)   NOT NULL DEFAULT (N'MISSING_INVOICE_OR_STATEMENT'),
        title            NVARCHAR(512)  NOT NULL,
        description      NVARCHAR(2048) NOT NULL DEFAULT (N''),
        due_date         DATE           NULL,
        status           NVARCHAR(32)   NOT NULL DEFAULT (N'OPEN'),
        drive_folder_id  NVARCHAR(128)  NULL,
        extra_json       NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)   NOT NULL DEFAULT (N'ACCOUNTANT'),
        created_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'portal.client_notes', N'U') IS NULL
BEGIN
    CREATE TABLE portal.client_notes (
        id               NVARCHAR(64)   NOT NULL CONSTRAINT PK_portal_client_notes PRIMARY KEY,
        company_tax_code NVARCHAR(32)   NOT NULL,
        target_module    NVARCHAR(32)   NOT NULL DEFAULT (N'etax'),
        target_entity_id NVARCHAR(64)   NOT NULL DEFAULT (N''),
        author_email     NVARCHAR(256)  NOT NULL DEFAULT (N''),
        content          NVARCHAR(2048) NOT NULL,
        is_resolved      BIT            NOT NULL DEFAULT (0),
        extra_json       NVARCHAR(MAX)  NOT NULL DEFAULT (N'{}'),
        source_type      NVARCHAR(32)   NOT NULL DEFAULT (N'PORTAL'),
        created_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME(),
        updated_at       DATETIME2(3)   NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
GO
