using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBFastBuilder : FastBuilder, IFastBuilder
    {
        private bool isStaging;
        private string? stagingTableName;
        private string? targetTableName;

        public override DbFastestProperties DbFastestProperties { get; set; } =
            new DbFastestProperties { IsMerge = true };

        private SonnetDBBulkScope? Bulk => (Context.Ado as SonnetDBProvider)?.Bulk;
        private SonnetDBProvider? Provider => Context.Ado as SonnetDBProvider;
        private bool KeepIdentity => Bulk?.OffIdentity ?? DbFastestProperties.IsOffIdentity;

        private void ProtectCallerTransaction() => Provider?.PreserveCallerTransactionOnClose();

        public async Task<int> ExecuteBulkCopyAsync(DataTable table)
        {
            if (table.Rows.Count == 0) return 0;
            var builder = Context.Queryable<object>().SqlBuilder;
            var columns = table.Columns.Cast<DataColumn>()
                .Where(column => isStaging || KeepIdentity || !FastEntityInfo.Columns.Any(entity =>
                    entity.IsIdentity && string.Equals(entity.DbColumnName, column.ColumnName, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            var defaultColumn = FastEntityInfo?.Columns.FirstOrDefault(column => !column.IsIgnore)?.DbColumnName
                ?? table.Columns.Cast<DataColumn>().FirstOrDefault()?.ColumnName;
            var useDefaultValues = columns.Length == 0;
            var names = useDefaultValues
                ? builder.GetTranslationColumnName(defaultColumn!)
                : string.Join(",", columns.Select(column => builder.GetTranslationColumnName(column.ColumnName)));
            var batchSize = Bulk?.BatchSize ?? DbFastestProperties.BatchSize;
            if (batchSize <= 0) batchSize = 1000;
            var ignoreDuplicates = Bulk?.IgnoreInsertError ?? DbFastestProperties.IsIgnoreInsertError;
            var result = 0;
            try
            {
                for (var start = 0; start < table.Rows.Count; start += batchSize)
                {
                    var parameters = new List<SugarParameter>();
                    var rows = new List<string>();
                    for (var row = start; row < Math.Min(start + batchSize, table.Rows.Count); row++)
                    {
                        if (useDefaultValues)
                        {
                            rows.Add("(DEFAULT)");
                            continue;
                        }

                        var values = new List<string>();
                        foreach (var column in columns)
                        {
                            var name = "@p" + parameters.Count;
                            var parameter = new SugarParameter(name, table.Rows[row][column]);
                            var entityColumn = FastEntityInfo?.Columns.FirstOrDefault(entity =>
                                string.Equals(entity.DbColumnName, column.ColumnName, StringComparison.OrdinalIgnoreCase));
                            if (entityColumn?.SqlParameterDbType is System.Data.DbType dbType)
                                parameter.DbType = dbType;
                            parameters.Add(parameter);
                            values.Add(name);
                        }
                        rows.Add("(" + string.Join(",", values) + ")");
                    }
                    result += await Context.Ado.ExecuteCommandAsync(
                        "INSERT INTO " + builder.GetTranslationTableName(table.TableName) +
                        " (" + names + ") VALUES " + string.Join(",", rows) +
                        (ignoreDuplicates ? " ON CONFLICT DO NOTHING" : ""), parameters.ToArray());
                }
                return result;
            }
            catch
            {
                ProtectCallerTransaction();
                DropStagingOnFailure();
                throw;
            }
            finally
            {
                CloseDb();
            }
        }

        public override async Task CreateTempAsync<T>(DataTable table)
        {
            // 仅复制输入列声明，不继承持久表主键、默认值或自增；工作表归当前连接。
            try
            {
                targetTableName = table.TableName;
                var builder = Context.Queryable<object>().SqlBuilder;
                var projection = string.Join(",", table.Columns.Cast<DataColumn>()
                    .Select(column => builder.GetTranslationColumnName(column.ColumnName)));
                table.TableName = "sonnet_bulk_" + Guid.NewGuid().ToString("N");
                stagingTableName = table.TableName;
                Provider?.TrackStagingTable(stagingTableName);
                await Context.Ado.ExecuteCommandAsync(
                    "CREATE TEMP TABLE " + builder.GetTranslationTableName(table.TableName) +
                    " AS SELECT " + projection + " FROM " + builder.GetTranslationTableName(targetTableName) +
                    " WHERE 1=0");
                isStaging = true;
            }
            catch
            {
                ProtectCallerTransaction();
                DropStagingOnFailure();
                throw;
            }
        }

        public override async Task<int> UpdateByTempAsync(string tableName, string tempName, string[] updateColumns, string[] whereColumns)
        {
            var builder = Context.Queryable<object>().SqlBuilder;
            var sets = string.Join(",", updateColumns.Select(column =>
                builder.GetTranslationColumnName(column) + "=TE." + builder.GetTranslationColumnName(column)));
            try
            {
                return await Context.Ado.ExecuteCommandAsync(
                    "UPDATE " + builder.GetTranslationTableName(targetTableName ?? tableName) + " AS TM SET " + sets +
                    " FROM " + builder.GetTranslationTableName(tempName) + " AS TE WHERE " + JoinKeys(whereColumns));
            }
            catch
            {
                ProtectCallerTransaction();
                DropStagingOnFailure();
                throw;
            }
        }

        public override async Task<int> Merge<T>(string tableName, DataTable table, EntityInfo entityInfo,
            string[] whereColumns, string[] updateColumns, List<T> datas)
        {
            var builder = Context.Queryable<object>().SqlBuilder;
            var columns = table.Columns.Cast<DataColumn>()
                .Where(column => KeepIdentity || !entityInfo.Columns.Any(entity => entity.IsIdentity &&
                    string.Equals(entity.DbColumnName, column.ColumnName, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (columns.Length == 0)
            {
                ProtectCallerTransaction();
                DropStagingOnFailure();
                throw new InvalidOperationException("BulkMerge cannot generate identity values for an identity-only table. Use OffIdentity or provide a non-identity column.");
            }

            var result = await UpdateByTempAsync(tableName, table.TableName, updateColumns, whereColumns);
            var names = string.Join(",", columns.Select(column => builder.GetTranslationColumnName(column.ColumnName)));
            var values = string.Join(",", columns.Select(column => "TE." + builder.GetTranslationColumnName(column.ColumnName)));
            try
            {
                result += await Context.Ado.ExecuteCommandAsync(
                    "INSERT INTO " + builder.GetTranslationTableName(tableName) + " (" + names + ") SELECT " + values +
                    " FROM " + builder.GetTranslationTableName(table.TableName) + " AS TE WHERE NOT EXISTS (SELECT 1 FROM " +
                    builder.GetTranslationTableName(tableName) + " AS TM WHERE " + JoinKeys(whereColumns) + ")");
            }
            catch
            {
                ProtectCallerTransaction();
                DropStagingOnFailure();
                throw;
            }
            return result;
        }

        private string JoinKeys(string[] columns)
        {
            var builder = Context.Queryable<object>().SqlBuilder;
            return string.Join(" AND ", columns.Select(column =>
                "TM." + builder.GetTranslationColumnName(column) + "=TE." + builder.GetTranslationColumnName(column)));
        }

        private void DropStagingOnFailure()
        {
            if (stagingTableName == null) return;
            try { Context.DbMaintenance.DropTable(stagingTableName); }
            catch { /* 保留原始批量执行错误。 */ }
        }
    }
}
