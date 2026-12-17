using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Editor.Adornments
{
    public sealed class ReferenceItemViewModel
    {
        public VariableReference Model { get; set; }
        public string LineLabel => $"Lín. {Model.Span.Line}";
        public string UsageLabel => Model.UsageKind == VariableUsageKind.Read ? "Lectura" : "Escritura";
        public string Preview => Model.LinePreview;
    }

    public partial class ReferencesPopupControl : UserControl
    {
        public event Action<VariableReference> ReferenceSelected;

        public ReferencesPopupControl(VariableDeclaration declaration)
        {
            InitializeComponent();
            HeaderText.Text = $"{declaration.Name} ({declaration.DataType}) — {declaration.References.Count} referencia(s)";
            ReferencesList.ItemsSource = declaration.References
                .Select(r => new ReferenceItemViewModel { Model = r })
                .ToList();
        }

        private void OnReferenceActivated(object sender, MouseButtonEventArgs e)
        {
            if (ReferencesList.SelectedItem is ReferenceItemViewModel vm)
            {
                ReferenceSelected?.Invoke(vm.Model);
            }
        }

        private void OnReferenceKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && ReferencesList.SelectedItem is ReferenceItemViewModel vm)
            {
                ReferenceSelected?.Invoke(vm.Model);
            }
        }
    }
}
