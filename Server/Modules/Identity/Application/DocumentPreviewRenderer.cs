using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.Identity.Application;

public sealed record DocumentPreviewSheet(
    string Name,
    int TotalRows,
    int TotalColumns,
    bool Truncated,
    IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record DocumentPreviewResult(
    string FileName,
    string Kind, // "spreadsheet" | "text" | "pdf" | "image" | "unsupported"
    string ContentType,
    IReadOnlyList<DocumentPreviewSheet>? Sheets = null,
    string? TextContent = null,
    string? Message = null);

public static class DocumentPreviewRenderer
{
    private const int MaxSheetRows = 300;
    private const int MaxSheetCols = 40;
    private const int MaxTextChars = 120_000;

    public static string ResolveMimeType(string fileName, string? fallback = null)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12",
            ".xls" => "application/vnd.ms-excel",
            ".csv" => "text/csv; charset=utf-8",
            ".txt" or ".log" => "text/plain; charset=utf-8",
            ".xml" => "application/xml; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => string.IsNullOrWhiteSpace(fallback) ? "application/octet-stream" : fallback
        };
    }

    public static async Task<DocumentPreviewResult> BuildPreviewAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        await using (content)
        await using (var ms = new MemoryStream())
        {
            await content.CopyToAsync(ms, ct);
            return BuildPreview(fileName, ms.ToArray());
        }
    }

    public static DocumentPreviewResult BuildPreview(string fileName, byte[] content)
    {
        var safeName = fileName ?? "";
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var mime = ResolveMimeType(safeName);

        if (ext == ".pdf")
            return new DocumentPreviewResult(safeName, "pdf", mime);

        if (ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")
            return new DocumentPreviewResult(safeName, "image", mime);

        if (ext is ".xlsx" or ".xlsm")
            return BuildExcelPreview(safeName, mime, content);

        if (ext == ".csv")
            return BuildCsvPreview(safeName, mime, content);

        if (ext is ".txt" or ".xml" or ".json" or ".log")
        {
            var text = Encoding.UTF8.GetString(content);
            if (text.Length > MaxTextChars)
                text = text[..MaxTextChars] + "\n\n... (đã rút gọn nội dung hiển thị, bấm Tải xuống để xem toàn bộ)";
            return new DocumentPreviewResult(safeName, "text", mime, TextContent: text);
        }

        return new DocumentPreviewResult(
            safeName,
            "unsupported",
            mime,
            Message: $"Định dạng \"{ext}\" chưa hỗ trợ xem trực tiếp trên trình duyệt. Vui lòng bấm Tải xuống để mở bằng ứng dụng trên máy.");
    }

    private static DocumentPreviewResult BuildExcelPreview(string fileName, string mime, byte[] content)
    {
        try
        {
            using var ms = new MemoryStream(content, writable: false);
            using var wb = new XLWorkbook(ms);
            var sheets = new List<DocumentPreviewSheet>(wb.Worksheets.Count);

            foreach (var ws in wb.Worksheets)
            {
                var used = ws.RangeUsed();
                if (used == null)
                {
                    sheets.Add(new DocumentPreviewSheet(ws.Name, 0, 0, false, Array.Empty<IReadOnlyList<string>>()));
                    continue;
                }

                int firstRow = used.RangeAddress.FirstAddress.RowNumber;
                int lastRow = used.RangeAddress.LastAddress.RowNumber;
                int firstCol = used.RangeAddress.FirstAddress.ColumnNumber;
                int lastCol = used.RangeAddress.LastAddress.ColumnNumber;

                int totalRows = lastRow - firstRow + 1;
                int totalCols = lastCol - firstCol + 1;
                int takeRows = Math.Min(totalRows, MaxSheetRows);
                int takeCols = Math.Min(totalCols, MaxSheetCols);
                bool truncated = totalRows > takeRows || totalCols > takeCols;

                var rows = new List<IReadOnlyList<string>>(takeRows);
                for (int r = 0; r < takeRows; r++)
                {
                    var rowCells = new string[takeCols];
                    int rowNum = firstRow + r;
                    for (int c = 0; c < takeCols; c++)
                    {
                        rowCells[c] = FormatCell(ws.Cell(rowNum, firstCol + c));
                    }
                    rows.Add(rowCells);
                }

                sheets.Add(new DocumentPreviewSheet(ws.Name, totalRows, totalCols, truncated, rows));
            }

            return new DocumentPreviewResult(fileName, "spreadsheet", mime, Sheets: sheets);
        }
        catch (Exception ex)
        {
            return new DocumentPreviewResult(
                fileName,
                "unsupported",
                mime,
                Message: $"Không đọc được nội dung bảng tính để xem trước ({ex.Message}). Bạn vẫn có thể bấm Tải xuống.");
        }
    }

    private static DocumentPreviewResult BuildCsvPreview(string fileName, string mime, byte[] content)
    {
        var text = Encoding.UTF8.GetString(content);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int totalRows = lines.Length;
        int takeRows = Math.Min(totalRows, MaxSheetRows);
        var rows = new List<IReadOnlyList<string>>(takeRows);
        int maxCols = 0;

        for (int i = 0; i < takeRows; i++)
        {
            var cols = ParseCsvLine(lines[i]);
            if (cols.Count > MaxSheetCols) cols = cols.Take(MaxSheetCols).ToList();
            if (cols.Count > maxCols) maxCols = cols.Count;
            rows.Add(cols);
        }

        var sheet = new DocumentPreviewSheet(
            "CSV",
            totalRows,
            maxCols,
            totalRows > takeRows,
            rows);

        return new DocumentPreviewResult(fileName, "spreadsheet", mime, Sheets: [sheet]);
    }

    private static string FormatCell(IXLCell cell)
    {
        try
        {
            var formatted = cell.GetFormattedString();
            if (!string.IsNullOrEmpty(formatted)) return formatted;
        }
        catch { }

        try
        {
            var val = cell.Value;
            if (val.IsBlank) return "";
            if (val.IsDateTime) return val.GetDateTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            if (val.IsNumber) return val.GetNumber().ToString("#,##0.##", CultureInfo.InvariantCulture);
            return val.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static List<string> ParseCsvLine(string line)
    {
        var cols = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == ',' && !inQuotes)
            {
                cols.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }
        cols.Add(sb.ToString());
        return cols;
    }
}
