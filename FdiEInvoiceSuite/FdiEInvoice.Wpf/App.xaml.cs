using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            EnableModernWebBrowserEmulation();
            if (PortableOneFileAssets.IsPackaged)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                base.OnStartup(e);
                try
                {
                    if (PortableOneFileAssets.RelocateToUserProfile())
                    {
                        Shutdown();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Không thể chuẩn bị ứng dụng: " + ex.Message, "Lỗi cài đặt", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(1);
                    return;
                }

                var splash = new Window
                {
                    Title = "Đang chuẩn bị E-Invoice Pro",
                    Width = 390,
                    Height = 130,
                    ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(22),
                        Children =
                        {
                            new TextBlock { Text = "Đang chuẩn bị OCR và PostgreSQL cho lần chạy đầu...", Margin = new Thickness(0, 0, 0, 16) },
                            new ProgressBar { Height = 14, IsIndeterminate = true }
                        }
                    }
                };
                splash.Show();
                try
                {
                    await Task.Run(() =>
                    {
                        PortableOneFileAssets.EnsureInstalled();
                        var config = WpfConfigStore.Load();
                        if (string.Equals(config.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase))
                            PortablePostgresRuntime.EnsureRunning(config);
                    });
                }
                catch (Exception ex)
                {
                    splash.Close();
                    MessageBox.Show("Không thể chuẩn bị ứng dụng: " + ex.Message, "Lỗi cài đặt", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(1);
                    return;
                }
                splash.Close();
                MainWindow = new MainWindow();
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow.Show();
                return;
            }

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
            MainWindow = new MainWindow();
            MainWindow.Show();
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
