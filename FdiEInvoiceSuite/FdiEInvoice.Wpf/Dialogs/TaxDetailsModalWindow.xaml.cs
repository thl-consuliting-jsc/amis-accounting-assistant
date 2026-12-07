using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Win32;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class TaxDetailsModalWindow : Window
    {
        private readonly string _userName;
        private readonly ToKhaiMainEntity _toKhai;

        private TaxDetailsModalWindow(string userName, ToKhaiMainEntity toKhai)
        {
            InitializeComponent();
            _userName = userName;
            _toKhai = toKhai;
            LblSubHeader.Text = $"Tờ khai: {toKhai.ToKhai}   |   Kỳ: {toKhai.KyTinhThue}   |   Mã GD: {toKhai.MaGiaoDich}";
        }

        public static TaxDetailsModalWindow ForNotifications(string userName, ToKhaiMainEntity toKhai)
        {
            var w = new TaxDetailsModalWindow(userName, toKhai)
            {
                Title = "Thông báo từ Cơ quan Thuế"
            };
            w.LblHeader.Text = $"Thông báo ({toKhai.ThongBao.Count})";
            w.GridNotifications.Visibility = Visibility.Visible;
            w.GridNotifications.ItemsSource = toKhai.ThongBao;
            return w;
        }

        public static TaxDetailsModalWindow ForAttachments(string userName, ToKhaiMainEntity toKhai)
        {
            var w = new TaxDetailsModalWindow(userName, toKhai)
            {
                Title = "Tệp đính kèm tờ khai"
            };
            w.LblHeader.Text = $"Tệp đính kèm ({toKhai.ToKhaiAttachments.Count})";
            w.GridAttachments.Visibility = Visibility.Visible;
            w.GridAttachments.ItemsSource = toKhai.ToKhaiAttachments;
            return w;
        }

        private void BtnOpenItem_Click(object sender, RoutedEventArgs e)
        {
            string? path = ResolvePath((sender as FrameworkElement)?.DataContext);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                MessageBox.Show("Chưa có file lưu cục bộ cho mục này.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }

        private void BtnDownloadItem_Click(object sender, RoutedEventArgs e)
        {
            object? ctx = (sender as FrameworkElement)?.DataContext;
            string? sourcePath = ResolvePath(ctx);
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                MessageBox.Show("Chưa có file lưu cục bộ để tải.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu file",
                InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            };
            if (dlg.ShowDialog() != true) return;

            string companyDir = Path.Combine(dlg.FolderName, DichVuCongPortalClient.SanitizeFileName(_userName));
            string dest;
            if (ctx is ThongBaoEntity tb)
            {
                string sub = Path.Combine(companyDir, "To_Khai_xml");
                Directory.CreateDirectory(sub);
                int lan = int.TryParse(_toKhai.LanBoSung, out int lb) ? lb + 1 : 1;
                string ext = Path.GetExtension(sourcePath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".xml";
                string fileName = DichVuCongPortalClient.SanitizeFileName(
                    $"{_userName}_ThongBao_{tb.SoThongBao}_{_toKhai.KyTinhThue}_Lan_{lan}{ext}");
                dest = Path.Combine(sub, fileName);
            }
            else if (ctx is ToKhaiAttachmentEntity att)
            {
                Directory.CreateDirectory(companyDir);
                string ext = string.IsNullOrWhiteSpace(att.DinhDangTep)
                    ? Path.GetExtension(sourcePath)
                    : "." + att.DinhDangTep.TrimStart('.');
                string fileName = DichVuCongPortalClient.SanitizeFileName($"{att.TenTep}{ext}");
                dest = Path.Combine(companyDir, fileName);
            }
            else
            {
                return;
            }

            File.Copy(sourcePath, dest, overwrite: true);
            MessageBox.Show($"Đã lưu file thành công:\n{dest}", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static string? ResolvePath(object? ctx) => ctx switch
        {
            ThongBaoEntity tb => tb.FileUrl,
            ToKhaiAttachmentEntity att => att.FileUrl,
            _ => null
        };

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
