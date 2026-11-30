using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoiceStandalone.Models;

namespace FdiEInvoiceStandalone.Services
{
    public class SupplierCheckService
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly LocalStoreService _store;

        public SupplierCheckService(IHttpClientFactory httpFactory, LocalStoreService store)
        {
            _httpFactory = httpFactory;
            _store = store;
        }

        public async Task<(int CheckedCount, int RiskyCount)> BatchVerifySuppliersAsync(string companyTaxCode, List<string>? targetTaxCodes = null)
        {
            var suppliers = await _store.GetSuppliersAsync(companyTaxCode);
            if (targetTaxCodes != null && targetTaxCodes.Count > 0)
            {
                var set = new HashSet<string>(targetTaxCodes, StringComparer.OrdinalIgnoreCase);
                suppliers = suppliers.FindAll(s => set.Contains(s.Mst));
            }

            int checkedCount = 0;
            int riskyCount = 0;

            foreach (var sup in suppliers)
            {
                var verified = await LookupSingleAsync(companyTaxCode, sup.Mst, sup);
                await _store.UpdateSupplierResultAsync(companyTaxCode, verified);
                checkedCount++;
                if (verified.IsRisky) riskyCount++;
                await Task.Delay(150);
            }

            return (checkedCount, riskyCount);
        }

        public async Task<SupplierInfo> LookupSingleAsync(string companyTaxCode, string taxCode, SupplierInfo? seed = null)
        {
            var info = new SupplierInfo
            {
                CompanyTaxCode = companyTaxCode,
                Mst = taxCode.Trim(),
                Name = seed?.Name,
                Address = seed?.Address,
                Status = "Chưa kiểm tra",
                StatusChecked = false,
                IsRisky = false,
                UpdatedAt = DateTime.UtcNow
            };

            try
            {
                var client = _httpFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");

                // 1. Tra cứu qua VietQR Business API (nhanh, chuẩn tên/địa chỉ DN đang hoạt động)
                var res = await client.GetAsync($"https://api.vietqr.io/v2/business/{Uri.EscapeDataString(info.Mst)}");
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("code", out var code) && code.GetString() == "00" &&
                        doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    {
                        if (data.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                            info.Name = nEl.GetString();
                        if (data.TryGetProperty("address", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                            info.Address = aEl.GetString();
                        info.Status = "NNT đang hoạt động";
                        info.StatusChecked = true;
                        info.IsRisky = false;
                        return info;
                    }
                }

                // 2. Tra cứu bổ sung trạng thái từ masothue.com
                var mstRes = await client.GetAsync($"https://masothue.com/Search/?q={Uri.EscapeDataString(info.Mst)}&type=auto");
                if (mstRes.IsSuccessStatusCode)
                {
                    string html = await mstRes.Content.ReadAsStringAsync();
                    if (html.Contains("Ngừng hoạt động", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("không hoạt động tại địa chỉ", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("đã đóng MST", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("tạm ngừng", StringComparison.OrdinalIgnoreCase))
                    {
                        info.Status = "NNT ngừng hoạt động / Rủi ro";
                        info.StatusChecked = true;
                        info.IsRisky = true;
                    }
                    else if (html.Contains("Đang hoạt động", StringComparison.OrdinalIgnoreCase))
                    {
                        info.Status = "NNT đang hoạt động";
                        info.StatusChecked = true;
                        info.IsRisky = false;
                    }
                }
            }
            catch
            {
                // Giữ nguyên trạng thái "Chưa kiểm tra" nếu mạng gián đoạn
            }

            return info;
        }
    }
}
