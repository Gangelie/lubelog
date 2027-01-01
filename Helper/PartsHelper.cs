using CarCareTracker.Models;

namespace CarCareTracker.Helper
{
    /// <summary>
    /// Formatting and matching of parts assigned to records.
    /// </summary>
    public static class PartsHelper
    {
        /// <summary>
        /// Prefix written by InventoryLogic when supplies are returned to inventory.
        /// </summary>
        public const string RestoredPrefix = "Restored from ";
        public const string ListSeparator = " | ";
        private const int MinimumSearchLength = 3;

        /// <summary>
        /// Full stored precision without trailing zeros, in the current culture.
        /// </summary>
        public static string FormatDecimal(decimal input)
        {
            return input.ToString("0.############################");
        }
        public static string FormatDecimal(decimal? input)
        {
            return input == null ? string.Empty : FormatDecimal(input.Value);
        }
        /// <summary>
        /// Currency without decimals for whole amounts, e.g. 6774 Kč.
        /// </summary>
        public static string FormatCompactCost(decimal input)
        {
            var rounded = decimal.Round(input, 2, MidpointRounding.AwayFromZero);
            return rounded.ToString(rounded == decimal.Truncate(rounded) ? "C0" : "C2");
        }
        /// <summary>
        /// Strips spaces, hyphens and other punctuation and ignores casing.
        /// </summary>
        public static string NormalizePartNumber(string? input)
        {
            return new string((input ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }
        /// <summary>
        /// Searchable key of a part, falls back to the description for parts without a part number.
        /// </summary>
        public static string GetPartKey(string? partNumber, string? description)
        {
            return NormalizePartNumber(string.IsNullOrWhiteSpace(partNumber) ? description : partNumber);
        }
        public static string GetPartKeys(IEnumerable<SupplyUsageHistory> parts)
        {
            return string.Join("|", parts.Select(x => GetPartKey(x.PartNumber, x.Description)).Where(x => x != string.Empty).Distinct());
        }
        public static bool MatchesPartNumber(IEnumerable<SupplyUsageHistory> parts, string? searchQuery)
        {
            var searchKey = NormalizePartNumber(searchQuery);
            return searchKey.Length >= MinimumSearchLength && parts.Any(x => GetPartKey(x.PartNumber, x.Description).Contains(searchKey));
        }
        public static bool MatchesPartNumber(SupplyRecord supply, string? searchQuery)
        {
            var searchKey = NormalizePartNumber(searchQuery);
            return searchKey.Length >= MinimumSearchLength && GetPartKey(supply.PartNumber, supply.Description).Contains(searchKey);
        }
        /// <summary>
        /// Description followed by part number, without repeating a part number that is already in the description.
        /// </summary>
        public static string GetPartLabel(string? partNumber, string? description)
        {
            partNumber = partNumber?.Trim() ?? string.Empty;
            description = description?.Trim() ?? string.Empty;
            if (partNumber == string.Empty || description.Contains(partNumber, StringComparison.OrdinalIgnoreCase))
            {
                return description;
            }
            return $"{description} {partNumber}".Trim();
        }
        public static string GetPartSummary(SupplyUsageHistory part)
        {
            return $"{FormatDecimal(part.Quantity)}x {GetPartLabel(part.PartNumber, part.Description)} ({FormatCompactCost(part.Cost)})";
        }
        /// <summary>
        /// Requisition history for use in scripts. Decimals are strings so that no precision is lost when the record is saved.
        /// </summary>
        public static IEnumerable<object> GetClientHistory(IEnumerable<SupplyUsageHistory> parts)
        {
            return parts.Select(x => new
            {
                id = x.Id.ToString(),
                usageId = x.UsageId ?? string.Empty,
                date = x.Date.ToShortDateString(),
                partNumber = x.PartNumber ?? string.Empty,
                description = x.Description ?? string.Empty,
                partSupplier = x.PartSupplier ?? string.Empty,
                quantity = FormatDecimal(x.Quantity),
                cost = FormatDecimal(x.Cost)
            });
        }
        /// <summary>
        /// Tab name used in links to a record.
        /// </summary>
        public static string GetRecordUrl(PartUsage usage)
        {
            var tab = usage.RecordType switch
            {
                ImportMode.ServiceRecord => "servicerecord",
                ImportMode.RepairRecord => "accident",
                ImportMode.UpgradeRecord => "upgrade",
                ImportMode.GasRecord => "gas",
                ImportMode.PlanRecord => "plan",
                _ => string.Empty
            };
            return $"/Vehicle/Index?vehicleId={usage.VehicleId}&tab={tab}&id={usage.RecordId}";
        }
        /// <summary>
        /// The fork's own label takes precedence, languages without one keep their translation of the original label.
        /// </summary>
        public static string GetRequisitionHistoryLabel(Func<string, string> translate)
        {
            const string label = "Supply Transaction History";
            var translation = translate(label);
            return translation == label ? translate("Supply Requisition History") : translation;
        }
        public static string GetDistanceUnit(bool useHours, bool useMPG)
        {
            return useHours ? "h" : (useMPG ? "mi." : "km");
        }
    }
}
