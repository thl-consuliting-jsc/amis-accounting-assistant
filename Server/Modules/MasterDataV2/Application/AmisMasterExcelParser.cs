using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.MasterDataV2.Application;

public sealed class ParsedMasterImport
{
    public string Kind { get; init; } = "";
    public List<MasterAccountDto> Accounts { get; } = [];
    public List<MasterPartnerDto> Partners { get; } = [];
    public List<MasterProjectDto> Projects { get; } = [];
    public List<MasterBankAccountDto> BankAccounts { get; } = [];
    public List<MasterFixedAssetDto> FixedAssets { get; } = [];
    public List<MasterAccountingRuleDto> Rules { get; } = [];
    public List<MasterLedgerHintDto> LedgerHints { get; } = [];
    public List<string> Warnings { get; } = [];
    public int RowCount => Accounts.Count + Partners.Count + Projects.Count + BankAccounts.Count + FixedAssets.Count + Rules.Count + LedgerHints.Count;
}

public static class AmisMasterExcelParser
{
    private static readonly Regex MultiSpace = new(@"\s+", RegexOptions.Compiled);

    public static ParsedMasterImport Parse(byte[] content, string fileName, string? requestedKind = null)
    {
        using var ms = new MemoryStream(content, writable: false);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheets.FirstOrDefault()
            ?? throw new InvalidOperationException("Tệp Excel không có trang tính (sheet) nào.");

        var kind = NormalizeKind(requestedKind);
        if (string.IsNullOrEmpty(kind) || kind == MasterImportKind.Auto)
            kind = DetectKind(ws, fileName);

        if (string.IsNullOrEmpty(kind))
            throw new InvalidOperationException(
                $"Không tự nhận diện được loại dữ liệu nền Nhóm A từ tệp \"{fileName}\". Vui lòng chọn đúng loại A1–A5 trước khi tải lên.");

        var batch = $"AMIS_IMPORT_{DateTime.UtcNow:yyyyMMdd_HHmm}";
        var now = DateTime.UtcNow;
        var result = new ParsedMasterImport { Kind = kind };

        switch (kind)
        {
            case MasterImportKind.A1Accounts:
                ParseAccounts(ws, batch, now, result);
                break;
            case MasterImportKind.A2Customers:
                ParsePartners(ws, MasterPartnerKind.Customer, batch, now, result);
                break;
            case MasterImportKind.A2Suppliers:
                ParsePartners(ws, MasterPartnerKind.Supplier, batch, now, result);
                break;
            case MasterImportKind.A2Employees:
                ParsePartners(ws, MasterPartnerKind.Employee, batch, now, result);
                break;
            case MasterImportKind.A3Projects:
                ParseProjects(ws, batch, now, result);
                break;
            case MasterImportKind.A4Banks:
                ParseBanks(ws, batch, now, result);
                break;
            case MasterImportKind.A4FixedAssets:
                ParseFixedAssets(ws, batch, now, result);
                break;
            case MasterImportKind.A5Rules:
                ParseRules(ws, now, result);
                break;
            case MasterImportKind.A5LedgerHistory:
                ParseLedgerHistory(ws, result);
                break;
            default:
                throw new InvalidOperationException($"Loại dữ liệu nền không được hỗ trợ: {kind}");
        }

        return result;
    }

    public static string NormalizeKind(string? raw)
    {
        var k = (raw ?? "").Trim().ToUpperInvariant();
        return k switch
        {
            "" or "AUTO" => MasterImportKind.Auto,
            "A1" or "A1_ACCOUNTS" => MasterImportKind.A1Accounts,
            "A2_KH" or "A2_CUSTOMERS" or "CUSTOMER" => MasterImportKind.A2Customers,
            "A2_NCC" or "A2_SUPPLIERS" or "SUPPLIER" => MasterImportKind.A2Suppliers,
            "A2_NV" or "A2_EMPLOYEES" or "EMPLOYEE" => MasterImportKind.A2Employees,
            "A3" or "A3_PROJECTS" or "PROJECT" => MasterImportKind.A3Projects,
            "A4_BANK" or "A4_BANKS" or "BANK" => MasterImportKind.A4Banks,
            "A4_TSCD" or "A4_FIXED_ASSETS" or "ASSET" => MasterImportKind.A4FixedAssets,
            "A5_RULES" or "A5" or "RULES" => MasterImportKind.A5Rules,
            "A5_NKC" or "A5_LEDGER_HISTORY" or "LEDGER" => MasterImportKind.A5LedgerHistory,
            _ => k
        };
    }

