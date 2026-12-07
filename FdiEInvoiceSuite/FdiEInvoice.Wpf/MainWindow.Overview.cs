using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Wpf.Dialogs;

namespace FdiEInvoice.Wpf
{
    public partial class MainWindow
    {
        private List<WpfCompanyOverviewRow> _allOverviewRows = new();
        private List<WpfCompanyOverviewRow> _filteredOverviewRows = new();
        private string _overviewHealthFilter = "ALL"; // ALL | MISSING_DATA | MISSING_ACCOUNT | OK
        private bool _suppressOverviewYearChange;

        private void InitializeOverviewYears()
        {
            if (CbOverviewYear == null) return;
            _suppressOverviewYearChange = true;
            try
            {
                CbOverviewYear.Items.Clear();
                int curYear = DateTime.Today.Year;
                for (int y = curYear; y >= curYear - 4; y--)
                {
                    CbOverviewYear.Items.Add(new ComboBoxItem
                    {
                        Tag = y,
                        Content = $"Năm {y}"
                    });
                }
                CbOverviewYear.SelectedIndex = 0;
            }
            finally
            {
                _suppressOverviewYearChange = false;
            }
        }

        private int SelectedOverviewYear =>
            (CbOverviewYear?.SelectedItem as ComboBoxItem)?.Tag is int y ? y : DateTime.Today.Year;

        private async Task LoadOverviewTabAsync()
        {
            if (_repo is not IDataOverviewRepository ovRepo) return;

            int year = SelectedOverviewYear;
            DateTime today = DateTime.Today;
            _companies = await _repo.GetCompaniesAsync();
            var rawList = await ovRepo.GetCompaniesDataOverviewAsync(year);
            var rawMap = rawList.ToDictionary(x => x.CompanyTaxCode, StringComparer.OrdinalIgnoreCase);

            var rows = new List<WpfCompanyOverviewRow>(_companies.Count);
            foreach (var comp in _companies)
            {
                if (!rawMap.TryGetValue(comp.TaxCode, out var dto))
                {
                    dto = new CompanyDataOverviewDto
                    {
                        CompanyTaxCode = comp.TaxCode,
                        CompanyName = comp.CompanyName,
                        Year = year,
                        Months = Enumerable.Range(1, 12).Select(m => new CompanyMonthlyVolumeStat { Month = m }).ToList()
                    };
                }
                rows.Add(WpfDataOverviewBuilder.BuildCompanyRow(comp, dto, today));
            }

            _allOverviewRows = rows;

            // Tổng hợp 4 thẻ KPI toàn hệ thống
            int totalComps = rows.Count;
            int fullAcc = rows.Count(r => r.HasGdtAccount && r.HasGdtToken && r.HasTaxAccount);
            int needAccOrToken = totalComps - fullAcc;

            int sumSold = rows.Sum(r => r.Raw.TotalSoldCount);
            double sumSoldAmt = rows.Sum(r => r.Raw.SoldTotalAmount);
            int sumPur = rows.Sum(r => r.Raw.TotalPurchaseCount);
            double sumPurAmt = rows.Sum(r => r.Raw.PurchaseTotalAmount);
            int sumTax = rows.Sum(r => r.Raw.TotalTaxDocCount);
            int sumMissingXml = rows.Sum(r => Math.Max(r.Raw.MissingXmlCount, r.Raw.MissingLinesCount));
            int needDataComps = rows.Count(r => r.HealthCategory == "MISSING_DATA");
            int needAccComps = rows.Count(r => r.HealthCategory == "MISSING_ACCOUNT");
            int okComps = rows.Count(r => r.HealthCategory == "OK");

            LblOvTotalCompanies.Text = $"{totalComps:N0} doanh nghiệp";
            LblOvAccountStats.Text = $"Đủ TK & Token: {fullAcc} · Cần bổ sung TK/Token: {needAccOrToken}";

            LblOvTotalSold.Text = $"{sumSold:N0} hóa đơn";
            LblOvTotalSoldAmount.Text = $"Tổng thanh toán: {WpfDataOverviewBuilder.FormatCompactVnd(sumSoldAmt)}";

            LblOvTotalPurchase.Text = $"{sumPur:N0} hóa đơn";
            LblOvTotalPurchaseAmount.Text = $"Tổng thanh toán: {WpfDataOverviewBuilder.FormatCompactVnd(sumPurAmt)}";

            LblOvQualityHeadline.Text = $"{sumTax:N0} tờ khai & GNT";
            LblOvQualitySub.Text = sumMissingXml > 0
                ? $"⚠ Thiếu XML/chi tiết: {sumMissingXml:N0} HĐ · {needDataComps} Cty thiếu kỳ"
                : $"✓ 100% đủ XML gốc · {needDataComps} Cty còn trống kỳ tháng";

            BtnOvFilterAll.Content = $"Tất cả ({totalComps})";
            BtnOvFilterMissingData.Content = $"Đang thiếu dữ liệu / XML ({needDataComps})";
            BtnOvFilterMissingAcc.Content = $"Thiếu TK / Cần Token ({needAccComps})";
            BtnOvFilterOk.Content = $"Đã đầy đủ ({okComps})";

            ApplyOverviewFilterAndBind();
            BindSingleCompanyOverview(today);

            SetTabFooterStatus($"Tổng quan năm {year}: {totalComps} công ty · {sumSold + sumPur:N0} hóa đơn · {sumTax:N0} hồ sơ thuế.");
        }

