using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EssentiaLX.Core.Storage;
using EssentiaLX.Scripting.Models;
using EssentiaLX.Scripting.Services;
using EssentiaLX.Workspaces.Services;

namespace EssentiaLX.Vsix.UI
{
    public sealed class ObjectDropdownItem
    {
        public DatabaseObjectSummary Summary { get; set; }
        public string DisplayLabel => Summary == null
            ? string.Empty
            : $"{Summary.Schema}.{Summary.Name} ({Summary.ObjectType})";

        public override string ToString() => DisplayLabel;
    }

    public partial class AddObjectToWorkspaceDialog : Window
    {
        private const string AllOption = "Todos";

        private readonly WorkspaceManager _manager;
        private readonly string _serverKey;
        private readonly string _workspaceId;
        private readonly string _connectionString;
        private readonly FileLogger _logger;
        private readonly DatabaseMetadataService _metadataService = new DatabaseMetadataService();

        private List<DatabaseObjectSummary> _allDatabaseObjects = new List<DatabaseObjectSummary>();
        private bool _isLoading;

        public AddObjectToWorkspaceDialog(
            WorkspaceManager manager,
            string serverKey,
            string workspaceId,
            string connectionString = null,
            FileLogger logger = null)
        {
            InitializeComponent();
            _manager = manager;
            _serverKey = serverKey;
            _workspaceId = workspaceId;
            _connectionString = string.IsNullOrWhiteSpace(connectionString)
                ? "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;"
                : connectionString;
            _logger = logger;

            Loaded += async (_, __) => await LoadDatabasesAsync();
        }

        private async void OnReloadClick(object sender, RoutedEventArgs e)
        {
            string selectedDb = GetSelectedDatabaseName();
            if (!string.IsNullOrWhiteSpace(selectedDb) && DatabaseCombo.Items.Count > 0)
            {
                await LoadObjectsForDatabaseAsync(selectedDb);
            }
            else
            {
                await LoadDatabasesAsync();
            }
        }

