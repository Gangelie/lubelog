using CarCareTracker.External.Interfaces;
using CarCareTracker.Helper;
using CarCareTracker.Models;
using LiteDB;

namespace CarCareTracker.External.Implementations
{
    public class InventoryDataAccess : IInventoryDataAccess
    {
        private ILiteDBHelper _liteDB { get; set; }
        private readonly ILogger<InventoryDataAccess> _logger;
        public InventoryDataAccess(ILiteDBHelper liteDB, ILogger<InventoryDataAccess> logger)
        {
            _liteDB = liteDB;
            _logger = logger;
        }
        public bool Execute(Func<IInventoryTransaction, bool> action)
        {
            var db = _liteDB.GetLiteDB();
            var transaction = new Transaction(db);
            try
            {
                //transactions belong to the current thread.
                if (!db.BeginTrans())
                {
                    throw new InvalidOperationException("A transaction is already active");
                }
                if (!action(transaction))
                {
                    db.Rollback();
                    transaction.ResetIds();
                    return false;
                }
                db.Commit();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Inventory changes were not saved");
                //does nothing if the database already did it because of the error.
                db.Rollback();
                transaction.ResetIds();
                return false;
            }
            try
            {
                db.Checkpoint();
            }
            catch (Exception ex)
            {
                //already stored, the log file is merged later.
                _logger.LogError(ex, "Checkpoint failed");
            }
            return true;
        }
        private class Transaction : IInventoryTransaction
        {
            private readonly LiteDatabase _db;
            private readonly List<IInventoryRecord> _added = new List<IInventoryRecord>();
            public Transaction(LiteDatabase db)
            {
                _db = db;
            }
            private ILiteCollection<T> GetTable<T>() => _db.GetCollection<T>(InventoryTables.GetName<T>());
            public T? Get<T>(int id) where T : class, IInventoryRecord
            {
                return GetTable<T>().FindById(id);
            }
            public void Save<T>(T record) where T : class, IInventoryRecord
            {
                if (record.Id == default)
                {
                    _added.Add(record);
                    GetTable<T>().Insert(record);
                }
                else if (!GetTable<T>().Update(record))
                {
                    throw new InvalidOperationException($"{typeof(T).Name} {record.Id} does not exist");
                }
            }
            public void Delete<T>(int id) where T : class, IInventoryRecord
            {
                if (!GetTable<T>().Delete(id))
                {
                    throw new InvalidOperationException($"{typeof(T).Name} {id} does not exist");
                }
            }
            public void ResetIds() => _added.ForEach(x => x.Id = default);
        }
    }
}
