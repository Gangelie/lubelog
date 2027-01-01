namespace CarCareTracker.Models
{
    /// <summary>
    /// Validated changes to the parts of a record. Everything except for the requested supplies originates from the stored record.
    /// </summary>
    public class SupplyChanges
    {
        /// <summary>Reason why the record must not be saved, blank if the changes are valid.</summary>
        public string Error { get; set; } = string.Empty;
        /// <summary>Parts that remain assigned to the record.</summary>
        public List<SupplyUsageHistory> Retained { get; set; } = new List<SupplyUsageHistory>();
        /// <summary>Parts that are returned to the inventory.</summary>
        public List<SupplyUsageHistory> Returned { get; set; } = new List<SupplyUsageHistory>();
    }
}
