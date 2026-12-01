using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class ExportWindow : Window
    {
        private readonly string _companyTaxCode;
        private readonly IEInvoiceRepository _repo;
        private readonly FdiExportPipelineService _pipelineService = new();

        public ExportWindow(string companyTaxCode, IEInvoiceRepository repo)
        {
            InitializeComponent();
            _companyTaxCode = companyTaxCode.Trim();
            _repo = repo;

            // Mặc định khoảng ngày 30 ngày gần nhất
            DpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpTo.SelectedDate = DateTime.Today;

            // Thư mục mặc định: Downloads của người dùng (giống hệt ảnh FDI C:\Users\DELL\Downloads)
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            TxtFolder.Text = Directory.Exists(downloads)
                ? downloads
                : Path.Combine(AppContext.BaseDirectory, "Exports");
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu file tải ra",
                InitialDirectory = TxtFolder.Text
            };
            if (dlg.ShowDialog() == true)
            {
                TxtFolder.Text = dlg.FolderName;
            }
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (DpFrom.SelectedDate == null || DpTo.SelectedDate == null)
            {
                MessageBox.Show("Vui lòng chọn khoảng thời gian Từ ngày và Đến ngày.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (DpFrom.SelectedDate.Value.Date > DpTo.SelectedDate.Value.Date)
            {
                MessageBox.Show("Từ ngày không được lớn hơn Đến ngày.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string targetFolder = TxtFolder.Text.Trim();
            if (string.IsNullOrWhiteSpace(targetFolder))
            {
                MessageBox.Show("Vui lòng chọn thư mục lưu file tải ra.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetControlsBusy(true);
            PanelProgress.Visibility = Visibility.Visible;
            PbExport.Value = 5;
            LblStatus.Text = "Đang truy vấn dữ liệu hóa đơn...";

            try
            {
                string type = (CbType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";
                DateTime from = DpFrom.SelectedDate.Value.Date;
                DateTime to = DpTo.SelectedDate.Value.Date;

                bool wantSold = type is "ALL" or "SOLD";
                bool wantPurchase = type is "ALL" or "PURCHASE";

                var soldEntities = wantSold
                    ? await LoadAllInvoicesAsync("SOLD", from, to)
                    : new List<FdiInvoiceEntity>();

                var purchaseEntities = wantPurchase
                    ? await LoadAllInvoicesAsync("PURCHASE", from, to)
                    : new List<FdiInvoiceEntity>();

                var relatedSoldEntities = wantSold
                    ? await _repo.QueryRelatedInvoicesAsync(_companyTaxCode, "SOLD",
                        soldEntities.Select(x => x.Id).ToArray())
                    : new List<FdiInvoiceEntity>();
                var relatedPurchaseEntities = wantPurchase
                    ? await _repo.QueryRelatedInvoicesAsync(_companyTaxCode, "PURCHASE",
                        purchaseEntities.Select(x => x.Id).ToArray())
                    : new List<FdiInvoiceEntity>();

                if (soldEntities.Count == 0 && purchaseEntities.Count == 0)
                {
                    MessageBox.Show(
                        $"Không tìm thấy hóa đơn nào trong khoảng từ {from:dd/MM/yyyy} đến {to:dd/MM/yyyy} của công ty {_companyTaxCode}.\n\n" +
                        "Hãy đảm bảo bạn đã đồng bộ hóa đơn từ Tổng cục Thuế hoặc nhập XML trước khi xuất.",
                        "Chưa có dữ liệu", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // Chuyển đổi sang FdiInvoiceDto với đầy đủ dòng hàng
                var soldDtos = soldEntities.Select(x => x.ToDto()).ToList();
                var purchaseDtos = purchaseEntities.Select(x => x.ToDto()).ToList();
                var relatedSoldDtos = relatedSoldEntities.Select(x => x.ToDto()).ToList();
                var relatedPurchaseDtos = relatedPurchaseEntities.Select(x => x.ToDto()).ToList();
                AttachRelatedRefs(soldDtos, relatedSoldDtos);
                AttachRelatedRefs(purchaseDtos, relatedPurchaseDtos);

                // Đọc trước trạng thái UI trên luồng chính (tránh lỗi The calling thread cannot access this object)
                bool incHtml = ChkHtml.IsChecked == true;
                bool incXml = ChkXml.IsChecked == true;
                bool incPdf = ChkPdf.IsChecked == true;

                if (incXml || incHtml || incPdf)
                {
                    var missing = purchaseDtos.Concat(soldDtos)
                        .Where(x => string.IsNullOrWhiteSpace(x.FolderUrl) ||
                            string.IsNullOrWhiteSpace(x.FileName) ||
                            !File.Exists(Path.Combine(x.FolderUrl!, x.FileName!)))
                        .ToList();
                    if (missing.Count > 0)
                    {
                        string? token = (await _repo.GetCompaniesAsync())
                            .FirstOrDefault(x => x.TaxCode == _companyTaxCode)?.SavedToken;
                        if (!string.IsNullOrWhiteSpace(token))
                        {
                            LblStatus.Text = $"Đang tải lại {missing.Count} XML gốc còn thiếu...";
                            using var http = new System.Net.Http.HttpClient();
                            var gdt = new GdtPortalClient(http, new XmlInvoiceParser());
                            string storage = Path.Combine(AppContext.BaseDirectory, "XmlStorage", _companyTaxCode);
                            var downloadProgress = new Progress<int>(completed =>
                                LblStatus.Text = $"Đang tải lại XML gốc: {completed}/{missing.Count} hóa đơn...");
                            await gdt.DownloadOriginalXmlBatchAsync(token, missing, storage, downloadProgress);
                        }
                    }
                }
                await EnrichOriginalInvoiceRefsAsync(purchaseDtos.Concat(soldDtos));

                var progress = new Progress<(string Message, double Percent)>(report =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        LblStatus.Text = report.Message;
                        PbExport.Value = report.Percent;
                    });
                });

                var result = await Task.Run(async () =>
                {
                    return await _pipelineService.ExecuteFullExportAsync(
                        _companyTaxCode,
                        type,
                        from,
                        to,
                        targetFolder,
                        incHtml,
                        incXml,
                        incPdf,
                        purchaseDtos,
                        soldDtos,
                        progress,
                        relatedPurchaseInvoices: relatedPurchaseDtos,
                        relatedSoldInvoices: relatedSoldDtos);
                });

                string excelListStr = string.Join("\n• ", result.ExcelFiles.Select(Path.GetFileName));
                string warningText = result.Warnings.Count == 0 ? "" :
                    $"\nCảnh báo ({result.Warnings.Count}):\n• {string.Join("\n• ", result.Warnings.Take(5))}" +
                    (result.Warnings.Count > 5 ? "\n• ..." : "") + "\n";
                string msg =
                    $"Xuất file hoàn tất chuẩn FDI!\n\n" +
                    $"Thư mục: {result.CompanyDir}\n\n" +
                    $"{result.ExcelFiles.Count} file Excel đã tạo:\n• {excelListStr}\n\n" +
                    $"Tệp hóa đơn kèm theo:\n" +
                    $"• XML / HTML: {result.CopiedAssetCount} tệp\n" +
                    $"• PDF: {result.PdfCount} hóa đơn đơn lẻ\n" +
                    $"• PDF gộp in 2 mặt: {result.MergedPdfs.Count} tệp (0.Tat_ca_hoa_don.pdf)\n" +
                    warningText + "\n" +
                    $"Bạn có muốn mở thư mục vừa xuất không?";

                var res = MessageBox.Show(msg, "Xuất file thành công", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (res == MessageBoxResult.Yes && Directory.Exists(result.CompanyDir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.CompanyDir}\"") { UseShellExecute = true });
                }

                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi trong quá trình xuất file: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetControlsBusy(false);
            }
        }

        private async Task<List<FdiInvoiceEntity>> LoadAllInvoicesAsync(string invoiceType, DateTime from, DateTime to)
        {
            const int pageSize = 1000;
            var all = new List<FdiInvoiceEntity>();
            while (true)
            {
                var (items, totalCount) = await _repo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = _companyTaxCode,
                    InvoiceType = invoiceType,
                    DateFrom = from,
                    DateTo = to,
                    Limit = pageSize,
                    Offset = all.Count
                }, includeLines: true);
                all.AddRange(items);
                if (all.Count >= totalCount) break;
                if (items.Count == 0)
                    throw new InvalidOperationException($"Truy vấn hóa đơn {invoiceType} dừng ở {all.Count}/{totalCount}; không thể xuất thiếu dữ liệu.");
            }
            return all;
        }

        private static void AttachRelatedRefs(List<FdiInvoiceDto> period, List<FdiInvoiceDto> related)
        {
            var all = period.Concat(related)
                .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
            foreach (var invoice in all.Where(x => !string.IsNullOrWhiteSpace(x.RelativeInvoiceGroupId)))
            {
                invoice.RelativeInvoices = all.Where(x => x.Id != invoice.Id &&
                        x.RelativeInvoiceGroupId == invoice.RelativeInvoiceGroupId)
                    .Select(x => new FdiRelativeInvoiceRefDto
                    {
                        Id = x.Id, Shdon = x.Shdon, Shdgoc = x.Shdgoc,
                        Tdlap = x.Tdlap, Tthai = x.Tthai
                    }).ToList();
            }
        }

        private async Task EnrichOriginalInvoiceRefsAsync(IEnumerable<FdiInvoiceDto> invoices)
        {
            foreach (var invoice in invoices.Where(x => (x.Tthai is 2 or 3) &&
                         x.Shdgoc.HasValue && x.RelativeInvoices.Count == 0))
            {
                var (candidates, _) = await _repo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = _companyTaxCode,
                    InvoiceType = invoice.InvoiceType,
                    Shdon = invoice.Shdgoc,
                    Khhdon = invoice.Khhdgoc,
                    Limit = 1000
                });
                var original = candidates.FirstOrDefault(x =>
                    string.Equals(x.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(invoice.Khhdgoc) || x.Khhdon == invoice.Khhdgoc));
                if (original != null)
                    invoice.RelativeInvoices.Add(new FdiRelativeInvoiceRefDto
                    {
                        Id = original.Id, Shdon = original.Shdon, Tdlap = original.Tdlap,
                        Tthai = original.Tthai
                    });
            }
        }

        private void SetControlsBusy(bool isBusy)
        {
            BtnExport.IsEnabled = !isBusy;
            BtnCancel.IsEnabled = !isBusy;
            CbType.IsEnabled = !isBusy;
            DpFrom.IsEnabled = !isBusy;
            DpTo.IsEnabled = !isBusy;
            ChkHtml.IsEnabled = !isBusy;
            ChkXml.IsEnabled = !isBusy;
            ChkPdf.IsEnabled = !isBusy;
            TxtFolder.IsEnabled = !isBusy;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
