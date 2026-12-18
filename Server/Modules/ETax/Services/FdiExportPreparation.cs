using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public static class FdiExportPreparation
    {
        // Related invoices may be outside the selected period. Keep their identities as
        // references only, never as additional rows in the workbooks or attachment folders.
        public static void AttachRelatedRefs(List<FdiInvoiceDto> period, IEnumerable<FdiInvoiceDto> related)
        {
            var all = period.Concat(related).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
            var groups = all.Where(x => !string.IsNullOrWhiteSpace(x.RelativeInvoiceGroupId))
                .ToLookup(x => x.RelativeInvoiceGroupId);
            var numbers = all.ToLookup(x => x.Shdon);
            var originals = all.Where(x => x.Shdgoc.HasValue).ToLookup(x => x.Shdgoc!.Value);

            foreach (var invoice in period)
            {
                var candidates = groups[invoice.RelativeInvoiceGroupId]
                    .Concat(originals[invoice.Shdon].Where(x => RefersTo(x, invoice)));
                if (invoice.Shdgoc.HasValue)
                    candidates = candidates.Concat(numbers[invoice.Shdgoc.Value].Where(x => RefersTo(invoice, x)));
                var references = candidates.Where(x => x.Id != invoice.Id &&
                        x.CompanyTaxCode == invoice.CompanyTaxCode && x.InvoiceType == invoice.InvoiceType &&
                        string.Equals(x.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new FdiRelativeInvoiceRefDto
                    { Id = x.Id, Shdon = x.Shdon, Shdgoc = x.Shdgoc, Tdlap = x.Tdlap, Tthai = x.Tthai }).ToList();
                if (references.Count > 0) invoice.RelativeInvoices = references;
            }
        }

        public static bool RefersTo(FdiInvoiceDto change, FdiInvoiceDto original) =>
            change.Shdgoc == original.Shdon &&
            string.Equals(change.Nbmst, original.Nbmst, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(change.Khmshdgoc) || change.Khmshdgoc == original.Khmshdon.ToString()) &&
            (string.IsNullOrWhiteSpace(change.Khhdgoc) || change.Khhdgoc == original.Khhdon);

        public static List<FdiInvoiceDto> Prepare(
            IEnumerable<FdiInvoiceDto> invoices, string companyTaxCode, string invoiceType,
            DateTime dateFrom, DateTime dateTo, bool relatedOutsidePeriod = false)
        {
            var parser = new XmlInvoiceParser();
            var result = new List<FdiInvoiceDto>();
            foreach (var invoice in invoices)
            {
                if (!string.Equals(invoice.CompanyTaxCode.Trim(), companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(invoice.InvoiceType, invoiceType, StringComparison.OrdinalIgnoreCase) ||
                    !invoice.Tdlap.HasValue)
                    continue;
                string partyTaxCode = invoiceType == "SOLD" ? invoice.Nbmst ?? "" : invoice.Nmmst ?? "";
                if (!string.IsNullOrWhiteSpace(partyTaxCode) &&
                    !string.Equals(partyTaxCode, companyTaxCode, StringComparison.OrdinalIgnoreCase))
                    continue;

                string localDate = FdiInvoiceAuditEngine.SafeDate(invoice.Tdlap);
                if (!DateTime.TryParseExact(localDate, "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var issueDate))
                    continue;
                bool insidePeriod = issueDate.Date >= dateFrom.Date && issueDate.Date <= dateTo.Date;
                if (insidePeriod == relatedOutsidePeriod)
                    continue;

                string? original = null;
                if (!string.IsNullOrWhiteSpace(invoice.FolderUrl) && !string.IsNullOrWhiteSpace(invoice.FileName))
                {
                    original = Path.Combine(invoice.FolderUrl, invoice.FileName);
                    if (!File.Exists(original) && !original.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        original += ".xml";
                }
                if (original == null || !File.Exists(original))
                {
                    string stored = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", companyTaxCode,
                        invoiceType.ToLowerInvariant(), issueDate.ToString("yyyy_MM"),
                        $"{invoice.Khmshdon}_{invoice.Khhdon}_{invoice.Shdon}.xml");
                    if (File.Exists(stored)) original = stored;
                }
                if (original != null && File.Exists(original))
                {
                    try
                    {
                        using var input = File.OpenRead(original);
                        var source = parser.ParseSingleXml(input, companyTaxCode, invoiceType);
                        if (source != null && MatchesOriginal(invoice, source))
                        {
                            invoice.SourceXmlPath = original;
                            invoice.Thtttoan = Prefer(invoice.Thtttoan, source.Thttoan);
                            invoice.TraCuuUrl = Prefer(invoice.TraCuuUrl, source.TraCuuUrl);
                            invoice.TraCuuKey = Prefer(invoice.TraCuuKey, source.TraCuuKey);
                            invoice.Ngcnhat = Prefer(invoice.Ngcnhat, source.Ngcnhat);
                            invoice.Cqtcks = Prefer(invoice.Cqtcks, source.Cqtcks);
                            invoice.Nky = Prefer(invoice.Nky, source.Nky);
                            invoice.Tgtttbchu = Prefer(invoice.Tgtttbchu, source.Tgtttbchu);
                            invoice.Nbsdthoai = Prefer(invoice.Nbsdthoai, source.Nbsdthoai);
                            if (source.Shdgoc.HasValue)
                            {
                                invoice.Shdgoc ??= source.Shdgoc;
                                invoice.Khhdgoc = Prefer(invoice.Khhdgoc, source.Khhdgoc);
                                invoice.Khmshdgoc = Prefer(invoice.Khmshdgoc, source.Khmshdgoc);
                                if (invoice.RelativeInvoices.Count == 0)
                                    invoice.RelativeInvoices = source.RelativeInvoices;
                            }
                            if (source.Ttcktmai.HasValue || invoice.Ttcktmai == 0)
                                invoice.Ttcktmai = source.Ttcktmai;
                            foreach (var line in invoice.Hdhhdvu)
                            {
                                var originalLine = source.Lines.FirstOrDefault(x => x.Stt == line.Stt);
                                if (originalLine != null && (originalLine.Tlckhau.HasValue || line.Tlckhau == 0))
                                    line.Tlckhau = originalLine.Tlckhau;
                            }
                        }
                    }
                    catch (Exception) { /* Original file may be unreadable; keep database values. */ }
                }

                invoice.FileName = FdiInvoiceHtmlRenderer.BuildCanonicalFileName(invoice);
                result.Add(invoice);
            }
            // Same date, template and number can occur under two different symbols.
            // Preserve the normal name when unique, and avoid overwriting either attachment.
            foreach (var duplicate in result.GroupBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                int suffix = 0;
                foreach (var invoice in duplicate.OrderBy(x => x.Khhdon).ThenBy(x => x.Id))
                    invoice.FileName = $"{duplicate.Key}_{++suffix}";
            }
            return result.OrderBy(x => x.Tdlap).ThenBy(x => x.CreatedAt ?? DateTime.MaxValue).ToList();
        }

        internal static bool MatchesOriginal(FdiInvoiceDto invoice, FdiInvoiceEntity source) =>
            source.Khmshdon == invoice.Khmshdon && source.Khhdon == invoice.Khhdon &&
            source.Shdon == invoice.Shdon &&
            string.Equals(source.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(source.Nmmst) ||
             string.Equals(source.Nmmst, invoice.InvoiceType == "PURCHASE" ? invoice.CompanyTaxCode : invoice.Nmmst,
                 StringComparison.OrdinalIgnoreCase)) &&
            FdiInvoiceAuditEngine.SafeDate(source.Tdlap) == FdiInvoiceAuditEngine.SafeDate(invoice.Tdlap);

        private static string? Prefer(string? current, string? source) =>
            string.IsNullOrWhiteSpace(current) ? source : current;
    }
}
