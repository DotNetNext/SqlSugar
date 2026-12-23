using System.Reflection;
using System;

namespace SqlSugar
{
    /// <summary>
    /// VastbaseV5 运行期装配器：核心不再于构造期调用，改由 VastbaseV5Provider 覆写的 Context setter 在
    /// 首次挂载 SqlSugarProvider 时触发（SqlSugarProvider.Ado 惰性创建 Provider 后赋值 Context），按
    /// context 引用去重。装配：Utilities 换入 Vastbase 专属 ContextMethods（缓存按模式分键）；EntityService
    /// 组合（链式保留用户回调，追加元数据归一）。幂等：重复触发只重做 Utilities 替换（每个新的
    /// SqlSugarProvider 各有一份），EntityService 已是本类钩子则不二次包裹。
    /// </summary>
    internal static class VastbaseV5Support
    {
        public static void Install(SqlSugarProvider context)
        {
            // 兼容模式探测与回填：连接串 Babelfish 标记或显式 MoreSettings.VastbaseCompatibility（fork 存量用法）即锁定
            // Babelfish 模式；显式设置而无标记时回填标记——驱动连接与模式判定同源。先于 isBabelfish 快照执行。
            var config = context.CurrentConnectionConfig;
            if (config.MoreSettings == null)
                config.MoreSettings = new ConnMoreSettings();
            var hasBabelfishMarker = VastbaseV5Helper.IsBabelfishConnectionString(config.ConnectionString);
            if (hasBabelfishMarker || config.MoreSettings.VastbaseCompatibility == VastbaseCompatibilityMode.Babelfish)
            {
                config.MoreSettings.VastbaseCompatibility = VastbaseCompatibilityMode.Babelfish;
                if (!hasBabelfishMarker && !string.IsNullOrEmpty(config.ConnectionString))
                    config.ConnectionString += ";Server Compatibility Mode=Babelfish";
            }
            var isBabelfish = VastbaseV5Helper.IsBabelfish(config);
            context.Utilities = new VastbaseV5ContextMethods(context, isBabelfish);
            if (config.ConfigureExternalServices == null)
                config.ConfigureExternalServices = new ConfigureExternalServices();
            var externalServices = config.ConfigureExternalServices;
            // 幂等判定：EntityService 已是本类钩子即跳过——同一 ConnectionConfig 会被多个 Provider 挂载
            //（CopyNew/CopyConfig 逐字段拷贝 EntityService 委托），不判即层层套娃。用户事后换入自定义
            // EntityService 则下次触发重新链式包裹（用户回调保留，归一追加其后）。
            if (externalServices.EntityService != null
                && externalServices.EntityService.Target is EntityServiceHook)
                return;
            externalServices.EntityService = new EntityServiceHook(externalServices.EntityService, isBabelfish).Invoke;
        }

        // 包裹器以实例方法作委托（Target 即本类实例，供幂等判定）。
        private sealed class EntityServiceHook
        {
            private readonly Action<PropertyInfo, EntityColumnInfo> _previous;
            private readonly bool _isBabelfish;

            public EntityServiceHook(Action<PropertyInfo, EntityColumnInfo> previous, bool isBabelfish)
            {
                _previous = previous;
                _isBabelfish = isBabelfish;
            }

            public void Invoke(PropertyInfo property, EntityColumnInfo column)
            {
                if (_previous != null) _previous(property, column);
                Normalize(property, column, _isBabelfish);
            }
        }

        private static void Normalize(PropertyInfo property, EntityColumnInfo column, bool isBabelfish)
        {
            // Babelfish:T-SQL 语义下标识符尾部空格无意义(CodeFirst DDL 生成时同样
            // 被剥);元数据层归一,使绑定、映射注册、表达式解析三面读到同一形态。
            if (isBabelfish && !string.IsNullOrEmpty(column.DbColumnName))
                column.DbColumnName = column.DbColumnName.TrimEnd();
            // Vastbase PG 模式:IsJson 列落 json(json 运算符仅对 json 类型定义;
            // Babelfish T-SQL 仍按 nvarchar 语义)。重读特性精确重建「IsJson 且未
            // 显式指定列类型」前置,显式 ColumnDataType 不受影响。
            if (!isBabelfish && property != null)
            {
                var attr = property.GetCustomAttribute<SugarColumn>();
                if (attr != null && attr.IsJson && string.IsNullOrEmpty(attr.ColumnDataType))
                    column.DataType = "json";
            }
        }
    }
}
