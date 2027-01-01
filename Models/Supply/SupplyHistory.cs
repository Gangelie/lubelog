namespace CarCareTracker.Models
{
    public enum PurchaseValueBasis
    {
        /// <summary>No purchase value can be determined.</summary>
        Unknown = 0,
        /// <summary>Nothing was ever requisitioned, the stored values are the purchase values.</summary>
        Recorded = 1,
        /// <summary>Remaining stock plus everything consumed, minus everything returned.</summary>
        Calculated = 2
    }
    /// <summary>
    /// Usage history of a supply, derived from existing data. Read-only, never persisted.
    /// </summary>
    public class SupplyHistory
    {
        public int SupplyId { get; set; }
        public decimal RemainingQuantity { get; set; }
        public decimal RemainingCost { get; set; }
        public decimal UsedQuantity { get; set; }
        public decimal UsedCost { get; set; }
        public PurchaseValueBasis PurchaseBasis { get; set; }
        public decimal? OriginalQuantity { get; set; }
        public decimal? OriginalCost { get; set; }
        public decimal? OriginalUnitCost { get { return OriginalQuantity > 0 && OriginalCost != null ? OriginalCost / OriginalQuantity : null; } }
        /// <summary>
        /// Usages in records the current user may see, newest first.
        /// </summary>
        public List<PartUsage> Usages { get; set; } = new List<PartUsage>();
        /// <summary>
        /// Consumed quantity without a visible record: legacy data, deleted vehicles or vehicles the user may not access.
        /// </summary>
        public decimal UnresolvedQuantity { get; set; }
        /// <summary>
        /// Most recent completed usage, plans are not taken into account.
        /// </summary>
        public PartUsage? LastUsage { get { return Usages.FirstOrDefault(x => !x.IsPlanned); } }
        /// <summary>
        /// Raw requisition log of the supply, descriptions are blank where the user may not see them.
        /// </summary>
        public List<SupplyUsageHistory> Log { get; set; } = new List<SupplyUsageHistory>();
    }
}
