# HƯỚNG DẪN KẾT NỐI VÀ TRÍCH XUẤT CSDL POSTGRESQL TẠI MÁY A

Tài liệu này hướng dẫn cách sử dụng công cụ **FDI Postgres Connector** để kết nối từ xa hoặc cục bộ tới CSDL PostgreSQL của ứng dụng kế toán **FDI (ADI)** đang chạy tại Máy A.

---

## 1. Khởi động phần mềm

Anh chỉ cần nhấp đúp (Double-Click) vào 1 trong 2 file:
* **Tại thư mục gốc dự án:** [`KET_NOI_POSTGRES_MAY_A.bat`](file:///D:/2026/1.Work/9.PHUONG/KET_NOI_POSTGRES_MAY_A.bat)
* **Hoặc trong thư mục:** [`FdiPostgresConnector/CHAY_PHAN_MEM_KET_NOI.bat`](file:///D:/2026/1.Work/9.PHUONG/FdiPostgresConnector/CHAY_PHAN_MEM_KET_NOI.bat)

Phần mềm sẽ tự động mở giao diện Web Dashboard trên trình duyệt tại: **`http://localhost:5050`**.

---

## 2. Các thông số cấu hình mặc định (Tab "Cấu hình kết nối Máy A")

| Thông số | Giá trị mặc định | Giải thích |
| :--- | :--- | :--- |
| **Host / IP Máy A** | `127.0.0.1` hoặc `<IP_LAN_MAY_A>` | Nhập IP mạng LAN của Máy A (ví dụ: `192.168.1.15`) hoặc IP Public |
| **Port (Cổng kết nối)** | `54331` | Cổng cố định của PostgreSQL nội bộ app FDI |
| **Database** | `postgres` | Tên cơ sở dữ liệu |
| **Username** | `postgres` | Tài khoản mặc định |
| **Password** | `y2NrzEWOvsGnhNxa` | Mật khẩu cố định trong mã nguồn core của FDI app |
| **VPS Trợ lý kế toán** | `http://103.107.183.86:9093` | Địa chỉ máy chủ VPS AmisAssistant để đồng bộ |

---

## 3. Cấu hình mở kết nối trên Máy A (Nếu kết nối qua mạng LAN / VPN)

Mặc định, ứng dụng FDI trên Máy A đã được cấu hình chấp nhận kết nối từ mọi IP (`pg_hba.conf` có dòng `host all all 0.0.0.0/0 trust`).

Nếu máy tính cá nhân không kết nối được tới Máy A, anh chỉ cần **mở Port 54331 trên Windows Firewall của Máy A** bằng cách mở PowerShell (Run as Administrator) trên Máy A và dán lệnh sau:

```powershell
New-NetFirewallRule -DisplayName "Cho phep ket noi FDI Postgres Port 54331" -Direction Inbound -LocalPort 54331 -Protocol TCP -Action Allow
```

---

## 4. Các tính năng chính của phần mềm

1. **Dashboard Tổng quan:** Xem tức thì tổng số hóa đơn, số tờ khai thuế đã nộp, đối tác, sản phẩm trong kho và 5 hóa đơn mới nhất.
2. **Khai thác Hóa đơn điện tử:**
   * Lọc theo hóa đơn Mua vào / Bán ra, khoảng thời gian (Từ ngày - Đến ngày), MST hoặc tên khách hàng/NCC.
   * Xem chi tiết từng dòng hàng hóa (`HdHhdVu`): số lượng, đơn giá, thuế suất, thành tiền.
   * **Nút "Xuất Excel":** Tạo bảng kê hóa đơn file `.xlsx` định dạng kế toán chuẩn chỉ với 1 click.
   * **Nút "Đẩy sang AmisAssistant VPS":** Tự động đồng bộ hóa đơn sang hệ thống Trợ lý Kế toán để tự hạch toán vào MISA AMIS.
3. **Khai thác Tờ khai thuế:** Xem danh sách tờ khai mẫu 01/CNKD, TT40, TT80, TNCN và mã giao dịch tiếp nhận của Tổng cục Thuế.
4. **Sổ quỹ tiền mặt & Ngân hàng:** Tra cứu thu chi tiền mặt, sao kê lịch sử giao dịch ngân hàng theo từng ngày.
5. **Đối tác & Kho hàng:** Tra cứu danh bạ khách hàng, nhà cung cấp và danh mục hàng hóa, đơn giá vốn/bán.
