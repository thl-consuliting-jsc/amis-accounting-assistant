using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace AmisAssistant.Server.Repositories.Invoicing
{
    public class EInvoiceRepository : IEInvoiceRepository
    {
        private readonly string _connectionString;
        private static int _schemaInitialized = 0;
        private static readonly SemaphoreSlim _schemaLock = new(1, 1);

        public EInvoiceRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? "Data Source=103.107.183.86,1234;Initial Catalog=HUNG_DB2;User ID=sa;Password=amaTECH2026@;TrustServerCertificate=True;Command Timeout=120;";
        }

        private IDbConnection CreateConnection()
        {
            try
            {
                var conn = new SqlConnection(_connectionString);
                conn.Open();
                return conn;
            }
            catch
            {
                if (_connectionString.Contains("103.107.183.86"))
                {
                    var localCs = _connectionString.Replace("103.107.183.86,1234", "127.0.0.1,1234");
                    var localConn = new SqlConnection(localCs);
                    localConn.Open();
                    return localConn;
                }
                throw;
            }
        }

        public async Task EnsureSchemaAsync()
        {
            if (_schemaInitialized == 1) return;

            await _schemaLock.WaitAsync();
            try
            {
                if (_schemaInitialized == 1) return;

                using var conn = CreateConnection();
                const string sql = @"
IF COL_LENGTH('Invoices', 'GdtInvoiceId') IS NULL ALTER TABLE [Invoices] ADD [GdtInvoiceId] NVARCHAR(100) NULL;
IF COL_LENGTH('Invoices', 'InvoiceSymbol') IS NULL ALTER TABLE [Invoices] ADD [InvoiceSymbol] NVARCHAR(50) NULL;
IF COL_LENGTH('Invoices', 'TemplateCode') IS NULL ALTER TABLE [Invoices] ADD [TemplateCode] NVARCHAR(20) NULL;
IF COL_LENGTH('Invoices', 'SignedDate') IS NULL ALTER TABLE [Invoices] ADD [SignedDate] DATETIME2 NULL;
IF COL_LENGTH('Invoices', 'TaxAuthorityCode') IS NULL ALTER TABLE [Invoices] ADD [TaxAuthorityCode] NVARCHAR(100) NULL;
IF COL_LENGTH('Invoices', 'SellerAddress') IS NULL ALTER TABLE [Invoices] ADD [SellerAddress] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'SellerTaxCode') IS NULL ALTER TABLE [Invoices] ADD [SellerTaxCode] NVARCHAR(30) NULL;
IF COL_LENGTH('Invoices', 'SellerName') IS NULL ALTER TABLE [Invoices] ADD [SellerName] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'SellerBankAccount') IS NULL ALTER TABLE [Invoices] ADD [SellerBankAccount] NVARCHAR(100) NULL;
IF COL_LENGTH('Invoices', 'SellerBankName') IS NULL ALTER TABLE [Invoices] ADD [SellerBankName] NVARCHAR(255) NULL;
IF COL_LENGTH('Invoices', 'BuyerTaxCode') IS NULL ALTER TABLE [Invoices] ADD [BuyerTaxCode] NVARCHAR(30) NULL;
IF COL_LENGTH('Invoices', 'BuyerName') IS NULL ALTER TABLE [Invoices] ADD [BuyerName] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'BuyerAddress') IS NULL ALTER TABLE [Invoices] ADD [BuyerAddress] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'BuyerBankAccount') IS NULL ALTER TABLE [Invoices] ADD [BuyerBankAccount] NVARCHAR(100) NULL;
IF COL_LENGTH('Invoices', 'SellerTaxStatus') IS NULL ALTER TABLE [Invoices] ADD [SellerTaxStatus] NVARCHAR(255) NULL;
IF COL_LENGTH('Invoices', 'CurrencyCode') IS NULL ALTER TABLE [Invoices] ADD [CurrencyCode] NVARCHAR(10) NOT NULL CONSTRAINT DF_Invoices_CurrencyCode DEFAULT 'VND';
IF COL_LENGTH('Invoices', 'ExchangeRate') IS NULL ALTER TABLE [Invoices] ADD [ExchangeRate] DECIMAL(18,4) NOT NULL CONSTRAINT DF_Invoices_ExchangeRate DEFAULT 1;
IF COL_LENGTH('Invoices', 'FeeAmount') IS NULL ALTER TABLE [Invoices] ADD [FeeAmount] DECIMAL(18,2) NOT NULL CONSTRAINT DF_Invoices_FeeAmount DEFAULT 0;
IF COL_LENGTH('Invoices', 'DiscountAmount') IS NULL ALTER TABLE [Invoices] ADD [DiscountAmount] DECIMAL(18,2) NOT NULL CONSTRAINT DF_Invoices_DiscountAmount DEFAULT 0;
IF COL_LENGTH('Invoices', 'TotalAmountInWords') IS NULL ALTER TABLE [Invoices] ADD [TotalAmountInWords] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'PaymentMethod') IS NULL ALTER TABLE [Invoices] ADD [PaymentMethod] NVARCHAR(100) NULL;
IF COL_LENGTH('Invoices', 'InvoiceState') IS NULL ALTER TABLE [Invoices] ADD [InvoiceState] INT NOT NULL CONSTRAINT DF_Invoices_InvoiceState DEFAULT 1;
IF COL_LENGTH('Invoices', 'ProcessingStatus') IS NULL ALTER TABLE [Invoices] ADD [ProcessingStatus] INT NOT NULL CONSTRAINT DF_Invoices_ProcessingStatus DEFAULT 5;
IF COL_LENGTH('Invoices', 'IsNotForDeclaration') IS NULL ALTER TABLE [Invoices] ADD [IsNotForDeclaration] BIT NOT NULL CONSTRAINT DF_Invoices_IsNotForDecl DEFAULT 0;
IF COL_LENGTH('Invoices', 'IsRejectedForDeclaration') IS NULL ALTER TABLE [Invoices] ADD [IsRejectedForDeclaration] BIT NOT NULL CONSTRAINT DF_Invoices_IsRejected DEFAULT 0;
IF COL_LENGTH('Invoices', 'IsNotDeductible') IS NULL ALTER TABLE [Invoices] ADD [IsNotDeductible] BIT NOT NULL CONSTRAINT DF_Invoices_IsNotDeduct DEFAULT 0;
IF COL_LENGTH('Invoices', 'IsErrorInvoice') IS NULL ALTER TABLE [Invoices] ADD [IsErrorInvoice] BIT NOT NULL CONSTRAINT DF_Invoices_IsError DEFAULT 0;
IF COL_LENGTH('Invoices', 'RelatedOriginalSymbol') IS NULL ALTER TABLE [Invoices] ADD [RelatedOriginalSymbol] NVARCHAR(50) NULL;
IF COL_LENGTH('Invoices', 'RelatedOriginalTemplateCode') IS NULL ALTER TABLE [Invoices] ADD [RelatedOriginalTemplateCode] NVARCHAR(20) NULL;
IF COL_LENGTH('Invoices', 'RelatedOriginalNo') IS NULL ALTER TABLE [Invoices] ADD [RelatedOriginalNo] NVARCHAR(50) NULL;
IF COL_LENGTH('Invoices', 'RelatedGroupId') IS NULL ALTER TABLE [Invoices] ADD [RelatedGroupId] NVARCHAR(64) NULL;
IF COL_LENGTH('Invoices', 'XmlFilePath') IS NULL ALTER TABLE [Invoices] ADD [XmlFilePath] NVARCHAR(1000) NULL;
IF COL_LENGTH('Invoices', 'LookupKey') IS NULL ALTER TABLE [Invoices] ADD [LookupKey] NVARCHAR(255) NULL;
IF COL_LENGTH('Invoices', 'LookupUrl') IS NULL ALTER TABLE [Invoices] ADD [LookupUrl] NVARCHAR(1000) NULL;
IF COL_LENGTH('Invoices', 'PdfFileName') IS NULL ALTER TABLE [Invoices] ADD [PdfFileName] NVARCHAR(500) NULL;
IF COL_LENGTH('Invoices', 'RawFileSource') IS NULL ALTER TABLE [Invoices] ADD [RawFileSource] NVARCHAR(255) NULL;
IF COL_LENGTH('Invoices', 'UpdatedAt') IS NULL ALTER TABLE [Invoices] ADD [UpdatedAt] DATETIME2 NULL;

