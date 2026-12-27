using System.Data;
using System.Data.Common;
using SqlSugar;
using SqlSugar.SonnetDB;

internal static class BulkChecks
{
    public static void Run(SqlSugarClient db)
    {
        db.Ado.ExecuteCommand("CREATE TABLE bulk_recovery (Id INT, Name STRING, Amount DECIMAL(18,4), Enabled BOOL, PRIMARY KEY (Id))");
        var rows = new List<BulkRecord> { new() { Id = 1, Name = "after" } };
        VerifyFailure(db, "CREATE TEMP TABLE", () => db.Fastest<BulkRecord>().AS("bulk_recovery").BulkUpdate(rows), commit: true);
        VerifyFailure(db, "INSERT INTO", () => db.Fastest<BulkRecord>().AS("bulk_recovery").BulkMerge(rows));
        VerifyFailure(db, "UPDATE", () => db.Fastest<BulkRecord>().AS("bulk_recovery").BulkUpdateAsync(rows).GetAwaiter().GetResult(), useScope: false);

        var changes = new DataTable();
        changes.Columns.Add("Id", typeof(int));
        changes.Columns.Add("Name", typeof(string));
        changes.Rows.Add(1, "after");
        VerifyFailure(db, "DROP TABLE", () =>
            db.Fastest<BulkRecord>().BulkUpdate("bulk_recovery", changes, ["Id"], ["Name"]));

        db.Close();
        using (db.UseSonnetDBBulk(batchSize: 1))
            Ensure(db.Fastest<BulkRecord>().AS("bulk_recovery").BulkCopy(rows) == 1, "Retry failed.");
        Ensure(db.Ado.Connection.State == ConnectionState.Closed, "Scope leaked a connection it opened.");
        Ensure(db.Queryable<BulkRecord>().AS("bulk_recovery").InSingle(1).Name == "after", "Retry lost data.");
        VerifyDropFailure(db);
    }

    private static void VerifyFailure(SqlSugarClient db, string phase, Action execute, bool commit = false, bool useScope = true)
    {
        var config = db.CurrentConnectionConfig;
        var previousSql = config.AopEvents.OnExecutingChangeSql;
        var previousLog = db.Ado.IsEnableLogEvent;
        var previousAuto = config.IsAutoCloseConnection;
        var previousSeparation = db.Ado.IsDisableMasterSlaveSeparation;
        const string marker = "Injected SonnetDB staging failure";
        try
        {
            db.Ado.BeginTran();
            var transaction = db.Ado.Transaction;
            db.Ado.ExecuteCommand("INSERT INTO bulk_recovery (Id,Name) VALUES (1,'before')");
            db.Ado.IsEnableLogEvent = true;
            config.IsAutoCloseConnection = !commit;
            db.Ado.IsDisableMasterSlaveSeparation = commit;
            config.AopEvents.OnExecutingChangeSql = (sql, parameters) =>
            {
                if (sql.TrimStart().StartsWith(phase, StringComparison.OrdinalIgnoreCase) &&
                    sql.Contains("sonnet_bulk_", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(marker);
                return new KeyValuePair<string, SugarParameter[]>(sql, parameters);
            };
            try
            {
                if (useScope)
                {
                    using var bulk = db.UseSonnetDBBulk();
                    execute();
                }
                else
                {
                    execute();
                }
                throw new InvalidOperationException("Did not reach " + phase);
            }
            catch (Exception error) when (error.Message.Contains(marker, StringComparison.Ordinal)) { }
            finally { config.AopEvents.OnExecutingChangeSql = previousSql; }

            Ensure(config.IsAutoCloseConnection == !commit && db.Ado.IsDisableMasterSlaveSeparation == commit &&
                (!useScope || db.Ado.IsEnableLogEvent), phase + " leaked client settings.");
            Ensure(transaction != null && ReferenceEquals(transaction, db.Ado.Transaction) &&
                db.Ado.Connection.State == ConnectionState.Open, phase + " lost the caller transaction.");
            Ensure(db.Ado.GetInt("SELECT COUNT(*) FROM bulk_recovery WHERE Id=1") == 1, phase + " lost earlier work.");
            if (commit) db.Ado.CommitTran();
            else db.Ado.RollbackTran();
            Ensure(db.Ado.GetInt("SELECT COUNT(*) FROM bulk_recovery WHERE Id=1") == (commit ? 1 : 0),
                phase + " changed the transaction outcome.");
            if (commit) db.Ado.ExecuteCommand("DELETE FROM bulk_recovery WHERE Id=1");
        }
        finally
        {
            config.AopEvents.OnExecutingChangeSql = previousSql;
            config.IsAutoCloseConnection = previousAuto;
            db.Ado.IsDisableMasterSlaveSeparation = previousSeparation;
            db.Ado.IsEnableLogEvent = previousLog;
            if (db.Ado.Transaction != null) db.Ado.RollbackTran();
        }
    }


    private static void VerifyDropFailure(SqlSugarClient db)
    {
        var config = db.CurrentConnectionConfig;
        var previousSql = config.AopEvents.OnExecutingChangeSql;
        var injected = true;
        try
        {
            db.Ado.BeginTran();
            db.Ado.ExecuteCommand("INSERT INTO bulk_recovery (Id,Name) VALUES (2,'before-drop')");
            config.AopEvents.OnExecutingChangeSql = (sql, parameters) =>
            {
                if (injected && sql.TrimStart().StartsWith("DROP TABLE", StringComparison.OrdinalIgnoreCase) &&
                    sql.Contains("sonnet_bulk_", StringComparison.OrdinalIgnoreCase))
                {
                    injected = false;
                    throw new InvalidOperationException("Injected SonnetDB drop failure");
                }
                return new KeyValuePair<string, SugarParameter[]>(sql, parameters);
            };

            try
            {
                using (db.UseSonnetDBBulk())
                    db.Fastest<BulkRecord>().AS("bulk_recovery").BulkUpdate(
                        new List<BulkRecord> { new() { Id = 2, Name = "after-drop" } });
                throw new InvalidOperationException("DROP failure was not surfaced to the caller.");
            }
            catch (Exception error) when (error.Message.Contains("Injected SonnetDB drop failure", StringComparison.Ordinal)) { }

            var tables = ((DbConnection)db.Ado.Connection).GetSchema("Tables");
            Ensure(!tables.Rows.Cast<DataRow>().Any(row =>
                    tables.Columns.Contains("TABLE_NAME") &&
                    Convert.ToString(row["TABLE_NAME"])!.StartsWith("sonnet_bulk_", StringComparison.OrdinalIgnoreCase)),
                "A staging table remained after a transient DROP failure on the same connection.");
            db.Ado.CommitTran();
            Ensure(db.Queryable<BulkRecord>().AS("bulk_recovery").InSingle(2).Name == "after-drop",
                "The caller transaction was not committed after DROP retry.");
        }
        finally
        {
            config.AopEvents.OnExecutingChangeSql = previousSql;
            if (db.Ado.Transaction != null) db.Ado.RollbackTran();
        }
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
