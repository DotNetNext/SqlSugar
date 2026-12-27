using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBBuilder : SqlBuilderProvider
    {
        public override string SqlTranslationLeft => "\"";
        public override string SqlTranslationRight => "\"";
        public override string SqlDateNow => "CURRENT_UTC_DATETIME()";
        public override string FullSqlDateNow => "SELECT CURRENT_UTC_DATETIME()";

        public override KeyValuePair<string, SugarParameter[]> ConditionalModelToSql(
            List<IConditionalModel> models, int beginIndex = 0)
        {
            // The insert difference log re-reads the row using stringified keys.
            if (InsertBuilder?.EntityInfo is { } entity && models != null)
            {
                foreach (var condition in models.OfType<ConditionalModel>())
                {
                    if (condition.ConditionalType != ConditionalType.Equal || condition.FieldValueConvertFunc != null)
                        continue;

                    var column = entity.Columns.FirstOrDefault(item =>
                        string.Equals(item.DbColumnName, condition.FieldName, StringComparison.OrdinalIgnoreCase));
                    var type = column?.PropertyInfo?.PropertyType;
                    if (type != null && type != typeof(string))
                        condition.FieldValueConvertFunc = value => UtilMethods.ChangeType2(value, type);
                }
            }
            return base.ConditionalModelToSql(models, beginIndex);
        }

        public override Type GetNullType(string tableName, string columnName)
        {
            var columnInfo = Context.DbMaintenance.GetColumnInfosByTableName(tableName?.Trim())
                .FirstOrDefault(column => string.Equals(column.DbColumnName, columnName?.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase));
            if (columnInfo == null) return null!;
            var typeName = Context.Ado.DbBind.GetCsharpTypeNameByDbTypeName(columnInfo.DataType);
            return UtilMethods.GetTypeByTypeName(typeName);
        }
    }
}
