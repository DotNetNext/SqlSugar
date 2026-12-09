using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using SqlSugar;

namespace SqlSugar.VastbaseV5Core.Tools
{
    /// <summary>
    /// 外置包对核心 internal 成员的替代物：UtilMethods.GetConvertValue（复制）、ErrorMessage.ConnnectionOpen（内联）、
    /// ListAnyParameter（核心 internal 类，经 MethodCallExpressionResolve_Helper 创建后放进 MethodCallExpressionModel.Args，
    /// 运行时类型身份无法复制，只能反射读其公开 getter）。
    /// </summary>
    internal static class VastbaseV5CoreUtil
    {
        public static string ConnnectionOpen
        {
            get
            {
                return "Connection open error . {0} (连接数据库过程中发生错误，检查服务器是否正常、连接字符串是否正确。错误信息：{0})";
            }
        }

        public static object GetConvertValue(object entityValue)
        {
            if (entityValue != null && entityValue is DateTime)
            {
                entityValue = ((DateTime)entityValue).ToString("yyyy-MM-dd HH:mm:ss.fff");
            }
            return entityValue;
        }

        private static readonly ConcurrentDictionary<string, Func<object, object>> _getters =
            new ConcurrentDictionary<string, Func<object, object>>();

        public static ListAnyParameterView ReadListAnyParameter(object value)
        {
            if (value == null)
            {
                return null;
            }
            var type = value.GetType();
            var name = Get(type, "Name")(value) as string;
            var sql = Get(type, "Sql")(value) as string;
            var columns = Get(type, "Columns")(value) as List<EntityColumnInfo>;
            var convert = Get(type, "ConvetColumnFunc")(value) as Func<string, string>;
            return new ListAnyParameterView(name, sql, columns, convert);
        }

        private static Func<object, object> Get(Type type, string property)
        {
            return _getters.GetOrAdd(type.AssemblyQualifiedName + "::" + property, _ =>
            {
                var pi = type.GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
                if (pi == null || pi.GetMethod == null)
                {
                    throw new MissingMemberException(type.FullName, property);
                }
                var getter = pi.GetMethod;
                return o => getter.Invoke(o, null);
            });
        }
    }

    internal sealed class ListAnyParameterView
    {
        public string Name { get; }
        public string Sql { get; }
        public List<EntityColumnInfo> Columns { get; }
        public Func<string, string> ConvetColumnFunc { get; }

        public ListAnyParameterView(string name, string sql, List<EntityColumnInfo> columns, Func<string, string> convert)
        {
            Name = name;
            Sql = sql;
            Columns = columns;
            ConvetColumnFunc = convert;
        }
    }
}
