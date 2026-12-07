using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        private readonly TaxPortalSessionStore _taxSessions = new();
        private readonly WpfSyncSchedulerEngine _scheduler;
        private List<CompanyAccountEntity> _companies = new();
        private CompanyAccountEntity? _currentCompany;
        private bool _suppressMainTabSelection;
        private bool _suppressCompanySelectionChanged;
        private bool _isShowingTaxWarning;
        private long _lastTaxWarningTicks;
        private int _lastNonTaxTabIndex;
        private bool _isBackgroundSyncRunning;
        private SyncWindow? _openSyncWindow;
        private Dialogs.TaxSyncWindow? _openTaxSyncWindow;

        public MainWindow()
        {
            InitializeComponent();
            _config = WpfConfigStore.Load();
            _scheduler = new WpfSyncSchedulerEngine(Dispatcher, () => _repo, _taxSessions);
            _scheduler.ProgressChanged += (running, msg) =>
            {
                _isBackgroundSyncRunning = running;
                LblFooterStatus.Text = msg;
                BtnStopBackgroundSync.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                if (BannerBackgroundSync != null)
                {
                    BannerBackgroundSync.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                    LblBannerSyncStatus.Text = msg;
                }
            };
            _scheduler.DataUpdated += async updatedTaxCode =>
            {
                try
                {
                    string activeTag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "EINVOICE";
                    if (activeTag == "HISTORY")
                        await LoadHistoryAsync();
                    else if (activeTag == "OVERVIEW")
                        await LoadOverviewTabAsync();
                    else if (_currentCompany != null &&
                             _currentCompany.TaxCode.Equals(updatedTaxCode, StringComparison.OrdinalIgnoreCase))
                        await RefreshCurrentTabAsync(silent: true);
                }
                catch { }
            };

            InitializeOverviewYears();

            Sold_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Sold_DpTo.SelectedDate = DateTime.Today;
            Pur_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Pur_DpTo.SelectedDate = DateTime.Today;
            Tax_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Tax_DpTo.SelectedDate = DateTime.Today;
            Gnt_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Gnt_DpTo.SelectedDate = DateTime.Today;

            Loaded += async (_, _) => await InitializeStorageAsync();
            Closed += (_, _) =>
            {
                _scheduler.Dispose();
                _taxSessions.Dispose();
            };
        }

        private async Task InitializeStorageAsync()
        {
            if (!string.Equals(_config.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase))
            {
                _repo = new LocalJsonFdiRepository();
                PgStatusPillPanel.Visibility = Visibility.Collapsed;
                LblPgBadge.Text = string.Empty;
                _currentCompany = null;
                await LoadCompaniesAsync();
                await RefreshCurrentTabAsync();
                _scheduler.Start();
                return;
            }

            _repo = new PostgresFdiRepository(_config.Postgres);
            PgStatusPillPanel.Visibility = Visibility.Visible;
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
                _scheduler.Start();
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

        private bool _suppressPopupSelection;

        private async Task LoadCompaniesAsync()
        {
            await CompanyCatalog.ImportAsync(_repo);
            _companies = await _repo.GetCompaniesAsync();
            _suppressCompanySelectionChanged = true;
            try
            {
                CbCompany.ItemsSource = _companies;
                UpdateCompanySearchResults();
                if (_currentCompany == null && _companies.Count > 0)
                {
                    CbCompany.SelectedIndex = 0;
                    _currentCompany = _companies[0];
                }
            }
            finally
            {
                _suppressCompanySelectionChanged = false;
            }
            SyncActiveCompanyHeaderBadge();
        }

        private void SyncActiveCompanyHeaderBadge()
        {
            if (LblActiveCompanyName == null || LblActiveCompanyMst == null) return;
            if (_currentCompany == null)
            {
                LblActiveCompanyName.Text = "Chưa chọn doanh nghiệp";
                LblActiveCompanyMst.Text = "MST: --";
                return;
            }
            LblActiveCompanyName.Text = _currentCompany.DisplayName;
            LblActiveCompanyMst.Text = _currentCompany.TaxCode;
        }

        private long _companyPopupClosedTicks;

        private void BtnCompanyPicker_Click(object sender, RoutedEventArgs e)
        {
            if (!CompanySearchPopup.IsOpen && (Environment.TickCount64 - _companyPopupClosedTicks) < 220)
                return;

            UpdateCompanySearchResults();
            CompanySearchPopup.IsOpen = !CompanySearchPopup.IsOpen;
        }

        private void CompanySearchPopup_Opened(object sender, EventArgs e)
        {
            UpdateCompanySearchResults();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ScrollSelectedCompanyIntoView();
                TxtCompanySearch.Focus();
                TxtCompanySearch.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void CompanySearchPopup_Closed(object sender, EventArgs e)
        {
            _companyPopupClosedTicks = Environment.TickCount64;
        }

        private void BtnClearCompanySearch_Click(object sender, RoutedEventArgs e)
        {
            TxtCompanySearch.Clear();
            TxtCompanySearch.Focus();
        }

        private void BtnPopupAddCompany_Click(object sender, RoutedEventArgs e)
        {
            CompanySearchPopup.IsOpen = false;
            BtnAddCompany_Click(sender, e);
        }

        private void TxtCompanySearch_TextChanged(object sender, TextChangedEventArgs e) => UpdateCompanySearchResults();

        private static string FoldVietnamese(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            string normalized = input.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char ch in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;
                sb.Append(ch switch
                {
                    'đ' => 'd',
                    'Đ' => 'D',
                    _ => ch
                });
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private void UpdateCompanySearchResults()
        {
            if (TxtCompanySearch == null || LbCompanySearchResults == null || CompanySearchPopup == null) return;

            string query = TxtCompanySearch.Text.Trim();
            if (BtnClearCompanySearch != null)
                BtnClearCompanySearch.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            List<CompanyAccountEntity> matches;
            if (query.Length == 0)
            {
                matches = _companies;
            }
            else
            {
                string foldedQuery = FoldVietnamese(query);
                matches = _companies.Where(c =>
                    c.DisplayLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    FoldVietnamese(c.DisplayLabel).Contains(foldedQuery, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            _suppressPopupSelection = true;
            try
            {
                LbCompanySearchResults.ItemsSource = matches;
                if (_currentCompany != null)
                {
                    var active = matches.FirstOrDefault(x => x.TaxCode.Equals(_currentCompany.TaxCode, StringComparison.OrdinalIgnoreCase));
                    LbCompanySearchResults.SelectedItem = active ?? (matches.Count > 0 && query.Length > 0 ? matches[0] : null);
                }
                else if (matches.Count > 0 && query.Length > 0)
                {
                    LbCompanySearchResults.SelectedIndex = 0;
                }
            }
            finally
            {
                _suppressPopupSelection = false;
            }

            LbCompanySearchResults.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            LblCompanyNoResults.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (LblCompanyCountHint != null)
            {
                LblCompanyCountHint.Text = query.Length == 0
                    ? $"{_companies.Count} doanh nghiệp"
                    : $"Tìm thấy {matches.Count}/{_companies.Count} doanh nghiệp";
            }
        }

        private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed) return typed;
                var nested = FindDescendant<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private bool ScrollCompanySearchList(int delta)
        {
            if (LbCompanySearchResults == null || LbCompanySearchResults.Items.Count == 0) return false;
            var sv = FindDescendant<ScrollViewer>(LbCompanySearchResults);
            if (sv == null) return false;

            double step = delta * 0.45;
            double target = Math.Clamp(sv.VerticalOffset - step, 0, sv.ScrollableHeight);
            sv.ScrollToVerticalOffset(target);
            return true;
        }

        private void CompanyPopup_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (ScrollCompanySearchList(e.Delta))
                e.Handled = true;
        }

        private void MainWindow_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!CompanySearchPopup.IsOpen || CompanyPopupRootBorder == null) return;

            bool overPopup = CompanyPopupRootBorder.IsMouseOver;
            if (!overPopup && PresentationSource.FromVisual(CompanyPopupRootBorder) != null)
            {
                try
                {
                    Point screenPt = PointToScreen(e.GetPosition(this));
                    Point popupPt = CompanyPopupRootBorder.PointFromScreen(screenPt);
                    overPopup = popupPt.X >= 0 && popupPt.Y >= 0
                             && popupPt.X <= CompanyPopupRootBorder.ActualWidth
                             && popupPt.Y <= CompanyPopupRootBorder.ActualHeight;
                }
                catch { }
            }

            if (overPopup && ScrollCompanySearchList(e.Delta))
                e.Handled = true;
        }

        private void ScrollSelectedCompanyIntoView()
        {
            if (LbCompanySearchResults?.SelectedItem == null) return;
            LbCompanySearchResults.UpdateLayout();
            if (LbCompanySearchResults.ItemContainerGenerator.ContainerFromItem(LbCompanySearchResults.SelectedItem) is FrameworkElement container)
                container.BringIntoView();
            else
                LbCompanySearchResults.ScrollIntoView(LbCompanySearchResults.SelectedItem);
        }

        private void LbCompanySearchResults_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? cur = e.OriginalSource as DependencyObject;
            while (cur != null && !ReferenceEquals(cur, LbCompanySearchResults))
            {
                if (cur is ScrollBar || cur is Thumb || cur is RepeatButton)
                    return;
                if (cur is ListBoxItem item && item.DataContext is CompanyAccountEntity company)
                {
                    SelectCompanyFromSearch(company);
                    e.Handled = true;
                    return;
                }
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        private void TxtCompanySearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(TxtCompanySearch.Text))
                    TxtCompanySearch.Clear();
                else
                    CompanySearchPopup.IsOpen = false;
                e.Handled = true;
            }
            else if ((e.Key == Key.Down || e.Key == Key.PageDown) && LbCompanySearchResults.Items.Count > 0)
            {
                int jump = e.Key == Key.PageDown ? 5 : 1;
                int next = Math.Min(LbCompanySearchResults.Items.Count - 1, Math.Max(0, LbCompanySearchResults.SelectedIndex + jump));
                _suppressPopupSelection = true;
                try
                {
                    LbCompanySearchResults.SelectedIndex = next;
                    ScrollSelectedCompanyIntoView();
                }
                finally { _suppressPopupSelection = false; }
                e.Handled = true;
            }
            else if ((e.Key == Key.Up || e.Key == Key.PageUp) && LbCompanySearchResults.Items.Count > 0)
            {
                int jump = e.Key == Key.PageUp ? 5 : 1;
                int prev = Math.Max(0, (LbCompanySearchResults.SelectedIndex < 0 ? 0 : LbCompanySearchResults.SelectedIndex) - jump);
                _suppressPopupSelection = true;
                try
                {
                    LbCompanySearchResults.SelectedIndex = prev;
                    ScrollSelectedCompanyIntoView();
                }
                finally { _suppressPopupSelection = false; }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && LbCompanySearchResults.Items.Count > 0)
            {
                var pick = LbCompanySearchResults.SelectedItem as CompanyAccountEntity
                           ?? (CompanyAccountEntity)LbCompanySearchResults.Items[0];
                SelectCompanyFromSearch(pick);
                e.Handled = true;
            }
        }

        private void LbCompanySearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPopupSelection) return;
            if (LbCompanySearchResults.SelectedItem is CompanyAccountEntity company)
                SelectCompanyFromSearch(company);
        }

        private void SelectCompanyFromSearch(CompanyAccountEntity company)
        {
            CompanySearchPopup.IsOpen = false;
            CbCompany.SelectedItem = company;
            TxtCompanySearch.Clear();
        }

        private void TabTaxModule_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Nếu đang ở tab khác mà click vào tiêu đề "Tờ khai, giấy nộp tiền", kiểm tra ngay trước khi WPF chuyển tab!
            if (TabTaxModule != null && !TabTaxModule.IsSelected)
            {
                if (_currentCompany == null || !CompanyCredentialStore.HasTaxPortalAccount(_currentCompany))
                {
                    e.Handled = true;
                    EnsureCompanyHasTaxAccountOrWarn(showDialog: true);
                }
            }
        }

        private bool EnsureCompanyHasTaxAccountOrWarn(bool showDialog = true)
        {
            if (_currentCompany == null)
            {
                if (showDialog && !_isShowingTaxWarning)
                {
                    _isShowingTaxWarning = true;
                    try
                    {
                        MessageBox.Show("Vui lòng chọn doanh nghiệp trước.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    finally { _isShowingTaxWarning = false; }
                }
                return false;
            }

            if (CompanyCredentialStore.HasTaxPortalAccount(_currentCompany))
                return true;

            // Đẩy ra khỏi tab TAX ngay lập tức TRƯỚC khi hiện thông báo (không cho vào màn hình Tờ khai & tránh DataUpdated gọi lặp)
            if ((MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() == "TAX")
            {
                _suppressMainTabSelection = true;
                try
                {
                    MainTabControl.SelectedIndex = _lastNonTaxTabIndex >= 0 &&
                        _lastNonTaxTabIndex < MainTabControl.Items.Count &&
                        (MainTabControl.Items[_lastNonTaxTabIndex] as TabItem)?.Tag?.ToString() != "TAX"
                        ? _lastNonTaxTabIndex
                        : 0;
                }
                finally
                {
                    _suppressMainTabSelection = false;
                }
            }

            long nowTicks = Environment.TickCount64;
            if (showDialog && !_isShowingTaxWarning && (nowTicks - _lastTaxWarningTicks) > 600)
            {
                _isShowingTaxWarning = true;
                try
                {
                    MessageBox.Show(
                        $"Công ty '{_currentCompany.DisplayLabel}' hiện chưa có tài khoản Cổng Thuế điện tử / Dịch vụ công nên không thể truy cập mục Tờ khai & Giấy nộp tiền.\n\n" +
                        "• Vui lòng chọn công ty đã có tài khoản thuế điện tử, hoặc\n" +
                        "• Bấm nút 'Cài đặt TK' ở góc trên phải để khai báo tài khoản trước khi sử dụng.",
                        "Chưa có tài khoản Thuế điện tử",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                finally
                {
                    _lastTaxWarningTicks = Environment.TickCount64;
                    _isShowingTaxWarning = false;
                }
            }

            return false;
        }

        private async void CbCompany_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressCompanySelectionChanged) return;
            _currentCompany = CbCompany.SelectedItem as CompanyAccountEntity;
            SyncActiveCompanyHeaderBadge();
            ResetCompanyPagers();
            if (_currentCompany != null)
            {
                string tag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "EINVOICE";
                if (tag == "TAX" && !EnsureCompanyHasTaxAccountOrWarn(showDialog: true))
                {
                    await RefreshCurrentTabAsync(silent: true);
                    return;
                }
                await RefreshCurrentTabAsync(silent: false);
            }
        }

        private void ResetCompanyPagers()
        {
            PagerSoldSummary?.ResetToFirstPage();
            PagerSoldDetails?.ResetToFirstPage();
            PagerPurSummary?.ResetToFirstPage();
            PagerPurDetails?.ResetToFirstPage();
            PagerSuppliers?.ResetToFirstPage();
            PagerHistory?.ResetToFirstPage();
            PagerToKhai?.ResetToFirstPage();
            PagerGnt?.ResetToFirstPage();
        }

        private static void BindPagedSlice<T>(DataGrid grid, Controls.PaginationBar pager, IReadOnlyList<T> fullList)
        {
            pager.UpdateState(fullList.Count);
            int offset = pager.Offset;
            grid.Tag = offset;
            grid.ItemsSource = fullList.Skip(offset).Take(pager.PageSize).ToList();
        }

        private string CurrentInvoiceSubTabTag =>
            (InvoiceSubTabControl?.SelectedItem as TabItem)?.Tag?.ToString() ?? "SOLD";

        private async void InvoiceSubTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || PanelSold == null || PanelPurchase == null || PanelSuppliers == null) return;
            if (!ReferenceEquals(e.Source, InvoiceSubTabControl)) return;
            e.Handled = true;
            if (_currentCompany != null)
                await LoadInvoiceSubTabAsync();
        }

        private async Task LoadInvoiceSubTabAsync()
        {
            if (_currentCompany == null) return;
            string sub = CurrentInvoiceSubTabTag;
            PanelSold.Visibility = sub == "SOLD" ? Visibility.Visible : Visibility.Collapsed;
            PanelPurchase.Visibility = sub == "PURCHASE" ? Visibility.Visible : Visibility.Collapsed;
            PanelSuppliers.Visibility = sub == "SUPPLIERS" ? Visibility.Visible : Visibility.Collapsed;
            PanelInvoiceKpi.Visibility = sub == "SUPPLIERS" ? Visibility.Collapsed : Visibility.Visible;

            if (sub == "SOLD") await LoadInvoicesAsync("SOLD");
            else if (sub == "PURCHASE") await LoadInvoicesAsync("PURCHASE");
            else if (sub == "SUPPLIERS") await LoadSuppliersAsync();
        }

        private async void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressMainTabSelection) return;
            if (e.Source == MainTabControl && IsLoaded && _currentCompany != null)
            {
                string tag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "EINVOICE";
                if (tag != "TAX")
                {
                    _lastNonTaxTabIndex = MainTabControl.SelectedIndex;
                }
                else if (!EnsureCompanyHasTaxAccountOrWarn(showDialog: true))
                {
                    await RefreshCurrentTabAsync(silent: true);
                    return;
                }
                await RefreshCurrentTabAsync(silent: true);
            }
        }

        private async Task RefreshCurrentTabAsync(bool silent = false)
        {
            if (_currentCompany == null) return;
            try
            {
                string tag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "EINVOICE";
                if (tag == "EINVOICE") await LoadInvoiceSubTabAsync();
                else if (tag == "HISTORY") await LoadHistoryAsync();
                else if (tag == "OVERVIEW") await LoadOverviewTabAsync();
                else if (tag == "TAX")
                {
                    if (!EnsureCompanyHasTaxAccountOrWarn(showDialog: !silent))
                    {
                        await RefreshCurrentTabAsync(silent: true);
                        return;
                    }
                    await LoadTaxTabAsync();
                }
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
                Limit = 20,
                Offset = 0
            };
        }

        private async Task LoadInvoicesAsync(string type)
        {
            if (_currentCompany == null) return;
            bool sold = type == "SOLD";
            var summaryPager = sold ? PagerSoldSummary : PagerPurSummary;
            var summaryGrid = sold ? GridSoldSummary : GridPurSummary;

            var baseFilter = ReadFilter(type);
            var totals = await _repo.QueryInvoiceTotalsAsync(baseFilter);
            summaryPager.UpdateState(totals.TotalCount);

            baseFilter.Limit = summaryPager.PageSize;
            baseFilter.Offset = summaryPager.Offset;
            var (items, _) = await _repo.QueryInvoicesAsync(baseFilter, includeLines: false);

            summaryGrid.Tag = summaryPager.Offset;
            summaryGrid.ItemsSource = items;

            int totalLines = await LoadInvoiceDetailsPageOnlyAsync(type);

            LblKpiCount.Text = $"{totals.TotalCount:N0}";
            LblKpiPreTax.Text = $"{totals.TotalPreTax:N0} đ";
            LblKpiTax.Text = $"{totals.TotalTax:N0} đ";
            LblKpiTotal.Text = $"{totals.TotalGrand:N0} đ";

            SetTabFooterStatus($"[{_currentCompany?.TaxCode}] {type}: Trang {summaryPager.CurrentPage} ({items.Count}/{totals.TotalCount:N0} hóa đơn, {totalLines:N0} dòng chi tiết).");
        }

        private async Task LoadInvoiceSummaryPageOnlyAsync(string type)
        {
            if (_currentCompany == null) return;
            bool sold = type == "SOLD";
            var summaryPager = sold ? PagerSoldSummary : PagerPurSummary;
            var summaryGrid = sold ? GridSoldSummary : GridPurSummary;

            var f = ReadFilter(type);
            f.Limit = summaryPager.PageSize;
            f.Offset = summaryPager.Offset;
            var (items, total) = await _repo.QueryInvoicesAsync(f, includeLines: false);
            if (summaryPager.UpdateState(total))
            {
                f.Offset = summaryPager.Offset;
                (items, total) = await _repo.QueryInvoicesAsync(f, includeLines: false);
            }

            summaryGrid.Tag = summaryPager.Offset;
            summaryGrid.ItemsSource = items;
            SetTabFooterStatus($"[{_currentCompany?.TaxCode}] {type}: Trang {summaryPager.CurrentPage} ({items.Count}/{total:N0} hóa đơn).");
        }

        private async Task<int> LoadInvoiceDetailsPageOnlyAsync(string type)
        {
            if (_currentCompany == null) return 0;
            bool sold = type == "SOLD";
            var detailPager = sold ? PagerSoldDetails : PagerPurDetails;
            var detailGrid = sold ? GridSoldDetails : GridPurDetails;

            var f = ReadFilter(type);
            f.Limit = detailPager.PageSize;
            f.Offset = detailPager.Offset;
            var (lines, totalLines) = await _repo.QueryFlatLinesPagedAsync(f);
            if (detailPager.UpdateState(totalLines))
            {
                f.Offset = detailPager.Offset;
                (lines, totalLines) = await _repo.QueryFlatLinesPagedAsync(f);
            }

            detailGrid.Tag = detailPager.Offset;
            detailGrid.ItemsSource = lines;
            return totalLines;
        }

        private async void PagerSoldSummary_PageChanged(object? sender, EventArgs e) => await LoadInvoiceSummaryPageOnlyAsync("SOLD");
        private async void PagerPurSummary_PageChanged(object? sender, EventArgs e) => await LoadInvoiceSummaryPageOnlyAsync("PURCHASE");
        private async void PagerSoldDetails_PageChanged(object? sender, EventArgs e) => await LoadInvoiceDetailsPageOnlyAsync("SOLD");
        private async void PagerPurDetails_PageChanged(object? sender, EventArgs e) => await LoadInvoiceDetailsPageOnlyAsync("PURCHASE");

        private void SetTabFooterStatus(string text)
        {
            if (!_isBackgroundSyncRunning && !_scheduler.IsRunningJob)
                LblFooterStatus.Text = text;
        }

        private List<NhaCungCapEntity> _supplierRows = new();
        private string _supStatusFilter = "all";

        private async Task LoadSuppliersAsync()
        {
            if (_currentCompany == null) return;
            await _repo.ExtractSuppliersFromInvoicesAsync(_currentCompany.TaxCode);

            var allList = await _repo.GetSuppliersAsync(_currentCompany.TaxCode, TxtSupSearch.Text);

            int active = allList.Count(s => string.Equals((s.Status ?? "").Trim(), "NNT đang hoạt động", StringComparison.OrdinalIgnoreCase));
            int risky = allList.Count(s => PostgresFdiRepository.IsRiskyStatus(s.Status));
            int uncheckedCount = allList.Count(s => !s.StatusChecked);

            BtnSupStatAll.Content = $"Tổng: {allList.Count}";
            BtnSupStatUnchecked.Content = $"Chưa kiểm tra: {uncheckedCount}";
            BtnSupStatActive.Content = $"Đang hoạt động: {active}";
            BtnSupStatRisky.Content = $"Rủi ro: {risky}";

            _supplierRows = _supStatusFilter switch
            {
                "unchecked" => allList.Where(s => !s.StatusChecked).ToList(),
                "active" => allList.Where(s => string.Equals((s.Status ?? "").Trim(), "NNT đang hoạt động", StringComparison.OrdinalIgnoreCase)).ToList(),
                "risky" => allList.Where(s => PostgresFdiRepository.IsRiskyStatus(s.Status)).ToList(),
                _ => allList
            };

            BindPagedSlice(GridSuppliers, PagerSuppliers, _supplierRows);
        }

        private void PagerSuppliers_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridSuppliers, PagerSuppliers, _supplierRows);

        private List<WpfScheduleGridRow> _scheduleRows = new();
        private List<SyncHistoryEntity> _historyRows = new();

        private async Task LoadHistoryAsync()
        {
            if (_currentCompany == null) return;
            LblCoverageTitle.Text = $"Độ phủ dữ liệu — {_currentCompany.DisplayLabel}";
            var prevSelected = _scheduleRows.Where(r => r.IsSelected).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (scheduleRows, coverageCards) = await _scheduler.BuildDashboardModelsAsync(_currentCompany.TaxCode);
            foreach (var r in scheduleRows)
            {
                if (prevSelected.Contains(r.Id)) r.IsSelected = true;
            }
            _scheduleRows = scheduleRows;
            BindPagedSlice(GridSchedules, PagerSchedules, _scheduleRows);
            ItemsCoverage.ItemsSource = coverageCards;
            UpdateScheduleSelectionSummary();

            _historyRows = await _repo.GetSyncHistoriesAsync(_currentCompany.TaxCode);
            BindPagedSlice(GridHistory, PagerHistory, _historyRows);
        }

        private void PagerSchedules_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridSchedules, PagerSchedules, _scheduleRows);

        private void PagerHistory_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridHistory, PagerHistory, _historyRows);

        private void UpdateScheduleSelectionSummary()
        {
            if (LblSelectedSchedulesCount == null || ChkSelectAllSchedules == null) return;
            int sel = _scheduleRows.Count(x => x.IsSelected);
            LblSelectedSchedulesCount.Text = $"Đã chọn {sel} / {_scheduleRows.Count} lịch";
            ChkSelectAllSchedules.IsChecked = _scheduleRows.Count > 0 && sel == _scheduleRows.Count;
        }

        private void ChkSelectAllSchedules_Click(object sender, RoutedEventArgs e)
        {
            bool check = ChkSelectAllSchedules.IsChecked == true;
            foreach (var r in _scheduleRows) r.IsSelected = check;
            UpdateScheduleSelectionSummary();
        }

        private void ScheduleRowCheckBox_Click(object sender, RoutedEventArgs e) => UpdateScheduleSelectionSummary();

        private void ScheduleSubTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || PanelScheduleBoard == null || PanelHistoryLogs == null) return;
            if (!ReferenceEquals(e.Source, ScheduleSubTabControl)) return;
            string tag = (ScheduleSubTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "SCHEDULES";
            PanelScheduleBoard.Visibility = tag == "SCHEDULES" ? Visibility.Visible : Visibility.Collapsed;
            PanelHistoryLogs.Visibility = tag == "LOGS" ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void BtnRefreshSchedules_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync();

        private async void OpenScheduleConfigCoreAsync(
            bool multiMode,
            ISet<string>? preselectedMsts = null,
            SyncScheduleEntity? baseSchedule = null,
            bool singleRowEdit = false)
        {
            if (_currentCompany == null || _repo is not ISyncScheduleRepository schedRepo) return;

            var allExisting = await schedRepo.GetSchedulesAsync();
            bool syncUnselectedDeletions = !singleRowEdit && preselectedMsts == null;
            ISet<string>? initialMsts = preselectedMsts;
            if (initialMsts == null && !singleRowEdit && allExisting.Count > 0)
            {
                // Khôi phục đúng toàn bộ danh sách công ty đã lưu lịch trước đó
                initialMsts = allExisting
                    .Select(s => s.CompanyTaxCode)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            var existing = baseSchedule
                ?? allExisting.FirstOrDefault(s => s.CompanyTaxCode.Equals(_currentCompany.TaxCode, StringComparison.OrdinalIgnoreCase))
                ?? allExisting.FirstOrDefault();

            var dlg = new ScheduleConfigWindow(
                _currentCompany,
                schedRepo,
                existing,
                _companies,
                multiMode,
                initialMsts,
                syncUnselectedDeletions)
            {
                Owner = this
            };
            dlg.ShowDialog();
            if (dlg.Saved)
            {
                if (dlg.RunImmediately && dlg.SavedSchedules.Count > 0)
                {
                    var batch = dlg.SavedSchedules.Select(s =>
                    {
                        var comp = _companies.FirstOrDefault(c => c.TaxCode.Equals(s.CompanyTaxCode, StringComparison.OrdinalIgnoreCase));
                        return (s, comp?.SavedToken);
                    });
                    _scheduler.TriggerSchedulesBatchNow(batch);
                }
                await LoadHistoryAsync();
            }
        }

        private void BtnOpenScheduleConfig_Click(object sender, RoutedEventArgs e) =>
            OpenScheduleConfigCoreAsync(multiMode: false);

        private void BtnOpenBatchScheduleConfig_Click(object sender, RoutedEventArgs e) =>
            OpenScheduleConfigCoreAsync(multiMode: true);

        private void BtnBatchRunSelected_Click(object sender, RoutedEventArgs e)
        {
            var picked = _scheduleRows.Where(x => x.IsSelected).ToList();
            if (picked.Count == 0)
            {
                MessageBox.Show("Vui lòng tích chọn ít nhất một công ty trong bảng để chạy đồng bộ hàng loạt.",
                    "Chưa chọn công ty", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var batch = picked.Select(r =>
            {
                var comp = _companies.FirstOrDefault(c => c.TaxCode.Equals(r.CompanyTaxCode, StringComparison.OrdinalIgnoreCase));
                return (r.RawSchedule, comp?.SavedToken);
            });
            int queued = _scheduler.TriggerSchedulesBatchNow(batch);
            MessageBox.Show($"Đã đưa {queued} doanh nghiệp vào hàng đợi đồng bộ liên tiếp.\nTiến độ hiển thị ở thanh trạng thái bên dưới.",
                "Chạy đồng bộ hàng loạt", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnBatchEditSelected_Click(object sender, RoutedEventArgs e)
        {
            var picked = _scheduleRows.Where(x => x.IsSelected).ToList();
            if (picked.Count == 0)
            {
                MessageBox.Show("Vui lòng tích chọn ít nhất một dòng lịch cần sửa cấu hình.",
                    "Chưa chọn lịch", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var msts = picked.Select(x => x.CompanyTaxCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            OpenScheduleConfigCoreAsync(multiMode: true, preselectedMsts: msts, baseSchedule: picked[0].RawSchedule);
        }

        private async void BtnBatchEnableSelected_Click(object sender, RoutedEventArgs e) =>
            await SetBatchScheduleEnabledAsync(true);

        private async void BtnBatchPauseSelected_Click(object sender, RoutedEventArgs e) =>
            await SetBatchScheduleEnabledAsync(false);

        private async Task SetBatchScheduleEnabledAsync(bool enabled)
        {
            if (_repo is not ISyncScheduleRepository schedRepo) return;
            var picked = _scheduleRows.Where(x => x.IsSelected).ToList();
            if (picked.Count == 0)
            {
                MessageBox.Show("Vui lòng tích chọn ít nhất một dòng lịch trong bảng.",
                    "Chưa chọn lịch", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            foreach (var r in picked)
            {
                var s = r.RawSchedule;
                s.Enabled = enabled;
                s.NextScheduledAt = enabled ? FdiSyncPlanner.ComputeNextScheduledAtUtc(s, DateTime.UtcNow) : null;
                if (!enabled) s.NextRetryAt = null;
                await schedRepo.UpsertScheduleAsync(s);
            }
            await LoadHistoryAsync();
        }

        private async void BtnBatchDeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_repo is not ISyncScheduleRepository schedRepo) return;
            var picked = _scheduleRows.Where(x => x.IsSelected).ToList();
            if (picked.Count == 0)
            {
                MessageBox.Show("Vui lòng tích chọn ít nhất một dòng lịch cần xóa.",
                    "Chưa chọn lịch", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Bạn có chắc chắn muốn xóa lịch đồng bộ của {picked.Count} doanh nghiệp đã chọn?",
                "Xác nhận xóa hàng loạt",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            foreach (var r in picked)
                await schedRepo.DeleteScheduleAsync(r.Id);
            await LoadHistoryAsync();
        }

        private void OpenGdtSyncWindow(
            bool onboardingMode,
            CompanyAccountEntity? companyOverride = null,
            DateTime? initialFrom = null,
            DateTime? initialTo = null,
            ISet<string>? explicitSelectedTaxCodes = null)
        {
            var targetCompany = companyOverride ?? _currentCompany;
            if (targetCompany == null) return;
            if (_openSyncWindow != null && _openSyncWindow.IsLoaded)
            {
                _openSyncWindow.Activate();
                return;
            }

            var dlg = new SyncWindow(
                targetCompany,
                _repo,
                _scheduler,
                startInOnboardingMode: onboardingMode,
                allCompanies: _companies,
                appConfig: _config,
                initialFrom: initialFrom,
                initialTo: initialTo,
                explicitSelectedTaxCodes: explicitSelectedTaxCodes)
            {
                Owner = this
            };
            _openSyncWindow = dlg;
            dlg.BackgroundSyncDispatched += async (from, to) =>
            {
                if (from.HasValue && to.HasValue &&
                    _currentCompany != null &&
                    _currentCompany.TaxCode.Equals(targetCompany.TaxCode, StringComparison.OrdinalIgnoreCase))
                {
                    Sold_DpFrom.SelectedDate = from.Value;
                    Sold_DpTo.SelectedDate = to.Value;
                    Pur_DpFrom.SelectedDate = from.Value;
                    Pur_DpTo.SelectedDate = to.Value;
                }
                await RefreshCurrentTabAsync(silent: true);
            };
            dlg.Closed += async (_, _) =>
            {
                if (ReferenceEquals(_openSyncWindow, dlg))
                    _openSyncWindow = null;

                if (dlg.SyncCompleted)
                {
                    if (_currentCompany != null &&
                        _currentCompany.TaxCode.Equals(targetCompany.TaxCode, StringComparison.OrdinalIgnoreCase))
                    {
                        if (dlg.SyncedFrom.HasValue)
                        {
                            Sold_DpFrom.SelectedDate = dlg.SyncedFrom.Value;
                            Pur_DpFrom.SelectedDate = dlg.SyncedFrom.Value;
                        }
                        if (dlg.SyncedTo.HasValue)
                        {
                            Sold_DpTo.SelectedDate = dlg.SyncedTo.Value;
                            Pur_DpTo.SelectedDate = dlg.SyncedTo.Value;
                        }
                    }
                    await RefreshCurrentTabAsync(silent: true);
                }
            };
            dlg.Show();
        }

        private void BtnOnboardingSync_Click(object sender, RoutedEventArgs e) =>
            OpenGdtSyncWindow(onboardingMode: true);

        private void BtnScheduleRunNow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfScheduleGridRow row) return;
            var comp = _companies.FirstOrDefault(c => c.TaxCode.Equals(row.CompanyTaxCode, StringComparison.OrdinalIgnoreCase));
            _scheduler.TriggerScheduleNow(row.RawSchedule, comp?.SavedToken);
        }

        private async void BtnScheduleToggle_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfScheduleGridRow row ||
                _repo is not ISyncScheduleRepository schedRepo) return;

            var s = row.RawSchedule;
            s.Enabled = !s.Enabled;
            s.NextScheduledAt = s.Enabled ? FdiSyncPlanner.ComputeNextScheduledAtUtc(s, DateTime.UtcNow) : null;
            if (!s.Enabled) s.NextRetryAt = null;
            await schedRepo.UpsertScheduleAsync(s);
            await LoadHistoryAsync();
        }

        private void BtnScheduleEdit_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfScheduleGridRow row ||
                _repo is not ISyncScheduleRepository schedRepo) return;

            var comp = _companies.FirstOrDefault(c => c.TaxCode.Equals(row.CompanyTaxCode, StringComparison.OrdinalIgnoreCase))
                ?? new CompanyAccountEntity { TaxCode = row.CompanyTaxCode, CompanyName = row.RawSchedule.ScheduleName };

            var singleSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.CompanyTaxCode };
            var dlg = new ScheduleConfigWindow(comp, schedRepo, row.RawSchedule, _companies, startInMultiMode: false, preselectedTaxCodes: singleSet, syncUnselectedDeletions: false) { Owner = this };
            dlg.ShowDialog();
            if (dlg.Saved)
            {
                if (dlg.RunImmediately && dlg.SavedSchedules.Count > 0)
                {
                    var batch = dlg.SavedSchedules.Select(s =>
                    {
                        var c = _companies.FirstOrDefault(x => x.TaxCode.Equals(s.CompanyTaxCode, StringComparison.OrdinalIgnoreCase));
                        return (s, c?.SavedToken);
                    });
                    _scheduler.TriggerSchedulesBatchNow(batch);
                }
                _ = LoadHistoryAsync();
            }
        }

        private async void BtnScheduleDelete_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfScheduleGridRow row ||
                _repo is not ISyncScheduleRepository schedRepo) return;

            var confirm = MessageBox.Show(
                $"Bạn có chắc chắn muốn xóa lịch đồng bộ tự động của '{row.CompanyDisplay}'?",
                "Xác nhận xóa lịch",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            await schedRepo.DeleteScheduleAsync(row.Id);
            await LoadHistoryAsync();
        }

        private void BtnStopBackgroundSync_Click(object sender, RoutedEventArgs e) =>
            _scheduler.StopCurrentRun();

        private async void BtnSearchSold_Click(object sender, RoutedEventArgs e)
        {
            PagerSoldSummary.ResetToFirstPage();
            PagerSoldDetails.ResetToFirstPage();
            await LoadInvoicesAsync("SOLD");
        }

        private async void BtnSearchPur_Click(object sender, RoutedEventArgs e)
        {
            PagerPurSummary.ResetToFirstPage();
            PagerPurDetails.ResetToFirstPage();
            await LoadInvoicesAsync("PURCHASE");
        }

        private async void BtnResetSold_Click(object sender, RoutedEventArgs e)
        {
            Sold_TxtPartnerMst.Text = Sold_TxtCccd.Text = Sold_TxtMauSo.Text = Sold_TxtShdon.Text = Sold_TxtKhhdon.Text = "";
            Sold_CbTthai.SelectedIndex = 0;
            Sold_CbTtxly.SelectedIndex = 0;
            Sold_ChkUyNhiem.IsChecked = false;
            PagerSoldSummary.ResetToFirstPage();
            PagerSoldDetails.ResetToFirstPage();
            await LoadInvoicesAsync("SOLD");
        }

        private async void BtnResetPur_Click(object sender, RoutedEventArgs e)
        {
            Pur_TxtPartnerMst.Text = Pur_TxtCccd.Text = Pur_TxtMauSo.Text = Pur_TxtShdon.Text = Pur_TxtKhhdon.Text = "";
            Pur_CbTthai.SelectedIndex = 0;
            Pur_CbTtxly.SelectedIndex = 0;
            Pur_ChkUyNhiem.IsChecked = false;
            PagerPurSummary.ResetToFirstPage();
            PagerPurDetails.ResetToFirstPage();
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

        private void BtnSyncGdt_Click(object sender, RoutedEventArgs e) =>
            OpenGdtSyncWindow(onboardingMode: false);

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

        private async void BtnSearchSuppliers_Click(object sender, RoutedEventArgs e)
        {
            PagerSuppliers.ResetToFirstPage();
            await LoadSuppliersAsync();
        }

        private async void BtnClearSupFilter_Click(object sender, RoutedEventArgs e)
        {
            TxtSupSearch.Text = "";
            _supStatusFilter = "all";
            if (CbSupStatusFilter != null) CbSupStatusFilter.SelectedIndex = 0;
            PagerSuppliers.ResetToFirstPage();
            await LoadSuppliersAsync();
        }

        private async void CbSupStatusFilter_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            if (CbSupStatusFilter?.SelectedItem is System.Windows.Controls.ComboBoxItem item && item.Tag is string tag)
            {
                _supStatusFilter = tag;
                PagerSuppliers.ResetToFirstPage();
                await LoadSuppliersAsync();
            }
        }

        private void SetSupplierFilterFromStat(string tag, int comboIndex)
        {
            _supStatusFilter = tag;
            if (CbSupStatusFilter != null) CbSupStatusFilter.SelectedIndex = comboIndex;
            PagerSuppliers.ResetToFirstPage();
        }

        private async void BtnSupStatAll_Click(object sender, RoutedEventArgs e)
        {
            SetSupplierFilterFromStat("all", 0);
            await LoadSuppliersAsync();
        }

        private async void BtnSupStatUnchecked_Click(object sender, RoutedEventArgs e)
        {
            SetSupplierFilterFromStat("unchecked", 1);
            await LoadSuppliersAsync();
        }

        private async void BtnSupStatActive_Click(object sender, RoutedEventArgs e)
        {
            SetSupplierFilterFromStat("active", 2);
            await LoadSuppliersAsync();
        }

        private async void BtnSupStatRisky_Click(object sender, RoutedEventArgs e)
        {
            SetSupplierFilterFromStat("risky", 3);
            await LoadSuppliersAsync();
        }

        private async void BtnSyncSuppliersByDate_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var dlg = new SyncSuppliersByDateWindow(_repo, _currentCompany.TaxCode) { Owner = this };
            dlg.ShowDialog();
            if (dlg.Changed)
            {
                await LoadSuppliersAsync();
                await LoadInvoicesAsync("PURCHASE");
            }
        }

        private async void BtnVerifySuppliers_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var dlg = new SyncSuppliersInfoWindow(_repo, _currentCompany.TaxCode) { Owner = this };
            if (dlg.ShowDialog() == true || dlg.SyncCompleted)
            {
                await LoadSuppliersAsync();
            }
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

        private async void BtnEditCompany_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CompanyWindow(_repo, _currentCompany) { Owner = this };
            dlg.ShowDialog();
            if (dlg.SavedCompany != null)
            {
                string selectedMst = dlg.SavedCompany.TaxCode;
                await LoadCompaniesAsync();
                CbCompany.SelectedValue = selectedMst;
                _currentCompany = _companies.FirstOrDefault(c => c.TaxCode.Equals(selectedMst, StringComparison.OrdinalIgnoreCase)) ?? _currentCompany;
                await RefreshCurrentTabAsync();
            }
        }

        private async void BtnPgSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new PostgresSettingsWindow(_config) { Owner = this };
            dlg.ShowDialog();
            if (dlg.Saved) await InitializeStorageAsync();
        }

        // ==================== TỜ KHAI & GIẤY NỘP TIỀN ====================

        private ITaxDocumentRepository TaxRepo => (ITaxDocumentRepository)_repo;

        private string ResolveTaxUserName()
        {
            if (_currentCompany == null) return "";
            if (!string.IsNullOrWhiteSpace(_currentCompany.TdtUsername))
                return _currentCompany.TdtUsername.Trim();
            string savedPortalUser = CompanyCredentialStore.GetPortalUsername(_currentCompany.TaxCode, "TDT");
            if (!string.IsNullOrWhiteSpace(savedPortalUser))
                return savedPortalUser.Trim();
            return _currentCompany.TaxCode.Trim();
        }

        private string CurrentTaxSubTabTag =>
            (TaxSubTabControl?.SelectedItem as TabItem)?.Tag?.ToString() ?? "DICH_VU_CONG";

        private async Task UpdateTaxSubTabCountsAsync(string userName)
        {
            if (TabTaxDvc == null || TabTaxTdt == null || TabTaxGnt == null) return;
            try
            {
                DateTime tkFrom = Tax_DpFrom.SelectedDate?.Date ?? new DateTime(2000, 1, 1);
                DateTime tkTo = Tax_DpTo.SelectedDate?.Date ?? DateTime.Today;
                if (tkFrom > tkTo) (tkFrom, tkTo) = (tkTo, tkFrom);

                DateTime gntFrom = Gnt_DpFrom.SelectedDate?.Date ?? new DateTime(2000, 1, 1);
                DateTime gntTo = Gnt_DpTo.SelectedDate?.Date ?? DateTime.Today;
                if (gntFrom > gntTo) (gntFrom, gntTo) = (gntTo, gntFrom);

                var dvcTask = TaxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = userName,
                    Source = ToKhaiSourceConstants.DichVuCong,
                    NgayNopFrom = tkFrom,
                    NgayNopTo = tkTo
                });
                var tdtTask = TaxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = userName,
                    Source = ToKhaiSourceConstants.ThueDienTu,
                    NgayNopFrom = tkFrom,
                    NgayNopTo = tkTo
                });
                var gntTask = TaxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
                {
                    UserName = userName,
                    NgayLapGNTFrom = gntFrom,
                    NgayLapGNTTo = gntTo
                });

                await Task.WhenAll(dvcTask, tdtTask, gntTask);
                TabTaxDvc.Header = $"Tờ khai (Dịch vụ công) ({dvcTask.Result.Count:N0})";
                TabTaxTdt.Header = $"Tờ khai (Thuế điện tử) ({tdtTask.Result.Count:N0})";
                TabTaxGnt.Header = $"Giấy nộp tiền ({gntTask.Result.Count:N0})";
            }
            catch
            {
                TabTaxDvc.Header = "Tờ khai (Dịch vụ công)";
                TabTaxTdt.Header = "Tờ khai (Thuế điện tử)";
                TabTaxGnt.Header = "Giấy nộp tiền";
            }
        }

        private List<ToKhaiMainEntity> _toKhaiRows = new();
        private List<GiayNopTienEntity> _gntRows = new();

        private async Task LoadTaxTabAsync()
        {
            if (_currentCompany == null || _repo == null) return;
            string userName = ResolveTaxUserName();
            string subTag = CurrentTaxSubTabTag;
            await UpdateTaxSubTabCountsAsync(userName);

            if (subTag == "GIAY_NOP_TIEN")
            {
                PanelToKhai.Visibility = Visibility.Collapsed;
                PanelGnt.Visibility = Visibility.Visible;

                DateTime from = Gnt_DpFrom.SelectedDate?.Date ?? new DateTime(2000, 1, 1);
                DateTime to = Gnt_DpTo.SelectedDate?.Date ?? DateTime.Today;
                if (from > to) (from, to) = (to, from);

                var rows = await TaxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
                {
                    UserName = userName,
                    MaGiaoDich = string.IsNullOrWhiteSpace(Gnt_TxtMaGd.Text) ? null : Gnt_TxtMaGd.Text.Trim(),
                    SoChungTu = string.IsNullOrWhiteSpace(Gnt_TxtSoChungTu.Text) ? null : Gnt_TxtSoChungTu.Text.Trim(),
                    NgayLapGNTFrom = from,
                    NgayLapGNTTo = to
                });
                _gntRows = rows;
                BindPagedSlice(GridGnt, PagerGnt, _gntRows);

                int okCount = rows.Count(r => (r.TrangThai ?? "").Contains("thành công", StringComparison.OrdinalIgnoreCase));
                decimal totalPaid = rows
                    .Where(r => (r.TrangThai ?? "").Contains("thành công", StringComparison.OrdinalIgnoreCase))
                    .Sum(r => TaxXmlParserService.ParseDecimal(r.SoTien));

                LblTaxKpiTitle1.Text = "Tổng giấy nộp tiền";
                LblTaxKpiValue1.Text = $"{rows.Count:N0} chứng từ";
                LblTaxKpiTitle2.Text = "Nộp thuế thành công";
                LblTaxKpiValue2.Text = $"{okCount:N0} / {rows.Count:N0}";
                LblTaxKpiTitle3.Text = "Tổng số tiền đã nộp";
                LblTaxKpiValue3.Text = $"{totalPaid:N0} đ";
                LblTaxKpiTitle4.Text = "Nguồn & Tài khoản thuế";
                LblTaxKpiValue4.Text = $"Thuế điện tử · {userName}";

                SetTabFooterStatus($"MST {_currentCompany.TaxCode} ({userName}) | Giấy nộp tiền: {rows.Count:N0} bản ghi ({totalPaid:N0} đ)");
                return;
            }

            PanelToKhai.Visibility = Visibility.Visible;
            PanelGnt.Visibility = Visibility.Collapsed;

            string source = subTag == "THUE_DIEN_TU"
                ? ToKhaiSourceConstants.ThueDienTu
                : ToKhaiSourceConstants.DichVuCong;

            DateTime tkFrom = Tax_DpFrom.SelectedDate?.Date ?? new DateTime(2000, 1, 1);
            DateTime tkTo = Tax_DpTo.SelectedDate?.Date ?? DateTime.Today;
            if (tkFrom > tkTo) (tkFrom, tkTo) = (tkTo, tkFrom);

            var tkRows = await TaxRepo.QueryToKhaiAsync(new ToKhaiFilter
            {
                UserName = userName,
                Source = source,
                MaGiaoDich = string.IsNullOrWhiteSpace(Tax_TxtMaGd.Text) ? null : Tax_TxtMaGd.Text.Trim(),
                ToKhai = string.IsNullOrWhiteSpace(Tax_TxtToKhai.Text) ? null : Tax_TxtToKhai.Text.Trim(),
                KyTinhThue = string.IsNullOrWhiteSpace(Tax_TxtKyTinhThue.Text) ? null : Tax_TxtKyTinhThue.Text.Trim(),
                LoaiToKhai = string.IsNullOrWhiteSpace(Tax_TxtLoaiToKhai.Text) ? null : Tax_TxtLoaiToKhai.Text.Trim(),
                NoiNop = string.IsNullOrWhiteSpace(Tax_TxtNoiNop.Text) ? null : Tax_TxtNoiNop.Text.Trim(),
                NgayNopFrom = tkFrom,
                NgayNopTo = tkTo
            });
            _toKhaiRows = tkRows;
            BindPagedSlice(GridToKhai, PagerToKhai, _toKhaiRows);

            int acceptedCount = tkRows.Count(r =>
                (r.TrangThai ?? "").Contains("chấp nhận", StringComparison.OrdinalIgnoreCase) &&
                !(r.TrangThai ?? "").Contains("không chấp nhận", StringComparison.OrdinalIgnoreCase));
            int tbTotal = tkRows.Sum(r => r.ThongBao?.Count ?? 0);
            int attTotal = tkRows.Sum(r => r.ToKhaiAttachments?.Count ?? 0);
            string sourceLabel = source == ToKhaiSourceConstants.ThueDienTu
                ? "Tờ khai (Thuế điện tử)"
                : "Tờ khai (Dịch vụ công)";
            string sourceShort = source == ToKhaiSourceConstants.ThueDienTu ? "Thuế điện tử" : "Dịch vụ công";

            LblTaxKpiTitle1.Text = "Tổng tờ khai hiển thị";
            LblTaxKpiValue1.Text = $"{tkRows.Count:N0} hồ sơ";
            LblTaxKpiTitle2.Text = "CQT đã chấp nhận";
            LblTaxKpiValue2.Text = $"{acceptedCount:N0} / {tkRows.Count:N0}";
            LblTaxKpiTitle3.Text = "Thông báo & Tệp đính kèm";
            LblTaxKpiValue3.Text = $"{tbTotal:N0} TB · {attTotal:N0} tệp";
            LblTaxKpiTitle4.Text = "Nguồn & Tài khoản thuế";
            LblTaxKpiValue4.Text = $"{sourceShort} · {userName}";

            SetTabFooterStatus($"MST {_currentCompany.TaxCode} ({userName}) | {sourceLabel}: {tkRows.Count:N0} bản ghi (Chấp nhận: {acceptedCount:N0})");
        }

        private void PagerToKhai_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridToKhai, PagerToKhai, _toKhaiRows);

        private void PagerGnt_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridGnt, PagerGnt, _gntRows);

        private async void TaxSubTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || PanelToKhai == null || PanelGnt == null) return;
            if (!ReferenceEquals(e.Source, TaxSubTabControl)) return;
            e.Handled = true;
            PagerToKhai?.ResetToFirstPage();
            PagerGnt?.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void BtnSearchTax_Click(object sender, RoutedEventArgs e)
        {
            PagerToKhai.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void BtnResetTax_Click(object sender, RoutedEventArgs e)
        {
            Tax_TxtMaGd.Text = "";
            Tax_TxtToKhai.Text = "";
            Tax_TxtKyTinhThue.Text = "";
            Tax_TxtLoaiToKhai.Text = "";
            Tax_TxtNoiNop.Text = "";
            Tax_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Tax_DpTo.SelectedDate = DateTime.Today;
            PagerToKhai.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void BtnTaxPreset_Click(object sender, RoutedEventArgs e)
        {
            ApplyDatePreset((sender as FrameworkElement)?.Tag?.ToString(), Tax_DpFrom, Tax_DpTo);
            PagerToKhai.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void TaxFilter_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                PagerToKhai.ResetToFirstPage();
                await LoadTaxTabAsync();
            }
        }

        private async void BtnSearchGnt_Click(object sender, RoutedEventArgs e)
        {
            PagerGnt.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void BtnResetGnt_Click(object sender, RoutedEventArgs e)
        {
            Gnt_TxtMaGd.Text = "";
            Gnt_TxtSoChungTu.Text = "";
            Gnt_DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            Gnt_DpTo.SelectedDate = DateTime.Today;
            PagerGnt.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private async void BtnGntPreset_Click(object sender, RoutedEventArgs e)
        {
            ApplyDatePreset((sender as FrameworkElement)?.Tag?.ToString(), Gnt_DpFrom, Gnt_DpTo);
            PagerGnt.ResetToFirstPage();
            await LoadTaxTabAsync();
        }

        private static void ApplyDatePreset(string? preset, DatePicker dpFrom, DatePicker dpTo)
        {
            var today = DateTime.Today;
            switch ((preset ?? "").ToUpperInvariant())
            {
                case "MONTH":
                    dpFrom.SelectedDate = new DateTime(today.Year, today.Month, 1);
                    dpTo.SelectedDate = today;
                    break;
                case "QUARTER":
                    int qStart = ((today.Month - 1) / 3) * 3 + 1;
                    dpFrom.SelectedDate = new DateTime(today.Year, qStart, 1);
                    dpTo.SelectedDate = today;
                    break;
                case "LAST_YEAR":
                    int lastY = today.Year - 1;
                    dpFrom.SelectedDate = new DateTime(lastY, 1, 1);
                    dpTo.SelectedDate = new DateTime(lastY, 12, 31);
                    break;
                case "ALL":
                    dpFrom.SelectedDate = new DateTime(2022, 1, 1);
                    dpTo.SelectedDate = today;
                    break;
                default:
                    dpFrom.SelectedDate = new DateTime(today.Year, 1, 1);
                    dpTo.SelectedDate = today;
                    break;
            }
        }

        private async void GntFilter_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                PagerGnt.ResetToFirstPage();
                await LoadTaxTabAsync();
            }
        }

        private void TaxGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            int baseOffset = (sender as FrameworkElement)?.Tag is int off ? off : 0;
            e.Row.Header = (baseOffset + e.Row.GetIndex() + 1).ToString();
        }

        private void TaxGrid_Sorting(object sender, DataGridSortingEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                int baseOffset = grid.Tag is int off ? off : 0;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    for (int i = 0; i < grid.Items.Count; i++)
                    {
                        if (grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row)
                            row.Header = (baseOffset + i + 1).ToString();
                    }
                }));
            }
        }

        private void BtnViewAttachments_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ToKhaiMainEntity tk) return;
            var modal = Dialogs.TaxDetailsModalWindow.ForAttachments(ResolveTaxUserName(), tk);
            modal.Owner = this;
            modal.ShowDialog();
        }

        private void BtnViewNotifications_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ToKhaiMainEntity tk) return;
            var modal = Dialogs.TaxDetailsModalWindow.ForNotifications(ResolveTaxUserName(), tk);
            modal.Owner = this;
            modal.ShowDialog();
        }

        private void BtnDownloadToKhaiFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ToKhaiMainEntity tk) return;
            string user = ResolveTaxUserName();
            string slug = FdiTaxExportService.ResolveDeclarationSlug(tk.ToKhai);
            string ext = System.IO.Path.GetExtension(tk.FileUrl);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".xml";
            string fileName = FdiTaxExportService.BuildToKhaiExportFileName(user, slug, tk, ext);
            bool isB01ATm = (tk.ToKhai ?? "").Contains("B01A-TM", StringComparison.OrdinalIgnoreCase)
                || (tk.ToKhai ?? "").Contains("TT133", StringComparison.OrdinalIgnoreCase)
                || System.IO.Path.GetFileName(tk.FileUrl).Contains("B01A-TM", StringComparison.OrdinalIgnoreCase);
            DownloadLocalTaxFile(tk.FileUrl, fileName, "tờ khai", isB01ATm);
        }

        private void BtnDownloadGntFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not GiayNopTienEntity gnt) return;
            string ext = System.IO.Path.GetExtension(gnt.FileUrl);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".xml";
            string fileName = FdiTaxExportService.BuildGntExportFileName(ResolveTaxUserName(), gnt, ext);
            DownloadLocalTaxFile(gnt.FileUrl, fileName, "giấy nộp tiền", isB01ATm: false);
        }

        private static void DownloadLocalTaxFile(string sourcePath, string defaultFileName, string label, bool isB01ATm)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !System.IO.File.Exists(sourcePath))
            {
                MessageBox.Show($"Chưa có file lưu cục bộ cho {label} này.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string ext = System.IO.Path.GetExtension(sourcePath);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = $"Lưu file {label}",
                FileName = defaultFileName,
                DefaultExt = ext,
                Filter = "Tệp thuế điện tử (*.xml;*.pdf;*.xls;*.xlsx)|*.xml;*.pdf;*.xls;*.xlsx|Tất cả (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            System.IO.File.Copy(sourcePath, dlg.FileName, overwrite: true);

            string extraNote = "";
            if (isB01ATm)
            {
                string? companionExt = ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? ".xls"
                    : ext.Equals(".xls", StringComparison.OrdinalIgnoreCase) ? ".pdf"
                    : null;
                if (companionExt != null)
                {
                    string companionSrc = System.IO.Path.ChangeExtension(sourcePath, companionExt);
                    if (System.IO.File.Exists(companionSrc))
                    {
                        string companionDest = System.IO.Path.ChangeExtension(dlg.FileName, companionExt);
                        System.IO.File.Copy(companionSrc, companionDest, overwrite: true);
                        extraNote = $"\nĐã tải kèm tệp phụ trợ {companionExt}: {companionDest}";
                    }
                }
            }

            var openRes = MessageBox.Show(
                $"Đã lưu file {label}:\n{dlg.FileName}{extraNote}\n\nBạn có muốn mở file ngay bây giờ?",
                "Thành công",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openRes == MessageBoxResult.Yes)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
            }
        }

        private void BtnExportTaxDvc_Click(object sender, RoutedEventArgs e)
            => OpenTaxExportDialog(ToKhaiSourceConstants.DichVuCong);

        private void BtnExportTaxTdt_Click(object sender, RoutedEventArgs e)
            => OpenTaxExportDialog(ToKhaiSourceConstants.ThueDienTu);

        private void OpenTaxExportDialog(string source)
        {
            if (!EnsureCompanyHasTaxAccountOrWarn())
                return;
            var dlg = new Dialogs.TaxExportWindow(ResolveTaxUserName(), source, TaxRepo) { Owner = this };
            dlg.ShowDialog();
        }

        private void BtnSyncTax_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureCompanyHasTaxAccountOrWarn())
                return;

            if (_openTaxSyncWindow != null && _openTaxSyncWindow.IsLoaded)
            {
                _openTaxSyncWindow.Activate();
                return;
            }

            var company = _currentCompany!;
            var dlg = new Dialogs.TaxSyncWindow(company, _repo, TaxRepo, _taxSessions, Dialogs.TaxSyncWindow.AllDocType, _scheduler)
            {
                Owner = this
            };
            _openTaxSyncWindow = dlg;

            async Task ApplyTaxSyncFiltersAndRefreshAsync(DateTime? from, DateTime? to, string docType)
            {
                try
                {
                    var fresh = (await _repo.GetCompaniesAsync())
                        .FirstOrDefault(c => c.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase));
                    if (fresh != null)
                    {
                        company.TdtUsername = fresh.TdtUsername;
                        company.CompanyType = fresh.CompanyType;
                    }
                }
                catch { /* non-fatal */ }

                if (_currentCompany == null || !_currentCompany.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase))
                    return;

                if (docType == Dialogs.TaxSyncWindow.AllDocType)
                {
                    if (from.HasValue)
                    {
                        Tax_DpFrom.SelectedDate = from.Value;
                        Gnt_DpFrom.SelectedDate = from.Value;
                    }
                    if (to.HasValue)
                    {
                        Tax_DpTo.SelectedDate = to.Value;
                        Gnt_DpTo.SelectedDate = to.Value;
                    }
                }
                else if (docType == TaxSyncDocumentTypeConstants.GiayNopTien)
                {
                    if (from.HasValue) Gnt_DpFrom.SelectedDate = from.Value;
                    if (to.HasValue) Gnt_DpTo.SelectedDate = to.Value;
                    if ((MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() == "TAX")
                        TaxSubTabControl.SelectedIndex = 2;
                }
                else
                {
                    if (from.HasValue) Tax_DpFrom.SelectedDate = from.Value;
                    if (to.HasValue) Tax_DpTo.SelectedDate = to.Value;
                    if ((MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() == "TAX")
                        TaxSubTabControl.SelectedIndex = docType == TaxSyncDocumentTypeConstants.ToKhaiThueDienTu ? 1 : 0;
                }

                if ((MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() == "TAX")
                    await LoadTaxTabAsync();
            }

            dlg.BackgroundSyncDispatched += async (from, to, docType) =>
            {
                await ApplyTaxSyncFiltersAndRefreshAsync(from, to, docType);
            };
            dlg.Closed += async (_, _) =>
            {
                if (ReferenceEquals(_openTaxSyncWindow, dlg))
                    _openTaxSyncWindow = null;

                if (dlg.SyncCompleted && !dlg.BackgroundDispatched)
                {
                    await _scheduler.NotifyAuthRefreshedAsync(company.TaxCode, company.SavedToken);
                    await ApplyTaxSyncFiltersAndRefreshAsync(dlg.SyncedFrom, dlg.SyncedTo, dlg.SyncedDocumentType);
                }
            };
            dlg.Show();
        }

        private async void BtnRunParityBot_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            try
            {
                var fdiRepo = new PostgresFdiRepository(_config.FdiReferencePostgres);
                await fdiRepo.TestConnectionAsync();

                string currentTag = (MainTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "SOLD";
                if (currentTag == "TAX")
                {
                    string userName = ResolveTaxUserName();
                    var expectedTk = await fdiRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = userName });
                    var actualTk = await TaxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = userName });
                    var expectedGnt = await fdiRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = userName });
                    var actualGnt = await TaxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = userName });

                    var taxReport = FdiParityBot.CompareTaxDocuments(userName, expectedTk, actualTk, expectedGnt, actualGnt);
                    string taxSummary =
                        $"Tài khoản thuế: {taxReport.CompanyTaxCode}\n" +
                        $"Tờ khai: C# {taxReport.ActualToKhaiCount} / FDI {taxReport.ExpectedToKhaiCount} (Khớp: {taxReport.MatchedToKhaiCount})\n" +
                        $"Giấy nộp tiền: C# {taxReport.ActualGntCount} / FDI {taxReport.ExpectedGntCount} (Khớp: {taxReport.MatchedGntCount})\n" +
                        $"Sai lệch: {taxReport.Differences.Count}";
                    if (taxReport.Differences.Count > 0)
                    {
                        var sample = string.Join("\n", taxReport.Differences.Take(12).Select(d =>
                            $"- [{d.RecordType}] {d.RecordKey} | {d.Field}: FDI='{d.ExpectedFdi}' != C#='{d.ActualCSharp}'"));
                        taxSummary += "\n\nChi tiết sai lệch đầu tiên:\n" + sample;
                        if (taxReport.Differences.Count > 12)
                            taxSummary += $"\n... và {taxReport.Differences.Count - 12} mục khác.";
                    }
                    else if (taxReport.IsFullParity)
                    {
                        taxSummary += "\n\nKẾT QUẢ: KHỚP 100% VỚI FDI POSTGRES!";
                    }

                    LblFooterStatus.Text = $"Đối chiếu FDI Tờ khai/GNT ({userName}): TK {taxReport.MatchedToKhaiCount}/{taxReport.ExpectedToKhaiCount}, GNT {taxReport.MatchedGntCount}/{taxReport.ExpectedGntCount}, Lệch: {taxReport.Differences.Count}";
                    MessageBox.Show(
                        taxSummary,
                        $"Đối chiếu FDI (Tờ khai & Giấy nộp tiền) - {userName}",
                        MessageBoxButton.OK,
                        taxReport.IsFullParity ? MessageBoxImage.Information : MessageBoxImage.Warning);
                    return;
                }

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
