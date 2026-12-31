using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
namespace SqlSugar
{
    public static class DbExtensions
    {
        public static string ToJoinSqlInVals<T>(this T[] array)
        {
            if (array == null || array.Length == 0)
            {
                return ToSqlValue(string.Empty);
            }
            else
            {
                return string.Join(",", array.Where(c => c != null).Select(it => it.ToSqlValue()));
            }
        }
        public static string ToJoinSqlInValsByVarchar<T>(this T[] array)
        {
            if (array == null || array.Length == 0)
            {
                return ToSqlValue(string.Empty);
            }
            else
            {
                return string.Join(",", array.Where(c => c != null).Select(it => "N"+it.ToSqlValue()));
            }
        }
        public static string ToJoinSqlInValsN<T>(this T[] array)
        {
            if (array == null || array.Length == 0)
            {
                return ToSqlValue(string.Empty);
            }
            else
            {
                return string.Join(",", array.Where(c => c != null).Select(it => "N"+it.ToSqlValue()));
            }
        }
        public static string ToSqlValue(this object value)
        {
            if (value!=null&& UtilConstants.NumericalTypes.Contains(value.GetType()))
                return value.ToString();

            var str = value + "";
            return str.ToSqlValue();
        }

        public static string ToSqlValue(this string value)
        {
            return string.Format("'{0}'", value.ToSqlFilter());
        }

        /// <summary>
        ///Sql Filter
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static string ToSqlFilter(this string value)
        {
            if (!value.IsNullOrEmpty())
            {
                var oldLength=value.Length;
                value = value.Replace("'", "''");
                if (oldLength!=value.Length&& value.IndexOf(")")>0&&value.IndexOf(@"\''")>0) value=value.Replace("\\","\\\\");
            }
            return value;
        }

        internal static string ToJoinSqlInVals<T>(this T[] array, ConnectionConfig config)
        {
            return ToJoinSqlInVals(array, config, string.Empty);
        }

        internal static string ToJoinSqlInValsByVarchar<T>(this T[] array, ConnectionConfig config)
        {
            return ToJoinSqlInVals(array, config, "N");
        }

        internal static string ToJoinSqlInValsN<T>(this T[] array, ConnectionConfig config)
        {
            return ToJoinSqlInVals(array, config, "N");
        }

        internal static string ToSqlValue(this object value, ConnectionConfig config)
        {
            return ToSqlValue(value, GetMySqlBackslashEscapeMode(config));
        }

        /// <summary>
        /// Null for every provider but MySql, whose literals escape a backslash unless the
        /// connection string turns NO_BACKSLASH_ESCAPES on
        /// </summary>
        internal static bool? GetMySqlBackslashEscapeMode(ConnectionConfig config)
        {
            if (config == null || (config.DbType != DbType.MySql && config.DbType != DbType.MySqlConnector))
            {
                return null;
            }
            return !IsMySqlNoBackslashEscapes(config);
        }

        internal static string ToSqlValue(this object value, bool? escapeMySqlBackslash)
        {
            if (escapeMySqlBackslash == null)
            {
                return value.ToSqlValue();
            }
            if (value != null && UtilConstants.NumericalTypes.Contains(value.GetType()))
            {
                return value.ToString();
            }
            return string.Format("'{0}'", ToMySqlSqlFilter(value + "", escapeMySqlBackslash.Value));
        }

        private static string ToJoinSqlInVals<T>(T[] array, ConnectionConfig config, string prefix)
        {
            if (array == null || array.Length == 0)
            {
                return ToSqlValue(string.Empty, config);
            }
            var escapeBackslash = GetMySqlBackslashEscapeMode(config);
            return string.Join(",", array.Where(c => c != null).Select(it => prefix + ToSqlValue(it, escapeBackslash)));
        }

