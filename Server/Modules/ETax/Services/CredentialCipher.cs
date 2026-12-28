using System;
using FdiEInvoice.Core.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace FdiEInvoice.Core.Services
{
    /// <summary>
    /// Mã hóa mật khẩu và mã phiên cổng thuế trước khi ghi xuống kho. Phải giải mã lại được vì web tự đăng nhập cổng thuế thay người dùng,
    /// nên không băm một chiều. Khóa nằm ở kho khóa chung (khác nơi chứa dữ liệu thuế), lộ riêng dữ liệu thuế thì không đọc được mật khẩu.
    /// </summary>
    public sealed class CredentialCipher
    {
        public const string Prefix = "enc:v1:";
        private readonly IDataProtector _protector;
        private readonly ILogger<CredentialCipher>? _logger;

        public CredentialCipher(IDataProtectionProvider provider, ILogger<CredentialCipher>? logger = null)
        {
            _protector = provider.CreateProtector("THL.ETax.Credential.v1");
            _logger = logger;
        }

        public static bool IsProtected(string? value) => value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

        public string? Protect(string? plain) =>
            string.IsNullOrEmpty(plain) || IsProtected(plain) ? plain : Prefix + _protector.Protect(plain);

        /// <summary>Giá trị cũ chưa mã hóa thì trả nguyên. Không giải mã được thì coi như chưa có, tuyệt đối không gửi chuỗi mã hóa lên cổng thuế.</summary>
        public string? Unprotect(string? stored, string taxCode)
        {
            if (!IsProtected(stored)) return stored;
            try { return _protector.Unprotect(stored![Prefix.Length..]); }
            catch (Exception ex)
            {
                _logger?.LogWarning("Không giải mã được tài khoản cổng thuế của MST {TaxCode} ({Error}). Cần nhập lại mật khẩu.", taxCode, ex.GetType().Name);
                return null;
            }
        }

        public CompanyAccountEntity Seal(CompanyAccountEntity c) => Map(c, Protect);

        public CompanyAccountEntity Open(CompanyAccountEntity c) => Map(c, v => Unprotect(v, c.TaxCode));

        private static CompanyAccountEntity Map(CompanyAccountEntity c, Func<string?, string?> change) => new()
        {
            Id = c.Id, TaxCode = c.TaxCode, CompanyName = c.CompanyName, CompanyType = c.CompanyType,
            GdtUsername = c.GdtUsername, GdtPassword = change(c.GdtPassword),
            TdtUsername = c.TdtUsername, TdtPassword = change(c.TdtPassword),
            SavedToken = change(c.SavedToken), TokenUpdatedAt = c.TokenUpdatedAt, DefaultExportFolder = c.DefaultExportFolder
        };
    }
}
