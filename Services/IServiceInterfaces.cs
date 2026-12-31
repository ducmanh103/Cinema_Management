using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;

namespace CinemaManagement.Services
{
    public interface IMovieService
    {
        Task<List<MovieDto>> GetAllMoviesAsync();
        Task<MovieDto?> GetMovieByIdAsync(int id);
        Task<MovieDto> CreateMovieAsync(CreateMovieDto dto);
        Task<bool> UpdateMovieAsync(int id, CreateMovieDto dto);
        Task<bool> DeleteMovieAsync(int id);
    }

    public interface IShowtimeService
    {
        Task<List<ShowtimeDto>> GetBookableAsync(DateTime from, DateTime until, int? movieId = null, int? theaterId = null, int? limit = null);
        Task<List<ShowtimeDto>> GetShowtimesByMovieAsync(int movieId);
        Task<List<ShowtimeDto>> GetShowtimesByMovieAndFiltersAsync(int movieId, DateTime? date, int? theaterId);
        Task<List<ShowtimeDto>> GetShowtimesByDateAsync(DateTime date);
        Task<List<ShowtimeDto>> GetShowtimesByTheaterAsync(int theaterId);
        Task<List<ShowtimeDto>> GetShowtimesByDateAndTheaterAsync(DateTime date, int? theaterId);
        Task<ShowtimeDto?> GetShowtimeByIdAsync(int id);
        Task<List<SeatStatusDto>> GetSeatStatusAsync(int showtimeId, int? currentUserId = null);
        Task<ShowtimeDto> CreateShowtimeAsync(CreateShowtimeDto dto);
        Task<bool> DeleteShowtimeAsync(int id);
    }

    public interface IPricingService
    {
        Task<ShowtimePriceQuoteDto> CalculateShowtimeBasePriceAsync(int roomId, DateTime startTimeVn);
        Task<decimal> CalculateSeatUnitPriceAsync(Showtime showtime, Room room, Seat seat);
        Task<Dictionary<int, decimal>> CalculateSeatPricesAsync(Showtime showtime, Room room, IEnumerable<Seat> seats);
        void InvalidatePricingCache();
    }

    public interface ITicketService
    {
        Task<TicketDto> BookTicketAsync(int userId, BookTicketDto dto);
        Task<List<TicketDto>> GetUserTicketsAsync(int userId);
        Task<List<BookingOrderDto>> GetUserBookingOrdersAsync(int userId);
        Task<BookingOrderDto?> GetActivePendingOrderAsync(int userId);
        Task<(BookingOrderDto Order, int PaymentId, DateTime HeldUntilUtc)?> GetResumablePendingOrderAsync(int userId);
        Task<bool> CancelTicketAsync(int ticketId, int userId);
        Task<(bool Success, string Message)> CancelOrderAsync(int bookingOrderId, int userId, bool isStaffOverride = false, string? actorUsername = null);

        /// <summary>
        /// Tạo đơn đặt vé nhiều ghế (Pending, TTL 5 phút) + Payment (Pending) cho Checkout Online.
        /// Tự động hủy đơn Pending cũ của chính user trên toàn bộ suất chiếu (1 User = 1 Đơn Pending)
        /// và áp dụng đủ 3 luật chống ghế lẻ CGV/Lotte.
        /// </summary>
        Task<(BookingOrderDto Order, int PaymentId, DateTime HeldUntilUtc)> CreatePendingOrderAsync(int userId, CheckoutOrderDto dto);

        /// <summary>
        /// API POS dành cho Staff/Admin bán vé trực tiếp tại quầy (cho phép bỏ qua luật ghế lẻ).
        /// </summary>
        Task<BookingOrderDto> CreatePosBookingAsync(int staffUserId, PosBookDto dto);

        /// <summary>
        /// Wrapper tương thích ngược 1 ghế (Pending).
        /// </summary>
        Task<(TicketDto Ticket, int PaymentId)> CreatePendingBookingAsync(int userId, BookTicketDto dto);

        /// <summary>
        /// Đánh dấu Payment Completed (success=true) hoặc Failed + huỷ BookingOrder/Ticket (success=false).
        /// Đối chiếu số tiền thực trả và xử lý Late IPN nếu hết TTL 5 phút.
        /// </summary>
        Task<(bool Handled, string? ErrorReason)> ConfirmPaymentAsync(int paymentId, string transactionId, bool success, decimal? paidAmount = null);

        /// <summary>
        /// Giải phóng các đơn Pending của user (hoặc đơn Pending hết hạn toàn suất).
        /// </summary>
        Task<int> ReleaseUserPendingTicketsAsync(int userId, int? showtimeId = null);
    }

    public interface IQrTicketService
    {
        bool IsUsingDefaultSecret { get; }
        string GenerateBookingCode();
        string ComputeSignature(string bookingCode);
        string BuildQrPayload(string bookingCode, string signature);
        bool VerifyQrPayload(string rawInput, out string bookingCode);
        byte[] GenerateQrPngBytes(string payload, int pixelsPerModule = 8);
    }

    public interface ISeatRealtimeNotifier
    {
        Task NotifySeatsChangedAsync(int showtimeId, IEnumerable<int> seatIds, string seatState, DateTime? heldUntilUtc = null);
        Task NotifyRoomLayoutChangedAsync(int showtimeId);
        Task NotifyRoomLayoutChangedForRoomAsync(int roomId);
    }

    public interface ITicketEmailQueue
    {
        void EnqueueOrder(int bookingOrderId, bool forceResend = false);
    }

    /// <summary>
    /// Service tạo URL thanh toán VNPay sandbox và verify response trả về.
    /// </summary>
    public interface IVnPayService
    {
        void EnsureConfigured();
        string CreatePaymentUrl(HttpContext context, VnPaymentRequestModel model);
        VnPaymentResponseModel PaymentExecute(IQueryCollection collections);
    }

    public interface IEmailService
    {
        Task SendPasswordResetEmailAsync(string toEmail, string fullName, string resetUrl);
        Task<bool> SendRegistrationVerificationEmailAsync(string toEmail, string fullName, string otpCode, string verifyUrl);
        Task<bool> SendAdminMfaOtpEmailAsync(string toEmail, string fullName, string otpCode, string ipAddress);
        Task<bool> SendTicketConfirmationEmailAsync(TicketEmailDto dto);
    }

    public enum SecurityAlertLevel
    {
        Info,
        Medium,
        High,
        Critical
    }

    public record SecurityAlert(
        SecurityAlertLevel Level,
        string Category,
        string Title,
        string Details,
        string? IpAddress = null,
        string? Username = null,
        string? Path = null,
        DateTime? TimestampUtc = null);

    public interface ISecurityAlertService
    {
        void EnqueueAlert(SecurityAlert alert);
        void RecordRateLimitRejection(string policyOrPath, string ipAddress, string? username);
    }
}
