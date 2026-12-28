using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBInsertBuilder : InsertBuilder
    {
        public int DefaultValueRowCount { get; set; }
        internal int[]? IncludedRowIndices { get; set; }

        public override string SqlTemplate => "INSERT INTO {0} ({1}) VALUES ({2})" + (IsReturnIdentity ? " RETURNING $PrimaryKey" : "");
        public override Func<string, string, string> ConvertInsertReturnIdFunc { get; set; } =
            (name, sql) => sql.Trim().TrimEnd(';') + " RETURNING " + name;

        public override string ToSqlString()
        {
            if (IsNoInsertNull)
            {
                DbColumnInfoList = DbColumnInfoList.Where(column => column.Value != null).ToList();
            }

            var groupedRows = DbColumnInfoList
                .GroupBy(column => column.TableId)
                .ToDictionary(group => group.Key, group => group.ToList());
            var rowIndices = IncludedRowIndices ?? (DefaultValueRowCount > 0
                ? Enumerable.Range(0, DefaultValueRowCount).ToArray()
                : groupedRows.Keys.OrderBy(index => index).ToArray());
            var rows = rowIndices
                .Select(index => groupedRows.TryGetValue(index, out var row) ? row : new List<DbColumnInfo>())
                .ToList();
            var rowCount = rows.Count;
            var allColumns = rows.SelectMany(row => row)
                .GroupBy(column => column.DbColumnName, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
            if (rowCount == 0)
            {
                return "SELECT 0 WHERE 1=0";
            }
            if (allColumns.Count == 0)
            {
                var statement = "INSERT INTO " + GetTableNameString;
                if (rowCount > 1)
                {
                    // A single RETURNING clause must cover every input, including identity-only tables.
                    var column = EntityInfo?.Columns.FirstOrDefault(item => !item.IsIgnore);
                    if (column != null)
                    {
                        var name = Builder.GetTranslationColumnName(column.DbColumnName);
                        statement += " (" + name + ") VALUES " + string.Join(",", Enumerable.Repeat("(DEFAULT)", rowCount));
                    }
                    else
                    {
                        statement += " DEFAULT VALUES";
                    }
                }
                else
                {
                    statement += " DEFAULT VALUES";
                }
                return IsReturnIdentity ? statement + " RETURNING $PrimaryKey" : statement;
            }
            var columns = string.Join(",", allColumns.Select(column => Builder.GetTranslationColumnName(column.DbColumnName)));
            if (rowCount == 1 && DefaultValueRowCount <= 1)
            {
                var values = string.Join(",", allColumns.Select(column =>
                {
                    var valueColumn = rows[0].FirstOrDefault(item =>
                        string.Equals(item.DbColumnName, column.DbColumnName, StringComparison.OrdinalIgnoreCase));
                    return valueColumn == null
                        ? "DEFAULT"
                        : base.GetDbColumn(valueColumn, Builder.SqlParameterKeyWord + valueColumn.DbColumnName);
                }));
                ActionMinDate();
                return string.Format(SqlTemplate, GetTableNameString, columns, values);
            }

            var sql = new StringBuilder("INSERT INTO " + GetTableNameString + " (" + columns + ") VALUES ");
            for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                if (rowIndex > 0) sql.Append(',');
                sql.Append('(');
                sql.Append(string.Join(",", allColumns.Select((column, columnIndex) =>
                {
                    var valueColumn = rows[rowIndex].FirstOrDefault(item =>
                        string.Equals(item.DbColumnName, column.DbColumnName, StringComparison.OrdinalIgnoreCase));
                    return valueColumn == null ? "DEFAULT" : GetBatchColumn(valueColumn, rowIndex, columnIndex);
                })));
                sql.Append(')');
            }
            if (IsReturnIdentity) sql.Append(" RETURNING $PrimaryKey");
            ActionMinDate();
            return sql.ToString();
        }

        private string GetBatchColumn(DbColumnInfo column, int rowIndex, int columnIndex)
        {
            var name = Builder.SqlParameterKeyWord + "Insert_" + rowIndex + "_" + columnIndex;
            var sql = base.GetDbColumn(column, name);
            if (sql == name)
            {
                var parameter = new SugarParameter(name, column.Value, column.PropertyType)
                {
                    IsJson = column.IsJson,
                    IsArray = column.IsArray
                };
                if (column.SqlParameterDbType is System.Data.DbType dbType) parameter.DbType = dbType;
                if (column.IsJson) Builder.ChangeJsonType(parameter);
                Parameters.Add(parameter);
            }
            return sql;
        }
    }
}
