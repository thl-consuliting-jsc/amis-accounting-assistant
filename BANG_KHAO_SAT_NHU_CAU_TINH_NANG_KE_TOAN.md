# BẢNG KHẢO SÁT NHU CẦU PHÁT TRIỂN TÍNH NĂNG
## DỰ ÁN: PHẦN MỀM TRỢ LÝ KẾ TOÁN NỘI BỘ
*(Ban hành theo tinh thần Biên bản họp định hướng ngày 24/11/2026)*

---

### MỤC ĐÍCH KHẢO SÁT
Bảng khảo sát này được thiết kế nhằm thu thập trực tiếp ý kiến, khó khăn thực tế và mong muốn của đội ngũ kế toán viên đang trực tiếp phụ trách các doanh nghiệp khách hàng. Kết quả khảo sát là căn cứ cốt lõi để Đội ngũ Kỹ thuật (anh Thuận, Hùng) xây dựng chính xác các tính năng tự động hóa, quy tắc hạch toán, kiểm soát rủi ro và các biểu mẫu báo cáo phục vụ công việc hàng ngày.

* **Đối tượng khảo sát:** Toàn bộ nhân sự kế toán phụ trách khách hàng.
* **Hình thức trả lời:** Chọn trắc nghiệm, đánh giá mức độ ưu tiên (thang điểm 1 - 5) và nêu chi tiết các trường hợp thực tế.

---

### PHẦN 1: THÔNG TIN CHUNG & HỒ SƠ DOANH NGHIỆP PHỤ TRÁCH

**1. Họ và tên nhân sự:** ............................................................................  
**2. Số lượng doanh nghiệp khách hàng bạn đang trực tiếp phụ trách:**  
- [ ] Dưới 5 công ty  
- [ ] 5 - 10 công ty  
- [ ] 10 - 20 công ty  
- [ ] Trên 20 công ty  

**3. Cơ cấu loại hình doanh nghiệp của các khách hàng bạn đang quản lý (chọn nhiều đáp án):**  
- [ ] Thương mại (Bán buôn, bán lẻ, xuất nhập khẩu) — Tỷ lệ ước tính: .....%  
- [ ] Dịch vụ (Vận tải, tư vấn, công nghệ, thiết kế, nhà hàng...) — Tỷ lệ ước tính: .....%  
- [ ] Sản xuất (Gia công, sản xuất công nghiệp, chế biến...) — Tỷ lệ ước tính: .....%  
- [ ] Xây lắp, công trình — Tỷ lệ ước tính: .....%  

**4. Chế độ kế toán các doanh nghiệp đang áp dụng:**  
- [ ] Thông tư 133/2016/TT-BTC (Doanh nghiệp vừa và nhỏ)  
- [ ] Thông tư 200/2014/TT-BTC (Doanh nghiệp thông thường)  
- [ ] Dự kiến chuyển đổi sang Thông tư mới (thay thế TT 133 / TT 99) khi có hiệu lực  

---

### PHẦN 2: DỮ LIỆU THÔ ĐẦU VÀO VÀ KHÓ KHĂN HIỆN TẠI

**5. Định kỳ hàng tháng, bạn nhận các nguồn dữ liệu thô nào từ khách hàng? (Tích chọn và ghi chú định dạng thường nhận):**  

| Loại chứng từ | Có nhận | Định dạng phổ biến (XML, PDF, Excel, Ảnh, Giấy) | Kênh nhận (Zalo, Email, Drive, App...) |
| :--- | :---: | :--- | :--- |
| **Hóa đơn mua vào** | [ ] | ................................................. | ....................................... |
| **Hóa đơn bán ra** | [ ] | ................................................. | ....................................... |
| **Sao kê ngân hàng** | [ ] | ................................................. | ....................................... |
| **Bảng lương / Chấm công** | [ ] | ................................................. | ....................................... |
| **Hợp đồng kinh tế / Đơn hàng** | [ ] | ................................................. | ....................................... |
| **Sổ thu chi nội bộ / Tiền mặt** | [ ] | ................................................. | ....................................... |
| **Tờ khai hải quan (nếu có)** | [ ] | ................................................. | ....................................... |

**6. Sao kê ngân hàng bạn thường xuyên xử lý nhất từ các ngân hàng nào?**  
*(Ví dụ: Vietcombank, Techcombank, BIDV, MBBank, ACB, VPBank...)*  
................................................................................................................................................  
Định dạng file sao kê khách gửi: [ ] File Excel xuất từ eBanking | [ ] File PDF có đóng dấu | [ ] Ảnh chụp / Bản cứng  

**7. Khâu nào trong quá trình xử lý dữ liệu thô ngốn nhiều thời gian và dễ nhầm lẫn nhất? (Đánh giá từ 1 - Rất ít tốn thời gian đến 5 - Cực kỳ tốn thời gian):**  
- Tải hóa đơn từ cổng thuế / app FDI về máy: `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]`  
- Làm sạch và gộp sao kê ngân hàng thành 1 file chuẩn: `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]`  
- Đọc nội dung diễn giải sao kê để đoán đối tác / nghiệp vụ: `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]`  
- Nhập tay từng dòng chứng từ vào MISA AMIS: `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]`  
- Kiểm tra tính hợp lệ của hóa đơn (bị hủy, sai MST, rủi ro thuế): `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]`  

