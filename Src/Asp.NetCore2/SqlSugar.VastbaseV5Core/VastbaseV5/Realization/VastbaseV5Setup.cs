using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SqlSugar
{
    /// <summary>
    /// 载荷级一次性装配（替代 pr1 对 SqlSugarProvider/DeleteableProvider/QueryableHelper/OneToOneNavgate
    /// 四处核心改动及 Reportable 路径的 SugarContext 注入）。ModuleInitializer 在本程序集首次被加载
    /// （InstanceFactory.GetCustomTypeByClass 的 LoadFrom）时运行，早于首个载荷类型实例化；此时把处理器
    /// 链到既有静态钩子 StaticConfig.CompleteQueryableFunc / CompleteDeleteableFunc——两者分别在
    /// CreateQueryable / CreateDeleteable 末尾触发，此时 LambdaExpressions 已就绪而核心要到
    /// GetExpressionValue 才注入 SugarContext，但 DeleteableProvider.Where(T)/QueryableHelper/
    /// OneToOneNavgate/Reportable 会在那之前直接取 LambdaExpressions.DbMehtods。
    /// 处理器先调旧委托再处理（进程级静态，按 DbType == VastbaseV5 过滤，不影响其它库）。
    /// 处理器同时是 Install 的提前触发点：VastbaseV5Provider.Context setter 要等首次 Ado 访问，而
    /// Queryable→ToSql→GetEntityInfo 先于执行（EntityMaintenance 不触 Ado），EntityService 元数据归一会
    /// 错过首次读；此处抢在 ToSql 之前装配（每个 SqlSugarProvider 至多一次），setter 触发点保留。
    /// </summary>
    internal static class VastbaseV5Setup
    {
        private static int _hooksInstalled;
#if VASTBASE_FW
        // .NET Framework 无 ModuleInitializer（.NET 5+ 才有）：由 VastbaseV5QueryBuilder / VastbaseV5Builder /
        // VastbaseV5ExpressionContext / VastbaseV5Provider 的静态构造率先调用（CreateQueryable 先建 QueryBuilder 再触发 Complete*Func）。
#else
        [ModuleInitializer]
#endif
        internal static void InstallHooks()
        {
            if (System.Threading.Interlocked.Exchange(ref _hooksInstalled, 1) != 0) return;
            var previousQueryable = StaticConfig.CompleteQueryableFunc;
            StaticConfig.CompleteQueryableFunc = queryable =>
            {
                if (previousQueryable != null) previousQueryable(queryable);
                CompleteQueryable(queryable);
            };
            var previousDeleteable = StaticConfig.CompleteDeleteableFunc;
            StaticConfig.CompleteDeleteableFunc = deleteable =>
            {
                if (previousDeleteable != null) previousDeleteable(deleteable);
                CompleteDeleteable(deleteable);
            };
        }

        private static void CompleteQueryable(object queryable)
        {
            if (queryable == null) return;
            var context = GetMember<SqlSugarProvider>(queryable, "Context");
            if (!IsVastbaseV5(context)) return;
            EnsureInstalled(context);
            var queryBuilder = GetMember<QueryBuilder>(queryable, "QueryBuilder");
            InitializeLambda(queryBuilder?.LambdaExpressions, context, queryBuilder);
        }

        private static void CompleteDeleteable(object deleteable)
        {
            if (deleteable == null) return;
            var deleteBuilder = GetMember<DeleteBuilder>(deleteable, "DeleteBuilder");
            if (deleteBuilder == null || !IsVastbaseV5(deleteBuilder.Context)) return;
            EnsureInstalled(deleteBuilder.Context);
            // 与 DeleteBuilder.GetExpressionValue 同形：SugarContext 仅携 Context（无 QueryBuilder）。
            InitializeLambda(deleteBuilder.LambdaExpressions, deleteBuilder.Context, null);
        }

        private static bool IsVastbaseV5(SqlSugarProvider context)
        {
            return context?.CurrentConnectionConfig?.DbType == DbType.VastbaseV5;
        }

        // Install 提前触发：Create* 每次（含 Reportable 的 Queryable<object>）都会经过，而 Install 会重建
        // Utilities 并解析连接串——按 SqlSugarProvider 弱表去重，每个 context 至多执行一次（弱键随 context
        // 回收，不泄漏），既不再在热路径重复装配，也不会在用户换入自定义 Utilities 后每次查询覆盖它。
        // 与 Context setter 触发点互不感知：两侧各至多一次，Install 幂等，EntityService 不会二次包裹。
        // GetOrCreate 竞争下回调可能多跑，Install 幂等故无害。
        private static readonly ConditionalWeakTable<SqlSugarProvider, object> _installed
            = new ConditionalWeakTable<SqlSugarProvider, object>();

        private static void EnsureInstalled(SqlSugarProvider context)
        {
            // GetValue 仅在键缺失时调用一次回调（net6.0 无 GetOrCreate）
            _installed.GetValue(context, ctx =>
            {
                VastbaseV5Support.Install(ctx);
                return new object();
            });
        }

        // 处理器运行时 SugarContext 尚未注入：先按核心 GetExpressionValue 同形从 queryable 的 Context 构造
        // ExpressionOutParameter 赋给 LambdaExpressions.SugarContext（setter 即解析模式），再显式早初始化。
        private static void InitializeLambda(ILambdaExpressions lambdaExpressions, SqlSugarProvider context, QueryBuilder queryBuilder)
        {
            if (!(lambdaExpressions is VastbaseV5ExpressionContext vastbaseLambda)) return;
            if (vastbaseLambda.SugarContext?.Context != context)
            {
                vastbaseLambda.SugarContext = new ExpressionOutParameter { Context = context, QueryBuilder = queryBuilder };
            }
            vastbaseLambda.InitializeFromContext();
        }

        // Context/QueryBuilder/DeleteBuilder 都是泛型接口（ISugarQueryable<T>/IDeleteable<T>）成员，
        // Action<object> 无法强转，按具体类型反射取值；getter 按类型缓存（CreateQueryable 热路径）。
        private static readonly ConcurrentDictionary<(Type Type, string Name), Func<object, object>> _getters
            = new ConcurrentDictionary<(Type Type, string Name), Func<object, object>>();

        private static T GetMember<T>(object target, string name) where T : class
        {
            var getter = _getters.GetOrAdd((target.GetType(), name), key =>
            {
                var property = key.Type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return property == null
                    ? (Func<object, object>)(o => null)
                    : (Func<object, object>)(o => property.GetValue(o));
            });
            return getter(target) as T;
        }
    }
}
