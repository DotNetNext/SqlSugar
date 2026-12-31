# SonnetDB 与 SqlSugar 适配

验证日期为 2026-12-27。适配依赖公开 NuGet `SonnetDB 5.2.0`，目标框架为 `net10.0`。本次使用公开包重新执行 `SonnetDBTest --check-capabilities`，并保留 5.0.0 三协议审计作为历史证据。候选包、公开包、上游合入和真实部署仍分别记录。

## 适配原则

SonnetDB 是 SqlSugar 的一个数据库提供程序。适配层实现连接、参数、SQL 方言、批量写入和元数据方言，通用查询、表达式解析、实体映射、CodeFirst 及 Fastest 流程继续复用 SqlSugar。

数据库已经提供的能力通过现有 SqlSugar 公开入口直接使用。适配层不添加能力白名单，不把已支持的入口提前拒绝，不复制数据库解析器，不改调用方事务边界，也不把逐行执行当作批量实现。

## 与 SqlSugar 主库的边界

按[维护者的要求](https://github.com/DotNetNext/SqlSugar/pull/1457#issuecomment-8110618910)，以 [IoTDB 接入提交 edddd444a](https://github.com/DotNetNext/SqlSugar/commit/edddd444a5f3f5b26e292ad082a5a99914676c1f) 为基线。主库仅新增两处注册。

| 文件 | 变动 |
| --- | --- |
| `Enum/DbType.cs` | 在 IoTDB 后追加 `SonnetDB`，保留上游枚举值。 |
| `Abstract/SugarProvider/SqlSugarAccessory.cs` | 按外置提供程序机制加载 `SqlSugar.SonnetDBCore`。 |

**从旧版 fork 升级时请检查数字配置。** 旧版 SonnetDB 使用的 34 已由上游分配给 IoTDB，当前 SonnetDB 为 35。建议使用 `DbType.SonnetDB` 并重新编译使用旧枚举常量的应用。只迁移明确属于旧 SonnetDB 的数字配置。

提供程序与测试项目独立构建，`SqlSugarCore.sln` 保持上游版本。外置程序集提供 `SqlSugar.SonnetDB*` 工厂别名，避免反射工厂首次查找失败后进入全局 `NoCache` 模式。单主键移除通过 CodeFirst 的 `KeyAction` 查询实际约束名。DbFirst 通过构造函数模板和类生成回调处理默认值。插入差异日志的条件参数按实体列类型绑定。TIME 仅在绑定到 TimeSpan 时转换，原生读取器和 DataTable 保留 TimeOnly。

## 批量写入

| 入口 | 执行方式 | 一万行结果 |
| --- | --- | --- |
| `Insertable(list).PageSize(1000)` | 每批一条参数化多值 `INSERT` | 10 批，影响行数和读回数据一致 |
| `Updateable(list).PageSize(1000)` | 每批一条参数化 `UPDATE ... CASE` | 10 批，主键和复合键均通过 |
| `Fastest.BulkCopy` | 参数化多值 `INSERT` | 10 批，实际写入一万行 |
| `Fastest.BulkUpdate` | 工作表批量导入后单条 `UPDATE ... FROM` | 实际更新一万行 |
| `Fastest.BulkMerge` | 集合 `UPDATE` 后 `INSERT ... SELECT ... WHERE NOT EXISTS` | 插入和更新结果一致 |

普通集合写入继续使用 `db.Fastest<T>()`。上游 Fastest 对外置提供程序不转发 `BatchSize()`、`OffIdentity()` 和 `IgnoreInsertError()`。使用这些选项或需要在失败后继续操作调用方事务时，请在同一个客户端上用 `UseSonnetDBBulk` 包住一次操作。

```csharp
using SqlSugar.SonnetDB;

using (db.UseSonnetDBBulk(batchSize: 1000, offIdentity: true, ignoreInsertError: true))
{
    await db.Fastest<Order>().BulkCopyAsync(orders);
}

using (db.UseSonnetDBBulk())
{
    await db.Fastest<Order>().BulkUpdateAsync(changes);
}
```

`batchSize` 为 0 时默认每批 1000 行。`offIdentity` 保留显式自增列值，`ignoreInsertError` 对批量插入使用 `ON CONFLICT DO NOTHING`，其他错误照常抛出。异步操作须在块内等待完成。同一连接不支持嵌套使用。

退出时恢复自动关闭、主从分离和日志开关，只关闭本次打开且没有事务的连接。批量建表、装载、更新或最终清理失败时，provider 会重试清理本次临时表，保留调用方事务和连接状态。事务的提交和回滚由调用方决定。未使用该扩展时，SonnetDB provider 仍会保护调用方事务，批量选项仍沿用上游 Fastest 的接口限制。

字典批量插入先建立所有输入行的统一列清单，再按列名取值。缺失列使用 `DEFAULT`，输入行顺序保持不变。只有自增列的 `Fastest.BulkCopy` 生成一条多值 `DEFAULT` 插入。只有自增列的 `BulkMerge` 在执行目标表更新前明确拒绝，避免只完成一半操作。

DbMaintenance 读取 `REMARKS` 和 `CHARACTER_MAXIMUM_LENGTH`，保留表或列限定名的 schema 部分，并在元数据读取后关闭本次打开的连接。远程 `GetDataBaseList` 执行 `SHOW DATABASES`，嵌入式连接继续返回当前物理库。表和列备注中的单引号会按 SonnetDB SQL 字符串规则转义。外置读取器只在底层对象是 `DbDataReader` 且有输出参数时包装，其他 `IDataReader` 保持原对象。

## 完整性检查

Windows 嵌入式运行公开 `SonnetDB 5.2.0` 包，`--check-capabilities` 通过 28 组检查，其中包括 19 组功能和 9 组能力检查。覆盖范围包括以下项目。

- 基类 CodeFirst 的事务 DDL、按实际约束名移除单主键并保留数据
- 批量建临时表、装载、更新和删表四个阶段的注入失败，检查调用方事务、设置恢复与后续重试
- ADO 多语句与 `NextResult`
- 原生会话临时表与 CTAS
- 事务行锁与 NOWAIT
- 高有效位 decimal 参数
- 显式 `DATETIME2` 的 100ns 参数
- 旧 `DATETIME` 对亚毫秒参数的明确拒绝
- `ALTER DECIMAL(p,s)` 精度元数据
- 子查询 `Take(n)` 限制值保真
- 默认值插入、自增回写、仅自增列的多行 `DEFAULT` 和单条 `RETURNING`
- DATETIME2 DbFirst 反向映射
- 字典批量插入的列名对齐和缺列默认值
- Fastest 的显式 `DbType.DateTime2` 参数
- 只有自增列的 BulkCopy 和 BulkMerge 拒绝边界
- 显式 STRING 长度、表列备注和自动关闭连接
- DROP 临时表失败后的重试、事务提交和工作表清理

同一套公开包回归还通过维护接口、同步和异步自增键、分页、窗口、JSON、日期、字符串、复合键、关联更新、删除、DbFirst 模型编译和集合 DML 回滚。

## 三协议消费者证据

SonnetDB 5.0.0 发布审计记录了 provider source `18f9df7ede7b575b6caba5f46bcc070a4da95784` 的三协议结果。2026-12-27 的 5.2.0 复核使用公开 NuGet 嵌入式入口，三协议消费者复验未在本轮执行。适配修复集中在 SonnetDB provider 的 SQL 生成、类型映射和公开包依赖。

| 协议 | 结果 |
| --- | --- |
| embedded | 93/93 PASS |
| REST | 93/93 PASS |
| HTTP/2 Frame | 93/93 PASS |

审计文件为 [release-5.0-20261104-public-acceptance.json](https://github.com/IoTSharp/SonnetDB/blob/main/docs/audits/release-5.0-20261104-public-acceptance.json)。该文件只证明 5.0.0 的三协议结果，不替代本轮 5.2.0 包回归。

## 交付边界

以上结果限本 PR 的 SonnetDB 外置提供程序和本地嵌入式回归。REST、HTTP/2 Frame、NativeAOT、公开发行、生产负载和部署仍各自独立验收。上游评审和合入状态以 GitHub PR 当前回读为准。

运行验证项目的命令如下。

```powershell
dotnet build Src/Asp.NetCore2/SonnetDBTest/SonnetDBTest.csproj -c Release
dotnet run --project Src/Asp.NetCore2/SonnetDBTest/SonnetDBTest.csproj -c Release -- --check-capabilities
```
