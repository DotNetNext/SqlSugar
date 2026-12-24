using SqlSugar;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace OrmTest
{
    public class UnitSqliteCommandDispose
    {
        public static void Init()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sqlite");
            var db = new SqlSugarClient(new ConnectionConfig()
            {
                ConnectionString = "DataSource=" + path + ";Pooling=False",
                DbType = DbType.Sqlite,
                IsAutoCloseConnection = true
            });
            db.Ado.ExecuteCommand("create table t(id int)");
            db.Ado.BeginTran();
            db.Ado.SqlQuery<int>("select id from t");
            //GC while the finalizer thread is busy: a command that was not disposed can no longer be reached by the connection
            //终结器线程忙碌时执行GC：未释放的Command无法再被连接释放
            MakeBlocker();
            GC.Collect();
            Entered.Wait(5000);
            try
            {
                db.Ado.CommitTran();
                File.Delete(path);//issue 1461: the file was still locked here
            }
            finally
            {
                Release.Set();
            }
        }

        static readonly ManualResetEventSlim Entered = new ManualResetEventSlim();
        static readonly ManualResetEventSlim Release = new ManualResetEventSlim();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void MakeBlocker() => new Blocker();

        class Blocker
        {
            ~Blocker()
            {
                Entered.Set();
                Release.Wait(5000);
            }
        }
    }
}
