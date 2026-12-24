using SqlSugar;
using SqliteTest.UnitTest;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace OrmTest
{
    public class UnitMergeTableMaster
    {
        public static void Init()
        {
            // Two different databases: the master has 2 rows, the slave has 3
            var master = @"DataSource=" + Config.GetCurrentProjectPath + @"\DataBase\MergeTableMaster.sqlite";
            var slave = @"DataSource=" + Config.GetCurrentProjectPath + @"\DataBase\MergeTableSlave.sqlite";
            Seed(master, "master", 2);
            Seed(slave, "slave", 3);
            var db = new SqlSugarClient(new ConnectionConfig()
            {
                DbType = DbType.Sqlite,
                ConnectionString = master,
                IsAutoCloseConnection = true,
                SlaveConnectionConfigs = new List<SlaveConnectionConfig>()
                {
                    new SlaveConnectionConfig() { HitRate = 10, ConnectionString = slave }
                }
            });

            Test(() => db.MasterQueryable<UnitMergeTableOrder>().MergeTable(), "master", 2).GetAwaiter().GetResult();
            Test(() => db.MasterQueryable<UnitMergeTableOrder>()
                .LeftJoin<UnitMergeTableOrder>((x, y) => x.Id == y.Id)
                .Select((x, y) => new UnitMergeTableOrder() { Id = x.Id, Name = y.Name })
                .MergeTable(), "master", 2).GetAwaiter().GetResult();
            Test(() => db.MasterQueryable<UnitMergeTableOrder>().OrderBy(x => x.Id), "master", 2).GetAwaiter().GetResult();
            SqlSugar.Check.Exception(db.Queryable<UnitMergeTableOrder>().Count() != 3, "unit error: a plain query must still read the slave");

            db.Ado.IsDisableMasterSlaveSeparation = true;
            Test(() => db.SlaveQueryable<UnitMergeTableOrder>().MergeTable(), "slave", 3).GetAwaiter().GetResult();
            SqlSugar.Check.Exception(db.Queryable<UnitMergeTableOrder>().Count() != 2, "unit error: a plain query must still read the master");
        }

        private static async Task Test(Func<ISugarQueryable<UnitMergeTableOrder>> query, string name, int count)
        {
            CheckRows(query().ToList(), name, count);
            CheckRows(await query().ToListAsync(), name, count);
            CheckCount(query().Count(), count);
            CheckCount(await query().CountAsync(), count);

            int total = 0;
            CheckRows(query().ToPageList(1, 10, ref total), name, count);
            CheckCount(total, count);

            RefAsync<int> totalAsync = 0;
            CheckRows(await query().ToPageListAsync(1, 10, totalAsync), name, count);
            CheckCount(totalAsync.Value, count);
        }

        private static void CheckRows(List<UnitMergeTableOrder> list, string name, int count)
        {
            SqlSugar.Check.Exception(list.Count != count || list.Any(x => x.Name != name), "unit error: rows from the wrong database");
        }

        private static void CheckCount(int actual, int expected)
        {
            SqlSugar.Check.Exception(actual != expected, "unit error: count from the wrong database");
        }

        private static void Seed(string connectionString, string name, int count)
        {
            var db = new SqlSugarClient(new ConnectionConfig()
            {
                DbType = DbType.Sqlite,
                ConnectionString = connectionString,
                IsAutoCloseConnection = true
            });
            db.CodeFirst.InitTables<UnitMergeTableOrder>();
            db.DbMaintenance.TruncateTable<UnitMergeTableOrder>();
            for (int i = 1; i <= count; i++)
            {
                db.Insertable(new UnitMergeTableOrder() { Id = i, Name = name }).ExecuteCommand();
            }
        }

        public class UnitMergeTableOrder
        {
            [SugarColumn(IsPrimaryKey = true)]
            public int Id { get; set; }
            public string Name { get; set; }
        }
    }
}
