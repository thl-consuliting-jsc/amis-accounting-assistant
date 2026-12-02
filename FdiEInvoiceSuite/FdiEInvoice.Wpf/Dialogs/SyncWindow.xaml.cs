using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class SyncWindow : Window
    {
        private const int MaxAutomaticCaptchaAttempts = 10;
        private readonly CompanyAccountEntity _company;
        private readonly IEInvoiceRepository _repo;
        private readonly GdtPortalClient _gdt;
        private CancellationTokenSource? _captchaRefresh;
        private string _captchaKey = "";
        private int _captchaVersion;
        private bool _closed;

        public bool SyncCompleted { get; private set; }
        public DateTime? SyncedFrom { get; private set; }
        public DateTime? SyncedTo { get; private set; }

        public SyncWindow(CompanyAccountEntity company, IEInvoiceRepository repo)
        {
            InitializeComponent();
            _company = company;
            _repo = repo;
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

            DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
            TxtUser.Text = string.IsNullOrWhiteSpace(company.GdtUsername) ? company.TaxCode : company.GdtUsername;
            TxtPass.Password = CompanyCredentialStore.GetPassword(company.TaxCode);
            TxtToken.Text = company.SavedToken ?? "";

            Loaded += async (_, _) => await LoadCaptchaAsync();
            Closed += (_, _) =>
            {
                _closed = true;
                ++_captchaVersion;
                _captchaRefresh?.Cancel();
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
            catch (InvalidOperationException) { /* A bad screenshot must not block login. */ }
            LblStatus.Text = "Đang đăng nhập cổng TCT...";
            var (ok, token, msg) = await _gdt.AuthenticateAsync(TxtUser.Text, TxtPass.Password, _captchaKey, answer);
            if (ok)
            {
                bool passwordSaved = true;
                try
                {
                    CompanyCredentialStore.SavePassword(_company.TaxCode, TxtPass.Password);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    passwordSaved = false;
                }
                TxtToken.Text = token;
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, token);
                try
                {
                    if (captchaImage != null)
                        CaptchaRecognitionService.SaveVerifiedSample(captchaImage, answer);
                    LblStatus.Text = passwordSaved
                        ? "Đăng nhập thành công! Hãy bấm 'Bắt đầu đồng bộ'."
                        : "Đăng nhập thành công; không lưu được mật khẩu. Hãy bấm 'Bắt đầu đồng bộ'.";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LblStatus.Text = "Đăng nhập thành công; không lưu được mẫu captcha.";
                }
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

        private void BtnThisYear_Click(object sender, RoutedEventArgs e)
        {
            DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
            DpTo.SelectedDate = DateTime.Today;
        }

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            string token = TxtToken.Text.Trim();
            if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                token = token[7..].Trim();

            if (string.IsNullOrWhiteSpace(token))
            {
                MessageBox.Show("Vui lòng đăng nhập hoặc dán JWT Token trước khi đồng bộ.");
                return;
            }

            var from = DpFrom.SelectedDate ?? DateTime.Today.AddDays(-30);
            var to = DpTo.SelectedDate ?? DateTime.Today;
            if (from.Date > to.Date || to.Date > DateTime.Today)
            {
                MessageBox.Show("Vui lòng chọn khoảng ngày hợp lệ, không vượt quá hôm nay.");
                return;
            }
            string invType = (CbType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";

            BtnStart.IsEnabled = false;
            LblStatus.Text = "Đang kéo dữ liệu hóa đơn từ Cổng TCT...";
            try
            {
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, token);
                string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", _company.TaxCode);
                var progress = new Progress<string>(message => LblStatus.Text = message);
                var issues = new ConcurrentBag<GdtInvoiceSyncIssue>();

                var (invoices, warnings) = await _gdt.FetchInvoicesAsync(
                    token,
                    _company.TaxCode,
                    from,
                    to,
                    invType,
                    ChkLines.IsChecked == true,
                    ChkXml.IsChecked == true,
                    storageDir,
                    progress,
                    issues);

                LblStatus.Text = $"Đang lưu {invoices.Count} hóa đơn...";
                var (inserted, updated) = await _repo.UpsertInvoicesAsync(_company.TaxCode, invoices);
                bool hasEndpointError = warnings.Any(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));

                await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                {
                    DateFrom = from,
                    DateTo = to,
                    CompanyTaxCode = _company.TaxCode,
                    TotalDocument = invoices.Count,
                    SyncedDocument = inserted + updated,
                    Status = hasEndpointError ? "ERROR" : "COMPLETED",
                    DocumentTye = invType == "SOLD" ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                    Type = "HDDT",
                    Description = $"Đồng bộ Cổng TCT {(hasEndpointError ? "chưa đầy đủ" : "hoàn tất")}: {invoices.Count} HĐ ({inserted} mới, {updated} cập nhật). {string.Join(" | ", warnings)}"
                });

                SyncCompleted = inserted + updated > 0;
                SyncedFrom = from;
                SyncedTo = to;
                string outcome = hasEndpointError && invoices.Count == 0
                    ? "Chưa lấy được hóa đơn nào. Cổng TCT đã từ chối hoặc không phản hồi một số nhánh; xem chi tiết bên dưới."
                    : hasEndpointError
                        ? $"Đồng bộ một phần: đã lưu {invoices.Count} hóa đơn ({inserted} mới, {updated} cập nhật). Một số nhánh Cổng Thuế bị lỗi nên chưa thể xác nhận đủ hóa đơn."
                        : $"Đồng bộ hoàn tất: {invoices.Count} hóa đơn ({inserted} mới, {updated} cập nhật).";
                if (hasEndpointError)
                    new SyncResultWindow(outcome, warnings, issues.ToArray(),
                        TxtUser.Text.Trim(), TxtPass.Password) { Owner = this }.ShowDialog();
                else
                    MessageBox.Show(outcome,
                        invoices.Count > 0 ? "Thành công" : "Kết quả đồng bộ",
                        MessageBoxButton.OK,
                        invoices.Count == 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                {
                    DateFrom = from,
                    DateTo = to,
                    CompanyTaxCode = _company.TaxCode,
                    TotalDocument = 0,
                    SyncedDocument = 0,
                    Status = "ERROR",
                    DocumentTye = invType == "SOLD" ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                    Type = "HDDT",
                    Description = ex.Message
                });
                MessageBox.Show("Lỗi đồng bộ: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnStart.IsEnabled = true;
                LblStatus.Text = "";
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
