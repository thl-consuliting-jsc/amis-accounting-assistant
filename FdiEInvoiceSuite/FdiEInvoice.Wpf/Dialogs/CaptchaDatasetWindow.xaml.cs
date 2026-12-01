using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs;

public partial class CaptchaDatasetWindow : Window
{
    private readonly HttpClient _http;
    private readonly GdtPortalClient _gdt;
    private byte[]? _currentImage;
    private CancellationTokenSource? _autoCancellation;
    private int _captchaVersion;
    private int _savedCount;
    private bool _busy;
    private bool _closed;

    public CaptchaDatasetWindow()
    {
        InitializeComponent();
        _http = new HttpClient(new HttpClientHandler
        {
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All
        });
        _gdt = new GdtPortalClient(_http, new XmlInvoiceParser());
        TxtFolder.Text = CaptchaRecognitionService.DatasetDirectory;
        UpdateProgress();

        Loaded += async (_, _) =>
        {
            if (await LoadCaptchaAsync()) TxtLabel.Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _autoCancellation?.Cancel();
            _http.Dispose();
        };
    }

    private int TargetCount => int.TryParse((CbTarget.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int count)
        ? count : 10;

    private void UpdateProgress() => TxtProgress.Text = $"Đã lưu {_savedCount}/{TargetCount} ảnh";

    private async Task<bool> LoadCaptchaAsync()
    {
        int version = ++_captchaVersion;
        _currentImage = null;
        CaptchaCanvas.Children.Clear();
        TxtLabel.Clear();
        TxtStatus.Text = "Đang lấy captcha từ Cổng TCT...";

        try
        {
            var (ok, _, svg, message) = await _gdt.GetCaptchaAsync();
            if (_closed || version != _captchaVersion) return false;
            if (!ok)
            {
                TxtStatus.Text = "Không lấy được captcha: "
                    + (message.Length > 240 ? message[..240] + "..." : message);
                return false;
            }

            CaptchaSvgRenderer.Render(svg, CaptchaCanvas);
            _currentImage = CaptchaRecognitionService.CapturePng(CaptchaCanvas);

            if (CaptchaRecognitionService.HasModel)
            {
                try
                {
                    TxtStatus.Text = "Đang nhận diện mã trên ảnh...";
                    string prediction = await CaptchaRecognitionService.PredictAsync(_currentImage);
                    if (!_closed && version == _captchaVersion)
                    {
                        if (string.IsNullOrWhiteSpace(TxtLabel.Text)) TxtLabel.Text = prediction;
                        TxtStatus.Text = TxtLabel.Text.Length > 0
                            ? "Đã có mã trên ảnh; hãy kiểm tra trước khi lưu."
                            : "Model chưa nhận diện được; bạn có thể nhập mã hoặc lưu ảnh chưa gán nhãn.";
                    }
                }
                catch (Exception ex)
                {
                    if (!_closed && version == _captchaVersion)
                        TxtStatus.Text = "Không chạy được model: " + ex.Message;
                }
            }
            else
            {
                TxtStatus.Text = "Chưa có model đạt độ chính xác 80%; nhập mã đúng hoặc lưu ảnh chưa gán nhãn.";
            }
            return !_closed && version == _captchaVersion;
        }
        catch (Exception ex)
        {
            if (!_closed && version == _captchaVersion)
                TxtStatus.Text = "Lỗi lấy captcha: " + ex.Message;
            return false;
        }
    }

    private bool SaveCurrentImage()
    {
        if (_currentImage == null)
        {
            TxtStatus.Text = "Chưa có ảnh để lưu. Hãy đổi mã để tải lại.";
            return false;
        }

        try
        {
            string path = CaptchaRecognitionService.SaveNumberedSample(_currentImage, TxtLabel.Text);
            _currentImage = null;
            _savedCount++;
            UpdateProgress();
            TxtStatus.Text = "Đã lưu " + Path.GetFileName(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            TxtStatus.Text = "Không lưu được ảnh: " + ex.Message;
            return false;
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        CbTarget.IsEnabled = !busy;
        BtnNext.IsEnabled = !busy;
        BtnAuto.IsEnabled = !busy;
        BtnRefresh.IsEnabled = !busy;
        BtnStop.IsEnabled = busy && _autoCancellation != null;
    }

    private async void BtnNext_Click(object sender, RoutedEventArgs e) => await SaveNextAsync();

    private async void TxtLabel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return)) return;
        e.Handled = true;
        await SaveNextAsync();
    }

    private async Task SaveNextAsync()
    {
        if (_busy) return;
        if (_savedCount >= TargetCount)
        {
            TxtStatus.Text = "Đã đủ số ảnh đã chọn. Chọn số lớn hơn hoặc mở lại cửa sổ để lấy tiếp.";
            return;
        }

        SetBusy(true);
        try
        {
            if (!SaveCurrentImage()) return;
            if (_savedCount < TargetCount)
            {
                if (await LoadCaptchaAsync()) TxtLabel.Focus();
            }
            else
                TxtStatus.Text = $"Đã lấy đủ {TargetCount} ảnh. Bấm 'Mở thư mục ảnh' để kiểm tra.";
        }
        finally
        {
            if (!_closed) SetBusy(false);
        }
    }

    private async void BtnAuto_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_savedCount >= TargetCount)
        {
            TxtStatus.Text = "Đã đủ số ảnh đã chọn. Chọn số lớn hơn hoặc mở lại cửa sổ để lấy tiếp.";
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _autoCancellation = cancellation;
        SetBusy(true);
        try
        {
            string? stopReason = null;
            while (_savedCount < TargetCount && !cancellation.IsCancellationRequested)
            {
                if (_currentImage == null && !await LoadCaptchaAsync())
                {
                    stopReason = TxtStatus.Text;
                    break;
                }
                if (cancellation.IsCancellationRequested) break;
                if (!SaveCurrentImage())
                {
                    stopReason = TxtStatus.Text;
                    break;
                }
                if (_savedCount >= TargetCount) break;
                await Task.Delay(500, cancellation.Token);
                if (!await LoadCaptchaAsync())
                {
                    stopReason = TxtStatus.Text;
                    break;
                }
            }

            if (!_closed)
                TxtStatus.Text = _savedCount >= TargetCount
                    ? $"Đã lấy đủ {TargetCount} ảnh. Bấm 'Mở thư mục ảnh' để kiểm tra."
                    : $"Đã dừng ở {_savedCount}/{TargetCount} ảnh. {stopReason}";
        }
        catch (OperationCanceledException)
        {
            if (!_closed) TxtStatus.Text = $"Đã dừng ở {_savedCount}/{TargetCount} ảnh.";
        }
        finally
        {
            _autoCancellation = null;
            if (!_closed) SetBusy(false);
        }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try { if (await LoadCaptchaAsync()) TxtLabel.Focus(); }
        finally { if (!_closed) SetBusy(false); }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e) => _autoCancellation?.Cancel();

    private void CbTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtProgress != null) UpdateProgress();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(CaptchaRecognitionService.DatasetDirectory);
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(CaptchaRecognitionService.DatasetDirectory);
            Process.Start(start);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "Không mở được thư mục ảnh: " + ex.Message;
        }
    }
}
