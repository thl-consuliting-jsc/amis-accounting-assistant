using System;
using System.Windows;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class CompanyWindow : Window
    {
        private readonly IEInvoiceRepository _repo;
        public CompanyAccountEntity? SavedCompany { get; private set; }

        public CompanyWindow(IEInvoiceRepository repo)
        {
            InitializeComponent();
            _repo = repo;
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            string tax = TxtTaxCode.Text.Trim();
            if (string.IsNullOrWhiteSpace(tax))
            {
                MessageBox.Show("Vui lòng nhập Mã số thuế.");
                return;
            }
            try
            {
                SavedCompany = await _repo.UpsertCompanyAsync(new CompanyAccountEntity
                {
                    TaxCode = tax,
                    CompanyName = TxtName.Text.Trim(),
                    GdtUsername = string.IsNullOrWhiteSpace(TxtGdtUser.Text) ? tax : TxtGdtUser.Text.Trim()
                });
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi lưu công ty vào PostgreSQL: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
