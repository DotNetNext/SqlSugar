using SqlSugar;
using NpgsqlTypes;
using System;

namespace OrmTest
{
    public class UnitDateTimeArray
    {
        [SugarTable("UnitDateTimeArray")]
        public class Entity
        {
            [SugarColumn(IsPrimaryKey = true)] public int Id { get; set; }
            [SugarColumn(IsArray = true, ColumnDataType = "timestamp[]")] public DateTime[] Times { get; set; }
            [SugarColumn(IsArray = true, ColumnDataType = "timestamp[]")] public DateTime?[] NullableTimes { get; set; }
            [SugarColumn(IsArray = true, ColumnDataType = "date[]")] public DateTime[] Dates { get; set; }
        }

        public static void Init()
        {
            var db = NewUnitTest.Db;
            var table = "unitdatetimearray" + Guid.NewGuid().ToString("N");
            db.Ado.BeginTran();
            try
            {
                db.Ado.ExecuteCommand($"create temporary table {table} (id int primary key, times timestamp[], nullabletimes timestamp[], dates date[]) on commit drop");
                var time = new DateTime(2026, 1, 2, 3, 4, 5);
                foreach (var value in new[] { time.Date, time })
                {
                    var item = new Entity
                    {
                        Id = 1,
                        Times = new[] { value },
                        NullableTimes = new DateTime?[] { value, null },
                        Dates = new[] { value }
                    };
                    if (value == time.Date)
                        db.Insertable(item).AS(table).ExecuteCommand();
                    else
                        db.Updateable(item).AS(table).ExecuteCommand();

                    // For raw SQL, specify the PostgreSQL array type when targeting timestamp[].
                    var times = new SugarParameter("@times", new[] { value })
                    {
                        IsArray = true,
                        CustomDbType = NpgsqlDbType.Array | NpgsqlDbType.Timestamp
                    };
                    var nullable = new SugarParameter("@nullable", new DateTime?[] { value })
                    {
                        IsArray = true,
                        DbType = System.Data.DbType.DateTime
                    };
                    var dates = new SugarParameter("@dates", new DateTime?[] { value }) { IsArray = true, DbType = System.Data.DbType.Date };
                    if (db.Ado.GetInt($"select count(*) from {table} where dates @> @dates and times @> @times and nullabletimes @> @nullable and nullabletimes[2] is null", dates, times, nullable) != 1)
                        throw new Exception("unit error: DateTime array binding");

                    // An untyped raw value keeps its time of day.
                    if (db.Ado.GetInt($"select count(*) from {table} where times = @untyped", new SugarParameter("@untyped", new[] { value }) { IsArray = true }) != 1 && value != time.Date)
                        throw new Exception("unit error: untyped DateTime array lost its time");
                }
            }
            finally
            {
                db.Ado.RollbackTran();
            }
        }
    }
}
