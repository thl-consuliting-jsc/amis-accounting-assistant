# Kiến trúc sản phẩm kế toán đa công ty

## Quyết định cho mã nguồn hiện tại

Phát triển **modular monolith** trên ASP.NET Core, với ranh giới nghiệp vụ và nguyên tắc clean architecture bên trong từng phân hệ. Giữ Angular làm web client; desktop dùng lại giao diện và API qua Tauri hiện có. Không tách microservice chỉ vì thêm tính năng. Chỉ tách một phân hệ khi nó có nhu cầu triển khai, tải, quyền sở hữu dữ liệu và đội vận hành độc lập. Mỗi phân hệ phải chạy được và kiểm thử được khi phân hệ khác chưa hoàn tất.

Trong mã hiện tại, `Server/Program.cs` đã gọi `AddFdiEInvoiceModule`; thay đổi đầu tiên đưa đăng ký kế toán vào `AddAccountingModule`. Đây mới là **ranh giới composition**, chưa phải clean architecture đầy đủ hay SaaS sẵn sàng bán. Angular hiện vẫn gộp dashboard và FDI vào một component lớn; nhiều controller, repository và bảng còn dùng chung.

```mermaid
flowchart LR
  Web[Angular Web] --> Gateway[HTTPS / API gateway]
  Desktop[Tauri + Angular] --> Gateway
  Gateway --> Identity[Đăng nhập + tenant + quyền]
  Gateway --> API[ASP.NET Core modular monolith]
  API --> Accounting[Kế toán]
  API --> FDI[Hóa đơn FDI]
  API --> Other[Phân hệ mới]
  Accounting --> DB[(DB giao dịch theo tenant)]
  FDI --> DB
  Other --> DB
  API --> Queue[(Hàng đợi / outbox)]
  Queue --> Worker[Đồng bộ và tác vụ dài]
  Worker --> Blob[(Kho tệp đối tượng)]
  Desktop --> Local[(SQLite cục bộ mã hóa)]
  Worker -. Sao lưu tùy chọn .-> Drive[Google Drive của khách hàng]
```

## Ranh giới dữ liệu và truy cập

1. **Tenant** là tổ chức mua phần mềm; một tenant có thể có nhiều công ty và nhiều người dùng. `TenantId` khác `CompanyId`. Đăng nhập xác định danh sách tenant và quyền theo công ty. API lấy tenant từ danh tính đã xác thực, kiểm tra quyền với công ty được yêu cầu rồi mới gọi use case. Không tin `TenantId` từ body, query hoặc header do client tự gửi.
2. Mọi bảng giao dịch có `TenantId` và `CompanyId` khi phù hợp. Khóa duy nhất, index, truy vấn đọc, ghi, xóa đều bao gồm tenant. Những thao tác chỉ có ID bản ghi cũng phải lọc theo tenant; kiểm thử chéo hai tenant là gate bắt buộc. Không dùng `TenantId = 1` mặc định trong môi trường SaaS.
3. Bắt đầu bằng DB dùng chung có ràng buộc tenant; thiết kế cổng truy cập để chuyển tenant lớn sang database riêng khi cần. Mỗi phân hệ sở hữu schema/bảng và migration; không truy cập trực tiếp bảng riêng của phân hệ khác. Giao tiếp qua interface/use case hoặc sự kiện có phiên bản.
4. Tách quyền `owner`, `admin`, `chief-accountant`, `accountant`, `viewer`; kiểm tra quyền xuất, sửa quy tắc, đồng bộ cổng thuế và xem dữ liệu nhạy cảm. Lưu audit log bất biến về người, tenant, công ty, hành động, thời điểm và kết quả. Mã hóa dữ liệu khi truyền và lưu; bí mật, token OAuth, mật khẩu cổng thuế đặt trong secret store, không nằm trong Git.

## Lưu trữ: server, local và Google Drive

| Loại dữ liệu | Nguồn chuẩn | Bản cục bộ / Drive |
|---|---|---|
| Bút toán, đối soát, quy tắc, quyền, trạng thái công việc | DB server có giao dịch ACID | SQLite cục bộ chỉ cho offline có kiểm soát; không lấy Drive làm DB |
| Hóa đơn XML/PDF, file nhập/xuất | Kho tệp đối tượng theo tenant; DB lưu metadata, checksum, phiên bản | Cache local có hạn; bản sao Drive tùy chọn |
| Danh mục và báo cáo đọc nhiều | DB server, cache/read model có hạn sử dụng và khóa theo tenant | Cache cục bộ đồng bộ theo phiên bản |
| Cấu hình cá nhân | DB server hoặc local tùy thiết bị | Có thể sao lưu vào `appDataFolder` |

Google Drive phù hợp **sao lưu/xuất dữ liệu theo lựa chọn của khách hàng**, không làm nguồn dữ liệu giao dịch chính. `appDataFolder` thuộc từng tài khoản Google, không chia sẻ được cho nhóm kế toán và có thể bị xóa khi gỡ ứng dụng; một công ty nhiều người không thể lấy Drive cá nhân làm nơi ghi chung. Đăng nhập ứng dụng phải đọc DB server; khôi phục từ Drive là luồng riêng có xác nhận phiên bản, checksum và kiểm toán. Đồng bộ bất đồng bộ qua outbox/worker, idempotency key, retry có backoff và dead-letter; không chặn thao tác kế toán vì Drive chậm hoặc hết quota. Mã hóa bản sao trước khi tải lên, quản lý khóa và thử khôi phục định kỳ.

