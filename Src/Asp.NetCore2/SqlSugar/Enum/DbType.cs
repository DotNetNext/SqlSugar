﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlSugar
{
    public enum DbType
    {
        MySql,
        SqlServer,
        Sqlite,
        Oracle,
        PostgreSQL,
        Dm,
        Kdbndp,
        Oscar,
        MySqlConnector,
        Access,
        OpenGauss,
        QuestDB,
        HG,
        ClickHouse,
        GBase,
        Odbc,
        OceanBaseForOracle,
        TDengine,
        GaussDB,
        OceanBase,
        Tidb,
        Vastbase,
        PolarDB,
        Doris,
        Xugu,
        GoldenDB,
        TDSQLForPGODBC,
        TDSQLForOracleODBC,
        TDSQL,
        HANA,
        DB2,
        GaussDBNative,
        DuckDB,
        MongoDb,
        IoTDB,
        SonnetDB,
        Custom = 900
    }
}
