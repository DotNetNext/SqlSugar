using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SqlSugar.VastbaseV5Core.Tools;

namespace SqlSugar
{
    public class VastbaseV5UpdateBuilder : PostgreSQLUpdateBuilder
    {
        private VastbaseV5Mode Mode => VastbaseV5Mode.Require(this.Context);

        public override string ToSqlString()
        {
            var mode = Mode;
            var isBabelfish = mode != null && mode.IsBabelfish;
            if (isBabelfish)
            {
                FixEnumStringParameters();
            }
            if (SetValues.IsValuable())
            {
                for (int i = 0; i < SetValues.Count; i++)
                {
                    var sv = SetValues[i];
                    foreach (var col in DbColumnInfoList)
                    {
                        var translated = Builder.GetTranslationColumnName(col.DbColumnName);
                        if (sv.Key.Equals(translated, StringComparison.OrdinalIgnoreCase) && sv.Key != translated)
                        {
                            SetValues[i] = new KeyValuePair<string, string>(translated, sv.Value);
                            break;
                        }
                    }
                }
            }
            // 批量路径（多行或 IsListUpdate）才产出 VALUES 全列 CAST：先于 base 取目录精度，base
            // TomultipleSqlString 的同一查询随即命中缓存，不增加 DB 往返（见 GetNumericColumnPrecisions）。
            var numericPrecisions = isBabelfish && IsBatchUpdatePath()
                ? GetNumericColumnPrecisions()
                : null;
            var sql = base.ToSqlString();
            if (isBabelfish)
            {
                // 事后重写走同一 pipeline 入口（各步自检前置条件：UPDATE SQL 通常只触发
                // NormalizeCastTypes 与 ApplyNumericPrecision；SET 表达式若含 DATE_PART/EXISTS 等特征，
                // 同样会被转换或按漂移规则抛错）。
                sql = VastbaseV5BabelfishRewritePipeline.Apply(sql, new VastbaseV5BabelfishRewritePipeline.RewriteContext
                {
                    NumericColumnPrecisions = numericPrecisions,
                });
            }
            return sql;
        }

        // UpdateServerTime 同 InsertServerTime（见 VastbaseV5InsertBuilder）：base GetDate()
        // 按构造默认 PG 方言生成 NOW()，Babelfish 兼容模式(TDS) 须显式 GETDATE()。
        public override string GetDbColumn(DbColumnInfo columnInfo, object name)
        {
            if (columnInfo.UpdateServerTime)
                return Mode.IsBabelfish ? "GETDATE()" : "NOW()";
            return base.GetDbColumn(columnInfo, name);
        }

        // 镜像 base UpdateBuilder.ToSqlString 的分派：按 TableId 分组仅 1 组且 IsListUpdate==null 走单行
        // ToSingleSqlString（无 VALUES CAST），否则走 TomultipleSqlString（VALUES 全列 CAST）。
        private bool IsBatchUpdatePath()
        {
            if (DbColumnInfoList == null || DbColumnInfoList.Count == 0) return false;
            if (IsListUpdate != null) return true;
            return DbColumnInfoList.GroupBy(it => it.TableId).Count() > 1;
        }

        // 批量 UPDATE VALUES 全列 CAST 的精度表（列名 → (Length, DecimalDigits)，仅 Length > 0），交管道
        // ApplyNumericPrecision 按位改写 CAST(x AS numeric|decimal) → numeric(p,s)/decimal(p,s)。Babelfish(TDS)
        // 下无精度 numeric 按 decimal(18,0) 解析会静默舍入小数位（18.7545 落库成 19.0000）；PG 原生模式不变。
        // 两层来源（后者覆盖前者）：
        //   ① EntityInfo：[SugarColumn] 的 Length/DecimalDigits，无 DB 访问；
        //   ② 目录元数据 Context.DbMaintenance.GetColumnInfosByTableName(GetTableNameStringNoWith)——与 base
        //      TomultipleSqlString 取 dbType 的是同一查询、同一缓存键（先于 base 调用，base 随即命中缓存，
        //      不增 DB 往返）；VastbaseV5DbMaintenance 对 decimal/numeric 已把 Length 映射为 precision、
        //      DecimalDigits 映射为 scale，未标注精度的实体列同样得到显式精度（pr1 GetCastDbType 的口径）。
        private IDictionary<string, (int Length, int DecimalDigits)> GetNumericColumnPrecisions()
        {
            var result = new Dictionary<string, (int Length, int DecimalDigits)>(StringComparer.OrdinalIgnoreCase);
            var entityInfo = this.EntityInfo;
            if (entityInfo != null && entityInfo.Columns != null)
            {
                foreach (var column in entityInfo.Columns)
                {
                    if (column == null || column.Length <= 0 || string.IsNullOrEmpty(column.DbColumnName)) continue;
                    result[StripIdentifier(column.DbColumnName)] = (column.Length, column.DecimalDigits);
                }
            }
            var tableColumns = this.Context.DbMaintenance.GetColumnInfosByTableName(GetTableNameStringNoWith);
            if (tableColumns != null)
            {
                foreach (var column in tableColumns)
                {
                    if (column == null || column.Length <= 0 || string.IsNullOrEmpty(column.DbColumnName)) continue;
                    result[StripIdentifier(column.DbColumnName)] = (column.Length, column.DecimalDigits);
                }
            }
            return result;
        }