        private async Task LoadDatabasesAsync()
        {
            _isLoading = true;
            try
            {
                StatusText.Text = "Cargando bases de datos del servidor...";
                var dbs = await _metadataService.ListDatabasesAsync(_connectionString);
                DatabaseCombo.ItemsSource = dbs;

                // Preferir una base de datos de usuario si existe; de lo contrario la primera.
                string preferred = dbs.FirstOrDefault(d =>
                    !string.Equals(d, "master", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(d, "tempdb", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(d, "model", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(d, "msdb", StringComparison.OrdinalIgnoreCase))
                    ?? dbs.FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(preferred))
                {
                    DatabaseCombo.SelectedItem = preferred;
                    _isLoading = false;
                    await LoadObjectsForDatabaseAsync(preferred);
                }
                else
                {
                    StatusText.Text = "No se encontraron bases de datos disponibles.";
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("Error al cargar bases de datos en AddObjectToWorkspaceDialog.", ex);
                StatusText.Text = $"No se pudo consultar el servidor ({ex.Message}). Puedes escribir los valores manualmente.";
                if (string.IsNullOrWhiteSpace(DatabaseCombo.Text)) DatabaseCombo.Text = "master";
                if (string.IsNullOrWhiteSpace(SchemaCombo.Text)) SchemaCombo.Text = "dbo";
            }
            finally
            {
                _isLoading = false;
            }
        }

        private async void OnDatabaseSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            string db = DatabaseCombo.SelectedItem as string;
            if (!string.IsNullOrWhiteSpace(db))
            {
                await LoadObjectsForDatabaseAsync(db);
            }
        }

        private async Task LoadObjectsForDatabaseAsync(string databaseName)
        {
            _isLoading = true;
            try
            {
                StatusText.Text = $"Cargando objetos de [{databaseName}]...";
                var objects = await _metadataService.ListDatabaseObjectsAsync(_connectionString, databaseName);
                _allDatabaseObjects = objects.ToList();

                var schemas = new List<string> { AllOption };
                schemas.AddRange(_allDatabaseObjects
                    .Select(o => o.Schema)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase));

                SchemaCombo.ItemsSource = schemas;
                SchemaCombo.SelectedIndex = 0;

                ApplyObjectFilter();
                StatusText.Text = $"{_allDatabaseObjects.Count} objeto(s) cargados de [{databaseName}].";
            }
            catch (Exception ex)
            {
                _logger?.Error($"Error al cargar objetos de la base de datos '{databaseName}'.", ex);
                _allDatabaseObjects = new List<DatabaseObjectSummary>();
                ObjectCombo.ItemsSource = null;
                StatusText.Text = $"Error al listar objetos de [{databaseName}]: {ex.Message}";
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            ApplyObjectFilter();
        }

        private void ApplyObjectFilter()
        {
            string selectedType = (TypeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
            string selectedSchema = SchemaCombo.SelectedItem as string;

            IEnumerable<DatabaseObjectSummary> query = _allDatabaseObjects;

            if (!string.IsNullOrWhiteSpace(selectedType) &&
                !string.Equals(selectedType, AllOption, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(o => string.Equals(o.ObjectType, selectedType, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(selectedSchema) &&
                !string.Equals(selectedSchema, AllOption, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(o => string.Equals(o.Schema, selectedSchema, StringComparison.OrdinalIgnoreCase));
            }

            var items = query
                .OrderBy(o => o.Schema, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
                .Select(o => new ObjectDropdownItem { Summary = o })
                .ToList();

            ObjectCombo.ItemsSource = items;
            if (items.Count > 0)
            {
                ObjectCombo.SelectedIndex = 0;
            }
            else
            {
                ObjectCombo.SelectedIndex = -1;
            }
        }

        private void OnObjectSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // No sobrescribimos filtros al seleccionar; usamos el objeto elegido al hacer clic en Agregar.
        }

        private string GetSelectedDatabaseName()
        {
            return (DatabaseCombo.SelectedItem as string ?? DatabaseCombo.Text ?? string.Empty).Trim();
        }

        private void OnAddClick(object sender, RoutedEventArgs e)
        {
            string db = GetSelectedDatabaseName();
            if (string.IsNullOrWhiteSpace(db))
            {
                MessageBox.Show("Selecciona o escribe una base de datos.", "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string schema;
            string name;
            string type;

            if (ObjectCombo.SelectedItem is ObjectDropdownItem selected && selected.Summary != null)
            {
                db = string.IsNullOrWhiteSpace(selected.Summary.Database) ? db : selected.Summary.Database;
                schema = selected.Summary.Schema;
                name = selected.Summary.Name;
                type = selected.Summary.ObjectType;
            }
            else
            {
                string rawName = (ObjectCombo.Text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    MessageBox.Show("Selecciona un objeto de la lista o escribe su nombre.", "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // Si el usuario escribió "esquema.nombre", lo separamos.
                string selectedSchema = (SchemaCombo.SelectedItem as string ?? SchemaCombo.Text ?? string.Empty).Trim();
                if (rawName.Contains("."))
                {
                    var parts = rawName.Split(new[] { '.' }, 2);
                    schema = parts[0].Trim('[', ']', ' ');
                    name = parts[1].Trim('[', ']', ' ');
                }
                else
                {
                    schema = string.IsNullOrWhiteSpace(selectedSchema) || string.Equals(selectedSchema, AllOption, StringComparison.OrdinalIgnoreCase)
                        ? "dbo"
                        : selectedSchema;
                    name = rawName;
                }

                string selectedType = (TypeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
                type = string.IsNullOrWhiteSpace(selectedType) || string.Equals(selectedType, AllOption, StringComparison.OrdinalIgnoreCase)
                    ? "Table"
                    : selectedType;
            }

            string urn = $"Server[@Name='{_serverKey}']/Database[@Name='{db}']/{type}[@Name='{name}' and @Schema='{schema}']";
            _manager.AddDatabaseObject(_serverKey, _workspaceId, db, schema, name, type, urn);
            DialogResult = true;
        }
    }
}
