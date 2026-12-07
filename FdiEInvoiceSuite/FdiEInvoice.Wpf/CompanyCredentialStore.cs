using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FdiEInvoice.Wpf
{
    // The supplied seed is bound to this computer. Passwords saved by the app are
    // bound to the Windows account running it.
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

        public static string GetTdtPassword(string taxCode)
        {
            if (string.IsNullOrWhiteSpace(taxCode)) return "";
            try
            {
                var passwords = ReadPasswords();
                return passwords.TryGetValue("TDT:" + taxCode.Trim(), out string? tdtPassword) && !string.IsNullOrEmpty(tdtPassword)
                    ? tdtPassword
                    : "";
            }
            catch (CryptographicException)
            {
                return "";
            }
        }

        public static bool HasEInvoiceAccount(FdiEInvoice.Core.Models.CompanyAccountEntity? company)
        {
            if (company == null || string.IsNullOrWhiteSpace(company.TaxCode)) return false;
            string mst = company.TaxCode.Trim();
            if (!string.IsNullOrWhiteSpace(company.SavedToken)) return true;
            if (!string.IsNullOrEmpty(GetPassword(mst))) return true;
            if (!string.IsNullOrWhiteSpace(company.GdtPassword)) return true;
            return false;
        }

        public static bool HasTaxPortalAccount(FdiEInvoice.Core.Models.CompanyAccountEntity? company)
        {
            if (company == null || string.IsNullOrWhiteSpace(company.TaxCode)) return false;
            string mst = company.TaxCode.Trim();
            if (!string.IsNullOrEmpty(GetTdtPassword(mst))) return true;
            if (!string.IsNullOrWhiteSpace(company.TdtPassword)) return true;
            return false;
        }

        public static bool HasAnySyncAccount(FdiEInvoice.Core.Models.CompanyAccountEntity? company) =>
            HasEInvoiceAccount(company) || HasTaxPortalAccount(company);

        public static void SaveTdtPassword(string taxCode, string password)
        {
            if (string.IsNullOrWhiteSpace(taxCode) || string.IsNullOrEmpty(password)) return;
            SavePassword("TDT:" + taxCode.Trim(), password);
        }

        public static string GetPortalUsername(string taxCode, string portalKey)
        {
            if (string.IsNullOrWhiteSpace(taxCode)) return "";
            return GetPassword($"USER:{portalKey}:{taxCode.Trim()}");
        }

        public static void SavePortalUsername(string taxCode, string portalKey, string username)
        {
            if (string.IsNullOrWhiteSpace(taxCode) || string.IsNullOrWhiteSpace(username)) return;
            SavePassword($"USER:{portalKey}:{taxCode.Trim()}", username.Trim());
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
            byte[] encrypted = File.ReadAllBytes(path);
            byte[] json;
            try
            {
                json = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException) when (path == seedPath)
            {
                // Build tools can run under a different Windows account from the WPF app.
                json = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
            }
            var passwords = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                            ?? new Dictionary<string, string>();
            return new Dictionary<string, string>(passwords, StringComparer.OrdinalIgnoreCase);
        }
    }
}
