using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Analysis;
using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using Microsoft.Data.SqlClient;

namespace EssentiaLX.Scripting.Services
{
    public sealed class PendingTrackingSession
    {
        public string ServerName { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; }
        public DateTime StoppedAtUtc { get; set; }
        public List<TrackedObjectEntry> AffectedObjects { get; set; } = new List<TrackedObjectEntry>();
        public Dictionary<string, string> BeforeScripts { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> AfterScripts { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gestiona la sesión activa de seguimiento de cambios (Tracking):
    /// - Deduplica los objetos afectados en una lista general.
    /// - Para tablas: registra las sentencias INSERT, UPDATE y DELETE ejecutadas.
    /// - Para procedimientos, funciones y tipos de datos: captura una copia local del script original
    ///   ANTES de la primera ejecución de cambio (omitiendo capturas posteriores) y captura el estado final al detener la sesión.
    /// </summary>
    public sealed class ChangeTrackingService
    {
        private readonly TrackingSessionRepository _repository;
        private readonly FileLogger _logger;
        private readonly TSqlChangeTrackingAnalyzer _analyzer = new TSqlChangeTrackingAnalyzer();
        private readonly SmoDdlScriptGenerator _ddlGenerator = new SmoDdlScriptGenerator();
        private readonly object _sync = new object();

        private bool _isTrackingActive;
        private DateTime _startedAtUtc;
        private string _activeServerName = string.Empty;
        private readonly Dictionary<string, TrackedObjectEntry> _activeObjects =
            new Dictionary<string, TrackedObjectEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _beforeScripts =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _objectConnectionStrings =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public event EventHandler TrackingStateChanged;

        public bool IsTrackingActive
        {
            get { lock (_sync) return _isTrackingActive; }
        }

        public int ActiveAffectedObjectCount
        {
            get { lock (_sync) return _activeObjects.Count; }
        }

        public TrackingSessionRepository Repository => _repository;

        public ChangeTrackingService(TrackingSessionRepository repository, FileLogger logger = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _logger = logger;
        }

        public void StartSession(string serverName = null)
        {
            lock (_sync)
            {
                _activeObjects.Clear();
                _beforeScripts.Clear();
                _objectConnectionStrings.Clear();
                _startedAtUtc = DateTime.UtcNow;
                _activeServerName = serverName ?? string.Empty;
                _isTrackingActive = true;
                PrepareStagingDirectory();
            }

            _logger?.Info($"Sesión de Tracking iniciada (Servidor='{_activeServerName}').");
            TrackingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Se invoca de forma síncrona justo ANTES de que SSMS ejecute un lote o consulta SQL.
        /// </summary>
        public void RecordBeforeExecution(string sqlToExecute, string connectionString, string activeDatabase)
        {
            if (!IsTrackingActive || string.IsNullOrWhiteSpace(sqlToExecute)) return;

            IReadOnlyList<DetectedSqlChange> detectedChanges;
            try
            {
                detectedChanges = _analyzer.Analyze(sqlToExecute, activeDatabase);
            }
            catch (Exception ex)
            {
                _logger?.Error("Error analizando SQL en sesión de Tracking.", ex);
                return;
            }

            if (detectedChanges == null || detectedChanges.Count == 0) return;

            DateTime now = DateTime.UtcNow;

            foreach (var change in detectedChanges)
            {
                string effectiveDb = string.IsNullOrWhiteSpace(change.Database)
                    ? (activeDatabase ?? string.Empty).Trim()
                    : change.Database.Trim();

                TrackedObjectEntry entry;
                string uniqueKey;
                bool shouldCaptureOriginal = false;

                lock (_sync)
                {
                    if (!_isTrackingActive) return;

                    var probe = new TrackedObjectEntry
                    {
                        Database = effectiveDb,
                        Schema = string.IsNullOrWhiteSpace(change.Schema) ? "dbo" : change.Schema.Trim(),
                        ParentObjectName = (change.ParentObjectName ?? string.Empty).Trim(),
                        Name = change.Name.Trim(),
                        ObjectType = change.ObjectType
                    };
                    uniqueKey = probe.BuildUniqueKey();

                    if (!_activeObjects.TryGetValue(uniqueKey, out entry))
                    {
                        probe.FirstTouchedAtUtc = now;
                        probe.LastTouchedAtUtc = now;
                        entry = probe;
                        _activeObjects[uniqueKey] = entry;
                    }
                    else
                    {
                        entry.LastTouchedAtUtc = now;
                    }

                    if (!entry.Operations.Contains(change.Operation))
                    {
                        entry.Operations.Add(change.Operation);
                    }

                    if (!string.IsNullOrWhiteSpace(connectionString))
                    {
                        _objectConnectionStrings[uniqueKey] = connectionString;
                    }

                    bool isDdlOp = change.Operation == TrackedChangeOperation.Create
                                   || change.Operation == TrackedChangeOperation.Alter
                                   || change.Operation == TrackedChangeOperation.Drop;

                    if (change.ObjectType == TrackedObjectType.Table)
                    {
                        entry.ExecutedQueries.Add(new ExecutedTableQueryRecord
                        {
                            ExecutedAtUtc = now,
                            Operation = change.Operation,
                            SqlText = change.StatementSql
                        });

                        if (isDdlOp)
                        {
                            entry.HasDdlChanges = true;
                            if (!entry.OriginalCaptured)
                            {
                                entry.OriginalCaptured = true;
                                shouldCaptureOriginal = true;
                            }
                        }
                    }
                    else
                    {
                        entry.HasDdlChanges = true;
                        if (change.ObjectType == TrackedObjectType.Index)
                        {
                            entry.ExecutedQueries.Add(new ExecutedTableQueryRecord
                            {
                                ExecutedAtUtc = now,
                                Operation = change.Operation,
                                SqlText = change.StatementSql
                            });
                        }

                        if (!entry.OriginalCaptured)
                        {
                            // Marcamos inmediatamente para que si el mismo lote toca dos veces el mismo objeto, solo capturemos el original una vez.
                            entry.OriginalCaptured = true;
                            shouldCaptureOriginal = true;
                        }
                    }
                }

                if (shouldCaptureOriginal)
                {
                    string originalSql = CaptureObjectDefinitionSafe(
                        connectionString,
                        effectiveDb,
                        entry.Schema,
                        entry.ParentObjectName,
                        entry.Name,
                        entry.ObjectType,
                        out bool existed);

                    string displayTarget = string.IsNullOrWhiteSpace(entry.ParentObjectName)
                        ? $"[{entry.Schema}].[{entry.Name}]"
                        : $"[{entry.Schema}].[{entry.ParentObjectName}].[{entry.Name}]";

                    string finalBeforeText = existed
                        ? originalSql
                        : $"-- El objeto {displayTarget} no existía en [{effectiveDb}] antes de esta sesión de seguimiento.";

                    lock (_sync)
                    {
                        entry.ExistedBeforeSession = existed;
                        _beforeScripts[uniqueKey] = finalBeforeText;
                    }

                    SaveStagingBeforeScript(uniqueKey, finalBeforeText);
                }
            }
        }

        /// <summary>
        /// Detiene la sesión activa y captura la definición actual (post-cambio) de todos los objetos afectados que no sean tablas.
        /// </summary>
        public async Task<PendingTrackingSession> StopAndCaptureAfterStateAsync(
            string fallbackConnectionString,
            CancellationToken ct = default)
        {
            List<TrackedObjectEntry> snapshotEntries;
            Dictionary<string, string> beforeCopy;
            Dictionary<string, string> connCopy;
            DateTime started;
            DateTime stopped = DateTime.UtcNow;
            string serverName;

            lock (_sync)
            {
                if (!_isTrackingActive) return null;
                _isTrackingActive = false;

                started = _startedAtUtc;
                serverName = _activeServerName;
                snapshotEntries = _activeObjects.Values
                    .OrderBy(e => e.ObjectType)
                    .ThenBy(e => e.Database, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Schema, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                beforeCopy = new Dictionary<string, string>(_beforeScripts, StringComparer.OrdinalIgnoreCase);
                connCopy = new Dictionary<string, string>(_objectConnectionStrings, StringComparer.OrdinalIgnoreCase);
            }

            TrackingStateChanged?.Invoke(this, EventArgs.Empty);

            var afterScripts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            await Task.Run(() =>
            {
                foreach (var entry in snapshotEntries)
                {
                    if (ct.IsCancellationRequested) break;
                    if (entry.ObjectType == TrackedObjectType.Table && !entry.HasDdlChanges) continue;

                    string key = entry.BuildUniqueKey();
                    string connStr = connCopy.TryGetValue(key, out string recordedConn) && !string.IsNullOrWhiteSpace(recordedConn)
                        ? recordedConn
                        : fallbackConnectionString;

                    string currentSql = CaptureObjectDefinitionSafe(
                        connStr,
                        entry.Database,
                        entry.Schema,
                        entry.ParentObjectName,
                        entry.Name,
                        entry.ObjectType,
                        out bool existsNow);

                    string displayTarget = string.IsNullOrWhiteSpace(entry.ParentObjectName)
                        ? $"[{entry.Schema}].[{entry.Name}]"
                        : $"[{entry.Schema}].[{entry.ParentObjectName}].[{entry.Name}]";

                    entry.ExistsAfterSession = existsNow;
                    afterScripts[key] = existsNow
                        ? currentSql
                        : $"-- El objeto {displayTarget} no existe en [{entry.Database}] al finalizar la sesión (eliminado o no creado).";
                }
            }, ct);

            return new PendingTrackingSession
            {
                ServerName = serverName,
                StartedAtUtc = started,
                StoppedAtUtc = stopped,
                AffectedObjects = snapshotEntries,
                BeforeScripts = beforeCopy,
                AfterScripts = afterScripts
            };
        }

        public string PersistPendingSession(PendingTrackingSession pending, string sessionName)
        {
            if (pending == null) throw new ArgumentNullException(nameof(pending));

            var manifest = new TrackingSessionManifest
            {
                Name = string.IsNullOrWhiteSpace(sessionName)
                    ? $"Sesion_{pending.StoppedAtUtc.ToLocalTime():yyyyMMdd_HHmmss}"
                    : sessionName.Trim(),
                ServerName = pending.ServerName,
                StartedAtUtc = pending.StartedAtUtc,
                StoppedAtUtc = pending.StoppedAtUtc,
                AffectedObjects = pending.AffectedObjects
            };

            string folderPath = _repository.SaveCompletedSession(manifest, pending.BeforeScripts, pending.AfterScripts);
            CleanupStagingDirectory();
            _logger?.Info($"Sesión de Tracking '{manifest.Name}' guardada en '{folderPath}' ({manifest.AffectedObjects.Count} objeto(s)).");
            return folderPath;
        }

        public void DiscardPendingSession()
        {
            CleanupStagingDirectory();
        }

        private string CaptureObjectDefinitionSafe(
            string connectionString,
            string database,
            string schema,
            string parentObjectName,
            string objectName,
            TrackedObjectType objectType,
            out bool exists)
        {
            exists = false;
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return string.Empty;
            }

            try
            {
                if (objectType == TrackedObjectType.StoredProcedure || objectType == TrackedObjectType.Function)
                {
                    return QueryProgrammableDefinition(connectionString, database, schema, objectName, out exists);
                }

                if (objectType == TrackedObjectType.DataType)
                {
                    return QueryUserDefinedTypeDefinition(connectionString, database, schema, objectName, out exists);
                }

                if (objectType == TrackedObjectType.Table)
                {
                    return QueryTableDefinition(connectionString, database, schema, objectName, out exists);
                }

                if (objectType == TrackedObjectType.Index)
                {
                    return QueryIndexDefinition(connectionString, database, schema, parentObjectName, objectName, out exists);
                }
            }
            catch (Exception ex)
            {
                _logger?.Error($"Error capturando definición de [{database}].[{schema}].[{objectName}] ({objectType}).", ex);
            }

            return string.Empty;
        }

        private string QueryTableDefinition(
            string connectionString,
            string database,
            string schema,
            string tableName,
            out bool exists)
        {
            exists = false;
            const string checkTableSql = @"
SELECT tb.object_id
FROM sys.tables tb
INNER JOIN sys.schemas s ON tb.schema_id = s.schema_id
WHERE s.name = @Schema AND tb.name = @Table;";

            var csb = new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 4 };
            using (var conn = new SqlConnection(csb.ConnectionString))
            {
                conn.Open();
                if (!string.IsNullOrWhiteSpace(database)) conn.ChangeDatabase(database);

                using (var checkCmd = new SqlCommand(checkTableSql, conn) { CommandTimeout = 4 })
                {
                    checkCmd.Parameters.AddWithValue("@Schema", schema);
                    checkCmd.Parameters.AddWithValue("@Table", tableName);
                    object objId = checkCmd.ExecuteScalar();
                    if (objId == null || objId == DBNull.Value)
                    {
                        return string.Empty;
                    }
                    exists = true;
                }

                try
                {
                    string smoDdl = _ddlGenerator.GenerateDdl(
                        csb.ConnectionString,
                        string.IsNullOrWhiteSpace(database) ? conn.Database : database,
                        new ScriptObjectSelection { Schema = schema, Name = tableName, ObjectType = "Table" },
                        new ScriptingOptions
                        {
                            ScriptCreate = true,
                            ScriptIndexes = true,
                            ScriptForeignKeys = true,
                            BatchSeparator = "GO"
                        },
                        scriptDropOnly: false,
                        scriptCreateOnly: true);

                    if (!string.IsNullOrWhiteSpace(smoDdl))
                    {
                        return smoDdl.TrimEnd();
                    }
                }
                catch
                {
                    // Respaldo mediante catálogo sys.columns.
                }

                const string colsSql = @"
SELECT c.name,
       st.name AS ColType,
       c.max_length,
       c.precision,
       c.scale,
       c.is_nullable,
       c.is_identity
FROM sys.columns c
INNER JOIN sys.tables tb ON c.object_id = tb.object_id
INNER JOIN sys.schemas s ON tb.schema_id = s.schema_id
INNER JOIN sys.types st ON c.user_type_id = st.user_type_id
WHERE s.name = @Schema AND tb.name = @Table
ORDER BY c.column_id;";

                var colLines = new List<string>();
                using (var colCmd = new SqlCommand(colsSql, conn) { CommandTimeout = 4 })
                {
                    colCmd.Parameters.AddWithValue("@Schema", schema);
                    colCmd.Parameters.AddWithValue("@Table", tableName);
                    using (var r = colCmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            string cName = WhereClauseBuilder.QuoteIdentifier(r.GetString(0));
                            string cType = FormatSqlTypeSpec(r.GetString(1), r.GetInt16(2), r.GetByte(3), r.GetByte(4));
                            string idSpec = r.GetBoolean(6) ? " IDENTITY(1,1)" : string.Empty;
                            string nullSpec = r.GetBoolean(5) ? "NULL" : "NOT NULL";
                            colLines.Add($"    {cName} {cType}{idSpec} {nullSpec}");
                        }
                    }
                }

                string fullTable = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(tableName)}";
                return $"CREATE TABLE {fullTable}\r\n(\r\n{string.Join(",\r\n", colLines)}\r\n);";
            }
        }

        private static string QueryIndexDefinition(
            string connectionString,
            string database,
            string schema,
            string parentObjectName,
            string indexName,
            out bool exists)
        {
            exists = false;
            if (string.IsNullOrWhiteSpace(parentObjectName) || string.IsNullOrWhiteSpace(indexName))
            {
                return string.Empty;
            }

            bool isAllIndexes = string.Equals(indexName, "ALL", StringComparison.OrdinalIgnoreCase);
            string indexMetaSql = @"
SELECT i.index_id,
       i.name,
       i.type_desc,
       i.is_unique,
       i.is_disabled,
       i.fill_factor,
       i.has_filter,
       i.filter_definition
FROM sys.indexes i
INNER JOIN sys.objects o ON i.object_id = o.object_id
INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE s.name = @Schema
  AND o.name = @ParentName
  AND i.type > 0
  AND (@IsAll = 1 OR i.name = @IndexName)
ORDER BY i.index_id;";

            const string indexColsSql = @"
SELECT c.name,
       ic.is_descending_key,
       ic.is_included_column
FROM sys.index_columns ic
INNER JOIN sys.objects o ON ic.object_id = o.object_id
INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
WHERE s.name = @Schema
  AND o.name = @ParentName
  AND ic.index_id = @IndexId
ORDER BY ic.is_included_column, ic.key_ordinal, ic.index_column_id;";

            var csb = new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 4 };
            using (var conn = new SqlConnection(csb.ConnectionString))
            {
                conn.Open();
                if (!string.IsNullOrWhiteSpace(database)) conn.ChangeDatabase(database);

                var indexRows = new List<(int IndexId, string Name, string TypeDesc, bool IsUnique, bool IsDisabled, byte FillFactor, bool HasFilter, string FilterDef)>();
                using (var cmd = new SqlCommand(indexMetaSql, conn) { CommandTimeout = 4 })
                {
                    cmd.Parameters.AddWithValue("@Schema", schema);
                    cmd.Parameters.AddWithValue("@ParentName", parentObjectName);
                    cmd.Parameters.AddWithValue("@IsAll", isAllIndexes ? 1 : 0);
                    cmd.Parameters.AddWithValue("@IndexName", indexName);

                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            indexRows.Add((
                                r.GetInt32(0),
                                r.IsDBNull(1) ? indexName : r.GetString(1),
                                r.IsDBNull(2) ? "NONCLUSTERED" : r.GetString(2),
                                r.GetBoolean(3),
                                r.GetBoolean(4),
                                r.GetByte(5),
                                r.GetBoolean(6),
                                r.IsDBNull(7) ? string.Empty : r.GetString(7)));
                        }
                    }
                }

