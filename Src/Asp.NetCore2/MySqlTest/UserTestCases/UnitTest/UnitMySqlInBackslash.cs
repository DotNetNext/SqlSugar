using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace OrmTest
{
    public class UnitMySqlInBackslash
    {
        public static void Init()
        {
            const string baseConn = "Server=127.0.0.1;Port=3306;Database=test;User Id=root;Password=root";
            const string escapedKeys = "'plain','a\\\\b','c:\\\\new','it''s'";
            const string unescapedKeys = "'plain','a\\b','c:\\new','it''s'";
            const string escapedEdges = "'x\\\\''y','foo\\\\','a(\\\\''b)'";
            const string unescapedEdges = "'x\\''y','foo\\','a(\\''b)'";

            // Default sql_mode: backslash is an escape character in MySQL string literals
            VerifyMySql(baseConn, escapedKeys, escapedEdges, "'x\\\\''y'", "'a\\\\b','x\\\\''y'");
            VerifyMySql(baseConn + ";NoBackslashEscapes=false", escapedKeys, escapedEdges, "'x\\\\''y'", "'a\\\\b','x\\\\''y'");
            VerifyMySql("Server=127.0.0.1;Database=test;User Id=root;Password=\"NoBackslashEscapes=true\"", escapedKeys, escapedEdges, "'x\\\\''y'", "'a\\\\b','x\\\\''y'");

            // NO_BACKSLASH_ESCAPES enabled via connection string option
            VerifyMySql(baseConn + ";NoBackslashEscapes=true", unescapedKeys, unescapedEdges, "'x\\''y'", "'a\\b','x\\''y'");
            VerifyMySql(baseConn + ";No Backslash Escapes=true", unescapedKeys, unescapedEdges, "'x\\''y'", "'a\\b','x\\''y'");
            VerifyMySql(baseConn + ";NoBackslashEscapes=1", unescapedKeys, unescapedEdges, "'x\\''y'", "'a\\b','x\\''y'");
            VerifyMySql(baseConn + ";NoBackslashEscapes=yes", unescapedKeys, unescapedEdges, "'x\\''y'", "'a\\b','x\\''y'");

            // Non-MySQL providers remain unchanged
            string[] keys = { "plain", @"a\b", @"c:\new", "it's" };
            var sqlite = new SqlSugarClient(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = "DataSource=:memory:", IsAutoCloseConnection = true });
            AssertContains("Sqlite Queryable.In", sqlite.Queryable<KeyRow>().In(keys).ToSql().Key, $"IN ({unescapedKeys})");
            AssertContains("Sqlite Where.Contains", sqlite.Queryable<KeyRow>().Where(r => keys.Contains(r.Code)).ToSql().Key, $"IN ({unescapedKeys})");
        }

        private static void VerifyMySql(string connStr, string expectedKeys, string expectedEdges, string expectedSingleEdge, string expectedPair)
        {
            string[] keys = { "plain", @"a\b", @"c:\new", "it's" };
            string[] edgeKeys = { @"x\'y", @"foo\", @"a(\'b)" };
            var db = new SqlSugarClient(new ConnectionConfig { DbType = DbType.MySql, ConnectionString = connStr, IsAutoCloseConnection = true });
            var entities = keys.Select(k => new KeyRow { Code = k }).ToList();

            AssertContains($"Queryable.In [{connStr}]", db.Queryable<KeyRow>().In(keys).ToSql().Key, $"IN ({expectedKeys})");
            AssertContains($"Where.Contains [{connStr}]", db.Queryable<KeyRow>().Where(r => keys.Contains(r.Code)).ToSql().Key, $"IN ({expectedKeys})");
            AssertContains($"Deleteable(list) [{connStr}]", db.Deleteable(entities).ToSql().Key, $"IN ({expectedKeys})");
            AssertContains($"Deleteable.In [{connStr}]", db.Deleteable<KeyRow>().In(keys).ToSql().Key, $"IN ({expectedKeys})");

            AssertContains($"Queryable.In edges [{connStr}]", db.Queryable<KeyRow>().In(edgeKeys).ToSql().Key, $"IN ({expectedEdges})");
            AssertContains($"Where.Contains edges [{connStr}]", db.Queryable<KeyRow>().Where(r => edgeKeys.Contains(r.Code)).ToSql().Key, $"IN ({expectedEdges})");
            AssertContains($"Deleteable(entity) edge [{connStr}]", db.Deleteable(new KeyRow { Code = edgeKeys[0] }).ToSql().Key, $"IN ({expectedSingleEdge})");
            AssertContains($"Deleteable.In edges [{connStr}]", db.Deleteable<KeyRow>().In(edgeKeys).ToSql().Key, $"IN ({expectedEdges})");

            var condIn = new List<IConditionalModel> { new ConditionalModel { FieldName = "Code", ConditionalType = ConditionalType.In, FieldValue = @"a\b,x\'y" } };
            var condNotIn = new List<IConditionalModel> { new ConditionalModel { FieldName = "Code", ConditionalType = ConditionalType.NotIn, FieldValue = @"a\b,x\'y" } };
            AssertContains($"ConditionalModel.In [{connStr}]", db.Queryable<KeyRow>().Where(condIn).ToSql().Key, $"IN ({expectedPair})");
            AssertContains($"ConditionalModel.NotIn [{connStr}]", db.Queryable<KeyRow>().Where(condNotIn).ToSql().Key, $"NOT IN ({expectedPair})");

            // AdoProvider array parameter expansion
            var initParams = typeof(AdoProvider).GetMethod("InitParameters", BindingFlags.Instance | BindingFlags.NonPublic);
            object[] args = { "SELECT * FROM sqlsugar_repro_key WHERE `Code` IN (@codes)", new[] { new SugarParameter("@codes", new[] { @"a\b", @"x\'y" }) } };
            initParams.Invoke(db.Ado, args);
            AssertContains($"Ado.InitParameters [{connStr}]", (string)args[0], $"IN ({expectedPair})");
        }

        private static void AssertContains(string label, string sql, string expectedFragment)
        {
            if (!sql.Contains(expectedFragment))
            {
                throw new Exception($"{label} failed.\nExpected fragment: {expectedFragment}\nActual SQL: {sql}");
            }
        }

        [SugarTable("sqlsugar_repro_key")]
        public class KeyRow
        {
            [SugarColumn(IsPrimaryKey = true, Length = 64)]
            public string Code { get; set; }
        }
    }
}
