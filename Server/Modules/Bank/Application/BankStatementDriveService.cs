using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.Bank.Application;

public sealed class BankStatementDriveService(
    SqlIdentityRepository identityRepo,
    IGoogleDriveStorageClient storage,
    IGoogleDriveQuotaClient quota,
    IDataProtectionProvider dp,
    IBankStatementRepository bankRepo,
    DriveSnapshotService? snapshotService = null)
{
    public const long MaxFileSizeBytes = 25 * 1024 * 1024;
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<BankStatementBatchUploadResult> UploadBatchAsync(
        Guid orgId,
        string actorSub,
        string taxCode,
        IReadOnlyList<(string OriginalFileName, string ContentType, byte[] Bytes, BankStatementOverrideDto? Override)> items,
        CancellationToken ct = default)
    {
        var target = await identityRepo.ResolveDrive(orgId, taxCode, null, ct);
        if (target == null)
            throw new KeyNotFoundException("Chưa liên kết kho Google Drive cho MST này. Hãy liên kết kho trước khi tải sao kê.");

        var key = target.Value.Key;
        var refresh = dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(key.Cipher);
        var token = await storage.RefreshAccessTokenAsync(refresh, ct);

        var check = await quota.EvaluateQuotaAsync(token, null, null, ct);
        await identityRepo.SaveQuota(orgId, key.Id, check, ct);
        if (!check.Meets10GbRequirement)
            throw new InvalidOperationException(check.Message);

        var step2BaseFolderId = await storage.EnsureBankStatementsBaseFolderAsync(token, key.Root, taxCode, ct);
        var yearFolderCache = new Dictionary<int, string>();

        var results = new List<BankStatementUploadItemResult>(items.Count);
        int succeeded = 0, updated = 0, failed = 0, totalTxSaved = 0;

        foreach (var item in items)
        {
            try
            {
                if ((long)item.Bytes.Length is <= 0 or > MaxFileSizeBytes)
                {
                    failed++;
                    results.Add(new BankStatementUploadItemResult(
                        item.OriginalFileName, false, "Kích thước tệp không hợp lệ (tối đa 25 MB).",
                        null, null, null, null, null, null, null, null, item.Bytes.Length, null, false, null, []));
                    continue;
                }

                await using var parseStream = new MemoryStream(item.Bytes, writable: false);
                var parsed = BankStatementParser.Parse(taxCode, item.OriginalFileName, parseStream, item.Bytes.Length);
                var inspected = parsed.Metadata;

                var finalBankCode = !string.IsNullOrWhiteSpace(item.Override?.BankCode)
                    ? BankStatementClassifier.NormalizeBankCode(item.Override.BankCode)
                    : inspected.BankCode;
                var finalBankName = BankStatementClassifier.GetBankName(finalBankCode);
                var finalAccount = item.Override?.AccountNumber != null
                    ? BankStatementClassifier.SanitizeAccountNumber(item.Override.AccountNumber)
                    : inspected.AccountNumber;
                var finalYear = item.Override?.Year is >= 2000 and <= 2100 ? item.Override.Year.Value : inspected.Year;
                var finalMonth = item.Override?.Month is >= 1 and <= 12 ? item.Override.Month.Value : inspected.Month;

                var ext = Path.GetExtension(item.OriginalFileName);
                var standardFileName = BankStatementClassifier.BuildStandardFileName(
                    taxCode, finalYear, finalMonth, finalBankCode, finalAccount, ext);
                var managedKey = BankStatementClassifier.BuildManagedKey(
                    taxCode, finalYear, finalMonth, finalBankCode, finalAccount);
                var drivePath = BankStatementClassifier.BuildDrivePath(finalYear, standardFileName);

                if (!yearFolderCache.TryGetValue(finalYear, out var yearFolderId))
                {
                    yearFolderId = await storage.EnsureChildFolderAsync(token, step2BaseFolderId, $"Năm {finalYear}", ct);
                    yearFolderCache[finalYear] = yearFolderId;
                }

                var sha256 = Convert.ToHexString(SHA256.HashData(item.Bytes));
                var existing = await storage.FindManagedFileAsync(token, yearFolderId, "thlBankStatement", managedKey, ct);
                bool isUpdate = existing != null;

                var extraProps = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["thlBankCode"] = finalBankCode,
                    ["thlAccountNo"] = finalAccount ?? "",
                    ["thlYear"] = finalYear.ToString(),
                    ["thlMonth"] = finalMonth.ToString("00"),
                    ["thlSha256"] = sha256
                };

                await using var uploadStream = new MemoryStream(item.Bytes, writable: false);
                var contentType = ResolveContentType(ext, item.ContentType);
                var uploaded = await storage.UpsertManagedFileAsync(
                    token,
                    yearFolderId,
                    DriveVaultCategories.BankStatements,
                    "thlBankStatement",
                    managedKey,
                    standardFileName,
                    contentType,
                    uploadStream,
                    extraProps,
                    ct);

                var auditDetail = $"Lưu sao kê {finalBankCode} ({finalAccount ?? "N/A"}) kỳ T{finalMonth:00}/{finalYear} ({parsed.Transactions.Count} GD) -> {drivePath}";
                await identityRepo.UpsertManagedDocumentAsync(
                    orgId,
                    actorSub,
                    taxCode,
                    key.Id,
                    uploaded,
                    sha256,
                    "UPSERT_BANK_STATEMENT",
                    auditDetail,
                    CancellationToken.None);

                // Lưu cấu trúc sao kê & chi tiết giao dịch vào PostgreSQL (schema bank.*)
                var nowUtc = DateTime.UtcNow;
                var accNo = finalAccount ?? "CHUA_RO";
                var accountId = $"{taxCode}:{finalBankCode}:{accNo}";
                var statementId = managedKey;
                var periodFrom = new DateTime(finalYear, finalMonth, 1, 0, 0, 0, DateTimeKind.Utc);
                var periodTo = periodFrom.AddMonths(1).AddDays(-1);
                var closingBal = parsed.StatementClosingBalance ?? parsed.CalculatedClosingBalance;

                var accountRow = new BankAccountRowDto(
                    Id: accountId,
                    CompanyTaxCode: taxCode,
                    BankCode: finalBankCode,
                    BankName: finalBankName,
                    AccountNumber: accNo,
                    AccountHolder: "",
                    CurrencyCode: inspected.Currency,
                    GlAccountCode: "1121",
                    IsActive: true,
                    ExtraJson: JsonSerializer.Serialize(new { branch = inspected.Branch ?? "" }),
                    SourceType: "EXCEL_IMPORT",
                    CreatedAtUtc: nowUtc,
                    UpdatedAtUtc: nowUtc);

                var statementRow = new BankStatementRowDto(
                    Id: statementId,
                    CompanyTaxCode: taxCode,
                    BankAccountId: accountId,
                    BankCode: finalBankCode,
                    AccountNumber: accNo,
                    PeriodFrom: periodFrom,
                    PeriodTo: periodTo,
                    OpeningBalance: parsed.OpeningBalance,
                    ClosingBalance: closingBal,
                    TotalDebit: parsed.TotalDebit,
                    TotalCredit: parsed.TotalCredit,
                    TxCount: parsed.Transactions.Count,
                    FileName: uploaded.Name,
                    DriveFileId: uploaded.FileId,
                    ExtraJson: JsonSerializer.Serialize(new
                    {
                        originalFileName = item.OriginalFileName,
                        calculatedClosingBalance = parsed.CalculatedClosingBalance,
                        isMatched = parsed.IsMatched,
                        drivePath,
                        sha256
                    }),
                    SourceType: "EXCEL_IMPORT",
                    CreatedAtUtc: nowUtc,
                    UpdatedAtUtc: nowUtc);

                var txRows = parsed.Transactions.Select(t => new BankTransactionRowDto(
                    Id: $"{statementId}:{t.RowOrder:00000}",
                    StatementId: statementId,
                    CompanyTaxCode: taxCode,
                    AccountNumber: accNo,
                    TxDate: DateTime.SpecifyKind(t.TxDate, DateTimeKind.Utc),
                    ValueDate: t.ValueDate,
                    RefNo: t.RefNo,
                    DebitAmount: t.DebitAmount,
                    CreditAmount: t.CreditAmount,
                    RunningBalance: t.RunningBalance,
                    CurrencyCode: t.CurrencyCode,
                    Description: t.Description,
                    CounterpartyName: t.CounterpartyName,
                    CounterpartyAccount: "",
                    CounterpartyBank: "",
                    CounterpartyTaxCode: "",
                    MatchedStatus: "UNMATCHED",
                    DebitGlAccount: "",
                    CreditGlAccount: "",
                    ExtraJson: string.IsNullOrEmpty(t.Kind) ? "{}" : JsonSerializer.Serialize(new { kind = t.Kind }),
                    SourceType: "EXCEL_IMPORT",
                    CreatedAtUtc: nowUtc,
                    UpdatedAtUtc: nowUtc)).ToList();

                await bankRepo.UpsertStatementPackageAsync(accountRow, statementRow, txRows, ct);

                succeeded++;
                totalTxSaved += txRows.Count;
                if (isUpdate) updated++;

                results.Add(new BankStatementUploadItemResult(
                    item.OriginalFileName,
                    true,
                    null,
                    uploaded.FileId,
                    uploaded.Name,
                    drivePath,
                    finalBankCode,
                    finalBankName,
                    finalAccount,
                    finalYear,
                    finalMonth,
                    uploaded.SizeBytes > 0 ? uploaded.SizeBytes : item.Bytes.Length,
                    sha256,
                    isUpdate,
                    uploaded.WebViewLink,
                    inspected.Warnings,
                    TransactionsSaved: txRows.Count,
                    OpeningBalance: parsed.OpeningBalance,
                    ClosingBalance: closingBal,
                    TotalDebit: parsed.TotalDebit,
                    TotalCredit: parsed.TotalCredit,
                    IsMatched: parsed.IsMatched));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed++;
                results.Add(new BankStatementUploadItemResult(
                    item.OriginalFileName,
                    false,
                    ex.Message,
                    null, null, null, null, null, null, null, null,
                    item.Bytes.Length,
                    null, false, null, []));
            }
        }

        // Sau khi ghi DB PostgreSQL thành công -> đẩy phiên bản dữ liệu mới lên Drive (04_GoiDongBo_PGlite)
        // để các máy khác tự động phát hiện có data mới và sync về PGlite.
        bool snapshotPublished = false;
        string? snapshotRevision = null;
        string? snapshotSha = null;
        string? snapshotWarning = null;

        if (succeeded > 0 && snapshotService != null)
        {
            try
            {
                var snapRes = await PublishBankSnapshotToDriveAsync(orgId, actorSub, taxCode, ct);
                if (snapRes != null)
                {
                    snapshotPublished = true;
                    snapshotRevision = snapRes.Meta.Revision;
                    snapshotSha = snapRes.Meta.Sha256;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                snapshotWarning = $"Đã lưu DB & tệp sao kê nhưng chưa cập nhật gói đồng bộ Drive: {ex.Message}";
            }
        }

        return new BankStatementBatchUploadResult(
            items.Count,
            succeeded,
            updated,
            failed,
            results,
            TotalTransactionsSaved: totalTxSaved,
            StorageBackend: bankRepo.BackendName,
            SnapshotPublished: snapshotPublished,
            SnapshotRevision: snapshotRevision,
            SnapshotSha256: snapshotSha,
            SnapshotWarning: snapshotWarning);
    }

    public async Task<DriveSnapshotUploadResultDto?> PublishBankSnapshotToDriveAsync(
        Guid orgId,
        string actorSub,
        string taxCode,
        CancellationToken ct = default)
    {
        if (snapshotService == null) return null;
        var snap = await bankRepo.BuildSyncSnapshotAsync(taxCode, ct);

        var streams = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase)
        {
            [ETaxClientStreamKeys.BankAccounts] = new JsonObject
            {
                ["revision"] = snap.Revision,
                ["operation"] = ETaxSyncOperations.ReplaceStream,
                ["rows"] = JsonSerializer.SerializeToNode(snap.Accounts, CamelJson)
            },
            [ETaxClientStreamKeys.BankStatements] = new JsonObject
            {
                ["revision"] = snap.Revision,
                ["operation"] = ETaxSyncOperations.ReplaceStream,
                ["rows"] = JsonSerializer.SerializeToNode(snap.Statements, CamelJson)
            },
            [ETaxClientStreamKeys.BankTransactions] = new JsonObject
            {
                ["revision"] = snap.Revision,
                ["operation"] = ETaxSyncOperations.ReplaceStream,
                ["rows"] = JsonSerializer.SerializeToNode(snap.Transactions, CamelJson)
            }
        };

        return await snapshotService.MergeAndPublishStreamsAsync(orgId, actorSub, taxCode, streams, minSchemaVersion: 4, ct);
    }

    public async Task<BankOverviewDto> GetOverviewAsync(
        string taxCode, int? year = null, string? bankCode = null, CancellationToken ct = default)
    {
        var accounts = await bankRepo.GetAccountsAsync(taxCode, ct);
        var statements = await bankRepo.GetStatementsAsync(taxCode, year, bankCode, ct);

        var cards = new List<BankAccountSummaryCardDto>();
        foreach (var acc in accounts)
        {
            var accStmts = statements
                .Where(s => string.Equals(s.BankAccountId, acc.Id, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(s.AccountNumber, acc.AccountNumber, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.PeriodFrom ?? DateTime.MinValue)
                .ToList();

            if (!string.IsNullOrWhiteSpace(bankCode) &&
                !string.Equals(acc.BankCode, bankCode.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            decimal opening = accStmts.FirstOrDefault()?.OpeningBalance ?? 0m;
            decimal totalIn = accStmts.Sum(s => s.TotalCredit);
            decimal totalOut = accStmts.Sum(s => s.TotalDebit);
            decimal calcClose = opening + totalIn - totalOut;
            decimal actualClose = accStmts.LastOrDefault()?.ClosingBalance ?? calcClose;
            decimal diff = calcClose - actualClose;
            var latest = accStmts.LastOrDefault()?.PeriodFrom;

            cards.Add(new BankAccountSummaryCardDto(
                acc.Id,
                acc.BankCode,
                acc.BankName,
                acc.AccountNumber,
                acc.GlAccountCode,
                acc.CurrencyCode,
                accStmts.Count,
                accStmts.Sum(s => s.TxCount),
                opening,
                totalIn,
                totalOut,
                calcClose,
                actualClose,
                diff,
                Math.Abs(diff) < 1m,
                latest.HasValue ? $"T{latest.Value:MM/yyyy}" : null));
        }

        var rev = PostgresBankStatementRepository.ComputeRevision(accounts, statements, []);
        return new BankOverviewDto(
            taxCode,
            bankRepo.BackendName,
            cards.Count,
            statements.Count,
            statements.Sum(s => s.TxCount),
            statements.Sum(s => s.TotalCredit),
            statements.Sum(s => s.TotalDebit),
            rev,
            cards,
            statements);
    }

    public Task<IReadOnlyList<BankTransactionRowDto>> GetTransactionsAsync(
        string taxCode,
        string? statementId = null,
        string? accountNumber = null,
        int? year = null,
        int? month = null,
        string? search = null,
        int limit = 500,
        CancellationToken ct = default) =>
        bankRepo.GetTransactionsAsync(taxCode, statementId, accountNumber, year, month, search, limit, ct);

    public async Task<IReadOnlyList<BankStatementRecordDto>> ListAsync(Guid orgId, string taxCode, CancellationToken ct = default)
    {
        var docs = await identityRepo.Documents(orgId, taxCode, ct, DriveVaultCategories.BankStatements);
        return docs.Select(d =>
        {
            var parsed = BankStatementClassifier.ParseStandardFileName(d.Name);
            return new BankStatementRecordDto(
                d.Id,
                d.Name,
                parsed.BankCode,
                parsed.BankName,
                parsed.AccountNumber,
                parsed.Year,
                parsed.Month,
                parsed.DrivePath,
                d.Bytes,
                d.Created,
                d.UploadedBy);
        }).ToList();
    }

    public async Task<(Stream Content, string FileName, string ContentType)?> DownloadAsync(
        Guid orgId, string taxCode, Guid manifestId, CancellationToken ct = default)
    {
        var target = await identityRepo.ResolveDrive(orgId, taxCode, manifestId, ct);
        if (target == null) return null;
        var refresh = dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(target.Value.Key.Cipher);
        var token = await storage.RefreshAccessTokenAsync(refresh, ct);
        return await storage.DownloadFileAsync(token, target.Value.FileId, ct);
    }

    private static string ResolveContentType(string ext, string? fallback) => ext.ToLowerInvariant() switch
    {
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12",
        ".xls" => "application/vnd.ms-excel",
        ".csv" => "text/csv",
        ".pdf" => "application/pdf",
        _ => string.IsNullOrWhiteSpace(fallback) ? "application/octet-stream" : fallback
    };
}
