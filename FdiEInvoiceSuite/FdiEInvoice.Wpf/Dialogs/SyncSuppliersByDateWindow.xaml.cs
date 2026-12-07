using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class SyncSuppliersByDateWindow : Window
    {
        private readonly IEInvoiceRepository _repo;
        private readonly string _companyTaxCode;
        private List<NhaCungCapEntity> _rows = new();
        private bool _showingRiskyOnly;
        private bool _isLoading;
        private bool _isRunning;
        private CancellationTokenSource? _cts;

        public bool Changed { get; private set; }

        public SyncSuppliersByDateWindow(IEInvoiceRepository repo, string companyTaxCode)
        {
            InitializeComponent();
            _repo = repo;
            _companyTaxCode = companyTaxCode;

            _isLoading = true;
            DpTo.SelectedDate = DateTime.Today;
            DpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            _isLoading = false;

            Loaded += async (_, _) => await LoadPeriodSuppliersAsync();
        }

        private async void DateFilter_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !IsLoaded) return;
            await LoadPeriodSuppliersAsync();
        }

        private async void BtnReload_Click(object sender, RoutedEventArgs e)
        {
            await LoadPeriodSuppliersAsync();
        }

        private async Task LoadPeriodSuppliersAsync()
        {
            var from = DpFrom.SelectedDate;
            var to = DpTo.SelectedDate;
            if (!from.HasValue || !to.HasValue) return;

            await _repo.ExtractSuppliersFromInvoicesAsync(_companyTaxCode, from, to);
            _rows = await _repo.GetSuppliersAsync(_companyTaxCode, null, from, to);
            _showingRiskyOnly = false;
            RefreshGridAndStats();
        }

        private void RefreshGridAndStats()
        {
            int total = _rows.Count;
            int checkedCount = _rows.Count(r => r.StatusChecked);
            int active = _rows.Count(r => string.Equals((r.Status ?? "").Trim(), "NNT đang hoạt động", StringComparison.OrdinalIgnoreCase));
            int risky = _rows.Count(r => PostgresFdiRepository.IsRiskyStatus(r.Status));

            LblSummary.Text = $"Đã tìm thấy {total} nhà cung cấp. Đã kiểm tra {checkedCount}/{total} nhà cung cấp.";
            LblActive.Text = active.ToString();
            LblRisky.Text = risky.ToString();
            BtnFilterRisky.Visibility = risky > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnFilterRisky.Content = _showingRiskyOnly ? "Xem tất cả" : "Xem nhà cung cấp rủi ro";

            var view = _showingRiskyOnly
                ? _rows.Where(r => PostgresFdiRepository.IsRiskyStatus(r.Status)).ToList()
                : _rows;

            LblListHeader.Text = _showingRiskyOnly
                ? $"Danh sách {view.Count} nhà cung cấp rủi ro"
                : $"Tìm thấy {total} nhà cung cấp trong khoảng thời gian đã chọn";

            GridPeriodSuppliers.ItemsSource = view;

            bool hasData = total > 0 && !_isRunning;
            BtnSyncAndApply.IsEnabled = hasData;
            BtnSyncLatest.IsEnabled = hasData;
            BtnApplyOnly.IsEnabled = hasData;
        }

        private void BtnFilterRisky_Click(object sender, RoutedEventArgs e)
        {
            _showingRiskyOnly = !_showingRiskyOnly;
            RefreshGridAndStats();
        }

        private async void BtnSyncLatest_Click(object sender, RoutedEventArgs e)
        {
            await RunSyncAsync(applyAfter: false);
        }

        private async void BtnApplyOnly_Click(object sender, RoutedEventArgs e)
        {
            await ApplyToInvoicesAsync();
        }

        private async void BtnSyncAndApply_Click(object sender, RoutedEventArgs e)
        {
            await RunSyncAsync(applyAfter: true);
        }

        private async Task RunSyncAsync(bool applyAfter)
        {
            if (_isRunning) return;
            var from = DpFrom.SelectedDate;
            var to = DpTo.SelectedDate;
            if (!from.HasValue || !to.HasValue) return;

            SetRunningState(true);
            PbSync.IsIndeterminate = true;
            LblProgress.Text = "Đang kiểm tra kết nối tới tracuunnt.gdt.gov.vn...";
            _cts = new CancellationTokenSource();

            try
            {
                using var http = SupplierRiskService.CreateDefaultHttpClient();
                var svc = new SupplierRiskService(http);

                var progress = new Progress<SupplierBatchProgress>(p =>
                {
                    PbSync.IsIndeterminate = false;
                    PbSync.Maximum = Math.Max(1, p.Total);
                    PbSync.Value = p.Current;
                    LblProgress.Text = string.IsNullOrEmpty(p.CurrentTaxCode)
                        ? $"Bắt đầu đồng bộ {p.Total} nhà cung cấp..."
                        : $"Đang tra cứu {p.Current}/{p.Total}: {p.CurrentTaxCode} (Thành công: {p.Success}, Lỗi: {p.Failed})";
                });

                var result = await svc.BatchLookupTaxCodesAsync(
                    _repo,
                    _companyTaxCode,
                    SupplierSyncMode.All,
                    from,
                    to,
                    progress,
                    _cts.Token);

                if (result.SiteDown)
                {
                    MessageBox.Show(
                        "Trang tracuunnt.gdt.gov.vn đang gặp vấn đề hoặc không phản hồi, vui lòng thử lại sau!",
                        "Cảnh báo",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                Changed = true;
                await LoadPeriodSuppliersAsync();

                if (applyAfter && !result.Cancelled)
                {
                    await ApplyToInvoicesCoreAsync(from, to);
                }
                else
                {
                    MessageBox.Show(
                        $"Đã đồng bộ thông tin mới nhất cho {result.Success}/{result.Total} nhà cung cấp.",
                        "Hoàn thành",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (OperationCanceledException)
            {
                Changed = true;
                await LoadPeriodSuppliersAsync();
                LblProgress.Text = "Đã dừng đồng bộ.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi đồng bộ: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetRunningState(false);
                _cts?.Dispose();
                _cts = null;
            }
        }

        private async Task ApplyToInvoicesAsync()
        {
            if (_isRunning) return;
            var from = DpFrom.SelectedDate;
            var to = DpTo.SelectedDate;
            if (!from.HasValue || !to.HasValue) return;

            SetRunningState(true);
            try
            {
                await ApplyToInvoicesCoreAsync(from, to);
            }
            finally
            {
                SetRunningState(false);
            }
        }

        private async Task ApplyToInvoicesCoreAsync(DateTime? from, DateTime? to)
        {
            int updated = await _repo.ApplySupplierStatusToInvoicesAsync(_companyTaxCode, from, to);
            Changed = true;
            MessageBox.Show(
                $"Đã cập nhật trạng thái NNT cho {updated} hóa đơn mua vào trong khoảng thời gian đã chọn.",
                "Hoàn thành",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void SetRunningState(bool running)
        {
            _isRunning = running;
            DpFrom.IsEnabled = !running;
            DpTo.IsEnabled = !running;
            BtnSyncAndApply.IsEnabled = !running && _rows.Count > 0;
            BtnSyncLatest.IsEnabled = !running && _rows.Count > 0;
            BtnApplyOnly.IsEnabled = !running && _rows.Count > 0;
            BtnCancelRun.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            PanelProgress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnCancelRun_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            LblProgress.Text = "Đang dừng...";
        }

        private void GridPeriodSuppliers_LoadingRow(object? sender, DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (_isRunning) _cts?.Cancel();
        }
    }
}
