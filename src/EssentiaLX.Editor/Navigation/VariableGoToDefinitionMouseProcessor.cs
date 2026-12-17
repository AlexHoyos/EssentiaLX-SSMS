using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Input;
using EssentiaLX.Editor.Services;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace EssentiaLX.Editor.Navigation
{
    [Export(typeof(IMouseProcessorProvider))]
    [Name("EssentiaLX.VariableGoToDefinition")]
    [ContentType("SQL")]
    [ContentType("SQL Server Tools")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    public sealed class VariableGoToDefinitionMouseProcessorProvider : IMouseProcessorProvider
    {
        public IMouseProcessor GetAssociatedProcessor(IWpfTextView wpfTextView)
        {
            return new VariableGoToDefinitionMouseProcessor(wpfTextView);
        }
    }

    internal sealed class VariableGoToDefinitionMouseProcessor : MouseProcessorBase
    {
        private readonly IWpfTextView _view;
        private readonly DocumentAnalysisService _analysisService;

        public VariableGoToDefinitionMouseProcessor(IWpfTextView view)
        {
            _view = view;
            _analysisService = DocumentAnalysisService.GetOrCreate(view.TextBuffer);
        }

        public override void PreprocessMouseMove(MouseEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                int? offset = GetBufferOffsetUnderMouse(e);
                if (offset.HasValue && _analysisService.FindDeclarationAtOffset(offset.Value) != null)
                {
                    _view.VisualElement.Cursor = Cursors.Hand;
                    return;
                }
            }

            if (_view.VisualElement.Cursor == Cursors.Hand)
            {
                _view.VisualElement.Cursor = null;
            }
        }

        public override void PreprocessMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;

            int? offset = GetBufferOffsetUnderMouse(e);
            if (!offset.HasValue) return;

            var declaration = _analysisService.FindDeclarationAtOffset(offset.Value);
            if (declaration == null) return;

            var snapshot = _view.TextSnapshot;
            if (declaration.Span.StartOffset < 0 || declaration.Span.EndOffset > snapshot.Length) return;

            var targetSpan = new SnapshotSpan(snapshot, declaration.Span.StartOffset, declaration.Span.Length);
            _view.Caret.MoveTo(targetSpan.Start);
            _view.Selection.Select(targetSpan, isReversed: false);
            _view.ViewScroller.EnsureSpanVisible(targetSpan, EnsureSpanVisibleOptions.AlwaysCenter);
            e.Handled = true;
        }

        private int? GetBufferOffsetUnderMouse(MouseEventArgs e)
        {
            Point pos = e.GetPosition(_view.VisualElement);
            var line = _view.TextViewLines.GetTextViewLineContainingYCoordinate(pos.Y + _view.ViewportTop);
            if (line == null) return null;

            SnapshotPoint? point = line.GetBufferPositionFromXCoordinate(pos.X + _view.ViewportLeft);
            return point?.Position;
        }
    }
}