---

### PHẦN 3: BỘ QUY TẮC HẠCH TOÁN TỰ ĐỘNG LÊN MISA AMIS

**8. Những nghiệp vụ nào có tính lặp đi lặp lại hàng tháng mà bạn muốn phần mềm tự động định khoản 100% để đẩy thẳng lên MISA AMIS?**  
- [ ] Phí dịch vụ ngân hàng, lãi tiền gửi ngân hàng  
- [ ] Thu tiền khách hàng qua ngân hàng (khớp đúng mã khách và số tiền)  
- [ ] Chi trả nhà cung cấp (khớp đúng mã NCC)  
- [ ] Chi phí cố định hàng tháng (Thuê nhà, internet, cước điện thoại, văn phòng phẩm)  
- [ ] Hạch toán lương, trích bảo hiểm xã hội, thuế TNCN  
- [ ] Khấu hao TSCĐ và phân bổ CCDC (242)  
- [ ] Nghiệp vụ khác (ghi rõ): ........................................................................................  

**9. Đối với các quy tắc riêng biệt theo từng khách hàng, điều gì thường làm bạn khó nhớ nhất nếu không có hệ thống lưu trữ?**  
*(Ví dụ: Khách A quy định chi nhánh 1 hạch toán vào kho 1561, khách B chi phí tiếp khách phải gắn mã dự án X...)*  
................................................................................................................................................  

**10. Khi sinh file Excel để đẩy vào MISA AMIS, bạn muốn phần mềm hỗ trợ cơ chế nào?**  
- [ ] Tự sinh file Excel theo đúng định dạng mẫu Import chuẩn của MISA AMIS (chỉ việc bấm Import trên AMIS).  
- [ ] Phần mềm hiển thị bảng xem trước (preview) trên website, kế toán duyệt/sửa rồi mới tải file Excel xuất ra.  
- [ ] Tự động đồng bộ ngầm thẳng vào MISA (khi MISA mở API kết nối).  

---

### PHẦN 4: NGHIỆP VỤ ĐỐI CHIẾU & KIỂM SOÁT ("SỐ ĐÚNG" VÀ "SỐ PHÙ HỢP")

**11. Khi chạy thử nghiệm đối chiếu tháng 10 vừa qua, bạn thấy điểm nghẽn hoặc sai lệch lớn nhất nằm ở đâu?**  
- [ ] Sai lệch số dư đầu kỳ / cuối kỳ sao kê với sổ phụ ngân hàng trên MISA  
- [ ] Khoản tiền chuyển nội bộ giữa các tài khoản ngân hàng của cùng công ty bị trùng lặp  
- [ ] Khách hàng thanh toán gộp cho nhiều hóa đơn hoặc thanh toán từng phần  
- [ ] Khác (ghi rõ chi tiết): ..............................................................................................  

**12. Kiểm soát "Số phù hợp" (Định hướng từ Ban Giám đốc): Theo bạn, hệ thống cần tự động phát hiện và cảnh báo những rủi ro nào trước khi nộp báo cáo?**  
- [ ] **Tỷ lệ giá vốn / Doanh thu** bất thường so với mức chuẩn của ngành (Thương mại: >85-90%, Sản xuất: >75%...).  
- [ ] **Tồn quỹ tiền mặt (TK 111)** quá lớn bất hợp lý (nguy cơ bị cơ quan thuế soi).  
- [ ] **Quỹ tiền mặt bị âm** tại một thời điểm trong tháng.  
- [ ] **Hóa đơn mua vào của doanh nghiệp có dấu hiệu rủi ro cao về thuế / ngừng hoạt động**.  
- [ ] **Công nợ treo quá hạn** lâu ngày (trên 6 tháng, 1 năm) không có đối chiếu.  
- [ ] **Tỷ lệ chi phí quản lý / Chi phí bán hàng** tăng đột biến so với cùng kỳ.  
- [ ] Ý kiến bổ sung của bạn: ........................................................................................  

**13. Cảnh báo thiếu chứng từ:**  
Bạn muốn hệ thống tự động quét và đưa ra bảng "Danh sách hồ sơ còn thiếu" theo tiêu chí nào?  
- [ ] Có chuyển khoản ngân hàng nhưng thiếu hóa đơn/hợp đồng chứng minh.  
- [ ] Có hóa đơn chi phí tiếp khách/đi lại nhưng thiếu bảng kê chi tiết/giấy đi đường.  
- [ ] Xuất hóa đơn bán lẻ nhưng thiếu phiếu xuất kho.  
- [ ] Hóa đơn mua vào trên 20 triệu nhưng thanh toán bằng tiền mặt.  
- [ ] Khác: ................................................................................................................  

