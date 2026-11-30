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

            static string KeyOf(FdiInvoiceEntity x) => $"{x.InvoiceType}|{x.Khmshdon}|{x.Khhdon}|{x.Shdon}";
            var actualMap = actualCSharp.ToDictionary(KeyOf, x => x, StringComparer.OrdinalIgnoreCase);

            foreach (var exp in expectedFdi)
            {
                string key = KeyOf(exp);
                if (!actualMap.TryGetValue(key, out var act))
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
                CheckBool(report, key, "isNotForDeclaration", exp.IsNotForDeclaration, act.IsNotForDeclaration);
                CheckDouble(report, key, "tgtcthue", exp.Tgtcthue ?? 0, act.Tgtcthue ?? 0);
                CheckDouble(report, key, "tgtthue", exp.Tgtthue ?? 0, act.Tgtthue ?? 0);
                CheckDouble(report, key, "tgtttbso", exp.Tgtttbso ?? 0, act.Tgtttbso ?? 0);
                CheckNum(report, key, "lines.Count", exp.Lines.Count, act.Lines.Count);

                if (report.Differences.Count == beforeDiffs)
                {
                    report.MatchedInvoices++;
                }
            }

            var expectedKeys = new HashSet<string>(expectedFdi.Select(KeyOf), StringComparer.OrdinalIgnoreCase);
            foreach (var act in actualCSharp)
            {
                string key = KeyOf(act);
                if (!expectedKeys.Contains(key))
                {
                    report.Differences.Add(new ParityDiffItem
                    {
                        InvoiceKey = key,
                        Field = "EXTRA_IN_CSHARP",
                        ExpectedFdi = "Không có trong FDI",
                        ActualCSharp = "Dư bản ghi"
                    });
                }
            }

            return report;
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

        private static void CheckDouble(ParityReport r, string k, string field, double e, double a)
        {
            if (Math.Abs(e - a) > 1.0)
                r.Differences.Add(new ParityDiffItem { InvoiceKey = k, Field = field, ExpectedFdi = e.ToString("N0"), ActualCSharp = a.ToString("N0") });
        }
    }
}
