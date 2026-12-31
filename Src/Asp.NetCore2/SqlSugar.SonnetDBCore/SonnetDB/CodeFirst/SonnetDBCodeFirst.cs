using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBCodeFirst : CodeFirstProvider
    {
        private bool hasCompositeKey;
        private string? currentTableName;

        protected override void ConvertColumns(List<DbColumnInfo> dbColumns)
        {
            base.ConvertColumns(dbColumns);
            hasCompositeKey |= dbColumns.Count(column => column.IsPrimarykey) > 1;
        }

        protected override void KeyAction(EntityColumnInfo item, DbColumnInfo dbColumn, out bool pkDiff, out bool idEntityDiff)
        {
            base.KeyAction(item, dbColumn, out pkDiff, out idEntityDiff);
            if (hasCompositeKey || !pkDiff || idEntityDiff || !dbColumn.IsPrimarykey)
                return;

            // Only CodeFirst's single-key removal needs the catalog name. Explicit DropConstraint stays literal.
            var qualifiedTableName = currentTableName ?? dbColumn.TableName;
            var (schemaName, tableName) = SplitQualifiedName(qualifiedTableName);
            var sql = "SELECT constraint_name FROM information_schema.table_constraints " +
                "WHERE table_name=@table AND constraint_type='PRIMARY KEY'";
            var parameters = new List<SugarParameter> { new("@table", tableName) };
            if (schemaName != null)
            {
                sql += " AND table_schema=@schema";
                parameters.Add(new SugarParameter("@schema", schemaName));
            }

            var names = Context.Ado.SqlQuery<string>(sql, parameters.ToArray());
            if (names.Count != 1)
                throw new InvalidOperationException("Expected one native SonnetDB primary constraint name.");
            Context.DbMaintenance.DropConstraint(qualifiedTableName, names[0]);
            pkDiff = false;
        }

        protected override void ChangeKey(EntityInfo entityInfo, string tableName, EntityColumnInfo item)
        {
            // SonnetDB currently has no ALTER identity-declaration contract. Never drop stored data to emulate it.
            throw new NotSupportedException("Changing an identity column declaration is not supported. SetAutoIncrementInitialValue only changes its next value.");
        }

        public override void ExistLogic(EntityInfo entityInfo)
        {
            // Native STRING/JSON/BLOB columns do not have a declared length.
            foreach (var column in entityInfo.Columns.Where(it => !it.IsIgnore))
            {
                if (IsUnbounded(column))
                {
                    column.Length = 0;
                }
            }

            hasCompositeKey = entityInfo.Columns.Count(column => !column.IsIgnore && column.IsPrimarykey) > 1;
            currentTableName = entityInfo.DbTableName;
            try
            {
                base.ExistLogic(entityInfo);
            }
            finally
            {
                currentTableName = null;
            }
        }

        protected override DbColumnInfo EntityColumnToDbColumn(
            EntityInfo entityInfo, string tableName, EntityColumnInfo item)
        {
            var column = base.EntityColumnToDbColumn(entityInfo, tableName, item);
            if (item.IsJson)
            {
                column.DataType = "JSON";
            }
            if (item.UnderType?.Name == "DateOnly" &&
                string.Equals(column.DataType, "Date", StringComparison.OrdinalIgnoreCase))
            {
                column.DataType = "DATETIME";
            }
            if (IsUnbounded(item))
            {
                column.Length = 0;
            }

            return column;
        }

        protected override bool IsNoSamgeType(EntityColumnInfo entityColumn, DbColumnInfo databaseColumn)
        {
            if (entityColumn.IsJson)
            {
                return !string.Equals(databaseColumn.DataType, "JSON", StringComparison.OrdinalIgnoreCase);
            }
            if (entityColumn.UnderType?.Name == "DateOnly" &&
                string.Equals(entityColumn.DataType, "Date", StringComparison.OrdinalIgnoreCase))
            {
                return !string.Equals(databaseColumn.DataType, "DATETIME", StringComparison.OrdinalIgnoreCase);
            }
            if (entityColumn.UnderType?.Name == "TimeOnly" &&
                string.Equals(entityColumn.DataType, "Time", StringComparison.OrdinalIgnoreCase))
            {
                return !string.Equals(databaseColumn.DataType, "TIME", StringComparison.OrdinalIgnoreCase);
            }

            return base.IsNoSamgeType(entityColumn, databaseColumn);
        }

        private static bool IsUnbounded(EntityColumnInfo column)
        {
            if (column.IsJson)
            {
                return true;
            }

            var isVariableLength = string.IsNullOrEmpty(column.DataType)
                ? column.UnderType == typeof(string) || column.UnderType == typeof(byte[])
                : column.DataType.Equals("STRING", StringComparison.OrdinalIgnoreCase) ||
                  column.DataType.Equals("BLOB", StringComparison.OrdinalIgnoreCase);
            return isVariableLength && column.Length <= 0;
        }

        private static (string? Schema, string Table) SplitQualifiedName(string tableName)
        {
            var parts = new List<string>();
            var start = 0;
            var quoted = false;
            for (var index = 0; index < tableName.Length; index++)
            {
                if (tableName[index] == '"') quoted = !quoted;
                else if (tableName[index] == '.' && !quoted)
                {
                    parts.Add(tableName[start..index]);
                    start = index + 1;
                }
            }

            parts.Add(tableName[start..]);
            var table = UnquoteIdentifier(parts[^1]);
            var schema = parts.Count > 1 ? UnquoteIdentifier(parts[^2]) : null;
            return (!string.IsNullOrEmpty(schema) ? schema : null, table);
        }

        private static string UnquoteIdentifier(string value)
        {
            value = value.Trim();
            return value.Length >= 2 && value[0] == '"' && value[^1] == '"'
                ? value[1..^1].Replace("\"\"", "\"")
                : value;
        }
    }
}
