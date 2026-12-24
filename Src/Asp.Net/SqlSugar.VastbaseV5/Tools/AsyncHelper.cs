using System;
using System.Data.Common;
using System.Threading.Tasks;

namespace SqlSugar.VastbaseV5Core.Tools
{
    /// <summary>.NET Framework 的 DbTransaction 没有 CommitAsync / RollbackAsync（.NET Core 起才有），载荷统一走这两个扩展。</summary>
    internal static class AsyncHelper
    {
        public static async Task RollbackAsync(this DbTransaction db)
        {
            db.Rollback();
            await Task.Delay(0);
        }

        public static async Task CommitAsync(this DbTransaction db)
        {
            db.Commit();
            await Task.Delay(0);
        }
    }
}
