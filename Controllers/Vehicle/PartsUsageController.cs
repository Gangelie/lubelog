using CarCareTracker.Filter;
using CarCareTracker.Helper;
using CarCareTracker.Models;
using Microsoft.AspNetCore.Mvc;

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
        /// <summary>
        /// Every usage in a vehicle, or every usage of shop supplies in the user's vehicles if the vehicle id is zero.
        /// </summary>
        [TypeFilter(typeof(CollaboratorFilter), Arguments = new object[] { false, true, HouseholdPermission.View })]
        [HttpPost]
        public IActionResult ExportPartsUsageToCsv(int vehicleId, CSVExportParameter exportParameters)
        {
            if (vehicleId == default && !_config.GetServerEnableShopSupplies())
            {
                return Json(OperationResponse.Failed("Access Denied"));
            }
            var usages = GetPartUsages(vehicleId);
            var supplies = _partsUsageLogic.GetAvailableSupplies(vehicleId);
            //must be determined before filtering, original quantities depend on all usages.
            var histories = GetSupplyHistories(supplies.Values, usages);
            if (vehicleId == default)
            {
                usages.RemoveAll(x => !supplies.ContainsKey(x.SupplyId));
            }
            if (exportParameters.Tags.Any())
            {
                bool include = exportParameters.TagFilter == TagFilter.IncludeOnly;
                usages.RemoveAll(x => x.RecordTags.Any(y => exportParameters.Tags.Contains(y)) != include);
            }
            if (exportParameters.FilterByDateRange && DateTime.TryParse(exportParameters.StartDate, out DateTime startDate) && DateTime.TryParse(exportParameters.EndDate, out DateTime endDate) && endDate.Date >= startDate.Date)
            {
                usages.RemoveAll(x => x.UsageDate.Date > endDate.Date || x.UsageDate.Date < startDate.Date);
            }
            if (!usages.Any())
            {
                return Json(OperationResponse.Failed("No Records"));
            }
            var uploadPath = Path.Combine(_webEnv.ContentRootPath, "data", "temp/");
            if (!Directory.Exists(uploadPath))
            {
                Directory.CreateDirectory(uploadPath);
            }
            var fileNameToExport = $"temp/{Guid.NewGuid()}.csv";
            PartsCsvHelper.WritePartsUsage(_fileHelper.GetFullFilePath(fileNameToExport, false), usages, supplies, histories, _config.GetUserConfig(User).UseMPG);
            return Json($"/{fileNameToExport}");
        }
        private OperationResponse ImportSupplies(int vehicleId, List<SupplyRecord> supplies, List<string> supplyIds)
        {
            var userLanguage = _config.GetUserConfig(User).UserLanguage;
            var existingSupplies = _supplyRecordDataAccess.GetSupplyRecordsByVehicleId(vehicleId);
            var report = new List<OperationResponse>();
            int imported = 0, skipped = 0, conflicts = 0, failed = 0;
            for (int i = 0; i < supplies.Count; i++)
            {
                var supply = supplies[i];
                var action = SupplyImportHelper.GetAction(supply, supplyIds[i], existingSupplies);
                //first record follows the header.
                string GetMessage(string text) => $"{_translator.Translate(userLanguage, "Row")} {i + 2} ({PartsHelper.GetPartLabel(supply.PartNumber, supply.Description)}): {_translator.Translate(userLanguage, text)}";
                switch (action)
                {
                    case SupplyImportAction.Duplicate:
                        skipped++;
                        report.Add(OperationResponse.Failed(GetMessage("Skipped, this supply already exists")));
                        continue;
                    case SupplyImportAction.Conflict:
                        conflicts++;
                        report.Add(OperationResponse.Failed(GetMessage("Conflict, not imported because a similar supply exists. Clear the SupplyId in this row to import it anyway")));
                        continue;
                }
                if (!TrySaveSupply(supply))
                {
                    failed++;
                    report.Add(OperationResponse.Failed(GetMessage("Not imported, the supply could not be saved")));
                    continue;
                }
                imported++;
                if (action == SupplyImportAction.ImportIdInUse)
                {
                    report.Add(OperationResponse.Succeed(GetMessage("Imported with a new id, the SupplyId belongs to a different supply")));
                }
            }
            if (!report.Any())
            {
                return OperationResponse.Succeed($"{imported} Records Imported");
            }
            var summary = $"{_translator.Translate(userLanguage, "Imported")}: {imported}, {_translator.Translate(userLanguage, "Skipped")}: {skipped}, {_translator.Translate(userLanguage, "Conflicts")}: {conflicts}";
            return failed == 0 ? OperationResponse.Succeed(summary, report) : OperationResponse.Failed($"{summary}, {_translator.Translate(userLanguage, "Failed")}: {failed}", report);
        }
        //the remaining rows are imported even if the database rejects one.
        private bool TrySaveSupply(SupplyRecord supply)
        {
            try
            {
                return _supplyRecordDataAccess.SaveSupplyRecordToVehicle(supply);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error importing supply");
                return false;
            }
        }
    }
}
