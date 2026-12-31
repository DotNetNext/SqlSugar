using System;
using System.Data;

namespace SqlSugar.SonnetDB;

/// <summary>为外置 SonnetDB 提供程序配置一次批量操作。</summary>
public static class SonnetDBBulkExtensions
{
    /// <summary>在 using 块内执行 Fastest 操作，退出时恢复连接和日志设置，保留调用方事务。</summary>
    /// <param name="client">当前 SonnetDB 客户端。</param>
    /// <param name="batchSize">多值写入每批的行数，零表示使用默认值。</param>
    /// <param name="offIdentity">插入时保留调用方提供的自增值。</param>
    /// <param name="ignoreInsertError">使用 ON CONFLICT DO NOTHING 跳过重复键。</param>
    public static IDisposable UseSonnetDBBulk(this ISqlSugarClient client, int batchSize = 0,
        bool offIdentity = false, bool ignoreInsertError = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentOutOfRangeException.ThrowIfNegative(batchSize);
        if (client.Ado is not SonnetDBProvider provider)
            throw new InvalidOperationException("UseSonnetDBBulk requires a SonnetDB connection.");
        if (provider.Bulk != null)
            throw new InvalidOperationException("A bulk operation is already active on this connection.");

        return new SonnetDBBulkScope(provider, batchSize, offIdentity, ignoreInsertError);
    }
}

internal sealed class SonnetDBBulkScope : IDisposable
{
    private readonly SonnetDBProvider provider;
    private readonly bool autoClose;
    private readonly bool disableSeparation;
    private readonly bool logEvents;
    private readonly bool wasClosed;

    internal int BatchSize { get; }
    internal bool OffIdentity { get; }
    internal bool IgnoreInsertError { get; }

    internal SonnetDBBulkScope(SonnetDBProvider provider, int batchSize, bool offIdentity, bool ignoreInsertError)
    {
        this.provider = provider;
        BatchSize = batchSize;
        OffIdentity = offIdentity;
        IgnoreInsertError = ignoreInsertError;
        autoClose = provider.Context.CurrentConnectionConfig.IsAutoCloseConnection;
        disableSeparation = provider.IsDisableMasterSlaveSeparation;
        logEvents = provider.IsEnableLogEvent;
        wasClosed = provider.Connection.State == ConnectionState.Closed;
        provider.Bulk = this;
        provider.Context.CurrentConnectionConfig.IsAutoCloseConnection = false;
    }

    public void Dispose()
    {
        if (provider.Bulk != this) return;
        provider.TryCleanupStagingTable();
        provider.Bulk = null;
        provider.Context.CurrentConnectionConfig.IsAutoCloseConnection = autoClose;
        provider.IsDisableMasterSlaveSeparation = disableSeparation;
        provider.IsEnableLogEvent = logEvents;
        if (wasClosed && provider.Transaction == null && provider.Connection.State != ConnectionState.Closed)
            provider.Close();
    }
}
