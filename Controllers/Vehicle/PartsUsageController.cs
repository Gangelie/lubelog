using CarCareTracker.Helper;
using CarCareTracker.Models;

namespace CarCareTracker.Controllers
{
    public partial class VehicleController
    {
        private List<Vehicle> GetAccessibleVehicles()
        {
            var vehicles = _dataAccess.GetVehicles();
            if (!User.IsInRole(nameof(UserData.IsRootUser)))
            {
                vehicles = _userLogic.FilterUserVehicles(vehicles, GetUserID());
            }
            return vehicles;
        }
        /// <summary>
        /// Usages relevant to a supply tab: shop supplies(0) can be used by every vehicle, all others only by their own.
        /// Callers must have checked access to the vehicle.
        /// </summary>
        private List<PartUsage> GetPartUsages(int vehicleId)
        {
            var vehicles = vehicleId == default ? GetAccessibleVehicles() : new List<Vehicle> { _dataAccess.GetVehicleById(vehicleId) };
            return _partsUsageLogic.GetUsages(vehicles);
        }
        private Dictionary<int, SupplyHistory> GetSupplyHistories(IEnumerable<SupplyRecord> supplies, List<PartUsage> usages)
        {
            //descriptions in the log of shop supplies may originate from vehicles the user has no access to.
            return _partsUsageLogic.GetSupplyHistories(supplies, usages, User.IsInRole(nameof(UserData.IsRootUser)));
        }
    }
}
