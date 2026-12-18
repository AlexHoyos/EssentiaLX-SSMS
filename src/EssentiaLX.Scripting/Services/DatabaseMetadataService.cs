using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using EssentiaLX.Scripting.Models;
using Microsoft.Data.SqlClient;

namespace EssentiaLX.Scripting.Services
{
    public sealed class DatabaseMetadataService
    {
        public async Task<IReadOnlyList<string>> ListDatabasesAsync(
            string connectionString,
            CancellationToken ct = default)
        {
            var databases = new List<string>();
            const string sql = @"
SELECT name
FROM sys.databases
WHERE state = 0
ORDER BY name;";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                using (var cmd = new SqlCommand(sql, conn))
                using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        databases.Add(reader.GetString(0));
                    }
                }
            }

            return databases;
        }

        public async Task<IReadOnlyList<DatabaseObjectSummary>> SearchObjectsAsync(
            string connectionString,
            string searchTerm,
            string databaseFilter = null,
            int maxResults = 200,
            CancellationToken ct = default)
        {
            var results = new List<DatabaseObjectSummary>();
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(searchTerm))
            {
                return results;
            }

            string pattern = $"%{searchTerm.Trim()}%";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);

                var targetDatabases = new List<string>();
                if (!string.IsNullOrWhiteSpace(databaseFilter))
                {
                    targetDatabases.Add(databaseFilter.Trim());
                }
                else
                {
                    const string dbSql = @"
SELECT name
FROM sys.databases
WHERE state = 0
  AND HAS_DBACCESS(name) = 1
  AND name NOT IN ('tempdb', 'model', 'msdb')
ORDER BY name;";
                    using (var dbCmd = new SqlCommand(dbSql, conn) { CommandTimeout = 5 })
                    using (var dbReader = await dbCmd.ExecuteReaderAsync(ct))
                    {
                        while (await dbReader.ReadAsync(ct))
                        {
                            targetDatabases.Add(dbReader.GetString(0));
                        }
                    }
                }

                foreach (string db in targetDatabases)
                {
                    if (ct.IsCancellationRequested || results.Count >= maxResults) break;

                    try
                    {
                        int remaining = Math.Max(1, maxResults - results.Count);
                        string quotedDb = WhereClauseBuilder.QuoteIdentifier(db);
                        string objSql = $@"
SELECT TOP ({remaining}) SchemaName, ObjectName, ObjectType
FROM (
    SELECT s.name AS SchemaName,
           o.name AS ObjectName,
           CASE o.type
               WHEN 'U'  THEN 'Table'
               WHEN 'V'  THEN 'View'
               WHEN 'P'  THEN 'StoredProcedure'
               WHEN 'FN' THEN 'Function'
               WHEN 'IF' THEN 'Function'
               WHEN 'TF' THEN 'Function'
               WHEN 'TR' THEN 'Trigger'
               ELSE o.type_desc
           END AS ObjectType
    FROM {quotedDb}.sys.objects o
    INNER JOIN {quotedDb}.sys.schemas s ON o.schema_id = s.schema_id
    WHERE o.is_ms_shipped = 0
      AND o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF', 'TR')
      AND (
          o.name LIKE @Pattern
          OR (s.name + '.' + o.name) LIKE @Pattern
      )

    UNION ALL

    SELECT s.name AS SchemaName,
           t.name AS ObjectName,
           'DataType' AS ObjectType
    FROM {quotedDb}.sys.types t
    INNER JOIN {quotedDb}.sys.schemas s ON t.schema_id = s.schema_id
    WHERE t.is_user_defined = 1
      AND (
          t.name LIKE @Pattern
          OR (s.name + '.' + t.name) LIKE @Pattern
      )
) AS Combined
ORDER BY ObjectType, ObjectName;";

                        using (var cmd = new SqlCommand(objSql, conn) { CommandTimeout = 5 })
                        {
                            cmd.Parameters.AddWithValue("@Pattern", pattern);
                            using (var reader = await cmd.ExecuteReaderAsync(ct))
                            {
                                while (await reader.ReadAsync(ct))
                                {
                                    results.Add(new DatabaseObjectSummary
                                    {
                                        Database = db,
                                        Schema = reader.GetString(0),
                                        Name = reader.GetString(1),
                                        ObjectType = reader.GetString(2)
                                    });
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Omitir bases de datos inaccesibles o sin permisos y continuar con las demás.
                    }
                }
            }

            return results;
        }

        public async Task<IReadOnlyList<DatabaseObjectSummary>> ListDatabaseObjectsAsync(
            string connectionString,
            string databaseName,
            CancellationToken ct = default)
        {
            var results = new List<DatabaseObjectSummary>();
            const string sql = @"
SELECT s.name AS SchemaName, o.name AS ObjectName,
       CASE o.type
           WHEN 'U'  THEN 'Table'
           WHEN 'V'  THEN 'View'
           WHEN 'P'  THEN 'StoredProcedure'
           WHEN 'FN' THEN 'Function'
           WHEN 'IF' THEN 'Function'
           WHEN 'TF' THEN 'Function'
           WHEN 'TR' THEN 'Trigger'
           ELSE o.type_desc
       END AS ObjectType
FROM sys.objects o
INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE o.is_ms_shipped = 0
  AND o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF', 'TR')
ORDER BY ObjectType, s.name, o.name;";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName))
                {
                    conn.ChangeDatabase(databaseName);
                }

                using (var cmd = new SqlCommand(sql, conn))
                using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        results.Add(new DatabaseObjectSummary
                        {
                            Database = conn.Database,
                            Schema = reader.GetString(0),
                            Name = reader.GetString(1),
                            ObjectType = reader.GetString(2)
                        });
                    }
                }
            }

            return results;
        }

        public async Task<IReadOnlyList<ColumnMetadata>> GetTableColumnsAsync(
            string connectionString,
            string databaseName,
            string schema,
            string tableName,
            CancellationToken ct = default)
        {
            var columns = new List<ColumnMetadata>();
            const string sql = @"
SELECT c.name,
       t.name AS TypeName,
       c.is_identity,
       c.is_computed,
       c.is_nullable,
       CASE WHEN ic.column_id IS NOT NULL THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END AS IsPrimaryKey
FROM sys.columns c
INNER JOIN sys.tables tb ON c.object_id = tb.object_id
INNER JOIN sys.schemas s ON tb.schema_id = s.schema_id
INNER JOIN sys.types t ON c.user_type_id = t.user_type_id
LEFT JOIN sys.indexes i ON tb.object_id = i.object_id AND i.is_primary_key = 1
LEFT JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id AND ic.column_id = c.column_id
WHERE s.name = @Schema AND tb.name = @Table
ORDER BY c.column_id;";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@Schema", schema);
                    cmd.Parameters.AddWithValue("@Table", tableName);
                    using (var reader = await cmd.ExecuteReaderAsync(ct))
                    {
                        while (await reader.ReadAsync(ct))
                        {
                            columns.Add(new ColumnMetadata
                            {
                                Name = reader.GetString(0),
                                SqlTypeName = reader.GetString(1),
                                IsIdentity = reader.GetBoolean(2),
                                IsComputed = reader.GetBoolean(3),
                                IsNullable = reader.GetBoolean(4),
                                IsPrimaryKey = reader.GetBoolean(5)
                            });
                        }
                    }
                }
            }

            return columns;
        }

        public async Task<IReadOnlyList<ForeignKeyEdge>> GetForeignKeyEdgesAsync(
            string connectionString,
            string databaseName,
            CancellationToken ct = default)
        {
            var edges = new List<ForeignKeyEdge>();
            const string sql = @"
SELECT QUOTENAME(sp.name) + '.' + QUOTENAME(tp.name) AS ParentTable,
       QUOTENAME(sc.name) + '.' + QUOTENAME(tc.name) AS ChildTable
FROM sys.foreign_keys fk
INNER JOIN sys.tables tp ON fk.referenced_object_id = tp.object_id
INNER JOIN sys.schemas sp ON tp.schema_id = sp.schema_id
INNER JOIN sys.tables tc ON fk.parent_object_id = tc.object_id
INNER JOIN sys.schemas sc ON tc.schema_id = sc.schema_id;";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                using (var cmd = new SqlCommand(sql, conn))
                using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        edges.Add(new ForeignKeyEdge
                        {
                            ParentTable = reader.GetString(0),
                            ChildTable = reader.GetString(1)
                        });
                    }
                }
            }

            return edges;
        }

        public async Task<FilterValidationResult> ValidateAndCountFilterAsync(
            string connectionString,
            string databaseName,
            string schema,
            string tableName,
            DataFilterConfig filter,
            bool useNoLock = true,
            int timeoutSeconds = 30,
            CancellationToken ct = default)
        {
            var result = new FilterValidationResult();
            try
            {
                string whereClause = WhereClauseBuilder.Build(filter);
                result.EffectiveWhereClause = whereClause;

                string fullTable = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(tableName)}";
                string hint = useNoLock ? " WITH (NOLOCK)" : string.Empty;
                string sql = string.IsNullOrWhiteSpace(whereClause)
                    ? $"SELECT COUNT_BIG(1) FROM {fullTable}{hint};"
                    : $"SELECT COUNT_BIG(1) FROM {fullTable}{hint} WHERE {whereClause};";

                using (var conn = new SqlConnection(connectionString))
                {
                    await conn.OpenAsync(ct);
                    if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                    using (var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSeconds })
                    {
                        object count = await cmd.ExecuteScalarAsync(ct);
                        result.MatchingRowCount = Convert.ToInt64(count);
                        result.IsValid = true;
                    }
                }
            }
            catch (Exception ex)
            {
                result.IsValid = false;
                result.ErrorMessage = ex.Message;
            }

            return result;
        }
    }
}
