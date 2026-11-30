using System;
using System.Windows;
using FdiEInvoice.Core.Data;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class PostgresSettingsWindow : Window
    {
        private readonly WpfAppConfig _cfg;
        public bool Saved { get; private set; }

        public PostgresSettingsWindow(WpfAppConfig cfg)
        {
            InitializeComponent();
            _cfg = cfg;
            RbLocal.IsChecked = !string.Equals(cfg.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase);
            RbPostgres.IsChecked = string.Equals(cfg.StorageMode, "POSTGRES", StringComparison.OrdinalIgnoreCase);

            TxtHost.Text = cfg.Postgres.Host;
            TxtPort.Text = cfg.Postgres.Port.ToString();
            TxtDb.Text = cfg.Postgres.Database;
            TxtUser.Text = cfg.Postgres.Username;
            TxtPass.Text = cfg.Postgres.Password;

            TxtFdiHost.Text = cfg.FdiReferencePostgres.Host;
            TxtFdiPort.Text = cfg.FdiReferencePostgres.Port.ToString();
            TxtFdiDb.Text = cfg.FdiReferencePostgres.Database;
            TxtFdiUser.Text = cfg.FdiReferencePostgres.Username;
            TxtFdiPass.Text = cfg.FdiReferencePostgres.Password;
        }

        private PostgresConfig ReadMainConfig() => new()
        {
            Host = TxtHost.Text.Trim(),
            Port = int.TryParse(TxtPort.Text, out int p) ? p : 5432,
            Database = TxtDb.Text.Trim(),
            Username = TxtUser.Text.Trim(),
            Password = TxtPass.Text
        };

        private PostgresConfig ReadFdiConfig() => new()
        {
            Host = TxtFdiHost.Text.Trim(),
            Port = int.TryParse(TxtFdiPort.Text, out int fp) ? fp : 54331,
            Database = TxtFdiDb.Text.Trim(),
            Username = TxtFdiUser.Text.Trim(),
            Password = TxtFdiPass.Text
        };

        private async void BtnTest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var c = ReadMainConfig();
                await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(c.Host, c.Port, c.Database, c.Username, c.Password);
                MessageBox.Show($"Kết nối thành công tới PostgreSQL ({c.Host}:{c.Port}/{c.Database}) và đã tạo đầy đủ bảng chuẩn FDI!",
                    "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Không thể kết nối PostgreSQL: " + ex.Message, "Lỗi kết nối", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnPresetMayA_Click(object sender, RoutedEventArgs e)
        {
            RbPostgres.IsChecked = true;
            TxtHost.Text = "127.0.0.1";
            TxtPort.Text = "54331";
            TxtDb.Text = "amis_einvoice_fdi";
            TxtUser.Text = "postgres";
            TxtPass.Text = "y2NrzEWOvsGnhNxa";

            TxtFdiHost.Text = "127.0.0.1";
            TxtFdiPort.Text = "54331";
            TxtFdiDb.Text = "postgres";
            TxtFdiUser.Text = "postgres";
            TxtFdiPass.Text = "y2NrzEWOvsGnhNxa";
        }

        private async void BtnCloneFromFdi_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var own = ReadMainConfig();
                var fdi = ReadFdiConfig();
                var (invCnt, lineCnt, supCnt) = await PostgresSchemaInitializer.CloneFromFdiDatabaseAsync(fdi, own);
                MessageBox.Show($"Đã copy riêng xong từ DB FDI sang '{own.Database}'!\n- Hóa đơn: {invCnt}\n- Dòng chi tiết: {lineCnt}\n- Nhà cung cấp: {supCnt}",
                    "Copy dữ liệu thành công", MessageBoxButton.OK, MessageBoxImage.Information);
                RbPostgres.IsChecked = true;
                BtnSave_Click(sender, e);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi copy từ DB FDI: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            _cfg.StorageMode = RbPostgres.IsChecked == true ? "POSTGRES" : "LOCAL";
            _cfg.Postgres = ReadMainConfig();
            _cfg.FdiReferencePostgres = ReadFdiConfig();
            WpfConfigStore.Save(_cfg);

            if (_cfg.StorageMode == "POSTGRES")
            {
                try
                {
                    await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(
                        _cfg.Postgres.Host, _cfg.Postgres.Port, _cfg.Postgres.Database, _cfg.Postgres.Username, _cfg.Postgres.Password);
                }
                catch { }
            }

            Saved = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
