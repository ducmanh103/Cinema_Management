# 🎬 CinemaHub - Enterprise Cinema Management & Online Booking Platform

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/C%23-12-239120?style=for-the-badge&logo=csharp&logoColor=white" alt="C# 14" />
  <img src="https://img.shields.io/badge/PostgreSQL-16-4169E1?style=for-the-badge&logo=postgresql&logoColor=white" alt="PostgreSQL 16" />
  <img src="https://img.shields.io/badge/SignalR-Realtime-512BD4?style=for-the-badge" alt="SignalR Realtime" />
  <img src="https://img.shields.io/badge/Docker-2496ED?style=for-the-badge&logo=docker&logoColor=white" alt="Docker" />
  <img src="https://img.shields.io/badge/Nginx-009639?style=for-the-badge&logo=nginx&logoColor=white" alt="Nginx" />
  <img src="https://img.shields.io/badge/Security-OWASP%20Top%2010%20Compliant-red?style=for-the-badge&logo=shield" alt="OWASP Compliant" />
  <img src="https://img.shields.io/badge/Status-Live%20on%20Production-success?style=for-the-badge&logo=vercel" alt="Live Demo" />
</p>

---

## 🌐 Trải Nghiệm Trực Tiếp (Live Production Demo)
- **Production URL:** [https://cinemahubvn.io.vn](https://cinemahubvn.io.vn)
- **Chứng chỉ bảo mật:** SSL/TLS 1.3 Let's Encrypt, HSTS Preload, A+ Rating
- **Hạ tầng triển khai:** Ubuntu 24.04 LTS VPS, Docker Containerization, Nginx Reverse Proxy, Automated CI/CD

---

## 📌 Tổng Quan Dự Án (Project Overview)

**CinemaHub** là nền tảng quản lý rạp chiếu phim và đặt vé trực tuyến theo kiến trúc **Modular Monolith** trên **ASP.NET Core 10 MVC**, **Entity Framework Core 10**, **SignalR** và **PostgreSQL 16**.

Hệ thống tập trung giải quyết trọn vẹn các bài toán nghiệp vụ & kỹ thuật thực tế của chuỗi rạp chiếu phim:
1. **Đặt vé & Giữ ghế đồng thời cao (Zero Overbooking):** Sơ đồ ghế đồng bộ thời gian thực qua SignalR (`/hubs/seats`), khóa ghế ở bước Checkout với **TTL 5 phút đồng bộ VNPAY (`vnp_ExpireDate`)**, ràng buộc **1 User = 1 đơn Pending**, kiểm tra **3 quy tắc chống ghế lẻ CGV/Lotte** và Worker nền tự giải phóng ghế quá hạn.
2. **Trải nghiệm đặt vé chuẩn Lotte Cinema:** Chọn số lượng người xem → chọn ghế trực quan (ghế Thường, VIP, Ghế Đôi loveseat liền khối) → chọn Combo Bắp & Nước → thanh toán VNPAY → nhận vé điện tử **QR ký số HMAC-SHA256** qua Gmail.
3. **Phân hệ quản trị (`/Admin`) tách biệt hoàn toàn với trang khách hàng:** Bán vé tại quầy POS (bỏ qua luật ghế lẻ, in cuống nhiệt 80mm), chỉnh sửa sơ đồ ghế trực quan, check-in QR bằng camera, báo cáo doanh thu tách Vé/Combo/Online/POS, kiểm duyệt đánh giá và nhật ký kiểm toán.
4. **An toàn thông tin đa lớp (Defense-in-Depth):** Tuân thủ **OWASP Top 10:2021**, **OWASP Top 10 for LLM:2025**, mã hoá PII bằng **AES-256-GCM + Blind Index (HMAC-SHA256)** và **Nghị định 13/2023/NĐ-CP (PDPD)**.

---

## 🏛️ Sơ Đồ Kiến Trúc Hệ Thống (System Architecture)

```
[ INTERNET CLIENTS ] (Desktop, Tablet, Mobile Web)
         │
         ▼ (HTTPS / TLS 1.3 & WSS)
┌────────────────────────────────────────────────────────────────────────┐
│ LỚP BIÊN MẠNG & WAF (REVERSE PROXY - NGINX & LINUX HARDENING)          │
│ • Fail2ban SSH & UFW Firewall Protection                               │
│ • Nginx Layer 7 Rate Limiting (Login, Register, API, General)          │
│ • Chặn triệt để tệp nhạy cảm (.git, .env, docker-compose) -> HTTP 404  │
│ • HTTP Security Headers (HSTS Preload, Strict CSP, X-Frame-Options)   │
└────────────────────────────────────┬───────────────────────────────────┘
                                     │ (Internal Docker Network)
                                     ▼
┌────────────────────────────────────────────────────────────────────────┐
│ TẦNG ỨNG DỤNG (ASP.NET CORE 10.0 RUNTIME)                               │
│ • Seat Engine: SignalR SeatHub + 5-min TTL Checkout Lock + Seat Rules  │
│ • Dynamic Pricing: TheaterTier × RoomFormat × Timeslot × SeatType      │
│ • Async Workers: PendingBookingCleanupService & TicketEmailQueueService│
│ • Security: Global Antiforgery, Cookie Auth, Admin MFA OTP, SSRF Guard │
│ • Offline Tests: CinemaManagement.Tests (28 deterministic tests)       │
└──────────────────┬──────────────────────────────────┬──────────────────┘
                   │                                  │
                   ▼ (EF Core + AES-256-GCM)          ▼ (HTTPS / REST API)
┌────────────────────────────────────────┐  ┌────────────────────────────┐
│ CƠ SỞ DỮ LIỆU (POSTGRESQL 16)          │  │ CÁC DỊCH VỤ TÍCH HỢP NGOÀI │
│ • ValueConverter: AES-256-GCM PII Enc  │  │ • Cổng VNPAY (HMAC-SHA512) │
│ • Blind Index: HMAC-SHA256 (EmailHash) │  │ • Gemma 4 31B (Gemini API) │
│ • BookingOrders, Tickets, Combos, Seats│  │ • Google OAuth 2.0 + reCAP │
│ • MovieReviews & Immutable AuditLogs   │  │ • Gmail SMTP (Inline QR)   │
└────────────────────────────────────────┘  └────────────────────────────┘
```

---

## 🎟️ Tính Năng Nghiệp Vụ Nổi Bật (Core Features)

### 1. Luồng Đặt Vé Khách Hàng (Client Portal)
- **Chọn số lượng người & Sơ đồ phòng chiếu Lotte Cinema:** Khóa chọn ghế trước khi khai báo số lượng người (`1–8` vé/đơn online), hỗ trợ thu phóng (`Thu vừa` / `100%` / `125%`) tự căn chỉnh mọi kích thước màn hình.
- **Ghế Đôi liền khối & 3 quy tắc chống ghế lẻ CGV/Lotte:** Cấm lẻ 1 ghế sát biên, cấm lẻ 1 ghế ở giữa, mở ngoại lệ khe 2 ghế kẹp sẵn; chọn Ghế Đôi bắt buộc chọn đủ cặp 2 chỗ.
- **Đặt Combo Bắp & Nước (F&B) & Thanh toán VNPAY 5 phút:** Lưu đơn `BookingOrder` trạng thái `Pending` với thời hạn 5 phút đồng bộ VNPAY `vnp_ExpireDate`; hỗ trợ khôi phục đơn giữ ghế đang dở (`ResumePendingPayment`) hoặc hủy đơn giữ cũ tự động khi tạo đơn mới.
- **Ví Vé Điện Tử & Gmail QR:** Vé hoàn tất sinh mã QR thuần (`QrTicketService`) có chữ ký HMAC-SHA256 chống giả mạo và gửi email kèm ảnh QR inline CID qua hàng đợi nền `TicketEmailQueueService`.
- **Đánh giá phim xác thực (Verified Movie Reviews):** Chỉ tài khoản đã hoàn tất mua vé phim đó mới được gửi/sửa đánh giá.

### 2. Hệ Thống Quản Trị Chuyên Biệt (`/Admin`)
- **Quầy vé POS (`/Admin/Pos`):** Cho phép Staff/Admin bán vé trực tiếp tại quầy (bỏ qua luật ghế lẻ và giới hạn 8 ghế online), chọn kèm Combo Bắp & Nước, xuất vé ngay và in cuống vé nhiệt **80mm** (`@media print`).
- **Quản lý Cụm rạp, Phòng chiếu & Sơ đồ ghế (`/Admin/Theaters/SeatMap`):** Thiết lập ghế Thường / VIP / Ghế Đôi / Bảo trì / Lối đi; bảo vệ toàn vẹn dữ liệu đối với ghế đã có vé lịch sử hoặc suất chiếu sắp tới.
- **Check-in QR bằng Camera (`/Admin/CheckIn`):** Quét mã QR qua camera (hoặc nhập mã đơn), xác thực chữ ký HMAC-SHA256 và đối soát lượt vào rạp.
- **Quản lý Suất chiếu & Giá vé động (`/Admin/Showtimes`, `PricingService`):** Tính giá vé tự động theo hạng cụm rạp (`Flagship` / `Standard` / `Regional`), định dạng phòng (`IMAX`, `DolbyAtmos`, `3D`, `Standard2D`), khung giờ và hạng ghế; hỗ trợ tạo lịch chiếu hàng loạt.
- **Báo cáo Doanh thu & Kiểm toán (`/Admin/Revenue`, `/Admin/AuditLogs`):** Thống kê doanh thu tách bạch Tiền vé / Bắp nước / Online / POS, xuất CSV an toàn (trung hoà Formula Injection), kiểm duyệt đánh giá phim và lưu `AuditLog` bất biến.

---

## 🛡️ Điểm Nhấn An Toàn Thông Tin (Security & Compliance Highlights)

- **Mã hoá PII (AES-256-GCM) & Blind Index (HMAC-SHA256):** Mã hoá trường nhạy cảm ở tầng EF Core (`EncryptedStringConverter`) kết hợp `EmailHash` để tra cứu `O(1)` mà không lộ dữ liệu thô khi bị dump DB.
- **MFA 2 lớp cho Admin/Staff:** OTP 6 số sinh bằng bộ sinh số mật mã học (TTL 5 phút), gửi song song qua Email & Telegram Bot, đối chiếu bằng `CryptographicOperations.FixedTimeEquals`.
- **Phòng chống OWASP Top 10:2021:** Global `AutoValidateAntiforgeryTokenAttribute`, CSP nghiêm ngặt, `window.CinemaSecurity` chống XSS, kiểm tra Magic Bytes & chặn SSRF khi tải ảnh phim.
- **Bảo mật AI Chatbot Gemma 4 31B (`gemma-4-31b-it`):** Tách biệt `<context_data>` và `<user_context>` chống Prompt Injection, lọc `thought` part nội bộ của model suy luận và làm sạch HTML trả về.
- **Tuân thủ Nghị định 13/2023/NĐ-CP:** Soft Delete kết hợp ẩn danh hoá (`Deleted_User_XXX`), bảo toàn chứng từ kế toán. Chi tiết tại [docs/SECURITY.md](docs/SECURITY.md) và [docs/INCIDENT_RESPONSE.md](docs/INCIDENT_RESPONSE.md).

---

## 💻 Ngăn Xếp Công Nghệ (Technology Stack)

| Phân tầng | Công nghệ / Thư viện lựa chọn | Mục đích sử dụng |
| :--- | :--- | :--- |
| **Backend Core** | C# 14, .NET 10.0 SDK (ASP.NET Core MVC & Web API) | Kiến trúc Modular Monolith, Rate Limiting, Background Workers |
| **Realtime Sync** | ASP.NET Core SignalR (`/hubs/seats`) | Cập nhật trạng thái ghế giữ/đặt/trống tức thời đa thiết bị |
| **Cơ sở dữ liệu** | PostgreSQL 16 (Alpine Container), EF Core 10, Npgsql | Lưu trữ giao dịch ACID, ValueConverter mã hoá PII |
| **Bảo mật & Mã hoá** | AES-256-GCM, HMAC-SHA256, HMAC-SHA512, BCrypt | Bảo vệ PII, ký vé QR, xác thực chữ ký VNPAY & mật khẩu |
| **Thanh toán Điện tử** | VNPAY Payment Gateway | Thanh toán trực tuyến QR / ATM / Thẻ quốc tế, đồng bộ TTL 5 phút |
| **Trí tuệ Nhân tạo (AI)**| Google Gemini API (`gemma-4-31b-it`) | Trợ lý ảo Gemma 4 31B tư vấn phim, lịch chiếu và vé của khách |
| **Frontend UI/UX** | Razor Views, Bootstrap 5, Vanilla JS, Lotte Seat UX | Responsive trên mọi thiết bị, sơ đồ ghế co giãn & quét QR camera |
| **CI/CD & Testing** | Docker Compose, Nginx, GitHub Actions, Custom Offline Suite | Kiểm thử nghiệp vụ, sao lưu trước khi triển khai và phát hành container |

---

## 📂 Cấu Trúc Mã Nguồn (Directory Structure)

```text
Cinema_Management/
├── .github/workflows/          # Quy trình CI/CD tự động (Gitleaks, NuGet Audit, Build, Deploy)
├── Areas/Admin/                # Phân hệ Quản trị viên & Nhân viên (/Admin)
│   ├── Controllers/            # Movies (kèm kiểm duyệt đánh giá), Showtimes, Theaters, Pos, CheckIn, Combos, Revenue, Users, AuditLogs
│   └── Views/                  # Giao diện Dark Mode responsive: POS 80mm, SeatMap editor, Camera Check-in
├── Controllers/                # Phân hệ Khách hàng & Public API
│   ├── AccountController.cs    # Đăng nhập, Đăng ký OTP, Google OAuth, Quên MK, Profile
│   ├── BookingController.cs    # Chọn ghế, Ví vé điện tử QR, Gửi lại Gmail, Hủy vé
│   ├── ChatBotController.cs    # Trợ lý ảo Gemma 4 31B (Gemini API + thought filter + fallback)
│   ├── MoviesController.cs     # Danh sách phim, Chi tiết, Đánh giá xác thực đã mua vé
│   └── PaymentController.cs    # Tạo URL VNPAY, Resume Pending, Return & IPN Callback
├── Data/                       # CinemaDbContext, EncryptedStringConverter, DbInitializer
├── DB/                         # Schema & seed chuẩn PostgreSQL (CinemaManagement_PostgreSQL.sql)
├── Helpers/                    # MovieDisplayHelper, QrTicketHelper, SecurityHelpers, VietnamTime
├── Hubs/                       # SeatHub (SignalR realtime room seat synchronization)
├── Models/                     # Entities (BookingOrder, ComboItem, MovieReview, AuditLog...) & DTOs
├── Services/                   # TicketService, PricingService, SeatSelectionRuleValidator, VnPayService, EmailService, TicketEmailQueueService, PendingBookingCleanupService
├── Tests/CinemaManagement.Tests/ # 28 unit test offline (luật ghế, giá vé IMAX, QR HMAC, VNPAY 5p, Email CID, CSV)
├── docs/                       # SECURITY.md & INCIDENT_RESPONSE.md
├── nginx/                      # Cấu hình Nginx Reverse Proxy, SSL & Rate Limit
├── docker-compose.yml          # Cụm container Web, PostgreSQL, Nginx, Certbot
└── .env.example                # Mẫu cấu hình biến môi trường
```

---

## 🚀 Hướng Dẫn Cài Đặt & Chạy Cục Bộ (Local Quickstart)

### 1. Yêu cầu tiên quyết
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [PostgreSQL 16](https://www.postgresql.org/download/) hoặc Docker Engine

### 2. Các bước khởi chạy
```bash
# 1. Clone repository
git clone https://github.com/ducmanh103/Cinema_Management.git
cd Cinema_Management

# 2. Cấu hình chuỗi kết nối và Secret
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=CinemaManagement;Username=postgres;Password=YourPassword"
dotnet user-secrets set "Security:PiiMasterKey" "YOUR_32_BYTE_BASE64_KEY"
dotnet user-secrets set "Security:BlindIndexKey" "YOUR_32_BYTE_BASE64_KEY"
dotnet user-secrets set "Security:QrSecret" "YOUR_RANDOM_QR_HMAC_SECRET"
dotnet user-secrets set "Gemini:ApiKey" "YOUR_GEMINI_API_KEY"
dotnet user-secrets set "Gemini:Model" "gemma-4-31b-it"

# 3. Phục hồi dependencies, chạy unit test offline & khởi chạy ứng dụng
dotnet restore
dotnet run --project Tests/CinemaManagement.Tests/CinemaManagement.Tests.csproj
dotnet run --project CINEMA_MANAGEMENT.csproj
```
Ứng dụng sẽ tự động áp dụng DDL khởi tạo schema PostgreSQL và chạy tại `https://localhost:7001` (hoặc `http://localhost:5000`).

Khi tạo DB mới, đặt `ADMIN_INITIAL_PASSWORD` riêng trước lần khởi động đầu tiên. Production bắt buộc có `PII_MASTER_KEY` và `QR_HMAC_SECRET` hợp lệ. Bảo toàn khóa khi nâng cấp. Xem [kiểm thử tích hợp, CI/CD và quay lui](docs/SECURITY_PLAN.md).

### 3. Sao lưu và lưu trữ ảnh phim

- Máy quản trị giữ khóa riêng của `age`. VPS chỉ cần khóa công khai trong `/etc/cinemahub/backup-recipient`. Cất thêm một bản khóa riêng ở nơi an toàn, tách khỏi kho backup.
- Trên VPS, chạy `bash scripts/backup-cinemahub.sh --local-only` để lưu PostgreSQL, ảnh, khóa giải mã dữ liệu và khóa vé vào `/var/backups/cinemahub`. Thư mục tạm dùng RAM tại `/dev/shm` nên cần đủ chỗ cho dữ liệu trước khi mã hóa.
- Để gửi lên Drive, đặt cấu hình rclone với remote `cinemahub` và quyền `drive.file` tại `/etc/cinemahub/gdrive.conf` (quyền `600`). Chạy `bash scripts/backup-cinemahub.sh`. Tệp được kiểm tra checksum trong `CinemaHub/Backups`. Kiểm tra cảnh báo `missing-images.txt` nếu nguồn thiếu ảnh.
- CI/CD yêu cầu khóa công khai để sao lưu và kiểm chứng phục hồi trước mỗi lần cập nhật VPS. Khi đã kết nối Drive, lỗi tải backup sẽ dừng triển khai. Chỉ các bản cục bộ cũ hơn 14 ngày mới được dọn sau khi lưu thành công và không thiếu ảnh.
- Thử phục hồi từ máy quản trị bằng Bash hoặc PowerShell 7.4+ để giữ nguyên luồng nhị phân. Lệnh dưới đây dùng PostgreSQL tạm tách mạng và tự dọn sau khi kiểm tra.

```bash
age -d -i cinemahub.agekey backup.tar.age | ssh "$VPS" 'bash /opt/cinemahub/scripts/test-restore-cinemahub.sh'
```

Docker Compose 2.24+ đọc `CLOUDINARY_URL` từ `.env.cloudinary` riêng cho `web_app`. Nếu chưa có cấu hình, ảnh tiếp tục lưu trong volume `uploads_data`. Sau khi sao lưu, tạo lại container web với cấu hình mới và chạy `docker exec cinemahub_web dotnet CINEMA_MANAGEMENT.dll --migrate-movie-images`. Lệnh kiểm tra từng ảnh trên CDN trước khi cập nhật URL trong một giao dịch, giữ nguyên file gốc và dùng poster cùng phim khi thiếu banner đi kèm. Sao lưu lại sau khi chuyển.

Cloudinary có thể tự nén ảnh hiển thị. Lệnh chuyển ảnh và script sao lưu dùng [`fl_original`](https://cloudinary.com/documentation/optimize_by_default_settings) để tải bản gốc và đối chiếu SHA-256 với tên tệp do CinemaHub tạo. Website vẫn dùng URL đã tối ưu. Khi thử phục hồi, số ảnh được kiểm tra là số URL khác nhau trong dữ liệu phim, nên hai phim dùng chung ảnh hoặc một phim dùng poster thay banner chỉ cần lưu một bản.

---

## 💳 Thông Tin Kiểm Thử Thanh Toán VNPAY Sandbox

Dự án đã tích hợp sẵn môi trường kiểm thử giả lập của cổng VNPAY:
- **Ngân hàng chấp nhận:** NCB (Ngân hàng Quốc Dân)
- **Số thẻ thử nghiệm:** `9704198526191432198`
- **Tên chủ thẻ:** `NGUYEN VAN A`
- **Ngày phát hành:** `07/15`
- **Mã OTP xác thực:** `123456`

---

## 👨‍💻 Thông Tin Tác Giả & Liên Hệ (Author)

- **Họ và tên:** Nguyễn Đức Mạnh
- **Vị trí định hướng:** Backend Developer / Fullstack Developer
- **Hotline / Zalo:** 0344 596 643
- **Email:** ducmanh2005vt@gmail.com
- **LinkedIn / Portfolio:** [Nguyen Duc Manh](https://www.facebook.com/people/Nguy%E1%BB%85n-M%E1%BA%A1nh/pfbid0vjQvuoG87KCXZBA8h7E3yDrpT33HQcdHZh4U66qAz2Q5GNsBxDYGAmAy3ugrMLWEl/)
- **Live Platform:** [https://cinemahubvn.io.vn](https://cinemahubvn.io.vn)

---

<p align="center">
  <i>Dự án được xây dựng với mục tiêu chuẩn hoá giải pháp thương mại điện tử dịch vụ điện ảnh có độ tin cậy và mức độ an toàn thông tin cao nhất.</i>
</p>
