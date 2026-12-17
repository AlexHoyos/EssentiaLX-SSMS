using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Core.Filtering
{
    public static class WhereClauseBuilder
    {
        private static readonly HashSet<string> AllowedOperators = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "=", "<>", "!=", ">", ">=", "<", "<=", "LIKE", "NOT LIKE", "IN", "NOT IN", "BETWEEN", "IS NULL", "IS NOT NULL"
        };

        public static string Build(DataFilterConfig filter)
        {
            if (filter == null || !filter.Enabled)
            {
                return string.Empty;
            }

            if (filter.Mode == FilterMode.RawSql)
            {
                return (filter.RawWhereClause ?? string.Empty).Trim();
            }

            if (filter.Conditions == null || filter.Conditions.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < filter.Conditions.Count; i++)
            {
                var c = filter.Conditions[i];
                if (string.IsNullOrWhiteSpace(c.Column)) continue;

                string op = (c.Operator ?? "=").Trim().ToUpperInvariant();
                if (!AllowedOperators.Contains(op))
                {
                    throw new InvalidOperationException($"Operador de filtro no soportado: '{c.Operator}'.");
                }

                if (sb.Length > 0)
                {
                    string conn = string.Equals(c.LogicalConnector, "OR", StringComparison.OrdinalIgnoreCase) ? "OR" : "AND";
                    sb.Append(' ').Append(conn).Append(' ');
                }

                string col = QuoteIdentifier(c.Column);
                if (op == "IS NULL" || op == "IS NOT NULL")
                {
                    sb.Append(col).Append(' ').Append(op);
                }
                else if (op == "BETWEEN")
                {
                    string v1 = FormatConditionLiteral(c.Value, c.ColumnSqlType);
                    string v2 = FormatConditionLiteral(c.SecondaryValue, c.ColumnSqlType);
                    sb.Append(col).Append(" BETWEEN ").Append(v1).Append(" AND ").Append(v2);
                }
                else if (op == "IN" || op == "NOT IN")
                {
                    var items = (c.Value ?? string.Empty)
                        .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(v => FormatConditionLiteral(v.Trim(), c.ColumnSqlType));
                    sb.Append(col).Append(' ').Append(op).Append(" (").Append(string.Join(", ", items)).Append(')');
                }
                else
                {
                    string v = FormatConditionLiteral(c.Value, c.ColumnSqlType);
                    sb.Append(col).Append(' ').Append(op).Append(' ').Append(v);
                }
            }

            return sb.ToString();
        }

        public static string QuoteIdentifier(string identifier)
        {
            string cleaned = (identifier ?? string.Empty).Trim().Trim('[', ']').Replace("]", "]]");
            return $"[{cleaned}]";
        }

        private static string FormatConditionLiteral(string rawValue, string sqlType)
        {
            string type = (sqlType ?? string.Empty).Trim().ToLowerInvariant();
            string trimmed = (rawValue ?? string.Empty).Trim();

            if (IsNumericType(type) && decimal.TryParse(trimmed, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
            {
                return trimmed;
            }

            if (type == "bit")
            {
                if (trimmed == "1" || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)) return "1";
                if (trimmed == "0" || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)) return "0";
            }

            string escaped = trimmed.Replace("'", "''");
            bool isUnicode = type == "nvarchar" || type == "nchar" || type == "ntext";
            return isUnicode ? $"N'{escaped}'" : $"'{escaped}'";
        }

        private static bool IsNumericType(string type)
        {
            return type == "int" || type == "bigint" || type == "smallint" || type == "tinyint"
                || type == "decimal" || type == "numeric" || type == "money" || type == "smallmoney"
                || type == "float" || type == "real";
        }
    }
}
