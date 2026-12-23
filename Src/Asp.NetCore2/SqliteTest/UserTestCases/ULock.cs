using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OrmTest
{
    public class ULock
    {
        public static void Init()
        {
            var db = NewUnitTest.Db;
            db.CodeFirst.InitTables<ULockEntity>();
            db.DbMaintenance.TruncateTable<ULockEntity>();
            var id = db.Insertable(new ULockEntity()
            {
                Name = "oldName",
            }).ExecuteReturnIdentity();

            var data = db.Updateable(new ULockEntity()
            {
                Id = id,
                Name = "newname",
                Ver = 0
            }).ExecuteCommandWithOptLock();
            if (data != 1) { throw new Exception("unit error"); };
            var data2 = db.Updateable(new ULockEntity()
            {
                Id = id,
                Name = "newname2",
                Ver = 0
            }).ExecuteCommandWithOptLock();
            if (data2 != 0) { throw new Exception("unit error"); };

            Check(db, (it, isThrow) => db.Updateable(it).ExecuteCommandWithOptLock(isThrow), isUpdateOther: true);

            // Restricting the updated columns must not switch the lock off
            Check(db, (it, isThrow) => db.Updateable(it).UpdateColumns(x => new { x.Name }).ExecuteCommandWithOptLock(isThrow));
            Check(db, (it, isThrow) => db.Updateable(it).UpdateColumns(new string[] { "Name" }).ExecuteCommandWithOptLock(isThrow));
            Check(db, (it, isThrow) => db.Updateable(it).UpdateColumns(x => new { x.Name }).ExecuteCommandWithOptLockAsync(isThrow).GetAwaiter().GetResult());
            Check(db, (it, isThrow) => db.Updateable(it).UpdateColumns(x => new { x.Name }).WhereColumns(x => x.Id).ExecuteCommandWithOptLock(isThrow));
            Check(db, (it, isThrow) => db.Updateable(it).UpdateColumns(x => new { x.Name }).IgnoreColumns(x => new { x.Ver }).ExecuteCommandWithOptLock(isThrow));
            Check(db, (it, isThrow) =>
            {
                var name = it.Name;
                it.Name = "";
                db.Tracking(it);
                it.Name = name;
                try
                {
                    return db.Updateable(it).ExecuteCommandWithOptLock(isThrow);
                }
                finally
                {
                    db.ClearTracking();
                }
            });
        }

        private static void Check(SqlSugar.SqlSugarClient db, Func<ULockEntity, bool, int> update, bool isUpdateOther = false)
        {
            db.DbMaintenance.TruncateTable<ULockEntity>();
            var id = db.Insertable(new ULockEntity() { Name = "oldName", Other = "old" }).ExecuteReturnIdentity();
            var first = db.Queryable<ULockEntity>().InSingle(id);
            var second = db.Queryable<ULockEntity>().InSingle(id);

            first.Name = "first";
            first.Other = "new";
            if (update(first, false) != 1) { throw new Exception("unit error"); };
            var row = db.Queryable<ULockEntity>().InSingle(id);
            if (row.Name != "first" || row.Other != (isUpdateOther ? "new" : "old") || row.Ver == 0 || row.Ver != first.Ver) { throw new Exception("unit error"); };

            // "second" was read before "first" was saved, so it must be rejected
            second.Name = "second";
            if (update(second, false) != 0) { throw new Exception("unit error"); };
            var isError = false;
            try
            {
                update(second, true);
            }
            catch (SqlSugar.VersionExceptions)
            {
                isError = true;
            }
            if (!isError) { throw new Exception("unit error"); };
            if (db.Queryable<ULockEntity>().InSingle(id).Name != "first") { throw new Exception("unit error"); };

            // "first" holds the current version and can be saved again
            first.Name = "first again";
            if (update(first, true) != 1) { throw new Exception("unit error"); };
        }

        public class ULockEntity
        {
            [SqlSugar.SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
            public int Id { get; set; }
            public string Name { get; set; }
            [SqlSugar.SugarColumn(IsNullable = true)]
            public string Other { get; set; }
            [SqlSugar.SugarColumn(IsEnableUpdateVersionValidation = true)]
            public long Ver { get; set; }
        }
    }
}
