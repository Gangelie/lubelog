using CarCareTracker.External.Interfaces;
using CarCareTracker.Models;
using Npgsql;
using System.Text.Json;

namespace CarCareTracker.External.Implementations
{
    public class PGInventoryDataAccess : IInventoryDataAccess
    {
        private NpgsqlDataSource pgDataSource;
        private readonly ILogger<PGInventoryDataAccess> _logger;
        public PGInventoryDataAccess(IConfiguration config, ILogger<PGInventoryDataAccess> logger)
        {
            //tables are created by the data access class of each record type.
            pgDataSource = NpgsqlDataSource.Create(config["POSTGRES_CONNECTION"] ?? string.Empty);
            _logger = logger;
        }
        public bool Execute(Func<IInventoryTransaction, bool> action)
        {
            var added = new List<IInventoryRecord>();
            try
            {
                using (var connection = pgDataSource.OpenConnection())
                using (var pgTransaction = connection.BeginTransaction())
                {
                    //rolled back when disposed without a commit.
                    if (action(new Transaction(connection, pgTransaction, added)))
                    {
                        pgTransaction.Commit();
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Inventory changes were not saved");
            }
            added.ForEach(x => x.Id = default);
            return false;
        }
        private class Transaction : IInventoryTransaction
        {
            private readonly NpgsqlConnection _connection;
            private readonly NpgsqlTransaction _transaction;
            private readonly List<IInventoryRecord> _added;
            public Transaction(NpgsqlConnection connection, NpgsqlTransaction transaction, List<IInventoryRecord> added)
            {
                _connection = connection;
                _transaction = transaction;
                _added = added;
            }
            private NpgsqlCommand CreateCommand(string cmd, params (string Name, object Value)[] parameters)
            {
                var ctext = new NpgsqlCommand(cmd, _connection, _transaction);
                foreach (var parameter in parameters)
                {
                    ctext.Parameters.AddWithValue(parameter.Name, parameter.Value);
                }
                return ctext;
            }
            public T? Get<T>(int id) where T : class, IInventoryRecord
            {
                //locked until the end of the transaction, also for other instances of the application.
                using (var ctext = CreateCommand($"SELECT data FROM app.{InventoryTables.GetName<T>()} WHERE id = @id FOR UPDATE", ("id", id)))
                {
                    var data = ctext.ExecuteScalar() as string;
                    return data == null ? null : JsonSerializer.Deserialize<T>(data);
                }
            }
            public void Save<T>(T record) where T : class, IInventoryRecord
            {
                var tableName = InventoryTables.GetName<T>();
                if (record.Id == default)
                {
                    //the id is part of the stored data.
                    using (var ctext = CreateCommand($"INSERT INTO app.{tableName} (vehicleId, data) VALUES(@vehicleId, CAST('{{}}' AS jsonb)) RETURNING id", ("vehicleId", record.VehicleId)))
                    {
                        _added.Add(record);
                        record.Id = Convert.ToInt32(ctext.ExecuteScalar());
                    }
                }
                using (var ctext = CreateCommand($"UPDATE app.{tableName} SET data = CAST(@data AS jsonb) WHERE id = @id", ("id", record.Id), ("data", JsonSerializer.Serialize(record))))
                {
                    if (ctext.ExecuteNonQuery() != 1)
                    {
                        throw new InvalidOperationException($"{typeof(T).Name} {record.Id} does not exist");
                    }
                }
            }
            public void Delete<T>(int id) where T : class, IInventoryRecord
            {
                using (var ctext = CreateCommand($"DELETE FROM app.{InventoryTables.GetName<T>()} WHERE id = @id", ("id", id)))
                {
                    if (ctext.ExecuteNonQuery() != 1)
                    {
                        throw new InvalidOperationException($"{typeof(T).Name} {id} does not exist");
                    }
                }
            }
        }
    }
}
