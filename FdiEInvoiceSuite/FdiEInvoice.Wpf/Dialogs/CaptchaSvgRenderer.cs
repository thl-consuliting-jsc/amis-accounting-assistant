using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace FdiEInvoice.Wpf.Dialogs;

internal static class CaptchaSvgRenderer
{
    public static void Render(string svgContent, Canvas canvas)
    {
        canvas.Children.Clear();
        if (string.IsNullOrWhiteSpace(svgContent))
            throw new FormatException("Cổng TCT không trả về ảnh captcha.");

        var root = XDocument.Parse(svgContent).Root
            ?? throw new FormatException("Ảnh captcha không có nội dung SVG.");

        if (double.TryParse((string?)root.Attribute("width"), NumberStyles.Float, CultureInfo.InvariantCulture, out double width) && width > 0)
            canvas.Width = width;
        if (double.TryParse((string?)root.Attribute("height"), NumberStyles.Float, CultureInfo.InvariantCulture, out double height) && height > 0)
            canvas.Height = height;

        var converter = new BrushConverter();
        foreach (var element in root.Descendants())
        {
            if (!element.Name.LocalName.Equals("path", StringComparison.OrdinalIgnoreCase)) continue;
            string? data = (string?)element.Attribute("d");
            if (string.IsNullOrWhiteSpace(data)) continue;

            string? fillValue = (string?)element.Attribute("fill");
            string? strokeValue = (string?)element.Attribute("stroke");
            double strokeWidth = double.TryParse((string?)element.Attribute("stroke-width"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double parsedWidth) && parsedWidth > 0 ? parsedWidth : 1.0;

            Brush? fill = !string.IsNullOrWhiteSpace(fillValue) && !fillValue.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? (Brush?)converter.ConvertFromString(fillValue) : null;
            Brush? stroke = !string.IsNullOrWhiteSpace(strokeValue) && !strokeValue.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? (Brush?)converter.ConvertFromString(strokeValue) : null;

            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(data),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = stroke == null ? 0 : strokeWidth
            });
        }

        if (canvas.Children.Count == 0)
            throw new FormatException("Ảnh captcha không có nét chữ để lưu.");
    }
}
