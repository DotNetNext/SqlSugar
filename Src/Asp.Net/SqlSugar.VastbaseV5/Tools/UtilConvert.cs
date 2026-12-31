using System;

// 复制自 SqlSugar 核心 internal static class UtilConvert 中、公开的 SqlSugar.Extensions.UtilExtensions 没有的那几个方法
// （EqualCase / ObjToStringNoTrim）以及载荷用到的 ObjToInt / ObjToBool。ObjToDate 等请用 SqlSugar.Extensions 的公开版本。
namespace SqlSugar.VastbaseV5Core.Tools
{
    internal static class UtilConvert
    {
        public static int ObjToInt(this object thisValue)
        {
            int reval = 0;
            if (thisValue == null) return 0;
            if (thisValue is Enum)
            {
                return Convert.ToInt32(thisValue);
            }
            if (thisValue != null && thisValue != DBNull.Value && int.TryParse(thisValue.ToString(), out reval))
            {
                return reval;
            }
            return reval;
        }

        public static int ObjToInt(this object thisValue, int errorValue)
        {
            int reval = 0;
            if (thisValue is Enum)
            {
                return (int)thisValue;
            }
            if (thisValue != null && thisValue != DBNull.Value && int.TryParse(thisValue.ToString(), out reval))
            {
                return reval;
            }
            return errorValue;
        }

        public static bool EqualCase(this string thisValue, string equalValue)
        {
            if (thisValue != null && equalValue != null)
            {
                return thisValue.ToLower() == equalValue.ToLower();
            }
            else
            {
                return thisValue == equalValue;
            }
        }

        public static string ObjToStringNoTrim(this object thisValue)
        {
            if (thisValue != null) return thisValue.ToString();
            return "";
        }

        public static bool ObjToBool(this object thisValue)
        {
            bool reval = false;
            if (thisValue != null && thisValue != DBNull.Value && bool.TryParse(thisValue.ToString(), out reval))
            {
                return reval;
            }
            return reval;
        }
    }
}
