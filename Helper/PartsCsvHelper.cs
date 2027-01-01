using CarCareTracker.Models;
using CsvHelper;
using System.Globalization;
using System.Text;

namespace CarCareTracker.Helper
{
    /// <summary>
    /// Columns appended to an existing export, after all existing columns so that their position does not change.
    /// </summary>
    public class AdditionalCsvColumns
    {
        public string[] Headers { get; set; } = [];
        public List<string[]> Rows { get; set; } = new List<string[]>();
        public void WriteHeaders(CsvWriter csv)
        {
            foreach (string header in Headers)
            {
                csv.WriteField(header);
            }
        }
        public void WriteRow(CsvWriter csv, int rowIndex)
        {
            foreach (string field in Rows[rowIndex])
            {
                csv.WriteField(field);
            }
        }
    }
    public static class PartsCsvHelper
    {
        /// <summary>
        /// UTF-8 with byte order mark, required by Excel to detect the encoding.
        /// </summary>
        public static StreamWriter CreateWriter(string filePath)
        {
            return new StreamWriter(filePath, false, new UTF8Encoding(true));
        }
        public static AdditionalCsvColumns GetRecordColumns(IEnumerable<GenericRecord> records)
        {
            return new AdditionalCsvColumns
            {
                Headers = ["RecordId", "Parts", "PartNumbers", "PartsCost"],
                Rows = records.Select(x => new string[]
                {
                    x.Id.ToString(),
                    string.Join(PartsHelper.ListSeparator, x.RequisitionHistory.Select(PartsHelper.GetPartSummary)),
                    string.Join(PartsHelper.ListSeparator, x.RequisitionHistory.Where(y => !string.IsNullOrWhiteSpace(y.PartNumber)).Select(y => y.PartNumber)),
                    x.RequisitionHistory.Any() ? x.RequisitionHistory.Sum(y => y.Cost).ToString("C") : string.Empty
                }).ToList()
            };
        }
        public static AdditionalCsvColumns GetSupplyColumns(IEnumerable<SupplyRecord> supplies, Dictionary<int, SupplyHistory> histories)
        {
            return new AdditionalCsvColumns
            {
                Headers = ["SupplyId", "OriginalQuantity", "OriginalCost", "OriginalUnitCost", "UsedQuantity", "LastUsageDate", "LastUsageOdometer", "UsageDescriptions", "UsageRecordTypes", "UsageRecordIds", "OriginalValuesBasis"],
                Rows = supplies.Select(x =>
                {
                    var history = histories[x.Id];
                    return new string[]
                    {
                        x.Id.ToString(),
                        PartsHelper.FormatDecimal(history.OriginalQuantity),
                        history.OriginalCost?.ToString("C") ?? string.Empty,
                        history.OriginalUnitCost?.ToString("C") ?? string.Empty,
                        PartsHelper.FormatDecimal(history.UsedQuantity),
                        history.LastUsage?.UsageDate.ToShortDateString() ?? string.Empty,
                        history.LastUsage?.Odometer?.ToString() ?? string.Empty,
                        string.Join(PartsHelper.ListSeparator, history.Usages.Select(y => y.RecordDescription)),
                        string.Join(PartsHelper.ListSeparator, history.Usages.Select(y => y.RecordType)),
                        string.Join(PartsHelper.ListSeparator, history.Usages.Select(y => y.RecordId)),
                        history.PurchaseBasis.ToString()
                    };
                }).ToList()
            };
        }
        /// <summary>
        /// One row per usage. Amounts are plain numbers in the server's number format so that they can be used in calculations.
        /// </summary>
        public static void WritePartsUsage(string filePath, IEnumerable<PartUsage> usages, Dictionary<int, SupplyRecord> supplies, Dictionary<int, SupplyHistory> histories, bool useMPG)
        {
            string[] headers = ["VehicleId", "Vehicle", "SupplyId", "PartNumber", "PartDescription", "PartSupplier", "PurchaseDate", "OriginalQuantity", "OriginalCost", "UsedQuantity", "UnitCost", "UsedCost",
                "UsageDate", "UsageOdometer", "DistanceSinceInstallation", "RecordType", "RecordId", "RecordDescription", "RecordNotes", "DistanceUnit", "OriginalValuesBasis"];
            using (var writer = CreateWriter(filePath))
            {
                using (var csv = new CsvWriter(writer, CultureInfo.InvariantCulture))
                {
                    foreach (string header in headers)
                    {
                        csv.WriteField(header);
                    }
                    csv.NextRecord();
                    foreach (PartUsage usage in usages)
                    {
                        var supply = supplies.GetValueOrDefault(usage.SupplyId);
                        var history = histories.GetValueOrDefault(usage.SupplyId);
                        csv.WriteField(usage.VehicleId.ToString());
                        csv.WriteField(usage.VehicleName);
                        csv.WriteField(usage.SupplyId == default ? string.Empty : usage.SupplyId.ToString());
                        csv.WriteField(usage.PartNumber);
                        csv.WriteField(usage.PartDescription);
                        csv.WriteField(string.IsNullOrWhiteSpace(usage.PartSupplier) ? supply?.PartSupplier : usage.PartSupplier);
                        csv.WriteField(supply?.Date.ToShortDateString());
                        csv.WriteField(PartsHelper.FormatDecimal(history?.OriginalQuantity));
                        csv.WriteField(PartsHelper.FormatDecimal(history?.OriginalCost));
                        csv.WriteField(PartsHelper.FormatDecimal(usage.Quantity));
                        csv.WriteField(PartsHelper.FormatDecimal(usage.UnitCost));
                        csv.WriteField(PartsHelper.FormatDecimal(usage.Cost));
                        csv.WriteField(usage.UsageDate.ToShortDateString());
                        csv.WriteField(usage.Odometer?.ToString());
                        csv.WriteField(usage.DistanceSinceInstallation?.ToString());
                        csv.WriteField(usage.RecordType.ToString());
                        csv.WriteField(usage.RecordId.ToString());
                        csv.WriteField(usage.RecordDescription);
                        csv.WriteField(usage.RecordNotes);
                        csv.WriteField(PartsHelper.GetDistanceUnit(usage.UseHours, useMPG));
                        csv.WriteField((history?.PurchaseBasis ?? PurchaseValueBasis.Unknown).ToString());
                        csv.NextRecord();
                    }
                }
            }
        }
    }
}
