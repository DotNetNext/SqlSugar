using SqlSugar;
using System;
using System.Data.Common;

namespace OrmTest
{
    public class UnitPgSchemaCase
    {
        [SugarTable("unitpgschemacase")]
        public class Entity
        {
            [SugarColumn(IsPrimaryKey = true)] public int Id { get; set; }
        }

        public static void Init()
        {
            var suffix = Guid.NewGuid().ToString("N");
            Check("unit" + suffix, "Unit" + suffix);
            Check("UnitQuoted" + suffix, "\"UnitQuoted" + suffix + "\"");
            Check("tenant" + suffix, "missing" + suffix + ",tenant" + suffix);

            // Exercise "$user" when the database has a matching user schema.
            using (var db = Open("\"$user\",public"))
            {
                if (db.Ado.GetInt("select count(*) where current_schema() = current_user") == 1)
                {
                    var table = "unituser" + suffix;
                    db.Ado.BeginTran();
                    try
                    {
                        db.Ado.ExecuteCommand($"create table {table} (id int)");
                        if (!db.DbMaintenance.IsAnyTable(table, false))
                            throw new Exception("unit error: user schema not resolved");
                    }
                    finally
                    {
                        db.Ado.RollbackTran();
                    }
                }
            }
        }

        private static void Check(string schema, string searchPath)
        {
            var owner = NewUnitTest.Db;
            owner.Ado.ExecuteCommand($"create schema \"{schema}\"");
            try
            {
                using (var db = Open(searchPath))
                {
                    db.CodeFirst.InitTables<Entity>();
                    if (!db.DbMaintenance.IsAnyTable("unitpgschemacase", false))
                        throw new Exception("unit error: the table was not found in schema " + schema);
                    db.CodeFirst.InitTables<Entity>();
                }
            }
            finally
            {
                owner.Ado.ExecuteCommand($"drop schema \"{schema}\" cascade");
            }
        }

        private static SqlSugarClient Open(string searchPath)
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = Config.ConnectionString };
            builder.Remove("search path");
            builder["searchpath"] = searchPath;
            return new SqlSugarClient(new ConnectionConfig
            {
                DbType = DbType.PostgreSQL,
                ConnectionString = builder.ConnectionString,
                InitKeyType = InitKeyType.Attribute,
                IsAutoCloseConnection = true,
                MoreSettings = new ConnMoreSettings { PgSqlIsAutoToLowerSchema = false }
            });
        }
    }
}
