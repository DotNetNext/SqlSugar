using System;

namespace SqlSugar.VastbaseV5
{
    /// <summary>
    /// 仅用于让 InstanceFactory.IsCustomDb 的约定探测命中（它按 SqlSugar.{DbType}.{DbType}Provider 找类型）。
    /// 真实 Provider 是扁平命名空间下的 SqlSugar.VastbaseV5Provider，由 GetClassName 默认公式解析。
    /// </summary>
    internal class VastbaseV5Provider : SqlSugar.VastbaseV5Provider
    {
    }

    /// <summary>
    /// IsCustomDb 命中后，InstanceFactory.GetInsertableProvider 按约定名 SqlSugar.{DbType}.{DbType}Insertable`1 加载此类型。
    /// 真实逻辑在 SqlSugar.VastbaseV5Inserttable&lt;T&gt;（RETURNING identity、Babelfish SCOPE_IDENTITY 模板）。
    /// </summary>
    internal class VastbaseV5Insertable<T> : SqlSugar.VastbaseV5Inserttable<T> where T : class, new()
    {
    }
}
