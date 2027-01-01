using CarCareTracker.External.Interfaces;
using CarCareTracker.Helper;
using CarCareTracker.Models;

namespace CarCareTracker.Logic
{
    public interface IPartsUsageLogic
    {
        /// <summary>
        /// All usages in the given vehicles, newest first. Callers must only pass vehicles the user may access.
        /// </summary>
        List<PartUsage> GetUsages(List<Vehicle> vehicles);
        /// <summary>
        /// Supplies a vehicle can draw from, by id: its own plus shop supplies if enabled.
        /// </summary>
        Dictionary<int, SupplyRecord> GetAvailableSupplies(int vehicleId);
        Dictionary<int, SupplyHistory> GetSupplyHistories(IEnumerable<SupplyRecord> supplies, List<PartUsage> usages, bool showShopSupplyLog);
    }
    /// <summary>
    /// Resolves where supplies were used. Only reads existing data.
    /// </summary>
    public class PartsUsageLogic : IPartsUsageLogic
    {
        //quantities stored by older versions were rounded to two decimals when a record was edited.
        private const decimal QuantityTolerance = 0.01M;
        private readonly IPartsUsageDataAccess _partsUsageDataAccess;
        private readonly ISupplyRecordDataAccess _supplyRecordDataAccess;
        private readonly IConfigHelper _config;
        public PartsUsageLogic(IPartsUsageDataAccess partsUsageDataAccess, ISupplyRecordDataAccess supplyRecordDataAccess, IConfigHelper config)
        {
            _partsUsageDataAccess = partsUsageDataAccess;
            _supplyRecordDataAccess = supplyRecordDataAccess;
            _config = config;
        }
        public List<PartUsage> GetUsages(List<Vehicle> vehicles)
        {
            var records = _partsUsageDataAccess.GetRecordsByVehicleIds(vehicles.Select(x => x.Id).ToList());
            var latestReadings = GetLatestReadings(records);
            var vehiclesById = vehicles.ToDictionary(x => x.Id);
            var usages = new List<PartUsage>();
            void AddUsages(ImportMode recordType, int recordId, int vehicleId, DateTime date, int mileage, string description, string notes, List<string> tags, List<SupplyUsageHistory> parts)
            {
                if (!vehiclesById.TryGetValue(vehicleId, out Vehicle? vehicle))
                {
                    return;
                }
                foreach (SupplyUsageHistory part in parts)
                {
                    usages.Add(new PartUsage
                    {
                        SupplyId = part.Id,
                        VehicleId = vehicleId,
                        VehicleName = $"{vehicle.Year} {vehicle.Make} {vehicle.Model} (#{StaticHelper.GetVehicleIdentifier(vehicle)})",
                        UseHours = vehicle.UseHours,
                        RecordType = recordType,
                        RecordId = recordId,
                        RecordDescription = description ?? string.Empty,
                        RecordNotes = notes ?? string.Empty,
                        RecordTags = tags,
                        UsageDate = date,
                        Odometer = mileage > 0 ? mileage : null,
                        DistanceSinceInstallation = GetDistance(date, mileage, latestReadings.GetValueOrDefault(vehicleId)),
                        PartNumber = part.PartNumber ?? string.Empty,
                        PartDescription = part.Description ?? string.Empty,
                        PartSupplier = part.PartSupplier ?? string.Empty,
                        Quantity = part.Quantity,
                        Cost = part.Cost
                    });
                }
            }
            records.ServiceRecords.ForEach(x => AddUsages(ImportMode.ServiceRecord, x.Id, x.VehicleId, x.Date, x.Mileage, x.Description, x.Notes, x.Tags, x.RequisitionHistory));
            records.CollisionRecords.ForEach(x => AddUsages(ImportMode.RepairRecord, x.Id, x.VehicleId, x.Date, x.Mileage, x.Description, x.Notes, x.Tags, x.RequisitionHistory));
            records.UpgradeRecords.ForEach(x => AddUsages(ImportMode.UpgradeRecord, x.Id, x.VehicleId, x.Date, x.Mileage, x.Description, x.Notes, x.Tags, x.RequisitionHistory));
            //fuel records have no description, use the same one that is written to the supply.
            records.GasRecords.ForEach(x => AddUsages(ImportMode.GasRecord, x.Id, x.VehicleId, x.Date, x.Mileage, $"Fuel Record {x.Date.ToShortDateString()}", x.Notes, x.Tags, x.RequisitionHistory));
            //completed plans were converted into one of the records above and share its parts.
            records.PlanRecords.Where(x => x.Progress != PlanProgress.Done).ToList()
                .ForEach(x => AddUsages(ImportMode.PlanRecord, x.Id, x.VehicleId, x.DateCreated, 0, x.Description, x.Notes, new List<string>(), x.RequisitionHistory));
            return usages.OrderByDescending(x => x.UsageDate).ThenByDescending(x => x.RecordId).ToList();
        }
        public Dictionary<int, SupplyRecord> GetAvailableSupplies(int vehicleId)
        {
            var supplies = _supplyRecordDataAccess.GetSupplyRecordsByVehicleId(vehicleId);
            if (vehicleId != default && _config.GetServerEnableShopSupplies())
            {
                supplies.AddRange(_supplyRecordDataAccess.GetSupplyRecordsByVehicleId(0));
            }
            return supplies.ToDictionary(x => x.Id);
        }
        public Dictionary<int, SupplyHistory> GetSupplyHistories(IEnumerable<SupplyRecord> supplies, List<PartUsage> usages, bool showShopSupplyLog)
        {
            var usagesBySupply = usages.Where(x => x.SupplyId != default).ToLookup(x => x.SupplyId);
            return supplies.ToDictionary(x => x.Id, x => GetSupplyHistory(x, usagesBySupply[x.Id], showShopSupplyLog));
        }
        private static SupplyHistory GetSupplyHistory(SupplyRecord supply, IEnumerable<PartUsage> usages, bool showShopSupplyLog)
        {
            var result = new SupplyHistory
            {
                SupplyId = supply.Id,
                RemainingQuantity = supply.Quantity,
                RemainingCost = supply.Cost,
                Usages = usages.ToList()
            };
            var visibleQuantity = result.Usages.Sum(x => x.Quantity);
            if (supply.RequisitionHistory.Any())
            {
                //the supply's own log is authoritative, it also covers records that were deleted or are not visible to the user.
                result.UsedQuantity = supply.RequisitionHistory.Sum(x => IsReturn(x) ? -x.Quantity : x.Quantity);
                result.UsedCost = supply.RequisitionHistory.Sum(x => IsReturn(x) ? -x.Cost : x.Cost);
            }
            else
            {
                result.UsedQuantity = visibleQuantity;
                result.UsedCost = result.Usages.Sum(x => x.Cost);
            }
            var unresolvedQuantity = result.UsedQuantity - visibleQuantity;
            result.UnresolvedQuantity = unresolvedQuantity > QuantityTolerance ? unresolvedQuantity : 0;
            bool hasUsage = supply.RequisitionHistory.Any() || result.Usages.Any();
            var originalQuantity = supply.Quantity + result.UsedQuantity;
            if (originalQuantity > 0)
            {
                result.PurchaseBasis = hasUsage ? PurchaseValueBasis.Calculated : PurchaseValueBasis.Recorded;
                result.OriginalQuantity = originalQuantity;
                //inventory cost is kept with three decimals, anything beyond that is a rounding remainder.
                result.OriginalCost = hasUsage ? decimal.Round(supply.Cost + result.UsedCost, 3) : supply.Cost;
            }
            bool showDescriptions = supply.VehicleId != default || showShopSupplyLog;
            result.Log = supply.RequisitionHistory.Select(x => new SupplyUsageHistory
            {
                Date = x.Date,
                Description = showDescriptions ? x.Description : string.Empty,
                //returns are shown as negative usage.
                Quantity = IsReturn(x) ? -x.Quantity : x.Quantity,
                Cost = IsReturn(x) ? -x.Cost : x.Cost
            }).ToList();
            return result;
        }
        private static bool IsReturn(SupplyUsageHistory entry)
        {
            return entry.Description != null && entry.Description.StartsWith(PartsHelper.RestoredPrefix, StringComparison.Ordinal);
        }
        private static Dictionary<int, (DateTime Date, int Mileage)> GetLatestReadings(PartsUsageRecords records)
        {
            //the most recent reading is used instead of the highest so that odometer corrections are respected.
            var tomorrow = DateTime.Now.Date.AddDays(1);
            return records.ServiceRecords.Select(x => (x.VehicleId, x.Date, x.Mileage))
                .Concat(records.CollisionRecords.Select(x => (x.VehicleId, x.Date, x.Mileage)))
                .Concat(records.UpgradeRecords.Select(x => (x.VehicleId, x.Date, x.Mileage)))
                .Concat(records.GasRecords.Select(x => (x.VehicleId, x.Date, x.Mileage)))
                .Concat(records.OdometerRecords.Select(x => (x.VehicleId, x.Date, x.Mileage)))
                .Where(x => x.Mileage > 0 && x.Date < tomorrow)
                .GroupBy(x => x.VehicleId)
                .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.Date.Date).ThenByDescending(y => y.Mileage).Select(y => (y.Date, y.Mileage)).First());
        }
        private static int? GetDistance(DateTime installationDate, int installationMileage, (DateTime Date, int Mileage) latestReading)
        {
            if (installationMileage <= 0 || latestReading.Mileage < installationMileage || latestReading.Date.Date < installationDate.Date)
            {
                return null;
            }
            return latestReading.Mileage - installationMileage;
        }
    }
}