    private static string DetectKind(IXLWorksheet ws, string fileName)
    {
        var probe = new StringBuilder();
        probe.Append(Norm(ws.Name)).Append(' ').Append(Norm(fileName)).Append(' ');
        var maxRow = Math.Min(ws.LastRowUsed()?.RowNumber() ?? 0, 8);
        var maxCol = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, 15);
        for (int r = 1; r <= maxRow; r++)
            for (int c = 1; c <= maxCol; c++)
                probe.Append(Norm(ws.Cell(r, c).GetFormattedString())).Append(' ');

        var text = probe.ToString();
        if (text.Contains("QUY TAC HACH TOAN") || (text.Contains("MA QT") && text.Contains("TK NO")))
            return MasterImportKind.A5Rules;
        if (text.Contains("SO NHAT KY CHUNG") || (text.Contains("TK DOI UNG") && text.Contains("PHAT SINH NO")))
            return MasterImportKind.A5LedgerHistory;
        if (text.Contains("HE THONG TAI KHOAN") || (text.Contains("SO TAI KHOAN") && text.Contains("TINH CHAT")))
            return MasterImportKind.A1Accounts;
        if (text.Contains("DANH SACH KHACH HANG") || text.Contains("MA KHACH HANG"))
            return MasterImportKind.A2Customers;
        if (text.Contains("DANH SACH NHA CUNG CAP") || text.Contains("MA NHA CUNG CAP"))
            return MasterImportKind.A2Suppliers;
        if (text.Contains("DANH SACH NHAN VIEN") || text.Contains("MA NHAN VIEN"))
            return MasterImportKind.A2Employees;
        if (text.Contains("DANH SACH CONG TRINH") || text.Contains("MA CONG TRINH"))
            return MasterImportKind.A3Projects;
        if (text.Contains("TAI KHOAN NGAN HANG") || (text.Contains("SO TAI KHOAN") && text.Contains("TEN NGAN HANG")))
            return MasterImportKind.A4Banks;
        if (text.Contains("TAI SAN CO DINH") || text.Contains("MA TAI SAN"))
            return MasterImportKind.A4FixedAssets;