---

### PHẦN 5: BÁO CÁO ĐẦU RA CHO SẾP VÀ KHÁCH HÀNG

**14. Khách hàng của bạn quan tâm nhất đến những chỉ số / báo cáo nào gửi định kỳ hàng tháng? (Chọn top 3):**  
- [ ] Báo cáo tóm tắt Doanh thu - Chi phí - Lợi nhuận ước tính trong tháng.  
- [ ] Báo cáo tình hình số thuế tạm tính phải nộp (VAT, TNDN, TNCN).  
- [ ] Báo cáo công nợ phải thu của từng khách hàng và tuổi nợ.  
- [ ] Báo cáo công nợ phải trả nhà cung cấp sắp đến hạn.  
- [ ] Báo cáo số dư tồn kho, cảnh báo hàng tồn đọng/hết hạn.  
- [ ] Báo cáo dòng tiền thu - chi thực tế qua tài khoản ngân hàng.  

**15. Báo cáo gửi khách hàng nên có hình thức nào thì chuyên nghiệp và tiện dụng nhất?**  
- [ ] File PDF thiết kế đẹp, trực quan, có biểu đồ và logo công ty kế toán.  
- [ ] File Excel chuẩn để khách tự lọc chi tiết khi cần.  
- [ ] Bảng Dashboard trực quan trên Website có tài khoản riêng cho khách đăng nhập xem.  
- [ ] Báo cáo tóm tắt ngắn gửi tự động qua Zalo / Email kèm file đính kèm.  

**16. Đối với Quản lý nội bộ (Anh Thuận, Chị Ly, Chị Phương), Dashboard cần cảnh báo gì về tiến độ của các bạn kế toán?**  
- [ ] Tiến độ xử lý chứng từ tháng của từng công ty (Đã nhập thô / Đã đối chiếu / Đã lên MISA / Đã ra báo cáo).  
- [ ] Cảnh báo các công ty sắp đến hạn nộp tờ khai thuế mà chưa hoàn thành sổ sách.  
- [ ] Báo cáo tổng hợp số lượng chứng từ xử lý của từng kế toán viên.  

---

### PHẦN 6: ĐÁNH GIÁ CÁC TÍNH NĂNG MỞ RỘNG (ĐỀ XUẤT TỪ BUỔI HỌP)

*Hãy cho biết mức độ hữu ích của từng tính năng mở rộng theo thang điểm từ **1 (Không cần thiết)** đến **5 (Rất cần thiết - nên làm sớm)**:*

| STT | Tính năng mở rộng đề xuất | Mức độ cần thiết (1 - 5) | Góp ý thực tế |
| :---: | :--- | :---: | :--- |
| **1** | **Tự sinh hợp đồng kinh tế theo mẫu:**<br>*(Tự điền thông tin đối tác, danh mục hàng hóa, đơn giá từ hóa đơn/báo giá sang mẫu Word/PDF)* | `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]` | ......................................... |
| **2** | **Chatbot AI tra cứu công nợ & tồn kho cho khách hàng:**<br>*(Khách hỏi: "Công ty X còn nợ bao nhiêu?", bot tự tra cứu dữ liệu MISA trả lời)* | `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]` | ......................................... |
| **3** | **Cổng trao đổi dữ liệu tập trung với khách hàng trên website:**<br>*(Khách tải hóa đơn, sao kê lên web thay vì gửi lộn xộn qua Zalo/Email)* | `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]` | ......................................... |
| **4** | **Tính năng tự động gửi thông báo thu chi và hợp đồng qua Email:**<br>*(Gửi báo cáo, phiếu thu/chi định kỳ tự động tới sếp của doanh nghiệp khách hàng)* | `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]` | ......................................... |
| **5** | **Kiểm tra tự động tình trạng hoạt động của Nhà cung cấp:**<br>*(Tự check MST trên cổng Thuế xem có ngừng kinh doanh, bỏ trốn không)* | `[ 1 ] [ 2 ] [ 3 ] [ 4 ] [ 5 ]` | ......................................... |

---

### PHẦN 7: MA TRẬN ƯU TIÊN PHÁT TRIỂN (DÀNH CHO ĐỘI NGŨ KỸ THUẬT)

*Nếu chỉ được chọn **3 tính năng làm ngay trong tháng 12/2026** để giúp bạn tiết kiệm thời gian nhất, bạn sẽ chọn:*  
1. Ưu tiên 1: ..........................................................................................................................  
2. Ưu tiên 2: ..........................................................................................................................  
3. Ưu tiên 3: ..........................................................................................................................  

**Ý kiến đóng góp khác hoặc mong muốn riêng của bạn đối với phần mềm Trợ lý Kế toán:**  
................................................................................................................................................  
................................................................................................................................................  

---
*Cảm ơn anh/chị đã hoàn thành bảng khảo sát! Dữ liệu đóng góp của anh/chị sẽ giúp phần mềm trở thành công cụ đắc lực nhất cho công việc kế toán hàng ngày.*
