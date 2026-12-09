namespace CinemaManagement.Models
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    /// <summary>
    /// Đơn đặt vé tổng hợp (hỗ trợ 1..N ghế, giữ ghế TTL 5 phút, QR Check-in và kênh Online/POS).
    /// </summary>
    public class BookingOrder
    {
        [Key]
        public int BookingOrderId { get; set; }

        [Required]
        [StringLength(32)]
        public string BookingCode { get; set; } = string.Empty;

        [Required]
        [StringLength(64)]
        public string QrSignature { get; set; } = string.Empty;

        [ForeignKey("User")]
        public int UserId { get; set; }
        public virtual User User { get; set; } = null!;

        [ForeignKey("SoldByStaff")]
        public int? SoldByStaffId { get; set; }
        public virtual User? SoldByStaff { get; set; }

        [Required]
        [StringLength(20)]
        public string BookingChannel { get; set; } = StatusConstants.BookingChannel.Online; // Online, POS

        [ForeignKey("Showtime")]
        public int ShowtimeId { get; set; }
        public virtual Showtime Showtime { get; set; } = null!;

        [StringLength(500)]
        public string? CustomerName { get; set; } // Encrypted PII

        [StringLength(500)]
        public string? CustomerEmail { get; set; } // Encrypted PII

        [StringLength(30)]
        public string? CustomerPhone { get; set; }

        public decimal TotalAmount { get; set; }

        [Required]
        [StringLength(30)]
        public string Status { get; set; } = StatusConstants.Order.Pending; // Pending, Completed, Cancelled, Expired, NeedsRefund

        public DateTime? HeldUntil { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ConfirmedAt { get; set; }
        public DateTime? TicketEmailSentAt { get; set; }

        public virtual ICollection<Ticket> Tickets { get; set; } = new List<Ticket>();
        public virtual ICollection<BookingOrderCombo> Combos { get; set; } = new List<BookingOrderCombo>();
        public virtual Payment? Payment { get; set; }
    }
}
