namespace CinemaManagement.Models
{
    using System;
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    public class Payment
    {
        [Key]
        public int PaymentId { get; set; }

        public decimal Amount { get; set; }
        public string Method { get; set; } = "Cash"; // Cash, CardPos, VnPay
        public string Status { get; set; } = "Pending"; // Pending, Completed, Failed, Refunded, PaidButExpired
        public string? TransactionId { get; set; } // Mã giao dịch VnPay
        public DateTime PaidAt { get; set; } = DateTime.UtcNow;

        [ForeignKey("Ticket")]
        public int? TicketId { get; set; }
        public virtual Ticket? Ticket { get; set; }

        [ForeignKey("BookingOrder")]
        public int? BookingOrderId { get; set; }
        public virtual BookingOrder? BookingOrder { get; set; }
    }
}
