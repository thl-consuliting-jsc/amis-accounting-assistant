using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed class ThlVatTemplateSpec
{
    [JsonPropertyName("sheets")] public List<ThlVatSheetSpec> Sheets { get; set; } = [];
}

public sealed class ThlVatSheetSpec
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("maxCol")] public int MaxCol { get; set; }
    [JsonPropertyName("showGridLines")] public bool ShowGridLines { get; set; }
    [JsonPropertyName("tabColor")] public string? TabColor { get; set; }
    [JsonPropertyName("freezeRows")] public int FreezeRows { get; set; }
    [JsonPropertyName("freezeCols")] public int FreezeCols { get; set; }
    [JsonPropertyName("merges")] public List<string> Merges { get; set; } = [];
    [JsonPropertyName("colWidths")] public List<double> ColWidths { get; set; } = [];
    [JsonPropertyName("rowHeights")] public Dictionary<string, double> RowHeights { get; set; } = [];
    [JsonPropertyName("headerCells")] public List<ThlVatCellSpec> HeaderCells { get; set; } = [];
    [JsonPropertyName("protoRows")] public Dictionary<string, List<ThlVatStyleSpec>> ProtoRows { get; set; } = [];
}

public sealed class ThlVatCellSpec
{
    [JsonPropertyName("r")] public int R { get; set; }
    [JsonPropertyName("c")] public int C { get; set; }
    [JsonPropertyName("t")] public string? T { get; set; }
    [JsonPropertyName("s")] public ThlVatStyleSpec? S { get; set; }
}

public sealed class ThlVatStyleSpec
{
    [JsonPropertyName("fn")] public string? FontName { get; set; }
    [JsonPropertyName("fs")] public double? FontSize { get; set; }
    [JsonPropertyName("b")] public bool? Bold { get; set; }
    [JsonPropertyName("i")] public bool? Italic { get; set; }
    [JsonPropertyName("fg")] public string? FontColor { get; set; }
    [JsonPropertyName("bg")] public string? BgColor { get; set; }
    [JsonPropertyName("nf")] public string? NumFormat { get; set; }
    [JsonPropertyName("h")] public string? HAlign { get; set; }
    [JsonPropertyName("v")] public string? VAlign { get; set; }
    [JsonPropertyName("w")] public bool? Wrap { get; set; }
    [JsonPropertyName("bt")] public string? BorderTop { get; set; }
    [JsonPropertyName("bb")] public string? BorderBottom { get; set; }
    [JsonPropertyName("bl")] public string? BorderLeft { get; set; }
    [JsonPropertyName("br")] public string? BorderRight { get; set; }
}

public static class ThlVatTemplateBuilder
{
    private const string SpecFileName = "thl_vat_template.json";
    private static readonly Lazy<ThlVatTemplateSpec?> CachedSpec = new(LoadSpec);

