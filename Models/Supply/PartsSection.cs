namespace CarCareTracker.Models
{
    public class PartsSection
    {
        public string Tab { get; set; } = string.Empty;
        public int VehicleId { get; set; }
        public string CostInputId { get; set; } = string.Empty;
        public List<SupplyUsageHistory> Parts { get; set; } = new List<SupplyUsageHistory>();
    }
}
