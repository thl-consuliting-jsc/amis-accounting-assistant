using System;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class TaxDeleteWindow : Window
    {
        private readonly string _userName;
        private readonly ITaxDocumentRepository _taxRepo;

        public bool DeletedAny { get; private set; }

        public TaxDeleteWindow(string userName, ITaxDocumentRepository taxRepo)
        {
            InitializeComponent();
            _userName = userName;
            _taxRepo = taxRepo;
            DpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            DpTo.SelectedDate = DateTime.Today;
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (DpFrom.SelectedDate == null || DpTo.SelectedDate == null || DpFrom.SelectedDate > DpTo.SelectedDate)
            {
                MessageBox.Show("Khoảng ngày không hợp lệ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string dataType = (CbDataType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";
            string label = (CbDataType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "dữ liệu thuế";
            if (MessageBox.Show(
                    $"Bạn có chắc chắn muốn xóa \"{label}\" từ {DpFrom.SelectedDate:dd/MM/yyyy} đến {DpTo.SelectedDate:dd/MM/yyyy}?\nDữ liệu sẽ bị xóa vĩnh viễn và không thể phục hồi.",
                    "Xác nhận xóa dữ liệu", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            BtnDelete.IsEnabled = false;
            try
            {
                var (delTk, delGnt, _) = await _taxRepo.DeleteTaxDataAsync(
                    _userName, dataType, DpFrom.SelectedDate.Value, DpTo.SelectedDate.Value, deleteFiles: true);
                DeletedAny = true;
                MessageBox.Show(
                    $"Đã xóa thành công {delTk} tờ khai và {delGnt} giấy nộp tiền.",
                    "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Không thể xóa dữ liệu: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnDelete.IsEnabled = true;
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
