# CinemaHub · Kiểm chứng và vận hành bản .NET 10

[GitHub Actions](../.github/workflows/ci-cd.yml) chạy build, NuGet, Gitleaks và các bộ kiểm thử trước khi triển khai lên VPS. PostgreSQL giữ nhánh 16. Bản phát hành được xác định bằng commit và digest GHCR.

## Kiểm tra trước khi hợp nhất

- Chạy `dotnet run --project Tests/CinemaManagement.Tests -c Release` với môi trường sạch. Bộ offline gồm 31 ca.
- Dùng một PostgreSQL 16 tạm chỉ lắng nghe trên loopback. Tài khoản thử `cinema_booking_test` có quyền tạo DB. Đặt `CINEMA_TEST_POSTGRES` trỏ tới DB `postgres` trên `127.0.0.1`, không dùng thông tin đăng nhập sản xuất. Xem cấu hình service trong workflow.
- Chạy `dotnet run --project Tests/CinemaManagement.BookingTests -c Release` và `dotnet run --project Tests/CinemaManagement.WebTests -c Release`. Mỗi bộ tạo DB với tên ngẫu nhiên rồi tự dọn. VNPay, reCAPTCHA, email và thông báo được mô phỏng.
- Chạy `docker build -t cinema-pr:test .` và `bash scripts/smoke-image.sh cinema-pr:test` trong môi trường Linux có Docker. Script thử thiếu khóa, khởi động lại và tạm dừng DB. Khi DB dừng, `/health` phải trả 200, `/ready` phải trả 503. Sau khi DB chạy lại, kiểm tra trang chủ và quyền ghi volume.
- Kiểm tra thủ công trên staging khi thay đổi trình duyệt hoặc thiết bị quét. Xác nhận chọn ghế qua SignalR trên hai cửa sổ, máy quét QR, nhập mã thủ công và luồng thanh toán sandbox. Kiểm thử tự động chưa xác nhận camera vật lý hoặc đối tác bên ngoài.

## Phạm vi nghiệm thu tự động

| Mã | Yêu cầu | Bằng chứng |
|---|---|---|
| Q1 | Khách A xem vé, QR và tiếp tục thanh toán của mình. Khách B không nhận được vé A hoặc làm đổi đơn. | WebTests |
| Q2 | Trước MFA chưa dùng được POS. Sau MFA, Staff dùng được POS, chỉ Admin đọc được nhật ký. | WebTests |
| G1 | Hai khách online hoặc một khách và POS đặt đồng thời, mỗi ghế chỉ có một bên thành công. | BookingTests |
| G2 | Dọn đơn hết hạn, bán lại ghế, xử lý thông báo thanh toán trong lúc dọn. | BookingTests |
| T1 | Xác thực số tiền, mã tham chiếu, chữ ký và trạng thái giao dịch. | BookingTests |
| T2 | Xử lý IPN và Return đồng thời, đảo thứ tự, lặp, trễ hoặc sau khi hoàn tiền. | BookingTests |
| V1 | Một lượt check-in thành công khi xác nhận đồng thời. Vé đã hủy không được vào. | BookingTests |
| D1 | Khóa bắt buộc, cờ cookie và kiểm tra log bằng dữ liệu giả. | WebTests, smoke-image.sh |

## Cập nhật VPS đang hoạt động

1. Push lên `main` kích hoạt CI/CD. Job deploy tuần tự, kiểm tra lại HEAD và chuyển cấu hình mới vào thư mục riêng. Ảnh được chạy thử theo digest trước khi cập nhật VPS.
2. [Script triển khai](../scripts/deploy.sh) lưu ảnh cũ và cấu hình vào thư mục `releases` giới hạn quyền. [Backup](../scripts/backup-cinemahub.sh) kiểm thử bản dump trước khi mã hóa bằng age. [Khôi phục thử](../scripts/test-restore-cinemahub.sh) dùng PostgreSQL tạm tách mạng, đối chiếu số đơn, vé, số giao dịch hoàn tất, giá trị thanh toán và ảnh. Khi đã cấu hình Drive, lỗi tải lên hay sai checksum sẽ dừng triển khai. Nếu phát sinh giao dịch trong lúc tạo bản sao làm số liệu thay đổi, chạy lại sau khi đối chiếu.
3. Chỉ thay container web. [DbInitializer](../Data/DbInitializer.cs) dùng khóa giao dịch, bảng phiên bản và [kiểm tra schema](../Data/SchemaHealthCheck.cs). Không chạy lại tệp SQL khởi tạo có DROP TABLE trên dữ liệu thật. Giữ UID 1001 và các khóa mã hóa, Data Protection hiện có.
4. Kiểm tra digest, readiness nội bộ, nginx -t, reload và HTTP qua proxy. Nếu cập nhật thất bại, quy trình tự khôi phục ảnh và cấu hình trước đó. Kiểm tra trạng thái job trên GitHub và đối chiếu lại sau khi chạy.

