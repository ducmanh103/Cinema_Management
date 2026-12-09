namespace CinemaManagement.Models
{
    using System.Collections.Generic;
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    public class Seat
    {
        [Key]
        public int SeatId { get; set; }

        [Required]
        [StringLength(10)]
        public string SeatNumber { get; set; } = string.Empty; // e.g. "A1", "B2"

        [StringLength(5)]
        public string RowLabel { get; set; } = string.Empty;

        public int RowIndex { get; set; }
        public int ColIndex { get; set; }

        [StringLength(20)]
        public string SeatType { get; set; } = StatusConstants.SeatType.Standard; // Standard, VIP, Couple

        [StringLength(20)]
        public string? CoupleGroupId { get; set; } // e.g. "E1-E2"

        [StringLength(20)]
        public string Status { get; set; } = StatusConstants.SeatStatus.Active; // Active, Maintenance, Disabled

        [ForeignKey("Room")]
        public int RoomId { get; set; }
        public virtual Room Room { get; set; } = null!;

        public virtual ICollection<Ticket> Tickets { get; set; } = new List<Ticket>();
    }
}
