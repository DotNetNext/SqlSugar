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
            // PostgreSQL lowercases an unquoted name and keeps the case of a quoted one
            Check("unit1459", "Unit1459");
            Check("Unit1459Quoted", "\"Unit1459Quoted\"");
        }

        private static void Check(string schema, string searchPath)
        {
            NewUnitTest.Db.Ado.ExecuteCommand($"drop schema if exists \"{schema}\" cascade; create schema \"{schema}\"");
            var builder = new DbConnectionStringBuilder { ConnectionString = Config.ConnectionString };
            builder.Remove("search path");
            builder["searchpath"] = searchPath;
            var db = new SqlSugarClient(new ConnectionConfig
            {
                DbType = DbType.PostgreSQL,
                ConnectionString = builder.ConnectionString,
                InitKeyType = InitKeyType.Attribute,
                IsAutoCloseConnection = true,
                MoreSettings = new ConnMoreSettings { PgSqlIsAutoToLowerSchema = false }
            });
            db.CodeFirst.InitTables<Entity>();
            if (!db.DbMaintenance.IsAnyTable("unitpgschemacase", false))
            {
                throw new Exception("unit error: the table was not found in schema " + schema);
            }
            db.CodeFirst.InitTables<Entity>();
            NewUnitTest.Db.Ado.ExecuteCommand($"drop schema \"{schema}\" cascade");
        }
    }
}
