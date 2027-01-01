using CarCareTracker.Models;

namespace CarCareTracker.External.Interfaces
{
    /// <summary>
    /// Stores records together with the supplies they use.
    /// </summary>
    public interface IInventoryDataAccess
    {
        /// <summary>
        /// Runs the action in a database transaction. Nothing is stored if it returns false or throws.
        /// Other data access classes must only be used for reading within the action, they are not part of the transaction.
        /// </summary>
        /// <returns>True if everything was stored.</returns>
        public bool Execute(Func<IInventoryTransaction, bool> action);
    }
    /// <summary>
    /// All methods throw if the database reports an error, so that a failure can not be overlooked.
    /// </summary>
    public interface IInventoryTransaction
    {
        /// <returns>Null if there is no such record.</returns>
        public T? Get<T>(int id) where T : class, IInventoryRecord;
        /// <summary>Adds the record if its id is zero, otherwise it has to exist.</summary>
        public void Save<T>(T record) where T : class, IInventoryRecord;
        public void Delete<T>(int id) where T : class, IInventoryRecord;
    }
    public static class InventoryTables
    {
        private static readonly Dictionary<Type, string> _names = new Dictionary<Type, string>
        {
            { typeof(SupplyRecord), "supplyrecords" },
            { typeof(ServiceRecord), "servicerecords" },
            { typeof(CollisionRecord), "collisionrecords" },
            { typeof(UpgradeRecord), "upgraderecords" },
            { typeof(GasRecord), "gasrecords" },
            { typeof(PlanRecord), "planrecords" }
        };
        public static string GetName<T>() => _names[typeof(T)];
    }
}
