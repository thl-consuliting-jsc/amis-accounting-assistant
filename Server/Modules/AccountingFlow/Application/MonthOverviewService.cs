using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed record MonthOverviewInput(
    int Year,
    DateTime Today,
    IReadOnlyList<SyncScheduleEntity> Schedules,
    IReadOnlyList<SyncCoverageEntry> Coverage,
    IReadOnlyList<BankAccountRowDto> Accounts,
    IReadOnlyList<BankStatementRowDto> Statements,
    IReadOnlyList<string> PayrollFiles,
    IReadOnlyList<string> ContractFiles,
    IReadOnlyDictionary<int, Step5PeriodSnapshotDto> Periods,
    IReadOnlySet<(int Month, string Row)> Skips,
    IReadOnlyDictionary<(int Year, int Month), DateTime>? PayrollSentAt = null);

public sealed partial class MonthOverviewService(
    IStep5Repository step5Repo,
    IBankStatementRepository bankRepo,
    ISyncScheduleRepository scheduleRepo,
    IMonthSkipRepository skipRepo,
    SqlIdentityRepository identityRepo)
{
    public const string AnswerPrefix = "Khách trả lời: ";
    public const string AutoAnswerPrefix = "Web tự điền theo các lần trước: ";
    public const string AskAccountant = "Nhờ kế toán xem giúp";

    public async Task<YearOverviewDto> GetAsync(Guid orgId, string taxCode, int year, CancellationToken ct)
    {
        var mst = taxCode.Trim();
        var today = DateTime.UtcNow.AddHours(7).Date;
        var periods = new Dictionary<int, Step5PeriodSnapshotDto>();
        for (var m = 1; m <= 12 && new DateTime(year, m, 1) <= today; m++)
        {
            var snap = await step5Repo.GetSnapshotAsync(mst, m, year, ct);
            if (snap != null) periods[m] = snap;
        }

        var payrollDocs = await identityRepo.Documents(orgId, mst, ct, "03_BangLuong_BHXH");
        var months = Build(new MonthOverviewInput(
            year,
            today,
            await scheduleRepo.GetSchedulesAsync(mst),
            await scheduleRepo.GetCoverageAsync(mst),
            await bankRepo.GetAccountsAsync(mst, ct),
            await bankRepo.GetStatementsAsync(mst, null, null, ct),
            payrollDocs.Select(d => d.Name).ToList(),
            (await identityRepo.Documents(orgId, mst, ct, "04_HoSoHopDong")).Select(d => d.Name).ToList(),
            periods,
            await skipRepo.GetAsync(mst, year, ct),
            payrollDocs.GroupBy(d => Period(d.Name)).ToDictionary(g => g.Key, g => g.Max(d => d.Created))));

        // Mở vào tháng gần nhất đã kết thúc; kế toán luôn làm sau khi hết tháng.
        var focus = months.LastOrDefault(m => m.Ended)?.Month ?? 1;
        var name = await identityRepo.GetCompanyNameAsync(orgId, mst, ct);
        return new YearOverviewDto(mst, name ?? "", year, focus, months);
    }

    /// <summary>Điền ngân hàng cho sao kê chưa rõ khi số tài khoản đã có trên web.</summary>
    public async Task<List<DocumentIntakeDto>> FillKnownBanksAsync(string taxCode, List<DocumentIntakeDto> files, CancellationToken ct)
    {
        if (!files.Any(f => f.Kind == DocumentIntakeClassifier.Bank && f.BankCode == "KHAC")) return files;
        var known = await bankRepo.GetAccountsAsync(taxCode.Trim(), ct);
        return files.Select(f => f with { BankCode = BankStatementClassifier.ResolveKnownBank(f.BankCode, f.AccountNumber, known) }).ToList();
    }

    public static List<MonthOverviewDto> Build(MonthOverviewInput x)
    {
        // Sao kê không có giao dịch nào là file web từng lưu mà không đọc được, không tính là đã có.
        x = x with { Statements = x.Statements.Where(s => s.TxCount > 0).ToList() };
        var invoiceStreams = EnabledStreams(x, s => s.GetEnabledInvoiceStreams(),
            [FdiSyncStreamConstants.PurchaseRegular, FdiSyncStreamConstants.SoldRegular]);
        var taxStreams = EnabledStreams(x, s => s.GetEnabledTaxStreams(), FdiSyncStreamConstants.AllTaxStreams);
        var payroll = x.PayrollFiles.Where(f => f.Contains("_BangLuong", StringComparison.OrdinalIgnoreCase)).Select(Period).ToHashSet();
        var contracts = x.ContractFiles.Select(Period).ToLookup(p => p);

        // Công ty mới dùng web từ giữa năm thì không đòi tài liệu các tháng trước đó.
        var started = Enumerable.Range(1, 12).FirstOrDefault(m =>
            x.Periods.ContainsKey(m) || payroll.Contains((x.Year, m)) || contracts.Contains((x.Year, m)) ||
            x.Statements.Any(s => Covers(s, x.Year, m)) ||
            x.Coverage.Any(c => c.DateFrom.Date <= Last(x.Year, m) && c.DateTo.Date >= new DateTime(x.Year, m, 1)));

        var result = new List<MonthOverviewDto>(12);
        for (var m = 1; m <= 12; m++)
        {
            var ended = Last(x.Year, m) < x.Today;
            x.Periods.TryGetValue(m, out var snap);
            var approval = snap?.Approval?.Status ?? PeriodApprovalStatus.Draft;
            var cells = new Dictionary<string, MonthCellDto>();
            var tasks = new List<MonthTaskDto>();
            if (!ended || started == 0 || m < started)
            {
                var blank = new MonthCellDto(MonthCellStatus.None, "–", ended ? "Chưa có dữ liệu trên web" : "Chưa đến");
                foreach (var row in new[] { MonthRow.Invoice, MonthRow.Tax, MonthRow.Bank, MonthRow.Payroll, MonthRow.Contract, MonthRow.Classify, MonthRow.Amis })
                    cells[row] = blank;
                result.Add(new MonthOverviewDto(m, ended, cells, tasks, approval));
                continue;
            }

            var closed = approval is PeriodApprovalStatus.Approved or PeriodApprovalStatus.Submitted;
            var invoicesDone = Covered(x.Coverage, invoiceStreams, x.Year, m);
            cells[MonthRow.Invoice] = invoicesDone
                ? new(MonthCellStatus.Ok, "✓", "Web đã lấy đủ hóa đơn của tháng")
                : new(MonthCellStatus.Wait, "Đang lấy", "Web chưa lấy xong hóa đơn của tháng");
            cells[MonthRow.Tax] = Covered(x.Coverage, taxStreams, x.Year, m)
                ? new(MonthCellStatus.Ok, "✓", "Web đã tra đủ tờ khai và giấy nộp tiền")
                : new(MonthCellStatus.Wait, "Đang lấy", "Web chưa tra xong tờ khai của tháng");

            // Chỉ đòi sao kê của tài khoản đã từng gửi trong hoặc trước tháng này.
            var expected = x.Accounts.Where(a => a.IsActive && x.Statements.Any(s => s.BankAccountId == a.Id && s.PeriodFrom <= Last(x.Year, m))).ToList();
            var missing = expected.Where(a => !x.Statements.Any(s => s.BankAccountId == a.Id && Covers(s, x.Year, m))).ToList();
            var bankSkipped = x.Skips.Contains((m, MonthRow.Bank));
            if (bankSkipped && (expected.Count == 0 || missing.Count > 0))
                cells[MonthRow.Bank] = new(MonthCellStatus.Ok, "Không có", "Đã báo không có thêm sao kê tháng này");
            else if (expected.Count > 0 && missing.Count == 0)
                cells[MonthRow.Bank] = new(MonthCellStatus.Ok, "✓", $"Đủ sao kê {expected.Count} tài khoản");
            else if (closed)
                cells[MonthRow.Bank] = new(MonthCellStatus.Wait, "Thiếu", "Kỳ đã chốt khi chưa đủ sao kê");
            else
            {
                cells[MonthRow.Bank] = new(MonthCellStatus.Todo,
                    expected.Count == missing.Count ? "Thiếu" : $"{expected.Count - missing.Count}/{expected.Count}", "Còn thiếu sao kê");
                if (expected.Count == 0)
                    tasks.Add(new(MonthRow.Bank, MonthTaskAction.Upload, $"Gửi sao kê ngân hàng tháng {m}", "Tải bản Excel từ ngân hàng để web đọc được giao dịch.", true));
                foreach (var a in missing)
                {
                    var tail = a.AccountNumber.Length >= 4 && a.AccountNumber.All(char.IsDigit) ? $" (số tài khoản cuối {a.AccountNumber[^4..]})" : "";
                    tasks.Add(new(MonthRow.Bank, MonthTaskAction.Upload,
                        $"Gửi sao kê {BankStatementClassifier.GetBankShortName(a.BankCode)} tháng {m}{tail}",
                        expected.Count > missing.Count ? $"Đã có {expected.Count - missing.Count}/{expected.Count} tài khoản." : "Tải bản Excel từ ngân hàng để web đọc được giao dịch.", true));
                }
            }

            var payrollNote = snap?.Notes?.FirstOrDefault(n => n.StartsWith(PayrollPosting.NotePrefix, StringComparison.Ordinal))?[PayrollPosting.NotePrefix.Length..];
            if (payroll.Contains((x.Year, m)) && payrollNote != null && !closed && !x.Skips.Contains((m, MonthRow.Payroll)))
            {
                cells[MonthRow.Payroll] = new(MonthCellStatus.Todo, "Xem lại", $"Web {payrollNote}");
                tasks.Add(new(MonthRow.Payroll, MonthTaskAction.Upload, $"Xem lại bảng lương tháng {m}", $"Web {payrollNote}", true));
            }
            else if (payroll.Contains((x.Year, m)))
                cells[MonthRow.Payroll] = new(MonthCellStatus.Ok, "✓", "Đã có bảng lương");
            else if (x.Skips.Contains((m, MonthRow.Payroll)))
                cells[MonthRow.Payroll] = new(MonthCellStatus.Ok, "Không có", "Đã báo tháng này không có bảng lương");
            else if (closed)
                cells[MonthRow.Payroll] = new(MonthCellStatus.Wait, "Thiếu", "Kỳ đã chốt khi chưa có bảng lương");
            else
            {
                cells[MonthRow.Payroll] = new(MonthCellStatus.Todo, "Thiếu", "Chưa có bảng lương");
                tasks.Add(new(MonthRow.Payroll, MonthTaskAction.Upload, $"Gửi bảng lương tháng {m}", "Gửi file Excel để web tự hạch toán lương, thuế TNCN và BHXH.", true));
            }

            var contractCount = contracts[(x.Year, m)].Count();
            cells[MonthRow.Contract] = contractCount > 0
                ? new(MonthCellStatus.Ok, contractCount.ToString(), $"Đã có {contractCount} hồ sơ")
                : new(MonthCellStatus.None, "–", "Không có hồ sơ nào. Tháng nào phát sinh mới cần gửi.");

            var questions = snap == null ? 0 : OpenQuestions(snap).Count();
            var stale = snap?.GeneratedAtUtc is { } generated &&
                        x.Statements.Any(s => Covers(s, x.Year, m) && Utc(s.UpdatedAtUtc) > Utc(generated));
            // Có bảng lương mà chưa vào sổ, hoặc vừa gửi bản mới hơn lần phân loại gần nhất.
            var newPayroll = snap?.GeneratedAtUtc is { } last && payroll.Contains((x.Year, m)) &&
                ((payrollNote == null && !snap.Entries.Any(e => e.SourceType == Step5SourceType.Payroll)) ||
                 (x.PayrollSentAt?.GetValueOrDefault((x.Year, m)) is { } sent && Utc(sent) > Utc(last)));
            var newInput = stale ? "sao kê" : "bảng lương";
            stale |= newPayroll;
            var hasInput = invoicesDone || x.Statements.Any(s => Covers(s, x.Year, m));
            if (closed)
                cells[MonthRow.Classify] = new(MonthCellStatus.Ok, "✓", "Đã phân loại xong");
            else if (snap?.GeneratedAtUtc == null || stale)
            {
                cells[MonthRow.Classify] = hasInput
                    ? new(MonthCellStatus.Todo, "Cần chạy", stale ? $"Có {newInput} mới, cần phân loại lại" : "Chưa phân loại")
                    : new(MonthCellStatus.None, "–", "Chưa có dữ liệu để phân loại");
                if (hasInput)
                    tasks.Add(new(MonthRow.Classify, MonthTaskAction.Classify, $"Cho web phân loại tháng {m}",
                        stale ? $"Vừa có thêm {newInput}. Web đọc lại và giữ nguyên những dòng kế toán đã sửa." : "Web tự ghép hóa đơn với giao dịch ngân hàng."));
            }
            else if (questions > 0)
            {
                cells[MonthRow.Classify] = new(MonthCellStatus.Todo, $"Hỏi {questions}", $"{questions} khoản tiền chưa rõ");
                tasks.Add(new(MonthRow.Classify, MonthTaskAction.Answer, $"Trả lời {questions} khoản tiền chưa rõ", "Web chưa biết các khoản này thu, chi cho việc gì."));
            }
            else
            {
                var review = snap.Summary.NeedsReviewCount + snap.Summary.BlockedCount;
                cells[MonthRow.Classify] = review > 0
                    ? new(MonthCellStatus.Wait, "Kế toán", $"Kế toán đang kiểm tra {review} dòng")
                    : new(MonthCellStatus.Ok, "✓", "Đã phân loại xong");
            }

            cells[MonthRow.Amis] = approval == PeriodApprovalStatus.Approved
                ? new(MonthCellStatus.Ok, "✓", "Kế toán đã duyệt, tải được file")
                : tasks.Count == 0
                    ? approval == PeriodApprovalStatus.Submitted
                        ? new(MonthCellStatus.Wait, "Chờ duyệt", "Đã trình, chờ kế toán trưởng duyệt")
                        : new(MonthCellStatus.Wait, "Chờ trình", approval == PeriodApprovalStatus.Rejected
                            ? "Kế toán trưởng trả lại, kế toán cần sửa rồi trình lại" : "Chờ kế toán kiểm tra và trình kế toán trưởng")
                    : new(MonthCellStatus.None, "–", "Có sau khi xong các việc cần làm và kế toán duyệt");
            result.Add(new MonthOverviewDto(m, ended, cells, tasks, approval));
        }
        return result;
    }

    public async Task<List<MoneyQuestionDto>> GetQuestionsAsync(string taxCode, int month, int year, CancellationToken ct)
    {
        var mst = taxCode.Trim();
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct);
        if (snap == null) return [];
        var questions = snap.Entries.Where(IsQuestion).ToList();

        // Nội dung không nói rõ thì gợi ý câu đã trả lời gần nhất cho cùng đối tác. Người dùng vẫn phải nhận.
        var earlier = new Dictionary<(bool, string), string>();
        var need = questions.Where(e => e.CustomerAnswer.Length == 0 && GuessAnswer(e).Length == 0).Select(PartnerKey).Where(k => k.Item2.Length > 0).ToHashSet();
        for (var back = 0; back <= AnswerMemory.Months && need.Count > 0; back++)
        {
            var period = new DateTime(year, month, 1).AddMonths(-back);
            var source = back == 0 ? snap : await step5Repo.GetSnapshotAsync(mst, period.Month, period.Year, ct);
            foreach (var e in (source?.Entries ?? []).Where(e => e.CustomerAnswer.Length > 0 && e.CustomerAnswer != AskAccountant).OrderByDescending(e => e.AnsweredAtUtc))
                if (need.Remove(PartnerKey(e))) earlier[PartnerKey(e)] = e.CustomerAnswer;
        }
        return questions.Select(e => ToQuestion(e, e.CustomerAnswer.Length == 0 ? earlier.GetValueOrDefault(PartnerKey(e), "") : "")).ToList();
    }

    private static (bool, string) PartnerKey(Step5EntryDto e) => AnswerMemory.PartnerKey(e);

    private static MoneyQuestionDto ToQuestion(Step5EntryDto e, string earlier = "")
    {
        var guess = GuessAnswer(e);
        return new(e.EntryId, e.SourceType == Step5SourceType.BankIn, e.DocDate, e.TotalAmount, e.PartnerName,
            Step5ClassificationService.IsForeignBank(e) ? $"(Tiền {e.Currency}) {e.Description}" : e.Description, e.CustomerAnswer,
            guess.Length > 0 ? guess : earlier, guess.Length > 0 ? "CONTENT" : earlier.Length > 0 ? "HISTORY" : "", e.AnsweredBy, e.AnsweredAtUtc, e.AutoAnswered);
    }

    /// <summary>Đoán từ chữ trong nội dung chuyển khoản. Trả về đúng nhãn lựa chọn trên màn hình, không chắc thì để trống.</summary>
    public static string GuessAnswer(Step5EntryDto e)
    {
        var text = $" {Regex.Replace(AmisMasterExcelParser.Norm(e.Description), "[^A-Z0-9]+", " ").Trim()} ";
        bool Has(params string[] words) => words.Any(w => text.Contains($" {w} ", StringComparison.Ordinal));
        var repay = Has("TRA VAY", "TRA NO VAY", "TRA TIEN VAY", "TRA GOC VAY", "TRA GOC", "TAT TOAN", "LAI VAY", "TIEN LAI");
        if (e.SourceType == Step5SourceType.BankIn)
        {
            if (Has("GOP VON")) return "Góp vốn";
            if (Has("HOAN TIEN", "HOAN TRA")) return "Hoàn tiền";
            if (Has("CHUYEN VAY", "CHO VAY", "GIAI NGAN", "TIEN VAY", "HDVV") && !repay) return "Tiền vay";
            if (Has("TAM UNG", "UNG TRUOC")) return "Khách ứng trước";
            return "";
        }
        if (Has("RUT TIEN", "RT NOP QUY", "NOP QUY TIEN MAT")) return "Rút tiền nộp quỹ";
        if (Has("BHXH", "BAO HIEM XA HOI")) return "Nộp BHXH";
        if (Has("NOP THUE")) return "Nộp thuế";
        if (repay) return "Trả tiền vay";
        if (Has("PHI CHUYEN KHOAN", "PHI CHUYEN TIEN", "PHI QUAN LY TAI KHOAN", "PHI SMS", "PHI NGAN HANG")) return "Phí ngân hàng";
        if (Has("TT LUONG", "TRA LUONG", "TIEN LUONG", "CHUYEN LUONG", "LUONG THANG", "LUONG T")) return "Lương";
        if (Has("TAM UNG")) return "Tạm ứng";
        if (Has("HDGK", "NHAN CONG", "THAU PHU", "GIAO KHOAN")) return "Trả thầu phụ, nhân công";
        return Has("HOA DON", "HDON") ? "Mua hàng, đã có hóa đơn" : "";
    }

    /// <summary>
    /// Ghi các câu trả lời kèm dòng tiền trong một lần, để trống là bỏ chọn. Trả về những khoản đã ghi được,
    /// kèm các khoản khác trong tháng được web tự điền hoặc tính lại theo câu vừa ghi.
    /// Không đổi tài khoản Nợ/Có: kế toán quyết định ở Bước 5.
    /// </summary>
    public async Task<List<MoneyQuestionDto>> AnswerAsync(string taxCode, int month, int year, IReadOnlyList<MoneyAnswerRequest> requests, string actor, CancellationToken ct)
    {
        var mst = taxCode.Trim();
        var current = new DateTime(year, month, 1);
        var periods = await AnswerMemory.LoadAsync(step5Repo, mst, current.AddMonths(-AnswerMemory.Months), current.AddMonths(-1), ct);
        IEnumerable<Step5EntryDto> Before(DateTime m) =>
            periods.Where(p => p.Key < m && p.Key >= m.AddMonths(-AnswerMemory.Months)).SelectMany(p => p.Value.Entries);

        var saved = new List<MoneyQuestionDto>();
        var after = await step5Repo.UpdateSnapshotAsync(mst, month, year, snap =>
        {
            saved.Clear();
            if (snap == null) return null;
            foreach (var req in requests)
            {
                var answer = Regex.Replace(req.Answer ?? "", @"[\s·]+", " ").Trim();
                if (answer.Length > 200) throw new InvalidOperationException("Câu trả lời dài quá 200 ký tự.");
                var idx = snap.Entries.FindIndex(e => e.EntryId.Equals(req.EntryId, StringComparison.OrdinalIgnoreCase) && IsQuestion(e));
                // Web đọc lại sao kê giữa lúc người dùng đang xem thì mã dòng có thể đã trỏ sang khoản khác.
                if (idx < 0 || (req.Amount is { } amount && amount != snap.Entries[idx].TotalAmount)) continue;
                if (snap.Approval?.Status is PeriodApprovalStatus.Approved or PeriodApprovalStatus.Submitted)
                    throw new InvalidOperationException("Kế toán đã chốt tháng này nên không sửa được câu trả lời.");
                snap.Entries[idx] = WithAnswer(snap.Entries[idx], answer, actor, DateTime.UtcNow) with { AutoFillOff = answer.Length == 0 };
                saved.Add(ToQuestion(snap.Entries[idx]));
            }
            if (saved.Count == 0) return null;
            var filled = AnswerMemory.Fill(snap.Entries, Before(current));
            saved.AddRange(snap.Entries.Where(e => filled.Contains(e.EntryId)).Select(e => ToQuestion(e)));
            return snap;
        }, ct);
        if (after == null) return saved;

        // Tháng sau đã phân loại từ trước thì cũng được tự điền hoặc tính lại, không phải chạy phân loại lần nữa.
        periods[current] = after;
        var today = DateTime.UtcNow.AddHours(7).Date;
        for (var m = current.AddMonths(1); m <= today && m <= current.AddMonths(AnswerMemory.Months); m = m.AddMonths(1))
        {
            if (await step5Repo.GetSnapshotAsync(mst, m.Month, m.Year, ct) is not { } later) continue;
            periods[m] = later;
            if (AnswerMemory.Locked(later) || AnswerMemory.Fill([.. later.Entries], Before(m)).Count == 0) continue;
            await step5Repo.UpdateSnapshotAsync(mst, m.Month, m.Year, snap =>
                snap != null && !AnswerMemory.Locked(snap) && AnswerMemory.Fill(snap.Entries, Before(m)).Count > 0 ? snap : null, ct);
        }
        return saved;
    }

    public static Step5EntryDto WithAnswer(Step5EntryDto entry, string answer, string actor = "", DateTime? at = null, bool auto = false)
    {
        var reasons = entry.ReviewReason.Split(" · ", StringSplitOptions.RemoveEmptyEntries)
            .Where(r => !r.StartsWith(AnswerPrefix, StringComparison.Ordinal) && !r.StartsWith(AutoAnswerPrefix, StringComparison.Ordinal)).ToList();
        if (answer.Length > 0 && entry.Status == Step5EntryStatus.NeedsReview) reasons.Add((auto ? AutoAnswerPrefix : AnswerPrefix) + answer);
        return entry with
        {
            CustomerAnswer = answer,
            AutoAnswered = auto && answer.Length > 0,
            AnsweredBy = answer.Length > 0 ? actor : "",
            AnsweredAtUtc = answer.Length > 0 ? at : null,
            ReviewReason = string.Join(" · ", reasons)
        };
    }

    internal static bool IsQuestion(Step5EntryDto e) =>
        e.SourceType is Step5SourceType.BankOut or Step5SourceType.BankIn &&
        e.Status == Step5EntryStatus.NeedsReview && e.MatchOrigin == "DEFAULT";

    private static IEnumerable<Step5EntryDto> OpenQuestions(Step5PeriodSnapshotDto snap) =>
        snap.Entries.Where(e => IsQuestion(e) && string.IsNullOrEmpty(e.CustomerAnswer));

    private static List<string> EnabledStreams(MonthOverviewInput x, Func<SyncScheduleEntity, List<string>> pick, string[] fallback)
    {
        var enabled = x.Schedules.Where(s => s.Enabled).SelectMany(pick).Distinct().ToList();
        return enabled.Count > 0 ? enabled : [.. fallback];
    }

    private static bool Covered(IReadOnlyList<SyncCoverageEntry> coverage, List<string> streams, int year, int month) =>
        streams.All(stream =>
        {
            var next = new DateTime(year, month, 1);
            foreach (var c in coverage
                         .Where(c => c.Status == "COMPLETED" && c.Stream.Equals(stream, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(c => c.DateFrom))
            {
                if (c.DateFrom.Date > next) break;
                if (c.DateTo.Date >= next) next = c.DateTo.Date.AddDays(1);
            }
            return next > Last(year, month);
        });

    private static bool Covers(BankStatementRowDto s, int year, int month) =>
        (s.PeriodFrom ?? s.PeriodTo) is { } from && from.Date <= Last(year, month) &&
        (s.PeriodTo ?? from).Date >= new DateTime(year, month, 1);

    private static DateTime Last(int year, int month) => new(year, month, DateTime.DaysInMonth(year, month));

    private static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    private static (int Year, int Month) Period(string fileName)
    {
        var m = StoredPeriodRegex().Match(fileName);
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (0, 0);
    }

    [GeneratedRegex(@"_(20\d{2})(0[1-9]|1[0-2])\.[^.]+$")]
    private static partial Regex StoredPeriodRegex();
}
