using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class InvoicePreviewWindow : Window
    {
        private readonly FdiInvoiceEntity _invoice;
        private readonly ExcelAndRenderService _renderService;
        private string _tempHtmlPath = "";

        public InvoicePreviewWindow(FdiInvoiceEntity invoice)
        {
            InitializeComponent();
            _invoice = invoice;
            _renderService = new ExcelAndRenderService();

            Loaded += async (_, _) => await InitializePreviewAsync();
            Closed += (_, _) => CleanUpTempFile();
        }

        private async Task InitializePreviewAsync()
        {
            await RenderCurrentTemplateAsync();
        }

        private async Task RenderCurrentTemplateAsync()
        {
            try
            {
                bool useFdiStandard = RbTemplateFdi == null || RbTemplateFdi.IsChecked == true;
                string invoiceNoStr = _invoice.Shdon > 0 ? _invoice.Shdon.ToString("D8") : "00000000";
                Title = $"Bản in hóa đơn {_invoice.Khmshdon}{_invoice.Khhdon} - Số: {invoiceNoStr}";
                TxtInvoiceHeader.Text = $"{(_invoice.Khmshdon == 2 ? "Hóa đơn bán hàng" : "Hóa đơn GTGT")}: {_invoice.Khmshdon}{_invoice.Khhdon} - Số: {invoiceNoStr} ({(_invoice.Tdlap ?? DateTime.Today):dd/MM/yyyy})";

                string html = _renderService.RenderInvoiceHtml(_invoice, useFdiStandard);
                _tempHtmlPath = Path.Combine(Path.GetTempPath(), $"inv_preview_{_invoice.Khmshdon}_{_invoice.Khhdon}_{_invoice.Shdon}_{(useFdiStandard ? "fdi" : "gdt")}.html");
                await File.WriteAllTextAsync(_tempHtmlPath, html, Encoding.UTF8);

                WebPreview.Navigate(new Uri(_tempHtmlPath));
                string modeName = useFdiStandard ? "Mẫu chuẩn FDI / Doanh nghiệp" : "Mẫu Cổng Tổng cục Thuế";
                TxtFooterStatus.Text = $"Đang hiển thị: {modeName} | Dòng hàng: {_invoice.Lines.Count} | Tổng thanh toán: {(_invoice.Tgtttbso ?? 0):N0} {_invoice.Dvtte}";
            }
            catch (Exception ex)
            {
                TxtFooterStatus.Text = "Lỗi nạp bản in: " + ex.Message;
                MessageBox.Show("Không thể khởi tạo bản in hóa đơn: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RbTemplate_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            await RenderCurrentTemplateAsync();
        }

        private void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                dynamic doc = WebPreview.Document;
                if (doc != null)
                {
                    doc.parentWindow.print();
                    return;
                }
            }
            catch { }

            if (File.Exists(_tempHtmlPath))
            {
                Process.Start(new ProcessStartInfo(_tempHtmlPath) { UseShellExecute = true });
            }
        }

        private async void BtnDownloadPdf_Click(object sender, RoutedEventArgs e)
        {
            bool useFdiStandard = RbTemplateFdi == null || RbTemplateFdi.IsChecked == true;
            string defaultName = $"HoaDon_{_invoice.Khmshdon}_{_invoice.Khhdon}_{_invoice.Shdon:D8}_{(useFdiStandard ? "FDI" : "GDT")}.pdf";
            var sfd = new SaveFileDialog
            {
                Title = "Lưu bản in hóa đơn dạng PDF",
                Filter = "File PDF (*.pdf)|*.pdf",
                FileName = defaultName
            };

            if (sfd.ShowDialog(this) == true)
            {
                TxtFooterStatus.Text = "Đang xuất file PDF chất lượng cao...";
                BtnDownloadPdf.IsEnabled = false;
                try
                {
                    string? savedPdf = await _renderService.GeneratePdfInvoiceAsync(_invoice, sfd.FileName, useFdiStandard);
                    if (!string.IsNullOrEmpty(savedPdf) && File.Exists(savedPdf))
                    {
                        TxtFooterStatus.Text = "Đã xuất PDF thành công: " + Path.GetFileName(savedPdf);
                        var ask = MessageBox.Show($"Đã xuất hóa đơn PDF thành công!\n\nĐường dẫn: {savedPdf}\n\nBạn có muốn mở file PDF này ngay không?",
                            "Xuất PDF thành công", MessageBoxButton.YesNo, MessageBoxImage.Information);
                        if (ask == MessageBoxResult.Yes)
                        {
                            Process.Start(new ProcessStartInfo(savedPdf) { UseShellExecute = true });
                        }
                    }
                    else
                    {
                        TxtFooterStatus.Text = "Không tạo được file PDF (Chưa tìm thấy Chromium/Edge headless).";
                        MessageBox.Show("Không thể xuất file PDF tự động. Vui lòng bấm 'In hóa đơn' rồi chọn máy in 'Microsoft Print to PDF'.",
                            "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Lỗi khi xuất PDF: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    BtnDownloadPdf.IsEnabled = true;
                }
            }
        }

        private void BtnOpenXml_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_invoice.FolderUrl) && !string.IsNullOrWhiteSpace(_invoice.FileName))
            {
                string xmlPath = Path.Combine(_invoice.FolderUrl, _invoice.FileName);
                if (File.Exists(xmlPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{xmlPath}\"");
                    return;
                }
            }
            MessageBox.Show("Chưa tìm thấy file XML gốc của hóa đơn này trên máy.\nHãy kiểm tra lại thư mục XmlStorage hoặc đồng bộ lại có tích chọn 'Tải file XML'.",
                "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnOpenBrowser_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_tempHtmlPath))
            {
                Process.Start(new ProcessStartInfo(_tempHtmlPath) { UseShellExecute = true });
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void CleanUpTempFile()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_tempHtmlPath) && File.Exists(_tempHtmlPath))
                {
                    File.Delete(_tempHtmlPath);
                }
            }
            catch { }
        }
    }
}
