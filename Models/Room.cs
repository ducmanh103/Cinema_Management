namespace CinemaManagement.Models
{
    using System.Collections.Generic;
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    public class Room
    {
        [Key]
        public int RoomId { get; set; }

        [Required]
        public string RoomName { get; set; } = string.Empty;
        public int SeatCount { get; set; }

        [StringLength(30)]
        public string RoomType { get; set; } = StatusConstants.RoomType.Standard2D; // Standard2D, 3D, IMAX, DolbyAtmos, 4DX

        public decimal PriceSurcharge { get; set; } = 0m;

        public int RowCount { get; set; } = 5;
        public int ColCount { get; set; } = 10;

        public bool IsActive { get; set; } = true;

        [ForeignKey("Theater")]
        public int TheaterId { get; set; }
        public virtual Theater Theater { get; set; } = null!;

        public virtual ICollection<Seat> Seats { get; set; } = new List<Seat>();
        public virtual ICollection<Showtime> Showtimes { get; set; } = new List<Showtime>();
    }
}
