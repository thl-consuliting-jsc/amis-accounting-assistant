using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace AmisAssistant.Server.Controllers;

public sealed record AssistantHistoryTurn(string Role, string Text);

public sealed record AssistantAskRequest(
    string Question,
    string? CurrentPage = null,
    string? ActiveTaxCode = null,
    IReadOnlyList<AssistantHistoryTurn>? History = null);

public sealed record AssistantAskResponse(
    string Answer,
    string Mode,
    IReadOnlyList<string> Suggestions);

[ApiController]
[Route("api/assistant")]
public sealed class AssistantController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;

    private static readonly string[] DefaultSuggestions =
    [
        "Cách tải sao kê ngân hàng & xem trước tệp?",
        "Tải tệp lên Drive chạy nền hoạt động sao?",
        "Cấu trúc thư mục Google Drive theo năm?",
        "Cách đồng bộ hóa đơn điện tử?"
    ];

    private sealed record KnowledgeEntry(
        string Id,
        string[] PrimaryPhrases,
        string[] Keywords,
        string Answer,
        string[] FollowUps);

    private static readonly (string Alias, string Expansion)[] QuerySynonyms =
    [
        ("hd", "hoa don"),
        ("hddt", "hoa don dien tu"),
        ("gdt", "tong cuc thue"),
        ("gnt", "giay nop tien"),
        ("ncc", "nha cung cap"),
        ("dvc", "dich vu cong"),
        ("tdt", "thue dien tu"),
        ("gg drive", "google drive"),
        ("gg", "google"),
        ("driver", "drive"),
        ("tk", "tai khoan to khai"),
        ("mk", "mat khau"),
        ("pass", "mat khau"),
        ("ctr v", "ctrl v"),
        ("ctrl+v", "ctrl v"),
        ("ctr+v", "ctrl v"),
        ("f5", "tai lai trang"),
        ("429", "http 429"),
        ("401", "http 401")
    ];

    private static readonly string[] GreetingExactOrPrefix =
    [
        "alo", "allo", "a lo", "alooo", "chao", "xin chao", "chao ban", "chao ad", "chao tro ly",
        "hi", "hii", "hello", "helo", "hey", "yo", "good morning", "good afternoon", "good evening",
        "co ai khong", "co ai o day khong", "co ai ko", "ban oi", "ad oi", "tro ly oi", "em oi", "anh oi", "test", "thu"
    ];

    private static readonly string[] ThanksPhrases =
    [
        "cam on", "cam on ban", "cam on nhieu", "thank", "thanks", "thank you", "tks", "ty",
        "ok", "oke", "okay", "okie", "duoc roi", "hieu roi", "ro roi", "hay qua", "tot qua", "tuyet voi", "da ro"
    ];

    private static readonly string[] CapabilityPhrases =
    [
        "ban la ai", "may la ai", "ban lam duoc gi", "lam duoc gi", "giup duoc gi", "hoi duoc gi",
        "ho tro gi", "co nhung tinh nang gi", "tinh nang", "gioi thieu", "bat dau tu dau", "dung nhu nao", "su dung nhu nao"
    ];

    private static readonly KnowledgeEntry[] KnowledgeBase =
    [
        new(
            "retry-errors",
            ["http 429", "http 401", "loi dong bo", "chay bu", "hang doi", "phien het han", "token het han", "dse_processorid", "bi loi", "partial", "khong tai duoc xml"],
            ["429", "401", "retry", "loi", "canh bao", "het han", "qua tai", "xml", "tam dung", "waiting_auth"],
            """
            **Xử lý lỗi đồng bộ (`HTTP 429`, `HTTP 401`, thiếu XML, `PARTIAL`):**
            1. **Lỗi `HTTP 429` (cổng Thuế giới hạn tốc độ) hoặc thiếu XML gốc:**
               - Hệ thống **tự động ghi nhận vào hàng đợi chạy bù** (lưu bền trên đĩa) và tự thử lại theo chu kỳ cho đến khi tải đủ, không cần bạn đồng bộ tay lại từ đầu.
            2. **Lỗi `HTTP 401` / `dse_processorId` (phiên đăng nhập / Token cổng Thuế hết hạn):**
               - Hệ thống **tạm dừng chạy bù** (`Chờ kết nối lại`) để bảo vệ tài khoản Thuế.
               - Bạn chỉ cần bấm kết nối lại / đăng nhập lại cổng Thuế cho MST đó — hàng đợi chạy bù sẽ **tự động chạy tiếp** các mục còn thiếu.
            3. **Xem & bấm chạy bù ngay:** Mở tab **Lịch đồng bộ** để xem danh sách mục chờ chạy bù và bấm **Chạy bù ngay** khi cần.
            """,
            ["Cách xem lịch đồng bộ 7 luồng?", "Cách đồng bộ hóa đơn điện tử?", "Tại sao đồng bộ tờ khai có cảnh báo?"]),

        new(
            "drive-folders",
            ["thu muc theo nam", "chia theo nam", "cau truc thu muc", "nam 2026", "nam 2025", "nam 2024", "ten file drive", "ten folder"],
            ["thu muc", "folder", "nam", "buoc 1", "dau ra", "dau vao", "quy tac", "dat ten"],
            """
            **Cấu trúc thư mục & quy tắc đặt tên trên Kho Google Drive:**
            - Mỗi doanh nghiệp có 1 thư mục riêng theo **`<MST>`** (hoặc `<MST> - <Tên công ty>`).
            - Các chứng từ phát sinh theo kỳ được chia gọn theo từng thư mục **`Năm YYYY`** (ví dụ `Năm 2024`, `Năm 2025`, `Năm 2026`) — không đổ chung nhiều năm vào 1 chỗ:
              - `Bước 1 - Tải bảng kê hóa đơn từ Tổng cục Thuế / 1. Hóa đơn đầu ra / Năm YYYY / <MM>_...xlsx`
              - `Bước 1 - Tải bảng kê hóa đơn từ Tổng cục Thuế / 2. Hóa đơn đầu vào / Năm YYYY / <MM>_...xlsx`
            - Tên file bảng kê bắt đầu bằng **2 chữ số tháng `<MM>_`** (`01_` → `12_`), tự cập nhật tại chỗ không tạo bản trùng và không ghi đè file bạn tự tải tay.
            - Thư mục `04_GoiDongBo_PGlite` giữ duy nhất 1 file gói đồng bộ `ETax_PGlite_Latest_<MST>.json.gz` cho cả nhóm dùng chung.
            - **Tự động gom bảng kê cũ:** Khi đồng bộ hoặc bấm **Đổi tên thư mục Drive theo chuẩn**, hệ thống tự chuyển các bảng kê cũ nằm phẳng ngoài `1. Hóa đơn đầu ra` / `2. Hóa đơn đầu vào` vào đúng thư mục `Năm YYYY` và dọn bản phẳng trùng (tuyệt đối không đụng file bạn tự tải tay).
            """,
            ["Tải tệp lên Drive chạy nền hoạt động sao?", "Cách tải sao kê ngân hàng & xem trước tệp?", "Kiểm tra dung lượng Drive ở đâu?"]),

        new(
            "background-upload",
            ["chay nen", "dang tai do", "chuyen tab", "huy tai", "tu dong load lai", "tu dong tai lai", "tai tep len drive", "upload nen"],
            ["upload", "nen", "background", "xac nhan", "chuyen trang", "dang tai"],
            """
            **Tải tệp lên Google Drive chạy nền & xác nhận khi chuyển tab:**
            - Khi bạn đang tải dở **Sao kê ngân hàng (B2)**, **Bảng lương/BHXH (B3)**, **Hợp đồng/NT/QT (B4)** hoặc tệp trong **Kho Google Drive**, nếu bấm chuyển sang tab khác (hoặc đổi MST / đóng trình duyệt), hệ thống sẽ hiện **hộp thoại xác nhận** với 3 lựa chọn:
              1. **Chạy nền & chuyển tab:** tệp vẫn tiếp tục tải lên an toàn ở nền, tiến trình hiển thị ở góc dưới bên phải màn hình.
              2. **Ở lại trang này:** giữ nguyên màn hình hiện tại để chờ hoàn tất.
              3. **Hủy tải lên & chuyển:** chủ động hủy phiên tải hiện tại rồi chuyển tab.
            - Ngay khi tải lên hoàn tất (kể cả khi đang chạy nền), hệ thống **tự động tải lại danh sách tệp & số liệu** mới nhất.
            """,
            ["Cách tải sao kê ngân hàng & xem trước tệp?", "Cấu trúc thư mục Google Drive theo năm?", "Cách quản lý Bảng lương & Hợp đồng?"]),

        new(
            "file-preview",
            ["xem truoc", "preview", "mo file", "xem file", "xem pdf", "xem excel", "khong can tai ve"],
            ["xem", "pdf", "excel", "csv", "anh", "inline"],
            """
            **Xem trước tệp trực tiếp ngay trên trình duyệt:**
            - Tại các màn **Sao kê ngân hàng (B2)**, **Bảng lương, BHXH (B3)** và **Hợp đồng, NT, QT (B4)**, bạn có thể bấm nút **Xem** trên từng dòng tệp để mở xem trực tiếp mà không cần tải về máy.
            - Hỗ trợ xem trước: **PDF**, **Excel (`.xlsx` / `.xls`)**, **CSV**, **hình ảnh** và **tệp văn bản**.
            - Trong khung xem trước luôn có sẵn nút **Tải về máy** khi bạn cần lưu bản gốc.
            """,
            ["Cách tải sao kê ngân hàng & xem trước tệp?", "Cách quản lý Bảng lương & Hợp đồng?", "Tải tệp lên Drive chạy nền hoạt động sao?"]),

        new(
            "step3-step4",
            ["bang luong", "bhxh", "cham cong", "c12", "tncn", "hop dong", "nghiem thu", "quyet toan", "buoc 3", "buoc 4", "hdkt", "bbnt"],
            ["luong", "bao hiem", "plhd", "dntt", "b3", "b4"],
            """
            **Quản lý Bảng lương, BHXH (B3) & Hợp đồng, NT, QT (B4):**
            - Chọn **Bảng lương, BHXH (B3)** hoặc **Hợp đồng, NT, QT (B4)** ở thanh điều hướng bên trái.
            - Khi kéo thả hoặc chọn tệp tải lên, hệ thống tự động nhận diện loại chứng từ (`BangLuong_BHXH`, `ChamCong`, `C12`, `HDKT`, `PLHD`, `BBNT`, `DNTT`, `QT`…), đối tác, kỳ tháng/năm và đổi tên chuẩn `<MM>_<MST>_...` vào đúng thư mục **`Năm YYYY`**.
            - Hỗ trợ **xem trước trực tiếp**, **tải chạy nền** khi chuyển tab và tự động tải lại danh sách khi lưu xong.
            """,
            ["Cách tải sao kê ngân hàng & xem trước tệp?", "Tải tệp lên Drive chạy nền hoạt động sao?", "Cấu trúc thư mục Google Drive theo năm?"]),

        new(
            "drive-quota",
            ["dung luong drive", "kiem tra dung luong", "10 gb", "10gb", "khong dung dung luong", "refresh drive", "lam moi dung luong", "token drive"],
            ["dung luong", "quota", "gb", "het dung luong", "lam moi", "lien ket lai"],
            """
            **Kiểm tra & làm mới dung lượng Kho Google Drive:**
            - Hệ thống yêu cầu kho Drive còn trống tối thiểu **10 GB** trước khi ghi file/bảng kê.
            - Vào **Kho Drive** (hoặc **Quản trị tài khoản → Kho Google Drive**) và bấm **Kiểm tra dung lượng / Làm mới** để cập nhật dung lượng thật mới nhất từ Google Drive.
            - Nếu hệ thống báo lỗi token cũ hoặc không đọc được quyền truy cập kho (`cần liên kết lại`), chủ kho chỉ cần bấm **Liên kết kho Drive** và đăng nhập lại bằng đúng Gmail chủ kho là số liệu dung lượng sẽ cập nhật tức thì.
            """,
            ["Cách liên kết kho Google Drive?", "Cấu trúc thư mục Google Drive theo năm?", "Cách xóa kho Google Drive?"]),

        new(
            "drive-setup",
            ["lien ket kho", "google drive", "kho drive", "gan kho", "chia se drive", "chu kho"],
            ["drive", "kho", "lien ket", "share", "luu tru"],
            """
            **Liên kết & sử dụng Kho Google Drive:**
            1. Bấm nút **Kho Drive** trên thanh công cụ (hoặc vào **Quản trị tài khoản → Kho Google Drive**).
            2. Bấm **Liên kết kho Drive** và đăng nhập bằng Gmail làm chủ kho (còn trống ≥ **10 GB**).
            3. Chủ công ty (`OWNER`) có thể gán nhiều MST dùng chung 1 kho Drive. Khi đồng bộ xong, bảng kê Excel theo tháng/năm và gói dữ liệu `PGlite` sẽ tự động đẩy lên đúng thư mục của từng MST.
            """,
            ["Cấu trúc thư mục Google Drive theo năm?", "Gói đồng bộ PGlite trên Drive hoạt động thế nào?", "Kiểm tra dung lượng Drive ở đâu?"]),

        new(
            "pglite-sync",
            ["pglite", "postgres", "postgresql", "o c", "luu o dau", "du lieu luu o dau", "nguoi moi", "chung luong", "goi dong bo", "json gz", "opfs"],
            ["db", "database", "snapshot", "dong bo nhom", "may khach", "local", "nhanh"],
            """
            **Cơ chế lưu dữ liệu cục bộ (`PGlite`) & đồng bộ nhóm qua Drive:**
            - Mỗi máy người dùng tự tạo cơ sở dữ liệu **PostgreSQL (`PGlite`)** ngay trong trình duyệt (lưu bền tại ổ C của máy khách), giúp lọc/tìm kiếm hóa đơn, dòng hàng, tờ khai, giấy nộp tiền và nhà cung cấp **tức thì**.
            - Khi máy quản lý / thành viên đồng bộ xong dữ liệu của 1 MST, hệ thống nén thành 1 file chuẩn duy nhất **`04_GoiDongBo_PGlite/ETax_PGlite_Latest_<MST>.json.gz`** và đẩy lên Kho Google Drive.
            - Khi **thành viên khác** (hoặc người mới được phân quyền cùng MST) mở web, hệ thống tự kiểm tra bản mới trên Drive và **tự tải về nạp vào máy** — mọi người dùng chung luồng đều thấy đủ dữ liệu ngay.
            """,
            ["Cấu trúc thư mục Google Drive theo năm?", "Cách phân quyền & duyệt thành viên mới?", "Cách đồng bộ hóa đơn điện tử?"]),

        new(
            "invoice-export",
            ["xuat excel", "xuat pdf", "xuat xml", "nhap xml", "nhap zip", "in hoa don", "bang ke", "co ke khai", "chi tiet hoa don"],
            ["excel", "pdf", "xml", "zip", "xuat", "nhap", "in", "ke khai", "dong hang"],
            """
            **Xuất bảng kê, in hóa đơn & nhập XML/ZIP:**
            - Trong tab **Hóa đơn điện tử**, chọn **Bán ra** hoặc **Mua vào**, lọc theo ngày/MST đối tác/trạng thái.
            - Chuyển giữa chế độ **Tổng quát** (theo từng hóa đơn) và **Chi tiết hóa đơn** (theo từng dòng hàng hóa/dịch vụ).
            - Bấm **Xuất Excel & HĐ** để xuất bảng kê tổng hợp, bảng kê chi tiết dòng hàng, file XML/HTML hoặc PDF gộp in 2 mặt.
            - Nếu đã có sẵn file XML/ZIP từ nơi khác, bấm **Nhập XML / ZIP** để nạp trực tiếp vào hệ thống.
            - Dùng nút **Cờ kê khai** để đánh dấu theo dõi các hóa đơn đã/chưa kê khai thuế.
            """,
            ["Cách đồng bộ hóa đơn điện tử?", "Cách kiểm tra rủi ro nhà cung cấp?", "Cấu trúc thư mục Google Drive theo năm?"]),

        new(
            "invoice-sync",
            ["dong bo hoa don", "hoa don dien tu", "ban ra", "mua vao", "may tinh tien", "dong bo gdt"],
            ["hoa don", "einvoice", "gdt", "tong cuc thue", "dong bo"],
            """
            **Đồng bộ & tra cứu Hóa đơn điện tử:**
            1. Chọn đúng **Mã số thuế (MST)** ở ô góc trên bên phải thanh công cụ.
            2. Mở tab **Hóa đơn điện tử** → bấm **Đồng bộ GDT**, chọn khoảng ngày cần lấy.
            3. Hệ thống quét song song hóa đơn **Mua vào / Bán ra** (gồm cả hóa đơn thông thường và **máy tính tiền**), tự tách chi tiết dòng hàng và nhận diện hóa đơn Mới / Điều chỉnh / Thay thế / Hủy.
            4. Tiến độ hiển thị trực tiếp ở **thanh thông báo nổi góc dưới phải** — bạn vẫn có thể chuyển sang tab khác làm việc bình thường trong lúc chạy.
            """,
            ["Cách xuất Excel / XML / PDF hóa đơn?", "Lỗi HTTP 429 hoặc phiên hết hạn xử lý sao?", "Cách kiểm tra rủi ro nhà cung cấp?"]),

        new(
            "tax-sync",
            ["to khai", "giay nop tien", "thue dien tu", "dich vu cong", "dong bo thue", "nsnn"],
            ["dvc", "tdt", "gnt", "nop tien", "thue", "phu luc", "thong bao"],
            """
            **Đồng bộ Tờ khai thuế (DVC / TĐT) & Giấy nộp tiền NSNN:**
            1. Chọn đúng MST rồi mở tab **Tờ khai, giấy nộp tiền**.
            2. Bấm **Đồng bộ thuế điện tử** — hệ thống lấy đồng thời hồ sơ từ **Dịch vụ công (DVC)**, **Thuế điện tử (TĐT)** và **Giấy nộp tiền NSNN**.
            3. Tiến độ hiển thị ngay trên **toast nổi góc dưới màn hình** (chạy song song độc lập với tiến trình đồng bộ hóa đơn).
            4. Bạn có thể bấm **Tải tệp** hoặc **Thông báo & đính kèm** trên từng tờ khai, và dùng **Xuất đối soát Thuế** để kiểm tra nhanh.
            """,
            ["Lỗi HTTP 429 hoặc phiên hết hạn xử lý sao?", "Cách xem lịch đồng bộ 7 luồng?", "Cách đồng bộ hóa đơn điện tử?"]),

        new(
            "schedule",
            ["lich dong bo", "tu dong dong bo", "7 luong", "cai dat lich", "quet dinh ky", "lich su dong bo"],
            ["lich", "tu dong", "scheduler", "schedule", "dinh ky", "khung gio", "goi dau"],
            """
            **Lịch đồng bộ tự động (7 luồng dữ liệu):**
            - Mở tab **Lịch đồng bộ** để theo dõi trạng thái đủ/thiếu của cả **7 luồng** (4 luồng hóa đơn + 2 luồng tờ khai + 1 luồng giấy nộp tiền) cho từng MST.
            - Bấm **Cài đặt lịch** để chọn khung giờ chạy định kỳ (ví dụ 12:00, 17:30 hằng ngày). Hệ thống tự quét **gối đầu 15 ngày** để không bỏ sót chứng từ phát sinh muộn.
            - Nếu có lỗi tạm thời (`429`) hoặc hết phiên (`401`), tab này hiển thị rõ cảnh báo, hàng đợi chạy bù và nút **Chạy bù ngay**.
            """,
            ["Lỗi HTTP 429 hoặc phiên hết hạn xử lý sao?", "Cách đồng bộ hóa đơn điện tử?", "Cách đồng bộ tờ khai & giấy nộp tiền?"]),

        new(
            "iam-delete",
            ["xoa tai khoan", "xoa thanh vien", "xoa gmail", "xoa mst", "xoa doanh nghiep", "xoa cong ty", "xoa kho drive", "xoa drive"],
            ["xoa", "delete", "thu hoi", "go bo"],
            """
            **Xóa tài khoản Gmail, Doanh nghiệp (MST) & Kho Drive (dành cho `Chủ công ty / OWNER`):**
            1. Mở **Quản trị tài khoản** (`/admin/iam`).
            2. Trong từng mục tương ứng đều có nút **Xóa** (màu đỏ) kèm hộp thoại xác nhận:
               - **Thành viên & Phân quyền:** xóa tài khoản Gmail khỏi tổ chức (hoặc thu hồi quyền nếu muốn giữ lịch sử).
               - **Doanh nghiệp (MST):** xóa MST doanh nghiệp khỏi danh sách quản lý.
               - **Kho Google Drive:** gỡ và xóa cấu hình liên kết kho Drive.
            - Lưu ý: Chỉ tài khoản có vai trò **Chủ công ty (`OWNER`)** mới thấy và thao tác được nút xóa, mọi thao tác xóa đều được ghi lại trong **Nhật ký**.
            """,
            ["Cách phân quyền & duyệt thành viên mới?", "Không thấy tài khoản mới đăng ký để duyệt?", "Cách liên kết kho Google Drive?"]),

        new(
            "pending-screen",
            ["cho duyet", "cho cap quyen", "khong thay tai khoan", "moi dang ky", "chua duoc duyet", "tai khoan dang cho"],
            ["pending", "duyet", "dang ky", "cap quyen", "moi vao"],
            """
            **Duyệt tài khoản mới đăng ký (trạng thái `Chờ duyệt`):**
            - Khi nhân viên đăng nhập Google lần đầu vào hệ thống, tài khoản sẽ **tự động ghi nhận ở trạng thái `Chờ duyệt`** và hiện màn hình giới thiệu tính năng.
            - Chủ công ty (`OWNER`) vào **Quản trị tài khoản → Thành viên & Phân quyền**: các tài khoản **Chờ duyệt** luôn được xếp **ngay đầu danh sách** với nút **Duyệt & Phân quyền ›**.
            - Bấm vào đó, chọn vai trò (mặc định đã chọn sẵn trạng thái **Hoạt động**), tích chọn MST được phép xem rồi bấm **Lưu**. Nhân viên bấm **Kiểm tra lại** là vào làm việc ngay.
            """,
            ["Cách phân quyền & duyệt thành viên mới?", "Cách xóa tài khoản hoặc MST?", "Cách chuyển đổi tổ chức / MST?"]),

        new(
            "iam-invite-approve",
            ["phan quyen", "quan tri tai khoan", "moi thanh vien", "chia nhom", "gan mst", "vai tro", "iam"],
            ["thanh vien", "nhom", "team", "owner", "ke toan", "moi", "gmail"],
            """
            **Quản trị tài khoản, phân quyền & chia nhóm (dành cho `OWNER`):**
            1. Bấm **Quản trị tài khoản** trên thanh công cụ (`/admin/iam`).
            2. Có **2 cách** thêm nhân viên:
               - **Cách 1:** Nhân viên tự đăng nhập Gmail lần đầu → hiện ở đầu danh sách với trạng thái **Chờ duyệt** → bấm **Duyệt & Phân quyền ›**.
               - **Cách 2:** Chủ công ty nhập sẵn Gmail ở khung **Mời thành viên mới** rồi bấm **+ Mời thành viên**.
            3. Bạn có thể gán vai trò (`Chủ công ty`, `Kế toán trưởng`, `Kế toán viên`, `Quản lý Drive`, `Người xem`, `Khách hàng`), gom vào **Nhóm nhân sự** và giới hạn chính xác các **MST** được truy cập.
            """,
            ["Không thấy tài khoản mới đăng ký để duyệt?", "Cách xóa tài khoản hoặc MST?", "Cách liên kết kho Google Drive?"]),

        new(
            "supplier-risk",
            ["rui ro", "nha cung cap", "kiem tra nha cung cap", "ngung hoat dong", "bo dia chi", "tam nghi"],
            ["ncc", "bo tron", "hoa don khong hop le", "doi tac", "mst nguoi ban"],
            """
            **Kiểm tra rủi ro nhà cung cấp:**
            - Trong tab **Hóa đơn điện tử**, chuyển sang mục con **Kiểm tra nhà cung cấp**.
            - Hệ thống tra cứu trạng thái hoạt động của các MST đối tác (ngừng hoạt động, bỏ địa chỉ kinh doanh, tạm nghỉ, rủi ro thuế…) để kế toán rà soát sớm tính hợp lệ của hóa đơn đầu vào trước khi kê khai.
            """,
            ["Cách đồng bộ hóa đơn điện tử?", "Cách xuất Excel / XML / PDF hóa đơn?", "Cách đồng bộ tờ khai & giấy nộp tiền?"]),

        new(
            "feedback-paste",
            ["phan hoi", "gop y", "bao loi", "dan anh", "paste anh", "ctrl v", "chup man hinh", "gui anh"],
            ["feedback", "loi phan mem", "screenshot", "dinh kem", "keo tha"],
            """
            **Gửi Phản hồi, Báo lỗi & Dán ảnh chụp màn hình (`Ctrl + V`):**
            1. Bấm nút **Phản hồi** trên thanh công cụ trên cùng.
            2. Chọn loại phản hồi (*Góp ý cải tiến*, *Báo lỗi phần mềm*, *Cần hỗ trợ*…) và mô tả ngắn gọn vấn đề.
            3. Bạn có thể **chụp màn hình (`Win + Shift + S` / Snipping Tool) rồi bấm `Ctrl + V` trực tiếp** ngay trong hộp thoại (hoặc kéo thả / chọn file — tối đa 5 file, mỗi file ≤ 10 MB). Ảnh sẽ hiện bản xem trước ngay lập tức và gửi thẳng tới Super Admin.
            """,
            ["Cách mở lại hướng dẫn từng bước?", "Lỗi HTTP 429 hoặc phiên hết hạn xử lý sao?", "Cách làm mới web khi chưa thấy bản cập nhật?"]),

        new(
            "guided-tour",
            ["huong dan", "tour", "moi dung", "nguoi moi su dung", "spotlight", "khung huong dan"],
            ["buoc", "bat dau", "lam quen"],
            """
            **Hướng dẫn tương tác từng bước (Spotlight Tour):**
            - Bấm nút **Hướng dẫn** trên thanh công cụ trên cùng (hoặc ngay góc trên hộp chat này).
            - Hệ thống sẽ tự động chiếu sáng từng nút chức năng thật trên màn hình (chọn MST, Hóa đơn điện tử, Tờ khai, Quản trị tài khoản, Kho Drive, Trợ lý AI) và di chuyển khung giải thích theo từng bước rất dễ theo dõi.
            """,
            ["Cách đồng bộ hóa đơn điện tử?", "Cách liên kết kho Google Drive?", "Cách gửi phản hồi / báo lỗi?"]),

        new(
            "org-switch",
            ["doi to chuc", "doi cong ty", "doi mst", "chuyen mst", "ma so thue", "nhieu cong ty", "nhieu to chuc"],
            ["to chuc", "mst", "ama", "thl", "chuyen doi"],
            """
            **Chuyển đổi Tổ chức & Mã số thuế (MST):**
            - **Đổi MST khách hàng:** Dùng ô chọn **`MST: ...`** ngay trên thanh công cụ trên cùng để chuyển nhanh giữa các công ty bạn được phân quyền.
            - **Đổi Tổ chức** (nếu tài khoản của bạn thuộc nhiều tổ chức như `THL`, `AMA`…): Bấm **Đổi tổ chức** trên thanh header hoặc trong trang **Quản trị tài khoản**.
            """,
            ["Cách đồng bộ hóa đơn điện tử?", "Cách phân quyền & duyệt thành viên mới?", "Cách liên kết kho Google Drive?"]),

        new(
            "bank-statement",
            ["sao ke", "ngan hang", "amis", "misa", "hach toan", "buoc 2", "b2", "khop so du", "giao dich ngan hang"],
            ["sao ke ngan hang", "chung tu", "so sach", "buoc 6", "stk", "mb", "vcb", "tcb", "bidv"],
            """
            **Sao kê ngân hàng (Bước 2) & Bóc tách giao dịch:**
            1. Mở mục **Sao kê ngân hàng (B2)** ở thanh bên trái → chuyển sang tab **Tải sao kê lên** hoặc bấm **Nhập sao kê**.
            2. Kéo thả tệp `.xlsx`, `.xls`, `.csv` hoặc `.pdf` — hệ thống **tự nhận diện ngân hàng, số tài khoản, kỳ tháng/năm**, đổi tên chuẩn `<MM>_<MST>_SaoKe_...` và lưu vào **`Bước 2 - Tải sao kê ngân hàng / Năm YYYY`**.
            3. Dữ liệu giao dịch được bóc tách tự động sang tab **Sổ chi tiết giao dịch**, hiển thị tổng Thu/Chi và đối chiếu **Khớp số dư**.
            4. Hỗ trợ **Xem trước tệp** trực tiếp, **Đồng bộ từ Drive / Đẩy lên Drive** và **chạy nền** nếu bạn chuyển tab khi đang tải dở.
            """,
            ["Tải tệp lên Drive chạy nền hoạt động sao?", "Cách quản lý Bảng lương & Hợp đồng?", "Cấu trúc thư mục Google Drive theo năm?"]),

        new(
            "troubleshoot-cache",
            ["tai lai trang", "khong thay tinh nang moi", "giao dien cu", "cap nhat web", "xoa cache", "bi trang trang", "bi lag"],
            ["cache", "ctrl f5", "reload", "phien ban", "update", "lag", "cham"],
            """
            **Làm mới phiên bản web mới nhất:**
            - Khi hệ thống vừa có bản cập nhật mới, bạn nhấn **`Ctrl + F5`** (tải lại bỏ qua bộ nhớ đệm trình duyệt) để nhận ngay giao diện và tính năng mới nhất.
            - Nếu bị văng đăng nhập hoặc báo hết phiên web, bấm **Đăng xuất** rồi đăng nhập lại bằng Google là xong.
            """,
            ["Cách gửi phản hồi / báo lỗi?", "Gói đồng bộ PGlite trên Drive hoạt động thế nào?", "Lỗi HTTP 429 hoặc phiên hết hạn xử lý sao?"])
    ];

    public AssistantController(IConfiguration config, IHttpClientFactory httpFactory)
    {
        _config = config;
        _httpFactory = httpFactory;
    }

    [HttpPost("ask")]
    public async Task<IActionResult> Ask([FromBody] AssistantAskRequest req, CancellationToken ct)
    {
        var question = (req?.Question ?? "").Trim();
        if (string.IsNullOrWhiteSpace(question))
            return BadRequest(new { message = "Vui lòng nhập câu hỏi." });
        if (question.Length > 1000)
            return BadRequest(new { message = "Câu hỏi tối đa 1000 ký tự." });

        var workspace = HttpContext.Items[typeof(Workspace)] as Workspace;

        // Layer 2: optional live LLM (Gemini API or OpenAI-compatible) if configured on server.
        var geminiKey = FirstNonEmpty(_config["AiAssistant:GeminiApiKey"], Environment.GetEnvironmentVariable("GEMINI_API_KEY"));
        var apiKey = FirstNonEmpty(_config["AiAssistant:ApiKey"], Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        if (!string.IsNullOrWhiteSpace(geminiKey))
        {
            var live = await TryAskGeminiAsync(geminiKey, question, workspace, req?.ActiveTaxCode, req?.History, ct);
            if (!string.IsNullOrWhiteSpace(live))
                return Ok(new AssistantAskResponse(live, "llm", DefaultSuggestions));
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var live = await TryAskOpenAiCompatibleAsync(apiKey, question, workspace, req?.ActiveTaxCode, req?.History, ct);
            if (!string.IsNullOrWhiteSpace(live))
                return Ok(new AssistantAskResponse(live, "llm", DefaultSuggestions));
        }

        // Layer 1: smart Vietnamese NLU + built-in knowledge base (no API key required).
        var result = MatchKnowledgeBase(question, workspace, req?.ActiveTaxCode, req?.History);
        return Ok(result);
    }

    public static AssistantAskResponse MatchKnowledgeBase(
        string question,
        Workspace? workspace,
        string? activeTaxCode = null,
        IReadOnlyList<AssistantHistoryTurn>? history = null)
    {
        var normalized = NormalizeVietnamese(question);
        var expanded = ExpandSynonyms(normalized);
        var tokens = expanded.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // 1. Score against knowledge base first so "chào bạn, hướng dẫn đồng bộ hóa đơn" answers the real question.
        var scored = ScoreEntries(expanded, tokens);
        var best = scored.FirstOrDefault();

        // 2. Conversational intents when no specific product topic matched.
        if (best.Entry == null || best.Score < 3)
        {
            if (IsGreeting(normalized, tokens))
            {
                var roleLabel = FriendlyRole(workspace?.Role);
                var mstNote = string.IsNullOrWhiteSpace(activeTaxCode) ? "" : $" (MST đang chọn: **{activeTaxCode}**)";
                var orgName = workspace?.OrgName ?? "THL Consulting";
                return new AssistantAskResponse(
                    $"""
                    Chào bạn! Mình nghe đây 👋
                    Bạn đang làm việc tại **{orgName}** với vai trò **{roleLabel}**{mstNote}.

                    Bạn cần mình hỗ trợ nhanh phần nào? (Ví dụ: đồng bộ hóa đơn/tờ khai, xử lý lỗi `429`/`401`, Kho Google Drive theo năm, phân quyền thành viên, hay dán ảnh phản hồi…)
                    """,
                    "kb",
                    DefaultSuggestions);
            }

            if (IsThanks(normalized))
            {
                return new AssistantAskResponse(
                    "Không có gì đâu ạ! Khi nào cần hỗ trợ thêm về hóa đơn, tờ khai, Kho Drive hay phân quyền, bạn cứ nhắn mình nhé.",
                    "kb",
                    DefaultSuggestions);
            }

            if (IsCapabilityQuestion(normalized))
            {
                return new AssistantAskResponse(
                    """
                    Mình là **Trợ lý AI THL** — chuyên hướng dẫn thao tác và xử lý lỗi nhanh trên website **Trợ lý Kế toán THL**:
                    - **Hóa đơn điện tử:** đồng bộ mua vào / bán ra / máy tính tiền, xuất Excel/XML/PDF, nhập XML/ZIP, cờ kê khai.
                    - **Tờ khai & Giấy nộp tiền:** đồng bộ song song DVC & TĐT, theo dõi tiến độ 7 luồng.
                    - **Xử lý lỗi đồng bộ:** giải thích & chạy bù lỗi `HTTP 429`, `HTTP 401`, thiếu XML, hết phiên Thuế.
                    - **Kho Google Drive & PGlite:** liên kết kho ≥ 10 GB, thư mục `Năm YYYY`, tự đồng bộ dữ liệu nhóm qua `ETax_PGlite_Latest`.
                    - **Quản trị & Phân quyền:** mời/duyệt thành viên chờ, chia nhóm, gán/xóa MST, gửi phản hồi dán ảnh `Ctrl+V`.

                    Bạn cứ gõ câu hỏi tự nhiên (có dấu hoặc không dấu đều được) hoặc bấm gợi ý bên dưới nhé!
                    """,
                    "kb",
                    DefaultSuggestions);
            }

            // 3. Short follow-up like "chi tiết hơn", "cụ thể hơn", "làm sao" -> reuse last user question from history.
            if (tokens.Length <= 5 && history is { Count: > 0 })
            {
                var prevUser = history.LastOrDefault(h => string.Equals(h.Role, "user", StringComparison.OrdinalIgnoreCase))?.Text;
                if (!string.IsNullOrWhiteSpace(prevUser))
                {
                    var prevNorm = ExpandSynonyms(NormalizeVietnamese(prevUser));
                    var prevTokens = prevNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var prevBest = ScoreEntries(prevNorm, prevTokens).FirstOrDefault();
                    if (prevBest.Entry != null && prevBest.Score >= 3)
                    {
                        return new AssistantAskResponse(
                            prevBest.Entry.Answer,
                            "kb",
                            prevBest.Entry.FollowUps);
                    }
                }
            }
        }

        if (best.Entry != null && best.Score >= 2)
        {
            var suggestions = best.Entry.FollowUps.ToList();
            if (scored.Count > 1 && scored[1].Score >= 3 && scored[1].Entry is { } altEntry)
            {
                var altPrompt = altEntry.FollowUps.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(altPrompt) && !suggestions.Contains(altPrompt))
                {
                    if (suggestions.Count >= 4) suggestions.RemoveAt(suggestions.Count - 1);
                    suggestions.Add(altPrompt);
                }
            }
            return new AssistantAskResponse(best.Entry.Answer, "kb", suggestions);
        }

        // 4. Warm fallback when genuinely outside built-in topics.
        return new AssistantAskResponse(
            $"""
            Mình chưa rõ ý câu hỏi *"{question}"* thuộc mục nào trong phần mềm THL.
            Bạn thử nói cụ thể hơn một chút (ví dụ: *"cách sửa lỗi 429"*, *"xóa tài khoản ở đâu"*, *"dán ảnh phản hồi"*, *"thư mục Drive theo năm"*), hoặc chọn nhanh một chủ đề gợi ý bên dưới nhé!

            Nếu bạn cần trao đổi trực tiếp với đội kỹ thuật, bấm nút **Phản hồi** trên thanh công cụ (hỗ trợ dán ảnh chụp màn hình bằng `Ctrl + V`).
            """,
            "kb",
            DefaultSuggestions);
    }

    private static List<(KnowledgeEntry? Entry, int Score)> ScoreEntries(string expanded, string[] tokens)
    {
        var tokenSet = new HashSet<string>(tokens, StringComparer.Ordinal);
        var results = new List<(KnowledgeEntry? Entry, int Score)>();

        foreach (var entry in KnowledgeBase)
        {
            int score = 0;

            foreach (var phrase in entry.PrimaryPhrases)
            {
                if (ContainsPhrase(expanded, phrase))
                    score += 6;
            }

            foreach (var kw in entry.Keywords)
            {
                if (kw.Contains(' '))
                {
                    if (ContainsPhrase(expanded, kw))
                        score += 3;
                }
                else if (tokenSet.Contains(kw))
                {
                    score += 3;
                }
                else if (kw.Length >= 4 && expanded.Contains(kw, StringComparison.Ordinal))
                {
                    score += 2;
                }
            }

            if (score > 0)
                results.Add((entry, score));
        }

        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        return results;
    }

    private static bool ContainsPhrase(string haystack, string phrase)
    {
        if (string.IsNullOrEmpty(phrase)) return false;
        int idx = haystack.IndexOf(phrase, StringComparison.Ordinal);
        while (idx >= 0)
        {
            bool leftOk = idx == 0 || haystack[idx - 1] == ' ';
            int end = idx + phrase.Length;
            bool rightOk = end == haystack.Length || haystack[end] == ' ';
            if (leftOk && rightOk) return true;
            idx = haystack.IndexOf(phrase, idx + 1, StringComparison.Ordinal);
        }
        return false;
    }

    private static bool IsGreeting(string normalized, string[] tokens)
    {
        if (string.IsNullOrWhiteSpace(normalized) || tokens.Length > 6) return false;
        return GreetingExactOrPrefix.Any(g =>
            normalized == g ||
            normalized.StartsWith(g + " ", StringComparison.Ordinal) ||
            ContainsPhrase(normalized, g));
    }

    private static bool IsThanks(string normalized)
    {
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > 40) return false;
        return ThanksPhrases.Any(p => normalized == p || ContainsPhrase(normalized, p));
    }

    private static bool IsCapabilityQuestion(string normalized)
    {
        return CapabilityPhrases.Any(p => ContainsPhrase(normalized, p));
    }

    public static string NormalizeVietnamese(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var decomposed = input.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool prevSpace = true;

        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;

            var mapped = ch switch
            {
                'đ' => 'd',
                _ => ch
            };

            if (char.IsLetterOrDigit(mapped) || mapped == '_')
            {
                sb.Append(mapped);
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static string ExpandSynonyms(string normalized)
    {
        if (string.IsNullOrEmpty(normalized)) return "";
        var result = normalized;
        foreach (var (alias, expansion) in QuerySynonyms)
        {
            if (ContainsPhrase(result, alias))
                result = result + " " + expansion;
        }
        return result;
    }

    private static string FriendlyRole(string? role) => (role ?? "").ToUpperInvariant() switch
    {
        "OWNER" => "Chủ công ty",
        "CHIEF_ACCOUNTANT" => "Kế toán trưởng",
        "ACCOUNTANT" => "Kế toán viên",
        "DRIVE_MANAGER" => "Quản lý Drive",
        "VIEWER" => "Người xem",
        "CLIENT" => "Khách hàng",
        _ => string.IsNullOrWhiteSpace(role) ? "Thành viên" : role
    };

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private async Task<string?> TryAskGeminiAsync(
        string apiKey,
        string question,
        Workspace? workspace,
        string? taxCode,
        IReadOnlyList<AssistantHistoryTurn>? history,
        CancellationToken ct)
    {
        try
        {
            var model = _config["AiAssistant:Model"];
            if (string.IsNullOrWhiteSpace(model)) model = "gemini-2.0-flash";
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
            var systemPrompt = BuildSystemPrompt(workspace, taxCode);

            var contents = new List<object>();
            if (history != null)
            {
                foreach (var turn in history.TakeLast(6))
                {
                    if (string.IsNullOrWhiteSpace(turn.Text)) continue;
                    var role = string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase) ? "user" : "model";
                    contents.Add(new { role, parts = new[] { new { text = turn.Text.Trim() } } });
                }
            }
            contents.Add(new { role = "user", parts = new[] { new { text = question } } });

            var payload = JsonSerializer.Serialize(new
            {
                system_instruction = new { parts = new[] { new { text = systemPrompt } } },
                contents
            });
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var res = await client.PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryAskOpenAiCompatibleAsync(
        string apiKey,
        string question,
        Workspace? workspace,
        string? taxCode,
        IReadOnlyList<AssistantHistoryTurn>? history,
        CancellationToken ct)
    {
        try
        {
            var endpoint = _config["AiAssistant:Endpoint"];
            if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "https://api.openai.com/v1/chat/completions";
            var model = _config["AiAssistant:Model"];
            if (string.IsNullOrWhiteSpace(model)) model = "gpt-4o-mini";

            var messages = new List<object>
            {
                new { role = "system", content = BuildSystemPrompt(workspace, taxCode) }
            };
            if (history != null)
            {
                foreach (var turn in history.TakeLast(6))
                {
                    if (string.IsNullOrWhiteSpace(turn.Text)) continue;
                    var role = string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase) ? "user" : "assistant";
                    messages.Add(new { role, content = turn.Text.Trim() });
                }
            }
            messages.Add(new { role = "user", content = question });

            var payload = JsonSerializer.Serialize(new { model, messages });
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
        }
        catch
        {
            return null;
        }
    }

    private static string BuildSystemPrompt(Workspace? workspace, string? taxCode)
    {
        var org = workspace?.OrgName ?? "THL Consulting";
        var role = FriendlyRole(workspace?.Role);
        var mst = string.IsNullOrWhiteSpace(taxCode) ? "chưa chọn" : taxCode;
        return $"""
            Bạn là Trợ lý AI thân thiện, thông minh của phần mềm Trợ lý Kế toán THL.
            Trả lời tự nhiên, ngắn gọn, dễ hiểu bằng tiếng Việt. Với câu chào hỏi thông thường ("alo", "chào"...), đáp lại thân thiện và gợi ý hỗ trợ.
            Kiến thức chính xác về các tính năng thật trong website:
            - Thanh công cụ trên cùng: chọn Tổ chức (THL, AMA...), chọn MST đang làm việc, Quản trị tài khoản (/admin/iam), Kho Drive, Phản hồi (hỗ trợ dán ảnh Ctrl+V và kéo thả file), Hướng dẫn tương tác Spotlight từng bước.
            - Hóa đơn điện tử: đồng bộ mua vào/bán ra/máy tính tiền từ cổng Thuế, tiến độ hiển thị ở toast nổi góc dưới; xuất bảng kê Excel/XML/HTML/PDF gộp 2 mặt, nhập XML/ZIP, cờ kê khai, kiểm tra rủi ro nhà cung cấp.
            - Tờ khai thuế (DVC, TĐT) & Giấy nộp tiền NSNN: đồng bộ song song 2 cổng có toast tiến độ riêng; trạng thái PARTIAL nghĩa là đã lấy phần lớn nhưng có cảnh báo cần xem lại.
            - Lịch đồng bộ & Hàng đợi chạy bù: theo dõi 7 luồng dữ liệu, tự lưu lỗi HTTP 429 hoặc thiếu XML ra hàng đợi bền để chạy bù tự động; nếu gặp HTTP 401 / dse_processorId (hết phiên) sẽ tạm dừng để bảo vệ tài khoản và tự chạy tiếp khi kết nối lại.
            - Kho Google Drive & PGlite: liên kết Gmail chủ kho (>= 10 GB trống), chia thư mục theo MST và Năm YYYY (tên file bắt đầu bằng <MM>_); mỗi máy khách dùng DB PostgreSQL (PGlite) ở trình duyệt và đồng bộ nhóm qua 1 file duy nhất 04_GoiDongBo_PGlite/ETax_PGlite_Latest_<MST>.json.gz.
            - Phân quyền (/admin/iam): nhân viên đăng nhập Google lần đầu tự vào trạng thái Chờ duyệt (xếp đầu danh sách), hoặc OWNER mời Gmail; OWNER có thể phân vai trò, chia nhóm, gán MST và xóa tài khoản/MST/kho Drive.
            Ngữ cảnh người dùng hiện tại: Tổ chức={org}, Vai trò={role}, MST đang xem={mst}.
            Không bịa tính năng chưa tồn tại và không yêu cầu người dùng cung cấp mật khẩu hay token.
            """;
    }
}
