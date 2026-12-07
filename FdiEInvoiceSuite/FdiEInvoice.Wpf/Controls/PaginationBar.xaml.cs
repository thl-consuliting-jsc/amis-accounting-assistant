using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FdiEInvoice.Wpf.Controls
{
    public partial class PaginationBar : UserControl
    {
        private static readonly SolidColorBrush ActiveBg = FreezeBrush("#2563EB");
        private static readonly SolidColorBrush ActiveBorder = FreezeBrush("#1D4ED8");
        private static readonly SolidColorBrush ActiveFg = FreezeBrush("#FFFFFF");
        private static readonly SolidColorBrush NormalBg = FreezeBrush("#FFFFFF");
        private static readonly SolidColorBrush NormalBorder = FreezeBrush("#CBD5E1");
        private static readonly SolidColorBrush NormalFg = FreezeBrush("#334155");
        private static readonly SolidColorBrush EllipsisFg = FreezeBrush("#94A3B8");

        private bool _suppressEvents;
        private int _totalCount;
        private int _totalPages = 1;

        public int CurrentPage { get; private set; } = 1;
        public int PageSize { get; private set; } = 20;
        public int Offset => Math.Max(0, (CurrentPage - 1) * PageSize);

        public event EventHandler? PageChanged;

        public PaginationBar()
        {
            InitializeComponent();
            RenderControls();
        }

        public void SetDefaultPageSize(int pageSize)
        {
            _suppressEvents = true;
            try
            {
                PageSize = Math.Max(1, pageSize);
                for (int i = 0; i < CbPageSize.Items.Count; i++)
                {
                    if (CbPageSize.Items[i] is ComboBoxItem item &&
                        int.TryParse(item.Tag?.ToString(), out int tagVal) &&
                        tagVal == PageSize)
                    {
                        CbPageSize.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        public void ResetToFirstPage()
        {
            CurrentPage = 1;
        }

        /// <summary>
        /// Cập nhật tổng số bản ghi từ truy vấn DB (hoặc bộ nhớ) và tính lại số trang.
        /// Trả về true nếu CurrentPage bị kẹp lại (ví dụ đang ở trang 5 nhưng kết quả mới chỉ còn 2 trang).
        /// </summary>
        public bool UpdateState(int totalCount)
        {
            _totalCount = Math.Max(0, totalCount);
            _totalPages = Math.Max(1, (int)Math.Ceiling(_totalCount / (double)PageSize));
            bool clamped = false;
            if (CurrentPage > _totalPages)
            {
                CurrentPage = _totalPages;
                clamped = true;
            }
            else if (CurrentPage < 1)
            {
                CurrentPage = 1;
                clamped = true;
            }

            RenderControls();
            return clamped;
        }

        private void RenderControls()
        {
            if (LblRangeInfo == null) return;

            if (_totalCount == 0)
            {
                LblRangeInfo.Text = "Chưa có dữ liệu (0 bản ghi)";
            }
            else
            {
                int from = Offset + 1;
                int to = Math.Min(_totalCount, Offset + PageSize);
                LblRangeInfo.Text = $"Hiển thị {from:N0} – {to:N0} / {_totalCount:N0} bản ghi";
            }

            BtnFirst.IsEnabled = CurrentPage > 1;
            BtnPrev.IsEnabled = CurrentPage > 1;
            BtnNext.IsEnabled = CurrentPage < _totalPages;
            BtnLast.IsEnabled = CurrentPage < _totalPages;

            TxtJumpPage.Text = CurrentPage.ToString();
            LblTotalPages.Text = $"/ {_totalPages:N0}";

            PanelPageNumbers.Children.Clear();
            foreach (int p in BuildPageWindow(CurrentPage, _totalPages))
            {
                if (p < 0)
                {
                    PanelPageNumbers.Children.Add(new TextBlock
                    {
                        Text = "…",
                        Foreground = EllipsisFg,
                        FontWeight = FontWeights.Bold,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 6, 0)
                    });
                    continue;
                }

                bool isCurrent = p == CurrentPage;
                var btn = new Button
                {
                    Content = p.ToString(),
                    MinWidth = 30,
                    Height = 28,
                    MinHeight = 28,
                    Padding = new Thickness(7, 0, 7, 0),
                    Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 12,
                    FontWeight = isCurrent ? FontWeights.Bold : FontWeights.SemiBold,
                    Background = isCurrent ? ActiveBg : NormalBg,
                    BorderBrush = isCurrent ? ActiveBorder : NormalBorder,
                    Foreground = isCurrent ? ActiveFg : NormalFg,
                    Tag = p
                };
                btn.Click += PageNumberBtn_Click;
                PanelPageNumbers.Children.Add(btn);
            }
        }

        private static List<int> BuildPageWindow(int current, int total)
        {
            var pages = new List<int>();
            if (total <= 7)
            {
                for (int i = 1; i <= total; i++) pages.Add(i);
                return pages;
            }

            pages.Add(1);
            if (current > 4) pages.Add(-1);

            int start = Math.Max(2, current - 1);
            int end = Math.Min(total - 1, current + 1);
            if (current <= 4) { start = 2; end = 5; }
            else if (current >= total - 3) { start = total - 4; end = total - 1; }

            for (int i = start; i <= end; i++) pages.Add(i);

            if (current < total - 3) pages.Add(-1);
            pages.Add(total);
            return pages;
        }

        private void GoToPage(int targetPage)
        {
            int clamped = Math.Clamp(targetPage, 1, _totalPages);
            if (clamped == CurrentPage)
            {
                TxtJumpPage.Text = CurrentPage.ToString();
                return;
            }
            CurrentPage = clamped;
            RenderControls();
            if (!_suppressEvents)
                PageChanged?.Invoke(this, EventArgs.Empty);
        }

        private void PageNumberBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: int p })
                GoToPage(p);
        }

        private void BtnFirst_Click(object sender, RoutedEventArgs e) => GoToPage(1);
        private void BtnPrev_Click(object sender, RoutedEventArgs e) => GoToPage(CurrentPage - 1);
        private void BtnNext_Click(object sender, RoutedEventArgs e) => GoToPage(CurrentPage + 1);
        private void BtnLast_Click(object sender, RoutedEventArgs e) => GoToPage(_totalPages);

        private void CbPageSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || !IsLoaded) return;
            if (CbPageSize.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Tag?.ToString(), out int newSize) &&
                newSize > 0 && newSize != PageSize)
            {
                PageSize = newSize;
                CurrentPage = 1;
                _totalPages = Math.Max(1, (int)Math.Ceiling(_totalCount / (double)PageSize));
                RenderControls();
                PageChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void TxtJumpPage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyJumpInput();
                e.Handled = true;
            }
        }

        private void TxtJumpPage_LostFocus(object sender, RoutedEventArgs e) => ApplyJumpInput();

        private void ApplyJumpInput()
        {
            if (int.TryParse(TxtJumpPage.Text.Trim(), out int target))
                GoToPage(target);
            else
                TxtJumpPage.Text = CurrentPage.ToString();
        }

        private static SolidColorBrush FreezeBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }
    }
}
