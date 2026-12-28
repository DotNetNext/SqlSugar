using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SonnetDB.Data;

namespace SqlSugar.SonnetDB
{
    public class SonnetDBProvider : AdoProvider
    {
        internal SonnetDBBulkScope? Bulk { get; set; }

        private bool preserveCallerTransactionOnClose;
        private string? stagingTableName;
        private bool cleaningStagingTable;

        internal void PreserveCallerTransactionOnClose() => preserveCallerTransactionOnClose = true;

        internal void TrackStagingTable(string tableName) => stagingTableName = tableName;

        internal bool IsTrackedStagingTable(string tableName) =>
            string.Equals(stagingTableName, tableName, StringComparison.OrdinalIgnoreCase);

        internal void ClearStagingTable(string tableName)
        {
            if (string.Equals(stagingTableName, tableName, StringComparison.OrdinalIgnoreCase))
                stagingTableName = null;
        }

        internal void TryCleanupStagingTable()
        {
            var tableName = stagingTableName;
            if (cleaningStagingTable || string.IsNullOrWhiteSpace(tableName))
                return;

            cleaningStagingTable = true;
            try
            {
                Context.DbMaintenance.DropTable(tableName);
            }
            catch
            {
                // Preserve the original failure and leave the transaction for the caller.
            }
            finally
            {
                cleaningStagingTable = false;
            }
        }

        public override void Close()
        {
            var preserveTransaction = Transaction != null &&
                (preserveCallerTransactionOnClose || IsFastestFailureCleanup());
            preserveCallerTransactionOnClose = false;
            TryCleanupStagingTable();
            if (preserveTransaction)
                return;

            base.Close();
        }

        private static bool IsFastestFailureCleanup()
        {
            // The shared FastestProvider validates empty update columns before the
            // provider builder is created, then closes the context from its catch.
            // Protect only that failure path so an explicit caller Close still
            // retains its normal transaction-clearing behavior.
            foreach (var frame in new StackTrace().GetFrames() ?? Array.Empty<StackFrame>())
            {
                var declaringType = frame.GetMethod()?.DeclaringType;
                if (declaringType?.IsGenericType == true &&
                    declaringType.GetGenericTypeDefinition() == typeof(FastestProvider<>))
                {
                    return true;
                }
            }

            return false;
        }

        private bool captureReaderOutputs;
        private (SugarParameter Target, IDataParameter Source)[] readerOutputs = [];

        public override IDataReader GetDataReader(string sql, params SugarParameter[] parameters)
        {
            bool procedure = CommandType == CommandType.StoredProcedure;
            if (!procedure) return base.GetDataReader(sql, parameters);
            captureReaderOutputs = true;
            readerOutputs = [];
            try
            {
                var reader = base.GetDataReader(sql, parameters);
                return reader is DbDataReader dbReader && readerOutputs.Length > 0
                    ? new SonnetDBDataReader(dbReader, readerOutputs)
                    : reader;
            }
            finally
            {
                captureReaderOutputs = false;
                readerOutputs = [];
            }
        }

        public override async Task<IDataReader> GetDataReaderAsync(string sql, params SugarParameter[] parameters)
        {
            bool procedure = CommandType == CommandType.StoredProcedure;
            if (!procedure) return await base.GetDataReaderAsync(sql, parameters).ConfigureAwait(false);
            captureReaderOutputs = true;
            readerOutputs = [];
            try
            {
                var reader = await base.GetDataReaderAsync(sql, parameters).ConfigureAwait(false);
                return reader is DbDataReader dbReader && readerOutputs.Length > 0
                    ? new SonnetDBDataReader(dbReader, readerOutputs)
                    : reader;
            }
            finally
            {
                captureReaderOutputs = false;
                readerOutputs = [];
            }
        }
        public override IDbConnection Connection
        {
            get => _DbConnection ??= new SndbConnection(Context.CurrentConnectionConfig.ConnectionString);
            set => _DbConnection = value;
        }

        public override void BeginTran(string transactionName) => base.BeginTran();

        public override void BeginTran(IsolationLevel iso, string transactionName) => base.BeginTran(iso);

        public override IDataAdapter GetAdapter() => new SonnetDBDataAdapter();

        public override DbCommand GetCommand(string sql, SugarParameter[] parameters)
        {
            var command = new SndbCommand(sql, (SndbConnection)Connection)
            {
                CommandType = CommandType,
                CommandTimeout = CommandTimeOut,
                Transaction = (SndbTransaction?)Transaction
            };
            if (parameters != null && parameters.Length > 0)
            {
                var native = (SndbParameter[])ToIDbDataParameter(parameters);
                command.Parameters.AddRange(native);
                if (captureReaderOutputs)
                    readerOutputs = parameters.Select((parameter, index) => (Target: parameter, Source: (IDataParameter)native[index]))
                        .Where(pair => pair.Source.Direction != ParameterDirection.Input).ToArray();
            }
            CheckConnection();
            return command;
        }

        public override void SetCommandToAdapter(IDataAdapter dataAdapter, DbCommand command)
        {
            ((SonnetDBDataAdapter)dataAdapter).SelectCommand = (SndbCommand)command;
        }

        public override IDataParameter[] ToIDbDataParameter(params SugarParameter[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
            {
                return null!;
            }

            var result = new SndbParameter[parameters.Length];
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                var value = parameter.Value ?? DBNull.Value;
                var dbType = parameter.DbType;
                if (dbType == System.Data.DbType.Guid)
                {
                    dbType = System.Data.DbType.String;
                    if (value != DBNull.Value) value = value.ToString()!;
                }
                if (value is DateOnly dateOnly) value = dateOnly.ToDateTime(TimeOnly.MinValue);

                var native = new SndbParameter(parameter.ParameterName, value)
                {
                    DbType = dbType,
                    Direction = parameter.Direction == 0 ? ParameterDirection.Input : parameter.Direction,
                    Size = parameter.Size
                };
                result[index] = native;
                if (native.Direction != ParameterDirection.Input)
                {
                    OutputParameters ??= new List<IDataParameter>();
                    OutputParameters.RemoveAll(it => it.ParameterName == native.ParameterName);
                    OutputParameters.Add(native);
                }
            }
            return result;
        }
    }
}
