using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class TaxSyncWindow : Window
    {
        public const string AllDocType = "ALL";
        private const int MaxCaptchaAttempts = 6;
        private static readonly TimeSpan DvcRetryDelay = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan TaxRetryDelay = TimeSpan.FromSeconds(2);

        private readonly CompanyAccountEntity _company;
        private readonly IEInvoiceRepository _einvoiceRepo;
        private readonly ITaxDocumentRepository _taxRepo;
        private readonly TaxPortalSessionStore _sessions;
        private readonly WpfSyncSchedulerEngine? _scheduler;
        private readonly DichVuCongPortalClient _dvcClient = new();
        private readonly ThueDienTuPortalClient _tdtClient = new();

        private TaxPortalSession? _dvcSession;
        private TaxPortalSession? _tdtSession;
        private byte[]? _dvcCaptchaBytes;
        private byte[]? _tdtCaptchaBytes;
        private int _dvcReqVersion;
        private int _tdtReqVersion;
        private bool _dvcRecognizing;
        private bool _tdtRecognizing;
        private bool _initializing;
        private bool _busy;

        public bool SyncCompleted { get; private set; }
        public bool BackgroundDispatched { get; private set; }
        public DateTime? SyncedFrom { get; private set; }
        public DateTime? SyncedTo { get; private set; }
        public string SyncedDocumentType { get; private set; } = AllDocType;
        public event Action<DateTime?, DateTime?, string>? BackgroundSyncDispatched;

        public TaxSyncWindow(
            CompanyAccountEntity company,
            IEInvoiceRepository einvoiceRepo,
            ITaxDocumentRepository taxRepo,
            TaxPortalSessionStore sessions,
            string? initialDocType = AllDocType,
            WpfSyncSchedulerEngine? scheduler = null)
        {
            _initializing = true;
            InitializeComponent();
            _company = company;
            _einvoiceRepo = einvoiceRepo;
            _taxRepo = taxRepo;
            _sessions = sessions;
            _scheduler = scheduler;

            LblCompanySub.Text = string.IsNullOrWhiteSpace(company.CompanyName)
                ? $"Mã số thuế: {company.TaxCode}"
                : $"{company.TaxCode} — {company.CompanyName}";

            DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
            TxtPass.Password = !string.IsNullOrEmpty(CompanyCredentialStore.GetTdtPassword(company.TaxCode))
                ? CompanyCredentialStore.GetTdtPassword(company.TaxCode)
                : (company.TdtPassword ?? "");

            if (string.Equals(company.CompanyType, "CN", StringComparison.OrdinalIgnoreCase))
                CbAccountType.SelectedIndex = 1;

            string targetDoc = string.IsNullOrWhiteSpace(initialDocType) ? AllDocType : initialDocType;
            for (int i = 0; i < CbDocumentType.Items.Count; i++)
            {
                if (CbDocumentType.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), targetDoc, StringComparison.OrdinalIgnoreCase))
                {
                    CbDocumentType.SelectedIndex = i;
                    break;
                }
            }

            InitSharedUsername();
            UpdatePortalLayout();
            _initializing = false;

            Loaded += async (_, _) =>
            {
                _ = CaptchaRecognitionService.WarmUpAsync();
                Task historyTask = LoadTaxHistoryAsync();
                await PrepareRequiredPortalsAsync(forceNew: false);
                await historyTask;
            };
            Closed += (_, _) =>
            {
                ++_dvcReqVersion;
                ++_tdtReqVersion;
            };
        }

        private string SelectedDocType =>
            (CbDocumentType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? AllDocType;

        private string SelectedAccountType =>
            (CbAccountType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "DN";

        private bool NeedsDvc =>
            SelectedDocType is AllDocType or TaxSyncDocumentTypeConstants.ToKhaiDichVuCong;

        private bool NeedsTdt =>
            SelectedDocType is AllDocType or TaxSyncDocumentTypeConstants.ToKhaiThueDienTu or TaxSyncDocumentTypeConstants.GiayNopTien;

        private string TdtPortalKind =>
            SelectedAccountType == "CN" && SelectedDocType != TaxSyncDocumentTypeConstants.GiayNopTien
                ? TaxPortalKindConstants.CaNhan
                : TaxPortalKindConstants.ThueDienTu;

        private void InitSharedUsername()
        {
            string baseMst = _company.TaxCode.Trim();
            string saved = !string.IsNullOrWhiteSpace(_company.TdtUsername)
                ? _company.TdtUsername.Trim()
                : CompanyCredentialStore.GetPortalUsername(baseMst, "TDT");

            if (!string.IsNullOrWhiteSpace(saved))
            {
                TxtUser.Text = SelectedAccountType == "DN" && saved.Equals(baseMst, StringComparison.OrdinalIgnoreCase)
                    ? $"{baseMst}-ql"
                    : saved;
            }
            else
            {
                TxtUser.Text = SelectedAccountType == "DN" ? $"{baseMst}-ql" : baseMst;
            }
        }

        private void ApplySmartUsernameOnTypeChange()
        {
            string baseMst = _company.TaxCode.Trim();
            string cur = TxtUser.Text.Trim();
            if (SelectedAccountType == "DN" && (string.IsNullOrWhiteSpace(cur) || cur.Equals(baseMst, StringComparison.OrdinalIgnoreCase)))
                TxtUser.Text = $"{baseMst}-ql";
            else if (SelectedAccountType == "CN" && cur.Equals($"{baseMst}-ql", StringComparison.OrdinalIgnoreCase))
                TxtUser.Text = baseMst;
        }

        private void UpdatePortalLayout()
        {
            string acc = SelectedAccountType;
            string roleText = acc == "CN" ? "Hộ kinh doanh / Cá nhân" : "Doanh nghiệp";
            Title = $"Đồng bộ dữ liệu thuế điện tử cho {roleText}";
            LblDialogTitle.Text = $"Đồng bộ dữ liệu thuế điện tử ({roleText})";

            bool dvc = NeedsDvc;
            bool tdt = NeedsTdt;
            CardDvc.Visibility = dvc ? Visibility.Visible : Visibility.Collapsed;
            CardTdt.Visibility = tdt ? Visibility.Visible : Visibility.Collapsed;
            CardDvc.Margin = dvc && tdt ? new Thickness(0, 0, 6, 0) : new Thickness(0);
            CardTdt.Margin = dvc && tdt ? new Thickness(6, 0, 0, 0) : new Thickness(0);
            GridPortals.Columns = dvc && tdt ? 2 : 1;

            LblTdtCardTitle.Text = TdtPortalKind == TaxPortalKindConstants.CaNhan
                ? "Cổng Thuế cá nhân (canhan.gdt.gov.vn)"
                : "Cổng Thuế điện tử (thuedientu.gdt.gov.vn)";

            UpdateOverallAndSyncButtonState();
        }

        private async void PortalSelector_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || !IsLoaded) return;
            ApplySmartUsernameOnTypeChange();
            UpdatePortalLayout();
            await PrepareRequiredPortalsAsync(forceNew: false);
        }

        private void AuthInput_Changed(object sender, TextChangedEventArgs e)
        {
            if (_initializing) return;
            UpdateOverallAndSyncButtonState();
        }

        private void TxtPass_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            UpdateOverallAndSyncButtonState();
        }

        private Task PrepareRequiredPortalsAsync(bool forceNew)
        {
            var tasks = new List<Task>(2);
            if (NeedsDvc) tasks.Add(PrepareDvcSessionAsync(forceNew));
            if (NeedsTdt) tasks.Add(PrepareTdtSessionAsync(forceNew));
            return Task.WhenAll(tasks);
        }

        // ==================== PREPARE DVC CAPTCHA ====================

        private async Task PrepareDvcSessionAsync(bool forceNewCaptcha, int retryCount = 0)
        {
            int reqVer = ++_dvcReqVersion;
            if (!forceNewCaptcha)
            {
                var existing = _sessions.FindLatestAuthenticated(_company.TaxCode, TaxPortalKindConstants.DichVuCong);
                if (existing != null)
                {
                    _dvcSession = existing;
                    _dvcRecognizing = false;
                    SetDvcState(true, $"Đã kết nối ({existing.Username})");
                    return;
                }
            }

            _dvcRecognizing = true;
            SetDvcState(false, "Đang tải mã...");
            ImgCaptchaDvc.Source = null;
            _dvcCaptchaBytes = null;
            TxtCaptchaDvc.Clear();

            try
            {
                if (!forceNewCaptcha || _dvcSession == null)
                    _dvcSession = _sessions.Create(TaxPortalKindConstants.DichVuCong);
                var session = _dvcSession!;

                var res = forceNewCaptcha && session.CsrfToken.Length > 0
                    ? await _dvcClient.RefreshCaptchaAsync(session)
                    : await _dvcClient.InitSessionAsync(session);

                if (reqVer != _dvcReqVersion || !NeedsDvc) return;

                if (res.Success && !string.IsNullOrWhiteSpace(res.CaptchaBase64))
                {
                    byte[] bytes = DecodeBase64Bytes(res.CaptchaBase64);
                    ImgCaptchaDvc.Source = DecodeBase64Image(bytes);
                    _dvcCaptchaBytes = bytes;
                    SetDvcState(false, "Đang nhận diện mã...");

                    try
                    {
                        string answer = await CaptchaRecognitionService.PredictDvcAsync(bytes);
                        if (reqVer != _dvcReqVersion || !NeedsDvc) return;
                        if (!string.IsNullOrWhiteSpace(TxtCaptchaDvc.Text))
                        {
                            _dvcRecognizing = false;
                            SetDvcState(false, "Đã sẵn sàng");
                        }
                        else if (!string.IsNullOrWhiteSpace(answer))
                        {
                            _dvcRecognizing = false;
                            TxtCaptchaDvc.Text = answer;
                            SetDvcState(false, "✓ Đã nhận diện mã");
                        }
                        else
                        {
                            CaptchaRecognitionService.SaveDvcSample(bytes);
                            if (retryCount + 1 >= MaxCaptchaAttempts)
                            {
                                _dvcRecognizing = false;
                                SetDvcState(false, "Nhập mã bên dưới");
                                return;
                            }
                            SetDvcState(false, $"Đổi mã ({retryCount + 1}/{MaxCaptchaAttempts})...");
                            await Task.Delay(DvcRetryDelay);
                            if (reqVer != _dvcReqVersion || !NeedsDvc || !IsLoaded || !string.IsNullOrWhiteSpace(TxtCaptchaDvc.Text))
                            {
                                _dvcRecognizing = false;
                                UpdateOverallAndSyncButtonState();
                                return;
                            }
                            await PrepareDvcSessionAsync(forceNewCaptcha: true, retryCount: retryCount + 1);
                        }
                    }
                    catch
                    {
                        if (reqVer != _dvcReqVersion) return;
                        _dvcRecognizing = false;
                        SetDvcState(false, "Nhập mã bên dưới");
                    }
                }
                else
                {
                    _dvcRecognizing = false;
                    SetDvcState(false, "Lỗi tải mã");
                    if (!string.IsNullOrWhiteSpace(res.Message)) ShowError(res.Message);
                }
            }
            catch (Exception ex)
            {
                if (reqVer != _dvcReqVersion) return;
                _dvcRecognizing = false;
                SetDvcState(false, "Lỗi kết nối");
                ShowError("Lỗi kết nối Dịch vụ công: " + ex.Message);
            }
        }

        // ==================== PREPARE TDT CAPTCHA ====================

        private async Task PrepareTdtSessionAsync(bool forceNewCaptcha, int retryCount = 0)
        {
            int reqVer = ++_tdtReqVersion;
            string portal = TdtPortalKind;

            if (!forceNewCaptcha)
            {
                var existing = _sessions.FindLatestAuthenticated(_company.TaxCode, portal);
                if (existing != null)
                {
                    _tdtSession = existing;
                    _tdtRecognizing = false;
                    SetTdtState(true, $"Đã kết nối ({existing.Username})");
                    return;
                }
            }

            _tdtRecognizing = true;
            SetTdtState(false, "Đang tải mã...");
            ImgCaptchaTdt.Source = null;
            _tdtCaptchaBytes = null;
            TxtCaptchaTdt.Clear();

            try
            {
                if (!forceNewCaptcha || _tdtSession == null || !_tdtSession.Portal.Equals(portal, StringComparison.OrdinalIgnoreCase))
                    _tdtSession = _sessions.Create(portal);
                var session = _tdtSession!;

                TaxPortalCaptchaResult res = portal == TaxPortalKindConstants.CaNhan
                    ? (forceNewCaptcha && session.DseSessionId.Length > 0
                        ? await _tdtClient.RefreshPersonalCaptchaAsync(session)
                        : await _tdtClient.InitPersonalAsync(session))
                    : (forceNewCaptcha && session.DseSessionId.Length > 0
                        ? await _tdtClient.RefreshEnterpriseCaptchaAsync(session)
                        : await _tdtClient.InitEnterpriseAsync(session));

                if (reqVer != _tdtReqVersion || !NeedsTdt || portal != TdtPortalKind) return;

                if (res.Success && !string.IsNullOrWhiteSpace(res.CaptchaBase64))
                {
                    byte[] bytes = DecodeBase64Bytes(res.CaptchaBase64);
                    ImgCaptchaTdt.Source = DecodeBase64Image(bytes);
                    _tdtCaptchaBytes = bytes;
                    SetTdtState(false, "Đang nhận diện mã...");

                    try
                    {
                        string profile = portal == TaxPortalKindConstants.CaNhan ? "canhan" : "thuedientu";
                        string answer = await CaptchaRecognitionService.PredictTaxPortalAsync(bytes, profile);
                        if (reqVer != _tdtReqVersion || !NeedsTdt || portal != TdtPortalKind) return;
                        if (!string.IsNullOrWhiteSpace(TxtCaptchaTdt.Text))
                        {
                            _tdtRecognizing = false;
                            SetTdtState(false, "Đã sẵn sàng");
                        }
                        else if (!string.IsNullOrWhiteSpace(answer))
                        {
                            _tdtRecognizing = false;
                            TxtCaptchaTdt.Text = answer;
                            SetTdtState(false, "✓ Đã nhận diện mã");
                        }
                        else
                        {
                            CaptchaRecognitionService.SaveTaxPortalSample(bytes, profile);
                            if (retryCount + 1 >= MaxCaptchaAttempts)
                            {
                                _tdtRecognizing = false;
                                SetTdtState(false, "Nhập mã bên dưới");
                                return;
                            }
                            SetTdtState(false, $"Đổi mã ({retryCount + 1}/{MaxCaptchaAttempts})...");
                            await Task.Delay(TaxRetryDelay);
                            if (reqVer != _tdtReqVersion || !NeedsTdt || portal != TdtPortalKind || !IsLoaded || !string.IsNullOrWhiteSpace(TxtCaptchaTdt.Text))
                            {
                                _tdtRecognizing = false;
                                UpdateOverallAndSyncButtonState();
                                return;
                            }
                            await PrepareTdtSessionAsync(forceNewCaptcha: true, retryCount: retryCount + 1);
                        }
                    }
                    catch
                    {
                        if (reqVer != _tdtReqVersion) return;
                        _tdtRecognizing = false;
                        SetTdtState(false, "Nhập mã bên dưới");
                    }
                }
                else
                {
                    _tdtRecognizing = false;
                    SetTdtState(false, "Lỗi tải mã");
                    if (!string.IsNullOrWhiteSpace(res.Message)) ShowError(res.Message);
                }
            }
            catch (Exception ex)
            {
                if (reqVer != _tdtReqVersion) return;
                _tdtRecognizing = false;
                SetTdtState(false, "Lỗi kết nối");
                ShowError("Lỗi kết nối Thuế điện tử: " + ex.Message);
            }
        }

        // ==================== AUTO LOGIN ON SYNC ====================

        private async Task<(bool Ok, string? Error)> AutoLoginDvcAsync(string sharedUser, string sharedPass)
        {
            if (_dvcSession is { IsAuthenticated: true })
            {
                _dvcSession.Touch();
                return (true, null);
            }

            string cap = TxtCaptchaDvc.Text.Trim();
            if (string.IsNullOrWhiteSpace(cap) || _dvcSession == null)
            {
                await PrepareDvcSessionAsync(forceNewCaptcha: true);
                return (false, "Dịch vụ công: Vui lòng chờ nhận diện mã xác thực mới rồi bấm Đồng bộ lại.");
            }

            var loginRes = await _dvcClient.LoginAsync(_dvcSession, sharedUser, sharedPass, SelectedAccountType, cap);
            if (!loginRes.Success)
            {
                if (loginRes.CaptchaWrong)
                    await PrepareDvcSessionAsync(forceNewCaptcha: true);
                return (false, "Dịch vụ công: " + loginRes.Message);
            }

            ++_dvcReqVersion;
            _dvcRecognizing = false;
            if (_dvcCaptchaBytes != null)
            {
                try { CaptchaRecognitionService.SaveDvcSample(_dvcCaptchaBytes, cap); }
                catch { /* non-fatal */ }
            }

            _dvcSession.CompanyTaxCode = _company.TaxCode;
            _dvcSession.Touch();
            SetDvcState(true, $"Đã kết nối ({sharedUser})");
            return (true, null);
        }

        private async Task<(bool Ok, string? Error)> AutoLoginTdtAsync(string sharedUser, string sharedPass)
        {
            string portal = TdtPortalKind;
            if (_tdtSession is { IsAuthenticated: true } && _tdtSession.Portal.Equals(portal, StringComparison.OrdinalIgnoreCase))
            {
                _tdtSession.Touch();
                return (true, null);
            }

            string cap = TxtCaptchaTdt.Text.Trim();
            if (string.IsNullOrWhiteSpace(cap) || _tdtSession == null || !_tdtSession.Portal.Equals(portal, StringComparison.OrdinalIgnoreCase))
            {
                await PrepareTdtSessionAsync(forceNewCaptcha: true);
                return (false, "Thuế điện tử: Vui lòng chờ nhận diện mã xác thực mới rồi bấm Đồng bộ lại.");
            }

            var loginRes = portal == TaxPortalKindConstants.CaNhan
                ? await _tdtClient.LoginPersonalAsync(_tdtSession, sharedUser, sharedPass, cap)
                : await _tdtClient.LoginEnterpriseAsync(_tdtSession, sharedUser, sharedPass, cap);

            if (!loginRes.Success)
            {
                if (loginRes.CaptchaWrong)
                    await PrepareTdtSessionAsync(forceNewCaptcha: true);
                return (false, "Thuế điện tử: " + loginRes.Message);
            }

            ++_tdtReqVersion;
            _tdtRecognizing = false;
            if (_tdtCaptchaBytes != null)
            {
                try
                {
                    CaptchaRecognitionService.SaveTaxPortalSample(_tdtCaptchaBytes,
                        portal == TaxPortalKindConstants.CaNhan ? "canhan" : "thuedientu", cap);
                }
                catch { /* non-fatal */ }
            }

            _tdtSession.CompanyTaxCode = _company.TaxCode;
            _tdtSession.Touch();
            SetTdtState(true, $"Đã kết nối ({sharedUser})");
            return (true, null);
        }

        private async Task PersistSharedAccountAsync(string sharedUser, string sharedPass)
        {
            CompanyCredentialStore.SaveTdtPassword(_company.TaxCode, sharedPass);
            CompanyCredentialStore.SavePortalUsername(_company.TaxCode, "TDT", sharedUser);
            CompanyCredentialStore.SavePortalUsername(_company.TaxCode, "DVC", sharedUser);

            await _einvoiceRepo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                Id = _company.Id,
                TaxCode = _company.TaxCode,
                CompanyName = _company.CompanyName,
                GdtUsername = _company.GdtUsername,
                TdtUsername = sharedUser,
                CompanyType = SelectedAccountType,
                SavedToken = _company.SavedToken,
                TokenUpdatedAt = _company.TokenUpdatedAt,
                DefaultExportFolder = _company.DefaultExportFolder
            });
            _company.TdtUsername = sharedUser;
            _company.CompanyType = SelectedAccountType;
        }

        // ==================== PARALLEL MULTI-TAB SYNC ====================

        private async void BtnSync_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (DpFrom.SelectedDate == null || DpTo.SelectedDate == null || DpFrom.SelectedDate > DpTo.SelectedDate)
            {
                ShowError("Khoảng ngày Từ - Đến không hợp lệ.");
                return;
            }
            if (DpTo.SelectedDate.Value.Date > DateTime.Today)
            {
                ShowError("Đến ngày không được lớn hơn ngày hiện tại.");
                return;
            }

            string sharedUser = TxtUser.Text.Trim();
            string sharedPass = TxtPass.Password;
            if (string.IsNullOrWhiteSpace(sharedUser) || string.IsNullOrEmpty(sharedPass))
            {
                ShowError("Vui lòng kiểm tra Tên đăng nhập và Mật khẩu cổng thuế.");
                return;
            }

            SetBusy(true);
            HideError();
            PanelProgress.Visibility = Visibility.Visible;
            PbSync.IsIndeterminate = true;

            bool runDvc = SelectedDocType is AllDocType or TaxSyncDocumentTypeConstants.ToKhaiDichVuCong;
            bool runTdtTk = SelectedDocType is AllDocType or TaxSyncDocumentTypeConstants.ToKhaiThueDienTu;
            bool runGnt = SelectedDocType == TaxSyncDocumentTypeConstants.GiayNopTien
                || (SelectedDocType == AllDocType && SelectedAccountType == "DN");

            LblLaneDvc.Text = runDvc ? "Đang tự động đăng nhập..." : "Bỏ qua";
            LblLaneTdt.Text = runTdtTk ? "Đang tự động đăng nhập..." : "Bỏ qua";
            LblLaneGnt.Text = runGnt ? "Chờ phiên Thuế điện tử..." : "Bỏ qua";

            try
            {
                // 1) Tự động đăng nhập song song vào các cổng cần thiết bằng tài khoản dùng chung
                Task<(bool Ok, string? Error)> dvcLoginTask = NeedsDvc
                    ? AutoLoginDvcAsync(sharedUser, sharedPass)
                    : Task.FromResult<(bool, string?)>((true, null));
                Task<(bool Ok, string? Error)> tdtLoginTask = NeedsTdt
                    ? AutoLoginTdtAsync(sharedUser, sharedPass)
                    : Task.FromResult<(bool, string?)>((true, null));

                await Task.WhenAll(dvcLoginTask, tdtLoginTask);

                var loginErrors = new List<string>();
                if (!dvcLoginTask.Result.Ok && !string.IsNullOrWhiteSpace(dvcLoginTask.Result.Error))
                {
                    LblLaneDvc.Text = "Chờ nhận diện lại Captcha...";
                    loginErrors.Add(dvcLoginTask.Result.Error!);
                }
                if (!tdtLoginTask.Result.Ok && !string.IsNullOrWhiteSpace(tdtLoginTask.Result.Error))
                {
                    if (runTdtTk) LblLaneTdt.Text = "Chờ nhận diện lại Captcha...";
                    if (runGnt) LblLaneGnt.Text = "Chờ nhận diện lại Captcha...";
                    loginErrors.Add(tdtLoginTask.Result.Error!);
                }

                if (loginErrors.Count > 0)
                {
                    ShowError(string.Join("\n", loginErrors));
                    return;
                }

                await PersistSharedAccountAsync(sharedUser, sharedPass);

                // 2) Chuyển tác vụ quét & tải 3 luồng (DVC, TĐT, GNT) sang chạy nền để chuyển tab / đổi công ty không bị hủy
                string accType = SelectedAccountType;
                DateTime from = DpFrom.SelectedDate.Value.Date;
                DateTime to = DpTo.SelectedDate.Value.Date;

                if (_scheduler != null)
                {
                    await _scheduler.NotifyAuthRefreshedAsync(_company.TaxCode, _company.SavedToken);
                    _scheduler.TriggerTaxPortalSync(
                        _company.TaxCode,
                        sharedUser,
                        accType,
                        from,
                        to,
                        runDvc,
                        runTdtTk,
                        runGnt);
                    BackgroundDispatched = true;
                    SyncCompleted = true;
                    SyncedFrom = from;
                    SyncedTo = to;
                    SyncedDocumentType = SelectedDocType;
                    BackgroundSyncDispatched?.Invoke(from, to, SelectedDocType);
                    Close();
                    return;
                }

                string storageDir = Path.Combine(
                    AppContext.BaseDirectory, "Data", "ThueDienTu",
                    DichVuCongPortalClient.SanitizeFileName(_company.TaxCode.Trim()));

                var summaryBag = new ConcurrentQueue<(int Order, string Line, int Fetched, int Inserted, int Updated, bool Ok)>();
                var warningBag = new ConcurrentQueue<string>();

                async Task RunDvcBranchAsync()
                {
                    if (!runDvc) return;
                    const string desc = "Đồng bộ tờ khai (Dịch vụ công)";
                    Dispatcher.Invoke(() => LblLaneDvc.Text = "Đang quét hồ sơ DVC...");

                    var hist = new SyncHistoryEntity
                    {
                        Id = Guid.NewGuid().ToString(),
                        CompanyTaxCode = sharedUser,
                        Type = "TDT",
                        DocumentTye = "TO_KHAI",
                        DateFrom = from,
                        DateTo = to,
                        Status = "IN_PROGRESS",
                        Description = desc
                    };
                    await _einvoiceRepo.AddSyncHistoryAsync(hist);

                    _dvcSession?.Touch();
                    var (items, w, err) = await _dvcClient.FetchDeclarationsAsync(
                        _dvcSession!, sharedUser, accType, from, to, storageDir,
                        info => Dispatcher.Invoke(() => LblLaneDvc.Text = info.Message));
                    _dvcSession?.Touch();

                    int ins = 0, upd = 0;
                    if (items.Count > 0)
                        (ins, upd) = await _taxRepo.UpsertToKhaiAsync(sharedUser, items);

                    string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                    string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                    await _taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                    if (_einvoiceRepo is ISyncScheduleRepository schedRepoDvc)
                    {
                        await schedRepoDvc.UpsertCoverageAsync(new SyncCoverageEntry
                        {
                            CompanyTaxCode = _company.TaxCode,
                            Stream = FdiSyncStreamConstants.ToKhaiDichVuCong,
                            DateFrom = from.Date,
                            DateTo = to.Date,
                            SyncDepth = FdiSyncDepthConstants.Full,
                            Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                            FetchedCount = items.Count,
                            ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                        });
                    }
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        LblLaneDvc.Text = st == "COMPLETED"
                            ? $"✓ Xong: {items.Count:N0} tờ khai ({ins:N0} mới)"
                            : "⚠ Lỗi tải DVC";
                        await LoadTaxHistoryAsync();
                    });

                    foreach (var warn in w) warningBag.Enqueue(warn);
                    summaryBag.Enqueue((1, $"• Tab Tờ khai (Dịch vụ công): {items.Count:N0} bản ghi ({ins:N0} mới, {upd:N0} cập nhật)", items.Count, ins, upd, st == "COMPLETED"));
                }

                async Task RunTdtBranchAsync()
                {
                    if (runTdtTk)
                    {
                        const string desc = "Đồng bộ tờ khai (Thuế điện tử)";
                        Dispatcher.Invoke(() => LblLaneTdt.Text = "Đang quét tờ khai TĐT...");

                        var hist = new SyncHistoryEntity
                        {
                            Id = Guid.NewGuid().ToString(),
                            CompanyTaxCode = sharedUser,
                            Type = "TDT",
                            DocumentTye = "TO_KHAI",
                            DateFrom = from,
                            DateTo = to,
                            Status = "IN_PROGRESS",
                            Description = desc
                        };
                        await _einvoiceRepo.AddSyncHistoryAsync(hist);

                        _tdtSession?.Touch();
                        var (items, w, err) = accType == "CN"
                            ? await _tdtClient.FetchPersonalDeclarationsAsync(
                                _tdtSession!, sharedUser, from, to, storageDir,
                                info => Dispatcher.Invoke(() => LblLaneTdt.Text = $"Đã tải {info.ProcessedItems} tờ khai..."))
                            : await _tdtClient.FetchEnterpriseDeclarationsAsync(
                                _tdtSession!, sharedUser, from, to, storageDir,
                                info => Dispatcher.Invoke(() => LblLaneTdt.Text = info.Message));
                        _tdtSession?.Touch();

                        int ins = 0, upd = 0;
                        if (items.Count > 0)
                            (ins, upd) = await _taxRepo.UpsertToKhaiAsync(sharedUser, items);

                        string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                        string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                        await _taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                        if (_einvoiceRepo is ISyncScheduleRepository schedRepoTdt)
                        {
                            await schedRepoTdt.UpsertCoverageAsync(new SyncCoverageEntry
                            {
                                CompanyTaxCode = _company.TaxCode,
                                Stream = FdiSyncStreamConstants.ToKhaiThueDienTu,
                                DateFrom = from.Date,
                                DateTo = to.Date,
                                SyncDepth = FdiSyncDepthConstants.Full,
                                Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                                FetchedCount = items.Count,
                                ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                            });
                        }
                        await Dispatcher.InvokeAsync(async () =>
                        {
                            LblLaneTdt.Text = st == "COMPLETED"
                                ? $"✓ Xong: {items.Count:N0} tờ khai ({ins:N0} mới)"
                                : "⚠ Lỗi tải TĐT";
                            await LoadTaxHistoryAsync();
                        });

                        foreach (var warn in w) warningBag.Enqueue(warn);
                        summaryBag.Enqueue((2, $"• Tab Tờ khai (Thuế điện tử): {items.Count:N0} bản ghi ({ins:N0} mới, {upd:N0} cập nhật)", items.Count, ins, upd, st == "COMPLETED"));
                    }

                    if (runGnt)
                    {
                        const string desc = "Đồng bộ giấy nộp tiền";
                        Dispatcher.Invoke(() => LblLaneGnt.Text = "Đang quét giấy nộp tiền...");

                        var hist = new SyncHistoryEntity
                        {
                            Id = Guid.NewGuid().ToString(),
                            CompanyTaxCode = sharedUser,
                            Type = "TDT",
                            DocumentTye = "GIAY_NOP_TIEN",
                            DateFrom = from,
                            DateTo = to,
                            Status = "IN_PROGRESS",
                            Description = desc
                        };
                        await _einvoiceRepo.AddSyncHistoryAsync(hist);

                        _tdtSession?.Touch();
                        var (items, w, err) = await _tdtClient.FetchPaymentVouchersAsync(
                            _tdtSession!, sharedUser, from, to, storageDir,
                            info => Dispatcher.Invoke(() => LblLaneGnt.Text = info.Message));
                        _tdtSession?.Touch();

                        int ins = 0, upd = 0;
                        if (items.Count > 0)
                            (ins, upd) = await _taxRepo.UpsertGiayNopTienAsync(sharedUser, items);

                        string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                        string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                        await _taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                        if (_einvoiceRepo is ISyncScheduleRepository schedRepoGnt)
                        {
                            await schedRepoGnt.UpsertCoverageAsync(new SyncCoverageEntry
                            {
                                CompanyTaxCode = _company.TaxCode,
                                Stream = FdiSyncStreamConstants.GiayNopTien,
                                DateFrom = from.Date,
                                DateTo = to.Date,
                                SyncDepth = FdiSyncDepthConstants.Full,
                                Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                                FetchedCount = items.Count,
                                ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                            });
                        }
                        await Dispatcher.InvokeAsync(async () =>
                        {
                            LblLaneGnt.Text = st == "COMPLETED"
                                ? $"✓ Xong: {items.Count:N0} GNT ({ins:N0} mới)"
                                : "⚠ Lỗi tải GNT";
                            await LoadTaxHistoryAsync();
                        });

                        foreach (var warn in w) warningBag.Enqueue(warn);
                        summaryBag.Enqueue((3, $"• Tab Giấy nộp tiền: {items.Count:N0} bản ghi ({ins:N0} mới, {upd:N0} cập nhật)", items.Count, ins, upd, st == "COMPLETED"));
                    }
                }

                await Task.WhenAll(RunDvcBranchAsync(), RunTdtBranchAsync());
                await LoadTaxHistoryAsync();

                var ordered = summaryBag.OrderBy(x => x.Order).ToList();
                int totalFetched = ordered.Sum(x => x.Fetched);
                int totalInserted = ordered.Sum(x => x.Inserted);
                int totalUpdated = ordered.Sum(x => x.Updated);
                bool anyOk = ordered.Any(x => x.Ok);
                var distinctWarnings = warningBag.Distinct().ToList();

                if (!anyOk)
                {
                    ShowError(distinctWarnings.Count > 0 ? string.Join("\n", distinctWarnings.Take(3)) : "Đồng bộ gặp lỗi từ cổng thuế.");
                    return;
                }

                SyncCompleted = true;
                SyncedFrom = from;
                SyncedTo = to;
                SyncedDocumentType = SelectedDocType;

                string warnSummary = distinctWarnings.Count > 0
                    ? $"\n\nCảnh báo ({distinctWarnings.Count}):\n- " + string.Join("\n- ", distinctWarnings.Take(4))
                    : "";
                MessageBox.Show(
                    $"Đã tự động đăng nhập & phân bổ dữ liệu về đủ các tab ({from:dd/MM/yyyy} → {to:dd/MM/yyyy}):\n\n" +
                    string.Join("\n", ordered.Select(x => x.Line)) +
                    $"\n\nTổng cộng: {totalFetched:N0} hồ sơ ({totalInserted:N0} mới, {totalUpdated:N0} cập nhật){warnSummary}",
                    "Đồng bộ thành công", MessageBoxButton.OK, MessageBoxImage.Information);

                Close();
            }
            catch (Exception ex)
            {
                ShowError("Lỗi đồng bộ dữ liệu: " + ex.Message);
            }
            finally
            {
                if (IsLoaded)
                {
                    PanelProgress.Visibility = Visibility.Collapsed;
                    SetBusy(false);
                }
            }
        }

        // ==================== REFRESH / SHORTCUTS / PRESETS ====================

        private async void BtnRefreshDvc_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            await PrepareDvcSessionAsync(forceNewCaptcha: true);
        }

        private async void BtnRefreshTdt_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            await PrepareTdtSessionAsync(forceNewCaptcha: true);
        }

        private void ImgCaptchaDvc_MouseUp(object sender, MouseButtonEventArgs e) => BtnRefreshDvc_Click(sender, e);
        private void ImgCaptchaTdt_MouseUp(object sender, MouseButtonEventArgs e) => BtnRefreshTdt_Click(sender, e);

        private async void BtnResetDvc_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_dvcSession != null)
            {
                _dvcSession.IsAuthenticated = false;
                _sessions.Remove(_dvcSession.SessionId);
                _dvcSession = null;
            }
            await PrepareDvcSessionAsync(forceNewCaptcha: true);
        }

        private async void BtnResetTdt_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_tdtSession != null)
            {
                _tdtSession.IsAuthenticated = false;
                _sessions.Remove(_tdtSession.SessionId);
                _tdtSession = null;
            }
            await PrepareTdtSessionAsync(forceNewCaptcha: true);
        }

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5 && !_busy)
            {
                e.Handled = true;
                var tasks = new List<Task>();
                if (NeedsDvc && PanelDvcLogin.Visibility == Visibility.Visible) tasks.Add(PrepareDvcSessionAsync(true));
                if (NeedsTdt && PanelTdtLogin.Visibility == Visibility.Visible) tasks.Add(PrepareTdtSessionAsync(true));
                await Task.WhenAll(tasks);
            }
        }

        private void CaptchaInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && BtnSync.IsEnabled)
            {
                e.Handled = true;
                BtnSync_Click(sender, e);
            }
        }

        private void BtnPresetMonth_Click(object sender, RoutedEventArgs e)
        {
            var today = DateTime.Today;
            DpFrom.SelectedDate = new DateTime(today.Year, today.Month, 1);
            DpTo.SelectedDate = today;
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
            int lastYear = DateTime.Today.Year - 1;
            DpFrom.SelectedDate = new DateTime(lastYear, 1, 1);
            DpTo.SelectedDate = new DateTime(lastYear, 12, 31);
        }

        private void BtnPresetSince2022_Click(object sender, RoutedEventArgs e)
        {
            DpFrom.SelectedDate = new DateTime(2022, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
        }

        // ==================== HISTORY & BADGES ====================

        private async Task LoadTaxHistoryAsync()
        {
            var aliases = LocalJsonFdiRepository.BuildTaxUserAliases(_company.TaxCode);
            if (!string.IsNullOrWhiteSpace(TxtUser.Text)) aliases.Add(TxtUser.Text.Trim());

            var combined = new List<SyncHistoryEntity>();
            foreach (string u in aliases)
            {
                var part = await _einvoiceRepo.GetSyncHistoriesAsync(u);
                combined.AddRange(part);
            }

            var tdtList = combined
                .Where(h => string.Equals(h.Type, "TDT", StringComparison.OrdinalIgnoreCase))
                .DistinctBy(h => h.Id)
                .OrderByDescending(h => h.CreatedAt)
                .ToList();

            GridTaxHistory.ItemsSource = tdtList;
            LblHistoryCount.Text = $"{tdtList.Count:N0} lượt đồng bộ";
        }

        private async void BtnDeleteSynced_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var dlg = new TaxDeleteWindow(_company.TaxCode.Trim(), _taxRepo) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.DeletedAny)
            {
                SyncCompleted = true;
                await LoadTaxHistoryAsync();
            }
        }

        private void SetDvcState(bool connected, string text)
        {
            LblDvcState.Text = text;
            bool okHighlight = connected || text.StartsWith("✓", StringComparison.Ordinal);
            if (okHighlight)
            {
                BadgeDvcState.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5));
                BadgeDvcState.BorderBrush = new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0));
                LblDvcState.Foreground = new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57));
            }
            else
            {
                BadgeDvcState.Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
                BadgeDvcState.BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
                LblDvcState.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            }

            if (connected)
            {
                LblDvcConnectedText.Text = text;
                PanelDvcConnected.Visibility = Visibility.Visible;
                PanelDvcLogin.Visibility = Visibility.Collapsed;
            }
            else
            {
                PanelDvcConnected.Visibility = Visibility.Collapsed;
                PanelDvcLogin.Visibility = Visibility.Visible;
            }
            UpdateOverallAndSyncButtonState();
        }

        private void SetTdtState(bool connected, string text)
        {
            LblTdtState.Text = text;
            bool okHighlight = connected || text.StartsWith("✓", StringComparison.Ordinal);
            if (okHighlight)
            {
                BadgeTdtState.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5));
                BadgeTdtState.BorderBrush = new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0));
                LblTdtState.Foreground = new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57));
            }
            else
            {
                BadgeTdtState.Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
                BadgeTdtState.BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
                LblTdtState.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            }

            if (connected)
            {
                LblTdtConnectedText.Text = text;
                PanelTdtConnected.Visibility = Visibility.Visible;
                PanelTdtLogin.Visibility = Visibility.Collapsed;
            }
            else
            {
                PanelTdtConnected.Visibility = Visibility.Collapsed;
                PanelTdtLogin.Visibility = Visibility.Visible;
            }
            UpdateOverallAndSyncButtonState();
        }

        private void UpdateOverallAndSyncButtonState()
        {
            if (BtnSync == null || LblSyncBtnText == null) return;

            bool dvcNeed = NeedsDvc;
            bool tdtNeed = NeedsTdt;
            bool dvcConnected = _dvcSession is { IsAuthenticated: true };
            bool tdtConnected = _tdtSession is { IsAuthenticated: true } && _tdtSession.Portal.Equals(TdtPortalKind, StringComparison.OrdinalIgnoreCase);

            bool hasAccount = !string.IsNullOrWhiteSpace(TxtUser?.Text) && !string.IsNullOrEmpty(TxtPass?.Password);
            bool dvcReady = !dvcNeed || dvcConnected || (!_dvcRecognizing && !string.IsNullOrWhiteSpace(TxtCaptchaDvc?.Text));
            bool tdtReady = !tdtNeed || tdtConnected || (!_tdtRecognizing && !string.IsNullOrWhiteSpace(TxtCaptchaTdt?.Text));
            bool anyRecognizing = (dvcNeed && !dvcConnected && _dvcRecognizing) || (tdtNeed && !tdtConnected && _tdtRecognizing);

            bool canSync = !_busy && hasAccount && dvcReady && tdtReady;
            BtnSync.IsEnabled = canSync;

            if (_busy)
            {
                LblSyncBtnText.Text = "Đang đăng nhập & đồng bộ...";
            }
            else if (anyRecognizing)
            {
                LblSyncBtnText.Text = "Đang nhận diện Captcha...";
            }
            else if (!canSync)
            {
                LblSyncBtnText.Text = "Chờ đủ mã Captcha...";
            }
            else
            {
                LblSyncBtnText.Text = SelectedDocType == AllDocType ? "Đồng bộ tất cả" : "Đồng bộ ngay";
            }

            if (canSync)
            {
                BadgeSessionState.Background = new SolidColorBrush(Color.FromRgb(0x06, 0x5F, 0x46));
                BadgeSessionState.BorderBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
                DotSessionState.Fill = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
                LblSessionState.Foreground = Brushes.White;
                LblSessionState.Text = (dvcNeed && dvcConnected && (!tdtNeed || tdtConnected))
                    ? "Đã đăng nhập sẵn — Sẵn sàng"
                    : "Đã nhận diện xong Captcha — Sẵn sàng đồng bộ";
            }
            else
            {
                BadgeSessionState.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
                BadgeSessionState.BorderBrush = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
                DotSessionState.Fill = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
                LblSessionState.Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
                LblSessionState.Text = anyRecognizing ? "Đang tự nhận diện Captcha..." : "Kiểm tra mã xác thực";
            }
        }

        private static byte[] DecodeBase64Bytes(string dataUri)
        {
            int comma = dataUri.IndexOf(',');
            string b64 = comma >= 0 ? dataUri[(comma + 1)..] : dataUri;
            return Convert.FromBase64String(b64);
        }

        private static BitmapImage DecodeBase64Image(byte[] bytes)
        {
            var img = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }

        private void ShowError(string msg)
        {
            LblError.Text = msg;
            BannerError.Visibility = Visibility.Visible;
        }

        private void HideError()
        {
            LblError.Text = "";
            BannerError.Visibility = Visibility.Collapsed;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnDeleteSynced.IsEnabled = !busy;
            BtnBack.IsEnabled = !busy;
            CbDocumentType.IsEnabled = !busy;
            CbAccountType.IsEnabled = !busy;
            TxtUser.IsEnabled = !busy;
            TxtPass.IsEnabled = !busy;
            TxtCaptchaDvc.IsEnabled = !busy;
            TxtCaptchaTdt.IsEnabled = !busy;
            UpdateOverallAndSyncButtonState();
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e) => Close();
    }
}
