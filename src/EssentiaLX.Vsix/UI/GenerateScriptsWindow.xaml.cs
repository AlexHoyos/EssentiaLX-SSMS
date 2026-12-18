using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EssentiaLX.Core.Filtering;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;
using EssentiaLX.Scripting.Models;
using EssentiaLX.Scripting.Services;
using Microsoft.Win32;

namespace EssentiaLX.Vsix.UI
{
    public sealed class SelectableObjectRow
    {
        public bool IsSelected { get; set; }
        public string Schema { get; set; }
        public string Name { get; set; }
        public string ObjectType { get; set; }
        public DataFilterConfig DataFilter { get; set; } = new DataFilterConfig();
        public bool IsTable => string.Equals(ObjectType, "Table", StringComparison.OrdinalIgnoreCase);
        public string FullName => $"[{Schema}].[{Name}]";
        public string WherePreview => WhereClauseBuilder.Build(DataFilter);
    }

    public partial class GenerateScriptsWindow : Window
    {
        private static readonly string[] LogicalConnectors = { "AND", "OR" };
        private static readonly string[] FilterOperators =
        {
            "=", "<>", ">", ">=", "<", "<=", "LIKE", "NOT LIKE", "IN", "NOT IN", "BETWEEN", "IS NULL", "IS NOT NULL"
        };

        private readonly TemplateRepository _templateRepo;
        private readonly SettingsRepository _settingsRepo;
        private readonly FileLogger _logger;
        private readonly DatabaseMetadataService _metadataService = new DatabaseMetadataService();
        private readonly ObservableCollection<SelectableObjectRow> _rows = new ObservableCollection<SelectableObjectRow>();
        private readonly ObservableCollection<FilterCondition> _activeConditions = new ObservableCollection<FilterCondition>();

        private Dictionary<string, string> _currentTableColumnTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _isUpdatingFilterUi;
        private bool _isUpdatingTemplateUi;

        public GenerateScriptsWindow(
            TemplateRepository templateRepo,
            SettingsRepository settingsRepo,
            FileLogger logger,
            string initialConnectionString = null,
            string initialDatabaseName = null)
        {
            InitializeComponent();
            _templateRepo = templateRepo;
            _settingsRepo = settingsRepo;
            _logger = logger;

            if (!string.IsNullOrWhiteSpace(initialConnectionString))
            {
                ConnectionStringBox.Text = initialConnectionString;
            }

            ObjectsGrid.ItemsSource = _rows;
            ConditionsGrid.ItemsSource = _activeConditions;
            ConnectorColumn.ItemsSource = LogicalConnectors;
            OperatorColumn.ItemsSource = FilterOperators;

            RestoreSavedState();

            if (!string.IsNullOrWhiteSpace(initialDatabaseName))
            {
                DatabaseNameCombo.Text = initialDatabaseName;
            }

            Loaded += async (_, __) => await TryLoadDatabasesAsync(silent: true);
            Closing += (_, __) => PersistCurrentOptions(silent: true);
        }

        private void RestoreSavedState()
        {
            var settings = _settingsRepo?.Load() ?? new EssentiaLxSettings();

            ApplyScriptingOptionsToUi(settings.LastScriptingOptions ?? new ScriptingOptions());

            if (!string.IsNullOrWhiteSpace(settings.LastDatabaseName))
            {
                DatabaseNameCombo.Text = settings.LastDatabaseName;
            }
            else
            {
                DatabaseNameCombo.Text = "master";
            }

            RefreshTemplatesList(settings.LastTemplateId);
        }

