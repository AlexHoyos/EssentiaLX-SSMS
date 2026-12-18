using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Text;
using EssentiaLX.Core.Models;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Sdk.Sfc;
using Microsoft.SqlServer.Management.Smo;
using ModelScriptingOptions = EssentiaLX.Core.Models.ScriptingOptions;

namespace EssentiaLX.Scripting.Services
{
    public sealed class SmoDdlScriptGenerator
    {
        public string GenerateDdl(
            string connectionString,
            string databaseName,
            ScriptObjectSelection selection,
            ModelScriptingOptions options,
            bool scriptDropOnly,
            bool scriptCreateOnly)
        {
            using (var sqlConn = new SqlConnection(connectionString))
            {
                var serverConn = new ServerConnection(sqlConn);
                var server = new Server(serverConn);
                var db = server.Databases[databaseName];
                if (db == null)
                {
                    throw new InvalidOperationException($"Base de datos '{databaseName}' no encontrada.");
                }

                Urn urn = ResolveObjectUrn(db, selection);
                if (urn == null) return string.Empty;

                var scripter = new Scripter(server)
                {
                    Options = new Microsoft.SqlServer.Management.Smo.ScriptingOptions
                    {
                        ScriptDrops = scriptDropOnly,
                        IncludeIfNotExists = options.IncludeIfNotExists,
                        AnsiPadding = options.IncludeAnsiNullsAndQuotedIdentifier,
                        DriPrimaryKey = true,
                        DriUniqueKeys = true,
                        DriDefaults = true,
                        DriChecks = true,
                        DriForeignKeys = options.ScriptForeignKeys,
                        Indexes = options.ScriptIndexes,
                        Triggers = options.ScriptTriggers,
                        Permissions = options.ScriptPermissions,
                        SchemaQualify = true,
                        SchemaQualifyForeignKeysReferences = true
                    }
                };

                if (scriptCreateOnly)
                {
                    scripter.Options.ScriptDrops = false;
                }

                StringCollection lines = scripter.Script(new[] { urn });
                var sb = new StringBuilder();
                foreach (string stmt in lines)
                {
                    sb.AppendLine(stmt);
                    sb.AppendLine(options.BatchSeparator);
                }
                return sb.ToString();
            }
        }

        private static Urn ResolveObjectUrn(Database db, ScriptObjectSelection selection)
        {
            switch ((selection.ObjectType ?? string.Empty).ToLowerInvariant())
            {
                case "table":
                    return db.Tables[selection.Name, selection.Schema]?.Urn;
                case "view":
                    return db.Views[selection.Name, selection.Schema]?.Urn;
                case "storedprocedure":
                    return db.StoredProcedures[selection.Name, selection.Schema]?.Urn;
                case "function":
                    return db.UserDefinedFunctions[selection.Name, selection.Schema]?.Urn;
                case "datatype":
                case "userdefineddatatype":
                case "userdefinedtabletype":
                    return db.UserDefinedTableTypes[selection.Name, selection.Schema]?.Urn
                        ?? db.UserDefinedDataTypes[selection.Name, selection.Schema]?.Urn;
                default:
                    return db.Tables[selection.Name, selection.Schema]?.Urn;
            }
        }
    }
}
