using System.Collections.Generic;

namespace EssentiaLX.Core.Models
{
    public enum VariableKind
    {
        LocalVariable,
        TableVariable,
        ProcedureParameter,
        FunctionParameter
    }

    public enum VariableUsageKind
    {
        Read,
        Write,
        ReadWrite
    }

    public sealed class TextSpanInfo
    {
        public int StartOffset { get; set; }
        public int Length { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public int EndOffset => StartOffset + Length;
    }

    public sealed class VariableDeclaration
    {
        public string Name { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string DefaultValue { get; set; } = string.Empty;
        public VariableKind Kind { get; set; }
        public int BatchIndex { get; set; }
        public TextSpanInfo Span { get; set; } = new TextSpanInfo();
        public List<VariableReference> References { get; set; } = new List<VariableReference>();
    }

    public sealed class VariableReference
    {
        public string Name { get; set; } = string.Empty;
        public VariableUsageKind UsageKind { get; set; } = VariableUsageKind.Read;
        public TextSpanInfo Span { get; set; } = new TextSpanInfo();
        public string LinePreview { get; set; } = string.Empty;
        public VariableDeclaration Declaration { get; set; }
    }

    public sealed class ScriptAnalysisResult
    {
        public List<VariableDeclaration> Declarations { get; set; } = new List<VariableDeclaration>();
        public List<VariableReference> AllReferences { get; set; } = new List<VariableReference>();
        public bool UsedFallbackLexer { get; set; }
        public List<string> ParseWarnings { get; set; } = new List<string>();
    }
}
