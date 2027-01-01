namespace CarCareTracker.Models
{
    /// <summary>
    /// Every record that can consume supplies or report an odometer reading, for a set of vehicles.
    /// </summary>
    public class PartsUsageRecords
    {
        public List<ServiceRecord> ServiceRecords { get; set; } = new List<ServiceRecord>();
        public List<CollisionRecord> CollisionRecords { get; set; } = new List<CollisionRecord>();
        public List<UpgradeRecord> UpgradeRecords { get; set; } = new List<UpgradeRecord>();
        public List<GasRecord> GasRecords { get; set; } = new List<GasRecord>();
        public List<PlanRecord> PlanRecords { get; set; } = new List<PlanRecord>();
        public List<OdometerRecord> OdometerRecords { get; set; } = new List<OdometerRecord>();
    }
}
