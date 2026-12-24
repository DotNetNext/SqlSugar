using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SqlSugar
{
    /// <summary>
    /// 数组回读装饰器（Babelfish 兼容模式专用）：包裹驱动 DbDataReader，对实体的 IsArray 列把 text 形态的
    /// PG 数组字面量（"{1,2}"，写侧见 VastbaseV5Provider.FormatPgArrayLiteral）经 VastbaseV5PgArrayParser
    /// 还原为目标数组类型；其余成员一律转发内层读取器。
    /// 继承 DbDataReader 而非裸 IDataReader 包装：核心异步路径对读取器强转 (DbDataReader)
    /// （DbBindAccessory.GetReadAsync / GetArrayListAsync / GetKeyValueListAsync / GetValueTypeListAsync）。
    /// 数组列判定按序号惰性解析：首次取值时 GetName(i) 查实体数组列表并缓存，Select 投影未带出数组列时即纯转发。
    /// 释放：核心 using(dataReader) 释放的是本包装器（QueryableHelper.GetData 不持 using），故 Dispose/Close/DisposeAsync 均释放内层。
    /// </summary>
    public sealed class VastbaseV5ArrayDataReader : DbDataReader
    {
        // 已解析且非数组列的哨兵（与 null=尚未解析 区分）
        private static readonly Type _notArray = typeof(void);

        private readonly DbDataReader _inner;
        // 列名（不区分大小写）→ 数组元素类型；键同时登记 DbColumnName 与 PropertyName（实体构建器对二者任一与 ReaderKeys 匹配）
        private readonly Dictionary<string, Type> _arrayElementTypes;
        // 序号 → 元素类型 / _notArray / null(未解析)；NextResult 后按新结果集重建
        private Type[] _ordinalElementTypes;

        /// <param name="inner">驱动读取器</param>
        /// <param name="arrayElementTypes">数组列名 → 元素类型（键比较不区分大小写）</param>
        public VastbaseV5ArrayDataReader(DbDataReader inner, IDictionary<string, Type> arrayElementTypes)
        {
            _inner = inner;
            _arrayElementTypes = new Dictionary<string, Type>(arrayElementTypes, StringComparer.OrdinalIgnoreCase);
            _ordinalElementTypes = new Type[inner.FieldCount];
        }

        /// <summary>
        /// 按实体元数据包装：从 EntityMaintenance 取实体的 IsArray 列（列名 → 元素类型）构造装饰器；
        /// 实体无数组列（或元数据不可得）时原样返回 inner，零开销直通。
        /// </summary>
        public static DbDataReader Wrap(DbDataReader inner, SqlSugarProvider context, Type entityType)
        {
            var columns = context?.EntityMaintenance?.GetEntityInfo(entityType)?.Columns;
            if (columns == null || columns.Count == 0) return inner;
            Dictionary<string, Type> arrayElementTypes = null;
            foreach (var column in columns)
            {
                if (!column.IsArray) continue;
                var elementType = GetElementType(column.PropertyInfo?.PropertyType);
                if (elementType == null) continue; // 元素类型不可判定：不接管该列，保持驱动原值
                if (arrayElementTypes == null) arrayElementTypes = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
                arrayElementTypes[column.DbColumnName ?? column.PropertyName] = elementType;
                if (!string.IsNullOrEmpty(column.PropertyName)) arrayElementTypes[column.PropertyName] = elementType;
            }
            if (arrayElementTypes == null) return inner;
            return new VastbaseV5ArrayDataReader(inner, arrayElementTypes);
        }

        // IsArray 列属性类型 → 数组元素类型。非数组属性（IEnumerable<T>/List<T> 等标记 IsArray）取枚举元素类型；
        // 解析不出返回 null（Array.CreateInstance(null) 会抛 ArgumentNullException，调用方跳过）。
        private static Type GetElementType(Type propertyType)
        {
            if (propertyType == null) return null;
            var elementType = propertyType.GetElementType();
            if (elementType != null) return elementType;
            foreach (var interfaceType in propertyType.GetInterfaces())
            {
                if (interfaceType.IsGenericType && interfaceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    return interfaceType.GetGenericArguments()[0];
            }
            return null;
        }

        #region 数组列还原（取值入口：GetValue / 两个索引器 / GetValues / GetFieldValue）

        // 序号 i 是否为实体数组列；首次访问按列名查表并缓存
        private bool TryGetArrayElementType(int ordinal, out Type elementType)
        {
            elementType = null;
            if (ordinal < 0 || ordinal >= _ordinalElementTypes.Length) return false;
            var cached = _ordinalElementTypes[ordinal];
            if (cached == null)
            {
                cached = _arrayElementTypes.TryGetValue(_inner.GetName(ordinal), out var found) ? found : _notArray;
                _ordinalElementTypes[ordinal] = cached;
            }
            if (ReferenceEquals(cached, _notArray)) return false;
            elementType = cached;
            return true;
        }

        // 仅 string 值（PG 数组字面量文本）才还原；DBNull、驱动原生数组等原样返回
        private object ConvertArray(int ordinal, object value)
        {
            if (value is string text && TryGetArrayElementType(ordinal, out var elementType))
                return VastbaseV5PgArrayParser.Parse(text, elementType);
            return value;
        }

        public override object GetValue(int ordinal)
        {
            return ConvertArray(ordinal, _inner.GetValue(ordinal));
        }

        public override object this[int ordinal]
        {
            get { return GetValue(ordinal); }
        }

        public override object this[string name]
        {
            get { return GetValue(GetOrdinal(name)); }
        }

        public override int GetValues(object[] values)
        {
            var count = _inner.GetValues(values);
            for (int i = 0; i < count; i++)
            {
                values[i] = ConvertArray(i, values[i]);
            }
            return count;
        }

        // 数组列经基类实现取值（基类走本类 GetValue，空值/可空语义由基类统一处理）；其余列转发驱动实现
        public override T GetFieldValue<T>(int ordinal)
        {
            if (TryGetArrayElementType(ordinal, out _)) return base.GetFieldValue<T>(ordinal);
            return _inner.GetFieldValue<T>(ordinal);
        }

        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken)
        {
            if (TryGetArrayElementType(ordinal, out _)) return base.GetFieldValueAsync<T>(ordinal, cancellationToken);
            return _inner.GetFieldValueAsync<T>(ordinal, cancellationToken);
        }

        #endregion

        #region 多结果集（序号缓存随结果集重建）

        public override bool NextResult()
        {
            var result = _inner.NextResult();
            _ordinalElementTypes = new Type[_inner.FieldCount];
            return result;
        }

        public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            var result = await _inner.NextResultAsync(cancellationToken);
            _ordinalElementTypes = new Type[_inner.FieldCount];
            return result;
        }

        #endregion

        #region 转发：属性

        public override int Depth => _inner.Depth;
        public override int FieldCount => _inner.FieldCount;
        public override bool HasRows => _inner.HasRows;
        public override bool IsClosed => _inner.IsClosed;
        public override int RecordsAffected => _inner.RecordsAffected;
        public override int VisibleFieldCount => _inner.VisibleFieldCount;

        #endregion

        #region 转发：读取推进（无 CancellationToken 的 ReadAsync/IsDBNullAsync/NextResultAsync 为基类非虚便捷重载，经此分发）

        public override bool Read()
        {
            return _inner.Read();
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(cancellationToken);
        }

        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken)
        {
            return _inner.IsDBNullAsync(ordinal, cancellationToken);
        }

        #endregion

        #region 转发：列元数据

        public override string GetName(int ordinal)
        {
            return _inner.GetName(ordinal);
        }

        public override int GetOrdinal(string name)
        {
            return _inner.GetOrdinal(name);
        }

        public override string GetDataTypeName(int ordinal)
        {
            return _inner.GetDataTypeName(ordinal);
        }

        public override Type GetFieldType(int ordinal)
        {
            return _inner.GetFieldType(ordinal);
        }

        public override DataTable GetSchemaTable()
        {
            return _inner.GetSchemaTable();
        }

