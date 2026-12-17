using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EssentiaLX.Core.Models;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using ModelVariableReference = EssentiaLX.Core.Models.VariableReference;
using ScriptDomVariableReference = Microsoft.SqlServer.TransactSql.ScriptDom.VariableReference;

namespace EssentiaLX.Core.Analysis
{
    public sealed class TSqlVariableAnalyzer
    {
        private static readonly Regex BatchSeparatorRegex = new Regex(
            @"^\s*GO(?:\s+\d+)?\s*(?:--.*)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public ScriptAnalysisResult Analyze(string scriptText)
        {
            var result = new ScriptAnalysisResult();
            if (string.IsNullOrEmpty(scriptText))
            {
                return result;
            }

            var lineStarts = ComputeLineStartOffsets(scriptText);
            var batches = SplitIntoBatches(scriptText);

            for (int batchIdx = 0; batchIdx < batches.Count; batchIdx++)
            {
                var batch = batches[batchIdx];
                if (string.IsNullOrWhiteSpace(batch.Text)) continue;

                AnalyzeBatch(batch, batchIdx, scriptText, lineStarts, result);
            }

            return result;
        }

        public VariableDeclaration FindDeclarationAtOffset(ScriptAnalysisResult analysis, int offset)
        {
            if (analysis == null) return null;

            foreach (var r in analysis.AllReferences)
            {
                if (offset >= r.Span.StartOffset && offset <= r.Span.EndOffset)
                {
                    return r.Declaration;
                }
            }

            foreach (var d in analysis.Declarations)
            {
                if (offset >= d.Span.StartOffset && offset <= d.Span.EndOffset)
                {
                    return d;
                }
            }

            return null;
        }

        private void AnalyzeBatch(
            BatchSlice batch,
            int batchIndex,
            string fullScript,
            int[] lineStarts,
            ScriptAnalysisResult result)
        {
            var parser = new TSql160Parser(initialQuotedIdentifiers: true);
            TSqlFragment fragment;
            IList<ParseError> errors;

            using (var reader = new StringReader(batch.Text))
            {
                fragment = parser.Parse(reader, out errors);
            }

            if (errors != null && errors.Count > 0)
            {
                foreach (var err in errors)
                {
                    result.ParseWarnings.Add($"Lote {batchIndex + 1} (línea {batch.StartLine + err.Line - 1}): {err.Message}");
                }
            }

            if (fragment != null && (errors == null || errors.Count == 0))
            {
                var visitor = new BatchVariableVisitor(batch, batchIndex, fullScript, lineStarts);
                fragment.Accept(visitor);
                result.Declarations.AddRange(visitor.Declarations.Values);
                result.AllReferences.AddRange(visitor.References);
            }
            else
            {
                // Respaldo léxico basado en tokens de ScriptDom si hay errores de sintaxis temporales mientras se edita.
                result.UsedFallbackLexer = true;
                AnalyzeBatchWithTokenFallback(parser, batch, batchIndex, fullScript, lineStarts, result);
            }
        }

        private void AnalyzeBatchWithTokenFallback(
            TSql160Parser parser,
            BatchSlice batch,
            int batchIndex,
            string fullScript,
            int[] lineStarts,
            ScriptAnalysisResult result)
        {
            IList<ParseError> _;
            IList<TSqlParserToken> tokens;
            using (var reader = new StringReader(batch.Text))
            {
                tokens = parser.GetTokenStream(reader, out _);
            }

            if (tokens == null || tokens.Count == 0) return;

            var declarations = new Dictionary<string, VariableDeclaration>(StringComparer.OrdinalIgnoreCase);
            bool inDeclare = false;
            bool inHeaderParams = false;

            for (int i = 0; i < tokens.Count; i++)
            {
                var tok = tokens[i];
                if (tok.TokenType == TSqlTokenType.Declare)
                {
                    inDeclare = true;
                    continue;
                }
                if (tok.TokenType == TSqlTokenType.Procedure || tok.TokenType == TSqlTokenType.Proc || tok.TokenType == TSqlTokenType.Function)
                {
                    inHeaderParams = true;
                    continue;
                }
                if (tok.TokenType == TSqlTokenType.As || tok.TokenType == TSqlTokenType.Begin)
                {
                    inHeaderParams = false;
                    inDeclare = false;
                    continue;
                }
                if (tok.TokenType == TSqlTokenType.Semicolon || tok.TokenType == TSqlTokenType.Select || tok.TokenType == TSqlTokenType.Set)
                {
                    inDeclare = false;
                }

                if (tok.TokenType == TSqlTokenType.Variable && !tok.Text.StartsWith("@@", StringComparison.Ordinal))
                {
                    int absOffset = batch.StartOffset + tok.Offset;
                    var span = CreateSpan(absOffset, tok.Text.Length, lineStarts);

                    if ((inDeclare || inHeaderParams) && !declarations.ContainsKey(tok.Text))
                    {
                        var decl = new VariableDeclaration
                        {
                            Name = tok.Text,
                            DataType = TryReadNextTypeToken(tokens, i),
                            Kind = inHeaderParams ? VariableKind.ProcedureParameter : VariableKind.LocalVariable,
                            BatchIndex = batchIndex,
                            Span = span
                        };
                        declarations[tok.Text] = decl;
                        result.Declarations.Add(decl);
                    }
                    else if (declarations.TryGetValue(tok.Text, out var existing))
                    {
                        var reference = new ModelVariableReference
                        {
                            Name = tok.Text,
                            UsageKind = InferUsageFromTokens(tokens, i),
                            Span = span,
                            LinePreview = ExtractLineText(fullScript, lineStarts, span.Line),
                            Declaration = existing
                        };
                        existing.References.Add(reference);
                        result.AllReferences.Add(reference);
                    }
                }
            }
        }

        private static string TryReadNextTypeToken(IList<TSqlParserToken> tokens, int varIndex)
        {
            for (int j = varIndex + 1; j < Math.Min(tokens.Count, varIndex + 5); j++)
            {
                var t = tokens[j];
                if (t.TokenType == TSqlTokenType.WhiteSpace || t.TokenType == TSqlTokenType.As) continue;
                return t.Text ?? string.Empty;
            }
            return string.Empty;
        }

        private static VariableUsageKind InferUsageFromTokens(IList<TSqlParserToken> tokens, int varIndex)
        {
            for (int j = varIndex + 1; j < Math.Min(tokens.Count, varIndex + 4); j++)
            {
                var t = tokens[j];
                if (t.TokenType == TSqlTokenType.WhiteSpace) continue;
                if (t.TokenType == TSqlTokenType.EqualsSign) return VariableUsageKind.Write;
                if (t.TokenType == TSqlTokenType.AddEquals || t.TokenType == TSqlTokenType.SubtractEquals)
                    return VariableUsageKind.ReadWrite;
                break;
            }
            return VariableUsageKind.Read;
        }

        private static List<BatchSlice> SplitIntoBatches(string script)
        {
            var slices = new List<BatchSlice>();
            int batchStartOffset = 0;
            int batchStartLine = 1;
            int currentOffset = 0;
            int currentLine = 1;

            using (var reader = new StringReader(script))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int lineLen = line.Length;
                    int newlineLen = 0;
                    if (currentOffset + lineLen < script.Length)
                    {
                        if (script[currentOffset + lineLen] == '\r' &&
                            currentOffset + lineLen + 1 < script.Length &&
                            script[currentOffset + lineLen + 1] == '\n')
                        {
                            newlineLen = 2;
                        }
                        else
                        {
                            newlineLen = 1;
                        }
                    }

                    if (BatchSeparatorRegex.IsMatch(line))
                    {
                        slices.Add(new BatchSlice
                        {
                            Text = script.Substring(batchStartOffset, currentOffset - batchStartOffset),
                            StartOffset = batchStartOffset,
                            StartLine = batchStartLine
                        });
                        batchStartOffset = currentOffset + lineLen + newlineLen;
                        batchStartLine = currentLine + 1;
                    }

                    currentOffset += lineLen + newlineLen;
                    currentLine++;
                }
            }

