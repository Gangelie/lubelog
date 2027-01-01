using CarCareTracker.External.Interfaces;
using CarCareTracker.Helper;
using CarCareTracker.Models;
using LiteDB;

namespace CarCareTracker.External.Implementations
{
    public class PartsUsageDataAccess : IPartsUsageDataAccess
    {
        private ILiteDBHelper _liteDB { get; set; }
        public PartsUsageDataAccess(ILiteDBHelper liteDB)
        {
            _liteDB = liteDB;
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
            var table = _liteDB.GetLiteDB().GetCollection<T>(tableName);
            return table.Find(Query.In("VehicleId", new BsonArray(vehicleIds.Select(x => new BsonValue(x))))).ToList();
        }
    }
}
