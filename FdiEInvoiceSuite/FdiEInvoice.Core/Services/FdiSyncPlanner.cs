using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public sealed record PlannedSyncChunk(
        string Stream,
        DateTime DateFrom,
        DateTime DateTo,
        string SyncDepth,
        string Reason, // MISSING_GAP | OVERLAP_STATUS | ONBOARDING_FAST | ONBOARDING_BACKFILL
        bool Skipped = false);

    public sealed record ErrorRetryDecision(
        string Category, // NEED_REAUTH | TRANSIENT | EXHAUSTED_SLOT
        bool ShouldRetry,
        int NextRetryCount,
        DateTime? NextRetryAtUtc,
        string UserMessage);

    public static class FdiSyncPlanner
    {
        private static readonly int[] RetryBackoffMinutes = { 5, 15, 45, 120 };

        public static TimeZoneInfo VietnamTimeZone
        {
            get
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
                catch
                {
                    try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"); }
                    catch { return TimeZoneInfo.Local; }
                }
            }
        }

        public static DateTime ResolveOnboardingStartDate(string? scope, DateTime today, DateTime? customFrom = null)
        {
            today = today.Date;
            return scope?.Trim().ToUpperInvariant() switch
            {
                "CURRENT_QUARTER" => new DateTime(today.Year, ((today.Month - 1) / 3) * 3 + 1, 1),
                "TWO_YEARS" => new DateTime(today.Year - 1, 1, 1),
                "CUSTOM" when customFrom.HasValue && customFrom.Value.Date <= today => customFrom.Value.Date,
                _ => new DateTime(today.Year, 1, 1) // Mặc định: Từ đầu năm tài chính hiện tại (01/01/YYYY)
            };
        }

        public static bool IsTaxPeakSeason(DateTime localDate)
        {
            int day = localDate.Day;
            int month = localDate.Month;
            // Cao điểm tờ khai tháng: từ 15 -> 22 hàng tháng (hạn nộp ngày 20 + chờ thông báo CQT)
            if (day is >= 15 and <= 22) return true;
            // Cao điểm tờ khai quý: cuối quý & tuần cuối/đầu tháng đầu quý mới (hạn ngày 30/31)
            if (month is 1 or 4 or 7 or 10 && (day >= 25 || day <= 2)) return true;
            if (month is 3 or 6 or 9 or 12 && day >= 28) return true;
            return false;
        }

        public static HashSet<DateTime> BuildCompletedDaySet(
            IEnumerable<SyncCoverageEntry> entries,
            string stream,
            string requiredDepth)
        {
            string normStream = FdiSyncStreamConstants.Normalize(stream);
            bool needFull = FdiSyncDepthConstants.Normalize(requiredDepth) == FdiSyncDepthConstants.Full;
            var set = new HashSet<DateTime>();

            foreach (var e in entries)
            {
                if (!e.Stream.Equals(normStream, StringComparison.OrdinalIgnoreCase)) continue;
                if (!e.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase)) continue;
                if (needFull && !FdiSyncDepthConstants.Normalize(e.SyncDepth).Equals(FdiSyncDepthConstants.Full, StringComparison.OrdinalIgnoreCase))
                    continue;

                DateTime start = e.DateFrom.Date;
                DateTime end = e.DateTo.Date;
                if (start > end) continue;
                for (DateTime d = start; d <= end; d = d.AddDays(1))
                    set.Add(d);
            }

            return set;
        }

        public static StreamCoverageSummaryDto ComputeStreamSummary(
            string stream,
            bool enabled,
            DateTime anchorFrom,
            DateTime today,
            int overlapDays,
            string requiredDepth,
            IReadOnlyCollection<SyncCoverageEntry> allCoverage)
        {
            string normStream = FdiSyncStreamConstants.Normalize(stream);
            anchorFrom = anchorFrom.Date;
            today = today.Date;
            if (anchorFrom > today) anchorFrom = today;

            var streamEntries = allCoverage
                .Where(x => x.Stream.Equals(normStream, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.UpdatedAt)
                .ToList();

            var covered = BuildCompletedDaySet(streamEntries, normStream, requiredDepth);

            // Watermark chỉ tiến lên khi tất cả các ngày liên tục từ anchorFrom đến ngày đó đều COMPLETED
            DateTime? watermark = null;
            for (DateTime d = anchorFrom; d <= today; d = d.AddDays(1))
            {
                if (covered.Contains(d)) watermark = d;
                else break;
            }

            int missingCount = 0;
            DateTime? firstMissing = null;
            for (DateTime d = anchorFrom; d <= today; d = d.AddDays(1))
            {
                if (!covered.Contains(d))
                {
                    missingCount++;
                    firstMissing ??= d;
                }
            }

            DateTime overlapStart = today.AddDays(-Math.Max(0, overlapDays));
            if (overlapStart < anchorFrom) overlapStart = anchorFrom;

            DateTime plannedFrom = firstMissing.HasValue && firstMissing.Value < overlapStart
                ? firstMissing.Value
                : overlapStart;

            var latest = streamEntries.FirstOrDefault();
            return new StreamCoverageSummaryDto
            {
                Stream = normStream,
                StreamLabel = FdiSyncStreamConstants.DisplayName(normStream),
                Enabled = enabled,
                ConfirmedWatermark = watermark,
                MissingDaysCount = missingCount,
                PlannedFrom = enabled ? plannedFrom : null,
                PlannedTo = enabled ? today : null,
                LastStatus = latest?.Status ?? "NONE",
                LastError = latest?.ErrorMessage
            };
        }

        /// <summary>
        /// Lập danh sách các lát cắt (chunk) cho lượt chạy định kỳ hàng ngày / chạy bù khi sang ngày mới:
        /// - Các ngày CHƯA COMPLETED (bị lỗi hôm trước, tắt máy, hoặc mới bật thêm luồng mới) -> chạy FULL để bù đủ 100%.
        /// - Các ngày ĐÃ COMPLETED nhưng nằm trong biên gối đầu OverlapDays -> quét STATUS_ONLY (kiểm tra Hủy/Thay thế, không tải lại XML đã có).
        /// </summary>
        public static List<PlannedSyncChunk> PlanIncrementalRun(
            IEnumerable<string> enabledStreams,
            DateTime anchorFrom,
            DateTime today,
            int overlapDays,
            int chunkDays,
            string requiredDepth,
            IReadOnlyCollection<SyncCoverageEntry> existingCoverage)
        {
            anchorFrom = anchorFrom.Date;
            today = today.Date;
            if (anchorFrom > today) anchorFrom = today;
            int stepDays = Math.Clamp(chunkDays, 1, 30);
            string normDepth = FdiSyncDepthConstants.Normalize(requiredDepth);
            DateTime overlapStart = today.AddDays(-Math.Max(0, overlapDays));
            if (overlapStart < anchorFrom) overlapStart = anchorFrom;

            var chunks = new List<PlannedSyncChunk>();

            foreach (string rawStream in enabledStreams)
            {
                string stream = FdiSyncStreamConstants.Normalize(rawStream);
                int maxWindow = FdiSyncStreamConstants.IsInvoiceStream(stream) ? stepDays : Math.Max(stepDays, 30);
                var covered = BuildCompletedDaySet(existingCoverage, stream, normDepth);

                for (DateTime cursor = anchorFrom; cursor <= today;)
                {
                    bool isMissing = !covered.Contains(cursor);
                    bool inOverlap = cursor >= overlapStart;

                    if (!isMissing && !inOverlap)
                    {
                        cursor = cursor.AddDays(1);
                        continue;
                    }

                    DateTime monthLimit = FdiSyncStreamConstants.IsInvoiceStream(stream)
                        ? new DateTime(cursor.Year, cursor.Month, DateTime.DaysInMonth(cursor.Year, cursor.Month))
                        : today;

                    DateTime end = cursor;
                    while (end < today &&
                           end < monthLimit &&
                           (end - cursor).Days + 1 < maxWindow &&
                           (!covered.Contains(end.AddDays(1))) == isMissing &&
                           (isMissing || (end.AddDays(1) >= overlapStart) == inOverlap))
                    {
                        end = end.AddDays(1);
                    }

                    chunks.Add(new PlannedSyncChunk(
                        Stream: stream,
                        DateFrom: cursor,
                        DateTo: end,
                        SyncDepth: isMissing ? normDepth : FdiSyncDepthConstants.StatusOnly,
                        Reason: isMissing ? "MISSING_GAP" : "OVERLAP_STATUS",
                        Skipped: false));

                    cursor = end.AddDays(1);
                }
            }

            return chunks;
        }

        /// <summary>
        /// Khởi tạo lần đầu cho công ty mới đăng nhập (Cold-Start Onboarding):
        /// Chia nhỏ theo chunkDays và ĐẢO CHIỀU chạy từ HÔM NAY lùi về quá khứ (Newest-First)!
        /// Những chunk đã COMPLETED trước đó (nếu bị ngắt giữa chừng) được đánh dấu Skipped = true để nhảy qua ngay.
        /// </summary>
        public static List<PlannedSyncChunk> PlanOnboardingBackfill(
            IEnumerable<string> enabledStreams,
            DateTime fromDate,
            DateTime toDate,
            int chunkDays,
            string requiredDepth,
            IReadOnlyCollection<SyncCoverageEntry> existingCoverage)
        {
            fromDate = fromDate.Date;
            toDate = toDate.Date;
            if (fromDate > toDate) throw new ArgumentException("Khoảng ngày khởi tạo không hợp lệ.");

            int stepDays = Math.Clamp(chunkDays, 3, 30);
            string normDepth = FdiSyncDepthConstants.Normalize(requiredDepth);
            DateTime fastReadyFloor = new DateTime(toDate.Year, toDate.Month, 1);

            var forwardSlices = new List<(DateTime Start, DateTime End)>();
            for (DateTime cursor = toDate; cursor >= fromDate;)
            {
                DateTime start = cursor.AddDays(-(stepDays - 1));
                DateTime monthStart = new DateTime(cursor.Year, cursor.Month, 1);
                if (start < monthStart) start = monthStart;
                if (start < fromDate) start = fromDate;

                forwardSlices.Add((start, cursor));
                cursor = start.AddDays(-1);
            }

            var plan = new List<PlannedSyncChunk>();
            var streams = enabledStreams.Select(FdiSyncStreamConstants.Normalize).Distinct().ToArray();

            // Đưa toàn bộ các lát tháng hiện tại (Fast-Ready) lên đầu tiên cho mọi luồng, sau đó mới lùi dần về các tháng cũ
            foreach (var (start, end) in forwardSlices)
            {
                bool isFastPhase = end >= fastReadyFloor;
                foreach (string stream in streams)
                {
                    var covered = BuildCompletedDaySet(existingCoverage, stream, normDepth);
                    bool allCovered = Enumerable.Range(0, (end - start).Days + 1)
                        .All(offset => covered.Contains(start.AddDays(offset)));

                    plan.Add(new PlannedSyncChunk(
                        Stream: stream,
                        DateFrom: start,
                        DateTo: end,
                        SyncDepth: normDepth,
                        Reason: isFastPhase ? "ONBOARDING_FAST" : "ONBOARDING_BACKFILL",
                        Skipped: allCovered));
                }
            }

            return plan;
        }

        public static ErrorRetryDecision ClassifyErrorAndComputeRetry(
            string? errorMessage,
            int currentRetryCount,
            DateTime nowUtc)
        {
            string msg = errorMessage ?? "";
            bool isAuthError =
                msg.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Thiếu token", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Chưa đăng nhập", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("hết hạn", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("mật khẩu", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("WAF", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Phiên captcha không tồn tại", StringComparison.OrdinalIgnoreCase);

            if (isAuthError)
            {
                return new ErrorRetryDecision(
                    Category: "NEED_REAUTH",
                    ShouldRetry: false,
                    NextRetryCount: 0,
                    NextRetryAtUtc: null,
                    UserMessage: "Phiên đăng nhập / Token cổng Thuế đã hết hạn. Đã tạm dừng tự động thử lại để bảo vệ tài khoản; kết nối lại hệ thống sẽ tự chạy bù ngay.");
            }

            if (currentRetryCount < RetryBackoffMinutes.Length)
            {
                int waitMinutes = RetryBackoffMinutes[currentRetryCount];
                return new ErrorRetryDecision(
                    Category: "TRANSIENT",
                    ShouldRetry: true,
                    NextRetryCount: currentRetryCount + 1,
                    NextRetryAtUtc: nowUtc.AddMinutes(waitMinutes),
                    UserMessage: $"Lỗi tạm thời từ cổng Thuế/mạng. Sẽ tự động thử lại lần {currentRetryCount + 1}/{RetryBackoffMinutes.Length} sau {waitMinutes} phút.");
            }

            return new ErrorRetryDecision(
                Category: "EXHAUSTED_SLOT",
                ShouldRetry: false,
                NextRetryCount: currentRetryCount,
                NextRetryAtUtc: null,
                UserMessage: "Đã hết lượt thử lại trong khung giờ này. Các ngày chưa hoàn tất đã được giữ mốc để tự động lấy bù ở khung giờ tiếp theo.");
        }

        public static DateTime? ComputeNextScheduledAtUtc(SyncScheduleEntity schedule, DateTime nowUtc)
        {
            if (!schedule.Enabled) return null;

            var tz = VietnamTimeZone;
            DateTime nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz);

            var slots = (schedule.TimeSlots is { Count: > 0 } ? schedule.TimeSlots : new List<string> { "12:00" })
                .Select(ParseTimeSlot)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();

            if (slots.Length == 0) slots = new[] { new TimeSpan(12, 0, 0) };

            var allowedDays = schedule.DaysOfWeek is { Count: > 0 }
                ? schedule.DaysOfWeek.Select(d => ((d % 7) + 7) % 7).ToHashSet()
                : new HashSet<int> { 1, 2, 3, 4, 5 };

            string freq = (schedule.Frequency ?? "DAILY").Trim().ToUpperInvariant();

            for (int dayOffset = 0; dayOffset <= 35; dayOffset++)
            {
                DateTime candidateDate = nowLocal.Date.AddDays(dayOffset);
                int dow = (int)candidateDate.DayOfWeek; // 0=Sunday .. 6=Saturday

                bool dayAllowed = freq switch
                {
                    "ONCE" => dayOffset == 0 || dayOffset == 1,
                    "DAILY" => schedule.DaysOfWeek is { Count: > 0 } ? allowedDays.Contains(dow) : true,
                    "MONTHLY" => candidateDate.Day == 1,
                    "TAX_SEASON_HYBRID" => IsTaxPeakSeason(candidateDate)
                        ? dow is >= 1 and <= 6 // Mùa cao điểm thuế: chạy hàng ngày T2-T7
                        : dow == 1,            // Ngày thường: chạy sáng Thứ 2 đầu tuần
                    "WEEKLY" => allowedDays.Contains(dow),
                    _ => allowedDays.Contains(dow)
                };

                if (!dayAllowed) continue;

                foreach (var slot in slots)
                {
                    DateTime candidateLocal = candidateDate.Add(slot);
                    if (candidateLocal > nowLocal.AddSeconds(5))
                    {
                        return TimeZoneInfo.ConvertTimeToUtc(
                            DateTime.SpecifyKind(candidateLocal, DateTimeKind.Unspecified), tz);
                    }
                }
            }

            return nowUtc.AddHours(24);
        }

        public static bool IsScheduleDueOrMissedOnStartup(SyncScheduleEntity schedule, DateTime nowUtc)
        {
            if (!schedule.Enabled) return false;
            if (schedule.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase))
                return false;

            if (schedule.NextRetryAt.HasValue && schedule.NextRetryAt.Value <= nowUtc)
                return true;

            if (schedule.NextScheduledAt.HasValue && schedule.NextScheduledAt.Value <= nowUtc)
                return true;

            if (!schedule.CatchUpOnStartup) return false;

            // Kiểm tra nếu hôm nay có khung giờ đã qua mà hôm nay chưa chạy lần nào (ví dụ hẹn 12:00 nhưng 14:00 mới mở phần mềm)
            var tz = VietnamTimeZone;
            DateTime nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz);
            var allowedDays = schedule.DaysOfWeek is { Count: > 0 }
                ? schedule.DaysOfWeek.Select(d => ((d % 7) + 7) % 7).ToHashSet()
                : new HashSet<int> { 1, 2, 3, 4, 5 };

            if (!allowedDays.Contains((int)nowLocal.DayOfWeek)) return false;

            var passedSlots = (schedule.TimeSlots ?? new List<string> { "12:00" })
                .Select(ParseTimeSlot)
                .Where(s => s.HasValue && nowLocal.Date.Add(s.Value) <= nowLocal)
                .Select(s => nowLocal.Date.Add(s!.Value))
                .ToList();

            if (passedSlots.Count == 0) return false;

            DateTime latestPassedLocal = passedSlots.Max();
            DateTime latestPassedUtc = TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(latestPassedLocal, DateTimeKind.Unspecified), tz);

            return !schedule.LastRunAt.HasValue || schedule.LastRunAt.Value < latestPassedUtc;
        }

        public static TimeSpan? ParseTimeSlot(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (TimeSpan.TryParseExact(raw.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out var ts) &&
                ts >= TimeSpan.Zero && ts < TimeSpan.FromHours(24))
                return ts;
            return null;
        }
    }
}
