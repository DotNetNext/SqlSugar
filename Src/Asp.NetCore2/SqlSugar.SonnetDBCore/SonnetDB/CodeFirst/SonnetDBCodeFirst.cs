using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBCodeFirst : CodeFirstProvider
    {
        private bool hasCompositeKey;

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
            var names = Context.Ado.SqlQuery<string>(
                "SELECT constraint_name FROM information_schema.table_constraints WHERE table_name=@table AND constraint_type='PRIMARY KEY'",
                new SugarParameter("@table", dbColumn.TableName));
            if (names.Count != 1)
                throw new InvalidOperationException("Expected one native SonnetDB primary constraint name.");
            Context.DbMaintenance.DropConstraint(dbColumn.TableName, names[0]);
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
            base.ExistLogic(entityInfo);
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

            return string.IsNullOrEmpty(column.DataType)
                ? column.UnderType == typeof(string) || column.UnderType == typeof(byte[]) || column.IsJson
                : column.DataType.Equals("STRING", StringComparison.OrdinalIgnoreCase) ||
                  column.DataType.Equals("JSON", StringComparison.OrdinalIgnoreCase) ||
                  column.DataType.Equals("BLOB", StringComparison.OrdinalIgnoreCase);
        }
    }
}
