namespace CinemaManagement.Models
{
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    /// <summary>
    /// Quy tắc phụ thu/giảm giá theo cụm rạp, loại phòng, hạng ghế, ngày chiếu và khung giờ.
    /// </summary>
    public class PricingRule
    {
        [Key]
        public int RuleId { get; set; }

        [Required]
        [StringLength(150)]
        public string Name { get; set; } = string.Empty;

        [ForeignKey("Theater")]
        public int? TheaterId { get; set; }
        public virtual Theater? Theater { get; set; }

        [StringLength(30)]
        public string? RoomType { get; set; } // NULL = áp dụng mọi loại phòng

        [StringLength(20)]
        public string? SeatType { get; set; } // NULL = áp dụng ở mức suất chiếu; có giá trị = phụ thu theo ghế

        [StringLength(20)]
        public string DayType { get; set; } = "All"; // All, Weekday, Weekend, Holiday

        [StringLength(20)]
        public string TimeSlot { get; set; } = "All"; // All, Morning (<12h), Afternoon (12h-17h), Evening (>=17h)

        public decimal AdjustmentAmount { get; set; }

        public int Priority { get; set; } = 0;

        public bool IsActive { get; set; } = true;
    }
}