        private void RefreshTemplatesList(string selectTemplateId = null)
        {
            _isUpdatingTemplateUi = true;
            try
            {
                var all = _templateRepo.GetAll();
                TemplatesCombo.ItemsSource = all;

                if (!string.IsNullOrWhiteSpace(selectTemplateId))
                {
                    var match = all.FirstOrDefault(t => string.Equals(t.Id, selectTemplateId, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        TemplatesCombo.SelectedItem = match;
                        TemplateNameBox.Text = match.Name;
                        ApplyTemplateToUi(match);
                    }
                }
            }
            finally
            {
                _isUpdatingTemplateUi = false;
            }
        }

        private string GetSelectedDatabaseName()
        {
            return (DatabaseNameCombo.SelectedItem as string ?? DatabaseNameCombo.Text ?? string.Empty).Trim();
        }

        private async void OnRefreshDatabasesClick(object sender, RoutedEventArgs e)
        {
            await TryLoadDatabasesAsync(silent: false);
        }

        private async Task TryLoadDatabasesAsync(bool silent)
        {
            try
            {
                string currentDb = GetSelectedDatabaseName();
                var dbs = await _metadataService.ListDatabasesAsync(ConnectionStringBox.Text);
                DatabaseNameCombo.ItemsSource = dbs;

                if (!string.IsNullOrWhiteSpace(currentDb) && dbs.Any(d => string.Equals(d, currentDb, StringComparison.OrdinalIgnoreCase)))
                {
                    DatabaseNameCombo.SelectedItem = dbs.First(d => string.Equals(d, currentDb, StringComparison.OrdinalIgnoreCase));
                }
                else if (dbs.Count > 0)
                {
                    string preferred = dbs.FirstOrDefault(d =>
                        !string.Equals(d, "master", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(d, "tempdb", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(d, "model", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(d, "msdb", StringComparison.OrdinalIgnoreCase)) ?? dbs[0];
                    DatabaseNameCombo.SelectedItem = preferred;
                }

                if (!silent)
                {
                    StatusText.Text = $"{dbs.Count} base(s) de datos cargadas.";
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("Error al listar bases de datos en GenerateScriptsWindow.", ex);
                if (!silent)
                {
                    MessageBox.Show(ex.Message, "Error al listar bases de datos", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void OnLoadObjectsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                string dbName = GetSelectedDatabaseName();
                StatusText.Text = $"Cargando objetos de [{dbName}]...";
                var objects = await _metadataService.ListDatabaseObjectsAsync(ConnectionStringBox.Text, dbName);

                _rows.Clear();
                foreach (var o in objects)
                {
                    _rows.Add(new SelectableObjectRow
                    {
                        Schema = o.Schema,
                        Name = o.Name,
                        ObjectType = o.ObjectType
                    });
                }

                // Re-aplicar la plantilla seleccionada si existe.
                if (TemplatesCombo.SelectedItem is ScriptingTemplate activeTemplate)
                {
                    ApplyTemplateObjectsToRows(activeTemplate);
                }

                var tables = _rows.Where(r => r.IsTable).ToList();
                FilterTableCombo.ItemsSource = tables;
                if (tables.Count > 0)
                {
                    var preferredTable = tables.FirstOrDefault(t => t.IsSelected) ?? tables[0];
                    FilterTableCombo.SelectedItem = preferredTable;
                }
                else
                {
                    FilterTableCombo.SelectedItem = null;
                    _activeConditions.Clear();
                    WherePreviewBox.Text = string.Empty;
                }

                ObjectsGrid.Items.Refresh();
                StatusText.Text = $"{_rows.Count} objeto(s) cargados ({tables.Count} tabla(s) disponibles para filtros).";
            }
            catch (Exception ex)
            {
                _logger.Error("Error al cargar objetos de base de datos.", ex);
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnSelectAllClick(object sender, RoutedEventArgs e)
        {
            foreach (var row in _rows) row.IsSelected = true;
            ObjectsGrid.Items.Refresh();
        }

        private void OnDeselectAllClick(object sender, RoutedEventArgs e)
        {
            foreach (var row in _rows) row.IsSelected = false;
            ObjectsGrid.Items.Refresh();
        }

        private void OnOpenFiltersTabClick(object sender, RoutedEventArgs e)
        {
            var tables = _rows.Where(r => r.IsTable).ToList();
            if (tables.Count == 0)
            {
                MessageBox.Show(
                    "Primero haz clic en 'Cargar objetos' para listar las tablas disponibles y configurar sus filtros WHERE.",
                    "Filtros INSERT / DELETE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (FilterTableCombo.SelectedItem == null)
            {
                FilterTableCombo.ItemsSource = tables;
                FilterTableCombo.SelectedItem = tables.FirstOrDefault(t => t.IsSelected) ?? tables[0];
            }

            MainTabControl.SelectedItem = FiltersTab;
        }

        private void OnRowFilterButtonClick(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is SelectableObjectRow row) || !row.IsTable) return;

            CommitCurrentFilterToSelectedTable();
            row.IsSelected = true;
            ObjectsGrid.Items.Refresh();

            var tables = _rows.Where(r => r.IsTable).ToList();
            FilterTableCombo.ItemsSource = tables;
            FilterTableCombo.SelectedItem = row;
            MainTabControl.SelectedItem = FiltersTab;
        }

        private void OnTemplateSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingTemplateUi) return;
            if (!(TemplatesCombo.SelectedItem is ScriptingTemplate tpl)) return;

            TemplateNameBox.Text = tpl.Name;
            ApplyTemplateToUi(tpl);
            StatusText.Text = $"Plantilla '{tpl.Name}' aplicada.";
        }

        private void ApplyTemplateToUi(ScriptingTemplate tpl)
        {
            if (tpl == null) return;

            ApplyScriptingOptionsToUi(tpl.ScriptingOptions ?? new ScriptingOptions());

            if (!string.IsNullOrWhiteSpace(tpl.TargetDatabaseHint))
            {
                DatabaseNameCombo.Text = tpl.TargetDatabaseHint;
            }

            ApplyTemplateObjectsToRows(tpl);
            ObjectsGrid.Items.Refresh();

            if (FilterTableCombo.SelectedItem is SelectableObjectRow currentFilterRow)
            {
                LoadFilterIntoUi(currentFilterRow);
            }
        }

        private void ApplyTemplateObjectsToRows(ScriptingTemplate tpl)
        {
            if (tpl?.Objects == null || _rows.Count == 0) return;

            foreach (var row in _rows)
            {
                var match = tpl.Objects.FirstOrDefault(o =>
                    string.Equals(o.Schema, row.Schema, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(o.Name, row.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(o.ObjectType, row.ObjectType, StringComparison.OrdinalIgnoreCase));

                row.IsSelected = match != null;
                row.DataFilter = match?.DataFilter != null
                    ? CloneFilter(match.DataFilter)
                    : new DataFilterConfig();
            }
        }

        private void ApplyScriptingOptionsToUi(ScriptingOptions opts)
        {
            if (opts == null) return;
            OptDropCheck.IsChecked = opts.ScriptDrop;
            OptCreateCheck.IsChecked = opts.ScriptCreate;
            OptIfNotExistsCheck.IsChecked = opts.IncludeIfNotExists;
            OptUseDbCheck.IsChecked = opts.IncludeUseDatabase;
            OptIdentityInsertCheck.IsChecked = opts.IncludeIdentityInsert;
            OptIndexesCheck.IsChecked = opts.ScriptIndexes;
            OptFkCheck.IsChecked = opts.ScriptForeignKeys;
            OptTriggersCheck.IsChecked = opts.ScriptTriggers;
            DataModeCombo.SelectedIndex = Math.Max(0, Math.Min((int)opts.ScriptDataMode, DataModeCombo.Items.Count - 1));
            DeleteStyleCombo.SelectedIndex = Math.Max(0, Math.Min((int)opts.DeleteStyle, DeleteStyleCombo.Items.Count - 1));
            RowsPerBatchBox.Text = (opts.RowsPerBatch > 0 ? opts.RowsPerBatch : 1000).ToString();
        }

        private ScriptingOptions ReadScriptingOptionsFromUi()
        {
            int rowsPerBatch = 1000;
            if (int.TryParse(RowsPerBatchBox.Text?.Trim(), out int parsed) && parsed > 0)
            {
                rowsPerBatch = parsed;
            }

            return new ScriptingOptions
            {
                ScriptDrop = OptDropCheck.IsChecked == true,
                ScriptCreate = OptCreateCheck.IsChecked == true,
                IncludeIfNotExists = OptIfNotExistsCheck.IsChecked == true,
                IncludeUseDatabase = OptUseDbCheck.IsChecked == true,
                ScriptDataMode = (ScriptDataMode)Math.Max(0, DataModeCombo.SelectedIndex),
                DeleteStyle = (DeleteGenerationStyle)Math.Max(0, DeleteStyleCombo.SelectedIndex),
                IncludeIdentityInsert = OptIdentityInsertCheck.IsChecked == true,
                ScriptIndexes = OptIndexesCheck.IsChecked == true,
                ScriptForeignKeys = OptFkCheck.IsChecked == true,
                ScriptTriggers = OptTriggersCheck.IsChecked == true,
                RowsPerBatch = rowsPerBatch
            };
        }

        private void OnSaveOptionsClick(object sender, RoutedEventArgs e)
        {
            PersistCurrentOptions(silent: false);
        }

        private void PersistCurrentOptions(bool silent)
        {
            try
            {
                if (_settingsRepo == null) return;
                CommitPendingGridEdits();
                CommitCurrentFilterToSelectedTable();

                var settings = _settingsRepo.Load() ?? new EssentiaLxSettings();
                settings.LastScriptingOptions = ReadScriptingOptionsFromUi();
                settings.LastDatabaseName = GetSelectedDatabaseName();
                if (TemplatesCombo.SelectedItem is ScriptingTemplate selectedTpl)
                {
                    settings.LastTemplateId = selectedTpl.Id;
                }

                _settingsRepo.Save(settings);
                if (!silent)
                {
                    StatusText.Text = "Opciones seleccionadas guardadas correctamente.";
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("Error guardando opciones de Generar Scripts.", ex);
                if (!silent)
                {
                    MessageBox.Show(ex.Message, "Error al guardar opciones", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void OnSaveTemplateClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitPendingGridEdits();
                CommitCurrentFilterToSelectedTable();

                var tpl = BuildTemplateFromUi();
                _templateRepo.Save(tpl);
                RefreshTemplatesList(tpl.Id);
                PersistCurrentOptions(silent: true);
                StatusText.Text = $"Plantilla '{tpl.Name}' guardada ({tpl.Objects.Count} objeto(s)).";
            }
            catch (Exception ex)
            {
                _logger?.Error("Error al guardar plantilla.", ex);
                MessageBox.Show(ex.Message, "Error al guardar plantilla", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnImportTemplateClick(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog { Filter = "Plantilla JSON (*.json)|*.json" };
            if (ofd.ShowDialog() == true)
            {
                var imported = _templateRepo.Import(ofd.FileName);
                RefreshTemplatesList(imported.Id);
                StatusText.Text = $"Plantilla '{imported.Name}' importada.";
            }
        }

        private void OnExportTemplateClick(object sender, RoutedEventArgs e)
        {
            if (!(TemplatesCombo.SelectedItem is ScriptingTemplate tpl)) return;
            var sfd = new SaveFileDialog { Filter = "Plantilla JSON (*.json)|*.json", FileName = $"{tpl.Name}.json" };
            if (sfd.ShowDialog() == true)
            {
                _templateRepo.Export(tpl.Id, sfd.FileName);
                StatusText.Text = $"Plantilla '{tpl.Name}' exportada.";
            }
        }

        private void OnDeleteTemplateClick(object sender, RoutedEventArgs e)
        {
            if (!(TemplatesCombo.SelectedItem is ScriptingTemplate tpl)) return;
            _templateRepo.Delete(tpl.Id);
            TemplateNameBox.Clear();
            RefreshTemplatesList();
            StatusText.Text = $"Plantilla '{tpl.Name}' eliminada.";
        }

        private async void OnFilterTableChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingFilterUi) return;

            // Guardar cambios de la tabla anterior antes de cambiar.
            if (e.RemovedItems != null && e.RemovedItems.Count > 0 && e.RemovedItems[0] is SelectableObjectRow previousRow)
            {
                SaveUiFilterToRow(previousRow);
            }

            if (!(FilterTableCombo.SelectedItem is SelectableObjectRow row)) return;

            LoadFilterIntoUi(row);
            await LoadColumnsForTableAsync(row);
        }

        private void LoadFilterIntoUi(SelectableObjectRow row)
        {
            _isUpdatingFilterUi = true;
            try
            {
                var filter = row.DataFilter ?? new DataFilterConfig();
                EnableFilterCheck.IsChecked = filter.Enabled;
                RawSqlModeCheck.IsChecked = filter.Mode == FilterMode.RawSql;
                RawWhereTextBox.Text = filter.RawWhereClause ?? string.Empty;

                _activeConditions.Clear();
                if (filter.Conditions != null)
                {
                    foreach (var cond in filter.Conditions)
                    {
                        _activeConditions.Add(new FilterCondition
                        {
                            Column = cond.Column,
                            ColumnSqlType = cond.ColumnSqlType,
                            Operator = cond.Operator,
                            Value = cond.Value,
                            SecondaryValue = cond.SecondaryValue,
                            LogicalConnector = cond.LogicalConnector
                        });
                    }
                }

                UpdateFilterModeVisibility();
                UpdateWherePreview();
                FilterValidationText.Text = string.Empty;
            }
            finally
            {
                _isUpdatingFilterUi = false;
            }
        }

        private async Task LoadColumnsForTableAsync(SelectableObjectRow row)
        {
            try
            {
                ColumnsStatusText.Text = $"Cargando columnas de {row.FullName}...";
                var cols = await _metadataService.GetTableColumnsAsync(
                    ConnectionStringBox.Text, GetSelectedDatabaseName(), row.Schema, row.Name);

                _currentTableColumnTypes = cols.ToDictionary(c => c.Name, c => c.SqlTypeName, StringComparer.OrdinalIgnoreCase);
                ColumnNameColumn.ItemsSource = cols.Select(c => c.Name).ToList();
                ColumnsStatusText.Text = $"{cols.Count} columna(s) cargadas.";
            }
            catch (Exception ex)
            {
                _logger?.Error($"Error cargando columnas de {row.FullName}.", ex);
                _currentTableColumnTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ColumnNameColumn.ItemsSource = Array.Empty<string>();
                ColumnsStatusText.Text = "No se pudieron cargar las columnas (puedes usar Modo T-SQL libre).";
            }
        }

        private void OnRawSqlModeToggled(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingFilterUi) return;

            // Si cambiamos a modo T-SQL libre y el cuadro está vacío, prellenamos con el WHERE construido visualmente.
            if (RawSqlModeCheck.IsChecked == true && string.IsNullOrWhiteSpace(RawWhereTextBox.Text))
            {
                var temp = BuildFilterFromCurrentUi(forceMode: FilterMode.Builder, forceEnabled: true);
                string built = SafeBuildWhere(temp);
                if (!string.IsNullOrWhiteSpace(built))
                {
                    RawWhereTextBox.Text = built;
                }
            }

            UpdateFilterModeVisibility();
            UpdateWherePreview();
        }

        private void UpdateFilterModeVisibility()
        {
            bool isRaw = RawSqlModeCheck.IsChecked == true;
            VisualFilterPanel.Visibility = isRaw ? Visibility.Collapsed : Visibility.Visible;
            RawSqlPanel.Visibility = isRaw ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnAddConditionClick(object sender, RoutedEventArgs e)
        {
            if (!(FilterTableCombo.SelectedItem is SelectableObjectRow))
            {
                MessageBox.Show("Selecciona una tabla primero.", "Filtros", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string firstCol = _currentTableColumnTypes.Keys.FirstOrDefault() ?? string.Empty;
            string colType = !string.IsNullOrEmpty(firstCol) && _currentTableColumnTypes.TryGetValue(firstCol, out string t)
                ? t
                : "nvarchar";

            _activeConditions.Add(new FilterCondition
            {
                LogicalConnector = "AND",
                Column = firstCol,
                ColumnSqlType = colType,
                Operator = "=",
                Value = string.Empty,
                SecondaryValue = string.Empty
            });

            if (EnableFilterCheck.IsChecked != true)
            {
                EnableFilterCheck.IsChecked = true;
            }

            UpdateWherePreview();
        }

        private void OnRemoveConditionClick(object sender, RoutedEventArgs e)
        {
            if (ConditionsGrid.SelectedItem is FilterCondition selected)
            {
                _activeConditions.Remove(selected);
                UpdateWherePreview();
            }
        }

        private void OnConditionCellEdited(object sender, DataGridCellEditEndingEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SyncConditionColumnTypes();
                UpdateWherePreview();
            }));
        }

        private void OnFilterOptionChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingFilterUi) return;
            UpdateWherePreview();
        }

        private void OnRawWhereTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isUpdatingFilterUi) return;
            if (!string.IsNullOrWhiteSpace(RawWhereTextBox.Text) && EnableFilterCheck.IsChecked != true)
            {
                _isUpdatingFilterUi = true;
                EnableFilterCheck.IsChecked = true;
                _isUpdatingFilterUi = false;
            }
            UpdateWherePreview();
        }

        private void SyncConditionColumnTypes()
        {
            foreach (var c in _activeConditions)
            {
                if (!string.IsNullOrWhiteSpace(c.Column) &&
                    _currentTableColumnTypes.TryGetValue(c.Column, out string sqlType))
                {
                    c.ColumnSqlType = sqlType;
                }
            }
        }

        private DataFilterConfig BuildFilterFromCurrentUi(FilterMode? forceMode = null, bool? forceEnabled = null)
        {
            SyncConditionColumnTypes();
            FilterMode mode = forceMode ?? (RawSqlModeCheck.IsChecked == true ? FilterMode.RawSql : FilterMode.Builder);
            return new DataFilterConfig
            {
                Enabled = forceEnabled ?? (EnableFilterCheck.IsChecked == true),
                Mode = mode,
                RawWhereClause = RawWhereTextBox.Text ?? string.Empty,
                Conditions = _activeConditions.Select(c => new FilterCondition
                {
                    Column = c.Column,
                    ColumnSqlType = c.ColumnSqlType,
                    Operator = c.Operator,
                    Value = c.Value,
                    SecondaryValue = c.SecondaryValue,
                    LogicalConnector = c.LogicalConnector
                }).ToList()
            };
        }

        private void UpdateWherePreview()
        {
            var cfg = BuildFilterFromCurrentUi();
            WherePreviewBox.Text = SafeBuildWhere(cfg);
        }

        private static string SafeBuildWhere(DataFilterConfig cfg)
        {
            try
            {
                return WhereClauseBuilder.Build(cfg);
            }
            catch (Exception ex)
            {
                return $"/* Error: {ex.Message} */";
            }
        }

        private void SaveUiFilterToRow(SelectableObjectRow row)
        {
            if (row == null) return;
            CommitPendingGridEdits();
            row.DataFilter = BuildFilterFromCurrentUi();
        }

        private void CommitCurrentFilterToSelectedTable()
        {
            if (FilterTableCombo.SelectedItem is SelectableObjectRow row)
            {
                SaveUiFilterToRow(row);
            }
        }

        private void CommitPendingGridEdits()
        {
            ObjectsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ObjectsGrid.CommitEdit(DataGridEditingUnit.Row, true);
            ConditionsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ConditionsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private void OnApplyFilterToTableClick(object sender, RoutedEventArgs e)
        {
            if (!(FilterTableCombo.SelectedItem is SelectableObjectRow row)) return;
            SaveUiFilterToRow(row);
            UpdateWherePreview();
            ObjectsGrid.Items.Refresh();
            StatusText.Text = string.IsNullOrWhiteSpace(row.WherePreview)
                ? $"Filtro desactivado en {row.FullName}."
                : $"Filtro aplicado a {row.FullName}: {row.WherePreview}";
        }

        private void OnClearFilterClick(object sender, RoutedEventArgs e)
        {
            if (!(FilterTableCombo.SelectedItem is SelectableObjectRow row)) return;
            _isUpdatingFilterUi = true;
            try
            {
                EnableFilterCheck.IsChecked = false;
                RawWhereTextBox.Clear();
                _activeConditions.Clear();
                row.DataFilter = new DataFilterConfig();
                WherePreviewBox.Clear();
                FilterValidationText.Text = string.Empty;
            }
            finally
            {
                _isUpdatingFilterUi = false;
            }
            ObjectsGrid.Items.Refresh();
            StatusText.Text = $"Filtro limpiado en {row.FullName}.";
        }

        private async void OnValidateAndCountClick(object sender, RoutedEventArgs e)
        {
            if (!(FilterTableCombo.SelectedItem is SelectableObjectRow row)) return;
            OnApplyFilterToTableClick(sender, e);

            var settings = _settingsRepo?.Load() ?? new EssentiaLxSettings();
            var res = await _metadataService.ValidateAndCountFilterAsync(
                ConnectionStringBox.Text,
                GetSelectedDatabaseName(),
                row.Schema,
                row.Name,
                row.DataFilter,
                useNoLock: settings.UseNoLockForFilterCount,
                timeoutSeconds: settings.FilterCountTimeoutSeconds);

            FilterValidationText.Text = res.IsValid
                ? $"Válido: {res.MatchingRowCount:N0} registro(s) coinciden."
                : $"Error: {res.ErrorMessage}";
        }

        private async void OnGenerateScriptClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitPendingGridEdits();
                CommitCurrentFilterToSelectedTable();
                PersistCurrentOptions(silent: true);

                StatusText.Text = "Generando script...";
                var tpl = BuildTemplateFromUi();
                if (tpl.Objects.Count == 0)
                {
                    MessageBox.Show("Selecciona al menos un objeto en la pestaña '1. Conexión y Objetos'.",
                        "Generar Script", MessageBoxButton.OK, MessageBoxImage.Information);
                    StatusText.Text = "No hay objetos seleccionados.";
                    return;
                }

                var orchestrator = new ScriptGenerationOrchestrator(
                    _metadataService,
                    new SmoDdlScriptGenerator(),
                    new FilteredDmlScriptGenerator(_metadataService));

                var result = await orchestrator.GenerateAsync(ConnectionStringBox.Text, GetSelectedDatabaseName(), tpl);
                ScriptOutputBox.Text = result.GeneratedScript;
                MainTabControl.SelectedIndex = 2;

                StatusText.Text = result.MissingObjects.Count > 0
                    ? $"Generado con {result.MissingObjects.Count} objeto(s) faltante(s)."
                    : "Script generado correctamente.";
            }
            catch (Exception ex)
            {
                _logger.Error("Error generando script.", ex);
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private ScriptingTemplate BuildTemplateFromUi()
        {
            var existing = TemplatesCombo.SelectedItem as ScriptingTemplate;
            string dbName = GetSelectedDatabaseName();
            string typedName = (TemplateNameBox.Text ?? string.Empty).Trim();

            bool sameNameAsExisting = existing != null &&
                (string.IsNullOrWhiteSpace(typedName) ||
                 string.Equals(typedName, existing.Name, StringComparison.OrdinalIgnoreCase));

            string finalId = sameNameAsExisting ? existing.Id : Guid.NewGuid().ToString("N");
            string finalName = !string.IsNullOrWhiteSpace(typedName)
                ? typedName
                : (existing?.Name ?? $"Plantilla_{dbName}_{DateTime.Now:yyyyMMdd_HHmm}");

            return new ScriptingTemplate
            {
                Id = finalId,
                Name = finalName,
                TargetDatabaseHint = dbName,
                ScriptingOptions = ReadScriptingOptionsFromUi(),
                Objects = _rows.Where(r => r.IsSelected).Select(r => new ScriptObjectSelection
                {
                    Schema = r.Schema,
                    Name = r.Name,
                    ObjectType = r.ObjectType,
                    DataFilter = CloneFilter(r.DataFilter)
                }).ToList()
            };
        }

        private static DataFilterConfig CloneFilter(DataFilterConfig source)
        {
            if (source == null) return new DataFilterConfig();
            return new DataFilterConfig
            {
                Enabled = source.Enabled,
                Mode = source.Mode,
                RawWhereClause = source.RawWhereClause ?? string.Empty,
                Conditions = source.Conditions?.Select(c => new FilterCondition
                {
                    Column = c.Column,
                    ColumnSqlType = c.ColumnSqlType,
                    Operator = c.Operator,
                    Value = c.Value,
                    SecondaryValue = c.SecondaryValue,
                    LogicalConnector = c.LogicalConnector
                }).ToList() ?? new List<FilterCondition>()
            };
        }
    }
}
