using System.Linq;
using System.Windows;
using EssentiaLX.Core.Models;
using EssentiaLX.Workspaces.Services;

namespace EssentiaLX.Vsix.UI
{
    public partial class WorkspacePickerDialog : Window
    {
        private readonly WorkspaceManager _manager;
        private readonly string _serverKey;

        public string SelectedWorkspaceId { get; private set; }
        public string SelectedScriptName => (ScriptNameBox.Text ?? string.Empty).Trim();

        public WorkspacePickerDialog(WorkspaceManager manager, string serverKey, string defaultScriptName = null)
        {
            InitializeComponent();
            _manager = manager;
            _serverKey = serverKey;
            ScriptNameBox.Text = defaultScriptName ?? string.Empty;
            RefreshList();

            Loaded += (_, __) =>
            {
                ScriptNameBox.Focus();
                ScriptNameBox.SelectAll();
            };
        }

        private void RefreshList()
        {
            var list = _manager.GetStore(_serverKey).Workspaces;
            WorkspacesList.ItemsSource = null;
            WorkspacesList.ItemsSource = list;
            if (WorkspacesList.SelectedItem == null && list.Count > 0)
            {
                WorkspacesList.SelectedItem = list.First();
            }
        }

        private void OnCreateWorkspaceClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(NewWorkspaceNameBox.Text)) return;
            var created = _manager.CreateWorkspace(_serverKey, NewWorkspaceNameBox.Text);
            NewWorkspaceNameBox.Clear();
            RefreshList();
            WorkspacesList.SelectedItem = created;
        }

        private void OnAcceptClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ScriptNameBox.Text))
            {
                MessageBox.Show("Escribe un nombre para guardar el script.", "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Warning);
                ScriptNameBox.Focus();
                return;
            }

            if (!(WorkspacesList.SelectedItem is WorkspaceDefinition ws))
            {
                MessageBox.Show("Selecciona o crea una zona de trabajo.", "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SelectedWorkspaceId = ws.Id;
            DialogResult = true;
        }
    }
}
