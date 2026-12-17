using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class SupplierRiskService
    {
        private readonly HttpClient _http;

        public SupplierRiskService(HttpClient http)
        {
            _http = http;
            _http.Timeout = TimeSpan.FromSeconds(10);
            if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");
            }
        }

        public async Task<NhaCungCapEntity> LookupTaxpayerAsync(string taxCode, NhaCungCapEntity? seed = null)
        {
            var sup = new NhaCungCapEntity
            {
                Id = seed?.Id ?? Guid.NewGuid().ToString(),
                Mst = taxCode.Trim(),
                Name = seed?.Name,
                Address = seed?.Address,
                Status = "Chưa kiểm tra",
                StatusChecked = false,
                UpdatedAt = DateTime.UtcNow
            };

            try
            {
                var res = await _http.GetAsync($"https://api.vietqr.io/v2/business/{Uri.EscapeDataString(sup.Mst)}");
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("code", out var code) && code.GetString() == "00" &&
                        doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    {
                        if (data.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                            sup.Name = nEl.GetString();
                        if (data.TryGetProperty("address", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                            sup.Address = aEl.GetString();
                        sup.Status = "NNT đang hoạt động";
                        sup.StatusChecked = true;
                        return sup;
                    }
                }

                var mstRes = await _http.GetAsync($"https://masothue.com/Search/?q={Uri.EscapeDataString(sup.Mst)}&type=auto");
                if (mstRes.IsSuccessStatusCode)
                {
                    string html = await mstRes.Content.ReadAsStringAsync();
                    if (html.Contains("Ngừng hoạt động", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("không hoạt động tại địa chỉ", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("đã đóng MST", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("tạm ngừng", StringComparison.OrdinalIgnoreCase))
                    {
                        sup.Status = "NNT ngừng hoạt động / Rủi ro";
                        sup.StatusChecked = true;
                    }
                    else if (html.Contains("Đang hoạt động", StringComparison.OrdinalIgnoreCase))
                    {
                        sup.Status = "NNT đang hoạt động";
                        sup.StatusChecked = true;
                    }
                }
            }
            catch { }

            return sup;
        }

        public async Task<(int CheckedCount, int RiskyCount)> BatchVerifyAsync(IEInvoiceRepository repo, string companyTaxCode)
        {
            var list = await repo.GetSuppliersAsync(companyTaxCode);
            int checkedCount = 0, riskyCount = 0;

            foreach (var s in list)
            {
                var res = await LookupTaxpayerAsync(s.Mst, s);
                await repo.UpsertSupplierResultAsync(companyTaxCode, res);
                checkedCount++;
                if (PostgresFdiRepository.IsRiskyStatus(res.Status)) riskyCount++;
                await Task.Delay(120);
            }

            return (checkedCount, riskyCount);
        }
    }
}
