namespace CarCareTracker.Models
{
    public class SupplyRequisitionHistory
    {
        public string CostInputId { get; set; } = string.Empty;
        /// <summary>Parts can't be returned, e.g. in completed plans.</summary>
        public bool ReadOnly { get; set; } = false;
        public List<SupplyUsageHistory> RequisitionHistory { get; set; } = new List<SupplyUsageHistory>();
    }
}
