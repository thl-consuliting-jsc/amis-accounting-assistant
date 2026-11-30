# KIẾN TRÚC & LUỒNG VẬN HÀNH PHẦN MỀM FDI ACCOUNTING
*(Bản Tinh Gọn & Tương Phản Cao - Rõ Nét Trên Mọi Giao Diện Sáng / Tối)*

> **Bản chất của FDI:** Là một ứng dụng **Desktop lai (Electron)**, bên trong tự khởi chạy một **Web Server ngầm (Fastify)** và một **Cơ sở dữ liệu PostgreSQL cục bộ** độc lập trên máy người dùng, đồng thời kết nối Cổng Tổng cục Thuế để đồng bộ hóa đơn.

---

## ⚡ 1. SƠ ĐỒ TỔNG THỂ DỮ LIỆU (HIGH-LEVEL OVERVIEW)

```mermaid
flowchart LR
    A["👤 KẾ TOÁN<br/>(Giao diện Nuxt/Vue)"] 
    -->|"1. Bấm nút"| B["⚡ BACKEND NGẦM<br/>(Electron Main + Fastify:52783)"]
    
    B -->|"2. Kéo HĐ"| C["🌐 CỔNG TỔNG CỤC THUẾ<br/>(hoadondientu.gdt.gov.vn)"]
    C -->|"3. Trả về HĐ & XML ZIP"| B
    
    B -->|"4. Lưu trữ"| D[("💾 POSTGRESQL<br/>(Port: 54331)")]
    
    B -->|"5. Xuất file"| E["📊 EXCEL MISA<br/>(4 Sheet chuẩn)"]
```

---

## 🧩 2. BỐN KHỐI THÀNH PHẦN CHÍNH (COMPONENTS)

| Khối | Công nghệ | Nhiệm vụ chính |
| :--- | :--- | :--- |
| **1. Giao diện (Frontend)** | Nuxt 3 / Vue 3 + PrimeVue | Hiển thị bảng hóa đơn, nhập Captcha, chọn kỳ kê khai thuế. |
| **2. Cầu nối (IPC & Fastify)** | Electron Preload + tRPC 10 + Fastify (:52783) | Nhận lệnh từ UI, điều phối kéo dữ liệu và xử lý nghiệp vụ. |
| **3. CSDL Cục bộ (Database)** | Portable PostgreSQL (:54331) + Prisma ORM | Lưu trữ toàn bộ Hóa đơn, Chi tiết mặt hàng, Danh bạ đối tác. |
| **4. Cổng Thuế (GDT Portal)** | REST API Cổng Tổng cục Thuế | Cung cấp Captcha, xác thực JWT, tra cứu HĐĐT mua vào / bán ra. |

---

## 🔄 3. BỐN LUỒNG CHẠY CỐT LÕI (CORE FLOWS)

### 🟢 Luồng A: Khởi động Ứng dụng (App Startup)
Khi người dùng mở `FDI-Accounting-and-Tax.exe`:

```mermaid
flowchart TD
    M1["1️⃣ Mở FDI.exe"] 
    --> M2["2️⃣ Tự động bật PostgreSQL cục bộ (Port 54331)"]
    --> M3["3️⃣ Bật máy chủ ngầm Fastify & tRPC (:52783)"]
    --> M4["4️⃣ Mở cửa sổ giao diện chính (Nuxt 3 SPA)"]
    --> M5["✅ Sẵn sàng sử dụng"]
```

---

### 🟡 Luồng B: Đồng bộ Hóa Đơn từ Cổng Thuế (GDT Sync Flow)
*(Được thiết kế dạng khối tương phản cao, chống lóa/mờ trên nền Dark Mode)*

```mermaid
flowchart TD
    subgraph GIAI_DOAN_1["BƯỚC 1: XÁC THỰC TÀI KHOẢN"]
        B1["Kế toán bấm 'Đồng bộ hóa đơn'"]
        --> B2["Lấy mã Captcha từ Cổng Thuế<br/>GET /api/captcha"]
        --> B3["Người dùng nhập MST, Mật khẩu & Mã Captcha"]
        --> B4["Gửi đăng nhập nhận Token JWT (Thời hạn 24h)<br/>POST /security-taxpayer/authenticate"]
    end

    subgraph GIAI_DOAN_2["BƯỚC 2: QUY TRÌNH KÉO DỮ LIỆU THEO LÁT CẮT"]
        B4 --> C1["Chia khoảng thời gian thành các lát cắt ≤ 30 ngày<br/>(VD: 01/10 - 30/10, 01/11 - 26/11)"]
        --> C2["Kéo trang đầu tiên danh sách HĐ<br/>GET /query/invoices/purchase (hoặc sold)"]
        --> C3["Lướt các trang tiếp theo qua mã token 'state'<br/>GET /sco-query?state=..."]
        --> C4["Kéo chi tiết từng dòng mặt hàng của từng HĐ<br/>GET /invoices/detail?nbmst=...&shdon=..."]
        --> C5["Tải tệp ZIP chứa file XML hóa đơn gốc<br/>GET /invoices/export-xml"]
    end

    subgraph GIAI_DOAN_3["BƯỚC 3: LƯU TRỮ VÀ HIỂN THỊ"]
        C5 --> D1["Ghi dữ liệu vào PostgreSQL cục bộ (Port 54331)<br/>Bảng 'Invoice' & Bảng 'HdHhdVu'"]
        --> D2["Cập nhật bảng danh sách lên màn hình cho Kế toán"]
    end
```

