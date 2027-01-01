namespace CarCareTracker.Models
{
    /// <summary>
    /// A single use of a supply, resolved from the record that consumed it. Read-only, never persisted.
    /// </summary>
    public class PartUsage
    {
        public int SupplyId { get; set; }
        public int VehicleId { get; set; }
        public string VehicleName { get; set; } = string.Empty;
        public ImportMode RecordType { get; set; }
        public int RecordId { get; set; }
        public string RecordDescription { get; set; } = string.Empty;
        public string RecordNotes { get; set; } = string.Empty;
        public List<string> RecordTags { get; set; } = new List<string>();
        public DateTime UsageDate { get; set; }
        /// <summary>
        /// Odometer reading of the record, null if none was entered.
        /// </summary>
        public int? Odometer { get; set; }
        /// <summary>
        /// Distance (or engine hours) since installation, null if it cannot be determined.
        /// </summary>
        public int? DistanceSinceInstallation { get; set; }
        public bool UseHours { get; set; }
        public string PartNumber { get; set; } = string.Empty;
        public string PartDescription { get; set; } = string.Empty;
        public string PartSupplier { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Cost { get; set; }
        public decimal? UnitCost { get { return Quantity != 0 ? Cost / Quantity : null; } }
        /// <summary>
        /// Supplies are reserved by a plan that has not been completed yet.
        /// </summary>
        public bool IsPlanned { get { return RecordType == ImportMode.PlanRecord; } }
    }
}
