using CarCareTracker.Filter;
using CarCareTracker.Helper;
using CarCareTracker.Models;
using Microsoft.AspNetCore.Mvc;

namespace CarCareTracker.Controllers
{
    public partial class VehicleController
    {
        private List<SupplyAvailability> CheckSupplyRecordsAvailability(List<SupplyUsage> supplyUsage)
        {
            //returns empty string if all supplies are available
            var result = new List<SupplyAvailability>();
            foreach (SupplyUsage supply in supplyUsage)
            {
                //get supply record.
                var supplyData = _supplyRecordDataAccess.GetSupplyRecordById(supply.SupplyId);
                if (supplyData == null)
                {
                    result.Add(new SupplyAvailability { Missing = true });
                }
                else
                {
                    result.Add(new SupplyAvailability { Missing = false, Description = supplyData.Description, Required = supply.Quantity, InStock = supplyData.Quantity });
                }
            }
            return result;
        }
        private List<UploadedFiles> GetSuppliesAttachments(List<SupplyUsage> supplyUsage)
        {
            List<UploadedFiles> results = new List<UploadedFiles>();
            foreach (SupplyUsage supply in supplyUsage)
            {
                var result = _supplyRecordDataAccess.GetSupplyRecordById(supply.SupplyId);
                results.AddRange(result.Files);
            }
            return results;
        }
        /// <summary>
        /// Checks requested supplies and returned parts of a record before anything is changed.
        /// The client only chooses which stored parts are returned, it can neither add to nor modify them.
        /// </summary>
        /// <param name="recordId">Id sent by the client, zero for new records.</param>
        /// <param name="vehicleId">Vehicle sent by the client, permissions for it have to be checked by the caller.</param>
        private SupplyChanges GetSupplyChanges(int recordId, int vehicleId, int storedRecordId, int storedVehicleId, List<SupplyUsageHistory>? storedParts, List<SupplyUsageHistory> returnedParts, List<SupplyUsage> requestedSupplies)
        {
            SupplyChanges Failed(string message) => new SupplyChanges { Error = _translator.Translate(_config.GetUserConfig(User).UserLanguage, message) };
            var result = new SupplyChanges();
            if (recordId != default)
            {
                if (storedRecordId != recordId)
                {
                    return Failed("This record does not exist anymore");
                }
                if (storedVehicleId != vehicleId)
                {
                    return Failed("Access Denied");
                }
                result.Retained.AddRange(storedParts ?? new List<SupplyUsageHistory>());
            }
            foreach (SupplyUsageHistory returnedPart in returnedParts)
            {
                //every stored part can only be matched once.
                var storedPart = result.Retained.FirstOrDefault(x => x.Id != default && x.Id == returnedPart.Id && x.Quantity == returnedPart.Quantity && x.Cost == returnedPart.Cost);
                if (storedPart == null)
                {
                    return Failed("A returned part is not assigned to this record anymore. Please reload the record");
                }
                var supply = _supplyRecordDataAccess.GetSupplyRecordById(storedPart.Id);
                if (supply != null && supply.Id != default && !CanUseSupply(supply))
                {
                    return Failed("Access Denied");
                }
                result.Retained.Remove(storedPart);
                result.Returned.Add(storedPart);
            }
            foreach (var requestedSupply in requestedSupplies.GroupBy(x => x.SupplyId))
            {
                var supply = _supplyRecordDataAccess.GetSupplyRecordById(requestedSupply.Key);
                if (supply == null || supply.Id == default)
                {
                    return Failed("A selected supply does not exist anymore");
                }
                if (!CanUseSupply(supply) || (supply.VehicleId == default && !_config.GetServerEnableShopSupplies()))
                {
                    return Failed("Access Denied");
                }
                if (requestedSupply.Any(x => x.Quantity <= 0) || requestedSupply.Sum(x => x.Quantity) > supply.Quantity)
                {
                    return Failed("The selected quantity of a supply is not available");
                }
            }
            return result;
        }
        //shop supplies are shared by all users.
        private bool CanUseSupply(SupplyRecord supply)
        {
            return supply.VehicleId == default || _userLogic.UserCanEditVehicle(GetUserID(), supply.VehicleId, HouseholdPermission.Edit);
        }
        private List<SupplyUsageHistory> RequisitionSupplyRecordsByUsage(List<SupplyUsage> supplyUsage, DateTime dateRequisitioned, string usageDescription)
        {
            List<SupplyUsageHistory> results = new List<SupplyUsageHistory>();
            foreach (SupplyUsage supply in supplyUsage)
            {
                //get supply record.
                var result = _supplyRecordDataAccess.GetSupplyRecordById(supply.SupplyId);
                //security check
                if (result.VehicleId != default && !_userLogic.UserCanEditVehicle(GetUserID(), result.VehicleId, HouseholdPermission.Edit))
                {
                    return results;
                }
                var unitCost = (result.Quantity != 0) ? result.Cost / result.Quantity : 0;
                //deduct quantity used.
                result.Quantity -= supply.Quantity;
                //deduct cost.
                result.Cost -= (supply.Quantity * unitCost);
                //check decimal places to ensure that it always has a max of 3 decimal places.
                var roundedDecimal = decimal.Round(result.Cost, 3);
                if (roundedDecimal != result.Cost)
                {
                    //Too many decimals
                    result.Cost = roundedDecimal;
                }
                //create new requisitionrrecord
                var requisitionRecord = new SupplyUsageHistory
                {
                    Id = supply.SupplyId,
                    Date = dateRequisitioned,
                    Description = usageDescription,
                    Quantity = supply.Quantity,
                    Cost = (supply.Quantity * unitCost)
                };
                result.RequisitionHistory.Add(requisitionRecord);
                //save
                _supplyRecordDataAccess.SaveSupplyRecordToVehicle(result);
                requisitionRecord.Description = result.Description; //change the name of the description for plan/service/repair/upgrade records
                requisitionRecord.PartNumber = result.PartNumber; //populate part number if not displayed in supplies modal.
                requisitionRecord.PartSupplier = string.IsNullOrWhiteSpace(result.PartSupplier) ? null : result.PartSupplier; //keep supplier in case the supply is deleted later.
                results.Add(requisitionRecord);
            }
            return results;
        }
        