#### Chi tiết các bước thực hiện:
1. **Lấy Captcha:** Giao diện gọi Cổng Thuế hiển thị ảnh xác thực.
2. **Đăng nhập:** Nhận Bearer Token JWT để gắn vào Header mọi yêu cầu tiếp theo.
3. **Cắt lát ngày:** Do Cổng Thuế chặn tra cứu quá dài, FDI tự động băm nhỏ thời gian thành các khoảng $\le 30$ ngày.
4. **Phân trang lướt tiếp:** Trang 1 gọi `/query/...` trả về danh sách kèm mã `state`. Trang sau gọi `/sco-query?state=...` cho tới khi hết hóa đơn.
5. **Chi tiết & XML:** Mỗi hóa đơn được gọi thêm `/detail` để bóc tách từng mặt hàng và tải file `.zip` gốc.
6. **Lưu DB:** Ghi đồng thời vào bảng `Invoice` và bảng `HdHhdVu` trên PostgreSQL cục bộ.

---

### 🟠 Luồng C: Xử Lý Hóa Đơn Thay Thế / Điều Chỉnh
Tự động lọc trạng thái để tránh kê khai trùng số tiền:

```mermaid
flowchart TD
    H["Hóa đơn mới kéo về từ Cổng Thuế"] --> K{"Kiểm tra mã trạng thái (ttxly)"}
    
    K -->|"ttxly = 1<br/>(Hóa đơn Gốc)"| S1["✅ Hợp lệ đưa vào kê khai thuế"]
    
    K -->|"ttxly = 2 hoặc 3<br/>(Bị Thay thế / Bị Hủy)"| S2["⛔ Gắn cờ: isNotForDeclaration = true<br/>(Tự động LOẠI BỎ khỏi tờ khai thuế)"]
    
    K -->|"ttxly = 4 hoặc 5<br/>(Hóa đơn Điều chỉnh)"| S3["🔗 Nhóm vào RelativeInvoiceGroup<br/>(Liên kết trực tiếp với số hóa đơn gốc)"]
    
    S1 & S2 & S3 --> R["Tra cứu cảnh báo rủi ro MST Doanh nghiệp"]
```

---

### 🔵 Luồng D: Xuất Báo Cáo & File MISA AMIS (Export Engine)

```mermaid
flowchart LR
    F1["1. Chọn kỳ kê khai<br/>(VD: Quý 3/2026)"] 
    --> F2["2. Trích xuất PostgreSQL<br/>(Bỏ HĐ có isNotForDeclaration=true)"]
    --> F3["3. Tạo File Excel 4 Sheet:<br/>• Sheet 1: Bảng kê Mua vào (01-2/GTGT)<br/>• Sheet 2: Bảng kê Bán ra (01-1/GTGT)<br/>• Sheet 3: Chi tiết Hàng hóa - Dịch vụ<br/>• Sheet 4: Tổng hợp Tờ khai thuế"]
    --> F4["4. 📂 Mở thư mục chứa file Excel hoàn tất"]
```

---

## 🗄️ 4. BẢNG DỮ LIỆU CỐT LÕI (DATABASE SIMPLIFIED)

| Bảng (Table) | Ý nghĩa nghiệp vụ | Các trường quan trọng nhất |
| :--- | :--- | :--- |
| **`Company`** | Doanh nghiệp đang quản lý | `taxCode` (MST), `name` (Tên Cty), `cqtQL` (Cơ quan thuế quản lý) |
| **`Invoice`** | Hóa đơn điện tử | `nbmst` (MST bán), `nmmst` (MST mua), `shdon` (Số HĐ), `khhdon` (Ký hiệu), `tgtcthue` (Tiền chưa thuế), `tgtthue` (Tiền thuế), `ttxly` (Mã xử lý), `isNotForDeclaration` (Bỏ qua tờ khai) |
| **`HdHhdVu`** | Dòng hàng hóa / dịch vụ chi tiết | `thhdvu` (Tên hàng), `sluong` (Số lượng), `dgia` (Đơn giá), `thtien` (Thành tiền), `tsuat` (Thuế suất %), `tthue` (Tiền thuế) |
| **`RelativeInvoiceGroup`** | Nhóm quan hệ HĐ điều chỉnh/thay thế | `originalInvoiceId` (Mã HĐ Gốc), `groupType` (Loại liên kết) |
| **`NhaCungCap`** | Danh bạ đối tác & rủi ro thuế | `taxCode` (MST), `name`, `status` (Tình trạng hoạt động của DN) |

---

## 🔑 5. THÔNG SỐ KỸ THUẬT QUAN TRỌNG NHẤT (CHEATSHEET)

* **PostgreSQL cục bộ:** Port `54331` | User: `postgres` | Password: `y2NrzEWOvsGnhNxa` | Database: `postgres`
* **Fastify Microservice:** `http://127.0.0.1:52783/trpc`
* **Cổng Tổng cục Thuế:** `https://hoadondientu.gdt.gov.vn/api`
* **Headers bắt buộc khi gọi Cổng Thuế:**
  * `Origin: https://hoadondientu.gdt.gov.vn`
  * `Referer: https://hoadondientu.gdt.gov.vn/`
  * `End-Point: /`
  * `Priority: u=1, i`
  * `Authorization: Bearer <JWT_Token>`
* **Cơ chế phân trang:** Trang 1 gọi `/query/...` (nhận mã `state`), trang tiếp theo gọi `/sco-query?state=<token>`.
