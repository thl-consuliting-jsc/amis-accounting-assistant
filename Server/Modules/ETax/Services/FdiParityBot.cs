using System;
using System.Collections.Generic;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    /// <summary>
    /// Bot đối chiếu tự động (Golden Parity Verifier):
    /// So khớp 1-1 từng hóa đơn, số tiền, trạng thái và chi tiết dòng hàng giữa App C# và dữ liệu chuẩn FDI.
    /// </summary>
    public static class FdiParityBot
    {
        public static ParityReport CompareInvoices(string companyTaxCode, IReadOnlyList<FdiInvoiceEntity> expectedFdi, IReadOnlyList<FdiInvoiceEntity> actualCSharp)
        {
            var report = new ParityReport
            {
                CompanyTaxCode = companyTaxCode,
                ExpectedCount = expectedFdi.Count,
                ActualCount = actualCSharp.Count
            };

            // Invoice numbers and symbols may coincide across suppliers. Consume each
            // matched record once, so a duplicate cannot mask a missing invoice.
            static string KeyOf(FdiInvoiceEntity x) => $"{x.InvoiceType}|{x.Nbmst?.Trim()}|{x.Khmshdon}|{x.Khhdon}|{x.Shdon}";
            var actualMap = actualCSharp.GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new Queue<FdiInvoiceEntity>(g), StringComparer.OrdinalIgnoreCase);

            foreach (var exp in expectedFdi)
            {
                string key = KeyOf(exp);
                if (!actualMap.TryGetValue(key, out var group) || !group.TryDequeue(out var act))
                {
                    report.Differences.Add(new ParityDiffItem
                    {
                        InvoiceKey = key,
                        Field = "MISSING_IN_CSHARP",
                        ExpectedFdi = "Tồn tại trong FDI",
                        ActualCSharp = "Thiếu bản ghi"
                    });
                    continue;
                }

                int beforeDiffs = report.Differences.Count;
                CheckStr(report, key, "nbmst", exp.Nbmst, act.Nbmst);
                CheckStr(report, key, "nmmst", exp.Nmmst, act.Nmmst);
                CheckNum(report, key, "tthai", exp.Tthai, act.Tthai);
                CheckStr(report, key, "tdlap", FdiInvoiceAuditEngine.SafeDate(exp.Tdlap), FdiInvoiceAuditEngine.SafeDate(act.Tdlap));
                CheckStr(report, key, "dvtte", exp.Dvtte, act.Dvtte);
                CheckDouble(report, key, "tgia", exp.Tgia ?? 1, act.Tgia ?? 1, 0.000001);
                CheckBool(report, key, "isNotForDeclaration", exp.IsNotForDeclaration, act.IsNotForDeclaration);
                CheckDouble(report, key, "tgtcthue", exp.Tgtcthue ?? 0, act.Tgtcthue ?? 0);
                CheckDouble(report, key, "tgtthue", exp.Tgtthue ?? 0, act.Tgtthue ?? 0);
                CheckDouble(report, key, "tgtttbso", exp.Tgtttbso ?? 0, act.Tgtttbso ?? 0);
                CheckDouble(report, key, "ttcktmai", exp.Ttcktmai ?? 0, act.Ttcktmai ?? 0);
                CheckDouble(report, key, "tgtphi", exp.Tgtphi ?? 0, act.Tgtphi ?? 0);
                CheckNum(report, key, "lines.Count", exp.Lines.Count, act.Lines.Count);
                CompareLines(report, key, exp.Lines, act.Lines);

                if (report.Differences.Count == beforeDiffs)
                {
                    report.MatchedInvoices++;
                }
            }

            foreach (var act in actualMap.Values.SelectMany(group => group))
            {
                report.Differences.Add(new ParityDiffItem
                {
                    InvoiceKey = KeyOf(act),
                    Field = "EXTRA_IN_CSHARP",
                    ExpectedFdi = "Không có trong FDI",
                    ActualCSharp = "Dư bản ghi"
                });
            }

            return report;
        }

        private static void CompareLines(ParityReport report, string key, List<HdHhdVuEntity> expected, List<HdHhdVuEntity> actual)
        {
            static IEnumerable<HdHhdVuEntity> Ordered(List<HdHhdVuEntity> rows) =>
                rows.OrderBy(x => x.Stt).ThenBy(x => x.Sxep);
            int index = 0;
            foreach (var (e, a) in Ordered(expected).Zip(Ordered(actual)))
            {
                var field = $"lines[{++index}].";
                CheckNum(report, key, field + "tchat", e.Tchat ?? 1, a.Tchat ?? 1);
                CheckStr(report, key, field + "mhhdvu", e.Mhhdvu, a.Mhhdvu);
                CheckStr(report, key, field + "ten", e.Ten, a.Ten);
                CheckStr(report, key, field + "dvtinh", e.Dvtinh, a.Dvtinh);
                CheckDouble(report, key, field + "sluong", e.Sluong ?? 0, a.Sluong ?? 0, 0.000001);
                CheckDouble(report, key, field + "dgia", e.Dgia ?? 0, a.Dgia ?? 0, 0.000001);
                CheckDouble(report, key, field + "tlckhau", e.Tlckhau ?? 0, a.Tlckhau ?? 0, 0.000001);
                CheckDouble(report, key, field + "stckhau", e.Stckhau ?? 0, a.Stckhau ?? 0);
                CheckStr(report, key, field + "ltsuat", e.Ltsuat, a.Ltsuat);
                CheckDouble(report, key, field + "tsuat", e.Tsuat ?? 0, a.Tsuat ?? 0, 0.000001);
                CheckDouble(report, key, field + "thtien", e.Thtien ?? 0, a.Thtien ?? 0);
                CheckDouble(report, key, field + "tthue", e.Tthue ?? 0, a.Tthue ?? 0);
            }
        }

        private static void CheckStr(ParityReport r, string k, string field, string? e, string? a)
        {
            if (!string.Equals((e ?? "").Trim(), (a ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                r.Differences.Add(new ParityDiffItem { InvoiceKey = k, Field = field, ExpectedFdi = e ?? "", ActualCSharp = a ?? "" });
        }

        private static void CheckNum(ParityReport r, string k, string field, int e, int a)
        {
            if (e != a)
                r.Differences.Add(new ParityDiffItem { InvoiceKey = k, Field = field, ExpectedFdi = e.ToString(), ActualCSharp = a.ToString() });
        }

        private static void CheckBool(ParityReport r, string k, string field, bool e, bool a)
        {
            if (e != a)
                r.Differences.Add(new ParityDiffItem { InvoiceKey = k, Field = field, ExpectedFdi = e.ToString(), ActualCSharp = a.ToString() });
        }

        private static void CheckDouble(ParityReport r, string k, string field, double e, double a, double tolerance = 1.0)
        {
            if (Math.Abs(e - a) > tolerance)
                r.Differences.Add(new ParityDiffItem { InvoiceKey = k, Field = field, ExpectedFdi = e.ToString("#,##0.######"), ActualCSharp = a.ToString("#,##0.######") });
        }

        public static TaxParityReport CompareTaxDocuments(
            string companyTaxCode,
            IReadOnlyList<ToKhaiMainEntity> expectedToKhai,
            IReadOnlyList<ToKhaiMainEntity> actualToKhai,
            IReadOnlyList<GiayNopTienEntity> expectedGnt,
            IReadOnlyList<GiayNopTienEntity> actualGnt)
        {
            var report = new TaxParityReport
            {
                CompanyTaxCode = companyTaxCode,
                ExpectedToKhaiCount = expectedToKhai.Count,
                ActualToKhaiCount = actualToKhai.Count,
                ExpectedGntCount = expectedGnt.Count,
                ActualGntCount = actualGnt.Count
            };

            static string TkKey(ToKhaiMainEntity x) => $"{x.Source}|{x.ToKhaiId}";
            var actTkMap = actualToKhai.ToDictionary(TkKey, x => x, StringComparer.OrdinalIgnoreCase);

            foreach (var exp in expectedToKhai)
            {
                string key = TkKey(exp);
                if (!actTkMap.TryGetValue(key, out var act))
                {
                    report.Differences.Add(new TaxParityDiffItem
                    {
                        RecordType = "TO_KHAI", RecordKey = key, Field = "MISSING_IN_CSHARP",
                        ExpectedFdi = "Tồn tại trong FDI", ActualCSharp = "Thiếu bản ghi"
                    });
                    continue;
                }

                int before = report.Differences.Count;
                CheckTaxStr(report, "TO_KHAI", key, "maGiaoDich", exp.MaGiaoDich, act.MaGiaoDich);
                CheckTaxStr(report, "TO_KHAI", key, "toKhai", exp.ToKhai, act.ToKhai);
                CheckTaxStr(report, "TO_KHAI", key, "kyTinhThue", exp.KyTinhThue, act.KyTinhThue);
                CheckTaxStr(report, "TO_KHAI", key, "trangThai", exp.TrangThai, act.TrangThai);
                if (exp.ThongBao.Count != act.ThongBao.Count)
                {
                    report.Differences.Add(new TaxParityDiffItem
                    {
                        RecordType = "TO_KHAI", RecordKey = key, Field = "thongBao.Count",
                        ExpectedFdi = exp.ThongBao.Count.ToString(), ActualCSharp = act.ThongBao.Count.ToString()
                    });
                }
                if (report.Differences.Count == before) report.MatchedToKhaiCount++;
            }

            var expTkKeys = new HashSet<string>(expectedToKhai.Select(TkKey), StringComparer.OrdinalIgnoreCase);
            foreach (var act in actualToKhai)
            {
                string key = TkKey(act);
                if (!expTkKeys.Contains(key))
                {
                    report.Differences.Add(new TaxParityDiffItem
                    {
                        RecordType = "TO_KHAI", RecordKey = key, Field = "EXTRA_IN_CSHARP",
                        ExpectedFdi = "Không có trong FDI", ActualCSharp = "Dư bản ghi"
                    });
                }
            }

            var actGntMap = actualGnt.ToDictionary(x => x.MaGiaoDich, x => x, StringComparer.OrdinalIgnoreCase);
            foreach (var exp in expectedGnt)
            {
                if (!actGntMap.TryGetValue(exp.MaGiaoDich, out var act))
                {
                    report.Differences.Add(new TaxParityDiffItem
                    {
                        RecordType = "GIAY_NOP_TIEN", RecordKey = exp.MaGiaoDich, Field = "MISSING_IN_CSHARP",
                        ExpectedFdi = "Tồn tại trong FDI", ActualCSharp = "Thiếu bản ghi"
                    });
                    continue;
                }

                int before = report.Differences.Count;
                CheckTaxStr(report, "GIAY_NOP_TIEN", exp.MaGiaoDich, "soGnt", exp.SoGnt, act.SoGnt);
                CheckTaxStr(report, "GIAY_NOP_TIEN", exp.MaGiaoDich, "soTien", exp.SoTien, act.SoTien);
                CheckTaxStr(report, "GIAY_NOP_TIEN", exp.MaGiaoDich, "trangThai", exp.TrangThai, act.TrangThai);
                if (report.Differences.Count == before) report.MatchedGntCount++;
            }

            var expGntKeys = new HashSet<string>(expectedGnt.Select(x => x.MaGiaoDich), StringComparer.OrdinalIgnoreCase);
            foreach (var act in actualGnt)
            {
                if (!expGntKeys.Contains(act.MaGiaoDich))
                {
                    report.Differences.Add(new TaxParityDiffItem
                    {
                        RecordType = "GIAY_NOP_TIEN", RecordKey = act.MaGiaoDich, Field = "EXTRA_IN_CSHARP",
                        ExpectedFdi = "Không có trong FDI", ActualCSharp = "Dư bản ghi"
                    });
                }
            }

            return report;
        }

        private static void CheckTaxStr(TaxParityReport r, string type, string key, string field, string? e, string? a)
        {
            if (!string.Equals((e ?? "").Trim(), (a ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                r.Differences.Add(new TaxParityDiffItem
                {
                    RecordType = type, RecordKey = key, Field = field,
                    ExpectedFdi = e ?? "", ActualCSharp = a ?? ""
                });
        }
    }
}
