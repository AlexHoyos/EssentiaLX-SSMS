using System;
using System.Globalization;
using System.Text;

namespace EssentiaLX.Core.Scripting
{
    public static class SqlLiteralFormatter
    {
        public static string FormatValue(object value, string sqlTypeName)
        {
            if (value == null || value is DBNull)
            {
                return "NULL";
            }

            string normalizedType = (sqlTypeName ?? string.Empty).Trim().ToLowerInvariant();

            switch (value)
            {
                case bool b:
                    return b ? "1" : "0";
                case byte by:
                    return by.ToString(CultureInfo.InvariantCulture);
                case short s:
                    return s.ToString(CultureInfo.InvariantCulture);
                case int i:
                    return i.ToString(CultureInfo.InvariantCulture);
                case long l:
                    return l.ToString(CultureInfo.InvariantCulture);
                case decimal dec:
                    return dec.ToString(CultureInfo.InvariantCulture);
                case double dbl:
                    return dbl.ToString("R", CultureInfo.InvariantCulture);
                case float flt:
                    return flt.ToString("R", CultureInfo.InvariantCulture);
                case Guid guid:
                    return $"CAST(N'{guid:D}' AS UNIQUEIDENTIFIER)";
                case byte[] bytes:
                    return FormatBinary(bytes);
                case DateTimeOffset dto:
                    return $"CAST(N'{dto:yyyy-MM-ddTHH:mm:ss.fffffffzzz}' AS DATETIMEOFFSET)";
                case TimeSpan ts:
                    return $"CAST(N'{ts:c}' AS TIME)";
                case DateTime dt:
                    if (normalizedType == "date")
                    {
                        return $"CAST(N'{dt:yyyy-MM-dd}' AS DATE)";
                    }
                    if (normalizedType == "datetime2")
                    {
                        return $"CAST(N'{dt:yyyy-MM-ddTHH:mm:ss.fffffff}' AS DATETIME2)";
                    }
                    if (normalizedType == "smalldatetime")
                    {
                        return $"CAST(N'{dt:yyyy-MM-ddTHH:mm:ss}' AS SMALLDATETIME)";
                    }
                    return $"CAST(N'{dt:yyyy-MM-ddTHH:mm:ss.fff}' AS DATETIME)";
                case string str:
                    string escaped = str.Replace("'", "''");
                    if (normalizedType == "xml")
                    {
                        return $"CAST(N'{escaped}' AS XML)";
                    }
                    bool isUnicode = normalizedType == "nvarchar" || normalizedType == "nchar" || normalizedType == "ntext" || string.IsNullOrEmpty(normalizedType);
                    return isUnicode ? $"N'{escaped}'" : $"'{escaped}'";
                default:
                    string fallback = Convert.ToString(value, CultureInfo.InvariantCulture)?.Replace("'", "''") ?? string.Empty;
                    return $"N'{fallback}'";
            }
        }

        private static string FormatBinary(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2 + 2);
            sb.Append("0x");
            foreach (byte b in bytes)
            {
                sb.Append(b.ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
