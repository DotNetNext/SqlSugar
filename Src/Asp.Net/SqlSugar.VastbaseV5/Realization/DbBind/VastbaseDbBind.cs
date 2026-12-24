using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading.Tasks;

namespace SqlSugar
{
    public class VastbaseV5DbBind : PostgreSQLDbBind
    {
        private VastbaseV5Mode Mode => VastbaseV5Mode.Require(this.Context);

        public override string GetPropertyTypeName(string dbTypeName)
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish) return mode.MSSQLDbBind.GetPropertyTypeName(dbTypeName);
            return base.GetPropertyTypeName(dbTypeName);
        }

        public override List<KeyValuePair<string, CSharpDataType>> MappingTypes
        {
            get
            {
                var mode = Mode;
                if (mode != null && mode.IsBabelfish) return mode.MSSQLDbBind.MappingTypes;
                return base.MappingTypes;
            }
        }

        public override string GetDbTypeName(string csharpTypeName)
        {
            var mode = Mode;
            if (mode != null && mode.IsBabelfish) return mode.MSSQLDbBind.GetDbTypeName(csharpTypeName);
            return base.GetDbTypeName(csharpTypeName);
        }

        // ========== 数组回读装饰器（替代核心对 IDataRecordExtensions.GetArray<T> 的改动）==========
        // Babelfish 兼容模式(TDS) 无数组类型：IsArray 实体列物理降级为 text，驱动按 string 返回 PG 数组字面量("{1,2}")；
        // IDataReaderEntityBuilder 对 IsArray 列走 GetArray<T> → (T)GetValue(i) 盲转，string→int[] 必炸。
        // 四个 DataReaderToList* 入口在 Babelfish 模式下把读取器包成 VastbaseV5ArrayDataReader（DbDataReader，
        // 可通过核心异步路径的 (DbDataReader) 强转）后交 base；PG 模式驱动返回原生数组，直通。
        // 原 pr1 把 DataReaderToList<T> 转给 MSSQLDbBind 的做法随之移除：实体构建器取的是 Context.Ado.DbBind
        // （本类，MappingTypes 已按模式分派），转交除复制 QueryBuilder 外无额外效果，调 base 反而直接保留 this.QueryBuilder。
        public override List<T> DataReaderToList<T>(Type type, IDataReader dataReader)
        {
            return base.DataReaderToList<T>(type, WrapArrayReader(type, dataReader));
        }

        public override Task<List<T>> DataReaderToListAsync<T>(Type type, IDataReader dataReader)
        {
            return base.DataReaderToListAsync<T>(type, WrapArrayReader(type, dataReader));
        }

        public override List<T> DataReaderToListNoUsing<T>(Type type, IDataReader dataReader)
        {
            return base.DataReaderToListNoUsing<T>(type, WrapArrayReader(type, dataReader));
        }

        public override Task<List<T>> DataReaderToListNoUsingAsync<T>(Type type, IDataReader dataReader)
        {
            return base.DataReaderToListNoUsingAsync<T>(type, WrapArrayReader(type, dataReader));
        }

        // 仅 Babelfish 模式且读取器为 DbDataReader 时按实体数组列包装，其余原样返回。
        // 值类型/string/byte[]/数组/KeyValuePair 结果集不经实体构建器，无 IsArray 列元数据参与（与 base 分支一致），直接直通。
        private IDataReader WrapArrayReader(Type type, IDataReader dataReader)
        {
            var mode = Mode;
            if (mode == null || !mode.IsBabelfish || !(dataReader is DbDataReader inner))
            {
                return dataReader;
            }
            // UtilConstants 为核心 internal，外置包不可引用，此处直接用 typeof
            if (type == null || type.IsValueType() || type == typeof(string) || type == typeof(byte[])
                || type.IsArray || UtilMethods.IsKeyValuePairType(type))
            {
                return dataReader;
            }
            return VastbaseV5ArrayDataReader.Wrap(inner, this.Context, type);
        }
    }
}