            if (batchStartOffset <= script.Length)
            {
                slices.Add(new BatchSlice
                {
                    Text = script.Substring(batchStartOffset),
                    StartOffset = batchStartOffset,
                    StartLine = batchStartLine
                });
            }

            return slices;
        }

        private static int[] ComputeLineStartOffsets(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }
            return starts.ToArray();
        }

        internal static TextSpanInfo CreateSpan(int absOffset, int length, int[] lineStarts)
        {
            int idx = Array.BinarySearch(lineStarts, absOffset);
            if (idx < 0) idx = ~idx - 1;
            if (idx < 0) idx = 0;
            return new TextSpanInfo
            {
                StartOffset = absOffset,
                Length = length,
                Line = idx + 1,
                Column = absOffset - lineStarts[idx] + 1
            };
        }

        internal static string ExtractLineText(string fullScript, int[] lineStarts, int oneBasedLine)
        {
            int idx = Math.Max(0, Math.Min(oneBasedLine - 1, lineStarts.Length - 1));
            int start = lineStarts[idx];
            int end = (idx + 1 < lineStarts.Length) ? lineStarts[idx + 1] : fullScript.Length;
            return fullScript.Substring(start, end - start).TrimEnd('\r', '\n').Trim();
        }

        private sealed class BatchSlice
        {
            public string Text { get; set; }
            public int StartOffset { get; set; }
            public int StartLine { get; set; }
        }

        private sealed class BatchVariableVisitor : TSqlFragmentVisitor
        {
            private readonly BatchSlice _batch;
            private readonly int _batchIndex;
            private readonly string _fullScript;
            private readonly int[] _lineStarts;
            private readonly HashSet<int> _writeOffsets = new HashSet<int>();
            private readonly HashSet<int> _readWriteOffsets = new HashSet<int>();
            private bool _insideFunctionHeader;

            public Dictionary<string, VariableDeclaration> Declarations { get; } =
                new Dictionary<string, VariableDeclaration>(StringComparer.OrdinalIgnoreCase);

            public List<ModelVariableReference> References { get; } = new List<ModelVariableReference>();

            public BatchVariableVisitor(BatchSlice batch, int batchIndex, string fullScript, int[] lineStarts)
            {
                _batch = batch;
                _batchIndex = batchIndex;
                _fullScript = fullScript;
                _lineStarts = lineStarts;
            }

            public override void Visit(CreateFunctionStatement node)
            {
                _insideFunctionHeader = true;
                base.Visit(node);
                _insideFunctionHeader = false;
            }

            public override void Visit(AlterFunctionStatement node)
            {
                _insideFunctionHeader = true;
                base.Visit(node);
                _insideFunctionHeader = false;
            }

            public override void Visit(ProcedureParameter node)
            {
                if (node.VariableName == null || IsSystemVariable(node.VariableName.Value)) return;
                RegisterDeclaration(
                    node.VariableName.Value,
                    FormatDataType(node.DataType),
                    ExtractFragmentText(node.Value),
                    _insideFunctionHeader ? VariableKind.FunctionParameter : VariableKind.ProcedureParameter,
                    node.VariableName.StartOffset,
                    node.VariableName.FragmentLength);
            }

            public override void Visit(DeclareVariableElement node)
            {
                if (node.VariableName == null || IsSystemVariable(node.VariableName.Value)) return;
                RegisterDeclaration(
                    node.VariableName.Value,
                    FormatDataType(node.DataType),
                    ExtractFragmentText(node.Value),
                    VariableKind.LocalVariable,
                    node.VariableName.StartOffset,
                    node.VariableName.FragmentLength);

                node.Value?.Accept(this);
            }

            public override void Visit(DeclareTableVariableBody node)
            {
                if (node.VariableName == null || IsSystemVariable(node.VariableName.Value)) return;
                RegisterDeclaration(
                    node.VariableName.Value,
                    "TABLE",
                    string.Empty,
                    VariableKind.TableVariable,
                    node.VariableName.StartOffset,
                    node.VariableName.FragmentLength);
            }

            public override void ExplicitVisit(SetVariableStatement node)
            {
                if (node.Variable != null)
                {
                    if (node.AssignmentKind == AssignmentKind.Equals)
                        _writeOffsets.Add(node.Variable.StartOffset);
                    else
                        _readWriteOffsets.Add(node.Variable.StartOffset);
                }
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(SelectSetVariable node)
            {
                if (node.Variable != null)
                {
                    if (node.AssignmentKind == AssignmentKind.Equals)
                        _writeOffsets.Add(node.Variable.StartOffset);
                    else
                        _readWriteOffsets.Add(node.Variable.StartOffset);
                }
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(ExecuteParameter node)
            {
                if (node.IsOutput && node.ParameterValue is ScriptDomVariableReference vr)
                {
                    _writeOffsets.Add(vr.StartOffset);
                }
                base.ExplicitVisit(node);
            }

            public override void Visit(ScriptDomVariableReference node)
            {
                if (string.IsNullOrEmpty(node.Name) || IsSystemVariable(node.Name)) return;
                RegisterReference(node.Name, node.StartOffset, node.FragmentLength);
            }

            public override void Visit(VariableTableReference node)
            {
                if (node.Variable == null || IsSystemVariable(node.Variable.Name)) return;
                RegisterReference(node.Variable.Name, node.Variable.StartOffset, node.Variable.FragmentLength);
            }

            private void RegisterDeclaration(string name, string dataType, string defaultValue, VariableKind kind, int localOffset, int length)
            {
                if (Declarations.ContainsKey(name)) return;
                int absOffset = _batch.StartOffset + localOffset;
                Declarations[name] = new VariableDeclaration
                {
                    Name = name,
                    DataType = dataType,
                    DefaultValue = defaultValue,
                    Kind = kind,
                    BatchIndex = _batchIndex,
                    Span = CreateSpan(absOffset, length, _lineStarts)
                };
            }

            private void RegisterReference(string name, int localOffset, int length)
            {
                if (!Declarations.TryGetValue(name, out var decl)) return;

                int absOffset = _batch.StartOffset + localOffset;
                if (absOffset == decl.Span.StartOffset) return;

                var usage = _readWriteOffsets.Contains(localOffset)
                    ? VariableUsageKind.ReadWrite
                    : (_writeOffsets.Contains(localOffset) ? VariableUsageKind.Write : VariableUsageKind.Read);

                var span = CreateSpan(absOffset, length, _lineStarts);
                var reference = new ModelVariableReference
                {
                    Name = name,
                    UsageKind = usage,
                    Span = span,
                    LinePreview = ExtractLineText(_fullScript, _lineStarts, span.Line),
                    Declaration = decl
                };
                decl.References.Add(reference);
                References.Add(reference);
            }

            private static bool IsSystemVariable(string name) =>
                !string.IsNullOrEmpty(name) && name.StartsWith("@@", StringComparison.Ordinal);

            private string FormatDataType(DataTypeReference dataType) => ExtractFragmentText(dataType);

            private string ExtractFragmentText(TSqlFragment fragment)
            {
                if (fragment == null || fragment.StartOffset < 0 || fragment.FragmentLength <= 0)
                    return string.Empty;
                if (fragment.StartOffset + fragment.FragmentLength > _batch.Text.Length)
                    return string.Empty;
                return _batch.Text.Substring(fragment.StartOffset, fragment.FragmentLength).Trim();
            }
        }
    }
}
