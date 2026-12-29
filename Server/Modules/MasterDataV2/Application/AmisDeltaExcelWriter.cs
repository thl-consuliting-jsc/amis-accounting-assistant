using AmisAssistant.Server.BuildingBlocks.Excel;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.MasterDataV2.Application;

public static class AmisDeltaExcelWriter
{
    public static byte[] BuildPendingDeltaWorkbook(
        string companyTaxCode,
        string period,
        IReadOnlyList<MasterPartnerDto> partners,
        IReadOnlyList<MasterProjectDto> projects)
    {
        using var wb = new XLWorkbook();

        var wsPartners = wb.AddWorksheet("Danh muc can them");
        wsPartners.Cell(1, 1).Value = $"DANH MỤC ĐỐI TƯỢNG CẦN THÊM VÀO AMIS — MST {companyTaxCode} ({period})";
        wsPartners.Cell(1, 1).Style.Font.Bold = true;
        wsPartners.Cell(1, 1).Style.Font.FontSize = 12;

        // Same columns as the desktop engine; phone and status are extra columns at the end.
        string[] pHeaders = ["Loại đối tượng (*)", "Mã đối tượng (*)", "Tên đối tượng (*)", "Địa chỉ", "Mã số thuế", "Là khách hàng", "Là nhà cung cấp", "Điện thoại", "Trạng thái"];
        for (int i = 0; i < pHeaders.Length; i++)
        {
            var cell = wsPartners.Cell(3, i + 1);
            cell.Value = pHeaders[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
        }

        int row = 4;
        for (int i = 0; i < partners.Count; i++)
        {
            var p = partners[i];
            wsPartners.Cell(row, 1).Value = p.Kind switch
            {
                MasterPartnerKind.Customer => "Khách hàng",
                MasterPartnerKind.Supplier => "Nhà cung cấp",
                _ => "Nhân viên"
            };
            wsPartners.Cell(row, 2).Value = p.AmisCode;
            wsPartners.Cell(row, 3).Value = p.Name;
            wsPartners.Cell(row, 4).Value = p.Address;
            wsPartners.Cell(row, 5).Value = p.TaxCodeOrIdentity;
            wsPartners.Cell(row, 6).Value = p.Kind == MasterPartnerKind.Customer ? "x" : "";
            wsPartners.Cell(row, 7).Value = p.Kind == MasterPartnerKind.Supplier ? "x" : "";
            wsPartners.Cell(row, 8).Value = p.Phone;
            wsPartners.Cell(row, 9).Value = p.SyncStatus == MasterSyncStatus.SyncedAmis ? "Đã nhập AMIS" : "Chờ nhập AMIS";
            row++;
        }
        ExcelFit.Fit(wsPartners, 3);

        var wsProjects = wb.AddWorksheet("Cong_trinh_bo_sung");
        wsProjects.Cell(1, 1).Value = $"DANH MỤC CÔNG TRÌNH / VỤ VIỆC BỔ SUNG NHẬP AMIS — MST {companyTaxCode} ({period})";
        wsProjects.Cell(1, 1).Style.Font.Bold = true;
        wsProjects.Cell(1, 1).Style.Font.FontSize = 12;

        string[] prHeaders = ["STT", "Mã công trình", "Tên công trình", "Loại công trình", "Tình trạng", "Ngày bắt đầu", "Ngày kết thúc", "Dự toán"];
        for (int i = 0; i < prHeaders.Length; i++)
        {
            var cell = wsProjects.Cell(3, i + 1);
            cell.Value = prHeaders[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
        }

        row = 4;
        for (int i = 0; i < projects.Count; i++)
        {
            var pr = projects[i];
            wsProjects.Cell(row, 1).Value = i + 1;
            wsProjects.Cell(row, 2).Value = pr.ProjectCode;
            wsProjects.Cell(row, 3).Value = pr.ProjectName;
            wsProjects.Cell(row, 4).Value = pr.ProjectType;
            wsProjects.Cell(row, 5).Value = pr.Status;
            wsProjects.Cell(row, 6).Value = pr.StartDate;
            wsProjects.Cell(row, 7).Value = pr.EndDate;
            wsProjects.Cell(row, 8).Value = pr.Budget;
            row++;
        }
        ExcelFit.Fit(wsProjects, 3);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
