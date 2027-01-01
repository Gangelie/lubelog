using CarCareTracker.Models;

namespace CarCareTracker.External.Interfaces
{
    /// <summary>
    /// Read-only batch access, one query per record type regardless of the number of vehicles.
    /// </summary>
    public interface IPartsUsageDataAccess
    {
        public PartsUsageRecords GetRecordsByVehicleIds(List<int> vehicleIds);
    }
}
