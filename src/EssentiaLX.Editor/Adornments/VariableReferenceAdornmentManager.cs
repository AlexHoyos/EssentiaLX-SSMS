using System;
using System.ComponentModel.Composition;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using EssentiaLX.Core.Models;
using EssentiaLX.Editor.Services;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace EssentiaLX.Editor.Adornments
{
    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("SQL")]
    [ContentType("SQL Server Tools")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class VariableReferenceAdornmentListener : IWpfTextViewCreationListener
    {
        [Export(typeof(AdornmentLayerDefinition))]
        [Name("EssentiaLX.VariableReferences")]
        [Order(After = PredefinedAdornmentLayers.Text)]
        public AdornmentLayerDefinition EditorAdornmentLayer;

        public void TextViewCreated(IWpfTextView textView)
        {
            new VariableReferenceAdornmentManager(textView);
        }
    }

    internal sealed class VariableReferenceAdornmentManager
    {
        private readonly IWpfTextView _view;
        private readonly IAdornmentLayer _layer;
        private readonly DocumentAnalysisService _analysisService;
        private Popup _activePopup;

        public VariableReferenceAdornmentManager(IWpfTextView view)
        {
            _view = view;
            _layer = view.GetAdornmentLayer("EssentiaLX.VariableReferences");
            _analysisService = DocumentAnalysisService.GetOrCreate(view.TextBuffer);

            _view.LayoutChanged += OnLayoutChanged;
            _analysisService.AnalysisUpdated += OnAnalysisUpdated;
            _view.Closed += OnClosed;
        }

        private void OnAnalysisUpdated(object sender, ScriptAnalysisResult e)
        {
            _view.VisualElement.Dispatcher.InvokeAsync(RenderAdornments);
        }

        private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e)
        {
            RenderAdornments();
        }

        private void RenderAdornments()
        {
            _layer.RemoveAllAdornments();
            var analysis = _analysisService.LatestResult;
            if (analysis == null || analysis.Declarations.Count == 0) return;

            var snapshot = _view.TextSnapshot;
            var groupedByLine = analysis.Declarations.GroupBy(d => d.Span.Line);

            foreach (var group in groupedByLine)
            {
                var first = group.First();
                if (first.Span.StartOffset < 0 || first.Span.StartOffset >= snapshot.Length) continue;

                var line = _view.TextViewLines.GetTextViewLineContainingBufferPosition(
                    new SnapshotPoint(snapshot, first.Span.StartOffset));
                if (line == null) continue;

                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var decl in group)
                {
                    int count = decl.References.Count;
                    string label = group.Count() > 1
                        ? $"{decl.Name}: {count} ref."
                        : (count == 1 ? "1 referencia" : $"{count} referencias");

                    var badge = new TextBlock
                    {
                        Text = label,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 0, 10, 0),
                        Foreground = count == 0 ? Brushes.Gray : new SolidColorBrush(Color.FromRgb(125, 175, 225)),
                        Cursor = Cursors.Hand,
                        ToolTip = $"{decl.Name} ({decl.DataType}) — Clic para ver referencias"
                    };

                    var captured = decl;
                    badge.MouseLeftButtonUp += (s, e) =>
                    {
                        ShowReferencesPopup(badge, captured);
                        e.Handled = true;
                    };
                    panel.Children.Add(badge);
                }

                Canvas.SetLeft(panel, line.TextRight + 16);
                Canvas.SetTop(panel, line.TextTop + 1);
                _layer.AddAdornment(AdornmentPositioningBehavior.TextRelative, line.Extent, null, panel, null);
            }
        }

        private void ShowReferencesPopup(UIElement anchor, VariableDeclaration declaration)
        {
            if (_activePopup != null) _activePopup.IsOpen = false;

            var content = new ReferencesPopupControl(declaration);
            content.ReferenceSelected += reference =>
            {
                _activePopup.IsOpen = false;
                var snapshot = _view.TextSnapshot;
                if (reference.Span.StartOffset >= 0 && reference.Span.EndOffset <= snapshot.Length)
                {
                    var span = new SnapshotSpan(snapshot, reference.Span.StartOffset, reference.Span.Length);
                    _view.Caret.MoveTo(span.Start);
                    _view.Selection.Select(span, false);
                    _view.ViewScroller.EnsureSpanVisible(span, EnsureSpanVisibleOptions.AlwaysCenter);
                }
            };

            _activePopup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = content,
                IsOpen = true
            };
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _view.LayoutChanged -= OnLayoutChanged;
            _analysisService.AnalysisUpdated -= OnAnalysisUpdated;
            _view.Closed -= OnClosed;
        }
    }
}