## Vận hành định kỳ trên VPS

Ba lịch [systemd](../scripts/ops/) chạy theo giờ Việt Nam, độc lập với container web. Hai lịch hằng ngày chạy bù nếu máy tắt vào giờ hẹn. Các tác vụ sao lưu và gia hạn dùng chung `.deploy.lock` với quy trình phát hành.

| Lịch | Xử lý |
|---|---|
| `cinemahub-backup.timer` lúc 02:00 | Thử phục hồi vào PostgreSQL tạm, mã hóa, tải lên Drive và đối chiếu checksum. Chỉ cập nhật mốc `backup-ok` khi đủ ảnh và thành công toàn bộ. Áp dụng chính sách lưu cục bộ của script sao lưu. |
| `cinemahub-origin.timer` lúc 03:15 | Khi chứng chỉ tự ký của CinemaHub trên Nginx còn tối đa 30 ngày, ký lại 365 ngày với khóa gốc hiện tại. Kiểm tra cấu hình, reload và đối chiếu chứng chỉ đang phục vụ trên cổng 443. Khôi phục bản cũ nếu reload hoặc đối chiếu lỗi. |
| `cinemahub-monitor.timer` mỗi phút | Kiểm tra HTTPS công khai, Nginx, readiness nội bộ, PostgreSQL, tài nguyên, hạn SSL và kết quả hai lịch trên. |

Chứng chỉ công khai do OneShield phục vụ. Nếu hạn còn dưới 14 ngày, kiểm tra gia hạn ở nhà cung cấp. Cảnh báo chứng chỉ gốc khi còn dưới 21 ngày. Nếu đổi chứng chỉ gốc sang CA quản lý, tắt lịch `cinemahub-origin.timer` và cập nhật các phép kiểm tra tương ứng. Certbot không quản lý cặp tệp tự ký hiện tại.

Giám sát gửi cảnh báo đến chat Telegram đã cấu hình trong `.env.prod` sau 3 lần liên tiếp lỗi dịch vụ, 5 lần CPU hoặc RAM từ 90%, hoặc 2 lần dung lượng đĩa đã dùng từ 85%, lịch lỗi hay quá 26 giờ chưa xác nhận sao lưu. Khi phục hồi có một thông báo riêng. Nếu gửi thất bại, lần kiểm tra tiếp theo sẽ thử lại. Trạng thái lưu trong `/var/lib/cinemahub-ops`. Nếu cả VPS ngừng hoạt động, cần giám sát từ bên ngoài để phát hiện.

### Xem trạng thái qua Telegram

Trong cuộc trò chuyện riêng với bot nhận cảnh báo, gửi `/status`. Đây là lệnh duy nhất. Bot chỉ trả lời khi ID người gửi và ID chat riêng đều trùng với `TELEGRAM_ALERT_CHAT_ID` dạng số dương. Bot bỏ qua tin chuyển tiếp, tin đã sửa và yêu cầu quá 120 giây.

RAM, swap và dung lượng đĩa được đọc lúc nhận lệnh. CPU, web, PostgreSQL, hạn SSL và mốc sao lưu lấy từ lần giám sát gần nhất. Nếu mẫu cũ hơn 150 giây, bot chỉ trả số liệu trực tiếp và báo thiếu dữ liệu mới.

`cinemahub-status.service` chạy dưới tài khoản tạm do systemd cấp. Dịch vụ dùng long polling qua HTTPS, không cần mở cổng và không có quyền Docker. Chỉ dùng cho bot riêng của CinemaHub, không đặt webhook hoặc chạy tiến trình nhận lệnh thứ hai trên cùng bot. Dịch vụ giám sát xuất báo cáo vào `/run/cinemahub-monitor/summary.json`. systemd chuyển riêng hai thiết lập Telegram qua `LoadCredential`. Không đưa tệp `telegram.json` hoặc nội dung `.env.prod` vào nhật ký. Khi đổi token hoặc chat, kiểm tra lại sau lượt giám sát tiếp theo.

