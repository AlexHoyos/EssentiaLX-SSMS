using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Scripting;
using EssentiaLX.Scripting.Models;
using Microsoft.Data.SqlClient;

namespace EssentiaLX.Scripting.Services
{
    public sealed class FilteredDmlScriptGenerator
    {
        private readonly DatabaseMetadataService _metadataService;

        public FilteredDmlScriptGenerator(DatabaseMetadataService metadataService)
        {
            _metadataService = metadataService ?? throw new ArgumentNullException(nameof(metadataService));
        }

        public async Task WriteDeleteScriptAsync(
            TextWriter writer,
            string connectionString,
            string databaseName,
            ScriptObjectSelection tableSelection,
            ScriptingOptions options,
            CancellationToken ct = default)
        {
            string fullTable = $"{WhereClauseBuilder.QuoteIdentifier(tableSelection.Schema)}.{WhereClauseBuilder.QuoteIdentifier(tableSelection.Name)}";
            string whereClause = WhereClauseBuilder.Build(tableSelection.DataFilter);

            await writer.WriteLineAsync($"-- DELETE filtrado para {fullTable}");
            if (options.DeleteStyle == DeleteGenerationStyle.WhereClause)
            {
                if (string.IsNullOrWhiteSpace(whereClause))
                {
                    await writer.WriteLineAsync($"DELETE FROM {fullTable};");
                }
                else
                {
                    await writer.WriteLineAsync($"DELETE FROM {fullTable} WHERE {whereClause};");
                }
                await writer.WriteLineAsync(options.BatchSeparator);
                return;
            }

            var columns = await _metadataService.GetTableColumnsAsync(connectionString, databaseName, tableSelection.Schema, tableSelection.Name, ct);
            var pkCols = columns.Where(c => c.IsPrimaryKey).ToList();
            if (pkCols.Count == 0)
            {
                await writer.WriteLineAsync($"-- Advertencia: {fullTable} no tiene llave primaria; usando DELETE con cláusula WHERE.");
                await writer.WriteLineAsync(string.IsNullOrWhiteSpace(whereClause)
                    ? $"DELETE FROM {fullTable};"
                    : $"DELETE FROM {fullTable} WHERE {whereClause};");
                await writer.WriteLineAsync(options.BatchSeparator);
                return;
            }

            string selectCols = string.Join(", ", pkCols.Select(c => WhereClauseBuilder.QuoteIdentifier(c.Name)));
            string selectSql = string.IsNullOrWhiteSpace(whereClause)
                ? $"SELECT {selectCols} FROM {fullTable};"
                : $"SELECT {selectCols} FROM {fullTable} WHERE {whereClause};";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                using (var cmd = new SqlCommand(selectSql, conn))
                using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    int rowCount = 0;
                    while (await reader.ReadAsync(ct))
                    {
                        var predicates = new List<string>(pkCols.Count);
                        for (int i = 0; i < pkCols.Count; i++)
                        {
                            string literal = SqlLiteralFormatter.FormatValue(reader.GetValue(i), pkCols[i].SqlTypeName);
                            predicates.Add($"{WhereClauseBuilder.QuoteIdentifier(pkCols[i].Name)} = {literal}");
                        }
                        await writer.WriteLineAsync($"DELETE FROM {fullTable} WHERE {string.Join(" AND ", predicates)};");
                        rowCount++;

                        if (options.RowsPerBatch > 0 && rowCount % options.RowsPerBatch == 0)
                        {
                            await writer.WriteLineAsync(options.BatchSeparator);
                        }
                    }
                    if (rowCount % Math.Max(1, options.RowsPerBatch) != 0)
                    {
                        await writer.WriteLineAsync(options.BatchSeparator);
                    }
                }
            }
        }

        public async Task WriteInsertScriptAsync(
            TextWriter writer,
            string connectionString,
            string databaseName,
            ScriptObjectSelection tableSelection,
            ScriptingOptions options,
            CancellationToken ct = default)
        {
            var allColumns = await _metadataService.GetTableColumnsAsync(connectionString, databaseName, tableSelection.Schema, tableSelection.Name, ct);
            var insertableCols = allColumns.Where(c => !c.IsExcludedFromInsert).ToList();
            if (insertableCols.Count == 0) return;

            bool hasIdentity = insertableCols.Any(c => c.IsIdentity);
            string fullTable = $"{WhereClauseBuilder.QuoteIdentifier(tableSelection.Schema)}.{WhereClauseBuilder.QuoteIdentifier(tableSelection.Name)}";
            string whereClause = WhereClauseBuilder.Build(tableSelection.DataFilter);

            string colList = string.Join(", ", insertableCols.Select(c => WhereClauseBuilder.QuoteIdentifier(c.Name)));
            string selectSql = string.IsNullOrWhiteSpace(whereClause)
                ? $"SELECT {colList} FROM {fullTable};"
                : $"SELECT {colList} FROM {fullTable} WHERE {whereClause};";

            await writer.WriteLineAsync($"-- INSERT para {fullTable}" + (string.IsNullOrWhiteSpace(whereClause) ? string.Empty : $" | Filtro: {whereClause}"));

            bool toggleIdentity = hasIdentity && options.IncludeIdentityInsert;
            if (toggleIdentity)
            {
                await writer.WriteLineAsync($"SET IDENTITY_INSERT {fullTable} ON;");
                await writer.WriteLineAsync(options.BatchSeparator);
            }

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                using (var cmd = new SqlCommand(selectSql, conn))
                using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    int rowCount = 0;
                    var lineBuffer = new StringBuilder(512);

                    while (await reader.ReadAsync(ct))
                    {
                        lineBuffer.Clear();
                        lineBuffer.Append("INSERT INTO ").Append(fullTable).Append(" (").Append(colList).Append(") VALUES (");
                        for (int i = 0; i < insertableCols.Count; i++)
                        {
                            if (i > 0) lineBuffer.Append(", ");
                            lineBuffer.Append(SqlLiteralFormatter.FormatValue(reader.GetValue(i), insertableCols[i].SqlTypeName));
                        }
                        lineBuffer.Append(");");

                        await writer.WriteLineAsync(lineBuffer.ToString());
                        rowCount++;

                        if (options.RowsPerBatch > 0 && rowCount % options.RowsPerBatch == 0)
                        {
                            await writer.WriteLineAsync(options.BatchSeparator);
                        }
                    }

                    if (rowCount > 0 && (options.RowsPerBatch <= 0 || rowCount % options.RowsPerBatch != 0))
                    {
                        await writer.WriteLineAsync(options.BatchSeparator);
                    }
                }
            }

            if (toggleIdentity)
            {
                await writer.WriteLineAsync($"SET IDENTITY_INSERT {fullTable} OFF;");
                await writer.WriteLineAsync(options.BatchSeparator);
            }
        }
    }
}