IF OBJECT_ID('InvoiceItems', 'U') IS NULL
BEGIN
    CREATE TABLE [InvoiceItems] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [InvoiceId] INT NOT NULL,
        [LineNo] INT NOT NULL DEFAULT 1,
        [LineNature] INT NOT NULL DEFAULT 1,
        [ItemCode] NVARCHAR(100) NULL,
        [ItemName] NVARCHAR(1000) NOT NULL,
        [Unit] NVARCHAR(100) NULL,
        [Quantity] DECIMAL(18,4) NOT NULL DEFAULT 0,
        [UnitPrice] DECIMAL(18,4) NOT NULL DEFAULT 0,
        [DiscountRate] DECIMAL(18,4) NOT NULL DEFAULT 0,
        [DiscountAmount] DECIMAL(18,2) NOT NULL DEFAULT 0,
        [TaxRateLabel] NVARCHAR(30) NULL,
        [TaxRate] DECIMAL(18,4) NOT NULL DEFAULT 0,
        [PreTaxAmount] DECIMAL(18,2) NOT NULL DEFAULT 0,
        [TaxAmount] DECIMAL(18,2) NOT NULL DEFAULT 0,
        [TotalAmount] DECIMAL(18,2) NOT NULL DEFAULT 0,
        [MappedMisaItemCode] NVARCHAR(100) NULL,
        [MappedMisaItemName] NVARCHAR(500) NULL,
        [MappedAccountCode] NVARCHAR(50) NULL,
        [MappingStatus] NVARCHAR(30) NOT NULL DEFAULT 'MISSING_CODE',
        [CreatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_InvoiceItems_Invoices FOREIGN KEY ([InvoiceId]) REFERENCES [Invoices]([Id]) ON DELETE CASCADE
    );
    CREATE INDEX IX_InvoiceItems_InvoiceId ON [InvoiceItems]([InvoiceId]);
END

