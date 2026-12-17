using System;
using System.Threading;
using System.Threading.Tasks;
using EssentiaLX.Core.Analysis;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using Microsoft.VisualStudio.Text;

namespace EssentiaLX.Editor.Services
{
    public sealed class DocumentAnalysisService : IDisposable
    {
        private readonly ITextBuffer _buffer;
        private readonly TSqlVariableAnalyzer _analyzer = new TSqlVariableAnalyzer();
        private readonly SettingsRepository _settingsRepo;
        private CancellationTokenSource _debounceCts;

        public ScriptAnalysisResult LatestResult { get; private set; } = new ScriptAnalysisResult();
        public event EventHandler<ScriptAnalysisResult> AnalysisUpdated;

        public DocumentAnalysisService(ITextBuffer buffer)
        {
            _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
            _settingsRepo = new SettingsRepository(new AppDataPaths());
            _buffer.Changed += OnBufferChanged;
            ScheduleAnalysis();
        }

        public static DocumentAnalysisService GetOrCreate(ITextBuffer buffer)
        {
            return buffer.Properties.GetOrCreateSingletonProperty(() => new DocumentAnalysisService(buffer));
        }

        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            ScheduleAnalysis();
        }

        private void ScheduleAnalysis()
        {
            _debounceCts?.Cancel();
            var cts = new CancellationTokenSource();
            _debounceCts = cts;

            var settings = _settingsRepo.Load();
            if (!settings.EnableCtrlClickGoToDeclaration && !settings.EnableVariableReferenceCodeLens)
            {
                return;
            }

            ITextSnapshot snapshot = _buffer.CurrentSnapshot;
            if (snapshot.LineCount > settings.MaxLinesForAstAnalysis)
            {
                return;
            }

            string text = snapshot.GetText();
            int delayMs = Math.Max(100, settings.AstDebounceMilliseconds);

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delayMs, cts.Token);
                    var result = _analyzer.Analyze(text);
                    if (cts.IsCancellationRequested) return;
                    LatestResult = result;
                    AnalysisUpdated?.Invoke(this, result);
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                    // Nunca propagar excepciones al editor de SSMS.
                }
            }, cts.Token);
        }

        public VariableDeclaration FindDeclarationAtOffset(int offset) =>
            _analyzer.FindDeclarationAtOffset(LatestResult, offset);

        public void Dispose()
        {
            _buffer.Changed -= OnBufferChanged;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
        }
    }
}
