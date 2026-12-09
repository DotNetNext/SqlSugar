using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlSugar
{
    // Babelfish 兼容模式(TDS) 对 base PG SQL 的 10 步事后重写链；调用方（QueryBuilder/
    // UpdateBuilder 的 ToSqlString）只调一次 Apply，步骤顺序在 Steps 数组显式声明。
    // 其中 3 步按输入条件工作：UnwrapUnionMembers（D9，SQL 含 UNION 关键字才动）、
    // ApplyNumericPrecision（调用方经 RewriteContext 给了精度表才动）、ApplyNoLockJoinHints
    //（D10，RewriteContext.NoLockJoinHints 开关，默认关）。
    // 第 9 步归一透传 SQL 内标识符尾空格（SQL Server 词法层自动 strip，Babelfish 不 strip）。
    //
    // 形状漂移守卫：每步前置断言——输入含目标特征但转换模式匹配数为 0 即抛
    // ShapeDriftException。base 输出形状变化（CAST 拼写、LIMIT 大小写等）时静默失配
    // 会把 PG 形态 SQL 直送 TDS，守卫把「静默不转换」改为生成期报错；无目标特征自检跳过。
    internal static class VastbaseV5BabelfishRewritePipeline
    {
        // 形状漂移异常：重写链失配即抛（匹配数=0 且输入含目标特征），不再静默放行。
        internal sealed class ShapeDriftException : Exception
        {
            internal ShapeDriftException(string step, string message)
                : base("Vastbase Babelfish 重写链形状漂移（步骤 " + step + "）：" + message)
            {
            }
        }

        // 调用方执行上下文：QueryBuilder 与 UpdateBuilder 各自 ToSqlString 提供的执行参数。
        internal sealed class RewriteContext
        {
            internal bool HasGroupBy;
            internal int Take;
            internal int Skip;
            internal string OrderBy;

            // 批量 UPDATE VALUES 全列 CAST 的精度表（步骤 ApplyNumericPrecision 的唯一输入）：
            // 键 = 去括号列名（忽略大小写），值 = (Length, DecimalDigits)，只收 Length > 0 的列。
            // null/空 = 无精度信息，该步原样跳过。来源见 VastbaseV5UpdateBuilder.GetNumericColumnPrecisions。
            internal IDictionary<string, (int Length, int DecimalDigits)> NumericColumnPrecisions;

            // D10 NOLOCK 可选步骤（ApplyNoLockJoinHints）开关，默认关：仅当回归断言 WITH(NOLOCK)
            // 文本时由调用方置 true 打开。
            internal bool NoLockJoinHints;
        }

        // 显式步骤顺序。每步自检：无目标特征即原样跳过；有特征但转换失配即抛（见各步断言）。
        private static readonly Func<string, RewriteContext, string>[] Steps =
        {
            UnwrapUnionMembers,
            SyncGroupByParams,
            FixGroupBy,
            NormalizeExistsSelect,
            ConvertPagination,
            NormalizeCastTypes,
            ApplyNumericPrecision,
            NormalizeDatePart,
            NormalizeTrailingSpaceIdentifiers,
            ApplyNoLockJoinHints,
        };

        internal static string Apply(string sql, RewriteContext ctx)
        {
            foreach (var step in Steps)
            {
                sql = step(sql, ctx);
            }
            return sql;
        }

        private static ShapeDriftException Drift(string step, string reason, string sql)
        {
            var snippet = sql.Length <= 200 ? sql : sql.Substring(0, 200) + "…";
            return new ShapeDriftException(step,
                reason + " SQL: " + snippet);
        }

        // ========== Step 1: UnwrapUnionMembers（D9） ==========

        // SqlSugarProvider._UnionAll/Union 经 InstanceFactory.GetSqlbuilder(config) 创建的 builder【无 Context】
        //（Vastbase 分支 CreateInstance 后不挂 Context），对每个成员调 GetUnionFomatSql(sql)：PG 基类返回
        // " ( " + sql + " )  "，成员以 " UNION[ ALL] \r\n" 连接，整体再由 UtilMethods.GetPackTable 包成
        // " (… ) unionTable "。T-SQL 不接受被括号包裹的 UNION 成员，而 builder 侧无法判定模式（无 Context），
        // 故 VastbaseV5Builder.GetUnionFomatSql 恒走 PG 形式，由本步在最终 SQL 上按基类精确记号去成员括号。
        // 边界判定（只在 UNION 成员边界匹配；成员内部派生表 "(SELECT …) t" 的右括号后跟别名而非
        // UNION/结尾，不受影响）：
        //   起点 = 精确记号 " ( " 且其后（可跨空白）紧跟 SELECT/WITH；
        //   终点 = 与起点配对的 ")"（单引号字面量/方括号标识符内不计深度），其后须是空白 + UNION
        //          （非末成员），或 ")"（末成员，且起点之前紧邻 " UNION[ ALL] " 连接符）。
        // 嵌套 union（成员自身又是 union 派生表）按同一规则一并处理。
        private static readonly Regex UnionKeywordRx = new Regex(@"\bUNION\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnionTailRx = new Regex(@"^\s+UNION\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnionOuterCloseRx = new Regex(@"^\s*\)", RegexOptions.Compiled);
        private static readonly Regex UnionJoinerBeforeRx = new Regex(@"\bUNION(?:\s+ALL)?\s+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 漂移探针：UNION 连接符之后仍紧跟 "(" + SELECT/WITH = 成员括号未去除（基类包裹记号漂移）。
        private static readonly Regex UnionWrappedMemberRx = new Regex(@"\bUNION(?:\s+ALL)?\s*\r?\n\s*\(\s*(?:SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string UnwrapUnionMembers(string sql, RewriteContext ctx)
        {
            // 无 UNION 关键字即非 union 语句，原样跳过。
            if (!UnionKeywordRx.IsMatch(sql)) return sql;
            var removed = new List<int>();
            var pos = 0;
            while (pos < sql.Length)
            {
                var i = sql.IndexOf(" ( ", pos, StringComparison.Ordinal);
                if (i < 0) break;
                // 记号可与前一个记号共享空格（外层 GetPackTable 的 " (" 与首成员的 " ( " 相邻成 " (  ("），
                // 故只前进 1 字符而非整个记号，保证重叠的成员记号不被跳过。
                pos = i + 1;
                var body = i + 3;
                while (body < sql.Length && char.IsWhiteSpace(sql[body])) body++;
                if (!StartsWithKeyword(sql, body, "SELECT") && !StartsWithKeyword(sql, body, "WITH")) continue;
                var close = IndexOfMatchingClose(sql, i + 1);
                if (close < 0) continue;
                var tail = sql.Substring(close + 1, Math.Min(64, sql.Length - close - 1));
                if (UnionTailRx.IsMatch(tail))
                {
                    // 非末成员：")" 后紧跟空白 + UNION 连接符
                    removed.Add(i + 1);
                    removed.Add(close);
                    continue;
                }
                if (!UnionOuterCloseRx.IsMatch(tail)) continue;
                // 末成员：")" 后紧跟外层 GetPackTable 的 ")"，且起点之前紧邻 UNION 连接符
                var headStart = Math.Max(0, i - 64);
                if (!UnionJoinerBeforeRx.IsMatch(sql.Substring(headStart, i - headStart))) continue;
                removed.Add(i + 1);
                removed.Add(close);
            }
            if (removed.Count == 0)
            {
                // 形状断言：UNION 连接符后仍紧跟被括号包裹的成员，但基类记号 " ( " 失配 → 去括号将
                // 静默跳过，PG 形态括号成员直送 TDS（syntax error）→ 生成期抛错。
                if (UnionWrappedMemberRx.IsMatch(sql))
                    throw Drift(nameof(UnwrapUnionMembers),
                        "UNION 连接符后仍紧跟被括号包裹的成员，但基类包裹记号 \" ( \" 失配，去括号将静默跳过。", sql);
                return sql;
            }
            removed.Sort();
            var sb = new StringBuilder(sql.Length - removed.Count);
            var r = 0;
            for (var k = 0; k < sql.Length; k++)
            {
                if (r < removed.Count && removed[r] == k)
                {
                    r++;
                    continue;
                }
                sb.Append(sql[k]);
            }
            var result = sb.ToString();
            // 形状断言：去括号后仍有被括号包裹的成员残留（如末成员外层包裹形状漂移）。
            if (UnionWrappedMemberRx.IsMatch(result))
                throw Drift(nameof(UnwrapUnionMembers),
                    "去括号后 UNION 连接符后仍残留被括号包裹的成员（外层包裹形状漂移）。", result);
            return result;
        }

        // sql[index] 起是否为关键字 keyword（忽略大小写），其后须为非标识符字符（词边界）。
        private static bool StartsWithKeyword(string sql, int index, string keyword)
        {
            if (index < 0 || index + keyword.Length > sql.Length) return false;
            if (string.Compare(sql, index, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            var next = index + keyword.Length;
            return next >= sql.Length || !(char.IsLetterOrDigit(sql[next]) || sql[next] == '_');
        }

        // 从 openIndex 处的 "(" 扫描到配对的 ")"：单引号字面量（含 '' 转义）与方括号标识符内不计深度。
        private static int IndexOfMatchingClose(string sql, int openIndex)
        {
            var depth = 0;
            var i = openIndex;
            while (i < sql.Length)
            {
                var c = sql[i];
                if (c == '\'')
                {
                    SkipSqlLiteral(sql, ref i);
                    continue;
                }
                if (c == '[')
                {
                    var end = sql.IndexOf(']', i + 1);
                    if (end < 0) return -1;
                    i = end + 1;
                    continue;
                }
                if (c == '(') depth++;
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
                i++;
            }
            return -1;
        }

        // sql[i] 须为 "'"：跳过整个字面量（含 '' 转义），i 停在闭引号之后；未闭合则停在串尾。
        private static void SkipSqlLiteral(string sql, ref int i)
        {
            i++;
            while (i < sql.Length)
            {
                if (sql[i] == '\'')
                {
                    if (i + 1 < sql.Length && sql[i + 1] == '\'')
                    {
                        i += 2;
                        continue;
                    }
                    i++;
                    return;
                }
                i++;
            }
        }

        // ========== Step 2: SyncGroupByParams ==========

        private static string SyncGroupByParams(string sql, RewriteContext ctx)
        {
            if (!ctx.HasGroupBy) return sql;
            // 形状断言：调用方断言有 GROUP BY，但 SQL 无 ' GROUP BY ' 精确形状
            // （base GetGroupByString 空格/换行拼法变化即漂移，Index 匹配将静默失配）。
            if (sql.IndexOf(" GROUP BY ") < 0)
                throw Drift(nameof(SyncGroupByParams),
                    "存在 GROUP BY（调用方断言）但 SQL 无 ' GROUP BY ' 形状，重写失配。", sql);

            var groupIdx = sql.IndexOf(" GROUP BY ");
            var fromIdx = sql.IndexOf(" FROM ");
            var selectPart = sql.Substring(0, fromIdx > 0 ? fromIdx : sql.Length);
            var orderIdx = sql.IndexOf(" ORDER BY ");
            var groupEnd = orderIdx > groupIdx ? orderIdx : sql.Length;
            var groupPart = sql.Substring(groupIdx, groupEnd - groupIdx);
            var prefix = sql.Substring(0, groupIdx);
            var suffix = sql.Substring(groupEnd);

            var replaced = groupPart;

            var caseRx = new Regex(
                @"CASE\s+WHEN\s+.+?END",
                RegexOptions.IgnoreCase);
            var funcRx = new Regex(
                @"\b(?:ISNULL|COALESCE|CAST|CONVERT|IIF)\s*\([^)]*@[\w\d]+[^)]*\)",
                RegexOptions.IgnoreCase);
            // 形状断言 2：group 部分含参数（@\w+\d+）且含同步关键字（CASE/ISNULL/COALESCE/
            // CAST/CONVERT/IIF），但可识别形态匹配数为 0 → 表达式形状漂移（如简单 CASE
            // 无 WHEN、函数括号拼写变化），参数同步将静默失配 → 抛。
            // 裸参数算术（GROUP BY [t].[a] + @p1，无同步关键字）是正常形状，不误报。
            if (Regex.IsMatch(groupPart, @"@[\w\d]+")
                && Regex.IsMatch(groupPart, @"\b(?:CASE|ISNULL|COALESCE|CAST|CONVERT|IIF)\b", RegexOptions.IgnoreCase)
                && !caseRx.IsMatch(groupPart)
                && !funcRx.IsMatch(groupPart))
                throw Drift(nameof(SyncGroupByParams),
                    "GROUP BY 部分含参数与同步关键字但无可识别 CASE/函数形态，参数同步失配。", sql);

            foreach (Match gm in caseRx.Matches(groupPart))
            {
                var gbExpr = gm.Value;
                var gbNorm = NormParams(gbExpr);
                foreach (Match sm in caseRx.Matches(selectPart))
                {
                    var selExpr = sm.Value;
                    if (NormParams(selExpr) == gbNorm && selExpr != gbExpr)
                    {
                        replaced = replaced.Replace(gbExpr, selExpr);
                        break;
                    }
                }
            }

            foreach (Match gm in funcRx.Matches(replaced))
            {
                var gbExpr = gm.Value;
                var gbNorm = NormParams(gbExpr);
                foreach (Match sm in funcRx.Matches(selectPart))
                {
                    var selExpr = sm.Value;
                    if (NormParams(selExpr) == gbNorm && selExpr != gbExpr)
                    {
                        replaced = replaced.Replace(gbExpr, selExpr);
                        break;
                    }
                }
            }

            return prefix + replaced + suffix;
        }

        private static string NormParams(string expr) =>
            Regex.Replace(expr, @"@\w+\d+", "@PN");

        // ========== Step 3: FixGroupBy ==========

        private static string FixGroupBy(string sql, RewriteContext ctx)
        {
            if (!ctx.HasGroupBy) return sql;
            // 形状断言 1：无 ' FROM ' 精确形状 → 旧实现会 ArgumentOutOfRangeException，
            // 改为明确漂移报错（select 部分切分失配）。
            var fromIdx = sql.IndexOf(" FROM ");
            if (fromIdx < 0)
                throw Drift(nameof(FixGroupBy),
                    "SQL 无 ' FROM ' 形状，select 部分切分失配。", sql);

            var selectPart = sql.Substring(0, fromIdx);
            // 形状断言 2：select 部分存在宽松形态的列别名（'[col] AS ['，忽略大小写），
            // 但可识别形态匹配数为 0（AS 大小写/别名引号格式漂移）→ 静默跳过即 GROUP BY
            // 缺列，Babelfish 下运行期报错；改为生成期抛错。
            if (Regex.IsMatch(selectPart, @"\[[\w]+\]\s+AS\s+\[", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(selectPart, @"((?:\[[\w]+\]\.)?\[[\w]+\])\s+AS\s+\[(\w+)\]"))
                throw Drift(nameof(FixGroupBy),
                    "select 部分存在 '[col] AS [' 形态列别名但无可识别形态（大小写/引号漂移），GROUP BY 补列将失配。", sql);

            var colAliasMatches = Regex.Matches(
                selectPart, @"((?:\[[\w]+\]\.)?\[[\w]+\])\s+AS\s+\[(\w+)\]");

            var groupIdx = sql.IndexOf(" GROUP BY ");
            var orderIdx = sql.IndexOf(" ORDER BY ");
            var groupPart = orderIdx > groupIdx
                ? sql.Substring(groupIdx + 10, orderIdx - groupIdx - 10)
                : sql.Substring(groupIdx + 10);
            var groupLower = groupPart.ToLower();

            var missingExprs = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in colAliasMatches)
            {
                var expr = m.Groups[1].Value;
                var alias = m.Groups[2].Value;
                if (groupLower.Contains(expr.ToLower()))
                    continue;
                if (groupLower.Contains(alias.ToLower()))
                    continue;
                missingExprs.Add(expr);
            }

            if (missingExprs.Count > 0)
            {
                var appendCols = string.Join(", ", missingExprs);
                if (orderIdx > groupIdx)
                    sql = sql.Insert(orderIdx, ", " + appendCols + " ");
                else
                    sql = sql.TrimEnd() + ", " + appendCols;
            }
            return sql;
        }

        // ========== Step 4: NormalizeExistsSelect ==========

        private static string NormalizeExistsSelect(string sql, RewriteContext ctx)
        {
            // 形状断言：EXISTS 子查询出现限定星号（SELECT t.*）——base 若开始限定星号，
            // 主模式（SELECT * FROM）失配即静默放行 PG 形态（T-SQL EXISTS 需 SELECT 1）。
            if (Regex.IsMatch(sql, @"EXISTS\s*\(\s*SELECT\s+\w+\.\*", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(sql, @"EXISTS\s*\(\s*SELECT\s+\*\s+FROM", RegexOptions.IgnoreCase))
                throw Drift(nameof(NormalizeExistsSelect),
                    "EXISTS 子查询为 'SELECT t.*' 形态（主模式仅收 'SELECT * FROM'），改写失配。", sql);
            return Regex.Replace(sql, @"EXISTS\s*\(\s*SELECT\s+\*\s+FROM", "EXISTS (SELECT 1 FROM");
        }

        // ========== Step 5: ConvertPagination ==========

        private static string ConvertPagination(string sql, RewriteContext ctx)
        {
            // 查询语句（SELECT/WITH…SELECT）才可能有分页形态；非查询语句（UPDATE 等，
            // 如 SET [limit] 列）整体跳过，避免剥离误伤（旧实现仅查询链调用，
            // 收拢后 UpdateBuilder 也走此入口，须在此显式排除）。
            var trimmed = sql.TrimStart();
            if (!trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && !trimmed.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
                return sql;

            var hasLimit = sql.Contains("LIMIT");
            if (!hasLimit)
            {
                // 形状断言：存在 LIMIT 数字形态（忽略大小写）但非 'LIMIT' 精确形态
                // （base 若改小写/大小写混写，Contains 匹配即静默失配 → PG 形态 LIMIT
                // 直送 TDS）。断言模式锚定语句尾（builder 输出 'LIMIT {take} offset {skip}'/
                // 'LIMIT {take}'），避免命中字符串字面量（如 LIKE '% limit 5%'）。
                if (Regex.IsMatch(sql, @"\slimit\s+\d+(\s+offset\s+\d+)?\s*$", RegexOptions.IgnoreCase))
                    throw Drift(nameof(ConvertPagination),
                        "SQL 含 LIMIT 数字形态（忽略大小写）但非 'LIMIT' 精确形态，分页改写失配。", sql);
                return sql;
            }
            sql = sql.Substring(0, sql.LastIndexOf("LIMIT")).TrimEnd();
            if (ctx.Skip == 0 && ctx.Take > 0)
                sql = InsertTopAfterDistinct(sql, ctx.Take);
            else if (ctx.Skip > 0)
            {
                var orderBy = ctx.OrderBy;
                if (string.IsNullOrEmpty(orderBy) || orderBy.Trim() == "ORDER BY" || orderBy == "ORDER BY ")
                    sql += " ORDER BY GetDate() ";
                else if (ctx.Take == 0)
                    sql += " " + orderBy.Trim();
                sql += string.Format(" OFFSET {0} ROWS FETCH NEXT {1} ROWS ONLY", ctx.Skip, ctx.Take > 0 ? ctx.Take : int.MaxValue);
            }
            return sql;
        }

        private static string InsertTopAfterDistinct(string sql, int topCount)
        {
            var afterSelect = sql.Substring("SELECT".Length);
            if (afterSelect.TrimStart().StartsWith("distinct ", StringComparison.OrdinalIgnoreCase))
            {
                var trimStart = afterSelect.TrimStart();
                var distinctLen = trimStart.IndexOf(' ') + 1;
                var afterDistinct = trimStart.Substring(distinctLen);
                return "SELECT distinct TOP " + topCount + " " + afterDistinct;
            }
            return "SELECT TOP " + topCount + afterSelect;
        }

        // ========== Step 6: NormalizeCastTypes ==========

        private static string NormalizeCastTypes(string sql, RewriteContext ctx)
        {
            // 形状断言：CAST 目标类型特征存在但转换模式失配 → 漂移
            // （如 AS timestamp(6)/timestamp without time zone、varchar 与 ) 之间插入空白、
            // COLLATE 等——旧实现静默放行，Babelfish 下截断/类型错误运行期才爆）。
            AssertCastShape(sql, "timestamp", @"\s+AS\s+timestamp\)", @"\bAS\s+timestamp\b");
            AssertCastShape(sql, "uuid", @"\s+AS\s+uuid\)", @"\bAS\s+uuid\b");
            // varchar 检测模式需紧跟右括号（可容括号前空白）：varchar(50) 是显式长度合法形态
            // （无需改写），不得误报；varchar 后跟空白/COLLATE 等才是漂移形态。
            AssertCastShape(sql, "varchar", @"\s+AS\s+varchar\)", @"\bAS\s+varchar\s*\)");

            sql = Regex.Replace(sql, @"\s+AS\s+timestamp\)", " AS datetime)", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"\s+AS\s+uuid\)", " AS uniqueidentifier)", RegexOptions.IgnoreCase);
            // Babelfish 下 CAST(x AS varchar) 无长度按 T-SQL 默认 30 截断（长值如 GUID 会被截断
            // 致 WHERE 静默失配），显式补 varchar(MAX)。
            sql = Regex.Replace(sql, @"\s+AS\s+varchar\)", " AS varchar(MAX))", RegexOptions.IgnoreCase);
            return sql;
        }

        private static void AssertCastShape(string sql, string type, string mainPattern, string probePattern)
        {
            if (Regex.IsMatch(sql, probePattern, RegexOptions.IgnoreCase)
                && !Regex.IsMatch(sql, mainPattern, RegexOptions.IgnoreCase))
                throw Drift(nameof(NormalizeCastTypes),
                    "CAST(x AS " + type + ") 目标特征存在但转换模式失配，类型改写将静默跳过。", sql);
        }

        // ========== Step 7: ApplyNumericPrecision ==========
        //
        // PostgreSQLUpdateBuilder.TomultipleSqlString 的 VALUES 行模板：每行 "\r\n (…)" 内按列序拼
        // "CAST({0} AS {1})"，{0} = base.GetDbColumn(it, FormatValue(...))（字面量或参数名，不是列引用），
        // {1} = 列目录 DataType（Babelfish 下 decimal/numeric 等，无精度修饰符）；列名只出现在行集之后的
        // ") AS T ([c1],[c2],…)" 列表里（SqlTemplateJoin），与行内条目按位一一对应。Babelfish(TDS) 下
        // CAST(x AS numeric) 按 decimal(18,0) 解析会静默舍入小数位（18.7545 → 19），故按调用方给的精度表
        //（RewriteContext.NumericColumnPrecisions，仅 Length > 0 的列）把 numeric/decimal 改为
        // numeric(p,s)/decimal(p,s)；同一语句多页（pageSize=200）的多个 VALUES 块逐个处理。
        // 单引号字面量与方括号标识符内的逗号/括号、嵌套括号内的逗号均不参与条目切分；
        // 已带精度的 CAST(x AS numeric(10,2)) 不匹配、原样保留。

        private static readonly Regex CastNumericRx = new Regex(
            @"^CAST\((?<inner>.+?)\s+AS\s+(?<type>numeric|decimal)\s*\)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ValuesAsTRx = new Regex(
            @"\)\s*AS\s+\w+\s*\((?<cols>[^)]*)\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string ApplyNumericPrecision(string sql, RewriteContext ctx)
        {
            var precisions = ctx.NumericColumnPrecisions;
            if (precisions == null || precisions.Count == 0) return sql;
            if (sql.IndexOf("CAST(", StringComparison.OrdinalIgnoreCase) < 0
                || sql.IndexOf("VALUES", StringComparison.OrdinalIgnoreCase) < 0)
                return sql;

            var sb = new StringBuilder(sql.Length + 64);
            var copied = 0;
            var scan = 0;
            while (scan < sql.Length)
            {
                var valuesOpen = IndexOfValuesOpen(sql, scan);
                if (valuesOpen < 0) break;
                scan = valuesOpen + 1;
                var i = valuesOpen + 1;
                SkipWhiteSpace(sql, ref i);
                if (!StartsWithKeyword(sql, i, "VALUES")) continue;
                i += "VALUES".Length;

                var rows = new List<List<KeyValuePair<int, int>>>();
                while (i < sql.Length)
                {
                    SkipWhiteSpace(sql, ref i);
                    if (i >= sql.Length || sql[i] != '(') break;
                    rows.Add(ParseTupleEntries(sql, ref i));
                    SkipWhiteSpace(sql, ref i);
                    if (i < sql.Length && sql[i] == ',')
                    {
                        i++;
                        continue;
                    }
                    break;
                }
                var valuesClose = i;
                if (valuesClose >= sql.Length || sql[valuesClose] != ')') continue;

                var hasNumericCast = false;
                foreach (var row in rows)
                {
                    foreach (var entry in row)
                    {
                        if (IsNumericCast(sql, entry))
                        {
                            hasNumericCast = true;
                            break;
                        }
                    }
                    if (hasNumericCast) break;
                }
                if (!hasNumericCast)
                {
                    scan = valuesClose;
                    continue;
                }

                // 形状断言：行集后须为 ") AS T ([c1],[c2],…)" 列表，且各行列数与之一致，否则 CAST 无法
                // 按位对应到列，numeric 精度将静默缺失（TDS 下 decimal(18,0) 舍入）→ 生成期抛错。
                var listMatch = ValuesAsTRx.Match(sql, valuesClose);
                if (!listMatch.Success || listMatch.Index != valuesClose)
                    throw Drift(nameof(ApplyNumericPrecision),
                        "UPDATE VALUES 行集含 numeric/decimal CAST 但其后无 ') AS T (…)' 列表形状，CAST 无法按位对应列。", sql);
                var columns = listMatch.Groups["cols"].Value.Split(',');
                foreach (var row in rows)
                {
                    if (row.Count != columns.Length)
                        throw Drift(nameof(ApplyNumericPrecision),
                            "UPDATE VALUES 行内条目数（" + row.Count + "）与 ') AS T (…)' 列数（" + columns.Length + "）不一致，numeric CAST 无法按位对应列。", sql);
                }

                foreach (var row in rows)
                {
                    for (var k = 0; k < row.Count; k++)
                    {
                        var entry = row[k];
                        var cast = CastNumericRx.Match(sql.Substring(entry.Key, entry.Value - entry.Key));
                        if (!cast.Success) continue;
                        if (!precisions.TryGetValue(StripIdentifier(columns[k]), out var precision)) continue;
                        if (precision.Length <= 0) continue; // 未声明精度（PG 裸 numeric）无精度可拼；与原 GetCastDbType 的 Length > 0 门一致
                        sb.Append(sql, copied, entry.Key - copied);
                        sb.Append("CAST(").Append(cast.Groups["inner"].Value)
                            .Append(" AS ").Append(cast.Groups["type"].Value)
                            .Append('(').Append(precision.Length).Append(',').Append(precision.DecimalDigits).Append("))");
                        copied = entry.Value;
                    }
                }
                scan = valuesClose;
            }
            if (copied == 0) return sql;
            sb.Append(sql, copied, sql.Length - copied);
            return sb.ToString();
        }

        private static bool IsNumericCast(string sql, KeyValuePair<int, int> entry) =>
            CastNumericRx.IsMatch(sql.Substring(entry.Key, entry.Value - entry.Key));

        // 定位 VALUES 块起点 "(VALUES"（允许 "(" 与 VALUES 之间空白；单引号字面量内不算），
        // 返回 "(" 的下标；无则 -1。
        private static int IndexOfValuesOpen(string sql, int from)
        {
            var i = from;
            while (i < sql.Length)
            {
                var c = sql[i];
                if (c == '\'')
                {
                    SkipSqlLiteral(sql, ref i);
                    continue;
                }
                if (c == '(')
                {
                    var j = i + 1;
                    while (j < sql.Length && char.IsWhiteSpace(sql[j])) j++;
                    if (StartsWithKeyword(sql, j, "VALUES")) return i;
                }
                i++;
            }
            return -1;
        }

        private static void SkipWhiteSpace(string sql, ref int i)
        {
            while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
        }

        // 解析 VALUES 行集中的一个元组：sql[i] 须为 "("，返回去首尾空白的条目区间 [start,end)，
        // i 停在闭括号之后。字面量/方括号标识符内的逗号与括号、嵌套括号内的逗号均不切分。
        private static List<KeyValuePair<int, int>> ParseTupleEntries(string sql, ref int i)
        {
            var entries = new List<KeyValuePair<int, int>>();
            var len = sql.Length;
            i++;
            var depth = 0;
            var start = i;
            var closed = false;
            while (i < len)
            {
                var c = sql[i];
                if (c == '\'')
                {
                    SkipSqlLiteral(sql, ref i);
                    continue;
                }
                if (c == '[')
                {
                    var end = sql.IndexOf(']', i + 1);
                    i = end < 0 ? len : end + 1;
                    continue;
                }
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    if (depth == 0)
                    {
                        AddEntry(entries, sql, start, i);
                        i++;
                        closed = true;
                        break;
                    }
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    AddEntry(entries, sql, start, i);
                    start = i + 1;
                }
                i++;
            }
            if (!closed) AddEntry(entries, sql, start, i);
            return entries;
        }

        private static void AddEntry(List<KeyValuePair<int, int>> entries, string sql, int start, int end)
        {
            while (start < end && char.IsWhiteSpace(sql[start])) start++;
            while (end > start && char.IsWhiteSpace(sql[end - 1])) end--;
            if (end > start) entries.Add(new KeyValuePair<int, int>(start, end));
        }

        private static string StripIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            return name.Trim().TrimStart('[', '"').TrimEnd(']', '"');
        }

        // ========== Step 8: NormalizeDatePart ==========

        private static string NormalizeDatePart(string sql, RewriteContext ctx)
        {
            // 形状断言：DATE_PART/EXTRACT 特征存在但四个转换模式全失配 → 漂移
            // （如 DATE_PART 字段不带引号、小写 date_part（主模式大小写敏感）、
            // extract 后无 FROM——旧实现静默放行，TDS 下 'function date_part does not exist'）。
            if ((Regex.IsMatch(sql, @"\bDATE_PART\b", RegexOptions.IgnoreCase)
                 || Regex.IsMatch(sql, @"\bextract\s*\(", RegexOptions.IgnoreCase))
                && !Regex.IsMatch(sql, @"DATE_PART\('(\w+)',\s*")
                && !Regex.IsMatch(sql, @"extract\s*\(\s*DOW\s+FROM\s+", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(sql, @"extract\s*\(\s*DOY\s+FROM\s+", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(sql, @"extract\s*\(\s*(\w+)\s+FROM\s+", RegexOptions.IgnoreCase))
                throw Drift(nameof(NormalizeDatePart),
                    "DATE_PART/EXTRACT 特征存在但四个转换模式全失配，日期函数改写将静默跳过。", sql);

            sql = Regex.Replace(sql, @"DATE_PART\('(\w+)',\s*", @"DATEPART($1, ");
            // PostgreSQL EXTRACT(field FROM expr) → T-SQL DATEPART(field, expr).
            // DOW/DOY are PostgreSQL-only names; map to T-SQL weekday/dayofyear.
            sql = Regex.Replace(sql, @"extract\s*\(\s*DOW\s+FROM\s+", "DATEPART(weekday, ", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"extract\s*\(\s*DOY\s+FROM\s+", "DATEPART(dayofyear, ", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"extract\s*\(\s*(\w+)\s+FROM\s+", "DATEPART($1, ", RegexOptions.IgnoreCase);
            return sql;
        }

        // ========== Step 9: NormalizeTrailingSpaceIdentifiers ==========

        // 透传 SQL（Select/JoinWhere/Where 字符串）内标识符与 . 之间的尾空格归一：SQL Server
        // 词法层自动 strip 而 Babelfish 不 strip，带空格标识符会解析失败（relation/column
        // does not exist）；框括号名路径已 TrimEnd，此处是唯一残留。先按单引号字面量（含
        // '' 转义）拆分只处理字面量外片段；[ 或 " 括起内容不受影响，标识符起始须词边界。
        // 纯正则替换无可失配形状，故无漂移断言。
        private static readonly Regex SqlLiteralRx = new Regex(
            @"('(?:[^']|'')*')",
            RegexOptions.Compiled);

        private static readonly Regex TrailingSpaceIdentRx = new Regex(
            @"(?<!\[)(?<!"")\b(?<id>[A-Za-z_][A-Za-z0-9_$#]*)[ \t]+\.(?=\w|\*|\[)",
            RegexOptions.Compiled);

        private static string NormalizeTrailingSpaceIdentifiers(string sql, RewriteContext ctx)
        {
            // Regex.Split 单捕获组：奇数索引 = 字面量原文（含引号），偶数索引 = 字面量外片段
            var parts = SqlLiteralRx.Split(sql);
            for (var i = 0; i < parts.Length; i += 2)
                parts[i] = TrailingSpaceIdentRx.Replace(parts[i], "${id}.");
            return string.Concat(parts);
        }

        // ========== Step 10: ApplyNoLockJoinHints（D10，可选，默认关） ==========

        // 开关 ctx.NoLockJoinHints（默认关；仅当回归断言 WITH(NOLOCK) 文本时由调用方打开）。开启后对
        // "LEFT JOIN <table> [alias]  ON" / "INNER JOIN <table> [alias]  ON"（core QueryBuilder.ToJoinString
        // 与表达式子查询 SubLeftJoin/SubInnerJoin 的产出形状）在 ON 前插入 "WITH(NOLOCK) "，位置与 core
        // TableWithString/pr1 钩子一致（别名之后）。源以 "(" 开头（派生表/子查询）不改：Babelfish 拒收派生表
        // 别名后的表提示（42601）。已含提示（WITH 开头）的子句不重复插入；单引号字面量内不处理。
        private static readonly Regex NoLockJoinRx = new Regex(
            @"\b(?<type>LEFT|INNER)\s+JOIN\s+(?<src>[^\s(][^\s]*)(?:\s+(?<alias>(?!(?:ON|WITH)\b)[^\s(][^\s]*))?(?<ws>\s+)(?=\bON\b)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string ApplyNoLockJoinHints(string sql, RewriteContext ctx)
        {
            if (!ctx.NoLockJoinHints) return sql;
            // Regex.Split 单捕获组：奇数索引 = 字面量原文（含引号），偶数索引 = 字面量外片段
            var parts = SqlLiteralRx.Split(sql);
            for (var i = 0; i < parts.Length; i += 2)
            {
                parts[i] = NoLockJoinRx.Replace(parts[i], m =>
                    m.Groups["type"].Value + " JOIN " + m.Groups["src"].Value
                    + (m.Groups["alias"].Success ? " " + m.Groups["alias"].Value : "")
                    + m.Groups["ws"].Value + "WITH(NOLOCK) ");
            }
            return string.Concat(parts);
        }
    }
}
