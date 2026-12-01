using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public static class FdiExportPreparation
    {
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
                        if (source != null && source.Khmshdon == invoice.Khmshdon &&
                            source.Khhdon == invoice.Khhdon && source.Shdon == invoice.Shdon &&
                            string.Equals(source.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase))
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
            return result.OrderBy(x => x.Tdlap).ThenBy(x => x.CreatedAt ?? DateTime.MaxValue).ToList();
        }

        private static string? Prefer(string? current, string? source) =>
            string.IsNullOrWhiteSpace(current) ? source : current;
    }
}
