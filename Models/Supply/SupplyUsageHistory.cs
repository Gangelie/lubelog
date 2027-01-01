using System.Text.Json.Serialization;

namespace CarCareTracker.Models
{
    public class SupplyUsageHistory {
        public int Id { get; set; }
        public DateTime Date { get; set; }
        /// <summary>
        /// Distinguishes usages of the same supply with the same quantity and cost. Null for entries created before this was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? UsageId { get; set; }
        public string PartNumber { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        /// <summary>
        /// Supplier at the time of use. Null for entries created before this was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PartSupplier { get; set; }
        public decimal Quantity { get; set; }
        public decimal Cost { get; set; }
    }
}