        private static string StripIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            return name.Trim().TrimStart('[', '"').TrimEnd(']', '"');
        }

        protected override string GetJoinUpdate(string columnsString, ref string whereString)
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish)
            {
                var tableName = Builder.GetTranslationColumnName(this.TableName);
                this.TableName = Builder.GetTranslationColumnName(this.ShortName);
                var joinString = string.Format(" FROM {0} {1} ", tableName, Builder.GetTranslationColumnName(this.ShortName));
                foreach (var item in this.JoinInfos)
                {
                    joinString += string.Format("\r\n JOIN {0}  {1} ON {2} ",
                        Builder.GetTranslationColumnName(item.TableName),
                        Builder.GetTranslationColumnName(item.ShortName),
                        item.JoinWhere);
                }
                whereString = joinString + "\r\n" + whereString;
                return string.Format(SqlTemplate, GetTableNameString, columnsString, whereString);
            }
            return base.GetJoinUpdate(columnsString, ref whereString);
        }

        private void FixEnumStringParameters()
        {
            if (this.EntityInfo == null || this.SetValues == null || this.Parameters == null) return;

            var enumStringCols = this.EntityInfo.Columns
                .Where(c => c.PropertyInfo != null
                    && UtilMethods.GetUnderType(c.PropertyInfo.PropertyType).IsEnum()
                    && c.DataType != null
                    && IsStringDataType(c.DataType))
                .ToList();
            if (!enumStringCols.Any()) return;

            foreach (var column in enumStringCols)
            {
                var colKey = Builder.GetTranslationColumnName(column.DbColumnName);
                var propKey = Builder.GetTranslationColumnName(column.PropertyName);
                KeyValuePair<string, string>? matchingSV = null;
                foreach (var sv in this.SetValues)
                {
                    if (sv.Key == colKey || sv.Key == propKey
                        || Builder.GetNoTranslationColumnName(sv.Key).Equals(column.DbColumnName, StringComparison.OrdinalIgnoreCase)
                        || Builder.GetNoTranslationColumnName(sv.Key).Equals(column.PropertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchingSV = sv;
                        break;
                    }
                }
                if (matchingSV == null) continue;

                var svValue = matchingSV.Value.Value;
                // Extract parameter names from the SetValue SQL fragment (e.g., "[type]=@Const0" → "@Const0")
                var paramMatches = Regex.Matches(svValue, @"@\w+");
                foreach (System.Text.RegularExpressions.Match pm in paramMatches)
                {
                    var paramName = pm.Value;
                    var param = this.Parameters.FirstOrDefault(p => p.ParameterName == paramName);
                    if (param != null && param.Value is long longVal)
                    {
                        var enumType = UtilMethods.GetUnderType(column.PropertyInfo.PropertyType);
                        try
                        {
                            var enumObj = System.Enum.ToObject(enumType, longVal);
                            param.Value = enumObj.ToString();
                            param.DbType = System.Data.DbType.String;
                        }
                        catch { }
                    }
                }
            }

            // Also fix entity-based update parameters (from DbColumnInfoList, not SetValues)
            foreach (var column in enumStringCols)
            {
                var colInfo = this.DbColumnInfoList?.FirstOrDefault(c =>
                    c.PropertyName.Equals(column.PropertyName, StringComparison.OrdinalIgnoreCase)
                    || c.DbColumnName.Equals(column.DbColumnName, StringComparison.OrdinalIgnoreCase));
                if (colInfo == null || colInfo.Value == null) continue;
                if (colInfo.Value is long longVal)
                {
                    var enumType = UtilMethods.GetUnderType(column.PropertyInfo.PropertyType);
                    try
                    {
                        var enumObj = System.Enum.ToObject(enumType, longVal);
                        colInfo.Value = enumObj.ToString();
                    }
                    catch { }
                }
            }
        }

        private static bool IsStringDataType(string dataType)
        {
            if (string.IsNullOrEmpty(dataType)) return false;
            var dt = dataType.ToLowerInvariant();
            return dt.Contains("varchar") || dt.Contains("nvarchar")
                || dt.Contains("char") || dt.Contains("nchar")
                || dt.Contains("text") || dt.Contains("ntext");
        }
    }
}