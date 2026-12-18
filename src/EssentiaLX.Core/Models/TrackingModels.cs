using System;
using System.Collections.Generic;
using System.Linq;

namespace EssentiaLX.Core.Models
{
    public enum TrackedObjectType
    {
        Table,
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
        public string Name { get; set; } = string.Empty;
        public TrackedObjectType ObjectType { get; set; }
        public List<TrackedChangeOperation> Operations { get; set; } = new List<TrackedChangeOperation>();
        public DateTime FirstTouchedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastTouchedAtUtc { get; set; } = DateTime.UtcNow;

        // Para tablas (DML: INSERT / UPDATE / DELETE)
        public List<ExecutedTableQueryRecord> ExecutedQueries { get; set; } = new List<ExecutedTableQueryRecord>();
        public string QueriesRelativeFile { get; set; } = string.Empty;

        // Para objetos programables / tipos (SP, Function, DataType)
        public bool OriginalCaptured { get; set; }
        public bool ExistedBeforeSession { get; set; }
        public bool ExistsAfterSession { get; set; }
        public string BeforeScriptRelativeFile { get; set; } = string.Empty;
        public string AfterScriptRelativeFile { get; set; } = string.Empty;

        public string BuildUniqueKey()
        {
            return $"{(Database ?? string.Empty).Trim()}|{ObjectType}|{(Schema ?? "dbo").Trim()}.{(Name ?? string.Empty).Trim()}";
        }

        public string DisplayName
        {
            get
            {
                string obj = string.IsNullOrWhiteSpace(Schema) ? Name : $"{Schema}.{Name}";
                return string.IsNullOrWhiteSpace(Database) ? obj : $"{obj} [{Database}]";
            }
        }

        public string DisplayTypeEs
        {
            get
            {
                switch (ObjectType)
                {
                    case TrackedObjectType.Table: return "Tabla";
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
