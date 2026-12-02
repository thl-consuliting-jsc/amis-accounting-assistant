using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Wpf.Dialogs;

public partial class SyncResultWindow : Window
{
    private readonly IReadOnlyList<GdtInvoiceSyncIssue> _issues;

    public SyncResultWindow(string summary, IReadOnlyList<string> warnings,
        IReadOnlyList<GdtInvoiceSyncIssue> issues, string loginUser, string loginPassword)
    {
        InitializeComponent();
        TxtLoginUser.Text = loginUser;
        TxtLoginPassword.Text = loginPassword;
        if (string.IsNullOrEmpty(loginPassword))
        {
            TxtLoginPassword.Visibility = Visibility.Collapsed;
            TxtPasswordStatus.Visibility = Visibility.Visible;
        }
        Closed += (_, _) => TxtLoginPassword.Clear();
        _issues = issues.OrderBy(x => x.InvoiceType).ThenBy(x => x.InvoiceDate)
            .ThenBy(x => x.InvoiceSymbol).ThenBy(x => x.InvoiceNumber)
            .ThenBy(x => x.Operation).ToArray();
        TxtSummary.Text = summary;
        TxtIssueCount.Text = _issues.Count > 0
            ? $"{_issues.Select(x => (x.InvoiceType, x.InvoiceModel, x.InvoiceSymbol, x.InvoiceNumber, x.SellerTaxCode)).Distinct().Count()} hóa đơn có lỗi; {_issues.Count} thao tác lỗi. Bấm Hiển thị chi tiết để kiểm tra từng đơn."
            : "Chưa xác định được hóa đơn cụ thể vì lỗi xảy ra khi lấy danh sách. Mở chi tiết để xem nhánh và khoảng ngày cần kiểm tra.";
        TxtWarnings.Text = warnings.Count == 0 ? "Không có cảnh báo bổ sung."
            : string.Join("\n\n", warnings.Select((warning, index) => $"{index + 1}. {warning}"));
        LstIssues.ItemsSource = _issues;
        if (_issues.Count > 0) LstIssues.SelectedIndex = 0;
        else TxtIssueDetails.Text = "Cổng Thuế không trả danh sách hóa đơn cho một hoặc nhiều nhánh. " +
            "Mở https://hoadondientu.gdt.gov.vn/, đăng nhập bằng MST của công ty, " +
            "tra cứu hóa đơn bán ra/mua vào trong khoảng ngày vừa đồng bộ, " +
            "rồi đối chiếu với phần Cảnh báo toàn bộ lượt đồng bộ.";
    }

    private void LstIssues_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstIssues.SelectedItem is GdtInvoiceSyncIssue issue)
            TxtIssueDetails.Text = issue.FullDetails;
    }

    private void BtnDetails_Click(object sender, RoutedEventArgs e)
    {
        bool show = DetailsPanel.Visibility != Visibility.Visible;
        DetailsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BtnDetails.Content = show ? "Ẩn chi tiết" : "Hiển thị chi tiết";
        Height = show ? 700 : 250;
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (LstIssues.SelectedItem is GdtInvoiceSyncIssue issue)
            Clipboard.SetText(issue.FullDetails);
        else
            Clipboard.SetText(TxtWarnings.Text);
    }

    private void BtnOpenPortal_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://hoadondientu.gdt.gov.vn/") { UseShellExecute = true });

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
