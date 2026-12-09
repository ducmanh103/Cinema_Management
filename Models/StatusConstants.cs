namespace CinemaManagement.Models
{
    /// <summary>
    /// Các hằng số trạng thái dùng chung trong hệ thống.
    /// Tránh hardcode magic strings rải rác trong code.
    /// </summary>
    public static class StatusConstants
    {
        // Ticket statuses
        public static class Ticket
        {
            public const string Pending = "Pending";
            public const string Booked = "Booked";
            public const string Cancelled = "Cancelled";
            public const string Expired = "Expired";
        }

        // BookingOrder statuses
        public static class Order
        {
            public const string Pending = "Pending";
            public const string Completed = "Completed";
            public const string Cancelled = "Cancelled";
            public const string Expired = "Expired";
            public const string NeedsRefund = "NeedsRefund";
        }

        // Payment statuses
        public static class Payment
        {
            public const string Pending = "Pending";
            public const string Completed = "Completed";
            public const string Failed = "Failed";
            public const string Refunded = "Refunded";
            public const string PaidButExpired = "PaidButExpired";
        }

        // Movie statuses
        public static class Movie
        {
            public const string NowShowing = "Now Showing";
            public const string ComingSoon = "Coming Soon";
            public const string Ended = "Ended";
        }

        // User statuses
        public static class User
        {
            public const string Active = "Active";
            public const string Inactive = "Inactive";
        }

        // Payment methods
        public static class PaymentMethod
        {
            public const string Cash = "Cash";
            public const string CardPos = "CardPos";
            public const string VnPay = "VnPay";
        }

        // Seat types
        public static class SeatType
        {
            public const string Standard = "Standard";
            public const string VIP = "VIP";
            public const string Couple = "Couple";
        }

        // Seat statuses
        public static class SeatStatus
        {
            public const string Active = "Active";
            public const string Maintenance = "Maintenance";
            public const string Disabled = "Disabled";
        }

        // Room types
        public static class RoomType
        {
            public const string Standard2D = "Standard2D";
            public const string ThreeD = "3D";
            public const string IMAX = "IMAX";
            public const string DolbyAtmos = "DolbyAtmos";
            public const string FourDX = "4DX";

            public static string GetDisplayName(string? type) => type switch
            {
                IMAX => "IMAX Laser",
                DolbyAtmos => "Dolby Atmos",
                ThreeD => "3D Digital",
                FourDX => "4DX Motion",
                _ => "2D Tiêu Chuẩn"
            };
        }

        // Booking channels
        public static class BookingChannel
        {
            public const string Online = "Online";
            public const string POS = "POS";
        }

        // Age ratings (Vietnam cinema classification)
        public static class AgeRating
        {
            public const string P = "P";
            public const string K = "K";
            public const string T13 = "T13";
            public const string T16 = "T16";
            public const string T18 = "T18";

            public static bool RequiresConfirmation(string? rating) =>
                rating == T13 || rating == T16 || rating == T18;
        }

        // Roles
        public static class Role
        {
            public const string Admin = "Admin";
            public const string Staff = "Staff";
            public const string Customer = "Customer";
        }
    }
}
