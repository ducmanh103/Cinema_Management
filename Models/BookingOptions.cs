namespace CinemaManagement.Models
{
    /// <summary>
    /// Cấu hình tham số giữ ghế, giới hạn đặt vé và thời gian dọn phòng chiếu.
    /// Mặc định TTL giữ ghế là 5 phút, đồng bộ với vnp_ExpireDate của VNPay.
    /// </summary>
    public class BookingOptions
    {
        public int HoldTimeoutMinutes { get; set; } = 5;
        public int MaxSeatsPerOrder { get; set; } = 8;
        public int OnlineCutoffMinutes { get; set; } = 10;
        public int PosLateEntryMinutes { get; set; } = 15;
        public int CancelCutoffMinutes { get; set; } = 60;
        public int ShowtimeCleaningBufferMinutes { get; set; } = 15;
    }
}
