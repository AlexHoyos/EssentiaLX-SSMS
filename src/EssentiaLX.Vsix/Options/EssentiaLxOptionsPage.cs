using System.ComponentModel;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using Microsoft.VisualStudio.Shell;

namespace EssentiaLX.Vsix.Options
{
    public sealed class EssentiaLxOptionsPage : DialogPage
    {
        private readonly SettingsRepository _repo = new SettingsRepository(new AppDataPaths());
        private EssentiaLxSettings _settings = new EssentiaLxSettings();

        [Category("Módulos")]
        [DisplayName("Habilitar plantillas de Generar Scripts")]
        public bool EnableScriptingTemplates
        {
            get => _settings.EnableScriptingTemplates;
            set => _settings.EnableScriptingTemplates = value;
        }

        [Category("Módulos")]
        [DisplayName("Habilitar Zonas de Trabajo en Object Explorer")]
        public bool EnableWorkspaces
        {
            get => _settings.EnableWorkspaces;
            set => _settings.EnableWorkspaces = value;
        }

        [Category("Editor T-SQL")]
        [DisplayName("Habilitar Ctrl+Click a declaración de variable")]
        public bool EnableCtrlClickGoToDeclaration
        {
            get => _settings.EnableCtrlClickGoToDeclaration;
            set => _settings.EnableCtrlClickGoToDeclaration = value;
        }

        [Category("Editor T-SQL")]
        [DisplayName("Mostrar conteo de referencias (CodeLens)")]
        public bool EnableVariableReferenceCodeLens
        {
            get => _settings.EnableVariableReferenceCodeLens;
            set => _settings.EnableVariableReferenceCodeLens = value;
        }

        [Category("Rendimiento")]
        [DisplayName("Filas por lote GO (INSERT/DELETE)")]
        public int DefaultRowsPerBatch
        {
            get => _settings.DefaultRowsPerBatch;
            set => _settings.DefaultRowsPerBatch = value;
        }

        [Category("Rendimiento")]
        [DisplayName("Máximo de líneas para análisis AST")]
        public int MaxLinesForAstAnalysis
        {
            get => _settings.MaxLinesForAstAnalysis;
            set => _settings.MaxLinesForAstAnalysis = value;
        }

        [Category("Filtros")]
        [DisplayName("Usar WITH (NOLOCK) al validar conteo")]
        public bool UseNoLockForFilterCount
        {
            get => _settings.UseNoLockForFilterCount;
            set => _settings.UseNoLockForFilterCount = value;
        }

        public override void LoadSettingsFromStorage()
        {
            _settings = _repo.Load();
        }

        public override void SaveSettingsToStorage()
        {
            _repo.Save(_settings);
        }
    }
}
