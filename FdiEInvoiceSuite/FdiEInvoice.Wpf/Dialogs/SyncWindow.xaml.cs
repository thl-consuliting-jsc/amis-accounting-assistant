using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public sealed class FdiCompanySyncProgressRow : INotifyPropertyChanged
    {
        private static readonly Brush BlueBrush = MakeFrozen("#3B82F6");
        private static readonly Brush GreenBrush = MakeFrozen("#10B981");
        private static readonly Brush AmberBrush = MakeFrozen("#D97706");
        private static readonly Brush RedBrush = MakeFrozen("#DC2626");
        private static readonly Brush SlateText = MakeFrozen("#334155");

        private double _progressValue;
        private bool _isIndeterminate;
        private string _statusText = "Đã xử lý 0 / 0 hóa đơn.";
        private Brush _progressBrush = BlueBrush;
        private Brush _statusBrush = SlateText;
        private bool _isPaused;
        private TaskCompletionSource<bool>? _resumeTcs;

        public CompanyAccountEntity Company { get; init; } = new();
        public SelectableCompanyChoice Choice { get; init; } = null!;
        public CancellationTokenSource RowCts { get; private set; } = new();
        public bool IsCancelled { get; private set; }

        public string AccountDisplayName =>
            !string.IsNullOrWhiteSpace(Company.CompanyName) ? Company.CompanyName : Company.TaxCode;
        public string TaxCodeLabel => $"MST: {Company.TaxCode}";

        public double ProgressValue
        {
            get => _progressValue;
            set { _progressValue = value; Notify(nameof(ProgressValue)); }
        }

        public bool IsIndeterminate
        {
            get => _isIndeterminate;
            set { _isIndeterminate = value; Notify(nameof(IsIndeterminate)); }
        }

        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; Notify(nameof(StatusText)); }
        }

        public Brush ProgressBrush
        {
            get => _progressBrush;
            set { _progressBrush = value; Notify(nameof(ProgressBrush)); }
        }

        public Brush StatusBrush
        {
            get => _statusBrush;
            set { _statusBrush = value; Notify(nameof(StatusBrush)); }
        }

        public bool IsPaused
        {
            get => _isPaused;
            private set
            {
                _isPaused = value;
                Notify(nameof(IsPaused));
                Notify(nameof(PauseIconText));
                Notify(nameof(PauseTooltip));
            }
        }

        public string PauseIconText => IsPaused ? "▶" : "||";
        public string PauseTooltip => IsPaused ? "Tiếp tục đồng bộ tài khoản này" : "Tạm dừng đồng bộ tài khoản này";

        public void ResetForNewRun()
        {
            RowCts.Dispose();
            RowCts = new CancellationTokenSource();
            IsCancelled = false;
            IsPaused = false;
            _resumeTcs?.TrySetResult(true);
            _resumeTcs = null;
            ProgressValue = 0;
            IsIndeterminate = false;
            ProgressBrush = BlueBrush;
            StatusBrush = SlateText;
            StatusText = "Chờ đến lượt đồng bộ...";
        }

        public void TogglePause()
        {
            if (IsCancelled) return;
            if (!IsPaused)
            {
                _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                IsPaused = true;
                IsIndeterminate = false;
                ProgressBrush = AmberBrush;
                StatusText = "Đang tạm dừng — bấm ▶ để tiếp tục.";
            }
            else
            {
                IsPaused = false;
                ProgressBrush = BlueBrush;
                _resumeTcs?.TrySetResult(true);
                _resumeTcs = null;
            }
        }

        public void CancelRow()
        {
            IsCancelled = true;
            IsPaused = false;
            IsIndeterminate = false;
            _resumeTcs?.TrySetResult(true);
            RowCts.Cancel();
            ProgressBrush = RedBrush;
            StatusBrush = RedBrush;
            StatusText = "Đã hủy đồng bộ tài khoản này.";
        }

        public async Task WaitWhilePausedAsync(CancellationToken outerCt)
        {
            while (IsPaused && !IsCancelled)
            {
                var tcs = _resumeTcs;
                if (tcs == null) break;
                using var reg = outerCt.Register(() => tcs.TrySetCanceled(outerCt));
                await tcs.Task;
            }
            outerCt.ThrowIfCancellationRequested();
            RowCts.Token.ThrowIfCancellationRequested();
        }

        public void SetRunning(string text, double? percent = null)
        {
            ProgressBrush = BlueBrush;
            StatusBrush = SlateText;
            StatusText = text;
            if (percent.HasValue)
            {
                IsIndeterminate = false;
                ProgressValue = Math.Clamp(percent.Value, 0, 100);
            }
            else
            {
                IsIndeterminate = true;
            }
        }

        public void SetCompleted(int fetched, int inserted, int updated, bool partial)
        {
            IsIndeterminate = false;
            ProgressValue = 100;
            ProgressBrush = partial ? AmberBrush : GreenBrush;
            StatusBrush = partial ? AmberBrush : MakeFrozen("#047857");
            StatusText = partial
                ? $"Đã xử lý {fetched:N0} / {fetched:N0} hóa đơn ({inserted:N0} mới, {updated:N0} cập nhật · còn nhánh chờ lấy bù)."
                : $"Đã xử lý {fetched:N0} / {fetched:N0} hóa đơn ({inserted:N0} mới, {updated:N0} cập nhật).";
        }

        public void SetSkipped(string reason)
        {
            IsIndeterminate = false;
            ProgressValue = 0;
            ProgressBrush = AmberBrush;
            StatusBrush = AmberBrush;
            StatusText = reason;
        }

        public void SetFailed(string error)
        {
            IsIndeterminate = false;
            ProgressBrush = RedBrush;
            StatusBrush = RedBrush;
            StatusText = error;
        }

        private static SolidColorBrush MakeFrozen(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        private void Notify(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public partial class SyncWindow : Window
    {
        private static readonly Regex FractionInvoiceRegex = new(@"(\d+)\s*/\s*(\d+)\s*HĐ", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex FractionAnyRegex = new(@"(\d+)\s*/\s*(\d+)", RegexOptions.Compiled);
        private const int MaxAutomaticCaptchaAttempts = 10;
        private readonly CompanyAccountEntity _company;
        private readonly IEInvoiceRepository _repo;
        private readonly WpfSyncSchedulerEngine? _scheduler;
        private readonly bool _startInOnboardingMode;
        private readonly WpfAppConfig _appConfig;
        private readonly List<SelectableCompanyChoice> _batchChoices = new();
        private readonly ObservableCollection<SelectableCompanyChoice> _selectedChips = new();
        private readonly ObservableCollection<FdiCompanySyncProgressRow> _progressRows = new();
        private readonly GdtPortalClient _gdt;
        private CancellationTokenSource? _captchaRefresh;
        private CancellationTokenSource? _batchRunCts;
        private string _captchaKey = "";
        private int _captchaVersion;
        private bool _captchaInitialized;
        private bool _uiInitialized;
        private bool _isSyncRunning;
        private Action<FdiCompanySyncProgressRow>? _enqueueLiveRow;
        private bool _closed;

        public bool SyncCompleted { get; private set; }
        public bool OnboardingDispatched { get; private set; }
        public DateTime? SyncedFrom { get; private set; }
        public DateTime? SyncedTo { get; private set; }
        public event Action<DateTime?, DateTime?>? BackgroundSyncDispatched;

        public SyncWindow(
            CompanyAccountEntity company,
            IEInvoiceRepository repo,
            WpfSyncSchedulerEngine? scheduler = null,
            bool startInOnboardingMode = false,
            IReadOnlyList<CompanyAccountEntity>? allCompanies = null,
            WpfAppConfig? appConfig = null,
            DateTime? initialFrom = null,
            DateTime? initialTo = null,
            ISet<string>? explicitSelectedTaxCodes = null)
        {
            InitializeComponent();
            _company = company;
            _repo = repo;
            _scheduler = scheduler;
            _startInOnboardingMode = startInOnboardingMode;
            _appConfig = appConfig ?? WpfConfigStore.Load();

            var okBg = MakeFrozenBrush("#DCFCE7");
            var okFg = MakeFrozenBrush("#166534");
            var mutedBg = MakeFrozenBrush("#F1F5F9");
            var mutedFg = MakeFrozenBrush("#64748B");

            var savedTaxCodes = explicitSelectedTaxCodes
                ?? (!_startInOnboardingMode && _appConfig.LastSyncSelectedTaxCodes is { Count: > 0 }
                    ? _appConfig.LastSyncSelectedTaxCodes.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : null);

            var list = allCompanies is { Count: > 0 } ? allCompanies : new List<CompanyAccountEntity> { company };
            _batchChoices = list.Select(c =>
            {
                bool hasAcc = CompanyCredentialStore.HasEInvoiceAccount(c);
                bool selected = savedTaxCodes != null
                    ? savedTaxCodes.Contains(c.TaxCode)
                    : c.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase);
                return new SelectableCompanyChoice
                {
                    Company = c,
                    IsSelected = selected,
                    TokenBadgeBg = hasAcc ? okBg : mutedBg,
                    TokenBadgeFg = hasAcc ? okFg : mutedFg
                };
            }).ToList();

            if (_batchChoices.All(x => !x.IsSelected) && _batchChoices.Count > 0)
            {
                var fallback = _batchChoices.FirstOrDefault(x => x.Company.TaxCode.Equals(company.TaxCode, StringComparison.OrdinalIgnoreCase))
                    ?? _batchChoices[0];
                fallback.IsSelected = true;
            }

            RestoreParallelismSelection(_appConfig.LastSyncParallelism);

            ItemsBatchCompanies.ItemsSource = _batchChoices;
            ItemsSelectedChips.ItemsSource = _selectedChips;
            ItemsProgressRows.ItemsSource = _progressRows;
            RebuildSelectedAccountViews();
            _uiInitialized = true;

            var handler = new HttpClientHandler
            {
                UseCookies = true,
                AutomaticDecompression = DecompressionMethods.All
            };
            _gdt = new GdtPortalClient(new HttpClient(handler), new XmlInvoiceParser(),
                async svg =>
                {
                    byte[] image = await Dispatcher.InvokeAsync(() =>
                    {
                        var canvas = new Canvas();
                        CaptchaSvgRenderer.Render(svg, canvas);
                        return CaptchaRecognitionService.CapturePng(canvas);
                    });
                    return await CaptchaRecognitionService.PredictScoAsync(image);
                }, new HttpClient(new HttpClientHandler
                {
                    UseCookies = false,
                    AutomaticDecompression = DecompressionMethods.All
                }));

            DpFrom.SelectedDate = initialFrom?.Date ?? new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = initialTo?.Date ?? DateTime.Today;
            TxtUser.Text = string.IsNullOrWhiteSpace(company.GdtUsername) ? company.TaxCode : company.GdtUsername;
            TxtPass.Password = CompanyCredentialStore.GetPassword(company.TaxCode);
            TxtToken.Text = company.SavedToken ?? "";
            LblLoginExpanderHeader.Text = !string.IsNullOrWhiteSpace(company.SavedToken)
                ? $"🔑 Đã lưu sẵn Token cho {company.DisplayLabel} (Bấm để đăng nhập lại hoặc đổi Token)"
                : $"🔑 Chưa có Token cho {company.DisplayLabel} — Bấm đăng nhập hoặc dán Token trước khi đồng bộ";

            // Chỉ tự bung phần đăng nhập khi công ty hiện tại chưa có Token đã lưu
            if (string.IsNullOrWhiteSpace(company.SavedToken))
                ExpLoginSection.IsExpanded = true;

            Closed += (_, _) =>
            {
                _closed = true;
                ++_captchaVersion;
                _captchaRefresh?.Cancel();
                _batchRunCts?.Cancel();
            };
        }

        private static SolidColorBrush MakeFrozenBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        private async void ExpLoginSection_Expanded(object sender, RoutedEventArgs e)
        {
            if (!_captchaInitialized && IsLoaded)
            {
                _captchaInitialized = true;
                await LoadCaptchaAsync();
            }
        }

        protected override async void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (ExpLoginSection.IsExpanded && !_captchaInitialized)
            {
                _captchaInitialized = true;
                await LoadCaptchaAsync();
            }
        }

        private void RestoreParallelismSelection(int savedParallelism)
        {
            if (CbParallelism == null) return;
            string targetTag = savedParallelism switch
            {
                <= 1 => "1",
                <= 3 => "3",
                >= 8 => "8",
                _ => "5"
            };
            for (int i = 0; i < CbParallelism.Items.Count; i++)
            {
                if ((CbParallelism.Items[i] as ComboBoxItem)?.Tag?.ToString() == targetTag)
                {
                    CbParallelism.SelectedIndex = i;
                    return;
                }
            }
            CbParallelism.SelectedIndex = 1;
        }

        private void SaveSelectionPreferences()
        {
            if (!_uiInitialized || _startInOnboardingMode) return;
            try
            {
                _appConfig.LastSyncSelectedTaxCodes = _batchChoices
                    .Where(x => x.IsSelected)
                    .Select(x => x.Company.TaxCode)
                    .ToList();

                if (int.TryParse((CbParallelism?.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int mp))
                    _appConfig.LastSyncParallelism = Math.Clamp(mp, 1, 10);

                WpfConfigStore.Save(_appConfig);
            }
            catch
            {
                // Không chặn thao tác giao diện nếu file cấu hình đang bận
            }
        }

        private void CbParallelism_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            SaveSelectionPreferences();

        private void RebuildSelectedAccountViews()
        {
            var selected = _batchChoices.Where(x => x.IsSelected).ToList();
            _selectedChips.Clear();
            foreach (var c in selected)
                _selectedChips.Add(c);

            SaveSelectionPreferences();

            LblEmptyAccountHint.Visibility = selected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (LblSelectedAccountCount != null)
                LblSelectedAccountCount.Text = $"{selected.Count} Cty";

            if (_isSyncRunning)
            {
                // Khi đang đồng bộ: cho phép thêm công ty mới vào cuối hàng đợi mà không làm xáo trộn các dòng đang chạy
                var existingSet = _progressRows.Select(r => r.Company.TaxCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var choice in selected)
                {
                    if (!existingSet.Contains(choice.Company.TaxCode))
                    {
                        var newRow = new FdiCompanySyncProgressRow
                        {
                            Company = choice.Company,
                            Choice = choice
                        };
                        newRow.ResetForNewRun();
                        _progressRows.Add(newRow);
                        _enqueueLiveRow?.Invoke(newRow);
                    }
                }
                return;
            }

            // Giữ lại các dòng tiến trình hiện có và thêm/bỏ theo lựa chọn mới
            var existingMap = _progressRows.ToDictionary(r => r.Company.TaxCode, StringComparer.OrdinalIgnoreCase);
            _progressRows.Clear();
            foreach (var choice in selected)
            {
                if (existingMap.TryGetValue(choice.Company.TaxCode, out var existingRow))
                {
                    _progressRows.Add(existingRow);
                }
                else
                {
                    _progressRows.Add(new FdiCompanySyncProgressRow
                    {
                        Company = choice.Company,
                        Choice = choice,
                        StatusText = string.IsNullOrWhiteSpace(choice.Company.SavedToken) &&
                                     !choice.Company.TaxCode.Equals(_company.TaxCode, StringComparison.OrdinalIgnoreCase)
                            ? "Chưa có Token GDT (sẽ bỏ qua và ghi log nếu chưa đăng nhập)."
                            : "Đã xử lý 0 / 0 hóa đơn."
                    });
                }
            }
        }

        private void SetAccountDropdownOpen(bool open)
        {
            if (PanelAccountDropdown == null || LblAccountChevron == null) return;
            PanelAccountDropdown.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            LblAccountChevron.Text = open ? "▴" : "▾";
            AccountBoxBorder.BorderBrush = open ? MakeFrozenBrush("#2563EB") : MakeFrozenBrush("#CBD5E1");
            if (open)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtBatchSearch.Focus();
                    TxtBatchSearch.SelectAll();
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

        private void AccountBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Nếu bấm vào nút (x) xóa từng chip thì để sự kiện Click của nút (x) tự xử lý
            if (IsClickInsideNamedButton(e.OriginalSource as DependencyObject, "BtnRemoveChip"))
                return;

            bool isOpen = PanelAccountDropdown.Visibility == Visibility.Visible;
            SetAccountDropdownOpen(!isOpen);
            e.Handled = true;
        }

        private void BtnCloseAccountDropdown_Click(object sender, RoutedEventArgs e) =>
            SetAccountDropdownOpen(false);

        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (PanelAccountDropdown?.Visibility == Visibility.Visible &&
                !IsDescendantOf(e.OriginalSource as DependencyObject, AccountSelectorHost))
            {
                SetAccountDropdownOpen(false);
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

        private void TxtBatchSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtBatchSearch.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                ItemsBatchCompanies.ItemsSource = _batchChoices;
                return;
            }
            string folded = FoldVietnamese(q);
            ItemsBatchCompanies.ItemsSource = _batchChoices.Where(c =>
                c.DisplayLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                FoldVietnamese(c.DisplayLabel).Contains(folded, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void BtnBatchSelectToken_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _batchChoices)
            {
                if (_isSyncRunning && c.IsSelected) continue;
                c.IsSelected = c.HasSavedToken;
            }
            RebuildSelectedAccountViews();
        }

        private void BtnBatchSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _batchChoices) c.IsSelected = true;
            RebuildSelectedAccountViews();
        }

        private void BtnBatchClear_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncRunning) return;
            foreach (var c in _batchChoices) c.IsSelected = false;
            RebuildSelectedAccountViews();
        }

        private void BatchCompanyCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncRunning && (sender as FrameworkElement)?.DataContext is SelectableCompanyChoice choice && !choice.IsSelected)
            {
                // Nếu đang đồng bộ mà bỏ tích 1 công ty thì đánh dấu hủy dòng đó thay vì xóa khỏi bảng đang chạy
                var runningRow = _progressRows.FirstOrDefault(r => r.Company.TaxCode.Equals(choice.Company.TaxCode, StringComparison.OrdinalIgnoreCase));
                if (runningRow != null)
                {
                    choice.IsSelected = true;
                    runningRow.CancelRow();
                    return;
                }
            }
            RebuildSelectedAccountViews();
        }

        private void BtnRemoveChip_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SelectableCompanyChoice choice)
            {
                if (_isSyncRunning)
                {
                    var runningRow = _progressRows.FirstOrDefault(r => r.Company.TaxCode.Equals(choice.Company.TaxCode, StringComparison.OrdinalIgnoreCase));
                    runningRow?.CancelRow();
                }
                else
                {
                    choice.IsSelected = false;
                    RebuildSelectedAccountViews();
                }
            }
            e.Handled = true;
        }

        private void BtnPauseResumeRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is FdiCompanySyncProgressRow row)
                row.TogglePause();
        }

        private void BtnCancelRemoveRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not FdiCompanySyncProgressRow row) return;
            if (_isSyncRunning)
            {
                row.CancelRow();
            }
            else
            {
                row.Choice.IsSelected = false;
                RebuildSelectedAccountViews();
            }
        }

        private void BtnCancelAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncRunning)
            {
                _batchRunCts?.Cancel();
                foreach (var r in _progressRows)
                    r.CancelRow();
                LblStatus.Text = "Đã hủy tiến trình đồng bộ theo yêu cầu.";
            }
            else
            {
                _scheduler?.StopCurrentRun();
                LblStatus.Text = "Đã dừng các tác vụ đồng bộ.";
            }
        }

        private GdtStreamSelection ReadFdiStreamSelection()
        {
            bool includePurchase = RbDirAll.IsChecked == true || RbDirPurchase.IsChecked == true;
            bool includeSold = RbDirAll.IsChecked == true || RbDirSold.IsChecked == true;

            bool includeRegular = RbKindAll.IsChecked == true || RbKindExcludeSco.IsChecked == true;
            bool includeSco = RbKindAll.IsChecked == true || RbKindOnlySco.IsChecked == true;

            return new GdtStreamSelection
            {
                PurchaseRegular = includePurchase && includeRegular,
                PurchaseSco = includePurchase && includeSco,
                SoldRegular = includeSold && includeRegular,
                SoldSco = includeSold && includeSco,
                SyncDepth = FdiSyncDepthConstants.Full
            };
        }

        private async Task LoadCaptchaAsync()
        {
            _captchaRefresh?.Cancel();
            var refresh = new CancellationTokenSource();
            _captchaRefresh = refresh;
            int version = ++_captchaVersion;
            try
            {
                for (int attempt = 1; attempt <= MaxAutomaticCaptchaAttempts; attempt++)
                {
                    if (_closed || refresh.IsCancellationRequested || version != _captchaVersion) return;
                    _captchaKey = "";
                    TxtCaptcha.Clear();
                    CaptchaCanvas.Children.Clear();
                    CaptchaHint.Text = $"Đang tải captcha từ TCT ({attempt}/{MaxAutomaticCaptchaAttempts})...";

                    var (ok, key, svg, msg) = await _gdt.GetCaptchaAsync();
                    if (_closed || refresh.IsCancellationRequested || version != _captchaVersion) return;
                    if (!ok)
                    {
                        CaptchaHint.Text = msg;
                        return;
                    }

                    _captchaKey = key;
                    CaptchaSvgRenderer.Render(svg, CaptchaCanvas);
                    if (CaptchaCanvas.Children.Count == 0)
                    {
                        CaptchaHint.Text = "Captcha không có nét chữ; hãy bấm Đổi mã.";
                        return;
                    }
                    CaptchaHint.Text = "Đang nhận diện captcha...";
                    byte[] image = CaptchaRecognitionService.CapturePng(CaptchaCanvas);
                    string answer;
                    try
                    {
                        answer = await CaptchaRecognitionService.PredictAsync(image);
                    }
                    catch (Exception ex)
                    {
                        if (!_closed && version == _captchaVersion && !refresh.IsCancellationRequested)
                            CaptchaHint.Text = "Không nhận diện được captcha: " + ex.Message;
                        return;
                    }

                    if (_closed || refresh.IsCancellationRequested || version != _captchaVersion) return;
                    if (!string.IsNullOrWhiteSpace(TxtCaptcha.Text))
                    {
                        CaptchaHint.Text = "Đã giữ mã captcha bạn nhập.";
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(answer))
                    {
                        TxtCaptcha.Text = answer;
                        CaptchaHint.Text = "Đã tự điền captcha; bạn có thể sửa trước khi đăng nhập.";
                        return;
                    }

                    string path = CaptchaRecognitionService.SaveNumberedSample(image, null);
                    if (attempt == MaxAutomaticCaptchaAttempts)
                    {
                        CaptchaHint.Text = $"Chưa đọc được sau {attempt} mã; đã lưu ảnh chưa gán nhãn. Bạn có thể nhập mã hoặc bấm Đổi mã.";
                        return;
                    }

                    CaptchaHint.Text = $"Đã lưu {Path.GetFileName(path)}; đang tự đổi mã ({attempt}/{MaxAutomaticCaptchaAttempts})...";
                    await Task.Delay(600, refresh.Token);
                    if (!string.IsNullOrWhiteSpace(TxtCaptcha.Text))
                    {
                        CaptchaHint.Text = "Đã giữ mã captcha bạn nhập.";
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (refresh.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!_closed && version == _captchaVersion && !refresh.IsCancellationRequested)
                    CaptchaHint.Text = "Lỗi tải hoặc lưu captcha: " + ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_captchaRefresh, refresh)) _captchaRefresh = null;
                refresh.Dispose();
            }
        }

        private async void BtnRefreshCaptcha_Click(object sender, RoutedEventArgs e) => await LoadCaptchaAsync();

        private async void BtnDataset_Click(object sender, RoutedEventArgs e)
        {
            _captchaRefresh?.Cancel();
            new CaptchaDatasetWindow { Owner = this }.ShowDialog();
            if (!_closed && string.IsNullOrWhiteSpace(TxtCaptcha.Text))
                await LoadCaptchaAsync();
        }

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtUser.Text) || string.IsNullOrWhiteSpace(TxtPass.Password) || string.IsNullOrWhiteSpace(TxtCaptcha.Text))
            {
                MessageBox.Show("Vui lòng nhập đầy đủ Tên đăng nhập, Mật khẩu và Captcha.");
                return;
            }

            if (string.IsNullOrEmpty(_captchaKey) || CaptchaCanvas.Children.Count == 0)
            {
                MessageBox.Show("Captcha chưa tải xong. Hãy bấm 'Đổi mã' để thử lại.");
                return;
            }

            string answer = TxtCaptcha.Text.Trim();
            byte[]? captchaImage = null;
            try { captchaImage = CaptchaRecognitionService.CapturePng(CaptchaCanvas); }
            catch (InvalidOperationException) { }
            LblStatus.Text = "Đang đăng nhập cổng TCT...";
            var (ok, token, msg) = await _gdt.AuthenticateAsync(TxtUser.Text, TxtPass.Password, _captchaKey, answer);
            if (ok)
            {
                try { CompanyCredentialStore.SavePassword(_company.TaxCode, TxtPass.Password); }
                catch { }
                TxtToken.Text = token;
                _company.SavedToken = token;
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, token);
                if (_scheduler != null)
                    await _scheduler.NotifyAuthRefreshedAsync(_company.TaxCode, token);

                LblLoginExpanderHeader.Text = $"🔑 Đã cấp Token mới thành công cho {_company.DisplayLabel}";
                ExpLoginSection.IsExpanded = false;
                RebuildSelectedAccountViews();

                try
                {
                    if (captchaImage != null)
                        CaptchaRecognitionService.SaveVerifiedSample(captchaImage, answer);
                }
                catch { }
                LblStatus.Text = "Đăng nhập thành công! Bấm 'Đồng bộ' để bắt đầu.";
            }
            else
            {
                LblStatus.Text = "";
                MessageBox.Show(msg + "\n\nNếu cổng TCT chặn WAF 403, hãy bấm 'Mở hoadondientu.gdt.gov.vn' rồi dán JWT Token vào ô bên dưới.",
                    "Thông báo đăng nhập", MessageBoxButton.OK, MessageBoxImage.Warning);
                await LoadCaptchaAsync();
            }
        }

        private void BtnOpenPortal_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo("https://hoadondientu.gdt.gov.vn") { UseShellExecute = true });
        }

        private void BtnCopyF12_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText("copy(localStorage.getItem('access_token') || localStorage.getItem('jwt') || localStorage.getItem('token') || ''); console.log('Da copy JWT Token!');");
            MessageBox.Show("Đã copy lệnh! Đăng nhập trên trình duyệt -> F12 -> Console -> Dán & Enter -> Quay lại dán Token.");
        }

        private GdtPortalClient CreateIsolatedCompanyGdtClient(out HttpClient mainHttp, out HttpClient scoHttp)
        {
            var mainHandler = new HttpClientHandler
            {
                UseCookies = true,
                AutomaticDecompression = DecompressionMethods.All,
                MaxConnectionsPerServer = 16
            };
            var scoHandler = new HttpClientHandler
            {
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
                MaxConnectionsPerServer = 8
            };
            mainHttp = new HttpClient(mainHandler);
            scoHttp = new HttpClient(scoHandler);

            return new GdtPortalClient(
                mainHttp,
                new XmlInvoiceParser(),
                async svg =>
                {
                    byte[] image = await Dispatcher.InvokeAsync(() =>
                    {
                        var canvas = new Canvas();
                        CaptchaSvgRenderer.Render(svg, canvas);
                        return CaptchaRecognitionService.CapturePng(canvas);
                    });
                    return await CaptchaRecognitionService.PredictScoAsync(image);
                },
                scoHttp);
        }

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncRunning) return;

            var from = (DpFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1)).Date;
            var to = (DpTo.SelectedDate ?? DateTime.Today).Date;
            if (from > to || to > DateTime.Today)
            {
                MessageBox.Show("Khoảng thời gian không hợp lệ (Từ ngày phải nhỏ hơn hoặc bằng Đến ngày và không vượt quá hôm nay).",
                    "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_progressRows.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất một tài khoản công ty cần đồng bộ.",
                    "Chưa chọn tài khoản", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Nếu người dùng vừa dán JWT Token mới cho công ty đang chọn thì lưu lại ngay
            string typedToken = TxtToken.Text.Trim();
            if (typedToken.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                typedToken = typedToken[7..].Trim();
            if (!string.IsNullOrWhiteSpace(typedToken) && typedToken != (_company.SavedToken ?? ""))
            {
                _company.SavedToken = typedToken;
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, typedToken);
            }

            var selection = ReadFdiStreamSelection();

            // Nếu mở từ nút "Khởi tạo Cty mới" cho 1 công ty thì đẩy vào luồng Onboarding Mới trước - Cũ sau
            if (_startInOnboardingMode && _progressRows.Count == 1 && _scheduler != null)
            {
                string singleToken = !string.IsNullOrWhiteSpace(typedToken) ? typedToken : (_progressRows[0].Company.SavedToken ?? "");
                if (string.IsNullOrWhiteSpace(singleToken))
                {
                    ExpLoginSection.IsExpanded = true;
                    MessageBox.Show("Vui lòng đăng nhập hoặc dán Token GDT cho công ty trước khi khởi tạo.",
                        "Chưa có Token", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _scheduler.TriggerOnboarding(_progressRows[0].Company.TaxCode, singleToken, "CURRENT_YEAR", from, selection, 7, true, true);
                OnboardingDispatched = true;
                BackgroundSyncDispatched?.Invoke(from, to);
                Close();
                return;
            }

            int maxParallel = int.TryParse((CbParallelism.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int mp)
                ? Math.Clamp(mp, 1, 10)
                : 5;
            SaveSelectionPreferences();

            // Nếu chỉ chọn 1 công ty mà chưa có Token thì mở ngay khung đăng nhập mà không cần tạo luồng
            if (_progressRows.Count == 1)
            {
                var onlyRow = _progressRows[0];
                string? onlyToken = onlyRow.Company.TaxCode.Equals(_company.TaxCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(typedToken)
                    ? typedToken
                    : onlyRow.Company.SavedToken;
                if (string.IsNullOrWhiteSpace(onlyToken) && CompanyCredentialStore.HasEInvoiceAccount(onlyRow.Company))
                {
                    ExpLoginSection.IsExpanded = true;
                    onlyRow.SetSkipped("Chưa có Token GDT — vui lòng đăng nhập ở khung trên rồi bấm Đồng bộ.");
                    return;
                }
            }

            _isSyncRunning = true;
            BtnStart.IsEnabled = false;
            _batchRunCts?.Dispose();
            _batchRunCts = new CancellationTokenSource();
            var masterToken = _batchRunCts.Token;

            foreach (var r in _progressRows)
                r.ResetForNewRun();

            int activeWorkers = 0;
            int completedCompanies = 0;
            int skippedCompanies = 0;
            int failedCompanies = 0;

            void RefreshAggregateStatus()
            {
                if (_closed) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closed || masterToken.IsCancellationRequested) return;
                    int total = _progressRows.Count;
                    int done = Volatile.Read(ref completedCompanies) + Volatile.Read(ref skippedCompanies) + Volatile.Read(ref failedCompanies);
                    int running = Volatile.Read(ref activeWorkers);
                    LblStatus.Text = running > 0
                        ? $"⚡ Đang chạy đồng thời {running} công ty · Đã xong {done}/{total} công ty..."
                        : $"Đang chuẩn bị hàng đợi ({done}/{total})...";
                }));
            }

            using var concurrencyGate = new SemaphoreSlim(maxParallel, maxParallel);
            var launchedMsts = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            var runningTasks = new ConcurrentBag<Task>();

            void TryLaunchRow(FdiCompanySyncProgressRow row)
            {
                if (launchedMsts.TryAdd(row.Company.TaxCode, 1))
                    runningTasks.Add(RunSingleCompanyRowAsync(row));
            }

            async Task RunSingleCompanyRowAsync(FdiCompanySyncProgressRow row)
            {
                bool acquired = false;
                try
                {
                    await concurrencyGate.WaitAsync(masterToken);
                    acquired = true;

                    if (row.IsCancelled || masterToken.IsCancellationRequested) return;

                    Interlocked.Increment(ref activeWorkers);
                    RefreshAggregateStatus();

                    string taxCode = row.Company.TaxCode;
                    await row.WaitWhilePausedAsync(masterToken);

                    string? token = taxCode.Equals(_company.TaxCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(typedToken)
                        ? typedToken
                        : row.Company.SavedToken;

                    // Công ty chưa có tài khoản hoặc chưa có Token -> bỏ qua và ghi log ngay lập tức
                    if (!CompanyCredentialStore.HasEInvoiceAccount(row.Company) && string.IsNullOrWhiteSpace(token))
                    {
                        Interlocked.Increment(ref skippedCompanies);
                        await Dispatcher.InvokeAsync(() => row.SetSkipped("Bỏ qua: Chưa khai báo tài khoản HĐĐT (đã ghi log)."));
                        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            DateFrom = from,
                            DateTo = to,
                            CompanyTaxCode = taxCode,
                            TotalDocument = 0,
                            SyncedDocument = 0,
                            Status = "SKIPPED",
                            DocumentTye = "AUTO_SCHEDULE",
                            Type = "HDDT",
                            Description = $"[Đồng bộ hóa đơn] Bỏ qua {row.Company.DisplayLabel}: Chưa khai báo tài khoản HĐĐT."
                        });
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(token))
                    {
                        Interlocked.Increment(ref skippedCompanies);
                        await Dispatcher.InvokeAsync(() => row.SetSkipped("Bỏ qua: Chưa có phiên Token GDT (đã ghi log)."));
                        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            DateFrom = from,
                            DateTo = to,
                            CompanyTaxCode = taxCode,
                            TotalDocument = 0,
                            SyncedDocument = 0,
                            Status = "SKIPPED",
                            DocumentTye = "AUTO_SCHEDULE",
                            Type = "HDDT",
                            Description = $"[Đồng bộ nhiều Cty] Bỏ qua {row.Company.DisplayLabel}: Chưa có phiên Token GDT."
                        });
                        return;
                    }

                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(masterToken, row.RowCts.Token);
                    var linkedCt = linkedCts.Token;

                    // Mỗi công ty chạy trên một cặp HttpClient & CookieContainer độc lập 100%
                    var companyGdt = CreateIsolatedCompanyGdtClient(out var mainHttp, out var scoHttp);
                    using var _m = mainHttp;
                    using var _s = scoHttp;
                    using var abortHttpReg = linkedCt.Register(() =>
                    {
                        try { mainHttp.Dispose(); } catch { }
                        try { scoHttp.Dispose(); } catch { }
                    });

                    try
                    {
                        await Dispatcher.InvokeAsync(() => row.SetRunning("Đang kết nối và tra cứu danh sách hóa đơn..."));
                        string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", taxCode);
                        var alreadyComplete = await WpfSyncSchedulerEngine.BuildAlreadyCompleteInvoiceKeysAsync(
                            _repo, taxCode, selection, from, to);

                        IProgress<string> progress = await Dispatcher.InvokeAsync<IProgress<string>>(() =>
                            new Progress<string>(msg =>
                            {
                                if (row.IsCancelled || row.IsPaused) return;
                                var mInv = FractionInvoiceRegex.Matches(msg).LastOrDefault();
                                var mAny = mInv ?? FractionAnyRegex.Matches(msg).LastOrDefault();
                                if (mAny is { Success: true } &&
                                    int.TryParse(mAny.Groups[1].Value, out int doneCount) &&
                                    int.TryParse(mAny.Groups[2].Value, out int totalCount) &&
                                    totalCount > 0)
                                {
                                    double pct = doneCount * 100.0 / totalCount;
                                    row.SetRunning(mInv != null
                                        ? $"Đã xử lý {doneCount:N0} / {totalCount:N0} hóa đơn ({msg})"
                                        : msg, pct);
                                }
                                else
                                {
                                    row.SetRunning(msg);
                                }
                            }));

                        await row.WaitWhilePausedAsync(linkedCt);

                        var detailed = await Task.Run(() => companyGdt.FetchInvoicesByStreamsAsync(
                            token,
                            taxCode,
                            from,
                            to,
                            selection,
                            true,
                            true,
                            storageDir,
                            alreadyComplete,
                            progress), linkedCt);

                        linkedCt.ThrowIfCancellationRequested();
                        await row.WaitWhilePausedAsync(linkedCt);

                        var (inserted, updated) = await _repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);
                        bool hasEndpointError = detailed.Warnings.Any(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));

                        if (_repo is ISyncScheduleRepository schedRepo && detailed.StreamOutcomes.Count > 0)
                        {
                            var covBatch = detailed.StreamOutcomes.Select(o => new SyncCoverageEntry
                            {
                                CompanyTaxCode = taxCode,
                                Stream = o.Stream,
                                DateFrom = from,
                                DateTo = to,
                                SyncDepth = FdiSyncDepthConstants.Full,
                                Status = o.Succeeded ? "COMPLETED" : (o.FetchedCount > 0 ? "PARTIAL" : "FAILED"),
                                FetchedCount = o.FetchedCount,
                                ErrorMessage = o.ErrorMessage
                            }).ToList();
                            await schedRepo.UpsertCoverageBatchAsync(covBatch);
                        }

                        if ((selection.PurchaseRegular || selection.PurchaseSco) && detailed.Invoices.Count > 0)
                            await _repo.ExtractSuppliersFromInvoicesAsync(taxCode, from, to);

                        string docType = selection.SoldRegular || selection.SoldSco ? "SOLD_INVOICE" : "PURCHASE_INVOICE";
                        string streamNames = string.Join(", ", selection.EnabledStreams().Select(FdiSyncStreamConstants.DisplayName));
                        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            DateFrom = from,
                            DateTo = to,
                            CompanyTaxCode = taxCode,
                            TotalDocument = detailed.Invoices.Count,
                            SyncedDocument = inserted + updated,
                            Status = hasEndpointError ? "ERROR" : "COMPLETED",
                            DocumentTye = docType,
                            Type = "HDDT",
                            Description = $"[{streamNames}] {detailed.Invoices.Count} HĐ ({inserted} mới, {updated} cập nhật)."
                        });

                        if (detailed.AnyAuthFailure)
                        {
                            Interlocked.Increment(ref failedCompanies);
                            await Dispatcher.InvokeAsync(() => row.SetFailed("Token GDT đã hết hạn (HTTP 401) — cần đăng nhập lại."));
                        }
                        else
                        {
                            Interlocked.Increment(ref completedCompanies);
                            await Dispatcher.InvokeAsync(() => row.SetCompleted(detailed.Invoices.Count, inserted, updated, hasEndpointError));
                        }

                        SyncCompleted = true;
                        SyncedFrom = from;
                        SyncedTo = to;
                        await Dispatcher.InvokeAsync(() => BackgroundSyncDispatched?.Invoke(from, to));
                    }
                    catch (Exception ex) when (row.IsCancelled || linkedCt.IsCancellationRequested || ex is ObjectDisposedException or OperationCanceledException)
                    {
                        if (masterToken.IsCancellationRequested) throw new OperationCanceledException(masterToken);
                        // Chỉ hủy riêng 1 dòng công ty -> các công ty đang chạy song song khác không bị ảnh hưởng
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failedCompanies);
                        await Dispatcher.InvokeAsync(() => row.SetFailed("Lỗi: " + ex.Message));
                        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            DateFrom = from,
                            DateTo = to,
                            CompanyTaxCode = taxCode,
                            TotalDocument = 0,
                            SyncedDocument = 0,
                            Status = "ERROR",
                            DocumentTye = "PURCHASE_INVOICE",
                            Type = "HDDT",
                            Description = ex.Message
                        });
                    }
                }
                finally
                {
                    if (acquired)
                    {
                        Interlocked.Decrement(ref activeWorkers);
                        concurrencyGate.Release();
                        RefreshAggregateStatus();
                    }
                }
            }

            _enqueueLiveRow = TryLaunchRow;
            try
            {
                foreach (var row in _progressRows.ToList())
                    TryLaunchRow(row);

                while (true)
                {
                    var snapshot = runningTasks.ToArray();
                    if (snapshot.Length == 0) break;
                    await Task.WhenAll(snapshot);
                    if (runningTasks.Count == snapshot.Length) break;
                }

                if (!masterToken.IsCancellationRequested)
                {
                    LblStatus.Text = skippedCompanies > 0
                        ? $"Hoàn tất song song {completedCompanies}/{_progressRows.Count} công ty (bỏ qua & ghi log {skippedCompanies} Cty chưa có TK/Token)."
                        : $"Hoàn tất đồng bộ song song {completedCompanies}/{_progressRows.Count} công ty!";
                }
            }
            catch (OperationCanceledException)
            {
                LblStatus.Text = "Đã dừng đồng bộ tất cả công ty theo yêu cầu.";
            }
            finally
            {
                _enqueueLiveRow = null;
                _isSyncRunning = false;
                if (!_closed)
                    BtnStart.IsEnabled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
