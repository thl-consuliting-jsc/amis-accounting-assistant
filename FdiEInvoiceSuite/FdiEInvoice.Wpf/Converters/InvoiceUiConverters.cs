using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace FdiEInvoice.Wpf.Converters
{
    public sealed class TthaiToLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is int t ? t switch
            {
                1 => "Mới",
                2 => "Thay thế",
                3 => "Điều chỉnh",
                4 => "Bị thay thế",
                5 => "Bị điều chỉnh",
                6 => "Đã hủy",
                _ => $"TT {t}"
            } : "—";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class TthaiToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isFg = string.Equals(parameter?.ToString(), "fg", StringComparison.OrdinalIgnoreCase);
            int t = value is int i ? i : 0;

            string hex = t switch
            {
                1 => isFg ? "#047857" : "#ECFDF5",
                2 or 3 => isFg ? "#1D4ED8" : "#EFF6FF",
                4 or 5 => isFg ? "#B45309" : "#FFFBEB",
                6 => isFg ? "#B91C1C" : "#FEF2F2",
                _ => isFg ? "#475569" : "#F1F5F9"
            };
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class StatusTextToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isFg = string.Equals(parameter?.ToString(), "fg", StringComparison.OrdinalIgnoreCase);
            string s = (value?.ToString() ?? "").Trim();

            string hex;
            if (s.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("thất bại", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("ngừng", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("bỏ trốn", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("khóa", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("rủi ro", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("không chấp nhận", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("từ chối", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("lỗi", StringComparison.OrdinalIgnoreCase))
            {
                hex = isFg ? "#B91C1C" : "#FEF2F2";
            }
            else if (s.Contains("COMPLETED", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("đang hoạt động", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("chấp nhận", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("thành công", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("hoàn thành", StringComparison.OrdinalIgnoreCase))
            {
                hex = isFg ? "#047857" : "#ECFDF5";
            }
            else if (s.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("IN_PROGRESS", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("đang đồng bộ", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("tiếp nhận", StringComparison.OrdinalIgnoreCase) ||
                     s.Contains("tạm", StringComparison.OrdinalIgnoreCase))
            {
                hex = isFg ? "#B45309" : "#FFFBEB";
            }
            else
            {
                hex = isFg ? "#475569" : "#F1F5F9";
            }

            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is Visibility v && v == Visibility.Visible;
    }

    public sealed class PositiveIntToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class ZeroIntToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int n && n > 0 ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class StatusTextToVnLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string s = (value?.ToString() ?? "").Trim();
            return s.ToUpperInvariant() switch
            {
                "COMPLETED" => "Hoàn thành",
                "IN_PROGRESS" or "RUNNING" => "Đang đồng bộ",
                "ERROR" or "FAILED" => "Thất bại",
                "" => "--",
                _ => s
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
