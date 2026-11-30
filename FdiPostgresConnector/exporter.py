import openpyxl
from openpyxl.styles import Font, PatternFill, Alignment, Border, Side
from openpyxl.utils import get_column_letter
import io

HEADER_FILL = PatternFill(start_color="1F497D", end_color="1F497D", fill_type="solid")
HEADER_FONT = Font(name="Arial", size=11, bold=True, color="FFFFFF")
TITLE_FONT = Font(name="Arial", size=16, bold=True, color="1F497D")
SUBTITLE_FONT = Font(name="Arial", size=10, italic=True, color="595959")
TOTAL_FONT = Font(name="Arial", size=11, bold=True, color="000000")
TOTAL_FILL = PatternFill(start_color="D9E1F2", end_color="D9E1F2", fill_type="solid")

THIN_BORDER = Border(
    left=Side(style='thin', color='BFBFBF'),
    right=Side(style='thin', color='BFBFBF'),
    top=Side(style='thin', color='BFBFBF'),
    bottom=Side(style='thin', color='BFBFBF')
)

def export_invoices_excel(invoices, machine_name="Máy A"):
    """Tạo file Excel bảng kê hóa đơn chuyên nghiệp"""
    wb = openpyxl.Workbook()
    ws = wb.active
    ws.title = "Danh Sach Hoa Don"
    ws.views.sheetView[0].showGridLines = True

    # Title
    ws.merge_cells("A1:K1")
    ws["A1"] = "BẢNG KÊ DANH SÁCH HÓA ĐƠN ĐIỆN TỬ"
    ws["A1"].font = TITLE_FONT
    ws["A1"].alignment = Alignment(horizontal="center", vertical="center")

    ws.merge_cells("A2:K2")
    ws["A2"] = f"Nguồn dữ liệu: Trích xuất trực tiếp từ CSDL PostgreSQL ({machine_name})"
    ws["A2"].font = SUBTITLE_FONT
    ws["A2"].alignment = Alignment(horizontal="center", vertical="center")

    headers = [
        ("STT", 6, "center"),
        ("Loại HĐ", 12, "center"),
        ("Mẫu số", 10, "center"),
        ("Ký hiệu", 12, "center"),
        ("Số HĐ", 12, "center"),
        ("Ngày lập", 14, "center"),
        ("MST Người bán", 16, "center"),
        ("Tên đơn vị bán", 32, "left"),
        ("Tên người mua", 28, "left"),
        ("Tiền trước thuế (VNĐ)", 20, "right"),
        ("Tiền thuế (VNĐ)", 16, "right"),
        ("Tổng tiền TT (VNĐ)", 22, "right")
    ]

    header_row = 4
    for col_idx, (title, width, align) in enumerate(headers, start=1):
        cell = ws.cell(row=header_row, column=col_idx, value=title)
        cell.font = HEADER_FONT
        cell.fill = HEADER_FILL
        cell.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        cell.border = THIN_BORDER
        ws.column_dimensions[get_column_letter(col_idx)].width = width

    ws.row_dimensions[header_row].height = 28

    curr_row = 5
    tot_before_tax = 0.0
    tot_tax = 0.0
    tot_amount = 0.0

    for idx, inv in enumerate(invoices, start=1):
        inv_type_vi = "Mua vào" if inv.get("invoiceType") == "PURCHASE" else "Bán ra"
        pre_tax = float(inv.get("tgtcthue") or 0.0)
        tax = float(inv.get("tgtthue") or 0.0)
        total = float(inv.get("tgttthue") or 0.0)

        tot_before_tax += pre_tax
        tot_tax += tax
        tot_amount += total

        vals = [
            idx,
            inv_type_vi,
            inv.get("khmshdon") or "",
            inv.get("khhdon") or "",
            inv.get("shdon") or "",
            str(inv.get("tdlap") or "")[:10],
            inv.get("nbanMst") or "",
            inv.get("nbanTen") or "",
            inv.get("nmuaTen") or "",
            pre_tax,
            tax,
            total
        ]

        for col_idx, val in enumerate(vals, start=1):
            cell = ws.cell(row=curr_row, column=col_idx, value=val)
            cell.font = Font(name="Arial", size=10)
            cell.border = THIN_BORDER
            
            align = headers[col_idx - 1][2]
            cell.alignment = Alignment(horizontal=align, vertical="center")

            if col_idx in [10, 11, 12]:
                cell.number_format = '#,##0'

        ws.row_dimensions[curr_row].height = 20
        curr_row += 1

    # Dòng tổng cộng
    total_row = curr_row
    ws.merge_cells(start_row=total_row, start_column=1, end_row=total_row, end_column=9)
    total_label = ws.cell(row=total_row, column=1, value="TỔNG CỘNG:")
    total_label.font = TOTAL_FONT
    total_label.fill = TOTAL_FILL
    total_label.alignment = Alignment(horizontal="right", vertical="center")

    for col_idx, tot_val in [(10, tot_before_tax), (11, tot_tax), (12, tot_amount)]:
        c = ws.cell(row=total_row, column=col_idx, value=tot_val)
        c.font = TOTAL_FONT
        c.fill = TOTAL_FILL
        c.number_format = '#,##0'
        c.alignment = Alignment(horizontal="right", vertical="center")

    for col in range(1, 13):
        ws.cell(row=total_row, column=col).border = THIN_BORDER

    ws.row_dimensions[total_row].height = 24

    output = io.BytesIO()
    wb.save(output)
    output.seek(0)
    return output