        private static bool IsMySqlNoBackslashEscapes(ConnectionConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.ConnectionString))
            {
                return false;
            }
            try
            {
                var builder = new DbConnectionStringBuilder { ConnectionString = config.ConnectionString };
                foreach (string key in builder.Keys)
                {
                    if (!key.Replace(" ", "").Equals("NoBackslashEscapes", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var value = Convert.ToString(builder[key]).ObjToString().Trim();
                    bool parsed;
                    if (bool.TryParse(value, out parsed))
                    {
                        return parsed;
                    }
                    return value == "1" || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // An unreadable connection string: the server default (backslash escapes on) applies
            }
            return false;
        }

        private static string ToMySqlSqlFilter(string value, bool escapeBackslash)
        {
            if (!value.IsNullOrEmpty())
            {
                if (escapeBackslash)
                {
                    value = value.Replace("\\", "\\\\");
                }
                value = value.Replace("'", "''");
            }
            return value;
        }

        /// <summary>
        /// Check field format
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static string ToCheckField(this string value)
        {
            //You can override it because the default security level is very high
            if (StaticConfig.Check_FieldFunc != null) 
            {
                return StaticConfig.Check_FieldFunc(value);
            }

            //Default method
            else  if (value != null)
            {
                if (value.IsContainsIn(";", "--"))
                {
                    throw new Exception($"{value} format error ");
                }
                else if (value.IsContainsIn("//")&& (value.Length- value.Replace("/","").Length)>=4)
                {
                    throw new Exception($"{value} format error ");
                }
                else if (value.IsContainsIn("'") && (value.Length - value.Replace("'", "").Length) % 2 != 0)
                {
                    throw new Exception($"{value} format error ");
                }
                else if (IsUpdateSql(value,"/","/"))
                {
                    Check.ExceptionEasy($"{value} format error  ", value + "不能存在  /+【update drop 等】+/ ");
                }
                else if (IsUpdateSql(value, "/", " "))
                {
                    Check.ExceptionEasy($"{value} format error  ", value + "不能存在  /+【update drop 等】+空格 ");
                }
                else if (IsUpdateSql(value, " ", "/"))
                {
                    Check.ExceptionEasy($"{value} format error  ", value + "不能存在  空格+【update drop 等】+/ ");
                }
                else if (value.ToLower().Contains(" update ")
                    || value.ToLower().Contains(" delete ")
                    || value.ToLower().Contains(" drop ")
                    || value.ToLower().Contains(" alert ")
                    || value.ToLower().Contains(" create ")
                    || value.ToLower().Contains(" insert "))
                {
                    Check.ExceptionEasy($"{value} format error  ", value + "不能存在  空格+【update drop 等】+空格 ");
                }
            }
            return value;
        }

        private static bool IsUpdateSql(string value,string left ,string right)
        {
            return value.ToLower().Contains(left+"update"+right)
                             || value.ToLower().Contains(left + "delete" + right)
                             || value.ToLower().Contains(left + "drop" + right)
                             || value.ToLower().Contains(left + "alert" + right)
                             || value.ToLower().Contains(left + "create" + right)
                             || value.ToLower().Contains(left + "insert" + right);
        }
        public static bool ContainsChinese(string input)
        {
            // 正则表达式：匹配包含至少一个中文字符的字符串
            string pattern = @"[\u4e00-\u9fa5]";
            return Regex.IsMatch(input, pattern);
        }
        public static bool IsRegexWNoContainsChinese(this string value)
        { 
            if (!ContainsChinese(value)&&Regex.IsMatch(value, @"^\w+$"))
            {
                return true;
            }
            else
            {
                return false;
            }
        }
        public static string ToCheckRegexW(this string value) 
        {
            if (Regex.IsMatch(value,@"^\w+$"))
            {
                return value;
            }
            else 
            {
                throw new Exception($"ToCheckRegexW {value} format error ");
            }
        }
        internal static string ToLower(this string value ,bool isAutoToLower)
        {
            if (value == null) return null;
            if (isAutoToLower == false) return value;
            return value.ToLower();
        }
        internal static string ToUpper(this string value, bool isAutoToUpper)
        {
            if (value == null) return null;
            if (isAutoToUpper == false) return value;
            return value.ToUpper();
        }
    }
}
