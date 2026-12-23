using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using SqlSugar.VastbaseV5Core.Tools;

namespace SqlSugar
{
    // BulkUpdate/BulkMerge 临时表链的载荷侧支撑。pr1 曾由核心 FastestProvider._BulkUpdate 钩子调
    // RestoreWhereColumns；核心已无该钩子，其两件事（temp 链标记、EqualCase 列名归一）改由
    // VastbaseV5FastBuilder.CreateTempAsync 覆写触发——三条临时链（FastestProvider :283/:394/:483）
    // 均先调它且此时 Context 已挂。"按 whereColumns 补回缺失列"分支对 V5 是死代码（主库 ToDdateTable
    // 的 identity 剥离列表 Private.cs:105 不含 VastbaseV5，dt 不会缺键列），不再保留。
    internal static class VastbaseV5BulkCopySupport
    {
        // temp 链标记键：PG 基类 temp 名（mytemptable）无 # 前缀、表名不可判，ExecuteBulkCopyAsync 见标记
        // 即豁免 identity 剥列——BulkUpdate/Merge 的 JOIN 键列须保留真实值。
        internal const string TempChainKey = "VastbaseV5TempChain";

        internal static bool IsTempChain(DataTable dt)
        {
            return dt != null && dt.ExtendedProperties[TempChainKey] != null;
        }

        // ① 打 temp 链标记（双模式统一打：Babelfish 的 # 前缀已可判，PG 须靠标记）。
        // ② 列名归一：dt 列名来自 SELECT * 模板（物理 case），EqualCase 命中实体声明列时改为声明名，
        //    使 temp 链后续按声明名拼装的 whereColumns/updateColumns 与 dt 列大小写一致（COPY 列清单在
        //    FastBuilder 内另行小写化，改名不影响物理匹配）。实体信息不可得（如 CreateTempAsync<object>）
        //    则只打标记。
        internal static void MarkTempChain(DataTable dt, EntityInfo entityInfo)
        {
            if (dt == null)
                return;
            dt.ExtendedProperties[TempChainKey] = true;
            if (entityInfo == null || entityInfo.Columns == null)
                return;
            foreach (var dc in dt.Columns.Cast<DataColumn>().ToList())
            {
                var declared = entityInfo.Columns
                    .FirstOrDefault(c => (c.DbColumnName ?? c.PropertyName).EqualCase(dc.ColumnName));
                if (declared == null)
                    continue;
                var declaredName = declared.DbColumnName ?? declared.PropertyName;
                if (!string.Equals(declaredName, dc.ColumnName, StringComparison.Ordinal))
                    dc.ColumnName = declaredName;
            }
        }
    }
}
