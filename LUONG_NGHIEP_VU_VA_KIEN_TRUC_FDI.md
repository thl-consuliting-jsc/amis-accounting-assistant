# KIẾN TRÚC & LUỒNG VẬN HÀNH PHẦN MỀM FDI ACCOUNTING
*(Bản Tinh Gọn - Dễ Hiểu Nhất Dành Cho Lập Trình Viên & Kế Toán)*

> **Bản chất của FDI:** Là một ứng dụng **Desktop lai (Electron)**, bên trong tự khởi chạy một **Web Server ngầm (Fastify)** và một **Cơ sở dữ liệu PostgreSQL cục bộ** độc lập trên máy người dùng, đồng thời gọi API Cổng Thuế để đồng bộ hóa đơn.

---

## ⚡ 1. SƠ ĐỒ TỔNG THỂ 1 PHÚT LÀ HIỂU (BẢN ĐỒ DỮ LIỆU)

```mermaid
flowchart LR
    A["👤 KẾ TOÁN<br/>(Giao diện Nuxt/Vue)"] 
    -->|"1. Bấm nút<br/>(IPC Bridge)"| B["⚡ BACKEND NGẦM<br/>(Electron Main + Fastify:52783)"]
    
    B -->|"2. Xác thực & Kéo HĐ"| C["🌐 CỔNG TỔNG CỤC THUẾ<br/>(hoadondientu.gdt.gov.vn)"]
    C -->|"3. Trả về HĐ & XML ZIP"| B
    
    B -->|"4. Phân loại & Lưu trữ"| D[("💾 POSTGRESQL<br/>(Port: 54331)")]
    
    B -->|"5. Xuất báo cáo"| E["📊 FILE EXCEL MISA<br/>(4 Sheet chuẩn)"]
```

---

## 🧩 2. BỐN KHỐI THÀNH PHẦN CHÍNH (COMPONENTS)

| Khối | Công nghệ | Nhiệm vụ chính |
| :--- | :--- | :--- |
| **1. Giao diện (Frontend)** | Nuxt 3 / Vue 3 + PrimeVue | Hiển thị bảng hóa đơn, nhập Captcha, chọn kỳ kê khai thuế. |
| **2. Cầu nối (IPC & Fastify)** | Electron Preload + tRPC 10 + Fastify (:52783) | Nhận lệnh từ UI, điều phối kéo dữ liệu và xử lý nghiệp vụ. |
| **3. CSDL Cục bộ (Database)** | Portable PostgreSQL (:54331) + Prisma ORM | Lưu trữ toàn bộ Hóa đơn, Chi tiết mặt hàng, Danh bạ nhà cung cấp. |
| **4. Cổng Thuế (GDT Portal)** | REST API Cổng Tổng cục Thuế | Cung cấp Captcha, xác thực JWT, tra cứu HĐĐT mua vào / bán ra. |

---

## 🔄 3. BỐN LUỒNG CHẠY CỐT LÕI (CORE FLOWS)

### 🟢 Luồng A: Khởi động Ứng dụng (App Startup)
Khi người dùng mở `FDI-Accounting-and-Tax.exe`:
```mermaid
flowchart TD
    M1["Mở FDI.exe"] --> M2["Bật PostgreSQL cục bộ ngầm (Port 54331)"]
    M2 --> M3["Khởi động Fastify HTTP & tRPC Router (:52783)"]
    M3 --> M4["Mở cửa sổ giao diện chính (Nuxt 3 SPA)"]
    M4 --> M5["Sẵn sàng làm việc"]
```

---

### 🟡 Luồng B: Đồng bộ Hóa Đơn từ Cổng Thuế (GDT Sync)
Đây là nghiệp vụ quan trọng nhất của phần mềm:

```mermaid
sequenceDiagram
    autonumber
    actor KT as Kế toán
    participant UI as Giao diện FDI
    participant Backend as Fastify / tRPC
    participant GDT as Cổng Tổng Cục Thuế
    participant DB as PostgreSQL (:54331)

    KT->>UI: Bấm "Đồng bộ hóa đơn"
    UI->>GDT: Lấy ảnh Captcha (/api/captcha)
    GDT-->>UI: Hiển thị ảnh mã kiểm tra
    KT->>UI: Nhập MST, Mật khẩu, Captcha
    UI->>GDT: Đăng nhập (/security-taxpayer/authenticate)
    GDT-->>UI: Trả về JWT Token (Thời hạn 24h)

    rect rgb(240, 248, 255)
    note over Backend,GDT: Vòng lặp lấy hóa đơn theo từng lát cắt ≤ 30 ngày
    Backend->>GDT: 1. Kéo danh sách tóm tắt (/query/invoices/...)
    Backend->>GDT: 2. Lướt các trang tiếp theo (/sco-query?state=...)
    Backend->>GDT: 3. Lấy chi tiết từng dòng mặt hàng (/invoices/detail)
    Backend->>GDT: 4. Tải file ZIP chứa XML gốc (/invoices/export-xml)
    end

    Backend->>DB: Lưu Hóa đơn (Invoice) & Chi tiết (HdHhdVu)
    DB-->>UI: Cập nhật danh sách lên bảng màn hình
```

