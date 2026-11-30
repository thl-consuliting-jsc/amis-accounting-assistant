using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class SyncWindow : Window
    {
        private readonly CompanyAccountEntity _company;
        private readonly IEInvoiceRepository _repo;
        private readonly GdtPortalClient _gdt;
        private string _captchaKey = "";
        private int _captchaVersion;

        public bool SyncCompleted { get; private set; }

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
            _gdt = new GdtPortalClient(new HttpClient(handler), new XmlInvoiceParser());

            DpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpTo.SelectedDate = DateTime.Today;
            TxtUser.Text = string.IsNullOrWhiteSpace(company.GdtUsername) ? company.TaxCode : company.GdtUsername;
            TxtToken.Text = company.SavedToken ?? "";

            Loaded += async (_, _) => await LoadCaptchaAsync();
        }

        private async System.Threading.Tasks.Task LoadCaptchaAsync()
        {
            int version = ++_captchaVersion;
            _captchaKey = "";
            TxtCaptcha.Clear();
            CaptchaCanvas.Children.Clear();
            try
            {
                CaptchaHint.Text = "Đang tải mã Captcha từ TCT...";
                var (ok, key, svg, msg) = await _gdt.GetCaptchaAsync();
                if (version != _captchaVersion) return;
                if (ok)
                {
                    _captchaKey = key;
                    RenderSvgToCanvas(svg);
                    if (CaptchaCanvas.Children.Count == 0) return;
                    if (CaptchaRecognitionService.HasModel)
                    {
                        CaptchaHint.Text = "Đang nhận diện captcha...";
                        byte[] image = CaptchaRecognitionService.CapturePng(CaptchaCanvas);
                        try
                        {
                            string answer = await CaptchaRecognitionService.PredictAsync(image);
                            if (version == _captchaVersion && string.IsNullOrWhiteSpace(TxtCaptcha.Text))
                            {
                                TxtCaptcha.Text = answer;
                                CaptchaHint.Text = answer.Length > 0
                                    ? "Đã tự điền captcha; bạn có thể sửa trước khi đăng nhập."
                                    : "Model chưa nhận diện được captcha này; vui lòng nhập tay.";
                            }
                            else if (version == _captchaVersion)
                            {
                                CaptchaHint.Text = "Đã giữ mã captcha bạn nhập.";
                            }
                        }
                        catch (Exception ex)
                        {
                            if (version == _captchaVersion)
                                CaptchaHint.Text = "Không chạy được model captcha: " + ex.Message;
                        }
                    }
                    else
                    {
                        CaptchaHint.Text = "Chưa có model captcha; nhập tay để lưu mẫu huấn luyện.";
                    }
                }
                else
                {
                    CaptchaHint.Text = msg;
                }
            }
            catch (Exception ex)
            {
                if (version == _captchaVersion)
                    CaptchaHint.Text = "Lỗi tải captcha: " + ex.Message;
            }
        }

        private void RenderSvgToCanvas(string svgContent)
        {
            CaptchaCanvas.Children.Clear();
            if (string.IsNullOrWhiteSpace(svgContent)) return;

            try
            {
                var doc = XDocument.Parse(svgContent);
                var root = doc.Root;
                if (root == null) return;

                if (double.TryParse((string?)root.Attribute("width"), out double w) && w > 0) CaptchaCanvas.Width = w;
                if (double.TryParse((string?)root.Attribute("height"), out double h) && h > 0) CaptchaCanvas.Height = h;

                var converter = new BrushConverter();
                foreach (var el in root.Descendants())
                {
                    if (!el.Name.LocalName.Equals("path", StringComparison.OrdinalIgnoreCase)) continue;
                    string? d = (string?)el.Attribute("d");
                    if (string.IsNullOrWhiteSpace(d)) continue;

                    string? fillAttr = (string?)el.Attribute("fill");
                    string? strokeAttr = (string?)el.Attribute("stroke");
                    double strokeWidth = double.TryParse((string?)el.Attribute("stroke-width"), out double sw) && sw > 0 ? sw : 1.0;

                    Brush? fillBrush = null;
                    if (!string.IsNullOrWhiteSpace(fillAttr) && !fillAttr.Equals("none", StringComparison.OrdinalIgnoreCase))
                        fillBrush = (Brush?)converter.ConvertFromString(fillAttr);

                    Brush? strokeBrush = null;
                    if (!string.IsNullOrWhiteSpace(strokeAttr) && !strokeAttr.Equals("none", StringComparison.OrdinalIgnoreCase))
                        strokeBrush = (Brush?)converter.ConvertFromString(strokeAttr);

                    var pathShape = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse(d),
                        Fill = fillBrush,
                        Stroke = strokeBrush,
                        StrokeThickness = strokeBrush != null ? strokeWidth : 0
                    };
                    CaptchaCanvas.Children.Add(pathShape);
                }
            }
            catch (Exception ex)
            {
                CaptchaHint.Text = "Không dựng được SVG Captcha: " + ex.Message;
            }
        }

        private async void BtnRefreshCaptcha_Click(object sender, RoutedEventArgs e) => await LoadCaptchaAsync();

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
            byte[] captchaImage = CaptchaRecognitionService.CapturePng(CaptchaCanvas);
            LblStatus.Text = "Đang đăng nhập cổng TCT...";
            var (ok, token, msg) = await _gdt.AuthenticateAsync(TxtUser.Text, TxtPass.Password, _captchaKey, answer);
            if (ok)
            {
                TxtToken.Text = token;
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, token);
                try
                {
                    CaptchaRecognitionService.SaveVerifiedSample(captchaImage, answer);
                    LblStatus.Text = "Đăng nhập thành công! Hãy bấm 'Bắt đầu đồng bộ'.";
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
            string invType = (CbType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";

            BtnStart.IsEnabled = false;
            LblStatus.Text = "Đang kéo dữ liệu hóa đơn từ Cổng TCT...";
            try
            {
                await _repo.SaveCompanyTokenAsync(_company.TaxCode, token);
                string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", _company.TaxCode);

                var (invoices, warnings) = await _gdt.FetchInvoicesAsync(
                    token,
                    _company.TaxCode,
                    from,
                    to,
                    invType,
                    ChkLines.IsChecked == true,
                    ChkXml.IsChecked == true,
                    storageDir);

                var (inserted, updated) = await _repo.UpsertInvoicesAsync(_company.TaxCode, invoices);
                string diag = warnings.Count > 0 ? "\n\nChi tiết gọi cổng TCT:\n- " + string.Join("\n- ", warnings) : "";

                await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
                {
                    DateFrom = from,
                    DateTo = to,
                    CompanyTaxCode = _company.TaxCode,
                    TotalDocument = invoices.Count,
                    SyncedDocument = inserted + updated,
                    Status = invoices.Count == 0 && warnings.Exists(w => w.Contains("HTTP 4") || w.Contains("HTTP 5")) ? "ERROR" : "COMPLETED",
                    DocumentTye = invType == "SOLD" ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                    Type = "HDDT",
                    Description = $"Đồng bộ Cổng TCT {invoices.Count} HĐ ({inserted} mới, {updated} cập nhật). {string.Join(" | ", warnings)}"
                });

                SyncCompleted = true;
                MessageBox.Show($"Đồng bộ hoàn tất: {invoices.Count} hóa đơn ({inserted} mới, {updated} cập nhật).{diag}",
                    invoices.Count > 0 ? "Thành công" : "Kết quả đồng bộ",
                    MessageBoxButton.OK,
                    invoices.Count > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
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
