# CinemaHub

[![CI/CD](https://github.com/ducmanh103/Cinema_Management/actions/workflows/ci-cd.yml/badge.svg?branch=main)](https://github.com/ducmanh103/Cinema_Management/actions/workflows/ci-cd.yml)

**CinemaHub** là ứng dụng đặt vé và quản lý rạp chiếu phim. Khách có thể chọn ghế, mua combo, thanh toán qua VNPay và nhận vé QR. Nhân viên dùng cùng hệ thống để bán vé tại quầy, kiểm tra vé vào rạp và đối soát doanh thu.

[Website](https://cinemahubvn.io.vn) · [Chạy cục bộ](#chạy-cục-bộ) · [Kiểm thử](#kiểm-thử) · [Vận hành](#vận-hành) · [Mã nguồn](#mã-nguồn)

## Từ chọn ghế đến soát vé

| Bước | Hệ thống xử lý thế nào? |
| --- | --- |
| Chọn suất chiếu | Tính giá theo cụm rạp, định dạng phòng, khung giờ và loại ghế. Sơ đồ ghế cập nhật qua SignalR tại `/hubs/seats`. |
| Chọn ghế | Nhập số người lớn và thành viên U22, sau đó chọn nhóm 1–4 ghế liền nhau hoặc chọn từng ghế. Với 5 người, có thể chọn 2 rồi 3 ghế hoặc ngược lại. Chạm lại để bỏ cả nhóm. Số người U22 chỉ dùng khi chọn và xem lại ghế, giá vé vẫn theo loại ghế. |
| Giữ ghế | Mặc định tối đa **8 ghế** mỗi đơn online, giữ **5 phút** khi tạo đơn chờ thanh toán. Kiểm tra ghế đôi, ghế lẻ và xung đột với giao dịch khác tại cơ sở dữ liệu. |
| Thanh toán | Khách có thể tiếp tục thanh toán trước khi hết hạn. Hệ thống kiểm tra chữ ký, số tiền và mã giao dịch VNPay, đồng thời xử lý thông báo lặp. |
| Nhận vé | Đơn hoàn tất ghi tác vụ gửi email vào `TicketEmailOutbox` trong cùng giao dịch. Tiến trình nền gửi vé QR và thử lại nếu gặp lỗi. |
| Vào rạp | Nhân viên quét QR hoặc nhập mã tại `/Admin/CheckIn`. Hệ thống kiểm tra trạng thái vé và ngăn xác nhận trùng. |

Khu vực [quản trị](Areas/Admin) có bán vé tại quầy, in vé nhiệt, quản lý phim, phòng chiếu, sơ đồ ghế, suất chiếu, combo, tài khoản, đánh giá, báo cáo doanh thu và nhật ký thao tác. Quyền truy cập phụ thuộc vai trò và bước xác thực MFA.

## Kiến trúc

Ứng dụng dùng **ASP.NET Core MVC trên .NET 10**, Razor, SignalR, Entity Framework Core và **PostgreSQL 16**. Website khách hàng và quầy vé dùng chung nghiệp vụ đặt vé.

```mermaid
flowchart LR
    Web[Khách hàng] --> Proxy[OneShield và Nginx]
    Staff[Nhân viên và quản trị viên] --> Proxy
    Proxy --> App[ASP.NET Core MVC và SignalR]
    App --> DB[(PostgreSQL 16)]
    App <--> Pay[VNPay]
    App --> Media[Cloudinary hoặc ổ đĩa]
    DB --> Worker[Tác vụ nền trong ứng dụng]
    Worker --> Mail[SMTP]
    Worker --> DB
```

## Chạy cục bộ

Cần [.NET SDK 10](global.json), Docker, Bash và OpenSSL cho ví dụ dưới đây. Dùng một bản clone riêng cho phát triển. [Program.cs](Program.cs) đọc cả `.env` và `.env.prod` nếu chúng có mặt trong thư mục chạy. Giữ cấu hình và khóa production ngoài môi trường thử nghiệm.

```bash
git clone https://github.com/ducmanh103/Cinema_Management.git
cd Cinema_Management
dotnet restore CINEMA_MANAGEMENT.csproj
```

### 1. Khởi tạo PostgreSQL lần đầu

> [!WARNING]
> [Script tạo dữ liệu mẫu](DB/CinemaManagement_PostgreSQL.sql) có lệnh `DROP TABLE`. Chỉ dùng cho cơ sở dữ liệu mới, có thể bỏ đi. Khi nâng cấp hệ thống đang chạy, [DbInitializer](Data/DbInitializer.cs) áp dụng thay đổi schema theo phiên bản.

Chạy các lệnh sau trong cùng một phiên Bash. Docker chỉ mở cổng cơ sở dữ liệu trên máy cục bộ. Ảnh PostgreSQL sẽ nạp SQL khi khởi tạo thư mục dữ liệu trống.

```bash
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
docker run -d --name cinemahub-dev-db \
  -p 127.0.0.1:55432:5432 \
  -e POSTGRES_PASSWORD -e POSTGRES_DB=cinema_dev \
  --mount "type=bind,src=$PWD/DB/CinemaManagement_PostgreSQL.sql,dst=/docker-entrypoint-initdb.d/01-cinema.sql,readonly" \
  postgres:16-alpine
```

### 2. Lưu cấu hình phát triển

Chỉ tạo khóa một lần cho bộ dữ liệu mới. Giữ nguyên các khóa khi chạy lại để ứng dụng đọc được dữ liệu đã mã hóa và xác minh vé cũ. Nhập mật khẩu quản trị riêng có ít nhất 8 ký tự khi được hỏi.

```bash
dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
  "Host=127.0.0.1;Port=55432;Database=cinema_dev;Username=postgres;Password=$POSTGRES_PASSWORD"
unset POSTGRES_PASSWORD
dotnet user-secrets set "Security:PiiMasterKey" "$(openssl rand -hex 32)"
dotnet user-secrets set "Security:BlindIndexKey" "$(openssl rand -hex 32)"
dotnet user-secrets set "Security:QrSecret" "$(openssl rand -hex 32)"
read -rsp "Mật khẩu admin: " ADMIN_PASSWORD
echo
dotnet user-secrets set "Admin:InitialPassword" "$ADMIN_PASSWORD"
unset ADMIN_PASSWORD
```

### 3. Chạy ứng dụng

Khi lệnh đầu tiên trả về `accepting connections`, khởi động website. Nếu PostgreSQL chưa sẵn sàng, xem `docker logs cinemahub-dev-db` trước khi thử lại.

```bash
docker exec cinemahub-dev-db pg_isready -h 127.0.0.1 -U postgres -d cinema_dev
dotnet run --project CINEMA_MANAGEMENT.csproj --launch-profile http
```

Mở [localhost:5074](http://localhost:5074). Để dùng HTTPS, chọn profile `https` và mở [localhost:7290](https://localhost:7290) với chứng chỉ phát triển đã được tin cậy. Xem [cấu hình khởi chạy](Properties/launchSettings.json).

Các lần sau, nếu container đã dừng, chạy `docker start cinemahub-dev-db` rồi khởi động lại ứng dụng. Tài khoản đầu tiên có tên `admin`. Để hoàn tất MFA tại `/Admin/Account/Login`, cấu hình kênh nhận OTP dành riêng cho môi trường phát triển.

### Tích hợp tùy chọn

Xem tên biến trong [.env.example](.env.example). Chỉ điền thông tin của dịch vụ cần thử vào `.env` cục bộ. Không đưa khóa, mật khẩu hoặc tệp sao lưu vào Git.

| Chức năng | Cấu hình |
| --- | --- |
| Thanh toán thử | `VNPAY_TMN_CODE`, `VNPAY_HASH_SECRET` và `VNPAY_URL` theo email cấp tài khoản Sandbox cho website |
| Email vé, OTP và khôi phục mật khẩu | Nhóm `SMTP_*` |
| MFA và cảnh báo quản trị | `TELEGRAM_BOT_TOKEN`, `TELEGRAM_ALERT_CHAT_ID` |
| Đăng nhập Google và xác minh biểu mẫu | `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET`, `RECAPTCHA_SITE_KEY`, `RECAPTCHA_SECRET_KEY` |
| Trợ lý tư vấn phim | `GEMINI_API_KEY`, `GEMINI_MODEL` |
| Lưu ảnh phim | `CLOUDINARY_URL` hoặc thư mục `wwwroot/uploads` |

### Kết nối VNPay Sandbox

Đăng ký IPN tại `https://cinemahubvn.io.vn/Payment/VnpayIpn` để VNPay gửi kết quả đến máy chủ. Khi chạy trên tên miền khác, thay phần tên miền bằng địa chỉ HTTPS công khai của website đó. Ứng dụng tự tạo đường dẫn trả khách về `/Payment/VnpayReturn` từ địa chỉ truy cập. Chỉ đặt `VNPAY_RETURN_URL` khi cần chỉ định địa chỉ đầy đủ.

Lưu thông tin kết nối trong `.env.prod` đã được Git bỏ qua. Ứng dụng kiểm tra cấu hình trước khi giữ ghế và không dùng mã mẫu thay thế.

Trên VPS CinemaHub, `VNPAY_CONFIG_SOURCE=vps` trong `/opt/cinemahub/.env.prod` giữ nguyên các biến `VNPAY_*` khi GitHub Actions gửi bản cập nhật `VPS_ENV_UPDATE_B64`. Khi đổi bộ mã, cập nhật tệp này và triển khai lại `web_app` để nhận cấu hình mới. Nếu bỏ dòng này, bước triển khai có thể cập nhật VNPay từ GitHub Actions.

## Kiểm thử

Bộ kiểm thử offline chạy độc lập với PostgreSQL và các dịch vụ bên ngoài. **33 ca** bao gồm luật chọn ghế, tính giá, QR, VNPay, email, CSV, mã hóa dữ liệu và lưu ảnh.

```bash
dotnet run --project Tests/CinemaManagement.Tests -c Release
```

Hai bộ tích hợp tạo cơ sở dữ liệu tạm rồi tự dọn. Dùng PostgreSQL 16 riêng trên `127.0.0.1`, tài khoản `cinema_booking_test` có quyền tạo database và biến `CINEMA_TEST_POSTGRES` trỏ tới database `postgres`. [Workflow CI](.github/workflows/ci-cd.yml) có cấu hình mẫu.

```bash
dotnet run --project Tests/CinemaManagement.BookingTests -c Release
dotnet run --project Tests/CinemaManagement.WebTests -c Release
```

- [BookingTests](Tests/CinemaManagement.BookingTests) kiểm tra tranh chấp ghế giữa online và POS, hết hạn giữ ghế, thanh toán đồng thời và soát vé.
- [WebTests](Tests/CinemaManagement.WebTests) kiểm tra mua vé nhanh, lịch chiếu, trang hết suất, quyền xem vé, MFA và phân quyền nhân viên.
- [Smoke test](scripts/smoke-image.sh) kiểm tra container khi thiếu khóa, khi khởi động lại và khi PostgreSQL tạm ngừng hoạt động.

### Kiểm tra giao diện

[Kiểm thử chọn ghế](Tests/seat-groups.cjs) chạy trực tiếp bằng Node.js. Các ca kiểm tra bao gồm chia nhóm, ghế đôi, ghế lẻ, lối đi và thay đổi trạng thái ghế khi đang chọn.

```bash
node --test Tests/seat-groups.cjs
```

[Kiểm thử Chrome](Tests/responsive.cjs) đo bố cục 9 trang từ 320 đến 1920 px, sau đó thử menu, thao tác vuốt, tìm kiếm, lưu phim, lịch chiếu và mua vé nhanh đến màn hình đăng nhập. Dùng Chrome, Node.js và bản chạy cục bộ có dữ liệu mẫu mới. Có thể đặt biến `CHROME_PATH` nếu Chrome nằm ở đường dẫn khác.

```bash
npm install --no-save --package-lock=false puppeteer-core@25.16.0
node Tests/responsive.cjs http://127.0.0.1:5074
```

Dữ liệu mẫu tạo 14 ngày chiếu tính từ ngày khởi tạo. Trên hệ thống đang vận hành, quản trị viên quản lý lịch tại `/Admin/Showtimes`. Mỗi lần triển khai đều giữ nguyên lịch đã nhập.

## Vận hành

Push lên `main` kích hoạt [GitHub Actions](.github/workflows/ci-cd.yml). Sau khi build và kiểm thử, pipeline xuất ảnh Docker lên GHCR, chạy thử theo digest rồi triển khai lên VPS. [Script triển khai](scripts/deploy.sh) lưu cấu hình và ảnh trước đó, sao lưu dữ liệu, thử phục hồi rồi mới thay container web.

| Kiểm tra | Ý nghĩa |
| --- | --- |
| `/health` | Tiến trình web đang phản hồi. |
| `/ready` | PostgreSQL và cấu trúc dữ liệu sẵn sàng. Chỉ kiểm tra nội bộ trên production. |
| `/status` trên Telegram | Xem RAM, swap, CPU, đĩa, website, PostgreSQL, SSL và lần sao lưu gần nhất trong chat riêng của quản trị viên. |

Các [tác vụ systemd](scripts/ops) được cài riêng trên VPS. Hệ thống giám sát mỗi phút, sao lưu mã hóa lên Drive lúc **02:00** và kiểm tra chứng chỉ TLS gốc lúc **03:15** theo giờ Việt Nam. Khóa giải mã `age` ở máy quản trị. Xem [quy trình cài đặt, phục hồi và quay lui](docs/SECURITY_PLAN.md) trước khi thay đổi máy chủ.

<details>
<summary>Sao lưu và chuyển ảnh sang Cloudinary</summary>

- VPS dùng khóa công khai tại `/etc/cinemahub/backup-recipient`. Lệnh `bash scripts/backup-cinemahub.sh --local-only` lưu bản mã vào `/var/backups/cinemahub`. Đảm bảo `/dev/shm` đủ chỗ cho dữ liệu tạm.
- Để lưu lên Drive, đặt cấu hình rclone cho remote `cinemahub` tại `/etc/cinemahub/gdrive.conf` với quyền `600`. Lệnh `VERIFY_RESTORE=1 bash scripts/backup-cinemahub.sh` thử phục hồi trước khi mã hóa và đối chiếu checksum sau khi tải lên.
- Docker Compose 2.24+ đọc `CLOUDINARY_URL` từ `.env.cloudinary`. Nếu chưa cấu hình, ảnh tải lên nằm trong volume `uploads_data`.
- Sao lưu trước khi chuyển ảnh. Tạo lại container web với cấu hình mới, chạy `docker exec cinemahub_web dotnet CINEMA_MANAGEMENT.dll --migrate-movie-images`, kiểm tra ảnh rồi sao lưu lần nữa. Quy trình giữ ảnh gốc và kiểm tra ảnh CDN trước khi cập nhật URL trong cơ sở dữ liệu.

</details>

## Mã nguồn

| Thư mục | Nội dung |
| --- | --- |
| [Controllers](Controllers) · [Views](Views) | Trang khách hàng, đặt vé, thanh toán và tài khoản |
| [Areas/Admin](Areas/Admin) | Bán vé, soát vé, quản lý rạp và báo cáo |
| [Services](Services) · [Hubs](Hubs) | Nghiệp vụ, tác vụ nền và đồng bộ trạng thái ghế |
| [Models](Models) · [Data](Data) · [DB](DB) | Mô hình dữ liệu, EF Core và SQL khởi tạo |
| [Tests](Tests) · [scripts](scripts) · [nginx](nginx) | Kiểm thử, triển khai, sao lưu và reverse proxy |

**Tác giả** · [Nguyễn Đức Mạnh](https://github.com/ducmanh103) · [Kiến trúc bảo mật](docs/SECURITY.md) · [Ứng phó sự cố](docs/INCIDENT_RESPONSE.md)
