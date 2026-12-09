namespace CinemaManagement.Models
{
    using System.Collections.Generic;
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    public class Theater
    {
        [Key]
        public int TheaterId { get; set; }

        [Required]
        [Column("Name")]   // Maps to existing 'Name' column in Theaters table
        public string TheaterName { get; set; } = string.Empty;

        public string? Address { get; set; }

        [StringLength(100)]
        public string? City { get; set; }

        [StringLength(30)]
        public string Tier { get; set; } = "Standard"; // Flagship, Standard, Regional

        public decimal BasePrice { get; set; } = 85000m;

        public bool IsActive { get; set; } = true;

        public virtual ICollection<Room> Rooms { get; set; } = new List<Room>();
        public virtual ICollection<PricingRule> PricingRules { get; set; } = new List<PricingRule>();
    }
}
