namespace CinemaManagement.Models
{
    using System.Collections.Generic;
    using System.ComponentModel.DataAnnotations;

    public class ComboItem
    {
        [Key]
        public int ComboItemId { get; set; }

        [Required]
        [StringLength(150)]
        public string Name { get; set; } = string.Empty;

        [StringLength(500)]
        public string? Description { get; set; }

        public decimal Price { get; set; }

        [StringLength(500)]
        public string? ImageUrl { get; set; }

        [StringLength(30)]
        public string Category { get; set; } = "Combo"; // Combo, Popcorn, Drink

        public bool IsActive { get; set; } = true;
        public int DisplayOrder { get; set; } = 0;

        public virtual ICollection<BookingOrderCombo> OrderCombos { get; set; } = new List<BookingOrderCombo>();
    }
}