IF OBJECT_ID('ItemMappingRules', 'U') IS NULL
BEGIN
    CREATE TABLE [ItemMappingRules] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [CompanyId] INT NOT NULL,
        [PartnerTaxCode] NVARCHAR(30) NULL,
        [RawItemName] NVARCHAR(500) NOT NULL,
        [NormalizedItemName] NVARCHAR(500) NOT NULL,
        [InvoiceType] NVARCHAR(10) NOT NULL DEFAULT 'IN',
        [MisaItemCode] NVARCHAR(100) NOT NULL,
        [MisaItemName] NVARCHAR(500) NULL,
        [AccountCode] NVARCHAR(50) NOT NULL,
        [TaxRateLabel] NVARCHAR(30) NULL,
        [UpdatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_ItemMappingRules_Lookup ON [ItemMappingRules]([CompanyId], [InvoiceType], [NormalizedItemName]);
END

IF OBJECT_ID('PartnerTaxCache', 'U') IS NULL
BEGIN
    CREATE TABLE [PartnerTaxCache] (
        [TaxCode] NVARCHAR(30) PRIMARY KEY,
        [CompanyName] NVARCHAR(500) NULL,
        [Address] NVARCHAR(500) NULL,
        [Representative] NVARCHAR(255) NULL,
        [TaxStatus] NVARCHAR(255) NULL,
        [IsRisky] BIT NOT NULL DEFAULT 0,
        [LastCheckedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END

IF OBJECT_ID('EInvoiceSyncLogs', 'U') IS NULL
BEGIN
    CREATE TABLE [EInvoiceSyncLogs] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [CompanyId] INT NOT NULL,
        [SourceType] NVARCHAR(50) NOT NULL,
        [InvoiceType] NVARCHAR(20) NOT NULL DEFAULT 'ALL',
        [DateFrom] DATETIME2 NULL,
        [DateTo] DATETIME2 NULL,
        [TotalFetched] INT NOT NULL DEFAULT 0,
        [InsertedCount] INT NOT NULL DEFAULT 0,
        [UpdatedCount] INT NOT NULL DEFAULT 0,
        [MissingCodeCount] INT NOT NULL DEFAULT 0,
        [Status] NVARCHAR(30) NOT NULL DEFAULT 'COMPLETED',
        [Message] NVARCHAR(1000) NULL,
        [CreatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END";
                await conn.ExecuteAsync(sql);
                Interlocked.Exchange(ref _schemaInitialized, 1);
            }
            finally
            {
                _schemaLock.Release();
            }
        }

        public static string NormalizeText(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            var cleaned = Regex.Replace(input.Trim().ToLowerInvariant(), @"\s+", " ");
            return cleaned;
        }

        public async Task<(int Inserted, int Updated, int MissingCodeCount)> UpsertInvoicesAsync(
            int companyId,
            IEnumerable<EInvoiceRecordDto> invoices)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var rules = (await conn.QueryAsync<ItemMappingRuleDto>(
                "SELECT * FROM [ItemMappingRules] WHERE [CompanyId] = @CompanyId;",
                new { CompanyId = companyId })).ToList();

            int inserted = 0;
            int updated = 0;
            int missingCodes = 0;

            foreach (var inv in invoices)
            {
                inv.CompanyId = companyId;
                if (inv.Month == 0) inv.Month = inv.InvoiceDate.Month;
                if (inv.Year == 0) inv.Year = inv.InvoiceDate.Year;

                // Trạng thái 4 (Bị thay thế) hoặc 6 (Bị hủy) tự động đánh dấu không kê khai
                if (inv.InvoiceState == 4 || inv.InvoiceState == 6)
                {
                    inv.IsNotForDeclaration = true;
                }

                // Tìm hóa đơn trùng theo GdtInvoiceId hoặc (CompanyId + InvoiceType + InvoiceSymbol + InvoiceNo)
                int? existingId = null;
                if (!string.IsNullOrWhiteSpace(inv.GdtInvoiceId))
                {
                    existingId = await conn.ExecuteScalarAsync<int?>(
                        "SELECT TOP 1 [Id] FROM [Invoices] WHERE [CompanyId] = @CompanyId AND [GdtInvoiceId] = @GdtId;",
                        new { CompanyId = companyId, GdtId = inv.GdtInvoiceId });
                }

                if (existingId == null)
                {
                    existingId = await conn.ExecuteScalarAsync<int?>(@"
                        SELECT TOP 1 [Id] FROM [Invoices]
                        WHERE [CompanyId] = @CompanyId
                          AND [InvoiceType] = @InvoiceType
                          AND ISNULL([InvoiceSymbol], '') = ISNULL(@InvoiceSymbol, '')
                          AND [InvoiceNo] = @InvoiceNo;",
                        new
                        {
                            CompanyId = companyId,
                            inv.InvoiceType,
                            inv.InvoiceSymbol,
                            inv.InvoiceNo
                        });
                }

                if (string.IsNullOrWhiteSpace(inv.DebitAccount))
                    inv.DebitAccount = inv.InvoiceType == "IN" ? "6427" : "131";
                if (string.IsNullOrWhiteSpace(inv.CreditAccount))
                    inv.CreditAccount = inv.InvoiceType == "IN" ? "331" : "5111";

                int invoiceId;
                if (existingId == null)
                {
                    const string insertSql = @"
                        INSERT INTO [Invoices] (
                            [CompanyId], [GdtInvoiceId], [InvoiceNo], [InvoiceSymbol], [TemplateCode],
                            [InvoiceDate], [SignedDate], [TaxAuthorityCode], [InvoiceType],
                            [PartnerCode], [PartnerName], [TaxCode], [SellerTaxCode], [SellerName],
                            [SellerAddress], [SellerBankAccount], [SellerBankName],
                            [BuyerTaxCode], [BuyerName], [BuyerAddress], [BuyerBankAccount], [SellerTaxStatus],
                            [CurrencyCode], [ExchangeRate], [PreTaxAmount], [TaxAmount], [FeeAmount], [DiscountAmount], [TotalAmount], [TotalAmountInWords],
                            [PaymentMethod], [DebitAccount], [CreditAccount],
                            [InvoiceState], [ProcessingStatus], [Status],
                            [IsNotForDeclaration], [IsRejectedForDeclaration], [IsNotDeductible], [IsErrorInvoice],
                            [RelatedOriginalSymbol], [RelatedOriginalTemplateCode], [RelatedOriginalNo], [RelatedGroupId],
                            [XmlFilePath], [LookupKey], [LookupUrl], [PdfFileName], [RawFileSource], [Note], [Month], [Year], [UpdatedAt]
                        )
                        VALUES (
                            @CompanyId, @GdtInvoiceId, @InvoiceNo, @InvoiceSymbol, @TemplateCode,
                            @InvoiceDate, @SignedDate, @TaxAuthorityCode, @InvoiceType,
                            @PartnerCode, @PartnerName, @TaxCode, @SellerTaxCode, @SellerName,
                            @SellerAddress, @SellerBankAccount, @SellerBankName,
                            @BuyerTaxCode, @BuyerName, @BuyerAddress, @BuyerBankAccount, @SellerTaxStatus,
                            @CurrencyCode, @ExchangeRate, @PreTaxAmount, @TaxAmount, @FeeAmount, @DiscountAmount, @TotalAmount, @TotalAmountInWords,
                            @PaymentMethod, @DebitAccount, @CreditAccount,
                            @InvoiceState, @ProcessingStatus, @Status,
                            @IsNotForDeclaration, @IsRejectedForDeclaration, @IsNotDeductible, @IsErrorInvoice,
                            @RelatedOriginalSymbol, @RelatedOriginalTemplateCode, @RelatedOriginalNo, @RelatedGroupId,
                            @XmlFilePath, @LookupKey, @LookupUrl, @PdfFileName, @RawFileSource, @Note, @Month, @Year, SYSUTCDATETIME()
                        );
                        SELECT CAST(SCOPE_IDENTITY() AS INT);";

                    invoiceId = await conn.ExecuteScalarAsync<int>(insertSql, inv);
                    inserted++;
                }
                else
                {
                    invoiceId = existingId.Value;
                    const string updateSql = @"
                        UPDATE [Invoices] SET
                            [GdtInvoiceId] = COALESCE(@GdtInvoiceId, [GdtInvoiceId]),
                            [TemplateCode] = COALESCE(NULLIF(@TemplateCode, ''), [TemplateCode]),
                            [SignedDate] = COALESCE(@SignedDate, [SignedDate]),
                            [TaxAuthorityCode] = COALESCE(NULLIF(@TaxAuthorityCode, ''), [TaxAuthorityCode]),
                            [PartnerName] = COALESCE(NULLIF(@PartnerName, ''), [PartnerName]),
                            [TaxCode] = COALESCE(NULLIF(@TaxCode, ''), [TaxCode]),
                            [SellerTaxCode] = COALESCE(NULLIF(@SellerTaxCode, ''), [SellerTaxCode]),
                            [SellerName] = COALESCE(NULLIF(@SellerName, ''), [SellerName]),
                            [SellerAddress] = COALESCE(NULLIF(@SellerAddress, ''), [SellerAddress]),
                            [BuyerTaxCode] = COALESCE(NULLIF(@BuyerTaxCode, ''), [BuyerTaxCode]),
                            [BuyerName] = COALESCE(NULLIF(@BuyerName, ''), [BuyerName]),
                            [BuyerAddress] = COALESCE(NULLIF(@BuyerAddress, ''), [BuyerAddress]),
                            [PreTaxAmount] = @PreTaxAmount,
                            [TaxAmount] = @TaxAmount,
                            [FeeAmount] = @FeeAmount,
                            [DiscountAmount] = @DiscountAmount,
                            [TotalAmount] = @TotalAmount,
                            [TotalAmountInWords] = COALESCE(NULLIF(@TotalAmountInWords, ''), [TotalAmountInWords]),
                            [PaymentMethod] = COALESCE(NULLIF(@PaymentMethod, ''), [PaymentMethod]),
                            [InvoiceState] = @InvoiceState,
                            [ProcessingStatus] = @ProcessingStatus,
                            [Status] = @Status,
                            [IsNotForDeclaration] = CASE WHEN @InvoiceState IN (4, 6) THEN 1 ELSE [IsNotForDeclaration] END,
                            [RelatedOriginalSymbol] = COALESCE(NULLIF(@RelatedOriginalSymbol, ''), [RelatedOriginalSymbol]),
                            [RelatedOriginalTemplateCode] = COALESCE(NULLIF(@RelatedOriginalTemplateCode, ''), [RelatedOriginalTemplateCode]),
                            [RelatedOriginalNo] = COALESCE(NULLIF(@RelatedOriginalNo, ''), [RelatedOriginalNo]),
                            [XmlFilePath] = COALESCE(NULLIF(@XmlFilePath, ''), [XmlFilePath]),
                            [LookupKey] = COALESCE(NULLIF(@LookupKey, ''), [LookupKey]),
                            [LookupUrl] = COALESCE(NULLIF(@LookupUrl, ''), [LookupUrl]),
                            [PdfFileName] = COALESCE(NULLIF(@PdfFileName, ''), [PdfFileName]),
                            [RawFileSource] = COALESCE(NULLIF(@RawFileSource, ''), [RawFileSource]),
                            [UpdatedAt] = SYSUTCDATETIME()
                        WHERE [Id] = @Id;";

                    inv.Id = invoiceId;
                    await conn.ExecuteAsync(updateSql, inv);
                    updated++;
                }

                // Nếu đây là hóa đơn Thay thế (2) hoặc Điều chỉnh (3) có tham chiếu hóa đơn gốc, liên kết nhóm và đánh dấu hóa đơn cũ
                if (!string.IsNullOrWhiteSpace(inv.RelatedOriginalNo))
                {
                    string groupId = !string.IsNullOrWhiteSpace(inv.RelatedGroupId)
                        ? inv.RelatedGroupId
                        : $"{companyId}_{inv.RelatedOriginalSymbol}_{inv.RelatedOriginalNo}";

                    await conn.ExecuteAsync(
                        "UPDATE [Invoices] SET [RelatedGroupId] = @GroupId WHERE [Id] = @Id;",
                        new { GroupId = groupId, Id = invoiceId });

                    await conn.ExecuteAsync(@"
                        UPDATE [Invoices]
                        SET [RelatedGroupId] = @GroupId,
                            [InvoiceState] = CASE WHEN @NewState = 2 THEN 4 ELSE 5 END,
                            [IsNotForDeclaration] = CASE WHEN @NewState = 2 THEN 1 ELSE [IsNotForDeclaration] END,
                            [Status] = CASE WHEN @NewState = 2 THEN N'Đã bị thay thế' ELSE N'Đã bị điều chỉnh' END
                        WHERE [CompanyId] = @CompanyId
                          AND [InvoiceType] = @InvoiceType
                          AND [InvoiceNo] = @OrigNo
                          AND (@OrigSymbol IS NULL OR @OrigSymbol = '' OR [InvoiceSymbol] = @OrigSymbol)
                          AND [Id] <> @Id;",
                        new
                        {
                            GroupId = groupId,
                            NewState = inv.InvoiceState,
                            CompanyId = companyId,
                            inv.InvoiceType,
                            OrigNo = inv.RelatedOriginalNo,
                            OrigSymbol = inv.RelatedOriginalSymbol,
                            Id = invoiceId
                        });
                }

                // Đồng bộ chi tiết dòng hàng (giữ lại mapping người dùng đã chỉnh tay nếu cập nhật lại hóa đơn)
                if (inv.Items.Count > 0)
                {
                    var existingItems = (await conn.QueryAsync<EInvoiceItemDto>(
                        "SELECT * FROM [InvoiceItems] WHERE [InvoiceId] = @InvoiceId;",
                        new { InvoiceId = invoiceId })).ToList();

                    var oldMapByLine = existingItems.ToDictionary(x => x.LineNo, x => x);

                    await conn.ExecuteAsync("DELETE FROM [InvoiceItems] WHERE [InvoiceId] = @InvoiceId;", new { InvoiceId = invoiceId });

                    foreach (var item in inv.Items)
                    {
                        item.InvoiceId = invoiceId;
                        string norm = NormalizeText(item.ItemName);

                        // Ưu tiên 1: Giữ mapping cũ của chính dòng này nếu có
                        if (oldMapByLine.TryGetValue(item.LineNo, out var prev) && !string.IsNullOrWhiteSpace(prev.MappedMisaItemCode))
                        {
                            item.MappedMisaItemCode = prev.MappedMisaItemCode;
                            item.MappedMisaItemName = prev.MappedMisaItemName;
                            item.MappedAccountCode = prev.MappedAccountCode;
                            item.MappingStatus = "MAPPED";
                        }
                        else
                        {
                            // Ưu tiên 2: Áp quy tắc ItemMappingRules đã lưu cho (CompanyId + PartnerTaxCode + Tên hàng) hoặc chung cho công ty
                            var matchedRule = rules.FirstOrDefault(r =>
                                r.InvoiceType == inv.InvoiceType &&
                                r.NormalizedItemName == norm &&
                                !string.IsNullOrWhiteSpace(r.PartnerTaxCode) &&
                                r.PartnerTaxCode.Equals(inv.TaxCode, StringComparison.OrdinalIgnoreCase))
                                ?? rules.FirstOrDefault(r =>
                                    r.InvoiceType == inv.InvoiceType &&
                                    r.NormalizedItemName == norm &&
                                    string.IsNullOrWhiteSpace(r.PartnerTaxCode));

                            if (matchedRule != null)
                            {
                                item.MappedMisaItemCode = matchedRule.MisaItemCode;
                                item.MappedMisaItemName = matchedRule.MisaItemName;
                                item.MappedAccountCode = matchedRule.AccountCode;
                                item.MappingStatus = "MAPPED";
                            }
                            else if (item.LineNature == 4) // Dòng ghi chú thuần túy
                            {
                                item.MappingStatus = "IGNORED";
                            }
                            else
                            {
                                // Chưa có mã MISA -> Cảnh báo rõ MISSING_CODE (KHÔNG tự bịa mã mới!)
                                item.MappedMisaItemCode = string.IsNullOrWhiteSpace(item.ItemCode) ? null : item.ItemCode;
                                item.MappedAccountCode = inv.InvoiceType == "IN" ? inv.DebitAccount : inv.CreditAccount;
                                item.MappingStatus = string.IsNullOrWhiteSpace(item.MappedMisaItemCode) ? "MISSING_CODE" : "MAPPED";
                            }
                        }

                        if (item.MappingStatus == "MISSING_CODE" && !inv.IsNotForDeclaration)
                        {
                            missingCodes++;
                        }

                        const string insertItemSql = @"
                            INSERT INTO [InvoiceItems] (
                                [InvoiceId], [LineNo], [LineNature], [ItemCode], [ItemName], [Unit],
                                [Quantity], [UnitPrice], [DiscountRate], [DiscountAmount],
                                [TaxRateLabel], [TaxRate], [PreTaxAmount], [TaxAmount], [TotalAmount],
                                [MappedMisaItemCode], [MappedMisaItemName], [MappedAccountCode], [MappingStatus]
                            )
                            VALUES (
                                @InvoiceId, @LineNo, @LineNature, @ItemCode, @ItemName, @Unit,
                                @Quantity, @UnitPrice, @DiscountRate, @DiscountAmount,
                                @TaxRateLabel, @TaxRate, @PreTaxAmount, @TaxAmount, @TotalAmount,
                                @MappedMisaItemCode, @MappedMisaItemName, @MappedAccountCode, @MappingStatus
                            );";
                        await conn.ExecuteAsync(insertItemSql, item);
                    }
                }
            }

            return (inserted, updated, missingCodes);
        }

        public async Task<List<EInvoiceRecordDto>> QueryInvoicesAsync(
            int companyId,
            string? invoiceType = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null,
            int? month = null,
            int? year = null,
            bool? includeNotForDeclaration = true)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var sql = new StringBuilder(@"
                SELECT i.*,
                       ISNULL(agg.ItemCount, 0) AS ItemCount,
                       ISNULL(agg.MissingCodeCount, 0) AS MissingCodeCount,
                       CASE
                           WHEN ISNULL(agg.ItemCount, 0) = 0 THEN 'NO_ITEMS'
                           WHEN ISNULL(agg.MissingCodeCount, 0) > 0 THEN 'MISSING_CODE'
                           ELSE 'MAPPED'
                       END AS MappingSummaryStatus
                FROM [Invoices] i
                OUTER APPLY (
                    SELECT COUNT(*) AS ItemCount,
                           SUM(CASE WHEN ii.[MappingStatus] = 'MISSING_CODE' THEN 1 ELSE 0 END) AS MissingCodeCount
                    FROM [InvoiceItems] ii
                    WHERE ii.[InvoiceId] = i.[Id]
                ) agg
                WHERE i.[CompanyId] = @CompanyId ");

            var p = new DynamicParameters();
            p.Add("CompanyId", companyId);

            if (!string.IsNullOrWhiteSpace(invoiceType) && !invoiceType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                string normalizedType = invoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) || invoiceType.Equals("IN", StringComparison.OrdinalIgnoreCase)
                    ? "IN"
                    : "OUT";
                sql.Append(" AND i.[InvoiceType] = @InvoiceType ");
                p.Add("InvoiceType", normalizedType);
            }

            if (fromDate.HasValue)
            {
                sql.Append(" AND i.[InvoiceDate] >= @FromDate ");
                p.Add("FromDate", fromDate.Value.Date);
            }
            if (toDate.HasValue)
            {
                sql.Append(" AND i.[InvoiceDate] < @ToDateExclusive ");
                p.Add("ToDateExclusive", toDate.Value.Date.AddDays(1));
            }

            if (!fromDate.HasValue && !toDate.HasValue && month.HasValue && year.HasValue)
            {
                sql.Append(" AND i.[Month] = @Month AND i.[Year] = @Year ");
                p.Add("Month", month.Value);
                p.Add("Year", year.Value);
            }

            if (includeNotForDeclaration == false)
            {
                sql.Append(" AND ISNULL(i.[IsNotForDeclaration], 0) = 0 ");
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                sql.Append(" AND (i.[InvoiceNo] LIKE @Search OR i.[InvoiceSymbol] LIKE @Search OR i.[PartnerName] LIKE @Search OR i.[TaxCode] LIKE @Search) ");
                p.Add("Search", $"%{search.Trim()}%");
            }

            if (mappingStatus == "MISSING_CODE")
            {
                sql.Append(" AND ISNULL(agg.MissingCodeCount, 0) > 0 ");
            }
            else if (mappingStatus == "MAPPED")
            {
                sql.Append(" AND ISNULL(agg.ItemCount, 0) > 0 AND ISNULL(agg.MissingCodeCount, 0) = 0 ");
            }

            sql.Append(" ORDER BY i.[InvoiceDate] DESC, i.[Id] DESC;");

            var list = (await conn.QueryAsync<EInvoiceRecordDto>(sql.ToString(), p)).ToList();
            return list;
        }

        public async Task<EInvoiceRecordDto?> GetInvoiceWithItemsAsync(int invoiceId)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var inv = await conn.QueryFirstOrDefaultAsync<EInvoiceRecordDto>(
                "SELECT * FROM [Invoices] WHERE [Id] = @Id;",
                new { Id = invoiceId });
            if (inv == null) return null;

            inv.Items = (await conn.QueryAsync<EInvoiceItemDto>(
                "SELECT * FROM [InvoiceItems] WHERE [InvoiceId] = @Id ORDER BY [LineNo] ASC, [Id] ASC;",
                new { Id = invoiceId })).ToList();

            inv.ItemCount = inv.Items.Count;
            inv.MissingCodeCount = inv.Items.Count(x => x.MappingStatus == "MISSING_CODE");
            inv.MappingSummaryStatus = inv.ItemCount == 0
                ? "NO_ITEMS"
                : (inv.MissingCodeCount > 0 ? "MISSING_CODE" : "MAPPED");

            return inv;
        }

        public async Task<bool> UpdateItemMappingAsync(int invoiceId, int itemId, SaveItemMappingRequest request)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var inv = await conn.QueryFirstOrDefaultAsync<EInvoiceRecordDto>(
                "SELECT [Id], [CompanyId], [TaxCode], [InvoiceType] FROM [Invoices] WHERE [Id] = @Id;",
                new { Id = invoiceId });
            var item = await conn.QueryFirstOrDefaultAsync<EInvoiceItemDto>(
                "SELECT * FROM [InvoiceItems] WHERE [Id] = @ItemId AND [InvoiceId] = @InvoiceId;",
                new { ItemId = itemId, InvoiceId = invoiceId });

            if (inv == null || item == null) return false;

            string status = string.IsNullOrWhiteSpace(request.MisaItemCode) ? "MISSING_CODE" : "MAPPED";

            await conn.ExecuteAsync(@"
                UPDATE [InvoiceItems]
                SET [MappedMisaItemCode] = @Code,
                    [MappedMisaItemName] = @Name,
                    [MappedAccountCode] = @Acc,
                    [MappingStatus] = @Status
                WHERE [Id] = @ItemId;",
                new
                {
                    Code = request.MisaItemCode?.Trim(),
                    Name = request.MisaItemName?.Trim(),
                    Acc = request.AccountCode?.Trim(),
                    Status = status,
                    ItemId = itemId
                });

            if (request.RememberRule && !string.IsNullOrWhiteSpace(request.MisaItemCode))
            {
                string norm = NormalizeText(item.ItemName);
                string? partnerTax = request.ApplyToPartnerOnly ? inv.TaxCode : null;

                var existingRuleId = await conn.ExecuteScalarAsync<int?>(@"
                    SELECT TOP 1 [Id] FROM [ItemMappingRules]
                    WHERE [CompanyId] = @CompanyId
                      AND [InvoiceType] = @InvoiceType
                      AND [NormalizedItemName] = @Norm
                      AND ISNULL([PartnerTaxCode], '') = ISNULL(@PartnerTax, '');",
                    new { inv.CompanyId, inv.InvoiceType, Norm = norm, PartnerTax = partnerTax });

                if (existingRuleId.HasValue)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE [ItemMappingRules]
                        SET [MisaItemCode] = @Code,
                            [MisaItemName] = @Name,
                            [AccountCode] = @Acc,
                            [TaxRateLabel] = @Rate,
                            [UpdatedAt] = SYSUTCDATETIME()
                        WHERE [Id] = @Id;",
                        new
                        {
                            Code = request.MisaItemCode.Trim(),
                            Name = request.MisaItemName?.Trim(),
                            Acc = (request.AccountCode ?? "").Trim(),
                            Rate = item.TaxRateLabel,
                            Id = existingRuleId.Value
                        });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO [ItemMappingRules]
                        ([CompanyId], [PartnerTaxCode], [RawItemName], [NormalizedItemName], [InvoiceType], [MisaItemCode], [MisaItemName], [AccountCode], [TaxRateLabel])
                        VALUES (@CompanyId, @PartnerTax, @RawName, @Norm, @InvoiceType, @Code, @Name, @Acc, @Rate);",
                        new
                        {
                            inv.CompanyId,
                            PartnerTax = partnerTax,
                            RawName = item.ItemName,
                            Norm = norm,
                            inv.InvoiceType,
                            Code = request.MisaItemCode.Trim(),
                            Name = request.MisaItemName?.Trim(),
                            Acc = (request.AccountCode ?? "").Trim(),
                            Rate = item.TaxRateLabel
                        });
                }

                // Tự động áp luôn cho các dòng hàng giống nhau chưa map của cùng công ty
                await conn.ExecuteAsync(@"
                    UPDATE ii
                    SET ii.[MappedMisaItemCode] = @Code,
                        ii.[MappedMisaItemName] = @Name,
                        ii.[MappedAccountCode] = @Acc,
                        ii.[MappingStatus] = 'MAPPED'
                    FROM [InvoiceItems] ii
                    INNER JOIN [Invoices] i ON i.[Id] = ii.[InvoiceId]
                    WHERE i.[CompanyId] = @CompanyId
                      AND i.[InvoiceType] = @InvoiceType
                      AND (@PartnerTax IS NULL OR i.[TaxCode] = @PartnerTax)
                      AND LOWER(LTRIM(RTRIM(ii.[ItemName]))) = @Norm
                      AND ii.[MappingStatus] = 'MISSING_CODE';",
                    new
                    {
                        Code = request.MisaItemCode.Trim(),
                        Name = request.MisaItemName?.Trim(),
                        Acc = (request.AccountCode ?? "").Trim(),
                        inv.CompanyId,
                        inv.InvoiceType,
                        PartnerTax = partnerTax,
                        Norm = norm
                    });
            }

            return true;
        }

        public async Task<bool> UpdateFlagsAsync(int invoiceId, UpdateInvoiceFlagsRequest request)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            int affected = await conn.ExecuteAsync(@"
                UPDATE [Invoices] SET
                    [IsNotForDeclaration] = COALESCE(@IsNotForDeclaration, [IsNotForDeclaration]),
                    [IsRejectedForDeclaration] = COALESCE(@IsRejectedForDeclaration, [IsRejectedForDeclaration]),
                    [IsNotDeductible] = COALESCE(@IsNotDeductible, [IsNotDeductible]),
                    [IsErrorInvoice] = COALESCE(@IsErrorInvoice, [IsErrorInvoice]),
                    [Note] = COALESCE(@Note, [Note]),
                    [UpdatedAt] = SYSUTCDATETIME()
                WHERE [Id] = @Id;",
                new
                {
                    Id = invoiceId,
                    request.IsNotForDeclaration,
                    request.IsRejectedForDeclaration,
                    request.IsNotDeductible,
                    request.IsErrorInvoice,
                    request.Note
                });
            return affected > 0;
        }

        public async Task<List<ItemMappingRuleDto>> GetMappingRulesAsync(int companyId)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            return (await conn.QueryAsync<ItemMappingRuleDto>(
                "SELECT * FROM [ItemMappingRules] WHERE [CompanyId] = @CompanyId ORDER BY [UpdatedAt] DESC;",
                new { CompanyId = companyId })).ToList();
        }

        public async Task<bool> DeleteMappingRuleAsync(int ruleId)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            int affected = await conn.ExecuteAsync("DELETE FROM [ItemMappingRules] WHERE [Id] = @Id;", new { Id = ruleId });
            return affected > 0;
        }

        public async Task<List<MisaMissingItemWarning>> GetMissingMappingWarningsAsync(
            int companyId,
            string? invoiceType = null,
            int? month = null,
            int? year = null)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            var sql = new StringBuilder(@"
                SELECT i.[Id] AS InvoiceId,
                       i.[InvoiceNo],
                       ISNULL(i.[InvoiceSymbol], '') AS InvoiceSymbol,
                       i.[PartnerName],
                       ii.[Id] AS ItemId,
                       ii.[LineNo],
                       ii.[ItemName] AS RawItemName,
                       ii.[MappedAccountCode] AS CurrentAccountCode
                FROM [InvoiceItems] ii
                INNER JOIN [Invoices] i ON i.[Id] = ii.[InvoiceId]
                WHERE i.[CompanyId] = @CompanyId
                  AND ISNULL(i.[IsNotForDeclaration], 0) = 0
                  AND ISNULL(i.[IsRejectedForDeclaration], 0) = 0
                  AND ii.[MappingStatus] = 'MISSING_CODE' ");

            var p = new DynamicParameters();
            p.Add("CompanyId", companyId);
            if (!string.IsNullOrWhiteSpace(invoiceType) && !invoiceType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                string t = invoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) || invoiceType.Equals("IN", StringComparison.OrdinalIgnoreCase)
                    ? "IN"
                    : "OUT";
                sql.Append(" AND i.[InvoiceType] = @InvoiceType ");
                p.Add("InvoiceType", t);
            }
            if (month.HasValue && year.HasValue)
            {
                sql.Append(" AND i.[Month] = @Month AND i.[Year] = @Year ");
                p.Add("Month", month.Value);
                p.Add("Year", year.Value);
            }
            sql.Append(" ORDER BY i.[InvoiceDate] ASC, i.[InvoiceNo] ASC, ii.[LineNo] ASC;");

            return (await conn.QueryAsync<MisaMissingItemWarning>(sql.ToString(), p)).ToList();
        }

        public async Task<PartnerTaxCacheDto?> GetPartnerTaxCacheAsync(string taxCode)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            return await conn.QueryFirstOrDefaultAsync<PartnerTaxCacheDto>(
                "SELECT * FROM [PartnerTaxCache] WHERE [TaxCode] = @TaxCode;",
                new { TaxCode = taxCode.Trim() });
        }

        public async Task UpsertPartnerTaxCacheAsync(PartnerTaxCacheDto cache)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            await conn.ExecuteAsync(@"
                MERGE [PartnerTaxCache] AS target
                USING (SELECT @TaxCode AS TaxCode) AS src
                ON target.[TaxCode] = src.[TaxCode]
                WHEN MATCHED THEN
                    UPDATE SET [CompanyName] = @CompanyName, [Address] = @Address, [Representative] = @Representative,
                               [TaxStatus] = @TaxStatus, [IsRisky] = @IsRisky, [LastCheckedAt] = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT ([TaxCode], [CompanyName], [Address], [Representative], [TaxStatus], [IsRisky], [LastCheckedAt])
                    VALUES (@TaxCode, @CompanyName, @Address, @Representative, @TaxStatus, @IsRisky, SYSUTCDATETIME());",
                cache);
        }

        public async Task UpdateInvoiceSellerStatusAsync(int companyId, string sellerTaxCode, string statusText, bool isRisky)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            await conn.ExecuteAsync(@"
                UPDATE [Invoices]
                SET [SellerTaxStatus] = @StatusText,
                    [IsErrorInvoice] = CASE WHEN @IsRisky = 1 THEN 1 ELSE [IsErrorInvoice] END
                WHERE [CompanyId] = @CompanyId AND [TaxCode] = @TaxCode AND [InvoiceType] = 'IN';",
                new { CompanyId = companyId, TaxCode = sellerTaxCode, StatusText = statusText, IsRisky = isRisky });
        }

        public async Task<int> AddSyncLogAsync(EInvoiceSyncLogDto log)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            return await conn.ExecuteScalarAsync<int>(@"
                INSERT INTO [EInvoiceSyncLogs] ([CompanyId], [SourceType], [InvoiceType], [DateFrom], [DateTo], [TotalFetched], [InsertedCount], [UpdatedCount], [MissingCodeCount], [Status], [Message])
                VALUES (@CompanyId, @SourceType, @InvoiceType, @DateFrom, @DateTo, @TotalFetched, @InsertedCount, @UpdatedCount, @MissingCodeCount, @Status, @Message);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", log);
        }

        public async Task<List<EInvoiceSyncLogDto>> GetSyncLogsAsync(int companyId, int limit = 30)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            return (await conn.QueryAsync<EInvoiceSyncLogDto>(
                $"SELECT TOP ({limit}) * FROM [EInvoiceSyncLogs] WHERE [CompanyId] = @CompanyId ORDER BY [CreatedAt] DESC;",
                new { CompanyId = companyId })).ToList();
        }

        public async Task<bool> DeleteInvoiceAsync(int invoiceId)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();
            int affected = await conn.ExecuteAsync("DELETE FROM [Invoices] WHERE [Id] = @Id;", new { Id = invoiceId });
            return affected > 0;
        }

        public async Task<List<EInvoiceFlatLineDto>> QueryFlatLinesAsync(
            int companyId,
            string? invoiceType = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var sql = new StringBuilder(@"
                SELECT ii.[Id] AS ItemId,
                       i.[Id] AS InvoiceId,
                       i.[InvoiceType],
                       ISNULL(i.[TemplateCode], '1') AS TemplateCode,
                       ISNULL(i.[InvoiceSymbol], '') AS InvoiceSymbol,
                       i.[InvoiceNo],
                       i.[InvoiceDate],
                       ISNULL(i.[TaxCode], '') AS PartnerTaxCode,
                       ISNULL(i.[PartnerName], '') AS PartnerName,
                       ii.[LineNo],
                       ii.[LineNature],
                       ISNULL(ii.[ItemCode], '') AS ItemCode,
                       ii.[ItemName],
                       ISNULL(ii.[Unit], '') AS Unit,
                       ii.[Quantity],
                       ii.[UnitPrice],
                       ii.[DiscountAmount],
                       ISNULL(ii.[TaxRateLabel], '10%') AS TaxRateLabel,
                       ii.[PreTaxAmount],
                       ii.[TaxAmount],
                       ii.[TotalAmount],
                       ii.[MappedMisaItemCode],
                       ii.[MappedMisaItemName],
                       ii.[MappedAccountCode],
                       ii.[MappingStatus]
                FROM [InvoiceItems] ii
                INNER JOIN [Invoices] i ON i.[Id] = ii.[InvoiceId]
                WHERE i.[CompanyId] = @CompanyId ");

            var p = new DynamicParameters();
            p.Add("CompanyId", companyId);

            if (!string.IsNullOrWhiteSpace(invoiceType) && !invoiceType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                string t = invoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) || invoiceType.Equals("IN", StringComparison.OrdinalIgnoreCase)
                    ? "IN" : "OUT";
                sql.Append(" AND i.[InvoiceType] = @InvoiceType ");
                p.Add("InvoiceType", t);
            }
            if (fromDate.HasValue)
            {
                sql.Append(" AND i.[InvoiceDate] >= @FromDate ");
                p.Add("FromDate", fromDate.Value.Date);
            }
            if (toDate.HasValue)
            {
                sql.Append(" AND i.[InvoiceDate] < @ToDateExclusive ");
                p.Add("ToDateExclusive", toDate.Value.Date.AddDays(1));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                sql.Append(" AND (i.[InvoiceNo] LIKE @Search OR i.[PartnerName] LIKE @Search OR i.[TaxCode] LIKE @Search OR ii.[ItemName] LIKE @Search) ");
                p.Add("Search", $"%{search.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(mappingStatus) && !mappingStatus.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                sql.Append(" AND ii.[MappingStatus] = @MappingStatus ");
                p.Add("MappingStatus", mappingStatus.Trim());
            }

            sql.Append(" ORDER BY i.[InvoiceDate] DESC, i.[Id] DESC, ii.[LineNo] ASC;");
            return (await conn.QueryAsync<EInvoiceFlatLineDto>(sql.ToString(), p)).ToList();
        }

        public async Task<List<SupplierStatusDto>> GetSuppliersSummaryAsync(int companyId, string? search = null)
        {
            await EnsureSchemaAsync();
            using var conn = CreateConnection();

            var sql = new StringBuilder(@"
                SELECT LTRIM(RTRIM(i.[TaxCode])) AS TaxCode,
                       MAX(COALESCE(NULLIF(ptc.[CompanyName], ''), i.[PartnerName])) AS CompanyName,
                       MAX(COALESCE(NULLIF(ptc.[Address], ''), i.[SellerAddress])) AS Address,
                       MAX(COALESCE(NULLIF(ptc.[TaxStatus], ''), NULLIF(i.[SellerTaxStatus], ''), N'Chưa kiểm tra')) AS TaxStatus,
                       CAST(MAX(CAST(COALESCE(ptc.[IsRisky], i.[IsErrorInvoice], 0) AS INT)) AS BIT) AS IsRisky,
                       MAX(ptc.[LastCheckedAt]) AS LastCheckedAt,
                       COUNT(*) AS InvoiceCount,
                       SUM(i.[TotalAmount]) AS TotalAmount
                FROM [Invoices] i
                LEFT JOIN [PartnerTaxCache] ptc ON ptc.[TaxCode] = LTRIM(RTRIM(i.[TaxCode]))
                WHERE i.[CompanyId] = @CompanyId
                  AND i.[InvoiceType] = 'IN'
                  AND ISNULL(LTRIM(RTRIM(i.[TaxCode])), '') <> '' ");

            var p = new DynamicParameters();
            p.Add("CompanyId", companyId);
            if (!string.IsNullOrWhiteSpace(search))
            {
                sql.Append(" AND (i.[TaxCode] LIKE @Search OR i.[PartnerName] LIKE @Search) ");
                p.Add("Search", $"%{search.Trim()}%");
            }

            sql.Append(" GROUP BY LTRIM(RTRIM(i.[TaxCode])) ORDER BY MAX(i.[InvoiceDate]) DESC;");
            return (await conn.QueryAsync<SupplierStatusDto>(sql.ToString(), p)).ToList();
        }
    }
}
