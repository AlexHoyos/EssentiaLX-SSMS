using System;
using System.Collections.Generic;

namespace EssentiaLX.Core.Models
{
    public enum ScriptDataMode
    {
        None,
        Insert,
        Delete,
        DeleteAndInsert
    }

    public enum DeleteGenerationStyle
    {
        WhereClause,
        RowByRowPrimaryKey
    }

    public enum OutputTarget
    {
        NewQueryWindow,
        SingleFile,
        OneFilePerObject
    }

    public enum FilterMode
    {
        Builder,
        RawSql
    }

    public sealed class ScriptingTemplate
    {
        public string SchemaVersion { get; set; } = "1.0";
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string TargetDatabaseHint { get; set; } = string.Empty;
        public bool IsGlobal { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public ScriptingOptions ScriptingOptions { get; set; } = new ScriptingOptions();
        public List<ScriptObjectSelection> Objects { get; set; } = new List<ScriptObjectSelection>();
    }

    public sealed class ScriptingOptions
    {
        public bool ScriptDrop { get; set; }
        public bool ScriptCreate { get; set; } = true;
        public ScriptDataMode ScriptDataMode { get; set; } = ScriptDataMode.None;
        public DeleteGenerationStyle DeleteStyle { get; set; } = DeleteGenerationStyle.WhereClause;
        public bool IncludeIfNotExists { get; set; } = true;
        public bool IncludeUseDatabase { get; set; } = true;
        public bool IncludeAnsiNullsAndQuotedIdentifier { get; set; } = true;
        public bool ScriptIndexes { get; set; } = true;
        public bool ScriptForeignKeys { get; set; } = true;
        public bool ScriptTriggers { get; set; }
        public bool ScriptPermissions { get; set; }
        public bool IncludeIdentityInsert { get; set; } = true;
        public string BatchSeparator { get; set; } = "GO";
        public int RowsPerBatch { get; set; } = 1000;
        public OutputTarget OutputTarget { get; set; } = OutputTarget.NewQueryWindow;
        public string OutputPath { get; set; } = string.Empty;
        public string Encoding { get; set; } = "UTF-8";
    }

    public sealed class ScriptObjectSelection
    {
        public string Schema { get; set; } = "dbo";
        public string Name { get; set; } = string.Empty;
        public string ObjectType { get; set; } = "Table";
        public DataFilterConfig DataFilter { get; set; } = new DataFilterConfig();

        public string FullName => $"[{Schema}].[{Name}]";
    }

    public sealed class DataFilterConfig
    {
        public bool Enabled { get; set; }
        public FilterMode Mode { get; set; } = FilterMode.Builder;
        public List<FilterCondition> Conditions { get; set; } = new List<FilterCondition>();
        public string RawWhereClause { get; set; } = string.Empty;
    }

    public sealed class FilterCondition
    {
        public string Column { get; set; } = string.Empty;
        public string ColumnSqlType { get; set; } = "nvarchar";
        public string Operator { get; set; } = "=";
        public string Value { get; set; } = string.Empty;
        public string SecondaryValue { get; set; } = string.Empty;
        public string LogicalConnector { get; set; } = "AND";
    }
}
