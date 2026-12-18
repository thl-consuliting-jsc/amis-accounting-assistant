using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class FdiOriginalAssetService
    {
        public (int CopiedCount, List<string> CopiedPaths, List<string> Warnings) CopyOriginalAssets(
            List<FdiInvoiceDto> invoices,
            string companyTaxCode,
            string invoiceType,
            string targetTypeDir,
            bool includeXml,
            bool includeHtml,
            bool renderMissingHtmlFromDb = true)
        {
            string typeLower = invoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase) ? "sold" : "purchase";
            int copied = 0;
            var paths = new List<string>();
            var warnings = new List<string>();

            // List of potential XML search folders
            var searchFolders = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", companyTaxCode, typeLower),
                Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", companyTaxCode),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FDI Accounting and Tax", "hoa-don-dien-tu", companyTaxCode, typeLower, "xml"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FDI Accounting and Tax", "hoa-don-dien-tu", companyTaxCode, typeLower)
            };

            if (includeXml)
            {
                string xmlOutDir = Path.Combine(targetTypeDir, "xml");
                Directory.CreateDirectory(xmlOutDir);

                foreach (var inv in invoices.DistinctBy(x => string.IsNullOrWhiteSpace(x.FileName) ? x.Id : x.FileName))
                {
                    string fileKey = string.IsNullOrWhiteSpace(inv.FileName)
                        ? FdiInvoiceHtmlRenderer.BuildCanonicalFileName(inv)
                        : inv.FileName!;

                    string? foundXml = FindSourceXml(inv, fileKey, searchFolders);
                    string dst = Path.Combine(xmlOutDir, fileKey + ".xml");

                    if (foundXml != null && File.Exists(foundXml))
                    {
                        File.Copy(foundXml, dst, overwrite: true);
                        copied++;
                        paths.Add(dst);
                    }
                    else
                    {
                        warnings.Add($"Thiếu XML gốc: {fileKey}.xml");
                    }
                }
            }

            if (includeHtml)
            {
                string htmlOutDir = Path.Combine(targetTypeDir, "html");
                Directory.CreateDirectory(htmlOutDir);

                foreach (var inv in invoices.DistinctBy(x => string.IsNullOrWhiteSpace(x.FileName) ? x.Id : x.FileName))
                {
                    string fileKey = string.IsNullOrWhiteSpace(inv.FileName)
                        ? FdiInvoiceHtmlRenderer.BuildCanonicalFileName(inv)
                        : inv.FileName!;

                    string dst = Path.Combine(htmlOutDir, fileKey + ".html");
                    if (renderMissingHtmlFromDb)
                    {
                        File.WriteAllText(dst, FdiInvoiceHtmlRenderer.RenderInvoiceHtml(inv), System.Text.Encoding.UTF8);
                        copied++;
                        paths.Add(dst);
                    }
                    else
                    {
                        warnings.Add($"Thiếu HTML gốc: {fileKey}.html");
                    }
                }
            }

            return (copied, paths, warnings);
        }

        private static string? FindSourceXml(FdiInvoiceDto inv, string fileKey, List<string> folders)
        {
            if (!string.IsNullOrWhiteSpace(inv.SourceXmlPath) && File.Exists(inv.SourceXmlPath))
                return inv.SourceXmlPath;
            // A fallback filename alone cannot identify a supplier or a company.
            bool Matches(string path)
            {
                if (!File.Exists(path)) return false;
                try
                {
                    using var stream = File.OpenRead(path);
                    var source = new XmlInvoiceParser().ParseSingleXml(stream, inv.CompanyTaxCode, inv.InvoiceType);
                    return source != null && FdiExportPreparation.MatchesOriginal(inv, source);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(inv.FolderUrl) && !string.IsNullOrWhiteSpace(inv.FileName))
            {
                string p = Path.Combine(inv.FolderUrl, inv.FileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? inv.FileName : inv.FileName + ".xml");
                if (Matches(p)) return p;
            }

            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                string direct = Path.Combine(folder, fileKey + ".xml");
                if (Matches(direct)) return direct;

                // Alternate formats: 1_C26TAA_61.xml
                string alt = Path.Combine(folder, $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml");
                if (Matches(alt)) return alt;
            }
            return null;
        }

    }
}
