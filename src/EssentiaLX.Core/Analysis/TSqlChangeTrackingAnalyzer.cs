using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using EssentiaLX.Core.Models;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace EssentiaLX.Core.Analysis
{
    public sealed class DetectedSqlChange
    {
        public string Database { get; set; } = string.Empty;
        public string Schema { get; set; } = "dbo";
        public string ParentObjectName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public TrackedObjectType ObjectType { get; set; }
        public TrackedChangeOperation Operation { get; set; }
        public string StatementSql { get; set; } = string.Empty;
    }

    /// <summary>
    /// Analiza un script o fragmento T-SQL ejecutado utilizando ScriptDom (TSql160Parser)
    /// para detectar cambios en Procedimientos Almacenados, Funciones, Tipos de Datos
    /// y sentencias DML (INSERT, UPDATE, DELETE) sobre tablas reales.
    /// </summary>
    public sealed class TSqlChangeTrackingAnalyzer
    {
        private static readonly Regex BatchSeparatorRegex = new Regex(
            @"^\s*GO(?:\s+\d+)?\s*(?:--.*)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FallbackUseDbRegex = new Regex(
            @"\bUSE\s+(?:\[(?<db>[^\]]+)\]|(?<db>[A-Za-z0-9_]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FallbackDdlRegex = new Regex(
            @"\b(?<op>CREATE\s+OR\s+ALTER|CREATE|ALTER|DROP)\s+(?<kind>PROC(?:EDURE)?|FUNCTION|TYPE|TABLE)\s+(?:IF\s+EXISTS\s+)?(?:\[?(?<schema>[A-Za-z0-9_]+)\]?\.)?\[?(?<name>[A-Za-z0-9_]+)\]?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FallbackIndexRegex = new Regex(
            @"\b(?<op>CREATE(?:\s+UNIQUE)?(?:\s+(?:CLUSTERED|NONCLUSTERED))?|ALTER|DROP)\s+INDEX\s+(?:IF\s+EXISTS\s+)?\[?(?<idx>[A-Za-z0-9_]+)\]?\s+ON\s+(?:\[?(?<schema>[A-Za-z0-9_]+)\]?\.)?\[?(?<table>[A-Za-z0-9_]+)\]?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FallbackDmlRegex = new Regex(
            @"\b(?<op>INSERT\s+INTO|INSERT|UPDATE|DELETE\s+FROM|DELETE)\s+(?:\[?(?<schema>[A-Za-z0-9_]+)\]?\.)?\[?(?<name>[A-Za-z0-9_]+)\]?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public IReadOnlyList<DetectedSqlChange> Analyze(string sqlText, string initialDatabase = null)
        {
            var detected = new List<DetectedSqlChange>();
            if (string.IsNullOrWhiteSpace(sqlText))
            {
                return detected;
            }

            string currentDatabase = (initialDatabase ?? string.Empty).Trim();
            var batches = SplitIntoBatches(sqlText);
            var parser = new TSql160Parser(initialQuotedIdentifiers: true);

            foreach (string batchText in batches)
            {
                if (string.IsNullOrWhiteSpace(batchText)) continue;

                TSqlFragment fragment;
                IList<ParseError> errors;
                using (var reader = new StringReader(batchText))
                {
                    fragment = parser.Parse(reader, out errors);
                }

                if (fragment != null && (errors == null || errors.Count == 0))
                {
                    var visitor = new ChangeTrackingVisitor(batchText, currentDatabase);
                    fragment.Accept(visitor);
                    currentDatabase = visitor.CurrentDatabase;
                    detected.AddRange(visitor.Changes);
                }
                else
                {
                    // Si hay algún error menor de sintaxis en un lote parcial, intentamos visita parcial y respaldo por expresiones regulares.
                    int beforeCount = detected.Count;
                    if (fragment != null)
                    {
                        var visitor = new ChangeTrackingVisitor(batchText, currentDatabase);
                        fragment.Accept(visitor);
                        currentDatabase = visitor.CurrentDatabase;
                        detected.AddRange(visitor.Changes);
                    }

                    if (detected.Count == beforeCount)
                    {
                        AnalyzeBatchFallback(batchText, ref currentDatabase, detected);
                    }
                }
            }

            return detected;
        }

        private static void AnalyzeBatchFallback(string batchText, ref string currentDatabase, List<DetectedSqlChange> output)
        {
            var useMatch = FallbackUseDbRegex.Match(batchText);
            if (useMatch.Success)
            {
                currentDatabase = useMatch.Groups["db"].Value.Trim();
            }

            foreach (Match m in FallbackDdlRegex.Matches(batchText))
            {
                string name = m.Groups["name"].Value.Trim();
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("#", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal))
                    continue;

                string schema = m.Groups["schema"].Success && !string.IsNullOrWhiteSpace(m.Groups["schema"].Value)
                    ? m.Groups["schema"].Value.Trim()
                    : "dbo";

                string rawOp = m.Groups["op"].Value.ToUpperInvariant();
                TrackedChangeOperation op = rawOp.Contains("DROP")
                    ? TrackedChangeOperation.Drop
                    : (rawOp.Contains("ALTER") ? TrackedChangeOperation.Alter : TrackedChangeOperation.Create);

                string rawKind = m.Groups["kind"].Value.ToUpperInvariant();
                TrackedObjectType objType = rawKind.StartsWith("PROC", StringComparison.Ordinal)
                    ? TrackedObjectType.StoredProcedure
                    : (rawKind == "FUNCTION"
                        ? TrackedObjectType.Function
                        : (rawKind == "TABLE" ? TrackedObjectType.Table : TrackedObjectType.DataType));

                output.Add(new DetectedSqlChange
                {
                    Database = currentDatabase,
                    Schema = schema,
                    Name = name,
                    ObjectType = objType,
                    Operation = op,
                    StatementSql = batchText.Trim()
                });
            }

            foreach (Match m in FallbackIndexRegex.Matches(batchText))
            {
                string idxName = m.Groups["idx"].Value.Trim();
                string tblName = m.Groups["table"].Value.Trim();
                if (string.IsNullOrWhiteSpace(idxName) || string.IsNullOrWhiteSpace(tblName) || tblName.StartsWith("#", StringComparison.Ordinal))
                    continue;

                string schema = m.Groups["schema"].Success && !string.IsNullOrWhiteSpace(m.Groups["schema"].Value)
                    ? m.Groups["schema"].Value.Trim()
                    : "dbo";

                string rawOp = m.Groups["op"].Value.ToUpperInvariant();
                TrackedChangeOperation op = rawOp.Contains("DROP")
                    ? TrackedChangeOperation.Drop
                    : (rawOp.Contains("ALTER") ? TrackedChangeOperation.Alter : TrackedChangeOperation.Create);

                output.Add(new DetectedSqlChange
                {
                    Database = currentDatabase,
                    Schema = schema,
                    ParentObjectName = tblName,
                    Name = idxName,
                    ObjectType = TrackedObjectType.Index,
                    Operation = op,
                    StatementSql = batchText.Trim()
                });
            }

            foreach (Match m in FallbackDmlRegex.Matches(batchText))
            {
                string name = m.Groups["name"].Value.Trim();
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("#", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal))
                    continue;

                string schema = m.Groups["schema"].Success && !string.IsNullOrWhiteSpace(m.Groups["schema"].Value)
                    ? m.Groups["schema"].Value.Trim()
                    : "dbo";

                string rawOp = m.Groups["op"].Value.ToUpperInvariant();
                TrackedChangeOperation op = rawOp.StartsWith("INSERT", StringComparison.Ordinal)
                    ? TrackedChangeOperation.Insert
                    : (rawOp.StartsWith("UPDATE", StringComparison.Ordinal) ? TrackedChangeOperation.Update : TrackedChangeOperation.Delete);

                output.Add(new DetectedSqlChange
                {
                    Database = currentDatabase,
                    Schema = schema,
                    Name = name,
                    ObjectType = TrackedObjectType.Table,
                    Operation = op,
                    StatementSql = batchText.Trim()
                });
            }
        }

        private static List<string> SplitIntoBatches(string script)
        {
            var batches = new List<string>();
            var currentLines = new List<string>();

            using (var reader = new StringReader(script))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (BatchSeparatorRegex.IsMatch(line))
                    {
                        batches.Add(string.Join(Environment.NewLine, currentLines));
                        currentLines.Clear();
                    }
                    else
                    {
                        currentLines.Add(line);
                    }
                }
            }

            if (currentLines.Count > 0)
            {
                batches.Add(string.Join(Environment.NewLine, currentLines));
            }

            return batches;
        }

        private sealed class ChangeTrackingVisitor : TSqlFragmentVisitor
        {
            private readonly string _batchText;
            public string CurrentDatabase { get; private set; }
            public List<DetectedSqlChange> Changes { get; } = new List<DetectedSqlChange>();

            public ChangeTrackingVisitor(string batchText, string initialDatabase)
            {
                _batchText = batchText;
                CurrentDatabase = initialDatabase ?? string.Empty;
            }

            public override void ExplicitVisit(UseStatement node)
            {
                if (node.DatabaseName != null && !string.IsNullOrWhiteSpace(node.DatabaseName.Value))
                {
                    CurrentDatabase = node.DatabaseName.Value.Trim();
                }
                base.ExplicitVisit(node);
            }

            // --- Procedimientos Almacenados ---
            public override void ExplicitVisit(CreateProcedureStatement node)
            {
                AddDdlObject(node.ProcedureReference?.Name, TrackedObjectType.StoredProcedure, TrackedChangeOperation.Create, node);
                // No descendemos al cuerpo del SP al crearlo/alterarlo para no registrar sus INSERT/UPDATE internos como ejecutados ahora.
            }

            public override void ExplicitVisit(CreateOrAlterProcedureStatement node)
            {
                AddDdlObject(node.ProcedureReference?.Name, TrackedObjectType.StoredProcedure, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(AlterProcedureStatement node)
            {
                AddDdlObject(node.ProcedureReference?.Name, TrackedObjectType.StoredProcedure, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(DropProcedureStatement node)
            {
                if (node.Objects != null)
                {
                    foreach (var obj in node.Objects)
                    {
                        AddDdlObject(obj, TrackedObjectType.StoredProcedure, TrackedChangeOperation.Drop, node);
                    }
                }
            }

            // --- Funciones ---
            public override void ExplicitVisit(CreateFunctionStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.Function, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateOrAlterFunctionStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.Function, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(AlterFunctionStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.Function, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(DropFunctionStatement node)
            {
                if (node.Objects != null)
                {
                    foreach (var obj in node.Objects)
                    {
                        AddDdlObject(obj, TrackedObjectType.Function, TrackedChangeOperation.Drop, node);
                    }
                }
            }

            // --- Tipos de Datos ---
            public override void ExplicitVisit(CreateTypeUddtStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.DataType, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateTypeTableStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.DataType, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateTypeUdtStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.DataType, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(DropTypeStatement node)
            {
                AddDdlObject(node.Name, TrackedObjectType.DataType, TrackedChangeOperation.Drop, node);
            }

            // --- DDL sobre Tablas (CREATE, ALTER, DROP TABLE) ---
            public override void ExplicitVisit(CreateTableStatement node)
            {
                AddDdlObject(node.SchemaObjectName, TrackedObjectType.Table, TrackedChangeOperation.Create, node);
            }

            public override void Visit(AlterTableStatement node)
            {
                AddDdlObject(node.SchemaObjectName, TrackedObjectType.Table, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(DropTableStatement node)
            {
                if (node.Objects != null)
                {
                    foreach (var obj in node.Objects)
                    {
                        AddDdlObject(obj, TrackedObjectType.Table, TrackedChangeOperation.Drop, node);
                    }
                }
            }

            // --- DDL sobre Índices (CREATE, ALTER, DROP INDEX) ---
            public override void ExplicitVisit(CreateIndexStatement node)
            {
                AddIndexChange(node.Name?.Value, node.OnName, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateColumnStoreIndexStatement node)
            {
                AddIndexChange(node.Name?.Value, node.OnName, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateXmlIndexStatement node)
            {
                AddIndexChange(node.Name?.Value, node.OnName, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(CreateSpatialIndexStatement node)
            {
                AddIndexChange(node.Name?.Value, node.Object, TrackedChangeOperation.Create, node);
            }

            public override void ExplicitVisit(AlterIndexStatement node)
            {
                string indexName = node.All ? "ALL" : node.Name?.Value;
                AddIndexChange(indexName, node.OnName, TrackedChangeOperation.Alter, node);
            }

            public override void ExplicitVisit(DropIndexStatement node)
            {
                if (node.DropIndexClauses == null) return;
                foreach (var clause in node.DropIndexClauses)
                {
                    if (clause is DropIndexClause modern)
                    {
                        AddIndexChange(modern.Index?.Value, modern.Object, TrackedChangeOperation.Drop, node);
                    }
                    else if (clause is BackwardsCompatibleDropIndexClause legacy && legacy.Index != null)
                    {
                        var ids = legacy.Index.Identifiers;
                        if (ids != null && ids.Count >= 2)
                        {
                            string idxName = ids[ids.Count - 1].Value;
                            string tblName = ids[ids.Count - 2].Value;
                            string schema = ids.Count >= 3 ? ids[ids.Count - 3].Value : "dbo";
                            string db = ids.Count >= 4 ? ids[ids.Count - 4].Value : CurrentDatabase;

                            if (!string.IsNullOrWhiteSpace(idxName) && !string.IsNullOrWhiteSpace(tblName) &&
                                !tblName.StartsWith("#", StringComparison.Ordinal))
                            {
                                Changes.Add(new DetectedSqlChange
                                {
                                    Database = db,
                                    Schema = schema,
                                    ParentObjectName = tblName,
                                    Name = idxName,
                                    ObjectType = TrackedObjectType.Index,
                                    Operation = TrackedChangeOperation.Drop,
                                    StatementSql = ExtractText(node)
                                });
                            }
                        }
                    }
                }
            }

            // --- DML sobre Tablas (INSERT, UPDATE, DELETE) ---
            public override void ExplicitVisit(InsertStatement node)
            {
                var target = ResolveDmlTargetTable(
                    node.InsertSpecification?.Target,
                    fromClause: null,
                    withCtes: node.WithCtesAndXmlNamespaces);

                if (target != null)
                {
                    AddDmlTable(target, TrackedChangeOperation.Insert, node);
                }
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(UpdateStatement node)
            {
                var target = ResolveDmlTargetTable(
                    node.UpdateSpecification?.Target,
                    fromClause: node.UpdateSpecification?.FromClause,
                    withCtes: node.WithCtesAndXmlNamespaces);

                if (target != null)
                {
                    AddDmlTable(target, TrackedChangeOperation.Update, node);
                }
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(DeleteStatement node)
            {
                var target = ResolveDmlTargetTable(
                    node.DeleteSpecification?.Target,
                    fromClause: node.DeleteSpecification?.FromClause,
                    withCtes: node.WithCtesAndXmlNamespaces);

                if (target != null)
                {
                    AddDmlTable(target, TrackedChangeOperation.Delete, node);
                }
                base.ExplicitVisit(node);
            }

            private void AddDdlObject(SchemaObjectName objName, TrackedObjectType type, TrackedChangeOperation op, TSqlFragment statement)
            {
                if (objName?.BaseIdentifier == null) return;
                string name = objName.BaseIdentifier.Value;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("#", StringComparison.Ordinal)) return;

                string db = objName.DatabaseIdentifier != null && !string.IsNullOrWhiteSpace(objName.DatabaseIdentifier.Value)
                    ? objName.DatabaseIdentifier.Value
                    : CurrentDatabase;
                string schema = objName.SchemaIdentifier != null && !string.IsNullOrWhiteSpace(objName.SchemaIdentifier.Value)
                    ? objName.SchemaIdentifier.Value
                    : "dbo";

                Changes.Add(new DetectedSqlChange
                {
                    Database = db,
                    Schema = schema,
                    Name = name,
                    ObjectType = type,
                    Operation = op,
                    StatementSql = ExtractText(statement)
                });
            }

            private void AddIndexChange(string indexName, SchemaObjectName targetTable, TrackedChangeOperation op, TSqlFragment statement)
            {
                if (string.IsNullOrWhiteSpace(indexName) || targetTable?.BaseIdentifier == null) return;

                string parentTable = targetTable.BaseIdentifier.Value;
                if (string.IsNullOrWhiteSpace(parentTable) || parentTable.StartsWith("#", StringComparison.Ordinal)) return;

                string db = targetTable.DatabaseIdentifier != null && !string.IsNullOrWhiteSpace(targetTable.DatabaseIdentifier.Value)
                    ? targetTable.DatabaseIdentifier.Value
                    : CurrentDatabase;
                string schema = targetTable.SchemaIdentifier != null && !string.IsNullOrWhiteSpace(targetTable.SchemaIdentifier.Value)
                    ? targetTable.SchemaIdentifier.Value
                    : "dbo";

                Changes.Add(new DetectedSqlChange
                {
                    Database = db,
                    Schema = schema,
                    ParentObjectName = parentTable,
                    Name = indexName,
                    ObjectType = TrackedObjectType.Index,
                    Operation = op,
                    StatementSql = ExtractText(statement)
                });
            }

            private void AddDmlTable(SchemaObjectName tableName, TrackedChangeOperation op, TSqlFragment statement)
            {
                if (tableName?.BaseIdentifier == null) return;
                string name = tableName.BaseIdentifier.Value;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("#", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal))
                    return;

                string db = tableName.DatabaseIdentifier != null && !string.IsNullOrWhiteSpace(tableName.DatabaseIdentifier.Value)
                    ? tableName.DatabaseIdentifier.Value
                    : CurrentDatabase;
                string schema = tableName.SchemaIdentifier != null && !string.IsNullOrWhiteSpace(tableName.SchemaIdentifier.Value)
                    ? tableName.SchemaIdentifier.Value
                    : "dbo";

                Changes.Add(new DetectedSqlChange
                {
                    Database = db,
                    Schema = schema,
                    Name = name,
                    ObjectType = TrackedObjectType.Table,
                    Operation = op,
                    StatementSql = ExtractText(statement)
                });
            }

            private static SchemaObjectName ResolveDmlTargetTable(
                TableReference target,
                FromClause fromClause,
                WithCtesAndXmlNamespaces withCtes)
            {
                if (!(target is NamedTableReference namedTarget) || namedTarget.SchemaObject?.BaseIdentifier == null)
                {
                    return null;
                }

                string rawBase = namedTarget.SchemaObject.BaseIdentifier.Value;
                bool hasExplicitSchema = namedTarget.SchemaObject.SchemaIdentifier != null;

                if (!hasExplicitSchema)
                {
                    // 1. Verificar si el target es un alias definido en la cláusula FROM (ej. UPDATE e SET ... FROM dbo.Empleados e)
                    if (fromClause != null)
                    {
                        var aliasCollector = new TableAliasCollector();
                        fromClause.Accept(aliasCollector);
                        if (aliasCollector.AliasToTable.TryGetValue(rawBase, out var resolvedFromAlias))
                        {
                            return resolvedFromAlias;
                        }
                    }

                    // 2. Verificar si el target es un CTE (ej. WITH cte AS (SELECT * FROM dbo.Empleados) DELETE FROM cte)
                    if (withCtes?.CommonTableExpressions != null)
                    {
                        foreach (var cte in withCtes.CommonTableExpressions)
                        {
                            if (cte.ExpressionName != null &&
                                string.Equals(cte.ExpressionName.Value, rawBase, StringComparison.OrdinalIgnoreCase))
                            {
                                var cteTableCollector = new FirstNamedTableCollector();
                                cte.QueryExpression?.Accept(cteTableCollector);
                                return cteTableCollector.FirstTable;
                            }
                        }
                    }
                }

                return namedTarget.SchemaObject;
            }

            private string ExtractText(TSqlFragment fragment)
            {
                if (fragment == null || fragment.StartOffset < 0 || fragment.FragmentLength <= 0)
                {
                    return _batchText.Trim();
                }
                if (fragment.StartOffset + fragment.FragmentLength > _batchText.Length)
                {
                    return _batchText.Trim();
                }
                return _batchText.Substring(fragment.StartOffset, fragment.FragmentLength).Trim();
            }
        }

        private sealed class TableAliasCollector : TSqlFragmentVisitor
        {
            public Dictionary<string, SchemaObjectName> AliasToTable { get; } =
                new Dictionary<string, SchemaObjectName>(StringComparer.OrdinalIgnoreCase);

            public override void Visit(NamedTableReference node)
            {
                if (node.Alias != null && !string.IsNullOrWhiteSpace(node.Alias.Value) && node.SchemaObject != null)
                {
                    AliasToTable[node.Alias.Value] = node.SchemaObject;
                }
                base.Visit(node);
            }
        }

        private sealed class FirstNamedTableCollector : TSqlFragmentVisitor
        {
            public SchemaObjectName FirstTable { get; private set; }

            public override void Visit(NamedTableReference node)
            {
                if (FirstTable == null && node.SchemaObject?.BaseIdentifier != null &&
                    !node.SchemaObject.BaseIdentifier.Value.StartsWith("#", StringComparison.Ordinal))
                {
                    FirstTable = node.SchemaObject;
                }
                base.Visit(node);
            }
        }
    }
}