Nếu cần desktop offline: SQLite là bản sao của các tập dữ liệu được phép, có nhật ký thay đổi và phiên bản. Khi kết nối lại, gửi thay đổi kèm idempotency key; server kiểm tra quyền, phiên bản và giải quyết xung đột. Với bút toán đã chốt kỳ, không tự động ghi đè: tạo yêu cầu xử lý xung đột cho kế toán trưởng.

## Cấu trúc mã đích cho mỗi phân hệ

```text
Server/Modules/<TenPhanHe>/
  Domain/          # entity, quy tắc thuần, sự kiện nghiệp vụ
  Application/     # use case, DTO, interface kho dữ liệu
  Infrastructure/  # SQL, tệp, Drive, message bus, migration
  Api/             # endpoint, xác thực và kiểm quyền
  <TenPhanHe>Module.cs
Client/src/app/features/<ten-phan-he>/
  pages/           # route lazy load
  components/
  services/        # gọi API và state của phân hệ
  models/
```

Luật phụ thuộc: Domain không phụ thuộc ASP.NET, SQL, Google hay UI; Application chỉ phụ thuộc Domain; Infrastructure triển khai interface của Application; Api gọi use case. `Program.cs` chỉ đăng ký các module. Dùng contract test cho API/sự kiện và test nghiệp vụ với dữ liệu từ kế toán. Không tạo bảng dùng chung cho mọi phân hệ; những dữ liệu chung như tổ chức, người dùng, quyền có phân hệ sở hữu riêng.

## Từ quy trình kế toán thành tính năng

Mỗi yêu cầu cần có: mô tả đầu vào, bước xử lý, ngoại lệ, kết quả, trách nhiệm phê duyệt, mẫu file thực tế đã ẩn thông tin nhạy cảm, ví dụ đúng/sai, quy tắc định khoản có phiên bản và ngày hiệu lực. Kế toán trưởng duyệt quy tắc và bộ ví dụ; lập trình viên chuyển thành use case và test; chạy đối chiếu trên dữ liệu mẫu; phát hành theo feature flag cho một tenant trước; theo dõi lỗi, sai lệch và khả năng rollback. Quy tắc hạch toán quan trọng không được tự thay đổi hàng loạt khi đang có kỳ khóa sổ.

## Đường tăng trưởng

| Giai đoạn | Việc cần hoàn thành | Điều kiện chuyển giai đoạn |
|---|---|---|
| 1. Nền tảng | Identity, tenant và quyền, migration dữ liệu hiện tại, tách module, CI/test, backup/restore | Không truy cập chéo tenant; có thể khôi phục dữ liệu |
| 2. Sản phẩm nhiều khách hàng | Đăng ký/thuê bao, cấp quyền phân hệ, audit, quota, worker riêng, kho tệp, quan sát và cảnh báo | Có số đo tải và chi phí trên mỗi tenant |
| 3. Tải lớn | Scale API stateless, cache theo tenant, queue, partition/read replica, database riêng cho tenant lớn | SLO thực tế cho thấy nút thắt |
| 4. Microservice chọn lọc | Tách phân hệ có schema, contract, migration và đội vận hành độc lập | Có nhu cầu deploy/scale riêng lớn hơn chi phí vận hành phân tán |

"Hàng triệu người dùng" là mục tiêu năng lực, không phải cấu hình có thể bảo đảm từ sơ đồ. Cần đo người dùng đồng thời, giao dịch/giây, kích thước hóa đơn, thời gian báo cáo, RPO/RTO; thử tải theo các mức này rồi mới chọn số instance, partition và ngân sách. API phải stateless; job dài chạy worker, không giữ trạng thái trong memory của một instance; dùng observability theo tenant nhưng không ghi dữ liệu kế toán nhạy cảm vào log.

## Những chặn triển khai SaaS thấy trong source hiện tại

- Server hiện chưa có xác thực thực sự trước các controller; CORS mở toàn bộ origin. `UseAuthorization()` một mình không bảo vệ API.
- `CompanyId` nhận từ client; `MasterDataService` còn mặc định `TenantId = 1` và trả dữ liệu công ty mẫu khi DB lỗi. Các đường này phải được thay trước khi bán đa công ty.
- Kết nối DB có thông tin đăng nhập trong cấu hình/source. Cần chuyển sang secret store và **đổi thông tin đăng nhập đã lộ**, đồng thời kiểm tra lịch sử Git.
- FDI mặc định lưu JSON trên máy chủ, có thể giữ token/cấu hình trong tệp. Không dùng một tệp JSON chung cho nhiều tenant hoặc nhiều instance.
- API thao tác thư mục/mở đường dẫn trên máy chủ chỉ thích hợp cho môi trường desktop/local, phải tách khỏi API public.
- Desktop trong repo là Tauri; tài liệu cũ ghi Electron/.NET 8 không khớp với package hiện tại (Angular 20, .NET 10). Chốt một runtime desktop trước khi đóng gói thương mại.

Không bật môi trường public đa khách hàng trước khi hoàn tất các chặn trên và kiểm thử xâm nhập, khôi phục dữ liệu, phân quyền.

## Nguồn tham khảo

- [Microsoft: ranh giới nghiệp vụ trong microservice](https://learn.microsoft.com/en-us/dotnet/standard/microservices-architecture/microservice-ddd-cqrs-patterns/ddd-oriented-microservice)
- [Microsoft: xác thực đa tenant trong ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/authentication)
- [Google: appDataFolder của Drive](https://developers.google.com/workspace/drive/api/guides/appdata)
- [Google: quota Drive API và backoff](https://developers.google.com/workspace/drive/api/guides/quotas)