        private void ApplyOverviewFilterAndBind()
        {
            if (GridCompaniesOverview == null || PagerOverviewCompanies == null) return;

            IEnumerable<WpfCompanyOverviewRow> q = _allOverviewRows;
            if (_overviewHealthFilter != "ALL")
                q = q.Where(r => r.HealthCategory == _overviewHealthFilter);

            string search = (TxtOverviewSearch?.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(search))
            {
                string folded = FoldVietnamese(search);
                q = q.Where(r =>
                    r.CompanyDisplay.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    FoldVietnamese(r.CompanyDisplay).Contains(folded, StringComparison.OrdinalIgnoreCase));
            }

            _filteredOverviewRows = q.ToList();
            BindPagedSlice(GridCompaniesOverview, PagerOverviewCompanies, _filteredOverviewRows);

            var activeStyle = (Style)Application.Current.FindResource("SoftBlueBtn");
            var normalStyle = (Style)Application.Current.FindResource("PresetChipBtn");
            BtnOvFilterAll.Style = _overviewHealthFilter == "ALL" ? activeStyle : normalStyle;
            BtnOvFilterMissingData.Style = _overviewHealthFilter == "MISSING_DATA" ? activeStyle : normalStyle;
            BtnOvFilterMissingAcc.Style = _overviewHealthFilter == "MISSING_ACCOUNT" ? activeStyle : normalStyle;
            BtnOvFilterOk.Style = _overviewHealthFilter == "OK" ? activeStyle : normalStyle;
        }