#if !VASTBASE_FW // net472 的 DbDataReader 没有异步成员
        public override Task<DataTable> GetSchemaTableAsync(CancellationToken cancellationToken)
        {
            return _inner.GetSchemaTableAsync(cancellationToken);
        }
#endif

        // GetColumnSchema() 本身是 DbDataReaderExtensions 的扩展方法（基于 GetSchemaTable 构建），不可覆写也无需覆写
#if !VASTBASE_FW
        public override Task<ReadOnlyCollection<DbColumn>> GetColumnSchemaAsync(CancellationToken cancellationToken)
        {
            return _inner.GetColumnSchemaAsync(cancellationToken);
        }
#endif

        public override Type GetProviderSpecificFieldType(int ordinal)
        {
            return _inner.GetProviderSpecificFieldType(ordinal);
        }

        #endregion

        #region 转发：类型化 getter（数组列不经此处：实体构建器对 IsArray 列只调 IsDBNull + GetArray<T> → GetValue）

        public override bool GetBoolean(int ordinal)
        {
            return _inner.GetBoolean(ordinal);
        }

        public override byte GetByte(int ordinal)
        {
            return _inner.GetByte(ordinal);
        }

        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length)
        {
            return _inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override char GetChar(int ordinal)
        {
            return _inner.GetChar(ordinal);
        }

        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length)
        {
            return _inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        }

        public override DateTime GetDateTime(int ordinal)
        {
            return _inner.GetDateTime(ordinal);
        }

        public override decimal GetDecimal(int ordinal)
        {
            return _inner.GetDecimal(ordinal);
        }

        public override double GetDouble(int ordinal)
        {
            return _inner.GetDouble(ordinal);
        }

        public override float GetFloat(int ordinal)
        {
            return _inner.GetFloat(ordinal);
        }

        public override Guid GetGuid(int ordinal)
        {
            return _inner.GetGuid(ordinal);
        }

        public override short GetInt16(int ordinal)
        {
            return _inner.GetInt16(ordinal);
        }

        public override int GetInt32(int ordinal)
        {
            return _inner.GetInt32(ordinal);
        }

        public override long GetInt64(int ordinal)
        {
            return _inner.GetInt64(ordinal);
        }

        public override string GetString(int ordinal)
        {
            return _inner.GetString(ordinal);
        }

        public override bool IsDBNull(int ordinal)
        {
            return _inner.IsDBNull(ordinal);
        }

        #endregion

        #region 转发：流 / 驱动特定值 / 嵌套读取器 / 枚举

        public override Stream GetStream(int ordinal)
        {
            return _inner.GetStream(ordinal);
        }

        public override TextReader GetTextReader(int ordinal)
        {
            return _inner.GetTextReader(ordinal);
        }

        public override object GetProviderSpecificValue(int ordinal)
        {
            return _inner.GetProviderSpecificValue(ordinal);
        }

        public override int GetProviderSpecificValues(object[] values)
        {
            return _inner.GetProviderSpecificValues(values);
        }

        // 基类 GetData(ordinal) 为非虚方法，经此（虚）取嵌套读取器
        protected override DbDataReader GetDbDataReader(int ordinal)
        {
            return _inner.GetData(ordinal);
        }

        public override IEnumerator GetEnumerator()
        {
            return _inner.GetEnumerator();
        }

        #endregion

        #region 释放（核心 using(dataReader) 释放的是本包装器 → 必须释放内层；驱动 Close/Dispose 幂等）

        public override void Close()
        {
            _inner.Close();
        }

#if !VASTBASE_FW
        public override Task CloseAsync()
        {
            return _inner.CloseAsync();
        }
#endif

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }

#if !VASTBASE_FW
        public override ValueTask DisposeAsync()
        {
            return _inner.DisposeAsync();
        }
#endif

        #endregion
    }
}
