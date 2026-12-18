using System;
using System.Collections.Generic;
using System.Linq;

namespace EssentiaLX.Core.Models
{
    public enum TrackedObjectType
    {
        Table,
        Index,
        StoredProcedure,
        Function,
        DataType
    }

    public enum TrackedChangeOperation
    {
        Insert,
        Update,
        Delete,
        Create,
        Alter,
        Drop
    }

    public sealed class ExecutedTableQueryRecord
    {
        public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
        public TrackedChangeOperation Operation { get; set; }
        public string SqlText { get; set; } = string.Empty;
    }

    public sealed class TrackedObjectEntry
    {
        public string Database { get; set; } = string.Empty;
        public string Schema { get; set; } = "dbo";
        public string ParentObjectName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public TrackedObjectType ObjectType { get; set; }
        public List<TrackedChangeOperation> Operations { get; set; } = new List<TrackedChangeOperation>();
        public DateTime FirstTouchedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastTouchedAtUtc { get; set; } = DateTime.UtcNow;

        // Queries ejecutados sobre la tabla (DML: INSERT/UPDATE/DELETE y DDL: CREATE/ALTER/DROP)
        public List<ExecutedTableQueryRecord> ExecutedQueries { get; set; } = new List<ExecutedTableQueryRecord>();
        public string QueriesRelativeFile { get; set; } = string.Empty;

        // Snapshots Original (antes del 1er cambio DDL) y Actual (al detener sesión)
        public bool HasDdlChanges { get; set; }
        public bool OriginalCaptured { get; set; }
        public bool ExistedBeforeSession { get; set; }
        public bool ExistsAfterSession { get; set; }
        public string BeforeScriptRelativeFile { get; set; } = string.Empty;
        public string AfterScriptRelativeFile { get; set; } = string.Empty;

        public string BuildUniqueKey()
        {
            string db = (Database ?? string.Empty).Trim();
            string schema = (Schema ?? "dbo").Trim();
            string parent = (ParentObjectName ?? string.Empty).Trim();
            string name = (Name ?? string.Empty).Trim();

            return string.IsNullOrEmpty(parent)
                ? $"{db}|{ObjectType}|{schema}.{name}"
                : $"{db}|{ObjectType}|{schema}.{parent}.{name}";
        }

        public string DisplayName
        {
            get
            {
                string qualified;
                if (!string.IsNullOrWhiteSpace(ParentObjectName))
                {
                    qualified = string.IsNullOrWhiteSpace(Schema)
                        ? $"{ParentObjectName}.{Name}"
                        : $"{Schema}.{ParentObjectName}.{Name}";
                }
                else
                {
                    qualified = string.IsNullOrWhiteSpace(Schema) ? Name : $"{Schema}.{Name}";
                }

                return string.IsNullOrWhiteSpace(Database) ? qualified : $"{qualified} [{Database}]";
            }
        }

        public string DisplayTypeEs
        {
            get
            {
                switch (ObjectType)
                {
                    case TrackedObjectType.Table: return "Tabla";
                    case TrackedObjectType.Index: return "Índice";
                    case TrackedObjectType.StoredProcedure: return "Procedimiento almacenado";
                    case TrackedObjectType.Function: return "Función";
                    case TrackedObjectType.DataType: return "Tipo de dato";
                    default: return "Objeto";
                }
            }
        }

        public string OperationsSummary => Operations == null || Operations.Count == 0
            ? string.Empty
            : string.Join(", ", Operations.Select(o => o.ToString().ToUpperInvariant()));
    }

    public sealed class TrackingSessionManifest
    {
        public string SchemaVersion { get; set; } = "1.0";
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public string ServerName { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime StoppedAtUtc { get; set; } = DateTime.UtcNow;
        public List<TrackedObjectEntry> AffectedObjects { get; set; } = new List<TrackedObjectEntry>();

        public string DisplayHeader => $"{Name}  ({StartedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} — {AffectedObjects?.Count ?? 0} objeto(s))";
    }
}