        private void BindSingleCompanyOverview(DateTime today)
        {
            if (_currentCompany == null || ItemsMonthlyCoverageTiles == null) return;
            int year = SelectedOverviewYear;

            var row = _allOverviewRows.FirstOrDefault(r =>
                r.TaxCode.Equals(_currentCompany.TaxCode, StringComparison.OrdinalIgnoreCase));
            if (row == null) return;

            var dto = row.Raw;
            LblSingleOvCompanyTitle.Text = row.CompanyDisplay;
            BdSingleOvAccountPill.Background = row.AccountBadgeBg;
            LblSingleOvAccountPill.Foreground = row.AccountBadgeFg;
            LblSingleOvAccountPill.Text = row.AccountBadgeText;

            string syncNote = dto.LatestSyncHistoryAt.HasValue
                ? $"Đồng bộ gần nhất: {dto.LatestSyncHistoryAt.Value:dd/MM/yyyy HH:mm}"
                : "Chưa có lịch sử chạy đồng bộ";
            LblSingleOvSubHeadline.Text = $"Năm {year} · Độ phủ {row.MonthCoverageText} · {syncNote}";
            LblMonthlyMapTitle.Text = $"Bản đồ khối lượng dữ liệu 12 tháng — Năm {year}";

            LblSingleSoldCount.Text = $"{dto.TotalSoldCount:N0} HĐ";
            LblSingleSoldSub.Text = $"{WpfDataOverviewBuilder.FormatCompactVnd(dto.SoldTotalAmount)} (Thường {dto.SoldRegularCount} · MTT {dto.SoldScoCount})";

            LblSinglePurCount.Text = $"{dto.TotalPurchaseCount:N0} HĐ";
            LblSinglePurSub.Text = $"{WpfDataOverviewBuilder.FormatCompactVnd(dto.PurchaseTotalAmount)} (Thường {dto.PurchaseRegularCount} · MTT {dto.PurchaseScoCount})";

            if (dto.TotalInvoiceCount == 0)
            {
                LblSingleXmlCount.Text = "Chưa có HĐ";
                LblSingleXmlSub.Text = dto.AllYearsSoldCount + dto.AllYearsPurchaseCount > 0
                    ? $"Có {dto.AllYearsSoldCount + dto.AllYearsPurchaseCount:N0} HĐ ở năm khác"
                    : "0 dòng hàng hóa chi tiết";
            }
            else if (dto.MissingXmlCount == 0 && dto.MissingLinesCount == 0)
            {
                LblSingleXmlCount.Text = "Đủ 100% XML";
                LblSingleXmlSub.Text = $"{dto.TotalLineItemsCount:N0} dòng hàng hóa chi tiết";
            }
            else
            {
                LblSingleXmlCount.Text = $"Thiếu {Math.Max(dto.MissingXmlCount, dto.MissingLinesCount)} HĐ";
                LblSingleXmlSub.Text = $"Thiếu {dto.MissingXmlCount} XML · {dto.MissingLinesCount} thiếu chi tiết";
            }

            LblSingleTaxCount.Text = $"{dto.TotalTaxDocCount:N0} chứng từ";
            LblSingleTaxSub.Text = $"DVC: {dto.ToKhaiDvcCount} · TĐT: {dto.ToKhaiTdtCount} · GNT: {dto.GiayNopTienCount}";

            LblSingleSupCount.Text = $"{dto.TotalSuppliers:N0} NCC";
            LblSingleSupSub.Text = dto.RiskySuppliers > 0
                ? $"⚠ Rủi ro: {dto.RiskySuppliers} · Chưa KT: {dto.UncheckedSuppliers}"
                : $"Đang HĐ: {dto.ActiveSuppliers} · Chưa KT: {dto.UncheckedSuppliers}";

            ItemsMonthlyCoverageTiles.ItemsSource = WpfDataOverviewBuilder.BuildMonthlyTiles(dto, today);
            ItemsCompanyGapChecklist.ItemsSource = WpfDataOverviewBuilder.BuildGapChecklist(row, today);
        }

