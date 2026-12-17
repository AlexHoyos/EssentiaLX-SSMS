using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Models;
using EssentiaLX.Scripting.Models;

namespace EssentiaLX.Scripting.Services
{
    public sealed class ScriptGenerationOrchestrator
    {
        private readonly DatabaseMetadataService _metadataService;
        private readonly SmoDdlScriptGenerator _ddlGenerator;
        private readonly FilteredDmlScriptGenerator _dmlGenerator;

        public ScriptGenerationOrchestrator(
            DatabaseMetadataService metadataService,
            SmoDdlScriptGenerator ddlGenerator,
            FilteredDmlScriptGenerator dmlGenerator)
        {
            _metadataService = metadataService;
            _ddlGenerator = ddlGenerator;
            _dmlGenerator = dmlGenerator;
        }

        public async Task<ScriptGenerationResult> GenerateAsync(
            string connectionString,
            string databaseName,
            ScriptingTemplate template,
            CancellationToken ct = default)
        {
            var result = new ScriptGenerationResult();
            var existingObjects = await _metadataService.ListDatabaseObjectsAsync(connectionString, databaseName, ct);
            var existingSet = new HashSet<string>(
                existingObjects.Select(o => $"{o.ObjectType}|{o.Schema}.{o.Name}"),
                StringComparer.OrdinalIgnoreCase);

            var validSelections = new List<ScriptObjectSelection>();
            foreach (var obj in template.Objects)
            {
                string key = $"{obj.ObjectType}|{obj.Schema}.{obj.Name}";
                if (!existingSet.Contains(key))
                {
                    result.MissingObjects.Add($"{obj.ObjectType}: {obj.FullName}");
                }
                else
                {
                    validSelections.Add(obj);
                }
            }

            var tableSelections = validSelections
                .Where(o => string.Equals(o.ObjectType, "Table", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var nonTableSelections = validSelections
                .Where(o => !string.Equals(o.ObjectType, "Table", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var fkEdges = await _metadataService.GetForeignKeyEdgesAsync(connectionString, databaseName, ct);
            var orderedTableNames = DependencySorter.SortParentsFirst(tableSelections.Select(t => t.FullName), fkEdges);
            var tableMap = tableSelections.ToDictionary(t => t.FullName, StringComparer.OrdinalIgnoreCase);
            var orderedTables = orderedTableNames.Where(n => tableMap.ContainsKey(n)).Select(n => tableMap[n]).ToList();

            var opts = template.ScriptingOptions ?? new ScriptingOptions();
            var sb = new StringBuilder();

            using (var writer = new StringWriter(sb))
            {
                await writer.WriteLineAsync($"-- Generado por EssentiaLX-SSMS | Plantilla: {template.Name}");
                if (opts.IncludeUseDatabase && !string.IsNullOrWhiteSpace(databaseName))
                {
                    await writer.WriteLineAsync($"USE [{databaseName}];");
                    await writer.WriteLineAsync(opts.BatchSeparator);
                }

                // 1. DROP (orden inverso: hijas antes que padres)
                if (opts.ScriptDrop)
                {
                    foreach (var obj in nonTableSelections)
                    {
                        await writer.WriteAsync(_ddlGenerator.GenerateDdl(connectionString, databaseName, obj, opts, true, false));
                    }
                    foreach (var tbl in orderedTables.AsEnumerable().Reverse())
                    {
                        await writer.WriteAsync(_ddlGenerator.GenerateDdl(connectionString, databaseName, tbl, opts, true, false));
                    }
                }

                // 2. CREATE (orden padres antes que hijas)
                if (opts.ScriptCreate)
                {
                    foreach (var tbl in orderedTables)
                    {
                        await writer.WriteAsync(_ddlGenerator.GenerateDdl(connectionString, databaseName, tbl, opts, false, true));
                    }
                    foreach (var obj in nonTableSelections)
                    {
                        await writer.WriteAsync(_ddlGenerator.GenerateDdl(connectionString, databaseName, obj, opts, false, true));
                    }
                }

                // 3. DELETE filtrado (orden inverso: hijas antes que padres)
                if (opts.ScriptDataMode == ScriptDataMode.Delete || opts.ScriptDataMode == ScriptDataMode.DeleteAndInsert)
                {
                    foreach (var tbl in orderedTables.AsEnumerable().Reverse())
                    {
                        await _dmlGenerator.WriteDeleteScriptAsync(writer, connectionString, databaseName, tbl, opts, ct);
                    }
                }

                // 4. INSERT filtrado (orden padres antes que hijas)
                if (opts.ScriptDataMode == ScriptDataMode.Insert || opts.ScriptDataMode == ScriptDataMode.DeleteAndInsert)
                {
                    foreach (var tbl in orderedTables)
                    {
                        await _dmlGenerator.WriteInsertScriptAsync(writer, connectionString, databaseName, tbl, opts, ct);
                    }
                }
            }

            result.GeneratedScript = sb.ToString();

            var encoding = string.Equals(opts.Encoding, "UTF-16", StringComparison.OrdinalIgnoreCase)
                ? Encoding.Unicode
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

            if (opts.OutputTarget == OutputTarget.SingleFile && !string.IsNullOrWhiteSpace(opts.OutputPath))
            {
                File.WriteAllText(opts.OutputPath, result.GeneratedScript, encoding);
                result.WrittenFiles.Add(opts.OutputPath);
            }
            else if (opts.OutputTarget == OutputTarget.OneFilePerObject && !string.IsNullOrWhiteSpace(opts.OutputPath))
            {
                Directory.CreateDirectory(opts.OutputPath);
                string mainPath = Path.Combine(opts.OutputPath, $"{SanitizeFileName(template.Name)}.sql");
                File.WriteAllText(mainPath, result.GeneratedScript, encoding);
                result.WrittenFiles.Add(mainPath);
            }

            return result;
        }

        private static string SanitizeFileName(string name)
        {
            string fallback = string.IsNullOrWhiteSpace(name) ? "EssentiaLX_Script" : name;
            return string.Concat(fallback.Split(Path.GetInvalidFileNameChars()));
        }
    }
}
