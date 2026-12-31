using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OrmTest
{
    public class UnitListParameterName
    {
        public static void Init()
        {
            var db = new SqlSugarClient(new ConnectionConfig()
            {
                ConnectionString = "DataSource=:memory:",
                DbType = DbType.Sqlite,
                IsAutoCloseConnection = true
            });
            //issue 1464: a list in @p1 also rewrote the start of @p14
            //@p1是集合时，不能改写@p14的开头部分
            Check(db, "@p1", new List<string> { "x" }, "@p14", "x");
            Check(db, "@p1", new List<int> { 1 }, "@p14", "1");
            Check(db, "p1", new List<string> { "x" }, "@p14", "x");
            Check(db, ":p1", new List<string> { "x" }, "@p14", "x");
            Check(db, "@p", new List<string> { "x" }, "@p_1", "x");
            Check(db, "@名", new List<string> { "x" }, "@名称", "x");
            Check(db, "@p1", new List<string>(), "@p14", "-1");
            Check(db, "@p", new List<string> { "x" }, "@p$tail", "x");
            //$ in a value is not a regex substitution
            Check(db, "@p1", new List<string> { "$0 $& $$" }, "@p14", "$0 $& $$");
        }

        private static void Check(SqlSugarClient db, string listName, object list, string otherName, string expected)
        {
            var name = "@" + listName.TrimStart('@', ':');
            var row = db.Ado.GetDataTable($"select {name} a, {otherName} b",
                new SugarParameter(listName, list),
                new SugarParameter(otherName, "y")).Rows[0];
            if (row["a"].ToString() != expected || row["b"].ToString() != "y")
            {
                throw new Exception($"unit list parameter name error: {listName}, a={row["a"]}, b={row["b"]}");
            }
        }
    }
}
