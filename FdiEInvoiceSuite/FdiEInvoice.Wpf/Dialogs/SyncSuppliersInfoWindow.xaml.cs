using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class SyncSuppliersInfoWindow : Window
    {
        private readonly IEInvoiceRepository _repo;
        private readonly string _companyTaxCode;
        private CancellationTokenSource? _cts;
        private bool _isRunning;

        public bool SyncCompleted { get; private set; }

        public SyncSuppliersInfoWindow(IEInvoiceRepository repo, string companyTaxCode)
        {
            InitializeComponent();
            _repo = repo;
            _companyTaxCode = companyTaxCode;
        }

        private async void BtnSync_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;

            _isRunning = true;
            BtnSync.IsEnabled = false;
            RbMissing.IsEnabled = false;
            RbAll.IsEnabled = false;
            PanelProgress.Visibility = Visibility.Visible;
            PbSync.IsIndeterminate = true;
            LblProgress.Text = "Đang kiểm tra kết nối tới tracuunnt.gdt.gov.vn...";
            _cts = new CancellationTokenSource();

            try
            {
                await _repo.ExtractSuppliersFromInvoicesAsync(_companyTaxCode);

                using var http = SupplierRiskService.CreateDefaultHttpClient();
                var svc = new SupplierRiskService(http);

                if (await svc.IsSiteDownAsync("doanhNghiep", _cts.Token))
                {
                    MessageBox.Show(
                        "Trang tracuunnt.gdt.gov.vn đang gặp vấn đề hoặc không phản hồi, vui lòng thử đồng bộ lại sau!",
                        "Cảnh báo",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var mode = RbAll.IsChecked == true ? SupplierSyncMode.All : SupplierSyncMode.Missing;
                var progress = new Progress<SupplierBatchProgress>(p =>
                {
                    PbSync.IsIndeterminate = false;
                    PbSync.Maximum = Math.Max(1, p.Total);
                    PbSync.Value = p.Current;
                    LblProgress.Text = string.IsNullOrEmpty(p.CurrentTaxCode)
                        ? $"Bắt đầu kiểm tra {p.Total} MST..."
                        : $"Đang tra cứu {p.Current}/{p.Total}: {p.CurrentTaxCode} (Thành công: {p.Success}, Lỗi: {p.Failed})";
                });

                var result = await svc.BatchLookupTaxCodesAsync(
                    _repo,
                    _companyTaxCode,
                    mode,
                    progress: progress,
                    ct: _cts.Token);

                if (result.SiteDown)
                {
                    MessageBox.Show(
                        "Trang tracuunnt.gdt.gov.vn đang gặp vấn đề, vui lòng thử đồng bộ lại sau!",
                        "Cảnh báo",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                SyncCompleted = true;
                if (result.Total == 0)
                {
                    MessageBox.Show("Không có nhà cung cấp nào cần đồng bộ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(
                        $"Đã đồng bộ xong {result.Processed}/{result.Total} MST.\n• Thành công: {result.Success}\n• Không tra cứu được / lỗi: {result.Failed}",
                        "Hoàn thành",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                DialogResult = true;
            }
            catch (OperationCanceledException)
            {
                SyncCompleted = true;
                LblProgress.Text = "Đã hủy đồng bộ.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi đồng bộ nhà cung cấp: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isRunning = false;
                _cts?.Dispose();
                _cts = null;
                BtnSync.IsEnabled = true;
                RbMissing.IsEnabled = true;
                RbAll.IsEnabled = true;
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning)
            {
                _cts?.Cancel();
                LblProgress.Text = "Đang dừng...";
            }
            else
            {
                DialogResult = SyncCompleted;
            }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (_isRunning)
            {
                _cts?.Cancel();
            }
        }
    }
}