        [TypeFilter(typeof(CollaboratorFilter))]
        [HttpGet]
        public IActionResult GetSupplyRecordsByVehicleId(int vehicleId)
        {
            var result = _supplyRecordDataAccess.GetSupplyRecordsByVehicleId(vehicleId);
            bool _useDescending = _config.GetUserConfig(User).UseDescending;
            if (_useDescending)
            {
                result = result.OrderByDescending(x => x.Date).ToList();
            }
            else
            {
                result = result.OrderBy(x => x.Date).ToList();
            }
            ViewData["SupplyHistories"] = GetSupplyHistories(result, GetPartUsages(vehicleId));
            return PartialView("Supply/_SupplyRecords", result);
        }
        [HttpGet]
        public IActionResult GetSupplyRecordsForPlanRecordTemplate(int planRecordTemplateId)
        {
            var viewModel = new SupplyUsageViewModel();
            var planRecordTemplate = _planRecordTemplateDataAccess.GetPlanRecordTemplateById(planRecordTemplateId);
            if (planRecordTemplate != default && planRecordTemplate.VehicleId != default)
            {
                if (!_userLogic.UserCanEditVehicle(GetUserID(), planRecordTemplate.VehicleId, HouseholdPermission.View))
                {
                    return Json(OperationResponse.Failed("Access Denied"));
                }
                var supplies = _supplyRecordDataAccess.GetSupplyRecordsByVehicleId(planRecordTemplate.VehicleId);
                if (_config.GetServerEnableShopSupplies())
                {
                    supplies.AddRange(_supplyRecordDataAccess.GetSupplyRecordsByVehicleId(0)); // add shop supplies
                }
                supplies.RemoveAll(x => x.Quantity <= 0);
                bool _useDescending = _config.GetUserConfig(User).UseDescending;
                if (_useDescending)
                {
                    supplies = supplies.OrderByDescending(x => x.Date).ToList();
                }
                else
                {
                    supplies = supplies.OrderBy(x => x.Date).ToList();
                }
                viewModel.Supplies = supplies;
                viewModel.Usage = planRecordTemplate.Supplies;
            }
            return PartialView("Supply/_SupplyUsage", viewModel);
        }
        [TypeFilter(typeof(CollaboratorFilter))]
        [HttpGet]
        public IActionResult GetSupplyRecordsForRecordsByVehicleId(int vehicleId)
        {
            var result = _supplyRecordDataAccess.GetSupplyRecordsByVehicleId(vehicleId);
            if (_config.GetServerEnableShopSupplies())
            {
                result.AddRange(_supplyRecordDataAccess.GetSupplyRecordsByVehicleId(0)); // add shop supplies
            }
            result.RemoveAll(x => x.Quantity <= 0);
            bool _useDescending = _config.GetUserConfig(User).UseDescending;
            if (_useDescending)
            {
                result = result.OrderByDescending(x => x.Date).ToList();
            }
            else
            {
                result = result.OrderBy(x => x.Date).ToList();
            }
            var viewModel = new SupplyUsageViewModel
            {
                Supplies = result
            };
            return PartialView("Supply/_SupplyUsage", viewModel);
        }
        [HttpPost]
        [InventoryLockFilter]
        public IActionResult SaveSupplyRecordToVehicleId(SupplyRecordInput supplyRecord)
        {
            if (supplyRecord.VehicleId != default)
            {
                //security check only if not editing shop supply.
                if (!_userLogic.UserCanEditVehicle(GetUserID(), supplyRecord.VehicleId, HouseholdPermission.Edit))
                {
                    return Json(OperationResponse.Failed("Access Denied"));
                }
            }
            else if (!_config.GetServerEnableShopSupplies())
            {
                return Json(OperationResponse.Failed("Access Denied"));
            }
            //requisition history is immutable when edited through the supply, always retain what is stored.
            supplyRecord.RequisitionHistory = new List<SupplyUsageHistory>();
            if (supplyRecord.Id != default)
            {
                var existingRecord = _supplyRecordDataAccess.GetSupplyRecordById(supplyRecord.Id);
                if (existingRecord != null && existingRecord.Id != default)
                {
                    bool canEditExisting = existingRecord.VehicleId != default ? _userLogic.UserCanEditVehicle(GetUserID(), existingRecord.VehicleId, HouseholdPermission.Edit) : _config.GetServerEnableShopSupplies();
                    if (!canEditExisting)
                    {
                        return Json(OperationResponse.Failed("Access Denied"));
                    }
                    supplyRecord.RequisitionHistory = existingRecord.RequisitionHistory;
                }
            }
            //move files from temp.
            supplyRecord.Files = supplyRecord.Files.Select(x => { return new UploadedFiles { Name = x.Name, Location = _fileHelper.MoveFileFromTemp(x.Location, "documents/") }; }).ToList();
            var result = _supplyRecordDataAccess.SaveSupplyRecordToVehicle(supplyRecord.ToSupplyRecord());
            if (result)
            {
                _eventLogic.PublishEvent(GetUserID(), WebHookPayload.FromSupplyRecord(supplyRecord.ToSupplyRecord(), supplyRecord.Id == default ? "supplyrecord.add" : "supplyrecord.update", User.Identity?.Name ?? string.Empty));
            }
            return Json(OperationResponse.Conditional(result, string.Empty, StaticHelper.GenericErrorMessage));
        }
        [HttpGet]
        public IActionResult GetAddSupplyRecordPartialView()
        {
            return PartialView("Supply/_SupplyRecordModal", new SupplyRecordInput() { ExtraFields = _extraFieldDataAccess.GetExtraFieldsById((int)ImportMode.SupplyRecord).ExtraFields });
        }
        [HttpGet]
        public IActionResult GetSupplyRecordForEditById(int supplyRecordId)
        {
            var result = _supplyRecordDataAccess.GetSupplyRecordById(supplyRecordId);
            if (result.VehicleId != default)
            {
                //security check only if not editing shop supply.
                if (!_userLogic.UserCanEditVehicle(GetUserID(), result.VehicleId, HouseholdPermission.View))
                {
                    return Forbid();
                }
            }
            else if (!_config.GetServerEnableShopSupplies())
            {
                return Forbid();
            }
            //requisition history when viewed through the supply is always immutable and only displayed.
            ViewData["SupplyHistory"] = GetSupplyHistories(new List<SupplyRecord> { result }, GetPartUsages(result.VehicleId))[result.Id];
            //convert to Input object.
            var convertedResult = new SupplyRecordInput
            {
                Id = result.Id,
                Cost = result.Cost,
                Date = result.Date.ToShortDateString(),
                Description = result.Description,
                PartNumber = result.PartNumber,
                Quantity = result.Quantity,
                PartSupplier = result.PartSupplier,
                Notes = result.Notes,
                VehicleId = result.VehicleId,
                Files = result.Files,
                Tags = result.Tags,
                ExtraFields = StaticHelper.AddExtraFields(result.ExtraFields, _extraFieldDataAccess.GetExtraFieldsById((int)ImportMode.SupplyRecord).ExtraFields)
            };
            return PartialView("Supply/_SupplyRecordModal", convertedResult);
        }
        private OperationResponse DeleteSupplyRecordWithChecks(int supplyRecordId)
        {
            var existingRecord = _supplyRecordDataAccess.GetSupplyRecordById(supplyRecordId);
            if (existingRecord.VehicleId != default)
            {
                //security check only if not editing shop supply.
                if (!_userLogic.UserCanEditVehicle(GetUserID(), existingRecord.VehicleId, HouseholdPermission.Delete))
                {
                    return OperationResponse.Failed("Access Denied");
                }
            }
            else if (!_config.GetServerEnableShopSupplies())
            {
                return OperationResponse.Failed("Access Denied");
            }
            var result = _supplyRecordDataAccess.DeleteSupplyRecordById(existingRecord.Id);
            if (result)
            {
                _eventLogic.PublishEvent(GetUserID(), WebHookPayload.FromSupplyRecord(existingRecord, "supplyrecord.delete", User.Identity?.Name ?? string.Empty));
            }
            return OperationResponse.Conditional(result, string.Empty, StaticHelper.GenericErrorMessage);
        }
        [HttpPost]
        [InventoryLockFilter]
        public IActionResult DeleteSupplyRecordById(int supplyRecordId)
        {
            var result = DeleteSupplyRecordWithChecks(supplyRecordId);
            return Json(result);
        }
    }
}
