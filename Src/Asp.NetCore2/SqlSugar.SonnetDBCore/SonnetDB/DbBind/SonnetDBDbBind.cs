using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

namespace SqlSugar.SonnetDB
{
    public sealed class SonnetDBDbBind : DbBindProvider
    {
        public static readonly List<KeyValuePair<string, CSharpDataType>> MappingTypesConst =
            new List<KeyValuePair<string, CSharpDataType>>
            {
                new KeyValuePair<string, CSharpDataType>("INT", CSharpDataType.@long),
                new KeyValuePair<string, CSharpDataType>("FLOAT", CSharpDataType.@double),
                new KeyValuePair<string, CSharpDataType>("DECIMAL", CSharpDataType.@decimal),
                new KeyValuePair<string, CSharpDataType>("NUMERIC", CSharpDataType.@decimal),
                new KeyValuePair<string, CSharpDataType>("BOOL", CSharpDataType.@bool),
                new KeyValuePair<string, CSharpDataType>("STRING", CSharpDataType.@string),
                new KeyValuePair<string, CSharpDataType>("DATETIME", CSharpDataType.DateTime),
                new KeyValuePair<string, CSharpDataType>("DATETIME2", CSharpDataType.DateTime),
                new KeyValuePair<string, CSharpDataType>("TIME", CSharpDataType.TimeSpan),
                new KeyValuePair<string, CSharpDataType>("BLOB", CSharpDataType.byteArray),
                new KeyValuePair<string, CSharpDataType>("JSON", CSharpDataType.@string)
            };

        public override List<KeyValuePair<string, CSharpDataType>> MappingTypes
        {
            get
            {
                var externalMappings = Context.CurrentConnectionConfig.ConfigureExternalServices?.AppendDataReaderTypeMappings;
                return externalMappings != null && externalMappings.Count > 0
                    ? externalMappings.Union(MappingTypesConst).ToList()
                    : MappingTypesConst;
            }
        }

        public override List<T> DataReaderToList<T>(Type type, IDataReader dataReader) =>
            base.DataReaderToList<T>(type, BindTime(type, dataReader));

        public override Task<List<T>> DataReaderToListAsync<T>(Type type, IDataReader dataReader) =>
            base.DataReaderToListAsync<T>(type, BindTime(type, dataReader));

        public override List<T> DataReaderToListNoUsing<T>(Type type, IDataReader dataReader) =>
            base.DataReaderToListNoUsing<T>(type, BindTime(type, dataReader));

        public override Task<List<T>> DataReaderToListNoUsingAsync<T>(Type type, IDataReader dataReader) =>
            base.DataReaderToListNoUsingAsync<T>(type, BindTime(type, dataReader));

        private IDataReader BindTime(Type type, IDataReader reader)
        {
            if (reader is not DbDataReader dbReader) return reader;

            // Keep the driver's TimeOnly for raw readers, DataTable and TimeOnly properties.
            bool[]? convert = null;
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (reader.GetFieldType(i) != typeof(TimeOnly)) continue;
                var target = type;
                if (type.IsClass && type != typeof(string) && !type.IsArray)
                {
                    var name = reader.GetName(i);
                    target = Context.EntityMaintenance.GetEntityInfo(type).Columns.FirstOrDefault(column =>
                        string.Equals(column.DbColumnName ?? column.PropertyName, name, StringComparison.OrdinalIgnoreCase))
                        ?.PropertyInfo?.PropertyType;
                }
                if (target != typeof(TimeSpan) && target != typeof(TimeSpan?)) continue;
                convert ??= new bool[reader.FieldCount];
                convert[i] = true;
            }
            return convert == null ? reader : new SonnetDBDataReader(dbReader, [], convert);
        }

        public override string GetDbTypeName(string csharpTypeName)
        {
            return csharpTypeName switch
            {
                "Byte[]" => "BLOB",
                "Int16" or "Int32" or "Int64" or "Byte" or "SByte" or "UInt16" or "UInt32" or "UInt64" => "INT",
                "Single" or "Double" => "FLOAT",
                "Decimal" => "DECIMAL",
                "Boolean" => "BOOL",
                "DateTime" or "DateTimeOffset" or "DateOnly" => "DATETIME",
                "TimeOnly" or "TimeSpan" => "TIME",
                "Guid" => "STRING",
                _ => "STRING"
            };
        }

        public override string GetConvertString(string dbTypeName)
        {
            return dbTypeName.ToUpperInvariant() switch
            {
                "INT" => "Convert.ToInt64",
                "FLOAT" => "Convert.ToDouble",
                "DECIMAL" or "NUMERIC" => "Convert.ToDecimal",
                "BOOL" => "Convert.ToBoolean",
                "STRING" or "JSON" => "Convert.ToString",
                "DATETIME" or "DATETIME2" => "Convert.ToDateTime",
                "TIME" => "TimeOnly.Parse",
                _ => base.GetConvertString(dbTypeName)
            };
        }

    }
}
