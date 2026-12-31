using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using SqlSugar.VastbaseV5Core.Tools;

namespace SqlSugar
{
    // IInsertable<T> 须在基类列表重列：基类 InsertableProvider.UseSqlServer 非 virtual（:656），C# 的显式
    // 接口实现要求所在类型自身声明该接口；重列后其余接口成员仍映射到基类公开实现，行为不变。
    public class VastbaseV5Inserttable<T> : PostgreSQLInserttable<T>, IInsertable<T> where T : class, new()
    {
        private VastbaseV5Mode Mode => VastbaseV5Mode.Require(this.Context);

        public override int ExecuteReturnIdentity()
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish)
            {
                InsertBuilder.IsReturnIdentity = true;
                PreToSql();
                var sql = InsertBuilder.ToSqlString();
                RestoreMapping();
                var result = Ado.GetInt(sql, InsertBuilder.Parameters == null ? null : InsertBuilder.Parameters.ToArray());
                After(sql, result);
                return result;
            }
            return base.ExecuteReturnIdentity();
        }

        public override async System.Threading.Tasks.Task<int> ExecuteReturnIdentityAsync()
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish)
            {
                InsertBuilder.IsReturnIdentity = true;
                PreToSql();
                var sql = InsertBuilder.ToSqlString();
                RestoreMapping();
                var result = await Ado.GetIntAsync(sql, InsertBuilder.Parameters == null ? null : InsertBuilder.Parameters.ToArray());
                After(sql, result);
                return result;
            }
            return await base.ExecuteReturnIdentityAsync();
        }

        // 核心与用户均经 IInsertable<T> 分发（Interface/Insertable.cs:59）；基类非 virtual，故显式接口实现。
        // PG 模式落 base（InsertableProvider 抛 "UseSqlServer no support"，UseSqlServer 语义 = T-SQL 批量）。
        SqlServerBlukCopy IInsertable<T>.UseSqlServer()
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish)
            {
                if (this.InsertObjs != null && this.InsertObjs.Length > 0 && this.InsertObjs[0] is DataTable)
                {
                    var sourceDt = (DataTable)(object)this.InsertObjs[0];
                    // Babelfish：剥 identity 列走 auto-gen 默认（同 PG/SqlServer Fastest 默认）。SET IDENTITY_INSERT 已支持，但 Fastest 默认 auto-gen；opt-in 保留 identity 走 IsOffIdentity。
                    var dbCols = this.Context.DbMaintenance.GetColumnInfosByTableName(sourceDt.TableName);
                    if (dbCols != null)
                    {
                        var identityNames = dbCols.Where(c => c.IsIdentity).Select(c => c.DbColumnName).ToList();
                        foreach (var idCol in identityNames)
                        {
                            var colIndex = sourceDt.Columns.IndexOf(idCol);
                            if (colIndex >= 0)
                                sourceDt.Columns.RemoveAt(colIndex);
                        }
                    }
                    // DataTable 路径无实体元数据：FastEntityInfo 留空（与 pr1 同），identity/编码门按
                    // dt.TableName 解析目标表元数据。ExecuteBulkCopyAsync 为显式接口实现，须经 IFastBuilder 调用。
                    IFastBuilder fastBuilder = new VastbaseV5FastBuilder();
                    fastBuilder.Context = this.Context;
                    fastBuilder.ExecuteBulkCopyAsync(sourceDt).GetAwaiter().GetResult();
                    return new SqlServerBlukCopy();
                }
                PreToSql();
                var groupedList = InsertBuilder.DbColumnInfoList.GroupBy(it => it.TableId).ToList();
                if (groupedList.Count == 0)
                    return new SqlServerBlukCopy();
                var dt = new DataTable();
                dt.TableName = InsertBuilder.GetTableNameString;
                var entityCols = InsertBuilder.EntityInfo.Columns
                    .Where(c => c.DbColumnName != null)
                    .ToDictionary(c => c.DbColumnName);
                foreach (var col in groupedList.First())
                {
                    var type = typeof(object);
                    if (entityCols.ContainsKey(col.DbColumnName))
                    {
                        var propType = entityCols[col.DbColumnName].PropertyInfo?.PropertyType;
                        if (propType != null)
                        {
                            var underlying = Nullable.GetUnderlyingType(propType);
                            type = underlying ?? propType;
                        }
                    }
                    else
                    {
                        type = col.Value?.GetType() ?? typeof(object);
                    }
                    dt.Columns.Add(col.DbColumnName, type);
                }
                foreach (var rowGroup in groupedList)
                {
                    var dr = dt.NewRow();
                    foreach (var col in rowGroup)
                    {
                        var val = col.Value;
                        if (val is DateTime dtVal && dtVal < System.Data.SqlTypes.SqlDateTime.MinValue.Value)
                            val = System.Data.SqlTypes.SqlDateTime.MinValue.Value;
                        dr[col.DbColumnName] = val ?? DBNull.Value;
                    }
                    dt.Rows.Add(dr);
                }
                // 实体路径：FastEntityInfo = 插入实体（装载侧统一经基类 FastEntityInfo 读实体）。
                // DbFastestProperties 显式赋值（装配点赋值优先于 FastBuilder 的按需计算）：
                // IsOffIdentity 取 InsertBuilder.IsOffIdentity——PreToSql 仅在 OffIdentity 时保留 identity 列，
                // 显式赋值保证该列不被 FastBuilder 再剥一次（与 pr1 行为一致：COPY 带显式 identity 值）；
                // HasOffsetTime 与 Babelfish 模式对齐（TDS 层 DateTimeOffset 直写）。
                IFastBuilder fastBuilder2 = new VastbaseV5FastBuilder(InsertBuilder.EntityInfo)
                {
                    Context = this.Context,
                    DbFastestProperties = new DbFastestProperties
                    {
                        HasOffsetTime = true,
                        IsOffIdentity = InsertBuilder.IsOffIdentity,
                    },
                };
                fastBuilder2.ExecuteBulkCopyAsync(dt).GetAwaiter().GetResult();
                return new SqlServerBlukCopy();
            }
            return base.UseSqlServer();
        }
    }
}