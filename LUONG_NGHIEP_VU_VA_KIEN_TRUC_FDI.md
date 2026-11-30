# TÀI LIỆU TOÀN DIỆN: KIẾN TRÚC VÀ CÁC LUỒNG THI HÀNH PHẦN MỀM FDI ACCOUNTING & TAX

> **Nguồn trích xuất:** Decompile & AST Analysis từ bản cài đặt gốc `FDI-Accounting-and-Tax` (`app.asar`, `dist-electron/main.js`, `preload.js`, `.output/public/_nuxt/*.js`, `schema.prisma`).  
> **Phiên bản hệ thống:** Electron 33.x + Nuxt 3 (Vue 3) + Fastify 5.x + tRPC 10.x + Prisma ORM + PostgreSQL 16.x + Cổng HĐĐT TCT (`hoadondientu.gdt.gov.vn`).

---

## MỤC LỤC
1. [TỔNG QUAN KIẾN TRÚC HỆ THỐNG ĐA TẦNG (HIGH-LEVEL ARCHITECTURE)](#1-tổng-quan-kiến-trúc-hệ-thống-đa-tầng)
2. [LUỒNG 1: KHỞI ĐỘNG VÀ QUẢN LÝ TIẾN TRÌNH CON (BOOTSTRAP & LIFECYCLE)](#2-luồng-1-khởi-động-và-quản-lý-tiến-trình-con)
3. [LUỒNG 2: GIAO TIẾP NỘI BỘ IPC & tRPC ĐẦY ĐỦ](#3-luồng-2-giao-tiếp-nội-bộ-ipc--trpc-đầy-đủ)
4. [LUỒNG 3: ĐỒNG BỘ HÓA ĐƠN ĐIỆN TỬ TỪ CỔNG TỔNG CỤC THUẾ (GDT SYNC FLOW)](#4-luồng-3-đồng-bộ-hóa-đơn-điện-tử-từ-cổng-tổng-cục-thuế-gdt-sync-flow)
5. [LUỒNG 4: MÔ HÌNH DỮ LIỆU & QUAN HỆ PRISMA (DATABASE ERD & STATE MACHINE)](#5-luồng-4-mô-hình-dữ-liệu--quan-hệ-prisma)
6. [LUỒNG 5: BỘ MÁY XỬ LÝ HÓA ĐƠN ĐIỀU CHỈNH / THAY THẾ & TRA CỨU RỦI RO](#6-luồng-5-bộ-máy-xử-lý-hóa-đơn-điều-chỉnh--thay-thế--tra-cứu-rủi-ro)
7. [LUỒNG 6: XUẤT BÁO CÁO EXCEL MISA & TỜ KHAI THUẾ (EXPORT ENGINE)](#7-luồng-6-xuất-báo-cáo-excel-misa--tờ-khai-thuế-export-engine)

---

## 1. TỔNG QUAN KIẾN TRÚC HỆ THỐNG ĐA TẦNG

Phần mềm FDI sử dụng kiến trúc Desktop lai (Hybrid Desktop App) kết hợp giữa Electron, Fastify Microservice, Prisma ORM và CSDL PostgreSQL nhúng:

```mermaid
flowchart TB
    subgraph UI_LAYER["1. TẦNG GIAO DIỆN (Nuxt 3 / Vue 3)"]
        UI["Nuxt 3 SPA (Renderer Process)<br/>PrimeVue UI + TailwindCSS<br/>Đóng gói tại: .output/public/"]
    end

    subgraph DESKTOP_BRIDGE["2. TẦNG CẦU NỐI BẢO MẬT (Electron Preload)"]
        Preload["preload.js<br/>contextBridge.exposeInMainWorld('api', ...)<br/>- trpc: IPC Invoke<br/>- export-invoices<br/>- print, exportPDF"]
    end

    subgraph ELECTRON_MAIN["3. TẦNG TIẾN TRÌNH CHÍNH (Electron Main Process)"]
        MainProcess["dist-electron/main.js<br/>- Quản lý cửa sổ BrowserWindow<br/>- Spawn Child Process: PostgreSQL<br/>- Khởi tạo Fastify HTTP Server (:52783)<br/>- Điều phối IPC ipcMain.handle('trpc')"]
        FastifyServer["Fastify Server (Port 52783)<br/>Endpoint: /trpc/*<br/>Fastify-TRPC Plugin Adapter"]
    end

    subgraph BACKEND_SERVICES["4. TẦNG NGHIỆP VỤ (tRPC Routers)"]
        HddtRouter["hoaDonDienTuRouter<br/>(Gọi API Cổng Thuế)"]
        InvRepo["invoiceRepository<br/>(Lọc, Phân trang, CRUD)"]
        CompMgr["companyAccountsManager<br/>(Tài khoản, Kỳ kê khai)"]
        ReportSvc["reportAndDeclarationService<br/>(Tính thuế GTGT, Sổ quỹ)"]
    end

    subgraph DATA_ACCESS["5. TẦNG TRUY XUẤT DỮ LIỆU (Prisma ORM)"]
        Prisma["@prisma/client + @prisma/adapter-pg<br/>Client Pool Npgsql / pg"]
    end

    subgraph DB_SERVER["6. CƠ SỞ DỮ LIỆU (Portable PostgreSQL)"]
        PG["PostgreSQL Server (Port: 54331)<br/>Database: postgres<br/>User: postgres<br/>Pass: y2NrzEWOvsGnhNxa<br/>Schema: public"]
    end

    subgraph EXTERNAL_APIS["7. DỊCH VỤ NGOÀI (External APIs)"]
        GDT["Cổng HĐĐT Tổng cục Thuế<br/>https://hoadondientu.gdt.gov.vn/api"]
        LicenseServer["License & Update Server<br/>https://api-license-center.thay-duc-ke-toan.com"]
    end

    UI -->|Gọi hàm qua window.api| Preload
    Preload -->|ipcRenderer.invoke('trpc', req)| MainProcess
    MainProcess -->|Fastify Inject / Loopback HTTP| FastifyServer
    FastifyServer --> HddtRouter & InvRepo & CompMgr & ReportSvc
    HddtRouter -->|HTTP Axios + Mimic Headers| GDT
    MainProcess -->|HTTP License Check| LicenseServer
    HddtRouter & InvRepo & CompMgr & ReportSvc --> Prisma
    Prisma -->|TCP localhost:54331| PG
```

---

## 2. LUỒNG 1: KHỞI ĐỘNG VÀ QUẢN LÝ TIẾN TRÌNH CON

Khi người dùng mở tệp thực thi `FDI-Accounting-and-Tax.exe`:

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng
    participant Exe as FDI.exe (Launcher)
    participant PG_Service as PostgreSQL Portable (Port 54331)
    participant ElectronMain as dist-electron/main.js
    participant Fastify as Fastify HTTP (:52783)
    participant Prisma as Prisma Engine
    participant Win as BrowserWindow (Vue UI)

    User->>Exe: Nhấp đúp mở ứng dụng
    Exe->>ElectronMain: Khởi động Electron Runtime Node.js
    
    rect rgb(240, 248, 255)
    note right of ElectronMain: Khởi tạo CSDL nội bộ
    ElectronMain->>ElectronMain: Kiểm tra socket port 54331
    alt Chưa chạy PostgreSQL
        ElectronMain->>PG_Service: spawn child_process: pg_ctl start -D data -p 54331
        PG_Service-->>ElectronMain: Ready for connections
    end
    end

    rect rgb(255, 250, 240)
    note right of ElectronMain: Khởi tạo Fastify & tRPC
    ElectronMain->>Fastify: fastify.listen({ port: 52783, host: '127.0.0.1' })
    Fastify->>Prisma: prisma.$connect("postgresql://postgres:y2NrzEWOvsGnhNxa@localhost:54331/postgres")
    Prisma-->>Fastify: Kết nối thành công
    Fastify-->>ElectronMain: HTTP Server Ready
    end

    rect rgb(240, 255, 240)
    note right of ElectronMain: Tải giao diện người dùng
    ElectronMain->>Win: new BrowserWindow({ webPreferences: { preload: 'preload.js' } })
    Win->>Win: Tải file:///.output/public/index.html
    Win->>ElectronMain: window.api.trpc('company.getCurrent')
    ElectronMain-->>Win: Trả về thông tin Công ty đang chọn
    Win-->>User: Hiển thị màn hình Dashboard
    end
```

---

## 3. LUỒNG 2: GIAO TIẾP NỘI BỘ IPC & tRPC ĐẦY ĐỦ

Ứng dụng FDI sử dụng mô hình tRPC qua cả **Electron IPC Bridge** và **Fastify Loopback**:

```mermaid
sequenceDiagram
    autonumber
    participant UI as Nuxt 3 Frontend (Page / Component)
    participant Preload as preload.js (window.api)
    participant IPC as ipcMain.handle('trpc')
    participant Router as tRPC appRouter
    participant Prisma as Prisma Client
    participant DB as PostgreSQL (Port 54331)

    UI->>Preload: api.trpc('invoices.getList', { companyId, filter, page: 1, limit: 50 })
    Preload->>IPC: ipcRenderer.invoke('trpc', { path, input, type: 'query' })
    IPC->>Router: appRouter.createCaller(ctx).invoices.getList(input)
    Router->>Prisma: prisma.invoice.findMany({ where: {...}, include: { hdhhdvu: true } })
    Prisma->>DB: SELECT * FROM "Invoice" LEFT JOIN "HdHhdVu" ... WHERE "companyId" = $1
    DB-->>Prisma: Bảng kết quả SQL
    Prisma-->>Router: Array<InvoiceEntity>
    Router-->>IPC: JSON Response Data
    IPC-->>Preload: resolve(data)
    Preload-->>UI: reactive state cập nhật -> Render bảng hóa đơn
```

---

## 4. LUỒNG 3: ĐỒNG BỘ HÓA ĐƠN ĐIỆN TỬ TỪ CỔNG TỔNG CỤC THUẾ (GDT SYNC FLOW)

Đây là **trái tim nghiệp vụ** của phần mềm FDI để lấy dữ liệu từ hệ thống HĐĐT quốc gia.

### Bảng đối chiếu Headers giả lập trình duyệt:
FDI gửi request lên `https://hoadondientu.gdt.gov.vn/api/...` với cấu hình bắt buộc:
* `Origin: https://hoadondientu.gdt.gov.vn`
* `Referer: https://hoadondientu.gdt.gov.vn/`
* `End-Point: /`
* `Priority: u=1, i`
* `Accept-Language: vi`
* `Request-Id: <uuid v4>`
* `Authorization: Bearer <access_token>` (nếu đã đăng nhập)

```mermaid
flowchart TD
    Start([Người dùng bấm: Bắt đầu đồng bộ]) --> CheckToken{Đã có Token TCT chưa?}

    subgraph AUTH_FLOW["1. LUỒNG XÁC THỰC (AUTHENTICATION)"]
        CheckToken -- Chưa có --> GetCaptcha["GET /captcha<br/>Nhận SVG Captcha + captchaKey"]
        GetCaptcha --> RenderCaptcha["Vẽ SVG Captcha lên màn hình UI"]
        RenderCaptcha --> InputCreds["Người dùng nhập: MST, Password, Mã Captcha"]
        InputCreds --> PostAuth["POST /security-taxpayer/authenticate<br/>Body: { username, password, cvalue, ckey }"]
        PostAuth --> CheckAuthResult{Thành công?}
        CheckAuthResult -- Thất bại --> ShowErr["Báo lỗi mật khẩu / Sai mã captcha"]
        CheckAuthResult -- Thành công --> SaveToken["Lưu Bearer Access Token vào Session"]
    end

    subgraph SYNC_FLOW["2. VÒNG LẶP ĐỒNG BỘ THEO LÁT CẮT (DATE CHUNKING)"]
        CheckToken -- Đã có --> SplitDate["Chia khoảng ngày thành các block ≤ 30 ngày<br/>(VD: 01/10 - 30/10, 01/11 - 26/11)"]
        SaveToken --> SplitDate
        SplitDate --> LoopBlocks["Lặp qua từng block [Từ ngày, Đến ngày]"]
        
        LoopBlocks --> InitQuery["GET /query/invoices/purchase (hoặc sold)<br/>Params: sort=tdlap:desc, size=50, tdlap=ge=...;tdlap=le=..."]
        
        InitQuery --> CheckState{Response có<br/>trường 'state'?}
        CheckState -- Có state token --> ScoQuery["Vòng lặp trang tiếp theo:<br/>GET /sco-query/invoices/purchase?state=..."]
        CheckState -- Hết danh sách (state rỗng) --> DetailPhase["Chuyển sang bước lấy chi tiết"]
        ScoQuery --> AppendList["Ghi nhận Header danh sách hóa đơn (nbmst, khmhd, shd,...)"]
        AppendList --> CheckState
    end

    subgraph DETAIL_FLOW["3. TRÍCH XUẤT DÒNG CHI TIẾT & TỆP GỐC"]
        DetailPhase --> LoopInv["Lặp qua từng Hóa đơn đã lấy Header"]
        LoopInv --> FetchDetail["GET /invoices/detail?nbmst=...&khhdon=...&shdon=...<br/>Nhận mảng chi tiết mặt hàng: hdhhdvu"]
        FetchDetail --> FetchXml["GET /invoices/export-xml (Tải file ZIP XML hóa đơn gốc)"]
        FetchXml --> FetchRelative["GET /invoices/relative (Kiểm tra liên kết điều chỉnh/thay thế)"]
    end

    subgraph DB_PERSIST["4. GHI DỮ LIỆU VÀO POSTGRESQL (PRISMA TRANSACTION)"]
        FetchRelative --> UpsertInv["Prisma: Upsert 'Invoice'<br/>Khóa chính nghiệp vụ: (nbmst, khmhd, khhdon, shdon)"]
        UpsertInv --> UpsertRows["Prisma: Upsert từng dòng 'HdHhdVu'<br/>(stt, thhdvu, sluong, dgia, thtien, tlchkhau, tthue)"]
        UpsertRows --> UpsertNCC["Prisma: Upsert 'NhaCungCap'<br/>Cập nhật danh bạ nhà cung cấp tự động"]
        UpsertRows --> LogSync["Ghi lịch sử vào 'SyncHistory'"]
    end

    LogSync --> NextBlock{Còn block ngày<br/>tiếp theo?}
    NextBlock -- Còn --> LoopBlocks
    NextBlock -- Hoàn tất --> Done([Cập nhật bảng UI & Thông báo xong])
```

---

## 5. LUỒNG 4: MÔ HÌNH DỮ LIỆU & QUAN HỆ PRISMA (DATABASE ERD)

Dưới đây là sơ đồ thực thể liên kết trích xuất từ `schema.prisma` chuẩn của phần mềm FDI:

```mermaid
erDiagram
    Company ||--o{ Invoice : "sở hữu"
    Company ||--o{ NhaCungCap : "quản lý danh bạ"
    Company ||--o{ SyncHistory : "lưu vết đồng bộ"
    Company ||--o{ CashBook : "sổ thu chi"
    Company ||--o{ BankAccountTransaction : "sổ phụ ngân hàng"

    Invoice ||--o{ HdHhdVu : "gồm các dòng mặt hàng (1-N)"
    Invoice }o--o| RelativeInvoiceGroup : "thuộc nhóm hóa đơn liên quan"

    Company {
        string id PK
        string taxCode "MST Công ty (10 hoặc 14 số)"
        string name "Tên công ty"
        string address "Địa chỉ ĐKKD"
        string cqtQL "Cơ quan thuế quản lý"
        string gdtUsername "Tài khoản Cổng Thuế"
        string gdtPassword "Mật khẩu Cổng Thuế đã mã hóa"
        datetime createdAt
    }

    Invoice {
        string id PK
        string companyId FK "Mã công ty"
        string invoiceType "PURCHASE (Mua vào) | SOLD (Bán ra)"
        string idHdon "ID duy nhất từ Cổng TCT"
        string nbmst "MST người bán"
        string nbten "Tên người bán"
        string nmdcthd "Địa chỉ người bán"
        string nmmst "MST người mua"
        string nmten "Tên người mua"
        string khmhd "Ký hiệu mẫu hóa đơn (1, 2,...)"
        string khhdon "Ký hiệu hóa đơn (C26T, 1C26T,...)"
        string shdon "Số hóa đơn (1..8 chữ số)"
        datetime tdlap "Ngày lập hóa đơn"
        datetime tdllap "Ngày ký số / duyệt"
        float tgtcthue "Tổng tiền chưa thuế"
        float tgtthue "Tổng tiền thuế GTGT"
        float tgtttbso "Tổng tiền thanh toán bằng số"
        string ttte "Mã loại tiền tệ (VND, USD)"
        int ttxly "Trạng thái xử lý TCT (1: Gốc, 3: Đã thay thế, 4: Bị điều chỉnh...)"
        string hdtgocId "ID hóa đơn gốc nếu có"
        boolean isNotForDeclaration "Cờ không đưa vào tờ khai GTGT"
        string status "VALID | CANCELLED | REPLACED"
        string relativeGroupId FK "Nhóm quan hệ"
    }

    HdHhdVu {
        string id PK
        string invoiceId FK "Khóa ngoại trỏ về Invoice"
        int stt "Số thứ tự dòng"
        string thhdvu "Tên hàng hóa, dịch vụ"
        string dvt "Đơn vị tính"
        float sluong "Số lượng"
        float dgia "Đơn giá"
        float thtien "Thành tiền chưa thuế"
        string tlchkhau "Tỷ lệ chiết khấu"
        float stckhau "Số tiền chiết khấu"
        string tsuat "Thuế suất (0%, 5%, 8%, 10%, KCT, KKKNT)"
        float tthue "Tiền thuế GTGT dòng"
    }

    RelativeInvoiceGroup {
        string id PK
        string originalInvoiceId "ID hóa đơn gốc"
        string groupType "REPLACEMENT (Thay thế) | ADJUSTMENT (Điều chỉnh)"
        datetime updatedAt
    }

    NhaCungCap {
        string id PK
        string companyId FK
        string taxCode "MST Nhà cung cấp"
        string name "Tên công ty"
        string status "ACTIVE | CLOSED | RISK_TAX"
        string riskNote "Ghi chú cảnh báo rủi ro hóa đơn"
    }

    SyncHistory {
        string id PK
        string companyId FK
        datetime syncAt "Thời điểm đồng bộ"
        string syncType "PURCHASE | SOLD | BOTH"
        datetime fromDate "Phạm vi từ ngày"
        datetime toDate "Phạm vi đến ngày"
        int totalInvoices "Số hóa đơn kéo về"
        string status "SUCCESS | FAILED"
    }
```

---

## 6. LUỒNG 5: BỘ MÁY XỬ LÝ HÓA ĐƠN ĐIỀU CHỈNH / THAY THẾ & TRA CỨU RỦI RO

Phần mềm FDI giải quyết bài toán phức tạp của hóa đơn theo Nghị định 123/2020/NĐ-CP:

```mermaid
flowchart TD
    NewInv[Hóa đơn mới kéo về từ Cổng Thuế] --> CheckTTXLY{Kiểm tra ttxly<br/>Trạng thái xử lý}

    CheckTTXLY -- ttxly = 1 --> Normal["Hóa đơn gốc hợp lệ (Active)"]
    
    CheckTTXLY -- ttxly = 2 hoặc 3 --> Replaced["Hóa đơn Bị thay thế / Bị hủy"]
    Replaced --> SetFlagOld["Đánh dấu hóa đơn cũ: isNotForDeclaration = true<br/>Gắn trạng thái: REPLACED"]
    
    CheckTTXLY -- ttxly = 4 hoặc 5 --> Adjusted["Hóa đơn Điều chỉnh (Tăng / Giảm)"]
    Adjusted --> FindRoot["Tra cứu số hóa đơn gốc qua hdtgocId hoặc /relative"]
    FindRoot --> GroupRel["Tạo bản ghi RelativeInvoiceGroup<br/>Liên kết: [HĐ Gốc] <---> [HĐ Điều chỉnh #1] <---> [HĐ Điều chỉnh #2]"]

    Normal & SetFlagOld & GroupRel --> CheckRiskSupplier["TRA CỨU RỦI RO NHÀ CUNG CẤP"]

    subgraph RISK_PIPELINE["KIỂM TRA TÌNH TRẠNG MST DOANH NGHIỆP"]
        CheckRiskSupplier --> QueryTaxStatus["Gửi MST sang API tra cứu doanh nghiệp<br/>(Tổng cục Thuế / Cổng ĐKKD)"]
        QueryTaxStatus --> TaxStatusCheck{Tình trạng MST?}
        TaxStatusCheck -- NNT đang hoạt động --> MarkNormal["Ghi nhận: Hoạt động bình thường"]
        TaxStatusCheck -- NNT ngừng hoạt động nhưng chưa đóng MST --> MarkRisk1["Cảnh báo: Tạm ngừng kinh doanh"]
        TaxStatusCheck -- NNT không hoạt động tại địa chỉ đăng ký --> MarkRisk2["Báo động đỏ: Bỏ trốn / Rủi ro cao về hóa đơn"]
    end
```

---

## 7. LUỒNG 6: XUẤT BÁO CÁO EXCEL MISA & TỜ KHAI THUẾ (EXPORT ENGINE)

Khi người dùng nhấn nút **"Xuất file excel tổng hợp và hóa đơn"**:

```mermaid
sequenceDiagram
    autonumber
    actor User as Kế toán viên
    participant UI as Màn hình Xuất Báo Cáo (Vue UI)
    participant Preload as Preload API (export-invoices)
    participant ExportService as ExportDeclarationService
    participant ExcelJS as ClosedXML / ExcelJS Engine
    participant FileSys as Ổ đĩa máy tính (File System)

    User->>UI: Chọn Kỳ kê khai (Quý 3/2026), Mẫu xuất: MISA AMIS
    UI->>Preload: window.api.invoke('export-invoices', { quarter, year, format: 'MISA_FULL' })
    Preload->>ExportService: exportMisaExcelFile(companyId, filter)
    
    ExportService->>ExportService: Truy vấn Prisma: Lấy danh sách Invoice + HdHhdVu đã lọc<br/>Loại bỏ các hóa đơn có isNotForDeclaration = true
    
    rect rgb(255, 245, 238)
    note right of ExportService: Tạo cấu trúc Workbook MISA
    ExportService->>ExcelJS: new ExcelJS.Workbook()
    ExportService->>ExcelJS: Tạo Sheet 1: "Bang_Ke_Mua_Vao"<br/>(Mẫu 01-2/GTGT: Ký hiệu, Số HĐ, Ngày lập, MST người bán, Tiền chưa thuế, Thuế suất, Tiền thuế)
    ExportService->>ExcelJS: Tạo Sheet 2: "Bang_Ke_Ban_Ra"<br/>(Mẫu 01-1/GTGT: Phân nhóm theo thuế suất 5%, 8%, 10%, KCT)
    ExportService->>ExcelJS: Tạo Sheet 3: "Chi_Tiet_Hang_Hoa_Dich_Vu"<br/>(Trích xuất từng dòng HdHhdVu với STT, Tên hàng, ĐVT, Số lượng, Đơn giá, Thành tiền)
    ExportService->>ExcelJS: Tạo Sheet 4: "Tong_Hop_Khai_Thue"<br/>(Các chỉ tiêu [21] đến [43] của Tờ khai 01/GTGT)
    end

    ExcelJS->>FileSys: Ghi tệp .xlsx vào thư mục đích (VD: D:\BaoCao_Q3_2026_MISA.xlsx)
    FileSys-->>ExportService: Lưu file hoàn tất
    ExportService-->>Preload: { success: true, filePath: "..." }
    Preload-->>UI: Hiển thị hộp thoại "Xuất file thành công! Bạn có muốn mở thư mục?"
    UI-->>User: Mở Explorer chọn file Excel vừa tạo
```

---

## 8. BẢNG TỔNG HỢP CÁC ENDPOINT VÀ THAM SỐ ĐẶC TẢ

| Nghiệp vụ | Giao thức | Endpoint / Kênh | Tham số chính | Chú thích FDI |
| :--- | :--- | :--- | :--- | :--- |
| **Lấy Captcha Thuế** | HTTPS GET | `hoadondientu.gdt.gov.vn/api/captcha` | *Không* | Trả về chuỗi SVG mã hóa và `ckey` |
| **Đăng nhập Cổng Thuế** | HTTPS POST | `.../security-taxpayer/authenticate` | `username, password, cvalue, ckey` | Nhận JWT Token thời hạn 24h |
| **Tra cứu danh sách HĐ** | HTTPS GET | `.../query/invoices/purchase` hoặc `sold` | `sort=tdlap:desc, size=50, tdlap=ge=...;tdlap=le=...` | Giới hạn ≤ 30 ngày/lát cắt |
| **Phân trang lướt tiếp** | HTTPS GET | `.../sco-query/invoices/purchase` | `state=<token>` | Lấy tiếp khi trang trước có trường `state` |
| **Lấy dòng chi tiết** | HTTPS GET | `.../invoices/detail` | `nbmst, khhdon, shdon` | Nhận mảng mặt hàng `hdhhdvu` |
| **Tải XML gốc** | HTTPS GET | `.../invoices/export-xml` | `nbmst, khhdon, shdon` | Tải file `.zip` chứa `invoice.xml` |
| **Giao tiếp Frontend - Backend** | Electron IPC | `ipcMain.handle('trpc')` | `{ path, input, type }` | Cầu nối không cần mở port ra ngoài |
| **Local Web Service** | HTTP Fastify | `http://127.0.0.1:52783/trpc` | tRPC procedures | Đóng gói microservice nội bộ |
| **Cơ sở dữ liệu nội bộ** | TCP Postgres | `localhost:54331` | User: `postgres`, Pass: `y2NrzEWOvsGnhNxa` | CSDL nhúng đi kèm bộ cài |

---
*Tài liệu được tổng hợp chính xác theo cấu trúc mã nguồn đã trích xuất từ phần mềm FDI Accounting & Tax.*
