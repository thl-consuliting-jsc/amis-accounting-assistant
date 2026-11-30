using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        private readonly ExcelAndRenderService _exporter = new();

        public ExportWindow(string companyTaxCode, IEInvoiceRepository repo)
        {
            InitializeComponent();
            _companyTaxCode = companyTaxCode;
            _repo = repo;
            DpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpTo.SelectedDate = DateTime.Today;
            TxtFolder.Text = Path.Combine(AppContext.BaseDirectory, "Exports", companyTaxCode);
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Chọn thư mục lưu file xuất hóa đơn" };
            if (dlg.ShowDialog() == true)
            {
                TxtFolder.Text = dlg.FolderName;
            }
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            BtnExport.IsEnabled = false;
            try
            {
                string type = (CbType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";
                var from = DpFrom.SelectedDate;
                var to = DpTo.SelectedDate;

                var sold = type is "ALL" or "SOLD"
                    ? (await _repo.QueryInvoicesAsync(new InvoiceFilter
                    {
                        CompanyTaxCode = _companyTaxCode, InvoiceType = "SOLD", DateFrom = from, DateTo = to, Limit = 5000
                    }, includeLines: true)).Items
                    : new List<FdiInvoiceEntity>();

                var purchase = type is "ALL" or "PURCHASE"
                    ? (await _repo.QueryInvoicesAsync(new InvoiceFilter
                    {
                        CompanyTaxCode = _companyTaxCode, InvoiceType = "PURCHASE", DateFrom = from, DateTo = to, Limit = 5000
                    }, includeLines: true)).Items
                    : new List<FdiInvoiceEntity>();

                string outDir = string.IsNullOrWhiteSpace(TxtFolder.Text)
                    ? Path.Combine(AppContext.BaseDirectory, "Exports", _companyTaxCode)
                    : TxtFolder.Text.Trim();

                var (excelPath, htmlCnt, xmlCnt, pdfCnt) = await _exporter.ExportPackageToFolderAsync(
                    _companyTaxCode,
                    sold,
                    purchase,
                    outDir,
                    ChkHtml.IsChecked == true,
                    ChkXml.IsChecked == true,
                    ChkPdf.IsChecked == true);

                var res = MessageBox.Show(
                    $"Đã xuất xong!\nFile Excel: {excelPath}\nKèm: {htmlCnt} HTML, {xmlCnt} XML, {pdfCnt} PDF.\n\nBạn có muốn mở thư mục chứa file không?",
                    "Xuất file thành công", MessageBoxButton.YesNo, MessageBoxImage.Information);

                if (res == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", outDir) { UseShellExecute = true });
                }
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi xuất file: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnExport.IsEnabled = true;
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
