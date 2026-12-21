using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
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
        // Fast path: stream raw OOXML zip entries directly without building ClosedXML DOM or evaluating formulas.
        try
        {
            return BuildExcelPreviewFastOoxml(fileName, mime, content);
        }
        catch
        {
            // Safe fallback to ClosedXML for unusual/non-standard workbooks.
            return BuildExcelPreviewClosedXmlFallback(fileName, mime, content);
        }
    }

    private static DocumentPreviewResult BuildExcelPreviewFastOoxml(string fileName, string mime, byte[] content)
    {
        using var ms = new MemoryStream(content, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

        var sharedStrings = ReadSharedStrings(zip);
        var sheetEntries = ResolveWorksheetTargets(zip);
        var sheets = new List<DocumentPreviewSheet>(sheetEntries.Count);

        foreach (var (name, entryPath) in sheetEntries)
        {
            var entry = FindZipEntry(zip, entryPath);
            if (entry == null)
            {
                sheets.Add(new DocumentPreviewSheet(name, 0, 0, false, Array.Empty<IReadOnlyList<string>>()));
                continue;
            }

            sheets.Add(ReadWorksheetFast(entry, name, sharedStrings));
        }

        return new DocumentPreviewResult(fileName, "spreadsheet", mime, Sheets: sheets);
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var entry = FindZipEntry(zip, "xl/sharedStrings.xml");
        if (entry == null) return [];

        var result = new List<string>(256);
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, CreateXmlSettings());

        var sb = new StringBuilder();
        bool inSi = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "si")
                {
                    inSi = true;
                    sb.Clear();
                }
                else if (inSi && reader.LocalName == "t")
                {
                    if (!reader.IsEmptyElement)
                        sb.Append(reader.ReadElementContentAsString());
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si")
            {
                result.Add(sb.ToString());
                inSi = false;
            }
        }
        return result;
    }

    private static List<(string Name, string EntryPath)> ResolveWorksheetTargets(ZipArchive zip)
    {
        var relsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var relsEntry = FindZipEntry(zip, "xl/_rels/workbook.xml.rels");
        if (relsEntry != null)
        {
            using var rs = relsEntry.Open();
            var relsDoc = XDocument.Load(rs);
            foreach (var rel in relsDoc.Descendants().Where(e => e.Name.LocalName == "Relationship"))
            {
                var id = (string?)rel.Attribute("Id");
                var target = (string?)rel.Attribute("Target");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(target)) continue;
                var normalized = target.Replace('\\', '/').TrimStart('/');
                if (!normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    normalized = "xl/" + normalized;
                relsMap[id] = normalized;
            }
        }

        var wbEntry = FindZipEntry(zip, "xl/workbook.xml");
        if (wbEntry == null) return [];

        var list = new List<(string Name, string EntryPath)>();
        using var ws = wbEntry.Open();
        var wbDoc = XDocument.Load(ws);
        XNamespace rNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        int idx = 1;
        foreach (var sh in wbDoc.Descendants().Where(e => e.Name.LocalName == "sheet"))
        {
            var name = (string?)sh.Attribute("name") ?? $"Sheet{idx}";
            var rid = (string?)sh.Attribute(rNs + "id") ?? (string?)sh.Attribute("id");
            var path = rid != null && relsMap.TryGetValue(rid, out var mapped)
                ? mapped
                : $"xl/worksheets/sheet{idx}.xml";
            list.Add((name, path));
            idx++;
        }
        return list;
    }

    private static DocumentPreviewSheet ReadWorksheetFast(ZipArchiveEntry entry, string name, List<string> sharedStrings)
    {
        var rows = new List<IReadOnlyList<string>>(Math.Min(64, MaxSheetRows));
        int maxColSeen = 0;
        int totalRows = 0;
        bool truncated = false;

        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, CreateXmlSettings());

        List<string>? currentRow = null;
        int currentRowIndex = -1;
        int currentColIndex = -1;
        string? cellType = null;
        string? cellValue = null;
        StringBuilder? inlineBuf = null;
        bool inInlineT = false;
        bool inValue = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "dimension":
                        // Optional hint: e.g. ref="A1:Z500"
                        var dimRef = reader.GetAttribute("ref");
                        if (!string.IsNullOrEmpty(dimRef))
                        {
                            var colon = dimRef.IndexOf(':');
                            if (colon > 0)
                            {
                                ParseCellRef(dimRef[(colon + 1)..], out int dimRow, out int dimCol);
                                if (dimRow > totalRows) totalRows = dimRow;
                                if (dimCol > maxColSeen) maxColSeen = dimCol;
                            }
                        }
                        break;

                    case "row":
                        totalRows = Math.Max(totalRows, rows.Count + 1);
                        if (rows.Count >= MaxSheetRows)
                        {
                            truncated = true;
                            break;
                        }
                        var rAttr = reader.GetAttribute("r");
                        currentRowIndex = int.TryParse(rAttr, out int rNum) ? rNum : rows.Count + 1;
                        currentRow = new List<string>(Math.Min(maxColSeen, MaxSheetCols));
                        currentColIndex = -1;
                        break;

                    case "c" when currentRow != null && rows.Count < MaxSheetRows:
                        var refAttr = reader.GetAttribute("r");
                        if (!string.IsNullOrEmpty(refAttr))
                        {
                            ParseCellRef(refAttr, out _, out int colNum);
                            currentColIndex = colNum - 1;
                        }
                        else
                        {
                            currentColIndex++;
                        }
                        cellType = reader.GetAttribute("t");
                        cellValue = null;
                        inlineBuf = null;
                        inInlineT = false;
                        inValue = false;
                        if (currentColIndex + 1 > maxColSeen) maxColSeen = currentColIndex + 1;
                        if (currentColIndex >= MaxSheetCols) truncated = true;
                        break;

                    case "v" when currentRow != null && currentColIndex >= 0 && currentColIndex < MaxSheetCols:
                        inValue = true;
                        break;

                    case "t" when currentRow != null && currentColIndex >= 0 && currentColIndex < MaxSheetCols && cellType == "inlineStr":
                        inInlineT = true;
                        inlineBuf ??= new StringBuilder();
                        break;
                }
            }
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA)
            {
                if (inValue)
                {
                    cellValue = (cellValue ?? "") + reader.Value;
                }
                else if (inInlineT && inlineBuf != null)
                {
                    inlineBuf.Append(reader.Value);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                switch (reader.LocalName)
                {
                    case "v":
                        inValue = false;
                        break;
                    case "t":
                        inInlineT = false;
                        break;
                    case "c" when currentRow != null && currentColIndex >= 0 && currentColIndex < MaxSheetCols:
                        var text = ResolveFastCellText(cellType, cellValue, inlineBuf, sharedStrings);
                        while (currentRow.Count <= currentColIndex)
                            currentRow.Add("");
                        currentRow[currentColIndex] = text;
                        cellType = null;
                        cellValue = null;
                        inlineBuf = null;
                        inValue = false;
                        inInlineT = false;
                        break;
                    case "row" when currentRow != null:
                        rows.Add(currentRow);
                        if (rows.Count > totalRows) totalRows = rows.Count;
                        currentRow = null;
                        break;
                }
            }

            if (truncated && rows.Count >= MaxSheetRows)
            {
                break;
            }
        }

        // Normalize column count for display (capped at MaxSheetCols).
        int displayCols = Math.Min(maxColSeen, MaxSheetCols);
        if (maxColSeen > MaxSheetCols) truncated = true;
        if (totalRows < rows.Count) totalRows = rows.Count;

        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r is List<string> list && list.Count < displayCols)
            {
                while (list.Count < displayCols) list.Add("");
            }
        }

        return new DocumentPreviewSheet(name, totalRows, maxColSeen, truncated, rows);
    }

    private static string ResolveFastCellText(
        string? cellType,
        string? rawValue,
        StringBuilder? inlineBuf,
        List<string> sharedStrings)
    {
        if (cellType == "inlineStr")
            return inlineBuf?.ToString() ?? "";

        if (string.IsNullOrEmpty(rawValue))
            return "";

        return cellType switch
        {
            "s" when int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ssIdx)
                     && ssIdx >= 0 && ssIdx < sharedStrings.Count => sharedStrings[ssIdx],
            "b" => rawValue == "1" ? "TRUE" : "FALSE",
            "str" or "e" => rawValue,
            _ => FormatNumericOrRaw(rawValue)
        };
    }

    private static string FormatNumericOrRaw(string rawValue)
    {
        if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
        {
            if (Math.Abs(num) < 1e15)
            {
                if (Math.Abs(num - Math.Round(num)) < 1e-9)
                    return num.ToString("#,##0", CultureInfo.InvariantCulture);
                return num.ToString("#,##0.##", CultureInfo.InvariantCulture);
            }
        }
        return rawValue;
    }

    private static void ParseCellRef(string cellRef, out int row, out int col)
    {
        row = 0;
        col = 0;
        foreach (char ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z')
                col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z')
                col = col * 26 + (ch - 'a' + 1);
            else if (ch is >= '0' and <= '9')
                row = row * 10 + (ch - '0');
        }
    }

    private static ZipArchiveEntry? FindZipEntry(ZipArchive zip, string path)
    {
        return zip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
    }

    private static XmlReaderSettings CreateXmlSettings() => new()
    {
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        DtdProcessing = DtdProcessing.Prohibit
    };

    private static DocumentPreviewResult BuildExcelPreviewClosedXmlFallback(string fileName, string mime, byte[] content)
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
                        rowCells[c] = FormatCellFast(ws.Cell(rowNum, firstCol + c));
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

    private static string FormatCellFast(IXLCell cell)
    {
        try
        {
            var val = cell.CachedValue;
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