---

### 🟠 Luồng C: Bộ Máy Xử Lý Nghiệp Vụ & Hóa Đơn Thay Thế
Hệ thống tự động phát hiện quan hệ giữa các hóa đơn để tránh kê khai trùng:

```mermaid
flowchart TD
    H["Hóa đơn mới kéo về"] --> K{"Kiểm tra mã trạng thái (ttxly)"}
    
    K -->|"ttxly = 1<br/>(Hóa đơn Gốc)"| S1["✅ Hợp lệ đưa vào kê khai thuế"]
    
    K -->|"ttxly = 2 hoặc 3<br/>(Bị Thay thế / Bị Hủy)"| S2["⛔ Gắn cờ: isNotForDeclaration = true<br/>(Tự động loại bỏ khỏi tờ khai)"]
    
    K -->|"ttxly = 4 hoặc 5<br/>(Hóa đơn Điều chỉnh)"| S3["🔗 Nhóm vào RelativeInvoiceGroup<br/>(Liên kết trực tiếp với số hóa đơn gốc)"]
    
    S1 & S2 & S3 --> R["Tra cứu cảnh báo rủi ro MST Người Bán"]
```

---

### 🔵 Luồng D: Xuất Báo Cáo & File MISA AMIS (Export Engine)
Tạo bảng tính Excel chuẩn quy định kế toán:

```mermaid
flowchart LR
    F1["Kế toán chọn kỳ<br/>(VD: Quý 3/2026)"] 
    --> F2["Trích xuất PostgreSQL<br/>(Loại bỏ HĐ bị thay thế)"]
    --> F3["Tạo File Excel 4 Sheet:<br/>1. Bảng kê Mua vào (01-2/GTGT)<br/>2. Bảng kê Bán ra (01-1/GTGT)<br/>3. Chi tiết Hàng hóa - Dịch vụ<br/>4. Tổng hợp Tờ khai thuế"]
    --> F4["📂 Mở thư mục chứa file Excel hoàn tất"]
```

---

## 🗄️ 4. BẢNG THỰC THỂ DỮ LIỆU CỐT LÕI (DATABASE SIMPLIFIED)

| Bảng (Table) | Ý nghĩa nghiệp vụ | Các cột quan trọng nhất |
| :--- | :--- | :--- |
| **`Company`** | Doanh nghiệp đang quản lý | `taxCode` (MST), `name` (Tên Cty), `cqtQL` (Cơ quan thuế) |
| **`Invoice`** | Hóa đơn điện tử | `nbmst` (MST bán), `nmmst` (MST mua), `shdon` (Số HĐ), `khhdon` (Ký hiệu), `tgtcthue` (Tiền chưa thuế), `tgtthue` (Tiền thuế), `ttxly` (Trạng thái), `isNotForDeclaration` (Bỏ qua tờ khai) |
| **`HdHhdVu`** | Từng dòng hàng hóa / dịch vụ | `thhdvu` (Tên hàng), `sluong` (Số lượng), `dgia` (Đơn giá), `thtien` (Thành tiền), `tsuat` (Thuế suất %), `tthue` (Tiền thuế) |
| **`RelativeInvoiceGroup`** | Nhóm quan hệ HĐ điều chỉnh/thay thế | `originalInvoiceId` (HĐ Gốc), `groupType` (Loại liên kết) |
| **`NhaCungCap`** | Danh bạ đối tác & kiểm tra rủi ro | `taxCode` (MST), `name`, `status` (Tình trạng hoạt động) |

---

## 🔑 5. THÔNG SỐ KỸ THUẬT QUAN TRỌNG NHẤT (CHEATSHEET)

* **PostgreSQL nhúng:** Port `54331` | User: `postgres` | Password: `y2NrzEWOvsGnhNxa` | Database: `postgres`
* **Fastify Microservice:** `http://127.0.0.1:52783/trpc`
* **Cổng Tổng cục Thuế:** `https://hoadondientu.gdt.gov.vn/api`
* **Headers bắt buộc khi gọi Cổng Thuế:**
  * `Origin: https://hoadondientu.gdt.gov.vn`
  * `Referer: https://hoadondientu.gdt.gov.vn/`
  * `End-Point: /`
  * `Priority: u=1, i`
  * `Authorization: Bearer <JWT_Token>`
* **Quy tắc phân trang:** Trang 1 gọi `/query/...` (nhận kèm trường `state`), các trang sau gọi `/sco-query?state=<token>`.
