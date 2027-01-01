using CarCareTracker.External.Interfaces;
using CarCareTracker.Helper;
using CarCareTracker.Models;

namespace CarCareTracker.Logic
{
    /// <summary>
    /// Every change of a record that also affects the inventory. Both are stored completely or not at all.
    /// Errors are returned as untranslated messages, blank if successful. Callers must have checked access to the vehicle of the record.
    /// </summary>
    public interface IInventoryLogic
    {
        /// <param name="record">Its parts are replaced with the ones of the stored record before the changes are applied.</param>
        /// <param name="prepare">Called once the changes are known to be valid, right before the record is stored.</param>
        string SaveRecord<T>(int userId, T record, SupplyChanges changes, Action? prepare = null) where T : class, IInventoryRecord;
        /// <summary>Returns all parts to the inventory and deletes the record.</summary>
        string DeleteRecord<T>(int userId, int recordId, string description) where T : class, IInventoryRecord;
        /// <summary>Marks the plan as completed and adds the record created from it.</summary>
        bool CompletePlan(PlanRecord plan, GenericRecord? newRecord);
        /// <summary>Replaces a record with one of another type.</summary>
        bool MoveRecord(GenericRecord source, GenericRecord destination);
        /// <summary>Parts whose supply was deleted, they can not be returned to the inventory.</summary>
        HashSet<int> GetMissingSupplies(IEnumerable<SupplyUsageHistory> parts);
    }
    public class InventoryLogic : IInventoryLogic
    {
        public const string NoAccessMessage = "This record contains a part from the inventory of a vehicle you can not edit";
        private readonly IInventoryDataAccess _inventoryDataAccess;
        private readonly ISupplyRecordDataAccess _supplyRecordDataAccess;
        private readonly IUserLogic _userLogic;
        private readonly IConfigHelper _config;
        private readonly ILogger<InventoryLogic> _logger;
        public InventoryLogic(IInventoryDataAccess inventoryDataAccess, ISupplyRecordDataAccess supplyRecordDataAccess, IUserLogic userLogic, IConfigHelper config, ILogger<InventoryLogic> logger)
        {
            _inventoryDataAccess = inventoryDataAccess;
            _supplyRecordDataAccess = supplyRecordDataAccess;
            _userLogic = userLogic;
            _config = config;
            _logger = logger;
        }
        private string Execute(Func<IInventoryTransaction, string> action)
        {
            string error = string.Empty;
            bool saved = _inventoryDataAccess.Execute(transaction =>
            {
                error = action(transaction);
                return error == string.Empty;
            });
            return saved || error != string.Empty ? error : StaticHelper.GenericErrorMessage;
        }
        public string SaveRecord<T>(int userId, T record, SupplyChanges changes, Action? prepare = null) where T : class, IInventoryRecord
        {
            return Execute(transaction =>
            {
                //parts are always taken from the stored record, the client only chooses which of them are returned.
                record.RequisitionHistory = new List<SupplyUsageHistory>();
                if (record.Id != default)
                {
                    var storedRecord = transaction.Get<T>(record.Id);
                    if (storedRecord == null)
                    {
                        return "This record does not exist anymore";
                    }
                    if (storedRecord.VehicleId != record.VehicleId)
                    {
                        return "Access Denied";
                    }
                    record.RequisitionHistory.AddRange(storedRecord.RequisitionHistory);
                    if (storedRecord is PlanRecord { Progress: PlanProgress.Done } && record is PlanRecord plan && storedRecord.RequisitionHistory.Any())
                    {
                        //parts belong to the record that was created when the plan was completed.
                        if (changes.Returned.Any() || changes.Requested.Any())
                        {
                            return "This plan is completed, its parts can only be changed in the record created from it";
                        }
                        plan.Progress = PlanProgress.Done;
                    }
                }
                if (HasOutdatedParts(record.RequisitionHistory, changes))
                {
                    return "A returned part is not assigned to this record anymore. Please reload the page";
                }
                var returnedParts = new List<SupplyUsageHistory>();
                foreach (SupplyUsageHistory returnedPart in changes.Returned)
                {
                    //every stored part can only be matched once.
                    var storedPart = record.RequisitionHistory.FirstOrDefault(x => x.Id != default && GetKey(x) == GetKey(returnedPart));
                    if (storedPart == null)
                    {
                        return "A returned part is not assigned to this record anymore. Please reload the page";
                    }
                    record.RequisitionHistory.Remove(storedPart);
                    returnedParts.Add(storedPart);
                }
                var error = RequisitionSupplies(transaction, userId, record, changes);
                if (error == string.Empty)
                {
                    error = RestoreSupplies(transaction, userId, record, returnedParts, changes.Description, true);
                }
                if (error == string.Empty)
                {
                    prepare?.Invoke();
                    transaction.Save(record);
                }
                return error;
            });
        }
        public string DeleteRecord<T>(int userId, int recordId, string description) where T : class, IInventoryRecord
        {
            return Execute(transaction =>
            {
                var storedRecord = transaction.Get<T>(recordId);
                if (storedRecord == null)
                {
                    return "This record does not exist anymore";
                }
                //parts of a completed plan belong to the record created from it.
                if (storedRecord is not PlanRecord { Progress: PlanProgress.Done })
                {
                    var error = RestoreSupplies(transaction, userId, storedRecord, storedRecord.RequisitionHistory, description, false);
                    if (error != string.Empty)
                    {
                        return error;
                    }
                }
                transaction.Delete<T>(recordId);
                return string.Empty;
            });
        }
        public bool CompletePlan(PlanRecord plan, GenericRecord? newRecord)
        {
            return _inventoryDataAccess.Execute(transaction =>
            {
                transaction.Save(plan);
                if (newRecord != null)
                {
                    SaveGenericRecord(transaction, newRecord);
                }
                return true;
            });
        }
        public bool MoveRecord(GenericRecord source, GenericRecord destination)
        {
            return _inventoryDataAccess.Execute(transaction =>
            {
                SaveGenericRecord(transaction, destination);
                switch (source)
                {
                    case ServiceRecord:
                        transaction.Delete<ServiceRecord>(source.Id);
                        return true;
                    case CollisionRecord:
                        transaction.Delete<CollisionRecord>(source.Id);
                        return true;
                    case UpgradeRecord:
                        transaction.Delete<UpgradeRecord>(source.Id);
                        return true;
                }
                return false;
            });
        }
        public HashSet<int> GetMissingSupplies(IEnumerable<SupplyUsageHistory> parts)
        {
            return parts.Select(x => x.Id).Where(x => x != default).Distinct().Where(x => (_supplyRecordDataAccess.GetSupplyRecordById(x)?.Id ?? default) == default).ToHashSet();
        }
        private static void SaveGenericRecord(IInventoryTransaction transaction, GenericRecord record)
        {
            switch (record)
            {
                case ServiceRecord serviceRecord:
                    transaction.Save(serviceRecord);
                    break;
                case CollisionRecord repairRecord:
                    transaction.Save(repairRecord);
                    break;
                case UpgradeRecord upgradeRecord:
                    transaction.Save(upgradeRecord);
                    break;
                default:
                    throw new ArgumentException($"{record.GetType().Name} is not supported");
            }
        }
        private static (string, int, decimal, decimal) GetKey(SupplyUsageHistory part) => (part.UsageId ?? string.Empty, part.Id, part.Quantity, part.Cost);
        /// <summary>
        /// Identical entries without an usage id can only be told apart by their number. If the client does not know the current number,
        /// the request was sent before and would return another entry than intended.
        /// </summary>
        private static bool HasOutdatedParts(List<SupplyUsageHistory> storedParts, SupplyChanges changes)
        {
            return changes.Returned.Where(x => string.IsNullOrEmpty(x.UsageId)).Select(GetKey).Distinct()
                .Any(key => storedParts.Count(x => GetKey(x) == key) != changes.Returned.Concat(changes.Retained).Count(x => GetKey(x) == key));
        }
        /// <summary>
        /// Applies to everything that changes the stock: shop supplies are shared by all users, access to the vehicle of the record was already checked
        /// by the caller for the requested operation, and supplies of any other vehicle require the permission to edit that vehicle.
        /// </summary>
        private bool CanUseSupply(int userId, IInventoryRecord record, SupplyRecord supply)
        {
            return supply.VehicleId == default || supply.VehicleId == record.VehicleId || _userLogic.UserCanEditVehicle(userId, supply.VehicleId, HouseholdPermission.Edit);
        }
        private string RequisitionSupplies(IInventoryTransaction transaction, int userId, IInventoryRecord record, SupplyChanges changes)
        {
            foreach (SupplyUsage requestedSupply in changes.Requested)
            {
                var supply = transaction.Get<SupplyRecord>(requestedSupply.SupplyId);
                if (supply == null)
                {
                    return "A selected supply does not exist anymore";
                }
                if (!CanUseSupply(userId, record, supply) || (supply.VehicleId == default && !_config.GetServerEnableShopSupplies()))
                {
                    return "Access Denied";
                }
                if (requestedSupply.Quantity <= 0 || requestedSupply.Quantity > supply.Quantity)
                {
                    return "The selected quantity of a supply is not available";
                }
                var usageId = Guid.NewGuid().ToString("N");
                var cost = requestedSupply.Quantity * (supply.Cost / supply.Quantity);
                supply.Quantity -= requestedSupply.Quantity;
                //ensure that it always has a max of 3 decimal places.
                supply.Cost = decimal.Round(supply.Cost - cost, 3);
                supply.RequisitionHistory.Add(new SupplyUsageHistory
                {
                    Id = supply.Id,
                    UsageId = usageId,
                    Date = changes.Date,
                    Description = changes.Description,
                    Quantity = requestedSupply.Quantity,
                    Cost = cost
                });
                transaction.Save(supply);
                record.RequisitionHistory.Add(new SupplyUsageHistory
                {
                    Id = supply.Id,
                    UsageId = usageId,
                    Date = changes.Date,
                    Description = supply.Description,
                    PartNumber = supply.PartNumber,
                    PartSupplier = string.IsNullOrWhiteSpace(supply.PartSupplier) ? null : supply.PartSupplier, //keep supplier in case the supply is deleted later.
                    Quantity = requestedSupply.Quantity,
                    Cost = cost
                });
                if (changes.CopyAttachments)
                {
                    record.Files.AddRange(supply.Files);
                }
            }
            return string.Empty;
        }
        /// <param name="retainsRecord">The record would lose the part without it being in the inventory again.
        /// If the record itself is deleted there is nothing left to return such a part from.</param>
        private string RestoreSupplies(IInventoryTransaction transaction, int userId, IInventoryRecord record, List<SupplyUsageHistory> parts, string description, bool retainsRecord)
        {
            //older entries are not linked to a supply.
            foreach (SupplyUsageHistory part in parts.Where(x => x.Id != default))
            {
                var supply = transaction.Get<SupplyRecord>(part.Id);
                if (supply == null)
                {
                    if (retainsRecord)
                    {
                        return "The supply of a returned part does not exist anymore. The part remains assigned to this record. Please reload the page";
                    }
                    _logger.LogWarning($"Unable to find supply with id {part.Id}");
                    continue;
                }
                if (!CanUseSupply(userId, record, supply))
                {
                    return NoAccessMessage;
                }
                supply.Quantity += part.Quantity;
                supply.Cost += part.Cost;
                supply.RequisitionHistory.Add(new SupplyUsageHistory
                {
                    Id = part.Id,
                    UsageId = part.UsageId,
                    Date = DateTime.Now.Date,
                    Description = $"{PartsHelper.RestoredPrefix}{description}",
                    Quantity = part.Quantity,
                    Cost = part.Cost
                });
                transaction.Save(supply);
            }
            return string.Empty;
        }
    }
}