        private void SwitchOverviewSubMode(string modeTag)
        {
            if (OverviewSubTabControl == null) return;
            for (int i = 0; i < OverviewSubTabControl.Items.Count; i++)
            {
                if ((OverviewSubTabControl.Items[i] as TabItem)?.Tag?.ToString() == modeTag)
                {
                    OverviewSubTabControl.SelectedIndex = i;
                    break;
                }
            }
            PanelOverviewAllCompanies.Visibility = modeTag == "ALL_COMPANIES" ? Visibility.Visible : Visibility.Collapsed;
            PanelOverviewSingleCompany.Visibility = modeTag == "SINGLE_COMPANY" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OverviewSubTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || PanelOverviewAllCompanies == null || PanelOverviewSingleCompany == null) return;
            if (!ReferenceEquals(e.Source, OverviewSubTabControl)) return;
            e.Handled = true;
            string tag = (OverviewSubTabControl.SelectedItem as TabItem)?.Tag?.ToString() ?? "ALL_COMPANIES";
            PanelOverviewAllCompanies.Visibility = tag == "ALL_COMPANIES" ? Visibility.Visible : Visibility.Collapsed;
            PanelOverviewSingleCompany.Visibility = tag == "SINGLE_COMPANY" ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void CbOverviewYear_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _suppressOverviewYearChange) return;
            PagerOverviewCompanies?.ResetToFirstPage();
            await LoadOverviewTabAsync();
        }

        private async void BtnRefreshOverview_Click(object sender, RoutedEventArgs e) =>
            await LoadOverviewTabAsync();

        private void BtnOvFilterAll_Click(object sender, RoutedEventArgs e)
        {
            _overviewHealthFilter = "ALL";
            PagerOverviewCompanies?.ResetToFirstPage();
            ApplyOverviewFilterAndBind();
        }

        private void BtnOvFilterMissingData_Click(object sender, RoutedEventArgs e)
        {
            _overviewHealthFilter = "MISSING_DATA";
            PagerOverviewCompanies?.ResetToFirstPage();
            ApplyOverviewFilterAndBind();
        }

        private void BtnOvFilterMissingAcc_Click(object sender, RoutedEventArgs e)
        {
            _overviewHealthFilter = "MISSING_ACCOUNT";
            PagerOverviewCompanies?.ResetToFirstPage();
            ApplyOverviewFilterAndBind();
        }

        private void BtnOvFilterOk_Click(object sender, RoutedEventArgs e)
        {
            _overviewHealthFilter = "OK";
            PagerOverviewCompanies?.ResetToFirstPage();
            ApplyOverviewFilterAndBind();
        }

        private void TxtOverviewSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            PagerOverviewCompanies?.ResetToFirstPage();
            ApplyOverviewFilterAndBind();
        }

        private void PagerOverviewCompanies_PageChanged(object? sender, EventArgs e) =>
            BindPagedSlice(GridCompaniesOverview, PagerOverviewCompanies, _filteredOverviewRows);

        private void SelectCompanyAndOpenDeepDive(CompanyAccountEntity company)
        {
            _suppressCompanySelectionChanged = true;
            try
            {
                CbCompany.SelectedValue = company.TaxCode;
                _currentCompany = _companies.FirstOrDefault(c =>
                    c.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase)) ?? company;
                SyncActiveCompanyHeaderBadge();
            }
            finally
            {
                _suppressCompanySelectionChanged = false;
            }

            BindSingleCompanyOverview(DateTime.Today);
            SwitchOverviewSubMode("SINGLE_COMPANY");
        }

        private void BtnOverviewInspectRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is WpfCompanyOverviewRow row)
                SelectCompanyAndOpenDeepDive(row.Company);
        }

        private void GridCompaniesOverview_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GridCompaniesOverview.SelectedItem is WpfCompanyOverviewRow row)
                SelectCompanyAndOpenDeepDive(row.Company);
        }

        private void BtnBackToAllCompaniesOverview_Click(object sender, RoutedEventArgs e) =>
            SwitchOverviewSubMode("ALL_COMPANIES");

        private void BtnOverviewSyncRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfCompanyOverviewRow row) return;
            var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.TaxCode };
            OpenGdtSyncWindow(
                onboardingMode: false,
                companyOverride: row.Company,
                initialFrom: row.SuggestedSyncFrom,
                initialTo: row.SuggestedSyncTo,
                explicitSelectedTaxCodes: onlySet);
        }

        private async void BtnOverviewAccountRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WpfCompanyOverviewRow row) return;
            var dlg = new CompanyWindow(_repo, row.Company) { Owner = this };
            dlg.ShowDialog();
            if (dlg.SavedCompany != null)
            {
                await LoadCompaniesAsync();
                await LoadOverviewTabAsync();
            }
        }

        private void BtnSingleOvSyncCompany_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null) return;
            var row = _allOverviewRows.FirstOrDefault(r =>
                r.TaxCode.Equals(_currentCompany.TaxCode, StringComparison.OrdinalIgnoreCase));
            var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _currentCompany.TaxCode };
            OpenGdtSyncWindow(
                onboardingMode: false,
                companyOverride: _currentCompany,
                initialFrom: row?.SuggestedSyncFrom,
                initialTo: row?.SuggestedSyncTo,
                explicitSelectedTaxCodes: onlySet);
        }

        private void BtnSyncSingleMonthTile_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null || (sender as FrameworkElement)?.Tag is not WpfMonthCoverageTile tile) return;
            var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _currentCompany.TaxCode };
            OpenGdtSyncWindow(
                onboardingMode: false,
                companyOverride: _currentCompany,
                initialFrom: tile.MonthStart,
                initialTo: tile.MonthEnd,
                explicitSelectedTaxCodes: onlySet);
        }

        private void BtnSyncMissingCompanies_Click(object sender, RoutedEventArgs e)
        {
            var missingWithToken = _allOverviewRows
                .Where(r => r.HealthCategory == "MISSING_DATA" && r.HasGdtToken)
                .ToList();

            if (missingWithToken.Count == 0)
            {
                // Nếu chưa công ty nào có sẵn Token thì chọn tất cả công ty đang thiếu để người dùng thấy rõ trong bảng tiến trình
                missingWithToken = _allOverviewRows.Where(r => r.HealthCategory != "OK").ToList();
            }

            if (missingWithToken.Count == 0)
            {
                OpenGdtSyncWindow(onboardingMode: false);
                return;
            }

            var msts = missingWithToken.Select(r => r.TaxCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            DateTime minFrom = missingWithToken
                .Where(r => r.SuggestedSyncFrom.HasValue)
                .Select(r => r.SuggestedSyncFrom!.Value)
                .DefaultIfEmpty(new DateTime(SelectedOverviewYear, 1, 1))
                .Min();
            DateTime maxTo = missingWithToken
                .Where(r => r.SuggestedSyncTo.HasValue)
                .Select(r => r.SuggestedSyncTo!.Value)
                .DefaultIfEmpty(DateTime.Today)
                .Max();

            OpenGdtSyncWindow(
                onboardingMode: false,
                companyOverride: _currentCompany ?? missingWithToken[0].Company,
                initialFrom: minFrom,
                initialTo: maxTo,
                explicitSelectedTaxCodes: msts);
        }

        private async void BtnGapAction_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCompany == null || (sender as FrameworkElement)?.Tag is not WpfCompanyGapItem gap) return;

            switch (gap.ActionTag)
            {
                case "EDIT_ACCOUNT":
                {
                    var dlg = new CompanyWindow(_repo, _currentCompany) { Owner = this };
                    dlg.ShowDialog();
                    if (dlg.SavedCompany != null)
                    {
                        string mst = dlg.SavedCompany.TaxCode;
                        await LoadCompaniesAsync();
                        CbCompany.SelectedValue = mst;
                        _currentCompany = _companies.FirstOrDefault(c => c.TaxCode.Equals(mst, StringComparison.OrdinalIgnoreCase)) ?? _currentCompany;
                        await LoadOverviewTabAsync();
                    }
                    break;
                }
                case "SYNC_MISSING_INVOICES":
                {
                    var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _currentCompany.TaxCode };
                    OpenGdtSyncWindow(
                        onboardingMode: false,
                        companyOverride: _currentCompany,
                        initialFrom: gap.SuggestedFrom,
                        initialTo: gap.SuggestedTo,
                        explicitSelectedTaxCodes: onlySet);
                    break;
                }
                case "SYNC_TAX":
                {
                    if (EnsureCompanyHasTaxAccountOrWarn(showDialog: true))
                        MainTabControl.SelectedItem = TabTaxModule;
                    break;
                }
                case "CHECK_SUPPLIERS":
                {
                    for (int i = 0; i < MainTabControl.Items.Count; i++)
                    {
                        if ((MainTabControl.Items[i] as TabItem)?.Tag?.ToString() == "EINVOICE")
                        {
                            MainTabControl.SelectedIndex = i;
                            break;
                        }
                    }
                    for (int i = 0; i < InvoiceSubTabControl.Items.Count; i++)
                    {
                        if ((InvoiceSubTabControl.Items[i] as TabItem)?.Tag?.ToString() == "SUPPLIERS")
                        {
                            InvoiceSubTabControl.SelectedIndex = i;
                            break;
                        }
                    }
                    await LoadInvoiceSubTabAsync();
                    break;
                }
                case "CONFIG_SCHEDULE":
                {
                    var onlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _currentCompany.TaxCode };
                    OpenScheduleConfigCoreAsync(multiMode: false, preselectedMsts: onlySet, singleRowEdit: true);
                    break;
                }
            }
        }

        private async void BtnJumpToOverviewTab_Click(object sender, RoutedEventArgs e)
        {
            MainTabControl.SelectedItem = TabOverviewModule;
            await LoadOverviewTabAsync();
            SwitchOverviewSubMode("SINGLE_COMPANY");
        }
    }
}
