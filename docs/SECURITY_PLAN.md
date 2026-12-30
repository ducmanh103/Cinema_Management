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

## Quay lui và đối soát

- Sau khi xác nhận tương thích schema, có thể chạy `cd /opt/cinemahub && bash scripts/deploy.sh --rollback` trên VPS để nạp ảnh và cấu hình đã lưu. Kiểm tra `releases/previous/image` trước khi chạy. Chỉ dùng cho lần cập nhật tương ứng. Thao tác này không ghi đè PostgreSQL. Nếu cần khôi phục dữ liệu, giữ riêng đơn mới và theo [quy trình ứng phó](INCIDENT_RESPONSE.md).
- Đơn vừa hoàn tất tạo tác vụ trong `TicketEmailOutbox` ngay trong giao dịch. Không gửi lại hàng loạt đơn lịch sử. Kiểm tra tác vụ có `Attempts >= 6`, xác minh thư đã tới hay chưa trước khi dùng chức năng gửi lại. SMTP có thể nhận thư ngay trước khi tiến trình dừng, vì vậy không thể cam kết mỗi thư chỉ gửi đúng một lần.
- Các bản sao cấu hình chứa thông tin nhạy cảm. Chỉ quản trị viên được đọc thư mục releases trên VPS. Không đưa tệp môi trường hoặc khóa vào Git, nhật ký hay báo cáo.
