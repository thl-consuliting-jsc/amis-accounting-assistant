using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public sealed class ParsedToKhaiAction
    {
        public string Name { get; set; } = "";
        public string Id { get; set; } = "";
        public string Extension { get; set; } = ".xml";
    }

    public sealed class ParsedToKhaiHtmlRow
    {
        public string Id { get; set; } = "";
        public string MaGiaoDich { get; set; } = "";
        public string TenTTHC { get; set; } = "";
        public string ToKhai { get; set; } = "";
        public string KyTinhThue { get; set; } = "";
        public string LoaiToKhai { get; set; } = "";
        public string LanNop { get; set; } = "";
        public string LanBoSung { get; set; } = "";
        public string NgayNopText { get; set; } = "";
        public string NoiNop { get; set; } = "";
        public string TrangThai { get; set; } = "";
        public List<ParsedToKhaiAction> Actions { get; set; } = new();
    }

    public sealed class ParsedThongBaoHtmlRow
    {
        public string Stt { get; set; } = "";
        public string SoThongBao { get; set; } = "";
        public string TieuDe { get; set; } = "";
        public string NgayGui { get; set; } = "";
        public string NguoiGui { get; set; } = "";
        public string DownloadId { get; set; } = "";
    }

    public sealed class ParsedGiayNopTienHtmlRow
    {
        public string MaGiaoDich { get; set; } = "";
        public string MaGiaoDichDs { get; set; } = "";
        public string LanNop { get; set; } = "";
        public string SoGnt { get; set; } = "";
        public string SoTien { get; set; } = "";
        public string LoaiTien { get; set; } = "";
        public string TrangThai { get; set; } = "";
        public string SoChungTu { get; set; } = "";
        public string NgayLapGntText { get; set; } = "";
        public string NgayGuiGNT { get; set; } = "";
        public string NgayNopThue { get; set; } = "";
        public string NgayNopDsChiTiet { get; set; } = "";
        public string HinhThucNop { get; set; } = "";
        public string NganHang { get; set; } = "";
        public string TaiKhoanNganHang { get; set; } = "";
        public string? CtuId { get; set; }
    }

    public static partial class TaxPortalHtmlParser
    {
        private static readonly string[] DateFormats =
        {
            "dd/MM/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "dd/MM/yyyy",
            "d/M/yyyy HH:mm:ss",
            "d/M/yyyy HH:mm",
            "d/M/yyyy",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd"
        };

        public static List<(DateTime From, DateTime To)> SplitByMonth(DateTime from, DateTime to)
        {
            var slices = new List<(DateTime From, DateTime To)>();
            var cursor = from.Date;
            var end = to.Date;
            while (cursor <= end)
            {
                var monthEnd = new DateTime(cursor.Year, cursor.Month, DateTime.DaysInMonth(cursor.Year, cursor.Month));
                var sliceEnd = monthEnd < end ? monthEnd : end;
                slices.Add((cursor, sliceEnd));
                cursor = sliceEnd.AddDays(1);
            }
            return slices;
        }

        public static DateTime ParseDateTimeFlexible(string? text, DateTime? fallback = null)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                string clean = NormalizeSpace(text);
                if (DateTime.TryParseExact(clean, DateFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.AllowWhiteSpaces, out var dt))
                    return dt;
                if (DateTime.TryParse(clean, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt))
                    return dt;
            }
            return fallback ?? DateTime.UtcNow;
        }

        public static string? ExtractMetaContent(string? html, string metaName)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            foreach (Match m in MetaTagRegex().Matches(html))
            {
                string attrs = m.Groups[1].Value;
                if (string.Equals(GetAttr(attrs, "name"), metaName, StringComparison.OrdinalIgnoreCase))
                    return GetAttr(attrs, "content");
            }
            return null;
        }

        public static string? ExtractInputValue(string? html, string inputName)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            foreach (Match m in InputTagRegex().Matches(html))
            {
                string attrs = m.Groups[1].Value;
                if (string.Equals(GetAttr(attrs, "name"), inputName, StringComparison.OrdinalIgnoreCase))
                    return GetAttr(attrs, "value");
            }
            return null;
        }

        public static List<KeyValuePair<string, string>> ExtractFormInputs(string? html)
        {
            var result = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrWhiteSpace(html)) return result;

            var formMatch = FirstFormRegex().Match(html);
            string scope = formMatch.Success ? formMatch.Value : html;
            foreach (Match m in InputTagRegex().Matches(scope))
            {
                string attrs = m.Groups[1].Value;
                string? name = GetAttr(attrs, "name")?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    result.Add(new KeyValuePair<string, string>(name, GetAttr(attrs, "value") ?? ""));
            }
            return result;
        }

        public static string? ExtractFirstValidCqtOption(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            var selectMatch = MaCqtSelectRegex().Match(html);
            string scope = selectMatch.Success ? selectMatch.Groups[1].Value : html;
            foreach (Match m in OptionTagRegex().Matches(scope))
            {
                string? val = GetAttr(m.Groups[1].Value, "value")?.Trim();
                if (!string.IsNullOrWhiteSpace(val) && val != "00")
                    return val;
            }
            return null;
        }

        public static string? ExtractWindowLocationRedirect(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            var m = WindowLocationRegex().Match(html);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        }

        public static string? ExtractCaNhanErrorText(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            var m = TxErrorIdRegex().Match(html);
            if (!m.Success) return null;
            string text = StripHtml(m.Groups[1].Value);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        public static bool IsThueDienTuSystemOrSessionError(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return false;
            string low = html.ToLowerInvariant();
            return low.Contains("lỗi hệ thống")
                || low.Contains("hệ thống gián đoạn")
                || IsThueDienTuSessionExpired(low);
        }

        public static bool IsThueDienTuSessionExpired(string html)
        {
            string low = html.ToLowerInvariant();
            return low.Contains("phiên giao dịch hết hạn")
                || (low.Contains("_username") && low.Contains("_password") && low.Contains("_verifycode"))
                || low.Contains("timeout.jsp")
                || low.Contains("session timeout")
                || low.Contains("corpindexproc");
        }

        public static bool IsThueDienTuWafBlocked(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return false;
            return html.Contains("This question is for testing whether you are a human visitor", StringComparison.OrdinalIgnoreCase)
                || html.Contains("Your support ID is:", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsDichVuCongEmptyPlaceholder(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return true;
            string normalized = NormalizeSpace(html);
            return normalized.Contains("id=\"table-container\"> </div>", StringComparison.OrdinalIgnoreCase)
                && !normalized.Contains("<tbody", StringComparison.OrdinalIgnoreCase);
        }

        public static List<ParsedToKhaiHtmlRow> ParseDichVuCongTable(string html, bool isETax)
        {
            var rows = new List<ParsedToKhaiHtmlRow>();
            if (string.IsNullOrWhiteSpace(html)) return rows;

            var tbodyMatch = TbodyRegex().Match(html);
            string body = tbodyMatch.Success ? tbodyMatch.Groups[1].Value : html;

            foreach (Match tr in TrRegex().Matches(body))
            {
                string rowHtml = tr.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(StripHtml(rowHtml))) continue;

                var tds = TdRegex().Matches(rowHtml).Select(m => m.Groups[1].Value).ToList();
                if (tds.Count == 0) continue;

                string Cell(int idx) => idx >= 0 && idx < tds.Count ? StripHtml(tds[idx]) : "";

                if (isETax)
                {
                    string maGd = Cell(1);
                    if (string.IsNullOrWhiteSpace(maGd) && tds.Count < 4) continue;
                    rows.Add(new ParsedToKhaiHtmlRow
                    {
                        Id = maGd,
                        MaGiaoDich = maGd,
                        TenTTHC = "",
                        ToKhai = Cell(2),
                        KyTinhThue = Cell(3),
                        LoaiToKhai = Cell(4),
                        LanNop = Cell(5),
                        LanBoSung = Cell(6),
                        NgayNopText = Cell(7),
                        NoiNop = Cell(8),
                        TrangThai = Cell(9)
                    });
                }
                else
                {
                    string maGd = Cell(2);
                    if (string.IsNullOrWhiteSpace(maGd) && tds.Count < 5) continue;
                    string tenTthc = tds.Count > 3 ? ExtractFirstSpanOrText(tds[3]) : "";
                    string trangThai = tds.Count > 11 ? ExtractBadgeOrText(tds[11]) : "";
                    rows.Add(new ParsedToKhaiHtmlRow
                    {
                        Id = maGd,
                        MaGiaoDich = maGd,
                        TenTTHC = tenTthc,
                        ToKhai = Cell(4),
                        KyTinhThue = Cell(5),
                        LoaiToKhai = Cell(6),
                        LanBoSung = Cell(7),
                        LanNop = Cell(8),
                        NoiNop = Cell(9),
                        NgayNopText = Cell(10),
                        TrangThai = trangThai
                    });
                }
            }

            return rows;
        }

        public static List<ThongBaoEntity> ParseDichVuCongNotifications(string html)
        {
            var result = new List<ThongBaoEntity>();
            if (string.IsNullOrWhiteSpace(html)) return result;

            // Match each modal-content block or scan from modal-title containing "Xem thông báo"
            var modalSplits = html.Split("modal-content", StringSplitOptions.RemoveEmptyEntries);
            foreach (var block in modalSplits)
            {
                if (!block.Contains("Xem thông báo", StringComparison.OrdinalIgnoreCase)) continue;

                foreach (Match linkMatch in DownloadThongBaoLinkRegex().Matches(block))
                {
                    string idTbao = (GetAttr(linkMatch.Groups[1].Value, "data-id") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(idTbao)) continue;

                    // Look backwards in the current .row for fw-bold and its next div
                    int start = Math.Max(0, linkMatch.Index - 1500);
                    string rowContext = block.Substring(start, linkMatch.Index - start);
                    int lastRowIdx = rowContext.LastIndexOf("class=\"row", StringComparison.OrdinalIgnoreCase);
                    if (lastRowIdx >= 0) rowContext = rowContext[lastRowIdx..];

                    string tieuDe = "";
                    string ngayGui = "";
                    var fwMatch = FwBoldWithNextDivRegex().Match(rowContext);
                    if (fwMatch.Success)
                    {
                        tieuDe = StripHtml(fwMatch.Groups[1].Value);
                        ngayGui = StripHtml(fwMatch.Groups[2].Value);
                    }

                    result.Add(new ThongBaoEntity
                    {
                        Id = Guid.NewGuid().ToString(),
                        Stt = (result.Count + 1).ToString(CultureInfo.InvariantCulture),
                        SoThongBao = idTbao,
                        TieuDe = tieuDe,
                        NgayGui = ngayGui,
                        NguoiGui = "",
                        FileUrl = ""
                    });
                }
            }

            return result;
        }

        public static (string SessionId, string ProcessorId, List<ParsedToKhaiHtmlRow> Rows) ParseThueDienTuToKhaiTable(string html)
        {
            var rows = new List<ParsedToKhaiHtmlRow>();
            if (string.IsNullOrWhiteSpace(html)) return ("", "", rows);

            string sessionId = ExtractInputValue(html, "dse_sessionId") ?? "";
            string processorId = ExtractInputValue(html, "dse_processorId") ?? "";

            var bodyMatch = AllResultTableBodyRegex().Match(html);
            if (!bodyMatch.Success) return (sessionId, processorId, rows);

            foreach (Match tr in TrRegex().Matches(bodyMatch.Groups[1].Value))
            {
                string rowHtml = tr.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(StripHtml(rowHtml))) continue;

                var tds = TdRegex().Matches(rowHtml).Select(m => m.Groups[1].Value).ToList();
                if (tds.Count == 0) continue;

                string Cell(int idx) => idx >= 0 && idx < tds.Count ? StripHtml(tds[idx]) : "";
                var actions = new List<ParsedToKhaiAction>();

                foreach (Match m in DownloadTkhaiRegex().Matches(rowHtml))
                    actions.Add(new ParsedToKhaiAction { Name = "downloadTkhai", Id = m.Groups[1].Value, Extension = ".xml" });
                foreach (Match m in DownloadBkeRegex().Matches(rowHtml))
                    actions.Add(new ParsedToKhaiAction { Name = "downloadBke", Id = m.Groups[1].Value, Extension = ".pdf" });

                string maGd = Cell(1);
                rows.Add(new ParsedToKhaiHtmlRow
                {
                    Id = !string.IsNullOrWhiteSpace(maGd) ? maGd : (actions.FirstOrDefault()?.Id ?? ""),
                    MaGiaoDich = maGd,
                    ToKhai = Cell(2),
                    KyTinhThue = Cell(3),
                    LoaiToKhai = Cell(4),
                    LanNop = Cell(5),
                    LanBoSung = Cell(6),
                    NgayNopText = Cell(7),
                    NoiNop = Cell(9),
                    TrangThai = Cell(10),
                    Actions = actions
                });
            }

            return (sessionId, processorId, rows);
        }

        public static List<ParsedThongBaoHtmlRow> ParseThueDienTuThongBaoTable(string html)
        {
            var rows = new List<ParsedThongBaoHtmlRow>();
            if (string.IsNullOrWhiteSpace(html)) return rows;

            var tblMatch = TblTracuuTbodyRegex().Match(html);
            if (!tblMatch.Success) return rows;

            foreach (Match tr in TrRegex().Matches(tblMatch.Groups[1].Value))
            {
                string rowHtml = tr.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(StripHtml(rowHtml))) continue;

                var tds = TdRegex().Matches(rowHtml).Select(m => m.Groups[1].Value).ToList();
                if (tds.Count == 0) continue;

                string Cell(int idx) => idx >= 0 && idx < tds.Count ? StripHtml(tds[idx]) : "";
                string downloadId = "";
                string soThongBao = Cell(1);
                if (tds.Count > 1)
                {
                    var dlMatch = DownloadFileRegex().Match(tds[1]);
                    if (dlMatch.Success) downloadId = dlMatch.Groups[1].Value;
                }

                rows.Add(new ParsedThongBaoHtmlRow
                {
                    Stt = Cell(0),
                    SoThongBao = soThongBao,
                    TieuDe = Cell(2),
                    NgayGui = Cell(3),
                    NguoiGui = Cell(4),
                    DownloadId = downloadId
                });
            }

            return rows;
        }

        public static (string SessionId, string ProcessorId, int TotalPages, List<ParsedGiayNopTienHtmlRow> Rows)
            ParseThueDienTuGiayNopTienTable(string html)
        {
            var rows = new List<ParsedGiayNopTienHtmlRow>();
            if (string.IsNullOrWhiteSpace(html)) return ("", "", 1, rows);

            string sessionId = ExtractInputValue(html, "dse_sessionId") ?? "";
            string processorId = ExtractInputValue(html, "dse_processorId") ?? "";
            int totalPages = 1;
            var pageMatch = TotalPagesRegex().Match(html);
            if (pageMatch.Success && int.TryParse(pageMatch.Groups[1].Value, out int parsedPages) && parsedPages > 0)
                totalPages = parsedPages;

            var bodyMatch = AllResultTableBodyRegex().Match(html);
            if (!bodyMatch.Success) return (sessionId, processorId, totalPages, rows);

            foreach (Match tr in TrRegex().Matches(bodyMatch.Groups[1].Value))
            {
                string rowHtml = tr.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(StripHtml(rowHtml))) continue;

                var tds = TdRegex().Matches(rowHtml).Select(m => m.Groups[1].Value).ToList();
                if (tds.Count == 0) continue;

                string Cell(int idx) => idx >= 0 && idx < tds.Count ? StripHtml(tds[idx]) : "";
                var ctuMatch = DownloadGntNumericRegex().Match(rowHtml);

                rows.Add(new ParsedGiayNopTienHtmlRow
                {
                    MaGiaoDich = Cell(1),
                    MaGiaoDichDs = Cell(2),
                    LanNop = Cell(3),
                    SoGnt = Cell(4),
                    SoTien = Cell(5),
                    LoaiTien = Cell(6),
                    TrangThai = Cell(7),
                    SoChungTu = Cell(8),
                    NgayLapGntText = Cell(9),
                    NgayGuiGNT = Cell(10),
                    NgayNopThue = Cell(11),
                    NgayNopDsChiTiet = Cell(14),
                    HinhThucNop = Cell(15),
                    NganHang = Cell(16),
                    TaiKhoanNganHang = Cell(17),
                    CtuId = ctuMatch.Success ? ctuMatch.Groups[1].Value : null
                });
            }

            return (sessionId, processorId, totalPages, rows);
        }

        public static (string SessionId, string ProcessorId, List<ParsedToKhaiHtmlRow> Rows) ParseCaNhanToKhaiTable(string html)
        {
            var rows = new List<ParsedToKhaiHtmlRow>();
            if (string.IsNullOrWhiteSpace(html)) return ("", "", rows);

            string sessionId = ExtractInputValue(html, "dse_sessionId") ?? "";
            string processorId = ExtractInputValue(html, "dse_processorId") ?? "";

            var tblMatch = ConfirmTableRegex().Match(html);
            string scope = tblMatch.Success ? tblMatch.Groups[1].Value : html;

            int idx = 0;
            foreach (Match tr in TrRegex().Matches(scope))
            {
                if (idx++ == 0) continue; // skip header row
                string rowHtml = tr.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(StripHtml(rowHtml))) continue;

                var tds = TdRegex().Matches(rowHtml).Select(m => m.Groups[1].Value).ToList();
                if (tds.Count == 0) continue;

                string Cell(int idxCell) => idxCell >= 0 && idxCell < tds.Count ? StripHtml(tds[idxCell]) : "";
                var actions = new List<ParsedToKhaiAction>();
                foreach (Match dl in DownloadGntStringPairRegex().Matches(rowHtml))
                {
                    actions.Add(new ParsedToKhaiAction
                    {
                        Name = "download_to_khai",
                        Id = dl.Groups[1].Value,
                        Extension = string.IsNullOrWhiteSpace(dl.Groups[2].Value) ? ".xml" : ".xml"
                    });
                }

                string maGd = Cell(1);
                rows.Add(new ParsedToKhaiHtmlRow
                {
                    Id = !string.IsNullOrWhiteSpace(maGd) ? maGd : (actions.FirstOrDefault()?.Id ?? ""),
                    MaGiaoDich = maGd,
                    ToKhai = Cell(2),
                    KyTinhThue = Cell(3),
                    LoaiToKhai = Cell(6),
                    LanNop = Cell(7),
                    LanBoSung = Cell(8) != "" ? Cell(8) : Cell(7),
                    NgayNopText = Cell(9),
                    NoiNop = Cell(10),
                    TrangThai = Cell(11),
                    Actions = actions
                });
            }

            return (sessionId, processorId, rows);
        }

        private static string ExtractFirstSpanOrText(string tdHtml)
        {
            var span = FirstSpanRegex().Match(tdHtml);
            return span.Success ? StripHtml(span.Groups[1].Value) : StripHtml(tdHtml);
        }

        private static string ExtractBadgeOrText(string tdHtml)
        {
            var badge = BadgeRegex().Match(tdHtml);
            return badge.Success ? StripHtml(badge.Groups[1].Value) : StripHtml(tdHtml);
        }

        private static string? GetAttr(string attrs, string attrName)
        {
            var m = Regex.Match(attrs, $@"\b{Regex.Escape(attrName)}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))",
                RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string val = m.Groups[1].Success ? m.Groups[1].Value :
                m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            return WebUtility.HtmlDecode(val);
        }

        public static string StripHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            string noTags = HtmlTagRegex().Replace(html, " ");
            return NormalizeSpace(WebUtility.HtmlDecode(noTags));
        }

        private static string NormalizeSpace(string s) => MultiSpaceRegex().Replace(s, " ").Trim();

        [GeneratedRegex(@"<meta\b([^>]*)>", RegexOptions.IgnoreCase)]
        private static partial Regex MetaTagRegex();

        [GeneratedRegex(@"<input\b([^>]*)>", RegexOptions.IgnoreCase)]
        private static partial Regex InputTagRegex();

        [GeneratedRegex(@"<form\b[\s\S]*?</form>", RegexOptions.IgnoreCase)]
        private static partial Regex FirstFormRegex();

        [GeneratedRegex(@"<select\b[^>]*id\s*=\s*[""']maCQTNoiNop[""'][^>]*>([\s\S]*?)</select>", RegexOptions.IgnoreCase)]
        private static partial Regex MaCqtSelectRegex();

        [GeneratedRegex(@"<option\b([^>]*)>", RegexOptions.IgnoreCase)]
        private static partial Regex OptionTagRegex();

        [GeneratedRegex(@"window\.location\.href\s*=\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase)]
        private static partial Regex WindowLocationRegex();

        [GeneratedRegex(@"id\s*=\s*[""']txErrorId[""'][^>]*>([\s\S]*?)</", RegexOptions.IgnoreCase)]
        private static partial Regex TxErrorIdRegex();

        [GeneratedRegex(@"<tbody\b[^>]*>([\s\S]*?)</tbody>", RegexOptions.IgnoreCase)]
        private static partial Regex TbodyRegex();

        [GeneratedRegex(@"id\s*=\s*[""']allResultTableBody[""'][^>]*>([\s\S]*?)</tbody>", RegexOptions.IgnoreCase)]
        private static partial Regex AllResultTableBodyRegex();

        [GeneratedRegex(@"<table\b[^>]*id\s*=\s*[""']tbl_tracuu[""'][^>]*>[\s\S]*?<tbody\b[^>]*>([\s\S]*?)</tbody>", RegexOptions.IgnoreCase)]
        private static partial Regex TblTracuuTbodyRegex();

        [GeneratedRegex(@"<table\b[^>]*class\s*=\s*[""'][^""']*confirm_table[^""']*[""'][^>]*>([\s\S]*?)</table>", RegexOptions.IgnoreCase)]
        private static partial Regex ConfirmTableRegex();

        [GeneratedRegex(@"<tr\b[^>]*>([\s\S]*?)</tr>", RegexOptions.IgnoreCase)]
        private static partial Regex TrRegex();

        [GeneratedRegex(@"<td\b[^>]*>([\s\S]*?)</td>", RegexOptions.IgnoreCase)]
        private static partial Regex TdRegex();

        [GeneratedRegex(@"<span\b[^>]*>([\s\S]*?)</span>", RegexOptions.IgnoreCase)]
        private static partial Regex FirstSpanRegex();

        [GeneratedRegex(@"<[^>]*class\s*=\s*[""'][^""']*\bbadge\b[^""']*[""'][^>]*>([\s\S]*?)</", RegexOptions.IgnoreCase)]
        private static partial Regex BadgeRegex();

        [GeneratedRegex(@"<a\b([^>]*\bdownloadThongBao\b[^>]*)>", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadThongBaoLinkRegex();

        [GeneratedRegex(@"class\s*=\s*[""'][^""']*\bfw-bold\b[^""']*[""'][^>]*>([\s\S]*?)</div>\s*<div[^>]*>([\s\S]*?)</div>", RegexOptions.IgnoreCase)]
        private static partial Regex FwBoldWithNextDivRegex();

        [GeneratedRegex(@"downloadTkhai\('([^']+)'\)", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadTkhaiRegex();

        [GeneratedRegex(@"downloadBke\('([^']+)'\)", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadBkeRegex();

        [GeneratedRegex(@"downloadFile\('([^']+)'\)", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadFileRegex();

        [GeneratedRegex(@"downloadGNT\((\d+)\)", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadGntNumericRegex();

        [GeneratedRegex(@"downloadGNT\('([^']+)','([^']+)'\)", RegexOptions.IgnoreCase)]
        private static partial Regex DownloadGntStringPairRegex();

        [GeneratedRegex(@"Trang\s*\d+\s*/\s*<b>(\d+)</b>", RegexOptions.IgnoreCase)]
        private static partial Regex TotalPagesRegex();

        [GeneratedRegex(@"<[^>]+>")]
        private static partial Regex HtmlTagRegex();

        [GeneratedRegex(@"\s+")]
        private static partial Regex MultiSpaceRegex();
    }
}
