namespace CinemaManagement.Models
{
    using System.ComponentModel.DataAnnotations;
    using System.ComponentModel.DataAnnotations.Schema;

    public class BookingOrderCombo
    {
        [Key]
        public int BookingOrderComboId { get; set; }

        [ForeignKey("BookingOrder")]
        public int BookingOrderId { get; set; }
        public virtual BookingOrder BookingOrder { get; set; } = null!;

        [ForeignKey("ComboItem")]
        public int ComboItemId { get; set; }
        public virtual ComboItem ComboItem { get; set; } = null!;

        public int Quantity { get; set; } = 1;
        public decimal UnitPrice { get; set; }
    }
}
