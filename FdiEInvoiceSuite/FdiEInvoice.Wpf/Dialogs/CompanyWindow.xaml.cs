using System;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf.Dialogs
{
    public partial class CompanyWindow : Window
    {
        private readonly IEInvoiceRepository _repo;
        private readonly CompanyAccountEntity? _existing;
        public CompanyAccountEntity? SavedCompany { get; private set; }

        public CompanyWindow(IEInvoiceRepository repo, CompanyAccountEntity? existing = null)
        {
            InitializeComponent();
            _repo = repo;
            _existing = existing;

            if (existing != null)
            {
                TxtTaxCode.Text = existing.TaxCode;
                TxtName.Text = existing.CompanyName;
                TxtGdtUser.Text = string.IsNullOrWhiteSpace(existing.GdtUsername) ? existing.TaxCode : existing.GdtUsername;
                TxtGdtPass.Password = CompanyCredentialStore.GetPassword(existing.TaxCode);
                TxtTdtUser.Text = existing.TdtUsername ?? "";
                TxtTdtPass.Password = CompanyCredentialStore.GetTdtPassword(existing.TaxCode);
                if (string.Equals(existing.CompanyType, "CN", StringComparison.OrdinalIgnoreCase))
                    CbCompanyType.SelectedIndex = 1;
            }
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            string tax = TxtTaxCode.Text.Trim();
            if (string.IsNullOrWhiteSpace(tax))
            {
                MessageBox.Show("Vui lòng nhập Mã số thuế.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                string companyType = (CbCompanyType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "DN";
                string? tdtUser = string.IsNullOrWhiteSpace(TxtTdtUser.Text) ? null : TxtTdtUser.Text.Trim();
                string tdtPass = TxtTdtPass.Password;
                if (!string.IsNullOrEmpty(tdtPass) && string.IsNullOrWhiteSpace(tdtUser))
                {
                    tdtUser = companyType == "DN" ? $"{tax}-ql" : tax;
                }

                if (!string.IsNullOrEmpty(TxtGdtPass.Password))
                    CompanyCredentialStore.SavePassword(tax, TxtGdtPass.Password);

                if (!string.IsNullOrEmpty(tdtPass))
                {
                    CompanyCredentialStore.SaveTdtPassword(tax, tdtPass);
                    if (!string.IsNullOrWhiteSpace(tdtUser))
                        CompanyCredentialStore.SavePortalUsername(tax, "TDT", tdtUser);
                }

                SavedCompany = await _repo.UpsertCompanyAsync(new CompanyAccountEntity
                {
                    Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
                    TaxCode = tax,
                    CompanyName = TxtName.Text.Trim(),
                    GdtUsername = string.IsNullOrWhiteSpace(TxtGdtUser.Text) ? tax : TxtGdtUser.Text.Trim(),
                    TdtUsername = tdtUser,
                    CompanyType = companyType,
                    SavedToken = _existing?.SavedToken,
                    TokenUpdatedAt = _existing?.TokenUpdatedAt,
                    DefaultExportFolder = _existing?.DefaultExportFolder
                });
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi lưu thông tin công ty: " + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
