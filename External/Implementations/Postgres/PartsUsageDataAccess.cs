using CarCareTracker.External.Interfaces;
using CarCareTracker.Models;
using Npgsql;
using System.Text.Json;

namespace CarCareTracker.External.Implementations
{
    public class PGPartsUsageDataAccess : IPartsUsageDataAccess
    {
        private NpgsqlDataSource pgDataSource;
        private readonly ILogger<PGPartsUsageDataAccess> _logger;
        public PGPartsUsageDataAccess(IConfiguration config, ILogger<PGPartsUsageDataAccess> logger)
        {
            //tables are created by the data access class of each record type.
            pgDataSource = NpgsqlDataSource.Create(config["POSTGRES_CONNECTION"] ?? string.Empty);
            _logger = logger;
        }
        public PartsUsageRecords GetRecordsByVehicleIds(List<int> vehicleIds)
        {
            if (!vehicleIds.Any())
            {
                return new PartsUsageRecords();
            }
            return new PartsUsageRecords
            {
                ServiceRecords = GetRecords<ServiceRecord>("servicerecords", vehicleIds),
                CollisionRecords = GetRecords<CollisionRecord>("collisionrecords", vehicleIds),
                UpgradeRecords = GetRecords<UpgradeRecord>("upgraderecords", vehicleIds),
                GasRecords = GetRecords<GasRecord>("gasrecords", vehicleIds),
                PlanRecords = GetRecords<PlanRecord>("planrecords", vehicleIds),
                OdometerRecords = GetRecords<OdometerRecord>("odometerrecords", vehicleIds)
            };
        }
        private List<T> GetRecords<T>(string tableName, List<int> vehicleIds)
        {
            try
            {
                var results = new List<T>();
                using (var ctext = pgDataSource.CreateCommand($"SELECT data FROM app.{tableName} WHERE vehicleId = ANY(@vehicleIds)"))
                {
                    ctext.Parameters.AddWithValue("vehicleIds", vehicleIds.ToArray());
                    using (NpgsqlDataReader reader = ctext.ExecuteReader())
                        while (reader.Read())
                        {
                            var record = JsonSerializer.Deserialize<T>(reader.GetString(0));
                            if (record != null)
                            {
                                results.Add(record);
                            }
                        }
                }
                return results;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                return new List<T>();
            }
        }
    }
}
