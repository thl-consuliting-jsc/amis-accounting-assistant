using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FdiEInvoice.Wpf
{
    // Windows DPAPI binds these credentials to the current Windows account and computer.
    internal static class CompanyCredentialStore
    {
        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FdiEInvoice", "company_passwords.dpapi");

        public static string GetPassword(string taxCode)
        {
            try
            {
                var passwords = ReadPasswords();
                return passwords.TryGetValue(taxCode, out string? password) ? password : "";
            }
            catch (CryptographicException)
            {
                return "";
            }
        }

        public static void SavePassword(string taxCode, string password)
        {
            if (string.IsNullOrWhiteSpace(taxCode) || string.IsNullOrEmpty(password)) return;
            var passwords = ReadPasswords();
            passwords[taxCode] = password;
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            byte[] encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(passwords)),
                null, DataProtectionScope.CurrentUser);
            string tempPath = StorePath + ".tmp";
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, StorePath, true);
        }

        private static Dictionary<string, string> ReadPasswords()
        {
            string seedPath = Path.Combine(AppContext.BaseDirectory, "Data", "company_passwords.dpapi");
            string path = File.Exists(StorePath) ? StorePath : seedPath;
            if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            byte[] json = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var passwords = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                            ?? new Dictionary<string, string>();
            return new Dictionary<string, string>(passwords, StringComparer.OrdinalIgnoreCase);
        }
    }
}
