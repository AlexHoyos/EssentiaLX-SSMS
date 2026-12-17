using System.Collections.Generic;

namespace EssentiaLX.Scripting.Models
{
    public sealed class DatabaseObjectSummary
    {
        public string Database { get; set; } = string.Empty;
        public string Schema { get; set; } = "dbo";
        public string Name { get; set; } = string.Empty;
        public string ObjectType { get; set; } = "Table";
        public string FullName => $"[{Schema}].[{Name}]";
    }

    public sealed class ColumnMetadata
    {
        public string Name { get; set; } = string.Empty;
        public string SqlTypeName { get; set; } = string.Empty;
        public bool IsIdentity { get; set; }
        public bool IsComputed { get; set; }
        public bool IsPrimaryKey { get; set; }
        public bool IsNullable { get; set; }

        public bool IsExcludedFromInsert =>
            IsComputed ||
            string.Equals(SqlTypeName, "timestamp", System.StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SqlTypeName, "rowversion", System.StringComparison.OrdinalIgnoreCase);
    }

    public sealed class ForeignKeyEdge
    {
        public string ParentTable { get; set; } = string.Empty;
        public string ChildTable { get; set; } = string.Empty;
    }

    public sealed class FilterValidationResult
    {
        public bool IsValid { get; set; }
        public long MatchingRowCount { get; set; }
        public string EffectiveWhereClause { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
    }

    public sealed class ScriptGenerationResult
    {
        public string GeneratedScript { get; set; } = string.Empty;
        public List<string> WrittenFiles { get; set; } = new List<string>();
        public List<string> MissingObjects { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
