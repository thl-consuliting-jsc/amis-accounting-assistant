using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            EnableModernWebBrowserEmulation();
            try
            {
                var config = WpfConfigStore.Load();
                if (string.Equals(config.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase))
                    PortablePostgresRuntime.EnsureRunning(config);
            }
            catch (Exception ex)
            {
                // MainWindow shows the PostgreSQL connection error and settings dialog.
                Debug.WriteLine("Local PostgreSQL startup failed: " + ex.Message);
            }
            base.OnStartup(e);
        }

        private static void EnableModernWebBrowserEmulation()
        {
            try
            {
                string exeName = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName ?? "FdiEInvoiceWpf.exe");
                using var key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION",
                    true);
                key?.SetValue(exeName, 11001, RegistryValueKind.DWord);
            }
            catch { }
        }
    }
}