                if (indexRows.Count == 0)
                {
                    return string.Empty;
                }

                exists = true;
                string fullParent = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(parentObjectName)}";
                var scripts = new List<string>();

                foreach (var idx in indexRows)
                {
                    var keyCols = new List<string>();
                    var incCols = new List<string>();

                    using (var colCmd = new SqlCommand(indexColsSql, conn) { CommandTimeout = 4 })
                    {
                        colCmd.Parameters.AddWithValue("@Schema", schema);
                        colCmd.Parameters.AddWithValue("@ParentName", parentObjectName);
                        colCmd.Parameters.AddWithValue("@IndexId", idx.IndexId);
                        using (var cr = colCmd.ExecuteReader())
                        {
                            while (cr.Read())
                            {
                                string colName = WhereClauseBuilder.QuoteIdentifier(cr.GetString(0));
                                bool isDesc = cr.GetBoolean(1);
                                bool isIncluded = cr.GetBoolean(2);
                                if (isIncluded)
                                {
                                    incCols.Add(colName);
                                }
                                else
                                {
                                    keyCols.Add(isDesc ? $"{colName} DESC" : $"{colName} ASC");
                                }
                            }
                        }
                    }

                    var sb = new StringBuilder();
                    if (idx.IsDisabled)
                    {
                        sb.AppendLine("/* ESTADO: DESHABILITADO (DISABLED) */");
                    }

                    string uniqueKw = idx.IsUnique ? "UNIQUE " : string.Empty;
                    string quotedIdx = WhereClauseBuilder.QuoteIdentifier(idx.Name);

                    if (idx.TypeDesc.IndexOf("COLUMNSTORE", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string colsClause = keyCols.Count > 0 && idx.TypeDesc.IndexOf("NONCLUSTERED", StringComparison.OrdinalIgnoreCase) >= 0
                            ? $" ({string.Join(", ", keyCols.Select(k => k.Replace(" ASC", "").Replace(" DESC", "")))})"
                            : string.Empty;
                        sb.Append($"CREATE {idx.TypeDesc} INDEX {quotedIdx} ON {fullParent}{colsClause}");
                    }
                    else
                    {
                        sb.Append($"CREATE {uniqueKw}{idx.TypeDesc} INDEX {quotedIdx} ON {fullParent} ({string.Join(", ", keyCols)})");
                        if (incCols.Count > 0)
                        {
                            sb.Append($"\r\nINCLUDE ({string.Join(", ", incCols)})");
                        }
                    }

                    if (idx.HasFilter && !string.IsNullOrWhiteSpace(idx.FilterDef))
                    {
                        sb.Append($"\r\nWHERE {idx.FilterDef}");
                    }

                    if (idx.FillFactor > 0)
                    {
                        sb.Append($"\r\nWITH (FILLFACTOR = {idx.FillFactor})");
                    }

                    sb.Append(';');
                    scripts.Add(sb.ToString());
                }

                return string.Join("\r\nGO\r\n\r\n", scripts);
            }
        }

        private static string QueryProgrammableDefinition(
            string connectionString,
            string database,
            string schema,
            string objectName,
            out bool exists)
        {
            exists = false;
            const string sql = @"
SELECT m.definition
FROM sys.sql_modules m
INNER JOIN sys.objects o ON m.object_id = o.object_id
INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE s.name = @Schema AND o.name = @Name;";

            var csb = new SqlConnectionStringBuilder(connectionString)
            {
                ConnectTimeout = 4
            };

            using (var conn = new SqlConnection(csb.ConnectionString))
            {
                conn.Open();
                if (!string.IsNullOrWhiteSpace(database))
                {
                    conn.ChangeDatabase(database);
                }

                using (var cmd = new SqlCommand(sql, conn) { CommandTimeout = 4 })
                {
                    cmd.Parameters.AddWithValue("@Schema", schema);
                    cmd.Parameters.AddWithValue("@Name", objectName);
                    object raw = cmd.ExecuteScalar();
                    if (raw is string def && !string.IsNullOrWhiteSpace(def))
                    {
                        exists = true;
                        return def.TrimEnd();
                    }
                }
            }

            return string.Empty;
        }

        private string QueryUserDefinedTypeDefinition(
            string connectionString,
            string database,
            string schema,
            string objectName,
            out bool exists)
        {
            exists = false;
            const string checkSql = @"
SELECT t.is_table_type,
       bt.name AS BaseTypeName,
       t.max_length,
       t.precision,
       t.scale,
       t.is_nullable
FROM sys.types t
INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
LEFT JOIN sys.types bt ON t.system_type_id = bt.user_type_id AND bt.is_user_defined = 0
WHERE t.is_user_defined = 1
  AND s.name = @Schema
  AND t.name = @Name;";

            var csb = new SqlConnectionStringBuilder(connectionString)
            {
                ConnectTimeout = 4
            };

            bool isTableType = false;
            string baseType = null;
            short maxLen = 0;
            byte precision = 0;
            byte scale = 0;
            bool isNullable = true;

            using (var conn = new SqlConnection(csb.ConnectionString))
            {
                conn.Open();
                if (!string.IsNullOrWhiteSpace(database))
                {
                    conn.ChangeDatabase(database);
                }

                using (var cmd = new SqlCommand(checkSql, conn) { CommandTimeout = 4 })
                {
                    cmd.Parameters.AddWithValue("@Schema", schema);
                    cmd.Parameters.AddWithValue("@Name", objectName);
                    using (var reader = cmd.ExecuteReader())
                    {
                        if (!reader.Read())
                        {
                            return string.Empty;
                        }

                        exists = true;
                        isTableType = reader.GetBoolean(0);
                        baseType = reader.IsDBNull(1) ? "nvarchar" : reader.GetString(1);
                        maxLen = reader.GetInt16(2);
                        precision = reader.GetByte(3);
                        scale = reader.GetByte(4);
                        isNullable = reader.GetBoolean(5);
                    }
                }

                // Si existe, intentamos obtener el DDL exacto mediante SMO; si falla usamos nuestra reconstrucción desde metadatos.
                try
                {
                    string smoDdl = _ddlGenerator.GenerateDdl(
                        csb.ConnectionString,
                        string.IsNullOrWhiteSpace(database) ? conn.Database : database,
                        new ScriptObjectSelection { Schema = schema, Name = objectName, ObjectType = "DataType" },
                        new ScriptingOptions { ScriptCreate = true, BatchSeparator = "GO" },
                        scriptDropOnly: false,
                        scriptCreateOnly: true);

                    if (!string.IsNullOrWhiteSpace(smoDdl))
                    {
                        return smoDdl.TrimEnd();
                    }
                }
                catch
                {
                    // Respaldo mediante metadatos de catálogo.
                }

                string fullTypeName = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(objectName)}";
                if (!isTableType)
                {
                    string typeSpec = FormatSqlTypeSpec(baseType, maxLen, precision, scale);
                    string nullSpec = isNullable ? "NULL" : "NOT NULL";
                    return $"CREATE TYPE {fullTypeName} FROM {typeSpec} {nullSpec};";
                }

                // Reconstruir columnas si es User-Defined Table Type
                const string ttColsSql = @"
SELECT c.name,
       st.name AS ColType,
       c.max_length,
       c.precision,
       c.scale,
       c.is_nullable
FROM sys.table_types tt
INNER JOIN sys.schemas s ON tt.schema_id = s.schema_id
INNER JOIN sys.columns c ON tt.type_table_object_id = c.object_id
INNER JOIN sys.types st ON c.user_type_id = st.user_type_id
WHERE s.name = @Schema AND tt.name = @Name
ORDER BY c.column_id;";

                var cols = new List<string>();
                using (var colCmd = new SqlCommand(ttColsSql, conn) { CommandTimeout = 4 })
                {
                    colCmd.Parameters.AddWithValue("@Schema", schema);
                    colCmd.Parameters.AddWithValue("@Name", objectName);
                    using (var r = colCmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            string cName = WhereClauseBuilder.QuoteIdentifier(r.GetString(0));
                            string cType = FormatSqlTypeSpec(r.GetString(1), r.GetInt16(2), r.GetByte(3), r.GetByte(4));
                            string cNull = r.GetBoolean(5) ? "NULL" : "NOT NULL";
                            cols.Add($"    {cName} {cType} {cNull}");
                        }
                    }
                }

                return $"CREATE TYPE {fullTypeName} AS TABLE\r\n(\r\n{string.Join(",\r\n", cols)}\r\n);";
            }
        }

        private static string FormatSqlTypeSpec(string baseType, short maxLength, byte precision, byte scale)
        {
            string lower = (baseType ?? "nvarchar").ToLowerInvariant();
            string upper = lower.ToUpperInvariant();
            if (lower == "nvarchar" || lower == "nchar")
            {
                string len = maxLength < 0 ? "MAX" : (maxLength / 2).ToString();
                return $"{upper}({len})";
            }
            if (lower == "varchar" || lower == "char" || lower == "varbinary" || lower == "binary")
            {
                string len = maxLength < 0 ? "MAX" : maxLength.ToString();
                return $"{upper}({len})";
            }
            if (lower == "decimal" || lower == "numeric")
            {
                return $"{upper}({precision}, {scale})";
            }
            return upper;
        }

        private string GetStagingDirectoryPath()
        {
            return Path.Combine(_repository.Paths.TrackingDirectory, "_active");
        }

        private void PrepareStagingDirectory()
        {
            try
            {
                CleanupStagingDirectory();
                Directory.CreateDirectory(GetStagingDirectoryPath());
            }
            catch
            {
                // Ignorar si no es crítico.
            }
        }

        private void SaveStagingBeforeScript(string uniqueKey, string content)
        {
            try
            {
                string dir = GetStagingDirectoryPath();
                Directory.CreateDirectory(dir);
                string fileName = "before_" + AppDataPaths.SanitizeSafeFileName(uniqueKey.Replace("|", "_")) + ".sql";
                File.WriteAllText(Path.Combine(dir, fileName), content ?? string.Empty, Encoding.UTF8);
            }
            catch
            {
                // Respaldo opcional en disco; la copia en memoria sigue intacta.
            }
        }

        private void CleanupStagingDirectory()
        {
            try
            {
                string dir = GetStagingDirectoryPath();
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Ignorar errores de limpieza.
            }
        }
    }
}
