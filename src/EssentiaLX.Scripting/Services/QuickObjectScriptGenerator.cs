using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using Microsoft.Data.SqlClient;

namespace EssentiaLX.Scripting.Services
{
    public enum ObjectScriptActionKind
    {
        Insert,
        Create,
        AlterOrCreate
    }

    public sealed class QuickObjectScriptGenerator
    {
        private static readonly Regex CreateProgrammableRegex = new Regex(
            @"(?<=\b)CREATE\s+(?<kind>VIEW|PROC(?:EDURE)?|FUNCTION|TRIGGER)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly DatabaseMetadataService _metadataService;
        private readonly SmoDdlScriptGenerator _ddlGenerator;

        public QuickObjectScriptGenerator(
            DatabaseMetadataService metadataService = null,
            SmoDdlScriptGenerator ddlGenerator = null)
        {
            _metadataService = metadataService ?? new DatabaseMetadataService();
            _ddlGenerator = ddlGenerator ?? new SmoDdlScriptGenerator();
        }

        public async Task<string> GenerateAsync(
            string connectionString,
            string databaseName,
            string schema,
            string objectName,
            string objectType,
            ObjectScriptActionKind kind,
            CancellationToken ct = default)
        {
            var sb = new StringBuilder();
            string fullName = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(objectName)}";
            sb.AppendLine($"-- Generado por EssentiaLX-SSMS | {kind} | {objectType}: {fullName}");

            if (!string.IsNullOrWhiteSpace(databaseName))
            {
                sb.AppendLine($"USE {WhereClauseBuilder.QuoteIdentifier(databaseName)};");
                sb.AppendLine("GO");
                sb.AppendLine();
            }

            if (kind == ObjectScriptActionKind.Insert)
            {
                string insertTemplate = await GenerateInsertTemplateAsync(connectionString, databaseName, schema, objectName, ct);
                sb.AppendLine(insertTemplate);
                return sb.ToString();
            }

            var selection = new ScriptObjectSelection
            {
                Schema = schema,
                Name = objectName,
                ObjectType = objectType
            };

            var opts = new ScriptingOptions
            {
                ScriptCreate = true,
                ScriptDrop = kind == ObjectScriptActionKind.AlterOrCreate && IsTable(objectType),
                IncludeIfNotExists = true,
                ScriptIndexes = true,
                ScriptForeignKeys = true,
                ScriptTriggers = false,
                BatchSeparator = "GO"
            };

            if (kind == ObjectScriptActionKind.Create)
            {
                string ddl = await TryGenerateDdlOrModuleDefinitionAsync(connectionString, databaseName, selection, opts, scriptDropOnly: false, scriptCreateOnly: true, ct);
                sb.AppendLine(ddl);
                return sb.ToString();
            }

            // AlterOrCreate
            if (IsTable(objectType))
            {
                string dropDdl = _ddlGenerator.GenerateDdl(connectionString, databaseName, selection, opts, scriptDropOnly: true, scriptCreateOnly: false);
                string createDdl = _ddlGenerator.GenerateDdl(connectionString, databaseName, selection, opts, scriptDropOnly: false, scriptCreateOnly: true);
                if (!string.IsNullOrWhiteSpace(dropDdl))
                {
                    sb.AppendLine(dropDdl.TrimEnd());
                    sb.AppendLine();
                }
                sb.AppendLine(createDdl.TrimEnd());
                return sb.ToString();
            }
            else
            {
                string createDdl = await TryGenerateDdlOrModuleDefinitionAsync(connectionString, databaseName, selection, opts, scriptDropOnly: false, scriptCreateOnly: true, ct);
                string createOrAlter = TransformCreateToCreateOrAlter(createDdl);
                sb.AppendLine(createOrAlter);
                return sb.ToString();
            }
        }

        public static string TransformCreateToCreateOrAlter(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return string.Empty;

            if (Regex.IsMatch(sql, @"\bCREATE\s+OR\s+ALTER\b", RegexOptions.IgnoreCase))
            {
                return sql;
            }

            return CreateProgrammableRegex.Replace(sql, m => $"CREATE OR ALTER {m.Groups["kind"].Value}", count: 1);
        }

        private async Task<string> GenerateInsertTemplateAsync(
            string connectionString,
            string databaseName,
            string schema,
            string objectName,
            CancellationToken ct)
        {
            var cols = await _metadataService.GetTableColumnsAsync(connectionString, databaseName, schema, objectName, ct);
            var insertable = cols.Where(c => !c.IsExcludedFromInsert && !c.IsIdentity).ToList();
            if (insertable.Count == 0)
            {
                insertable = cols.Where(c => !c.IsExcludedFromInsert).ToList();
            }

            string fullTable = $"{WhereClauseBuilder.QuoteIdentifier(schema)}.{WhereClauseBuilder.QuoteIdentifier(objectName)}";
            if (insertable.Count == 0)
            {
                return $"INSERT INTO {fullTable} DEFAULT VALUES;\r\nGO";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"INSERT INTO {fullTable}");
            for (int i = 0; i < insertable.Count; i++)
            {
                string prefix = i == 0 ? "           (" : "           ,";
                string suffix = i == insertable.Count - 1 ? ")" : string.Empty;
                sb.AppendLine($"{prefix}{WhereClauseBuilder.QuoteIdentifier(insertable[i].Name)}{suffix}");
            }

            sb.AppendLine("     VALUES");
            for (int i = 0; i < insertable.Count; i++)
            {
                string prefix = i == 0 ? "           (" : "           ,";
                string suffix = i == insertable.Count - 1 ? ");" : string.Empty;
                sb.AppendLine($"{prefix}<{insertable[i].Name}, {insertable[i].SqlTypeName},>{suffix}");
            }
            sb.AppendLine("GO");
            return sb.ToString();
        }

        private async Task<string> TryGenerateDdlOrModuleDefinitionAsync(
            string connectionString,
            string databaseName,
            ScriptObjectSelection selection,
            ScriptingOptions opts,
            bool scriptDropOnly,
            bool scriptCreateOnly,
            CancellationToken ct)
        {
            if (!string.Equals(selection.ObjectType, "Trigger", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string smoDdl = _ddlGenerator.GenerateDdl(connectionString, databaseName, selection, opts, scriptDropOnly, scriptCreateOnly);
                    if (!string.IsNullOrWhiteSpace(smoDdl))
                    {
                        return smoDdl.TrimEnd();
                    }
                }
                catch
                {
                    // Fallback a sys.sql_modules para objetos programables si SMO no pudo resolverlo.
                }
            }

            // Fallback usando OBJECT_DEFINITION en sys.sql_modules (funciona para Views, SPs, Functions y Triggers).
            const string sql = @"
SELECT m.definition
FROM sys.sql_modules m
INNER JOIN sys.objects o ON m.object_id = o.object_id
INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
WHERE s.name = @Schema AND o.name = @Name;";

            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync(ct);
                if (!string.IsNullOrWhiteSpace(databaseName)) conn.ChangeDatabase(databaseName);

                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@Schema", selection.Schema);
                    cmd.Parameters.AddWithValue("@Name", selection.Name);
                    object def = await cmd.ExecuteScalarAsync(ct);
                    if (def is string text && !string.IsNullOrWhiteSpace(text))
                    {
                        return text.TrimEnd() + "\r\nGO";
                    }
                }
            }

            return $"-- No se pudo obtener la definición de [{selection.Schema}].[{selection.Name}].";
        }

        private static bool IsTable(string objectType) =>
            string.Equals(objectType, "Table", StringComparison.OrdinalIgnoreCase);
    }
}
