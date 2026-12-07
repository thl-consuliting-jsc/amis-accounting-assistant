using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public sealed class SelectableCompanyChoice : INotifyPropertyChanged
    {
        private bool _isSelected;
        public CompanyAccountEntity Company { get; init; } = new();
        public string DisplayLabel => Company.DisplayLabel;
        public string ShortChipLabel =>
            !string.IsNullOrWhiteSpace(Company.CompanyName)
                ? $"{Company.CompanyName} ({Company.TaxCode})"
                : Company.TaxCode;
        public bool HasSavedToken => !string.IsNullOrWhiteSpace(Company.SavedToken);
        public bool HasAnyAccount => CompanyCredentialStore.HasAnySyncAccount(Company);
        public string TokenBadgeText
        {
            get
            {
                bool inv = CompanyCredentialStore.HasEInvoiceAccount(Company);
                bool tax = CompanyCredentialStore.HasTaxPortalAccount(Company);
                if (inv && tax) return "Đủ TK HĐ & Thuế";
                if (inv) return HasSavedToken ? "Có Token HĐ" : "Có TK HĐ";
                if (tax) return "Có TK Thuế";
                return "Chưa có TK";
            }
        }
        public Brush TokenBadgeBg { get; init; } = Brushes.LightGray;
        public Brush TokenBadgeFg { get; init; } = Brushes.Black;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public partial class ScheduleConfigWindow : Window
    {
        private readonly CompanyAccountEntity _company;
        private readonly ISyncScheduleRepository _scheduleRepo;
        private readonly List<SelectableCompanyChoice> _allChoices;
        private readonly ObservableCollection<SelectableCompanyChoice> _selectedChips = new();
        private readonly SyncScheduleEntity _working;
        private readonly bool _syncUnselectedDeletions;

        public bool Saved { get; private set; }
        public bool RunImmediately { get; private set; }
        public SyncScheduleEntity? SavedSchedule => SavedSchedules.FirstOrDefault();
        public List<SyncScheduleEntity> SavedSchedules { get; } = new();

        public ScheduleConfigWindow(
            CompanyAccountEntity company,
            ISyncScheduleRepository scheduleRepo,
            SyncScheduleEntity? existing = null,
            IReadOnlyList<CompanyAccountEntity>? allCompanies = null,
            bool startInMultiMode = false,
            ISet<string>? preselectedTaxCodes = null,
            bool syncUnselectedDeletions = false)
        {
            InitializeComponent();
            _company = company;
            _scheduleRepo = scheduleRepo;
            _syncUnselectedDeletions = syncUnselectedDeletions;

            var okBg = MakeBrush("#DCFCE7");
            var okFg = MakeBrush("#166534");
            var mutedBg = MakeBrush("#F1F5F9");
            var mutedFg = MakeBrush("#64748B");

            var sourceList = allCompanies is { Count: > 0 } ? allCompanies : new List<CompanyAccountEntity> { company };
            _allChoices = sourceList.Select(c =>
            {
                bool hasAcc = CompanyCredentialStore.HasAnySyncAccount(c);
                return new SelectableCompanyChoice
                {
                    Company = c,
                    IsSelected = preselectedTaxCodes != null
                        ? preselectedTaxCodes.Contains(c.TaxCode)
                        : (startInMultiMode ? hasAcc : c.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase)),
                    TokenBadgeBg = hasAcc ? okBg : mutedBg,
                    TokenBadgeFg = hasAcc ? okFg : mutedFg
                };
            }).ToList();

            if (_allChoices.All(x => !x.IsSelected) && _allChoices.Count > 0)
            {
                var cur = _allChoices.FirstOrDefault(x => x.Company.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase)) ?? _allChoices[0];
                cur.IsSelected = true;
            }

            _working = existing != null
                ? CloneSchedule(existing, company)
                : new SyncScheduleEntity
                {
                    CompanyTaxCode = company.TaxCode,
                    ScheduleName = string.IsNullOrWhiteSpace(company.CompanyName) ? company.TaxCode : company.CompanyName,
                    Frequency = "DAILY",
                    TimeSlots = new List<string> { "01:00" },
                    DaysOfWeek = new List<int> { 0, 1, 2, 3, 4, 5, 6 },
                    PurchaseRegular = true,
                    PurchaseSco = true,
                    SoldRegular = true,
                    SoldSco = true,
                    AnchorFromDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)
                };

            ItemsMultiCompanies.ItemsSource = _allChoices;
            ItemsSelectedCompanyChips.ItemsSource = _selectedChips;
            BindToControls();
            RefreshSelectedCompanyChips();
        }

        private static SyncScheduleEntity CloneSchedule(SyncScheduleEntity existing, CompanyAccountEntity company) =>
            new()
            {
                Id = existing.Id,
                CompanyTaxCode = company.TaxCode,
                ScheduleName = string.IsNullOrWhiteSpace(existing.ScheduleName) ? company.CompanyName : existing.ScheduleName,
                TargetGroup = existing.TargetGroup,
                Enabled = existing.Enabled,
                Frequency = existing.Frequency,
                TimeSlots = new List<string>(existing.TimeSlots),
                DaysOfWeek = new List<int>(existing.DaysOfWeek),
                CatchUpOnStartup = existing.CatchUpOnStartup,
                AutoResumeOnLogin = existing.AutoResumeOnLogin,
                OverlapDays = existing.OverlapDays,
                ChunkDays = existing.ChunkDays,
                InvoicePreset = existing.InvoicePreset,
                PurchaseRegular = existing.PurchaseRegular,
                PurchaseSco = existing.PurchaseSco,
                SoldRegular = existing.SoldRegular,
                SoldSco = existing.SoldSco,
                SyncDepth = existing.SyncDepth,
                AutoVerifySuppliers = existing.AutoVerifySuppliers,
                TaxToKhaiDvc = existing.TaxToKhaiDvc,
                TaxToKhaiTdt = existing.TaxToKhaiTdt,
                TaxGiayNopTien = existing.TaxGiayNopTien,
                TaxSeasonPeakDaily = existing.TaxSeasonPeakDaily,
                AnchorFromDate = existing.AnchorFromDate,
                InitialSyncCompleted = existing.InitialSyncCompleted,
                ConnectionState = existing.ConnectionState,
                LastRunStatus = existing.LastRunStatus,
                LastRunAt = existing.LastRunAt,
                LastError = existing.LastError,
                RetryCount = existing.RetryCount,
                NextRetryAt = existing.NextRetryAt,
                CreatedAt = existing.CreatedAt
            };

        private static SolidColorBrush MakeBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        private void BindToControls()
        {
            TxtScheduleName.Text = _working.ScheduleName;
            ChkEnabled.IsChecked = _working.Enabled;
            DpAnchorFrom.SelectedDate = (_working.AnchorFromDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;

            string freq = (_working.Frequency ?? "DAILY").Trim().ToUpperInvariant();
            if (freq == "ONCE") RbFreqOnce.IsChecked = true;
            else if (freq == "WEEKLY") RbFreqWeekly.IsChecked = true;
            else if (freq == "MONTHLY") RbFreqMonthly.IsChecked = true;
            else RbFreqDaily.IsChecked = true;

            var firstSlot = _working.TimeSlots
                .Select(FdiSyncPlanner.ParseTimeSlot)
                .FirstOrDefault(x => x.HasValue) ?? new TimeSpan(1, 0, 0);
            TxtHour.Text = firstSlot.Hours.ToString();
            TxtMinute.Text = firstSlot.Minutes.ToString();

            var days = _working.DaysOfWeek.Count > 0 ? _working.DaysOfWeek : new List<int> { 1, 2, 3, 4, 5 };
            ChkMon.IsChecked = days.Contains(1);
            ChkTue.IsChecked = days.Contains(2);
            ChkWed.IsChecked = days.Contains(3);
            ChkThu.IsChecked = days.Contains(4);
            ChkFri.IsChecked = days.Contains(5);
            ChkSat.IsChecked = days.Contains(6);
            ChkSun.IsChecked = days.Contains(0);

            // Ánh xạ từ 4 luồng sang 2 hàng Radio của FDI
            bool anyPur = _working.PurchaseRegular || _working.PurchaseSco;
            bool anySold = _working.SoldRegular || _working.SoldSco;
            if (anyPur && !anySold) RbDirPurchase.IsChecked = true;
            else if (!anyPur && anySold) RbDirSold.IsChecked = true;
            else RbDirAll.IsChecked = true;

            bool anyReg = _working.PurchaseRegular || _working.SoldRegular;
            bool anySco = _working.PurchaseSco || _working.SoldSco;
            if (anyReg && !anySco) RbKindExcludeSco.IsChecked = true;
            else if (!anyReg && anySco) RbKindOnlySco.IsChecked = true;
            else RbKindAll.IsChecked = true;

            ChkTaxDvc.IsChecked = _working.TaxToKhaiDvc;
            ChkTaxTdt.IsChecked = _working.TaxToKhaiTdt;
            ChkTaxGnt.IsChecked = _working.TaxGiayNopTien;

            UpdateFrequencyHint();
        }

        private void Frequency_Changed(object sender, RoutedEventArgs e) => UpdateFrequencyHint();

        private void BtnPresetThisMonth_Click(object sender, RoutedEventArgs e) =>
            DpAnchorFrom.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        private void BtnPresetThisQuarter_Click(object sender, RoutedEventArgs e)
        {
            int qStartMonth = ((DateTime.Today.Month - 1) / 3) * 3 + 1;
            DpAnchorFrom.SelectedDate = new DateTime(DateTime.Today.Year, qStartMonth, 1);
        }

        private void BtnPresetThisYear_Click(object sender, RoutedEventArgs e) =>
            DpAnchorFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);

        private void UpdateFrequencyHint()
        {
            if (PanelWeekdays == null || LblFreqHint == null) return;
            PanelWeekdays.Visibility = RbFreqWeekly.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (RbFreqOnce.IsChecked == true)
                LblFreqHint.Text = "Chạy đúng một lần vào khung giờ đã chọn rồi tự tạm dừng lịch.";
            else if (RbFreqWeekly.IsChecked == true)
                LblFreqHint.Text = "Hàng tuần sẽ tự đồng bộ vào các thứ đã chọn (nối tiếp từ mốc xác nhận gần nhất đến hiện tại).";
            else if (RbFreqMonthly.IsChecked == true)
                LblFreqHint.Text = "Hàng tháng sẽ tự đồng bộ vào ngày mùng 1 hàng tháng (lấy trọn vẹn kỳ trước và kỳ hiện tại).";
            else
                LblFreqHint.Text = "Hàng ngày sẽ tự đồng bộ nối tiếp từ ngày hôm trước / mốc xác nhận gần nhất đến ngày hiện tại.";
        }

        private void RefreshSelectedCompanyChips()
        {
            if (LblEmptyCompanyHint == null || LblCompanyTag == null) return;
            var picked = _allChoices.Where(x => x.IsSelected).ToList();
            _selectedChips.Clear();
            foreach (var c in picked)
                _selectedChips.Add(c);

            LblEmptyCompanyHint.Visibility = picked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (LblSelectedCompanyCount != null)
                LblSelectedCompanyCount.Text = $"{picked.Count} Cty";
            LblCompanyTag.Text = picked.Count == 1
                ? $"Áp dụng cho: {picked[0].DisplayLabel}"
                : $"Áp dụng hàng loạt cho: {picked.Count} công ty đã chọn";
        }

        private void SetCompanyDropdownOpen(bool open)
        {
            if (PanelCompanyDropdown == null || LblCompanyChevron == null) return;
            PanelCompanyDropdown.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            LblCompanyChevron.Text = open ? "▴" : "▾";
            CompanyBoxBorder.BorderBrush = open ? MakeBrush("#2563EB") : MakeBrush("#CBD5E1");
            if (open)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtMultiSearch.Focus();
                    TxtMultiSearch.SelectAll();
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
        }

        private static bool IsClickInsideNamedButton(DependencyObject? source, string buttonName)
        {
            var cur = source;
            while (cur != null)
            {
                if (cur is Button btn && btn.Name == buttonName)
                    return true;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        private static bool IsDescendantOf(DependencyObject? source, DependencyObject? ancestor)
        {
            if (source == null || ancestor == null) return false;
            var cur = source;
            while (cur != null)
            {
                if (ReferenceEquals(cur, ancestor))
                    return true;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void CompanyBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsClickInsideNamedButton(e.OriginalSource as DependencyObject, "BtnRemoveCompanyChip"))
                return;

            bool isOpen = PanelCompanyDropdown.Visibility == Visibility.Visible;
            SetCompanyDropdownOpen(!isOpen);
            e.Handled = true;
        }

        private void BtnCloseCompanyDropdown_Click(object sender, RoutedEventArgs e) =>
            SetCompanyDropdownOpen(false);

        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (PanelCompanyDropdown?.Visibility == Visibility.Visible &&
                !IsDescendantOf(e.OriginalSource as DependencyObject, CompanySelectorHost))
            {
                SetCompanyDropdownOpen(false);
            }
        }

        private void InnerDropdownScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not ScrollViewer sv || sv.ScrollableHeight <= 0) return;
            double next = Math.Clamp(sv.VerticalOffset - e.Delta * 0.45, 0, sv.ScrollableHeight);
            sv.ScrollToVerticalOffset(next);
            e.Handled = true;
        }

        private static string FoldVietnamese(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            string norm = input.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(norm.Length);
            foreach (char ch in norm)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(ch switch { 'đ' => 'd', 'Đ' => 'D', _ => ch });
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private void TxtMultiSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtMultiSearch.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                ItemsMultiCompanies.ItemsSource = _allChoices;
                return;
            }
            string folded = FoldVietnamese(q);
            ItemsMultiCompanies.ItemsSource = _allChoices.Where(c =>
                c.DisplayLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                FoldVietnamese(c.DisplayLabel).Contains(folded, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void BtnMultiSelectAll_Click(object sender, RoutedEventArgs e)
        {
            var visible = (ItemsMultiCompanies.ItemsSource as IEnumerable<SelectableCompanyChoice>) ?? _allChoices;
            foreach (var c in visible) c.IsSelected = true;
            RefreshSelectedCompanyChips();
        }

        private void BtnMultiSelectWithToken_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _allChoices) c.IsSelected = c.HasAnyAccount;
            RefreshSelectedCompanyChips();
        }

        private void BtnMultiClear_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _allChoices) c.IsSelected = false;
            RefreshSelectedCompanyChips();
        }

        private void MultiCompanyCheckBox_Click(object sender, RoutedEventArgs e) => RefreshSelectedCompanyChips();

        private void BtnRemoveCompanyChip_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SelectableCompanyChoice choice)
            {
                choice.IsSelected = false;
                RefreshSelectedCompanyChips();
            }
            e.Handled = true;
        }

        private async Task SaveInternalAsync(bool runNow)
        {
            if (!int.TryParse(TxtHour.Text.Trim(), out int hour) || hour < 0 || hour > 23)
            {
                MessageBox.Show("Giờ bắt đầu phải nằm trong khoảng từ 0 đến 23.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(TxtMinute.Text.Trim(), out int minute) || minute < 0 || minute > 59)
            {
                MessageBox.Show("Phút bắt đầu phải nằm trong khoảng từ 0 đến 59.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var targetCompanies = _allChoices.Where(x => x.IsSelected).Select(x => x.Company).ToList();
            if (targetCompanies.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất một công ty áp dụng lịch đồng bộ.", "Chưa chọn công ty", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string freq = RbFreqOnce.IsChecked == true ? "ONCE"
                        : RbFreqWeekly.IsChecked == true ? "WEEKLY"
                        : RbFreqMonthly.IsChecked == true ? "MONTHLY"
                        : "DAILY";

            List<int> days;
            if (freq == "WEEKLY")
            {
                days = new List<int>();
                if (ChkMon.IsChecked == true) days.Add(1);
                if (ChkTue.IsChecked == true) days.Add(2);
                if (ChkWed.IsChecked == true) days.Add(3);
                if (ChkThu.IsChecked == true) days.Add(4);
                if (ChkFri.IsChecked == true) days.Add(5);
                if (ChkSat.IsChecked == true) days.Add(6);
                if (ChkSun.IsChecked == true) days.Add(0);
                if (days.Count == 0)
                {
                    MessageBox.Show("Vui lòng chọn ít nhất một thứ trong tuần.", "Thiếu ngày chạy", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                days = new List<int> { 0, 1, 2, 3, 4, 5, 6 };
            }

            bool includePur = RbDirAll.IsChecked == true || RbDirPurchase.IsChecked == true;
            bool includeSold = RbDirAll.IsChecked == true || RbDirSold.IsChecked == true;
            bool includeReg = RbKindAll.IsChecked == true || RbKindExcludeSco.IsChecked == true;
            bool includeSco = RbKindAll.IsChecked == true || RbKindOnlySco.IsChecked == true;

            bool pr = includePur && includeReg;
            bool ps = includePur && includeSco;
            bool sr = includeSold && includeReg;
            bool ss = includeSold && includeSco;

            bool tdvc = ChkTaxDvc.IsChecked == true;
            bool ttdt = ChkTaxTdt.IsChecked == true;
            bool tgnt = ChkTaxGnt.IsChecked == true;

            DateTime anchorFrom = (DpAnchorFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
            if (anchorFrom > DateTime.Today)
            {
                MessageBox.Show("Ngày bắt đầu lấy dữ liệu không được lớn hơn ngày hiện tại.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string slotFormatted = $"{hour:D2}:{minute:D2}";
            bool enabled = ChkEnabled.IsChecked == true;
            string customName = TxtScheduleName.Text.Trim();
            string preset = FdiInvoicePresetConstants.DetectPreset(pr, ps, sr, ss);

            var allSchedulesRaw = await _scheduleRepo.GetSchedulesAsync();
            var existingAll = allSchedulesRaw
                .GroupBy(x => x.CompanyTaxCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var selectedMstSet = targetCompanies
                .Select(c => c.TaxCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (_syncUnselectedDeletions)
            {
                foreach (var oldSched in allSchedulesRaw)
                {
                    if (!selectedMstSet.Contains(oldSched.CompanyTaxCode))
                    {
                        await _scheduleRepo.DeleteScheduleAsync(oldSched.Id);
                    }
                }
            }

            SavedSchedules.Clear();
            foreach (var comp in targetCompanies)
            {
                var entity = existingAll.TryGetValue(comp.TaxCode, out var cur)
                    ? cur
                    : new SyncScheduleEntity { CompanyTaxCode = comp.TaxCode };

                entity.CompanyTaxCode = comp.TaxCode;
                entity.ScheduleName = targetCompanies.Count == 1 && !string.IsNullOrWhiteSpace(customName)
                    ? customName
                    : (string.IsNullOrWhiteSpace(comp.CompanyName) ? comp.TaxCode : comp.CompanyName);
                entity.Enabled = enabled;
                entity.Frequency = freq;
                entity.TimeSlots = new List<string> { slotFormatted };
                entity.DaysOfWeek = new List<int>(days);
                entity.CatchUpOnStartup = true;
                entity.AutoResumeOnLogin = true;

                entity.PurchaseRegular = pr;
                entity.PurchaseSco = ps;
                entity.SoldRegular = sr;
                entity.SoldSco = ss;
                entity.InvoicePreset = preset;
                entity.SyncDepth = FdiSyncDepthConstants.Full;
                entity.OverlapDays = entity.OverlapDays > 0 ? entity.OverlapDays : 15;
                entity.ChunkDays = entity.ChunkDays > 0 ? entity.ChunkDays : 7;
                entity.AnchorFromDate = anchorFrom;
                entity.AutoVerifySuppliers = true;

                entity.TaxToKhaiDvc = tdvc;
                entity.TaxToKhaiTdt = ttdt;
                entity.TaxGiayNopTien = tgnt;
                entity.TaxSeasonPeakDaily = true;
                entity.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(entity, DateTime.UtcNow);

                var saved = await _scheduleRepo.UpsertScheduleAsync(entity);
                SavedSchedules.Add(saved);
            }

            Saved = true;
            RunImmediately = runNow;
            Close();
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e) => await SaveInternalAsync(false);
        private async void BtnSaveAndRun_Click(object sender, RoutedEventArgs e) => await SaveInternalAsync(true);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
