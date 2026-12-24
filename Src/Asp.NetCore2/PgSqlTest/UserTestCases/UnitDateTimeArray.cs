using SqlSugar;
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
            if (db.DbMaintenance.IsAnyTable("unitdatetimearray", false))
            {
                db.DbMaintenance.DropTable("unitdatetimearray");
            }
            db.CodeFirst.InitTables<Entity>();
            var time = new DateTime(2026, 1, 2, 3, 4, 5);
            db.Insertable(new Entity
            {
                Id = 1,
                Times = new[] { time },
                NullableTimes = new DateTime?[] { time, null },
                Dates = new[] { time.Date }
            }).ExecuteCommand();

            var saved = db.Ado.GetString("select concat(times[1], '|', nullabletimes[1]) from unitdatetimearray");
            if (saved != "2026-01-02 03:04:05|2026-01-02 03:04:05")
            {
                throw new Exception("unit error: the time of day was lost, " + saved);
            }

            var dates = new SugarParameter("@dates", new[] { time.Date }) { IsArray = true };
            if (db.Ado.GetInt("select count(*) from unitdatetimearray where dates @> @dates", dates) != 1)
            {
                throw new Exception("unit error: date[] operator");
            }
        }
    }
}
