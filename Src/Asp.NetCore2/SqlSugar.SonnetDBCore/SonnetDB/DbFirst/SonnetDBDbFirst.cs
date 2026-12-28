using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBDbFirst : DbFirstProvider, IDbFirst
    {
        private readonly Dictionary<string, DbColumnInfo> defaults = new();
        private static readonly string PropertyDefault = DefaultToken(DbFirstTemplate.KeyPropertyName);
        private bool createAttributes;

        public SonnetDBDbFirst()
        {
            // Let SqlSugar select the columns, constructor and property names. Only substitute
            // SonnetDB literals after template expansion so SQL text cannot become template syntax.
            base.SettingConstructorTemplate(PrepareConstructor);
            base.CreatedReplaceClassString(ApplyDefaults);
        }

        private static string PrepareConstructor(string template) =>
            template.Replace(DbFirstTemplate.KeyDefaultValue, PropertyDefault);

        IDbFirst IDbFirst.IsCreateAttribute(bool isCreateAttribute)
        {
            createAttributes = isCreateAttribute;
            base.IsCreateAttribute(isCreateAttribute);
            return this;
        }

        IDbFirst IDbFirst.SettingConstructorTemplate(Func<string, string> func) =>
            base.SettingConstructorTemplate(template =>
                PrepareConstructor(func(template.Replace(PropertyDefault, DbFirstTemplate.KeyDefaultValue))));

        IDbFirst IDbFirst.CreatedReplaceClassString(Func<string, string> replaceClassStringFunc) =>
            base.CreatedReplaceClassString(source => replaceClassStringFunc(ApplyDefaults(source)));

        private static string DefaultToken(string property) => $"<SonnetDB.Default:{property}>";

        private string ApplyDefaults(string source)
        {
            foreach (var (token, column) in defaults)
            {
                if (source.Contains(token, StringComparison.Ordinal))
                    source = source.Replace(token, DefaultExpression(column));
            }
            defaults.Clear();
            return source;
        }

        protected override string GetPropertyTypeName(DbColumnInfo column)
        {
            if (!column.IsIdentity && column.DefaultValue != null)
            {
                var property = Context.MappingColumns?.FirstOrDefault(mapping =>
                    mapping.DbColumnName == column.DbColumnName &&
                    mapping.EntityName == Context.EntityMaintenance.GetEntityName(column.TableName))?.PropertyName;
                defaults[DefaultToken(property ?? column.DbColumnName)] = column;
            }

            if (column.DataType.Equals("TIME", StringComparison.OrdinalIgnoreCase))
            {
                return column.IsNullable ? "TimeOnly?" : "TimeOnly";
            }

            // The shared DbFirst template recognizes JSON attributes by this prefix.
            if (createAttributes && column.DataType.Equals("JSON", StringComparison.OrdinalIgnoreCase))
            {
                column.DataType = "json";
            }

            return base.GetPropertyTypeName(column);
        }

        private static string DefaultExpression(DbColumnInfo column)
        {
            var value = column.DefaultValue.Trim();
            if (value.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            {
                return "null";
            }
            // Native metadata quotes the function identifier, e.g. "CURRENT_DATETIME"().
            var function = value.EndsWith("()", StringComparison.Ordinal)
                ? value.Substring(0, value.Length - 2).Trim('"')
                : value;
            var isDateTime = column.DataType.ToUpperInvariant() is "DATETIME" or "DATETIME2";
            if (isDateTime && function.Equals("CURRENT_UTC_DATETIME", StringComparison.OrdinalIgnoreCase))
            {
                return "DateTime.UtcNow";
            }
            if (isDateTime &&
                (function.Equals("CURRENT_DATETIME", StringComparison.OrdinalIgnoreCase) ||
                 function.Equals("CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) || value == "DateTime.Now"))
            {
                return "DateTime.Now";
            }
            if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
            {
                value = value.Substring(1, value.Length - 2).Replace("''", "'");
            }

            var literal = JsonSerializer.Serialize(value);
            const string invariant = "System.Globalization.CultureInfo.InvariantCulture";
            return column.DataType.ToUpperInvariant() switch
            {
                "INT" => $"long.Parse({literal}, {invariant})",
                "FLOAT" => $"double.Parse({literal}, {invariant})",
                "DECIMAL" or "NUMERIC" => $"decimal.Parse({literal}, {invariant})",
                "BOOL" when value == "1" => "true",
                "BOOL" when value == "0" => "false",
                "BOOL" => $"bool.Parse({literal})",
                "STRING" or "JSON" => literal,
                "DATETIME" or "DATETIME2" => $"DateTime.Parse({literal}, {invariant}, System.Globalization.DateTimeStyles.RoundtripKind)",
                "TIME" => $"TimeOnly.Parse({literal}, {invariant})",
                _ => throw new NotSupportedException($"Cannot generate a default for SonnetDB type {column.DataType}.")
            };
        }
    }
}
