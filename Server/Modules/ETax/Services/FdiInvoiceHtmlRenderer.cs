using System;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public static class FdiInvoiceHtmlRenderer
    {
        public static string RenderInvoiceHtml(FdiInvoiceDto inv) => FdiInvoiceTemplateRenderer.Render(inv);
        public static string BuildCanonicalFileName(FdiInvoiceDto inv)
        {
            string date = inv.Tdlap.HasValue ? FdiInvoiceAuditEngine.SafeDate(inv.Tdlap).Replace('/', '-') : "unknown-date";
            if (inv.Tdlap.HasValue)
            {
                var parts = date.Split('-');
                date = $"{parts[2]}-{parts[1]}-{parts[0]}";
            }
            string raw = $"{date}_{inv.Khmshdon}_{inv.Shdon}_{inv.Nbmst}";
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                raw = raw.Replace(c, '_');
            return raw;
        }
    }
}
