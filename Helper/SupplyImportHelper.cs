using CarCareTracker.Models;

namespace CarCareTracker.Helper
{
    public enum SupplyImportAction
    {
        /// <summary>New supply.</summary>
        Import = 0,
        /// <summary>New supply, its id belongs to an unrelated supply. Typical for exports from another installation.</summary>
        ImportIdInUse = 1,
        /// <summary>Already exists.</summary>
        Duplicate = 2,
        /// <summary>Might already exist, has to be decided by the user.</summary>
        Conflict = 3
    }
    /// <summary>
    /// Detects supplies that already exist when importing a CSV. Existing supplies are never modified.
    /// </summary>
    public static class SupplyImportHelper
    {
        /// <param name="supplyId">Id in the CSV, blank for files that were not created by the supplies export.</param>
        /// <param name="existingSupplies">Supplies that existed before the import started.</param>
        public static SupplyImportAction GetAction(SupplyRecord supply, string? supplyId, List<SupplyRecord> existingSupplies)
        {
            if (string.IsNullOrWhiteSpace(supplyId))
            {
                //no identity to compare, import like before.
                return SupplyImportAction.Import;
            }
            var sameId = int.TryParse(supplyId, out int parsedId) ? existingSupplies.FirstOrDefault(x => x.Id == parsedId) : null;
            if (sameId != null && IsSamePurchase(sameId, supply))
            {
                return SupplyImportAction.Duplicate;
            }
            //identical purchase under another id, or the same id and the same part with different details.
            if (existingSupplies.Any(x => IsSamePurchase(x, supply)) || (sameId != null && IsSamePart(sameId, supply)))
            {
                return SupplyImportAction.Conflict;
            }
            return sameId != null ? SupplyImportAction.ImportIdInUse : SupplyImportAction.Import;
        }
        //quantity and cost are not compared as they change whenever a supply is used.
        private static bool IsSamePurchase(SupplyRecord first, SupplyRecord second)
        {
            return first.Date.Date == second.Date.Date
                && AreEqual(first.Description, second.Description)
                && AreEqual(first.PartNumber, second.PartNumber)
                && AreEqual(first.PartSupplier, second.PartSupplier);
        }
        private static bool IsSamePart(SupplyRecord first, SupplyRecord second)
        {
            var partNumber = PartsHelper.NormalizePartNumber(first.PartNumber);
            return AreEqual(first.Description, second.Description)
                || (partNumber != string.Empty && partNumber == PartsHelper.NormalizePartNumber(second.PartNumber));
        }
        private static bool AreEqual(string? first, string? second)
        {
            return string.Equals((first ?? string.Empty).Trim(), (second ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