        return "";
    }

    private static (int HeaderRow, Dictionary<string, int> Cols) FindHeader(IXLWorksheet ws, params string[] requiredKeywords)
    {
        var lastRow = Math.Min(ws.LastRowUsed()?.RowNumber() ?? 0, 12);
        var lastCol = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, 30);
        for (int r = 1; r <= lastRow; r++)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 1; c <= lastCol; c++)
            {
                var h = Norm(ws.Cell(r, c).GetFormattedString());
                if (!string.IsNullOrEmpty(h) && !map.ContainsKey(h))
                    map[h] = c;
            }

            if (requiredKeywords.All(req => map.Keys.Any(k => k.Contains(req, StringComparison.Ordinal))))
                return (r, map);
        }

        throw new InvalidOperationException("Không tìm thấy dòng tiêu đề cột hợp lệ trong tệp Excel.");
    }

    private static int Col(Dictionary<string, int> cols, params string[] candidates)
    {
        foreach (var cand in candidates)
        {
            foreach (var kv in cols)
                if (kv.Key == cand) return kv.Value;
        }
        foreach (var cand in candidates)
        {
            foreach (var kv in cols)
                if (kv.Key.Contains(cand, StringComparison.Ordinal)) return kv.Value;
        }
        return -1;
    }

    private static string Cell(IXLWorksheet ws, int row, int col) =>
        col <= 0 ? "" : Clean(ws.Cell(row, col).GetFormattedString());

    private static string CellDate(IXLWorksheet ws, int row, int col)
    {
        if (col <= 0) return "";
        var cell = ws.Cell(row, col);
        if (cell.IsEmpty()) return "";
        if (cell.DataType == XLDataType.DateTime)
            return cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (cell.DataType == XLDataType.Number)
        {
            var num = cell.GetDouble();
            if (num is >= 20000 and <= 80000)
                return DateTime.FromOADate(num).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var raw = Clean(cell.GetFormattedString());
        if (DateTime.TryParseExact(raw, ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return raw;
    }

    private static decimal CellDecimal(IXLWorksheet ws, int row, int col)
    {
        if (col <= 0) return 0m;
        var cell = ws.Cell(row, col);
        if (cell.IsEmpty()) return 0m;
        if (cell.DataType == XLDataType.Number) return Convert.ToDecimal(cell.GetDouble());
        return ParseAmount(cell.GetFormattedString());
    }

    /// <summary>Đọc số dạng chữ kiểu Việt Nam (1.500.000 hoặc 1.500.000,50) lẫn kiểu Mỹ (1,500,000.50).</summary>
    public static decimal ParseAmount(string? text)
    {
        var s = Regex.Replace(text ?? "", @"[^\d.,()-]", "");
        var negative = s.StartsWith('(') || s.StartsWith('-');
        s = s.Trim('(', ')', '-');
        int dot = s.LastIndexOf('.'), comma = s.LastIndexOf(',');
        var last = Math.Max(dot, comma);
        // Có cả hai dấu thì dấu đứng sau là phần lẻ. Chỉ một loại dấu thì đủ nhóm ba số là dấu ngăn nghìn.
        var grouped = last < 0 || ((dot < 0 || comma < 0) && Regex.IsMatch(s, @"^\d{1,3}([.,]\d{3})+$"));
        var whole = Regex.Replace(grouped ? s : s[..last], "[.,]", "");
        return decimal.TryParse(grouped ? whole : $"{whole}.{s[(last + 1)..]}", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val)
            ? negative ? -val : val : 0m;
    }

    private static string NormalizeAccountCode(string raw)
    {
        var s = Clean(raw);
        if (s.EndsWith(".0", StringComparison.Ordinal)) s = s[..^2];
        return s;
    }

    public static string SanitizeRuleAccountCode(string? raw, string fallback = "")
    {
        var s = NormalizeAccountCode(raw ?? "");
        if (string.IsNullOrEmpty(s)) return fallback;
        if (s.Equals("KHT", StringComparison.OrdinalIgnoreCase)) return "KHT";
        if (Regex.IsMatch(s, @"^\d{3,6}[A-Za-z0-9]?$")) return s;

        var matches = Regex.Matches(s, @"\b(KHT|\d{3,6})\b", RegexOptions.IgnoreCase);
        if (matches.Count == 0) return fallback;
        return matches[0].Value.ToUpperInvariant();
    }

    private static bool IsSummaryRow(string firstCol, string codeCol)
    {
        var f = Norm(firstCol);
        var c = Norm(codeCol);
        return f.StartsWith("TONG", StringComparison.Ordinal) ||
               c.StartsWith("TONG", StringComparison.Ordinal) ||
               f.StartsWith("CONG", StringComparison.Ordinal);
    }

    private static void ParseAccounts(IXLWorksheet ws, string batch, DateTime now, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "SO TAI KHOAN", "TEN TAI KHOAN");
        int cStt = Col(cols, "STT");
        int cNo = Col(cols, "SO TAI KHOAN");
        int cName = Col(cols, "TEN TAI KHOAN");
        int cNature = Col(cols, "TINH CHAT");
        int cEn = Col(cols, "TEN TIENG ANH");
        int cDesc = Col(cols, "DIEN GIAI");
        int cStatus = Col(cols, "TRANG THAI");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var accNo = NormalizeAccountCode(Cell(ws, r, cNo));
            var name = Cell(ws, r, cName);
            if (string.IsNullOrEmpty(accNo) || IsSummaryRow(Cell(ws, r, cStt), accNo)) continue;
            result.Accounts.Add(new MasterAccountDto(
                AccountNumber: accNo,
                AccountName: name,
                Nature: Cell(ws, r, cNature),
                EnglishName: Cell(ws, r, cEn),
                Description: Cell(ws, r, cDesc),
                Status: Cell(ws, r, cStatus) is { Length: > 0 } st ? st : "Đang sử dụng",
                SyncStatus: MasterSyncStatus.SyncedAmis,
                SourceBatch: batch,
                UpdatedAtUtc: now));
        }
    }

    private static void ParsePartners(IXLWorksheet ws, string partnerKind, string batch, DateTime now, ParsedMasterImport result)
    {
        var reqCode = partnerKind switch
        {
            MasterPartnerKind.Customer => "MA KHACH HANG",
            MasterPartnerKind.Supplier => "MA NHA CUNG CAP",
            _ => "MA NHAN VIEN"
        };
        var (hdr, cols) = FindHeader(ws, reqCode);
        int cStt = Col(cols, "STT");
        int cCode = Col(cols, reqCode, "MA DOI TUONG");
        int cName = Col(cols, "TEN KHACH HANG", "TEN NHA CUNG CAP", "TEN NHAN VIEN", "TEN DOI TUONG");
        int cTax = Col(cols, "MA SO THUE", "MST");
        int cAddr = Col(cols, "DIA CHI");
        int cPhone = Col(cols, "DIEN THOAI", "DT DI DONG");
        int cDept = Col(cols, "TEN DON VI", "CHUC DANH");
        int cBankAcc = Col(cols, "SO TAI KHOAN");
        int cBankName = Col(cols, "TEN NGAN HANG");
        int cStatus = Col(cols, "TRANG THAI");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var code = Cell(ws, r, cCode);
            var name = Cell(ws, r, cName);
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name) || IsSummaryRow(Cell(ws, r, cStt), code)) continue;
            var tax = Cell(ws, r, cTax);
            if (string.IsNullOrEmpty(tax) && partnerKind != MasterPartnerKind.Employee && LooksLikeTaxCode(code))
                tax = code;

            result.Partners.Add(new MasterPartnerDto(
                Kind: partnerKind,
                AmisCode: code,
                Name: name,
                TaxCodeOrIdentity: tax,
                Address: Cell(ws, r, cAddr),
                Phone: Cell(ws, r, cPhone),
                Department: Cell(ws, r, cDept),
                BankAccount: Cell(ws, r, cBankAcc),
                BankName: Cell(ws, r, cBankName),
                Status: Cell(ws, r, cStatus) is { Length: > 0 } st ? st : "Đang sử dụng",
                SyncStatus: MasterSyncStatus.SyncedAmis,
                SourceBatch: batch,
                UpdatedAtUtc: now));
        }
    }

    private static void ParseProjects(IXLWorksheet ws, string batch, DateTime now, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "MA CONG TRINH", "TEN CONG TRINH");
        int cStt = Col(cols, "STT");
        int cCode = Col(cols, "MA CONG TRINH");
        int cName = Col(cols, "TEN CONG TRINH");
        int cType = Col(cols, "LOAI CONG TRINH");
        int cStatus = Col(cols, "TINH TRANG", "TRANG THAI");
        int cStart = Col(cols, "NGAY BAT DAU");
        int cEnd = Col(cols, "NGAY KET THUC");
        int cBudget = Col(cols, "DU TOAN");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var code = Cell(ws, r, cCode);
            var name = Cell(ws, r, cName);
            if (string.IsNullOrEmpty(code) || IsSummaryRow(Cell(ws, r, cStt), code)) continue;
            result.Projects.Add(new MasterProjectDto(
                ProjectCode: code,
                ProjectName: string.IsNullOrEmpty(name) ? code : name,
                ProjectType: Cell(ws, r, cType),
                Status: Cell(ws, r, cStatus) is { Length: > 0 } st ? st : "Đang thực hiện",
                StartDate: CellDate(ws, r, cStart),
                EndDate: CellDate(ws, r, cEnd),
                Budget: CellDecimal(ws, r, cBudget),
                SyncStatus: MasterSyncStatus.SyncedAmis,
                SourceBatch: batch,
                UpdatedAtUtc: now));
        }
    }

    private static void ParseBanks(IXLWorksheet ws, string batch, DateTime now, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "SO TAI KHOAN", "TEN NGAN HANG");
        int cStt = Col(cols, "STT");
        int cAcc = Col(cols, "SO TAI KHOAN");
        int cBank = Col(cols, "TEN NGAN HANG");
        int cBranch = Col(cols, "TEN CHI NHANH", "CHI NHANH");
        int cHolder = Col(cols, "CHU TAI KHOAN");
        int cStatus = Col(cols, "TRANG THAI");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var acc = Cell(ws, r, cAcc);
            if (string.IsNullOrEmpty(acc) || IsSummaryRow(Cell(ws, r, cStt), acc)) continue;
            result.BankAccounts.Add(new MasterBankAccountDto(
                AccountNumber: acc,
                BankName: Cell(ws, r, cBank),
                BranchName: Cell(ws, r, cBranch),
                AccountHolder: Cell(ws, r, cHolder),
                GlAccount: "1121",
                Status: Cell(ws, r, cStatus) is { Length: > 0 } st ? st : "Đang sử dụng",
                SyncStatus: MasterSyncStatus.SyncedAmis,
                SourceBatch: batch,
                UpdatedAtUtc: now));
        }
    }

    private static void ParseFixedAssets(IXLWorksheet ws, string batch, DateTime now, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "MA TAI SAN", "TEN TAI SAN");
        int cStt = Col(cols, "STT");
        int cCode = Col(cols, "MA TAI SAN");
        int cName = Col(cols, "TEN TAI SAN");
        int cType = Col(cols, "LOAI TAI SAN");
        int cDept = Col(cols, "DON VI SU DUNG");
        int cInc = Col(cols, "NGAY GHI TANG");
        int cDep = Col(cols, "NGAY BAT DAU TINH KH");
        int cMonths = Col(cols, "THOI GIAN SU DUNG");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var code = Cell(ws, r, cCode);
            var name = Cell(ws, r, cName);
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name) || IsSummaryRow(Cell(ws, r, cStt), code)) continue;
            result.FixedAssets.Add(new MasterFixedAssetDto(
                AssetCode: code,
                AssetName: name,
                AssetType: Cell(ws, r, cType),
                Department: Cell(ws, r, cDept),
                IncreaseDate: CellDate(ws, r, cInc),
                DepreciationStartDate: CellDate(ws, r, cDep),
                UsefulLifeMonths: (int)Math.Round(CellDecimal(ws, r, cMonths)),
                SyncStatus: MasterSyncStatus.SyncedAmis,
                SourceBatch: batch,
                UpdatedAtUtc: now));
        }
    }

    private static void ParseRules(IXLWorksheet ws, DateTime now, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "MA QT", "TK NO");
        int cCode = Col(cols, "MA QT");
        int cGroup = Col(cols, "NHOM");
        int cName = Col(cols, "NGHIEP VU");
        int cHint = Col(cols, "DAU HIEU NHAN BIET", "CHUNG TU NGUON");
        int cVoucher = Col(cols, "LOAI CHUNG TU AMIS", "LOAI CHUNG TU");
        int cDebit = Col(cols, "TK NO");
        int cCredit = Col(cols, "TK CO");
        int cPartner = Col(cols, "DOI TUONG");
        int cKeywords = Col(cols, "TU KHOA", "KEYWORDS");
        int cNotes = Col(cols, "GHI CHU", "CAN CHI CHOT");

        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var code = Cell(ws, r, cCode);
            var txName = Cell(ws, r, cName);
            var rawDebit = NormalizeAccountCode(Cell(ws, r, cDebit));
            var rawCredit = NormalizeAccountCode(Cell(ws, r, cCredit));
            var debit = SanitizeRuleAccountCode(rawDebit);
            var credit = SanitizeRuleAccountCode(rawCredit);
            if (string.IsNullOrEmpty(code) || (string.IsNullOrEmpty(txName) && string.IsNullOrEmpty(debit))) continue;
            var hint = Cell(ws, r, cHint);
            var explicitKw = Cell(ws, r, cKeywords);
            var notes = Cell(ws, r, cNotes);
            if ((rawDebit != debit || rawCredit != credit) && !string.IsNullOrEmpty(rawDebit))
            {
                var flowNote = $"Luồng gốc: Nợ {rawDebit} / Có {rawCredit}".Trim();
                notes = string.IsNullOrEmpty(notes) ? flowNote : $"{notes} ({flowNote})";
            }
            result.Rules.Add(new MasterAccountingRuleDto(
                RuleCode: code,
                GroupName: Cell(ws, r, cGroup),
                TransactionName: txName,
                DetectionHint: hint,
                AmisVoucherType: Cell(ws, r, cVoucher),
                DebitAccount: debit,
                CreditAccount: credit,
                PartnerType: Cell(ws, r, cPartner),
                Keywords: !string.IsNullOrWhiteSpace(explicitKw) ? explicitKw : ExtractKeywords(txName, hint),
                Notes: notes,
                IsTemplate: false,
                IsActive: true,
                UpdatedAtUtc: now));
        }
    }

    private static void ParseLedgerHistory(IXLWorksheet ws, ParsedMasterImport result)
    {
        var (hdr, cols) = FindHeader(ws, "TAI KHOAN", "TK DOI UNG");
        int cDate = Col(cols, "NGAY HACH TOAN", "NGAY CHUNG TU");
        int cDesc = Col(cols, "DIEN GIAI");
        int cTk = Col(cols, "TAI KHOAN");
        int cOpp = Col(cols, "TK DOI UNG");
        int cDebitAmt = Col(cols, "PHAT SINH NO");

        var buckets = new Dictionary<string, (string Sample, string Debit, string Credit, int Count, decimal Amount, string LastDate)>(StringComparer.Ordinal);
        int lastRow = ws.LastRowUsed()?.RowNumber() ?? hdr;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var debitAmt = CellDecimal(ws, r, cDebitAmt);
            if (debitAmt <= 0m) continue; // Count each entry once (from the Debit line)
            var tk = NormalizeAccountCode(Cell(ws, r, cTk));
            var opp = NormalizeAccountCode(Cell(ws, r, cOpp));
            var desc = Cell(ws, r, cDesc);
            if (string.IsNullOrEmpty(tk) || string.IsNullOrEmpty(opp) || string.IsNullOrEmpty(desc)) continue;

            var normPrefix = NormalizePatternKey(desc);
            var key = $"{normPrefix}|{tk}|{opp}";
            var date = CellDate(ws, r, cDate);
            if (buckets.TryGetValue(key, out var cur))
            {
                var latest = string.CompareOrdinal(date, cur.LastDate) > 0 ? date : cur.LastDate;
                buckets[key] = (cur.Sample, tk, opp, cur.Count + 1, cur.Amount + debitAmt, latest);
            }
            else
            {
                buckets[key] = (desc, tk, opp, 1, debitAmt, date);
            }
        }

        foreach (var kv in buckets.OrderByDescending(x => x.Value.Count).ThenByDescending(x => x.Value.Amount).Take(500))
        {
            result.LedgerHints.Add(new MasterLedgerHintDto(
                PatternKey: kv.Key,
                SampleDescription: kv.Value.Sample,
                DebitAccount: kv.Value.Debit,
                CreditAccount: kv.Value.Credit,
                Occurrences: kv.Value.Count,
                TotalAmount: kv.Value.Amount,
                LastSeenDate: kv.Value.LastDate));
        }
    }

    public static readonly HashSet<string> RuleStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "MUA", "BAN", "HANG", "HOA", "DICH", "THEO", "CONG", "TY", "THANH", "TOAN",
        "TIEN", "PHI", "DON", "DAU", "VAO", "CHUNG", "GHI", "NHAN", "CHI", "THU",
        "KHI", "CHO", "CAC", "CUA", "TRONG", "THANG", "QUY", "NAM", "NHIEU", "MOT",
        "LAN", "PHAT", "SINH", "GTGT", "VAT", "AMIS", "NCC", "KHACH", "DOI", "TUONG",
        "GIA", "TRI", "PHAN", "DUA", "XUAT", "NHAP", "KHO", "TAI", "KHOAN", "BEN",
        "NGOAI", "NOI", "CAP", "DUNG"
    };

    private static readonly HashSet<string> GenericRulePhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "HOA DON", "MUA HANG", "BAN HANG", "MUA HANG HOA", "BAN HANG HOA",
        "DICH VU", "MUA DICH VU", "BAN DICH VU", "CONG TY", "CHI PHI",
        "DOANH THU", "PHAT SINH", "DOI TUONG", "GIA TRI", "TAI KHOAN",
        "KHACH HANG", "NHA CUNG CAP", "DAU VAO", "DAU RA", "CHUNG TU",
        "THANH TOAN", "THEO HD", "MUA VAO", "BAN RA"
    };

    private static readonly HashSet<string> MeaningfulTwoWordExceptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "VAT TU", "NHAN CONG", "THAU PHU", "THI CONG", "LAP DAT", "PHA DO",
        "SAT THEP", "BIEN HIEU", "THIET BI", "VAN CHUYEN", "THUE MAY", "KIEM DINH",
        "XE TAI", "DIEN THOAI", "PHAN MEM", "KE TOAN", "TIEN LUONG", "BANG LUONG",
        "LAI VAY", "THUE TNCN", "QUYET TOAN", "TAM UNG", "TRA TIEN"
    };

    public static bool IsGenericRuleKeyword(string normalizedKeyword)
    {
        var k = (normalizedKeyword ?? "").Trim();
        if (string.IsNullOrEmpty(k)) return true;
        if (MeaningfulTwoWordExceptions.Contains(k)) return false;
        if (GenericRulePhrases.Contains(k) || RuleStopWords.Contains(k)) return true;
        var tokens = k.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1)
            return k.Length < 4 && k is not ("VPS" or "ADS" or "SMS" or "VPP" or "GOI");
        return tokens.All(t => RuleStopWords.Contains(t) || t.Length <= 2);
    }

    private static string ExtractKeywords(string txName, string hint)
    {
        var results = new List<string>();
        foreach (var segment in $"{txName}; {hint}".Split([',', ';', '/', '(', ')', ':'], StringSplitOptions.RemoveEmptyEntries))
        {
            var normSeg = Norm(segment);
            if (string.IsNullOrEmpty(normSeg)) continue;
            var words = normSeg.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !RuleStopWords.Contains(w) && (w.Length >= 4 || w is "VPS" or "ADS" or "SMS" or "VPP"))
                .ToList();
            if (words.Count is >= 1 and <= 3)
            {
                var phrase = string.Join(" ", words);
                if (!IsGenericRuleKeyword(phrase)) results.Add(phrase);
            }
            else
            {
                foreach (var w in words)
                {
                    if (!IsGenericRuleKeyword(w)) results.Add(w);
                }
            }
        }
        return string.Join(", ", results.Distinct(StringComparer.Ordinal).Take(8));
    }

    private static string NormalizePatternKey(string desc)
    {
        var n = Norm(desc);
        n = Regex.Replace(n, @"\d+", "#");
        return n.Length <= 48 ? n : n[..48].Trim();
    }

    private static bool LooksLikeTaxCode(string code) =>
        Regex.IsMatch(code.Trim(), @"^\d{10}(-\d{3})?$|^\d{12}$");

    private static readonly Dictionary<string, string> CompanyAbbreviations = new()
    {
        ["CTY"] = "CONG TY", ["CP"] = "CO PHAN", ["MTV"] = "MOT THANH VIEN", ["TM"] = "THUONG MAI", ["DV"] = "DICH VU",
        ["XD"] = "XAY DUNG", ["SX"] = "SAN XUAT", ["TMDV"] = "THUONG MAI DICH VU", ["DVTM"] = "DICH VU THUONG MAI", ["VA"] = "", ["&"] = ""
    };

    /// <summary>Tên để so trùng: "CTY TNHH TM ABC" và "CÔNG TY TNHH THƯƠNG MẠI ABC" là một.</summary>
    public static string PartnerNameKey(string? name) =>
        string.Join(' ', Regex.Split(Norm(name), @"[^A-Z0-9&]+").Where(w => w.Length > 0)
            .Select(w => CompanyAbbreviations.GetValueOrDefault(w, w)).Where(w => w.Length > 0));

    public static string Clean(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : MultiSpace.Replace(s.Trim(), " ");

    public static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return MultiSpace.Replace(sb.ToString().Replace('Đ', 'D').Replace('đ', 'd'), " ").Trim().ToUpperInvariant();
    }
}
