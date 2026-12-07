using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class TaxExportWindow : Window
    {
        private readonly string _userName;
        private readonly string _source;
        private readonly ITaxDocumentRepository _taxRepo;

        public TaxExportWindow(string userName, string source, ITaxDocumentRepository taxRepo)
        {
            InitializeComponent();
            _userName = userName.Trim();
            _source = ToKhaiSourceConstants.Normalize(source);
            _taxRepo = taxRepo;

            LblSubtitle.Text = _source == ToKhaiSourceConstants.ThueDienTu
                ? "Xuất file đối soát và tải tờ khai, giấy nộp tiền (Thuế điện tử)"
                : "Xuất file đối soát và tải tờ khai, giấy nộp tiền (Dịch vụ công)";

            DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = DateTime.Today;

            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            TxtFolder.Text = Directory.Exists(downloads)
                ? downloads
                : Path.Combine(AppContext.BaseDirectory, "Exports");
        }

        private void BtnPresetQuarter_Click(object sender, RoutedEventArgs e)
        {
            var today = DateTime.Today;
            int qStartMonth = ((today.Month - 1) / 3) * 3 + 1;
            DpFrom.SelectedDate = new DateTime(today.Year, qStartMonth, 1);
            DpTo.SelectedDate = today;
        }

        private void BtnPresetYear_Click(object sender, RoutedEventArgs e)
        {
            DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
        }

        private void BtnPresetLastYear_Click(object sender, RoutedEventArgs e)
        {
            int y = DateTime.Today.Year - 1;
            DpFrom.SelectedDate = new DateTime(y, 1, 1);
            DpTo.SelectedDate = new DateTime(y, 12, 31);
        }

        private void BtnPresetSince2022_Click(object sender, RoutedEventArgs e)
        {
            DpFrom.SelectedDate = new DateTime(2022, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu file tải ra",
                InitialDirectory = TxtFolder.Text
            };
            if (dlg.ShowDialog() == true) TxtFolder.Text = dlg.FolderName;
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (DpFrom.SelectedDate == null || DpTo.SelectedDate == null)
            {
                MessageBox.Show("Vui lòng chọn khoảng ngày Từ ngày và Đến ngày.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (DpFrom.SelectedDate.Value.Date > DpTo.SelectedDate.Value.Date)
            {
                MessageBox.Show("Từ ngày không được lớn hơn Đến ngày.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string folder = TxtFolder.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder))
            {
                MessageBox.Show("Vui lòng chọn thư mục lưu file.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetBusy(true);
            try
            {
                DateTime from = DpFrom.SelectedDate.Value.Date;
                DateTime to = DpTo.SelectedDate.Value.Date;

                var declarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = _userName,
                    Source = _source,
                    NgayNopFrom = from,
                    NgayNopTo = to
                });

                var gnts = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
                {
                    UserName = _userName,
                    NgayLapGNTFrom = from,
                    NgayLapGNTTo = to
                });

                if (declarations.Count == 0 && gnts.Count == 0)
                {
                    MessageBox.Show(
                        $"Không có tờ khai hoặc giấy nộp tiền nào trong khoảng {from:dd/MM/yyyy} - {to:dd/MM/yyyy}.\nHãy đồng bộ dữ liệu trước khi xuất.",
                        "Chưa có dữ liệu", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var result = await Task.Run(() => new FdiTaxExportService().ExportPackage(
                    _userName, _source, from, to, declarations, gnts, folder));

                string warnText = result.Warnings.Count > 0
                    ? $"\n\nCảnh báo ({result.Warnings.Count}):\n- " + string.Join("\n- ", result.Warnings.GetRange(0, Math.Min(5, result.Warnings.Count)))
                    : "";

                var openConfirm = MessageBox.Show(
                    $"Xuất file đối soát thành công!\n" +
                    $"- Tờ khai: {result.ToKhaiCount} (copy {result.CopiedToKhaiFiles} file)\n" +
                    $"- Giấy nộp tiền: {result.GiayNopTienCount} (copy {result.CopiedGntFiles} file)\n" +
                    $"- File Excel: {Path.GetFileName(result.ExcelFile)}{warnText}\n\n" +
                    "Bạn có muốn mở thư mục chứa file không?",
                    "Xuất file thành công", MessageBoxButton.YesNo, MessageBoxImage.Information);

                if (openConfirm == MessageBoxResult.Yes && Directory.Exists(result.CompanyDir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.CompanyDir}\"") { UseShellExecute = true });
                }

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi khi xuất file đối soát: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            BtnExport.IsEnabled = !busy;
            BtnCancel.IsEnabled = !busy;
            PanelProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
