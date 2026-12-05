using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FdiEInvoice.Core.Data;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Wpf.Dialogs;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf
{
    public partial class MainWindow : Window
    {
        private WpfAppConfig _config;
        private IEInvoiceRepository _repo = null!;
        private List<CompanyAccountEntity> _companies = new();
        private CompanyAccountEntity? _currentCompany;

        public MainWindow()
        {
            InitializeComponent();
            _config = WpfConfigStore.Load();

            Sold_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Sold_DpTo.SelectedDate = DateTime.Today;
            Pur_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Pur_DpTo.SelectedDate = DateTime.Today;

            Loaded += async (_, _) => await InitializeStorageAsync();
        }

        private async Task InitializeStorageAsync()
        {
            if (!string.Equals(_config.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase))
            {
                _repo = new LocalJsonFdiRepository();
                LblPgBadge.Text = "Lưu Cục Bộ (Sẵn sàng - Không cần MK)";
                _currentCompany = null;
                await LoadCompaniesAsync();
                await RefreshCurrentTabAsync();
                return;
            }

            _repo = new PostgresFdiRepository(_config.Postgres);
            try
            {
                await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(
                    _config.Postgres.Host,
                    _config.Postgres.Port,
                    _config.Postgres.Database,
                    _config.Postgres.Username,
                    _config.Postgres.Password);

                LblPgBadge.Text = $"PostgreSQL: {_config.Postgres.Host}:{_config.Postgres.Port}/{_config.Postgres.Database}";
                _currentCompany = null;
                await LoadCompaniesAsync();
                await RefreshCurrentTabAsync();
            }
            catch (Exception ex)
            {
                LblPgBadge.Text = "PostgreSQL: Chưa kết nối";
                LblFooterStatus.Text = "Lỗi kết nối PostgreSQL: " + ex.Message;
                var dlg = new PostgresSettingsWindow(_config) { Owner = this };
                dlg.ShowDialog();
                if (dlg.Saved)
                {
                    await InitializeStorageAsync();
                }
            }
        }

        private async Task LoadCompaniesAsync()
        {
            await CompanyCatalog.ImportAsync(_repo);
            _companies = await _repo.GetCompaniesAsync();
            CbCompany.ItemsSource = _companies;
            UpdateCompanySearchResults();
            if (_currentCompany == null && _companies.Count > 0)
            {
                CbCompany.SelectedIndex = 0;
                _currentCompany = _companies[0];
            }
        }

        private void TxtCompanySearch_TextChanged(object sender, TextChangedEventArgs e) => UpdateCompanySearchResults();

        private void UpdateCompanySearchResults()
        {
            if (TxtCompanySearch == null || LbCompanySearchResults == null || CompanySearchPopup == null) return;

            string query = TxtCompanySearch.Text.Trim();
            if (query.Length == 0)
            {
                CompanySearchPopup.IsOpen = false;
                LbCompanySearchResults.ItemsSource = null;
                return;
            }

            var matches = _companies.Where(c =>
                c.DisplayLabel.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            LbCompanySearchResults.ItemsSource = matches;
            LblCompanyNoResults.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            CompanySearchPopup.IsOpen = true;
        }

        private void TxtCompanySearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                TxtCompanySearch.Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && LbCompanySearchResults.Items.Count > 0)
            {
                SelectCompanyFromSearch((CompanyAccountEntity)LbCompanySearchResults.Items[0]);
                e.Handled = true;
            }
        }

        private void LbCompanySearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbCompanySearchResults.SelectedItem is CompanyAccountEntity company)
                SelectCompanyFromSearch(company);
        }

        private void SelectCompanyFromSearch(CompanyAccountEntity company)
        {
            CompanySearchPopup.IsOpen = false;
            CbCompany.SelectedItem = company;
            TxtCompanySearch.Clear();
        }

        private async void CbCompany_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _currentCompany = CbCompany.SelectedItem as CompanyAccountEntity;
            if (_currentCompany != null)
            {
                await RefreshCurrentTabAsync();
            }
        }

        private async void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source == MainTabControl && IsLoaded && _currentCompany != null)
            {
                await RefreshCurrentTabAsync();
            }
        }

        private async Task RefreshCurrentTabAsync()
        {
            if (_currentCompany == null) return;
            try
            {
                string tag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "SOLD";
                if (tag == "SOLD") await LoadInvoicesAsync("SOLD");
                else if (tag == "PURCHASE") await LoadInvoicesAsync("PURCHASE");
                else if (tag == "SUPPLIERS") await LoadSuppliersAsync();
                else if (tag == "HISTORY") await LoadHistoryAsync();
            }
            catch (Exception ex)
            {
                LblFooterStatus.Text = "Lỗi tải dữ liệu: " + ex.Message;
            }
        }

        private InvoiceFilter ReadFilter(string type)
        {
            bool sold = type == "SOLD";
            var txtMst = sold ? Sold_TxtPartnerMst : Pur_TxtPartnerMst;
            var txtCccd = sold ? Sold_TxtCccd : Pur_TxtCccd;
            var cbTthai = sold ? Sold_CbTthai : Pur_CbTthai;
            var cbTtxly = sold ? Sold_CbTtxly : Pur_CbTtxly;
            var dpFrom = sold ? Sold_DpFrom : Pur_DpFrom;
            var dpTo = sold ? Sold_DpTo : Pur_DpTo;
            var txtMau = sold ? Sold_TxtMauSo : Pur_TxtMauSo;
            var txtSo = sold ? Sold_TxtShdon : Pur_TxtShdon;
            var txtKyHieu = sold ? Sold_TxtKhhdon : Pur_TxtKhhdon;
            var chkUyNhiem = sold ? Sold_ChkUyNhiem : Pur_ChkUyNhiem;

            return new InvoiceFilter
            {
                CompanyTaxCode = _currentCompany!.TaxCode,
                InvoiceType = type,
                PartnerMst = txtMst.Text,
                BuyerCccd = txtCccd.Text,
                Tthai = int.TryParse((cbTthai.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int tt) ? tt : null,
                Ttxly = int.TryParse((cbTtxly.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int tx) ? tx : null,
                Khmshdon = int.TryParse(txtMau.Text, out int ms) ? ms : null,
                Shdon = int.TryParse(txtSo.Text, out int sh) ? sh : null,
                Khhdon = txtKyHieu.Text,
                OnlyUyNhiem = chkUyNhiem.IsChecked == true ? true : null,
                DateFrom = dpFrom.SelectedDate,
                DateTo = dpTo.SelectedDate,
                Limit = 500
            };
        }

        private async Task LoadInvoicesAsync(string type)
        {
            var filter = ReadFilter(type);
            var (items, total) = await _repo.QueryInvoicesAsync(filter, includeLines: false);
            var lines = await _repo.QueryFlatLinesAsync(filter);

            if (type == "SOLD")
            {
                GridSoldSummary.ItemsSource = items;
                GridSoldDetails.ItemsSource = lines;
            }
            else
            {
                GridPurSummary.ItemsSource = items;
                GridPurDetails.ItemsSource = lines;
            }
            LblFooterStatus.Text = $"[{_currentCompany?.TaxCode}] {type}: {items.Count}/{total} hóa đơn, {lines.Count} dòng chi tiết.";
        }

        private async Task LoadSuppliersAsync()
        {
            var list = await _repo.GetSuppliersAsync(_currentCompany!.TaxCode, TxtSupSearch.Text);
            GridSuppliers.ItemsSource = list;

            int active = list.Count(s => (s.Status ?? "").Contains("đang hoạt động", StringComparison.OrdinalIgnoreCase));
            int risky = list.Count(s => PostgresFdiRepository.IsRiskyStatus(s.Status));
            int uncheckedCount = list.Count - active - risky;
            LblSupStats.Text = $"Thông tin trạng thái nhà cung cấp:   Tổng: {list.Count}   |   Chưa kiểm tra: {uncheckedCount}   |   Đang hoạt động: {active}   |   Rủi ro: {risky}";
        }

        private async Task LoadHistoryAsync()
        {
            GridHistory.ItemsSource = await _repo.GetSyncHistoriesAsync(_currentCompany!.TaxCode);
        }

        private async void BtnSearchSold_Click(object sender, RoutedEventArgs e) => await LoadInvoicesAsync("SOLD");
        private async void BtnSearchPur_Click(object sender, RoutedEventArgs e) => await LoadInvoicesAsync("PURCHASE");

        private async void BtnResetSold_Click(object sender, RoutedEventArgs e)
        {
            Sold_TxtPartnerMst.Text = Sold_TxtCccd.Text = Sold_TxtMauSo.Text = Sold_TxtShdon.Text = Sold_TxtKhhdon.Text = "";
            Sold_CbTthai.SelectedIndex = 0;
            Sold_CbTtxly.SelectedIndex = 0;
            Sold_ChkUyNhiem.IsChecked = false;
            await LoadInvoicesAsync("SOLD");
        }

        private async void BtnResetPur_Click(object sender, RoutedEventArgs e)
        {
            Pur_TxtPartnerMst.Text = Pur_TxtCccd.Text = Pur_TxtMauSo.Text = Pur_TxtShdon.Text = Pur_TxtKhhdon.Text = "";
            Pur_CbTthai.SelectedIndex = 0;
            Pur_CbTtxly.SelectedIndex = 0;
            Pur_ChkUyNhiem.IsChecked = false;
            await LoadInvoicesAsync("PURCHASE");
        }

        private async void BtnImportXml_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var dlg = new OpenFileDialog
            {
                Multiselect = true,
                Filter = "Hóa đơn NĐ123 (*.xml;*.zip)|*.xml;*.zip|Tất cả (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            var parser = new XmlInvoiceParser();
            string saveDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", _currentCompany.TaxCode);
            var parsed = new List<FdiInvoiceEntity>();

            foreach (var file in dlg.FileNames)
            {
                await using var fs = File.OpenRead(file);
                parsed.AddRange(parser.ParseFromStream(fs, Path.GetFileName(file), _currentCompany.TaxCode, saveDir));
            }

            var (ins, upd) = await _repo.UpsertInvoicesAsync(_currentCompany.TaxCode, parsed);
            await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
            {
                DateFrom = DateTime.Today,
                DateTo = DateTime.Today,
                CompanyTaxCode = _currentCompany.TaxCode,
                TotalDocument = parsed.Count,
                SyncedDocument = ins + upd,
                Status = "COMPLETED",
                DocumentTye = "PURCHASE_INVOICE",
                Type = "HDDT",
                Description = $"Import {dlg.FileNames.Length} tệp XML/ZIP -> {parsed.Count} HĐ ({ins} mới, {upd} cập nhật)."
            });

            MessageBox.Show($"Đã nhập {parsed.Count} hóa đơn ({ins} mới, {upd} cập nhật) vào PostgreSQL!");
            await RefreshCurrentTabAsync();
        }

        private async void BtnSyncGdt_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var dlg = new SyncWindow(_currentCompany, _repo) { Owner = this };
            dlg.ShowDialog();
            if (dlg.SyncCompleted)
            {
                Sold_DpFrom.SelectedDate = dlg.SyncedFrom;
                Sold_DpTo.SelectedDate = dlg.SyncedTo;
                Pur_DpFrom.SelectedDate = dlg.SyncedFrom;
                Pur_DpTo.SelectedDate = dlg.SyncedTo;
                await RefreshCurrentTabAsync();
            }
        }

        private void BtnExportPackage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var dlg = new ExportWindow(_currentCompany.TaxCode, _repo) { Owner = this };
            dlg.ShowDialog();
        }

        private async void BtnPreviewHtml_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not FdiInvoiceEntity row) return;
            var full = await _repo.GetInvoiceByIdAsync(row.Id) ?? row;
            var dlg = new InvoicePreviewWindow(full) { Owner = this };
            dlg.ShowDialog();
        }

        private void GridInvoiceSummary_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.Row.Item is not FdiInvoiceEntity inv) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await _repo.UpdateInvoiceFlagsAsync(inv.Id, inv.IsTuChoiKeKhai, inv.IsKhongDuDieuKienKhauTru, null);
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private async void BtnSearchSuppliers_Click(object sender, RoutedEventArgs e) => await LoadSuppliersAsync();

        private async void BtnExtractSuppliers_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            int cnt = await _repo.ExtractSuppliersFromInvoicesAsync(_currentCompany.TaxCode);
            MessageBox.Show($"Đã trích xuất {cnt} nhà cung cấp từ hóa đơn mua vào.");
            await LoadSuppliersAsync();
        }

        private async void BtnVerifySuppliers_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            LblFooterStatus.Text = "Đang kiểm tra trạng thái MST nhà cung cấp...";
            var svc = new SupplierRiskService(new HttpClient());
            var (checkedCnt, riskyCnt) = await svc.BatchVerifyAsync(_repo, _currentCompany.TaxCode);
            MessageBox.Show($"Đã kiểm tra {checkedCnt} nhà cung cấp (phát hiện {riskyCnt} rủi ro).");
            await LoadSuppliersAsync();
        }

        private async void BtnExportSuppliers_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var list = await _repo.GetSuppliersAsync(_currentCompany.TaxCode);
            var sfd = new SaveFileDialog
            {
                FileName = $"Trang_Thai_Nha_Cung_Cap_{_currentCompany.TaxCode}.xlsx",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx"
            };
            if (sfd.ShowDialog() == true)
            {
                byte[] bytes = new ExcelAndRenderService().BuildSuppliersWorkbookBytes(list);
                await File.WriteAllBytesAsync(sfd.FileName, bytes);
                MessageBox.Show("Đã xuất file trạng thái nhà cung cấp!");
            }
        }

        private async void BtnAddCompany_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CompanyWindow(_repo) { Owner = this };
            dlg.ShowDialog();
            if (dlg.SavedCompany != null)
            {
                await LoadCompaniesAsync();
                CbCompany.SelectedValue = dlg.SavedCompany.TaxCode;
            }
        }

        private async void BtnPgSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new PostgresSettingsWindow(_config) { Owner = this };
            dlg.ShowDialog();
            if (dlg.Saved) await InitializeStorageAsync();
        }

        private async void BtnRunParityBot_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            try
            {
                var fdiRepo = new PostgresFdiRepository(_config.FdiReferencePostgres);
                await fdiRepo.TestConnectionAsync();

                var (fdiSold, _) = await fdiRepo.QueryInvoicesAsync(new InvoiceFilter { CompanyTaxCode = _currentCompany.TaxCode, InvoiceType = "SOLD", Limit = 5000 }, true);
                var (fdiPur, _) = await fdiRepo.QueryInvoicesAsync(new InvoiceFilter { CompanyTaxCode = _currentCompany.TaxCode, InvoiceType = "PURCHASE", Limit = 5000 }, true);
                var expected = fdiSold.Concat(fdiPur).ToList();

                var (csSold, _) = await _repo.QueryInvoicesAsync(new InvoiceFilter { CompanyTaxCode = _currentCompany.TaxCode, InvoiceType = "SOLD", Limit = 5000 }, true);
                var (csPur, _) = await _repo.QueryInvoicesAsync(new InvoiceFilter { CompanyTaxCode = _currentCompany.TaxCode, InvoiceType = "PURCHASE", Limit = 5000 }, true);
                var actual = csSold.Concat(csPur).ToList();

                var report = FdiParityBot.CompareInvoices(_currentCompany.TaxCode, expected, actual);
                string summary = report.IsFullParity
                    ? $"BOT ĐỐI CHIẾU THÀNH CÔNG 100%!\nSố hóa đơn FDI: {report.ExpectedCount}\nSố hóa đơn C#: {report.ActualCount}\nKhớp hoàn toàn: {report.MatchedInvoices}"
                    : $"PHÁT HIỆN {report.Differences.Count} ĐIỂM LỆCH:\n" +
                      string.Join("\n", report.Differences.Take(12).Select(d => $"- {d.InvoiceKey} [{d.Field}]: FDI='{d.ExpectedFdi}' vs C#='{d.ActualCSharp}'"));

                MessageBox.Show(summary, "Báo cáo Bot Đối Chiếu FDI", MessageBoxButton.OK,
                    report.IsFullParity ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không kết nối được tới PostgreSQL gốc của App FDI ({_config.FdiReferencePostgres.Host}:{_config.FdiReferencePostgres.Port}):\n{ex.Message}\n\nBạn có thể chỉnh cổng/mật khẩu DB gốc của FDI trong nút '⚙ Cấu hình PostgreSQL'.",
                    "Chưa kết nối DB FDI", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }
}
