namespace CarCareTracker.Models
{
    /// <summary>
    /// Records that are stored together with the inventory: supplies and everything they can be assigned to.
    /// </summary>
    public interface IInventoryRecord
    {
        int Id { get; set; }
        int VehicleId { get; set; }
        List<UploadedFiles> Files { get; set; }
        List<SupplyUsageHistory> RequisitionHistory { get; set; }
    }
}
