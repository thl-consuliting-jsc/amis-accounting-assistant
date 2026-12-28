using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FdiEInvoice.Core.Services
{
    /// <summary>
    /// Mã hóa các mật khẩu cổng thuế lưu từ trước. Chờ vài phút sau khi khởi động để bản web cũ đã tắt hẳn
    /// (bản cũ không đọc được giá trị mã hóa), và để lần phát hành lỗi còn quay lui được mà không đụng dữ liệu.
    /// </summary>
    public sealed class CredentialEncryptionService(IEInvoiceRepository repo, ILogger<CredentialEncryptionService> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                for (var attempt = 1; attempt <= 12; attempt++)
                {
                    try
                    {
                        var changed = await repo.EncryptStoredCredentialsAsync();
                        logger.LogInformation("Đã mã hóa {Count} giá trị tài khoản cổng thuế lưu từ trước.", changed);
                        return;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Chưa mã hóa được tài khoản cổng thuế cũ (lần {Attempt}), sẽ thử lại.", attempt);
                        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }
}