    private static ThlVatTemplateSpec? LoadSpec()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "AccountingFlowTemplates", SpecFileName);
        if (!File.Exists(path))
        {
            var alt = Path.Combine(AppContext.BaseDirectory, "Templates", SpecFileName);
            if (!File.Exists(alt)) return null;
            path = alt;
        }
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ThlVatTemplateSpec>(json);
    }

    public static bool HasTemplate => CachedSpec.Value != null;

    public static (XLWorkbook Workbook, Dictionary<string, ThlVatSheetSpec> SheetSpecs) BuildWorkbook()
    {
        var spec = CachedSpec.Value;
        var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Times New Roman";
        wb.Style.Font.FontSize = 10;

        var map = new Dictionary<string, ThlVatSheetSpec>(StringComparer.Ordinal);
        if (spec == null) return (wb, map);

        foreach (var sh in spec.Sheets)
        {
            var ws = wb.AddWorksheet(sh.Name);
            ws.ShowGridLines = sh.ShowGridLines;
            if (!string.IsNullOrWhiteSpace(sh.TabColor))
                ws.TabColor = XLColor.FromHtml(sh.TabColor);
            if (sh.FreezeRows > 0 || sh.FreezeCols > 0)
                ws.SheetView.Freeze(sh.FreezeRows, sh.FreezeCols);

            for (int c = 0; c < sh.ColWidths.Count; c++)
                ws.Column(c + 1).Width = sh.ColWidths[c];

            foreach (var (rKey, h) in sh.RowHeights)
            {
                if (int.TryParse(rKey, out var rNum) && h > 0)
                    ws.Row(rNum).Height = h;
            }

            foreach (var cellSpec in sh.HeaderCells)
            {
                var cell = ws.Cell(cellSpec.R, cellSpec.C);
                if (cellSpec.T != null)
                {
                    if (sh.Name == "THUẾ GTGT" && cellSpec.R == 9 && int.TryParse(cellSpec.T, out var colIdx))
                        cell.Value = colIdx;
                    else
                        cell.Value = cellSpec.T;
                }
                if (cellSpec.S != null)
                    ApplyStyle(cell.Style, cellSpec.S);
            }

            foreach (var merge in sh.Merges)
                ws.Range(merge).Merge();

            // Pre-apply prototype row styles for PB VAT rows 8..12 so formatting is exact
            if (sh.Name == "PB VAT")
            {
                ApplyProtoRow(ws, sh, 8, 8);
                ApplyProtoRow(ws, sh, 8, 9);
                ApplyProtoRow(ws, sh, 8, 10);
                ApplyProtoRow(ws, sh, 8, 11);
                ApplyProtoRow(ws, sh, 12, 12);
            }

            map[sh.Name] = sh;
        }

        // Cross-sheet company header links matching original template structure
        if (wb.Worksheets.TryGetWorksheet("PB VAT", out var wsPb))
        {
            wsPb.Cell(1, 2).FormulaA1 = "='THUẾ GTGT'!B1";
            wsPb.Cell(2, 2).FormulaA1 = "='THUẾ GTGT'!B2";
            wsPb.Cell(3, 2).FormulaA1 = "='THUẾ GTGT'!B3";
        }
        if (wb.Worksheets.TryGetWorksheet("Đầu vào", out var wsIn))
        {
            wsIn.Cell(1, 2).FormulaA1 = "='THUẾ GTGT'!B1";
            wsIn.Cell(2, 2).FormulaA1 = "='THUẾ GTGT'!B2";
            wsIn.Cell(3, 2).FormulaA1 = "='THUẾ GTGT'!B3";
        }
        if (wb.Worksheets.TryGetWorksheet("Đầu ra", out var wsOut))
        {
            wsOut.Cell(1, 2).FormulaA1 = "='THUẾ GTGT'!B1";
            wsOut.Cell(2, 2).FormulaA1 = "='THUẾ GTGT'!B2";
            wsOut.Cell(3, 2).FormulaA1 = "='THUẾ GTGT'!B3";
        }

        return (wb, map);
    }

    public static void ApplyProtoRow(IXLWorksheet ws, ThlVatSheetSpec? sh, int protoRowKey, int targetRow)
    {
        if (sh == null || !sh.ProtoRows.TryGetValue(protoRowKey.ToString(), out var cols)) return;
        for (int c = 0; c < cols.Count; c++)
            ApplyStyle(ws.Cell(targetRow, c + 1).Style, cols[c]);
        if (sh.RowHeights.TryGetValue(protoRowKey.ToString(), out var h) && h > 0)
            ws.Row(targetRow).Height = h;
    }

    private static void ApplyStyle(IXLStyle style, ThlVatStyleSpec s)
    {
        style.Font.FontName = string.IsNullOrEmpty(s.FontName) ? "Times New Roman" : s.FontName;
        style.Font.FontSize = s.FontSize ?? 10.0;
        if (s.Bold == true) style.Font.Bold = true;
        if (s.Italic == true) style.Font.Italic = true;
        if (!string.IsNullOrEmpty(s.FontColor))
            style.Font.FontColor = XLColor.FromHtml(s.FontColor);
        if (!string.IsNullOrEmpty(s.BgColor))
        {
            style.Fill.PatternType = XLFillPatternValues.Solid;
            style.Fill.BackgroundColor = XLColor.FromHtml(s.BgColor);
        }
        if (!string.IsNullOrEmpty(s.NumFormat))
            style.NumberFormat.Format = s.NumFormat;
        if (!string.IsNullOrEmpty(s.HAlign) && Enum.TryParse<XLAlignmentHorizontalValues>(s.HAlign, out var ha))
            style.Alignment.Horizontal = ha;
        if (!string.IsNullOrEmpty(s.VAlign) && Enum.TryParse<XLAlignmentVerticalValues>(s.VAlign, out var va))
            style.Alignment.Vertical = va;
        if (s.Wrap == true) style.Alignment.WrapText = true;
        if (!string.IsNullOrEmpty(s.BorderTop) && Enum.TryParse<XLBorderStyleValues>(s.BorderTop, out var bt))
            style.Border.TopBorder = bt;
        if (!string.IsNullOrEmpty(s.BorderBottom) && Enum.TryParse<XLBorderStyleValues>(s.BorderBottom, out var bb))
            style.Border.BottomBorder = bb;
        if (!string.IsNullOrEmpty(s.BorderLeft) && Enum.TryParse<XLBorderStyleValues>(s.BorderLeft, out var bl))
            style.Border.LeftBorder = bl;
        if (!string.IsNullOrEmpty(s.BorderRight) && Enum.TryParse<XLBorderStyleValues>(s.BorderRight, out var br))
            style.Border.RightBorder = br;
    }
}
