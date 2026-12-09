# Blueprint kiến trúc website kế toán đa phân hệ — bắt đầu từ FDI

**Trạng thái:** thiết kế để duyệt, ngày 09/12/2026. Tài liệu này chỉ chốt kiến trúc và tiêu chí triển khai; không tuyên bố các luồng bên dưới đã hoạt động. Bản nháp `KIEN_TRUC_WEBSITE_DA_PHAN_HE.md` có một số cam kết về tốc độ, hỗ trợ trình duyệt và lưu trữ chưa được kiểm chứng; dùng blueprint này làm căn cứ khi triển khai.

## 1. Quyết định kiến trúc

Chọn **ASP.NET Core modular monolith**, ranh giới nghiệp vụ rõ, clean architecture ở nơi quy tắc kế toán phức tạp. Angular là website chính; Tauri là vỏ desktop dùng lại frontend và API. Mỗi phân hệ có domain, use case, hợp đồng API, dữ liệu, migration, quyền và kiểm thử riêng. Chỉ tách worker hoặc microservice khi có nhu cầu scale/deploy độc lập đã đo được. [Microsoft khuyến nghị chọn ranh giới theo nghiệp vụ và độ kết dính, tránh giao tiếp quá nhiều giữa các dịch vụ](https://learn.microsoft.com/en-us/dotnet/standard/microservices-architecture/microservice-ddd-cqrs-patterns/ddd-oriented-microservice).

```mermaid
flowchart LR
  Web[Angular Web] --> Edge[HTTPS + load balancer]
  Desktop[Tauri] --> Edge
  Edge --> API[.NET API: Identity + Tenant + Modules]
  API --> Tx[(DB giao dịch theo TenantId)]
  API --> Files[(Kho tệp đối tượng)]
  API --> Outbox[(Outbox / queue)]
  Outbox --> Worker[Worker FDI / các worker khác]
  Worker --> Tx
  Worker --> Files
  Worker -. Bản sao tùy chọn .-> Drive[Drive doanh nghiệp]
  Web -. Cache có thể tạo lại .-> Browser[(IndexedDB hoặc PGlite/OPFS)]
```

**Nguồn dữ liệu chuẩn:** DB server cho giao dịch, trạng thái hóa đơn, quyền và lịch sử; kho tệp đối tượng cho XML/PDF/ZIP. Cache trình duyệt và Google Drive không được là bản duy nhất của dữ liệu kế toán đang hoạt động. Cần sao lưu DB và kho tệp, kiểm thử khôi phục, có RPO/RTO được thỏa thuận với khách hàng. Không thể bảo đảm "server không phình" nếu server vẫn giữ dữ liệu chuẩn; dung lượng phải được dự báo theo số tenant, số hóa đơn và thời gian lưu giữ.

## 2. Những gì source hiện có

| Thành phần | Đã thấy trong repository | Kết luận |
|---|---|---|
| Backend | `Server/Program.cs`, `AddAccountingModule`, `AddFdiEInvoiceModule`; FDI có JSON local hoặc PostgreSQL | Có điểm đăng ký module; domain/repository/controller vẫn chưa tách trọn theo lớp và tenant |
| Frontend | Angular 20; `app.routes.ts` trỏ cả `/` và `/fdi-einvoice` vào `AccountingDashboardComponent` | FDI chưa lazy load độc lập; dashboard vẫn import nhiều tab |
| Web update | `UpdateService` kiểm tra phiên bản khi banner khởi tạo và yêu cầu người dùng reload | Chưa có cơ chế tab mở nhiều ngày tự quan sát, chưa lưu/khôi phục đầy đủ bản nháp chứng từ |
| Desktop update | Tauri updater có cấu hình, nhưng `createUpdaterArtifacts: false` và endpoint HTTP | Chưa thể coi cập nhật desktop tự động là đã phát hành an toàn |
| FDI sync mới trong working tree | `SystemArchitectureRegistry`, SignalR hub, FDI manifest và relay chưa commit | Đây là mã đang thử nghiệm. Relay dùng dictionary trong RAM, chưa lưu bền; endpoint và hub chưa có quyền tenant |
| Trình duyệt lưu dữ liệu | `Client/package.json` chưa có PGlite; chưa thấy OPFS worker hay service worker Angular | PGlite/OPFS là phương án cần thử nghiệm, chưa phải năng lực hiện tại |

Những thay đổi chưa commit trong working tree thuộc công việc khác; blueprint này không sửa hoặc xác nhận chúng đã chạy đúng.

## 3. Hợp đồng phiên bản giữa server và máy khách

Không dùng một số `dbSchemaVersion` cho cả DB server và cache trình duyệt. Mỗi loại có vòng đời riêng:

| Trường | Chủ sở hữu | Mục đích |
|---|---|---|
| `frontendBuild` | Pipeline Angular | Nhận biết bundle JS/CSS mới |
| `apiContractVersion` + `minSupportedClientBuild` | API gateway/module | Cho biết client cũ còn gọi API an toàn không |
| `serverSchemaVersion` | Migration DB server | Chỉ CI/CD và server dùng; không gửi SQL server DB cho browser chạy |
| `clientCacheSchemaVersion` theo module | Web build | Nâng cache có thể tạo lại trong IndexedDB/OPFS |
| `ruleVersion` theo tenant, công ty, module | Rule service | Tải lại quy tắc đã duyệt, có ngày hiệu lực và audit |
| `moduleVersion` + entitlement | Module catalog | Hiện menu/chức năng đã cấp quyền, không dùng menu làm kiểm soát truy cập |

API manifest chỉ trả phiên bản và trạng thái **áp dụng cho người đăng nhập**. Tối thiểu: `releaseId`, `frontendBuild`, `apiContractVersion`, `minSupportedClientBuild`, `modules[{id, version, clientCacheSchemaVersion, ruleVersion, enabled}]`, `generatedAtUtc`. Không đưa migration SQL, token, danh sách công ty khác hoặc secret vào manifest. `ETag`/`Cache-Control: no-store` cho manifest. Response API có thể mang `X-Release-Id` và `X-Min-Client-Build`; nếu CORS khác origin phải expose header cụ thể.

### Máy khách đang mở nhận thay đổi thế nào

1. **SignalR chỉ là tín hiệu:** server phát `releaseChanged(releaseId)` hoặc `rulesChanged(moduleId, ruleVersion)` tới tenant được phép. Client nhận tín hiệu rồi gọi lại manifest qua HTTPS để xác thực trạng thái. Không chạy SQL/hành động đặc quyền từ payload SignalR.
2. **Lối dự phòng:** tải manifest khi mở app, khi SignalR kết nối lại, khi tab trở lại foreground, sau một API báo phiên bản không tương thích và định kỳ có jitter. Tab ngủ có thể không nhận tín hiệu ngay; lần dùng tiếp theo phải kiểm tra được. Nhiều API instance cần backplane hoặc dịch vụ SignalR tập trung và cấu hình session phù hợp. [Microsoft: SignalR scaling](https://learn.microsoft.com/en-us/aspnet/core/signalr/scale).
3. **Quyết định theo loại thay đổi:** quy tắc/menu có thể nạp lại nếu hợp đồng tương thích; frontend build mới cần tải bundle mới và reload khi an toàn; cache schema mới chỉ nâng sau khi đã tải code tương ứng. Server DB migration tuyệt đối không chạy trên browser.
4. **Giữ dữ liệu người dùng:** khi form chưa lưu, trước hết ghi nháp bền vào server bằng API idempotent và xác nhận đã lưu. Bản nháp local có thể hỗ trợ offline, nhưng phải xử lý quota và mã hóa phù hợp. Nếu chưa lưu được, chặn tự reload và cho người dùng chọn lưu/xuất bản nháp. Khi app mới mở, xác minh tenant, form version và khôi phục nháp; không khẳng định một lần reload 0,5 giây sẽ giữ nguyên mọi form.
5. **Không tương thích:** nếu client thấp hơn `minSupportedClientBuild`, dừng thao tác ghi, hiển thị trạng thái cần cập nhật, vẫn cho phép lưu/xuất nháp. API trả lỗi có mã ổn định như `CLIENT_UPGRADE_REQUIRED`; các thao tác ghi phải idempotent để retry sau reload không tạo bút toán/hóa đơn kép.

Angular khuyến cáo reload khi phiên bản mới đã sẵn sàng; kích hoạt bundle mới trong tab đang chạy có thể làm lệch lazy chunk. Có thể dùng `SwUpdate` **sau khi** thêm và cấu hình service worker, nhưng SignalR/manifest vẫn cần cho API/rule. [Angular: cập nhật ứng dụng](https://angular.dev/ecosystem/service-workers/communications).

### Trình tự phát hành không làm gãy client cũ

1. **Expand:** migration DB server thêm cột/bảng mới tương thích ngược; API mới chấp nhận cả payload cũ và mới; phát hành server trước.
2. Phát hành Angular build mới với hash asset, giữ asset build cũ trong thời gian hỗ trợ; manifest thông báo build mới. Client lưu nháp rồi reload ở điểm an toàn.
3. Chạy backfill và đối chiếu dữ liệu. Theo dõi tỷ lệ client cũ, lỗi 4xx/5xx và job FDI.
4. **Contract:** chỉ xóa cột/API cũ sau khi hết cửa sổ hỗ trợ, client cũ đã nâng cấp và có đường rollback được thử nghiệm. Đổi lớn dùng route API version mới.

Rollback code không có nghĩa rollback được dữ liệu đã ghi theo schema mới. Migration phải có chiến lược forward fix, backup trước phát hành và thử khôi phục. `ruleVersion` phải bền trong DB, không chỉ là bộ đếm RAM của một instance.

## 4. Logic lưu file khi dùng website

| Dữ liệu | Nơi lưu chuẩn | Trình duyệt | Google Drive |
|---|---|---|---|
| Hóa đơn XML/PDF, tờ khai, ZIP chứng từ | Kho tệp đối tượng theo tenant, metadata/checksum trong DB | Tải về khi xem hoặc cache có giới hạn | Bản sao/xuất theo cấu hình khách hàng |
| Cờ kê khai, ghi chú, trạng thái đối soát, quy tắc | DB giao dịch server | Cache đọc, nháp offline có điều kiện | Không làm kho giao dịch chính |
| File Excel xuất | Tạo theo job; lưu tạm có hạn và link tải có quyền | Người dùng chọn tải xuống hoặc thư mục được cấp quyền | Có thể lưu bản sao sau khi job thành công |
| Cache tìm kiếm/báo cáo | Read model server | IndexedDB trước; thử PGlite/OPFS nếu dữ liệu và truy vấn đòi hỏi | Không cần |

Website thông thường chỉ có thể tải file qua cơ chế tải xuống của trình duyệt. Ghi thẳng vào `C:\Users\...\Documents` cần người dùng chọn/cấp quyền bằng File System Access API, chỉ hỗ trợ ở một số trình duyệt và yêu cầu HTTPS + thao tác người dùng; phải có đường tải xuống chuẩn khi không hỗ trợ. [MDN: chọn thư mục](https://developer.mozilla.org/en-US/docs/Web/API/Window/showDirectoryPicker). OPFS là vùng riêng của website, **không phải thư mục Documents**, có quota và có thể bị xóa khi xóa dữ liệu website. [MDN: OPFS](https://developer.mozilla.org/en-US/docs/Web/API/File_System_API/Origin_private_file_system), [MDN: quota và eviction](https://developer.mozilla.org/en-US/docs/Web/API/Storage_API/Storage_quotas_and_eviction_criteria).

PGlite là **cache tùy chọn**, phải chạy trong worker và thử trên bộ trình duyệt được hỗ trợ. Cần đo dung lượng, thời gian mở, tốc độ đồng bộ, nhiều tab, khôi phục cache và Safari; loại OPFS AHP của PGlite hiện có hạn chế trên Safari. Không lấy số đo "0 ms" hoặc "1 giây" làm cam kết khi chưa benchmark. [PGlite: filesystem và multi-tab](https://pglite.dev/docs/filesystems).

Drive của cá nhân không là nơi ghi chung cho nhiều kế toán. Nếu khách chọn Drive doanh nghiệp, cần chủ sở hữu tài khoản/Shared Drive rõ ràng, OAuth scope hẹp như `drive.file`, vòng đời token, quota, chính sách khi đầy/thu hồi quyền, mã hóa và thử khôi phục. `appDataFolder` là vùng theo từng tài khoản, không chia sẻ được và có thể bị xóa khi gỡ app. [Google: scopes](https://developers.google.com/workspace/drive/api/guides/api-specific-auth), [Google: appDataFolder](https://developers.google.com/workspace/drive/api/guides/appdata). Drive lỗi không được làm mất kết quả đồng bộ thuế; worker cần hàng đợi bền, retry và kho chuẩn giữ được gói đến khi giao thành công.

## 5. FDI là phân hệ mẫu đầu tiên

### Ranh giới nghiệp vụ

FDI sở hữu công ty FDI được cấp quyền, hóa đơn mua/bán, chi tiết dòng, trạng thái kê khai, lịch sử đồng bộ cổng thuế, trạng thái job, file XML/PDF, quy tắc kiểm tra rủi ro và export. Identity sở hữu tenant/người dùng/quyền. FDI không đọc trực tiếp bảng riêng của phân hệ ngân hàng hoặc kho; tích hợp qua contract/use case hoặc sự kiện có version.

**Luồng đồng bộ:** scheduler nhận tenant + company đã kiểm quyền → lấy dữ liệu cổng thuế → chuẩn hóa và chống trùng bằng khóa nghiệp vụ/idempotency key → ghi metadata/trạng thái trong transaction DB → outbox phát job lưu file → upload kho tệp chuẩn và ghi checksum → tạo `SyncManifest` bền theo tenant/company/stream/sequence → client kéo delta, kiểm SHA-256, áp dụng theo thứ tự, ACK sau khi cache/hiển thị đã commit. Client khác có thể đồng bộ cùng dữ liệu từ server; ACK của một máy không được xóa bản duy nhất mà máy khác cần. Job lỗi phải có trạng thái/retry/cảnh báo, không chỉ nằm trong RAM.

**Ví dụ gói delta:** `envelopeVersion`, `tenantId` (server tự xác thực, không tin giá trị từ client), `companyId`, `moduleId=fdi-einvoice`, `streamKey`, `sequence`, `createdAtUtc`, `minClientCacheSchemaVersion`, `payloadSha256`, `items[]`. API quyền theo tenant/company trước khi trả manifest hay file. Không nhúng dữ liệu hóa đơn vào sự kiện SignalR. Nếu browser cache lỗi hoặc thiếu sequence, xóa/tạo lại cache từ snapshot server rồi kéo delta; không sửa dữ liệu chuẩn bằng cache.

### Cấu trúc đích và việc cần làm

```text
Server/Modules/FdiEInvoice/
  Domain/             # quy tắc thuần, entity, bất biến nghiệp vụ
  Application/        # use case, port repository, DTO, contract sự kiện
  Infrastructure/     # DB, cổng thuế, object storage, Drive adapter
  Api/                # endpoint, auth và kiểm quyền công ty
  FdiEInvoiceModule.cs
Client/src/app/features/fdi-einvoice/
  fdi.routes.ts       # lazy route
  pages/ components/ services/ models/
```

1. **Gate 0 — an toàn dữ liệu:** triển khai đăng nhập, tenant context từ danh tính, quyền theo company; bỏ đường mặc định `TenantId=1`, kiểm thử chéo tenant; chuyển bí mật DB/OAuth khỏi source và đổi các thông tin đã lộ. Chưa có gate này thì chưa mở endpoint FDI công khai.
2. **Gate 1 — tách FDI:** chuyển controller/service/repository vào ranh giới module; chuyển dashboard FDI sang lazy route; giữ API cũ tương thích trong giai đoạn chuyển tiếp.
3. **Gate 2 — dữ liệu bền:** migration DB server; object storage cho XML/PDF; manifest, outbox và job store bền; thử mất điện/restart khi đang đồng bộ. Relay RAM trong working tree chỉ dùng để thử nghiệm.
4. **Gate 3 — cập nhật web:** manifest có quyền, SignalR hint + polling dự phòng, frontend build hash, lưu/khôi phục nháp, kiểm tra compatibility và release expand/contract.
5. **Gate 4 — cache/offline tùy nhu cầu:** đo trên dữ liệu FDI thật đã ẩn thông tin; chọn IndexedDB hoặc PGlite/OPFS; migration cache, cơ chế rebuild và kiểm thử nhiều tab/trình duyệt.
6. **Gate 5 — Drive và desktop:** chỉ sau khi backup/restore server đã ổn; Drive là adapter tùy chọn. Tauri updater cần HTTPS, chữ ký và artifact phát hành; web update và desktop binary update là hai luồng khác nhau. [Tauri: updater](https://v2.tauri.app/plugin/updater/).

## 6. Tiêu chí chấp nhận cho lần triển khai đầu

- Hai tenant có cùng mã bản ghi giả lập vẫn không đọc/sửa/xóa dữ liệu của nhau; mọi API FDI có kiểm quyền.
- Tab mở qua một lần deploy vẫn xem/ghi được trong cửa sổ tương thích; khi hết tương thích, app lưu được bản nháp và thông báo nâng cấp rõ ràng.
- Mất kết nối SignalR, sleep/resume hoặc bỏ lỡ sự kiện vẫn phát hiện phiên bản mới qua manifest/API; không lặp ghi dữ liệu khi retry.
- Đang gõ form mà có bản mới thì không tự reload trước khi lưu nháp bền; sau reload khôi phục đúng công ty và phiên bản form.
- Worker/server restart giữa upload, Drive đầy hoặc bị thu hồi quyền không làm mất hóa đơn; có retry, cảnh báo và khôi phục từ nguồn chuẩn.
- Xóa cache trình duyệt hoặc đổi máy vẫn dựng lại danh sách FDI từ server; file tải xuống kiểm checksum.
- CI chạy test domain/contract/tenant isolation, build Angular, migration DB trên bản sao, thử rollback ứng dụng và smoke test FDI trước production.

**Phạm vi của tài liệu:** đây là blueprint, không phải xác nhận đã hoàn thành các gate hoặc đạt năng lực hàng triệu người dùng. Số instance, DB partition và hạ tầng SignalR được quyết định sau khi đo tải đồng thời, giao dịch/giây, kích thước file, thời gian báo cáo và mục tiêu khôi phục.