Kiểm tra bằng `systemctl status cinemahub-status.service` và `journalctl -u cinemahub-status.service -n 10`. Nhật ký ghi nhận khi menu được xác minh và khi bot nhận được phản hồi từ Telegram. Dùng `systemctl disable --now cinemahub-status.service` để dừng riêng việc nhận lệnh, vẫn giữ cảnh báo chủ động.

### Bộ nhớ trên VPS KVM

Máy hiện tại đặt `IdleTimeout=60` và `IdleInhibitStartupThreshold=0` trong phần `[fwupd]` của `/etc/fwupd/fwupd.conf`. Daemon tự thoát khi rảnh, vẫn giữ `fwupd-refresh.timer` và kích hoạt lại qua D-Bus. Thay đổi này chỉ áp dụng trên máy hiện tại, độc lập với script cài đặt CinemaHub. Để hoàn tác, so sánh với `/etc/cinemahub/fwupd.conf.before-idle`, phục hồi hai thiết lập ban đầu rồi khởi động lại `fwupd.service` khi không có cập nhật firmware đang chạy.

### Kiểm tra và chạy lại

Chạy trên VPS bằng tài khoản quản trị. Lệnh `--check` kiểm tra Telegram qua `getChat` mà không gửi tin. Nếu backup thất bại, kiểm tra nhật ký, dung lượng và kết nối Drive trước khi chạy lại.

```bash
systemctl list-timers --all 'cinemahub-*'
python3 -I /usr/local/lib/cinemahub-ops/monitor.py --check
journalctl -u cinemahub-backup.service -u cinemahub-origin.service -u cinemahub-monitor.service --since yesterday
systemctl start cinemahub-backup.service
```

Trên máy quản trị, dùng [verify-drive-backup.py](../scripts/verify-drive-backup.py) với tên tệp mà nhật ký ghi nhận sau khi xác minh Drive. Script dùng rclone trên VPS, tải bản mã qua SSH, giải mã trên máy quản trị và truyền trực tiếp đến PostgreSQL tạm tách mạng. Windows cần Python 3, OpenSSH và hai tệp `age.exe`, `cinemahub.agekey` trong `%LOCALAPPDATA%\CinemaHub`. Có thể đổi thư mục bằng `--tools` và đích SSH bằng `--host`. Giữ khóa riêng trên máy quản trị.

```powershell
python scripts/verify-drive-backup.py cinemahub-20261230T161048Z.tar.age
```

### Cài đặt hoặc cập nhật tác vụ

Workflow phát hành web không cài lại systemd. Khi thay đổi mã trong `scripts/ops`, chép thư mục vào nơi chỉ quản trị viên có quyền ghi trên VPS rồi chạy `bash /đường/dẫn/ops/install.sh` bằng root. Trình cài đặt kiểm thử giả lập, thử gia hạn mà không thay chứng chỉ thật, cài tệp vào `/usr/local/lib/cinemahub-ops`, `/usr/local/lib/cinemahub-status` và `/etc/systemd/system`, rồi bật các lịch và dịch vụ nhận lệnh. Lần cài đầu sẽ chạy sao lưu ngay. Kiểm tra lại bằng các lệnh trên. Để dừng các lịch mà giữ nguyên dữ liệu và web, chạy `systemctl disable --now cinemahub-{monitor,origin,backup}.timer` bằng Bash. Tác vụ đang chạy sẽ tiếp tục đến khi hoàn tất.

## Quay lui và đối soát

- Sau khi xác nhận tương thích schema, có thể chạy `cd /opt/cinemahub && bash scripts/deploy.sh --rollback` trên VPS để nạp ảnh và cấu hình đã lưu. Kiểm tra `releases/previous/image` trước khi chạy. Chỉ dùng cho lần cập nhật tương ứng. Thao tác này không ghi đè PostgreSQL. Nếu cần khôi phục dữ liệu, giữ riêng đơn mới và theo [quy trình ứng phó](INCIDENT_RESPONSE.md).
- Đơn vừa hoàn tất tạo tác vụ trong `TicketEmailOutbox` ngay trong giao dịch. Không gửi lại hàng loạt đơn lịch sử. Kiểm tra tác vụ có `Attempts >= 6`, xác minh thư đã tới hay chưa trước khi dùng chức năng gửi lại. SMTP có thể nhận thư ngay trước khi tiến trình dừng, vì vậy không thể cam kết mỗi thư chỉ gửi đúng một lần.
- Các bản sao cấu hình chứa thông tin nhạy cảm. Chỉ quản trị viên được đọc thư mục releases trên VPS. Không đưa tệp môi trường hoặc khóa vào Git, nhật ký hay báo cáo.
