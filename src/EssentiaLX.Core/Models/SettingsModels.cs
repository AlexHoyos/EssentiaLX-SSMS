namespace EssentiaLX.Core.Models
{
    public sealed class EssentiaLxSettings
    {
        public bool EnableScriptingTemplates { get; set; } = true;
        public bool EnableFilteredDmlScripting { get; set; } = true;
        public bool EnableWorkspaces { get; set; } = true;
        public bool EnableCtrlClickGoToDeclaration { get; set; } = true;
        public bool EnableVariableReferenceCodeLens { get; set; } = true;
        public int DefaultRowsPerBatch { get; set; } = 1000;
        public int MaxLinesForAstAnalysis { get; set; } = 50000;
        public int AstDebounceMilliseconds { get; set; } = 300;
        public bool UseNoLockForFilterCount { get; set; } = true;
        public int FilterCountTimeoutSeconds { get; set; } = 30;
        public ScriptingOptions LastScriptingOptions { get; set; } = new ScriptingOptions();
        public string LastTemplateId { get; set; } = string.Empty;
        public string LastDatabaseName { get; set; } = string.Empty;
    }
}
