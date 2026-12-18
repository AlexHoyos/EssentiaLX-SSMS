using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EssentiaLX.Core.Analysis;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;

namespace EssentiaLX.Vsix.UI
{
    public sealed class DiffLineViewModel
    {
        private static readonly Brush AddedBg = CreateFrozenBrush(230, 255, 236);
        private static readonly Brush AddedFg = CreateFrozenBrush(20, 95, 40);
        private static readonly Brush RemovedBg = CreateFrozenBrush(255, 235, 233);
        private static readonly Brush RemovedFg = CreateFrozenBrush(155, 28, 28);
        private static readonly Brush NeutralBg = Brushes.Transparent;
        private static readonly Brush NeutralFg = CreateFrozenBrush(35, 35, 35);

        public string OldLineLabel { get; set; }
        public string NewLineLabel { get; set; }
        public string Prefix { get; set; }
        public string Text { get; set; }
        public Brush RowBackground { get; set; }
        public Brush RowForeground { get; set; }

        public static DiffLineViewModel FromDiffLine(DiffLine line)
        {
            Brush bg = NeutralBg;
            Brush fg = NeutralFg;
            if (line.Kind == DiffLineKind.Added)
            {
                bg = AddedBg;
                fg = AddedFg;
            }
            else if (line.Kind == DiffLineKind.Removed)
            {
                bg = RemovedBg;
                fg = RemovedFg;
            }

            return new DiffLineViewModel
            {
                OldLineLabel = line.OldLineLabel,
                NewLineLabel = line.NewLineLabel,
                Prefix = line.Prefix,
                Text = line.Text,
                RowBackground = bg,
                RowForeground = fg
            };
        }

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    public partial class TrackingSessionsWindow : Window
    {
        private readonly TrackingSessionRepository _repository;
        private readonly FileLogger _logger;

        public TrackingSessionsWindow(TrackingSessionRepository repository, FileLogger logger = null, string preselectFolderName = null)
        {
            InitializeComponent();
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _logger = logger;

            LoadSessionsList(preselectFolderName);
        }

        private void LoadSessionsList(string preselectFolderName = null)
        {
            var sessions = _repository.GetAllSessions();
            SessionsCombo.ItemsSource = sessions;

            if (sessions.Count == 0)
            {
                AffectedObjectsGrid.ItemsSource = null;
                ObjectsHeaderText.Text = "Objetos afectados (0)";
                ShowEmptyDetail();
                StatusText.Text = $"No hay sesiones de seguimiento guardadas en {_repository.Paths.TrackingDirectory}";
                return;
            }

            TrackingSessionManifest target = null;
            if (!string.IsNullOrWhiteSpace(preselectFolderName))
            {
                target = sessions.FirstOrDefault(s =>
                    string.Equals(s.FolderName, preselectFolderName, StringComparison.OrdinalIgnoreCase));
            }
            SessionsCombo.SelectedItem = target ?? sessions[0];
        }

        private void OnRefreshSessionsClick(object sender, RoutedEventArgs e)
        {
            string currentFolder = (SessionsCombo.SelectedItem as TrackingSessionManifest)?.FolderName;
            LoadSessionsList(currentFolder);
        }

        private void OnOpenFolderClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var session = SessionsCombo.SelectedItem as TrackingSessionManifest;
                string dir = session != null
                    ? _repository.GetSessionFolderPath(session)
                    : _repository.Paths.TrackingDirectory;

                if (!Directory.Exists(dir))
                {
                    dir = _repository.Paths.TrackingDirectory;
                }

                Process.Start("explorer.exe", dir);
            }
            catch (Exception ex)
            {
                _logger?.Error("Error abriendo carpeta de sesión de Tracking.", ex);
                MessageBox.Show(ex.Message, "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnDeleteSessionClick(object sender, RoutedEventArgs e)
        {
            if (!(SessionsCombo.SelectedItem is TrackingSessionManifest session)) return;

            var confirm = MessageBox.Show(
                $"¿Deseas eliminar permanentemente la sesión '{session.Name}' y todos sus archivos capturados?",
                "Eliminar sesión de seguimiento",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                _repository.DeleteSession(session);
                LoadSessionsList();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error eliminando sesión de Tracking.", ex);
                MessageBox.Show(ex.Message, "EssentiaLX-SSMS", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnSessionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(SessionsCombo.SelectedItem is TrackingSessionManifest session))
            {
                AffectedObjectsGrid.ItemsSource = null;
                ObjectsHeaderText.Text = "Objetos afectados (0)";
                ShowEmptyDetail();
                return;
            }

            var objects = session.AffectedObjects ?? new List<TrackedObjectEntry>();
            AffectedObjectsGrid.ItemsSource = objects;
            ObjectsHeaderText.Text = $"Objetos afectados ({objects.Count})";
            StatusText.Text = $"Carpeta: {_repository.GetSessionFolderPath(session)}";

            if (objects.Count > 0)
            {
                AffectedObjectsGrid.SelectedIndex = 0;
            }
            else
            {
                ShowEmptyDetail();
            }
        }

        private void OnAffectedObjectSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RenderSelectedObjectDetail(resetSelectedTab: true);
        }

        private void OnDmlFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ObjectDetailContainer != null && ObjectDetailContainer.Visibility == Visibility.Visible)
            {
                RenderSelectedObjectDetail(resetSelectedTab: false);
            }
        }

        private void RenderSelectedObjectDetail(bool resetSelectedTab)
        {
            if (!(SessionsCombo.SelectedItem is TrackingSessionManifest session) ||
                !(AffectedObjectsGrid.SelectedItem is TrackedObjectEntry entry))
            {
                ShowEmptyDetail();
                return;
            }

            EmptyDetailPanel.Visibility = Visibility.Collapsed;
            ObjectDetailContainer.Visibility = Visibility.Visible;
            DetailObjectHeaderText.Text = $"{entry.DisplayTypeEs}: {entry.DisplayName}";

            bool hasQueries = entry.ObjectType == TrackedObjectType.Table
                              || (entry.ExecutedQueries != null && entry.ExecutedQueries.Count > 0)
                              || !string.IsNullOrWhiteSpace(entry.QueriesRelativeFile);

            bool hasDiff = entry.ObjectType != TrackedObjectType.Table
                           || entry.HasDdlChanges
                           || !string.IsNullOrWhiteSpace(entry.BeforeScriptRelativeFile)
                           || !string.IsNullOrWhiteSpace(entry.AfterScriptRelativeFile);

            QueriesTab.Visibility = hasQueries ? Visibility.Visible : Visibility.Collapsed;
            DiffTab.Visibility = hasDiff ? Visibility.Visible : Visibility.Collapsed;
            SideBySideTab.Visibility = hasDiff ? Visibility.Visible : Visibility.Collapsed;

            if (hasQueries)
            {
                PopulateQueriesTab(session, entry);
            }

            if (hasDiff)
            {
                PopulateDiffTabs(session, entry);
            }
            else
            {
                DiffSummaryBadge.Text = string.Empty;
            }

            if (resetSelectedTab)
            {
                if (entry.ObjectType == TrackedObjectType.Table && !hasDiff)
                {
                    DetailTabControl.SelectedItem = QueriesTab;
                }
                else if (hasDiff)
                {
                    DetailTabControl.SelectedItem = DiffTab;
                }
                else
                {
                    DetailTabControl.SelectedItem = QueriesTab;
                }
            }
        }

        private void ShowEmptyDetail()
        {
            EmptyDetailPanel.Visibility = Visibility.Visible;
            ObjectDetailContainer.Visibility = Visibility.Collapsed;
        }

        private void PopulateQueriesTab(TrackingSessionManifest session, TrackedObjectEntry entry)
        {
            string filterText = (DmlFilterCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Todas";
            var allQueries = entry.ExecutedQueries ?? new List<ExecutedTableQueryRecord>();

            IEnumerable<ExecutedTableQueryRecord> filtered = allQueries;
            if (!string.Equals(filterText, "Todas", StringComparison.OrdinalIgnoreCase))
            {
                filtered = allQueries.Where(q =>
                    string.Equals(q.Operation.ToString(), filterText, StringComparison.OrdinalIgnoreCase));
            }

            var list = filtered.ToList();
            TableQueriesHeaderText.Text = $"Queries ejecutados ({list.Count} de {allQueries.Count})";

            if (allQueries.Count == 0)
            {
                TableQueriesTextBox.Text = _repository.ReadTableQueriesFile(session, entry);
                return;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                var q = list[i];
                sb.AppendLine($"-- [{i + 1}] {q.ExecutedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {q.Operation.ToString().ToUpperInvariant()}");
                sb.AppendLine((q.SqlText ?? string.Empty).Trim());
                sb.AppendLine("GO");
                sb.AppendLine();
            }

            TableQueriesTextBox.Text = list.Count == 0
                ? $"-- No hay sentencias de tipo {filterText} registradas para {entry.DisplayName}."
                : sb.ToString().TrimEnd();
        }

        private void PopulateDiffTabs(TrackingSessionManifest session, TrackedObjectEntry entry)
        {
            string beforeSql = _repository.ReadBeforeScript(session, entry);
            string afterSql = _repository.ReadAfterScript(session, entry);

            BeforeScriptBox.Text = beforeSql;
            AfterScriptBox.Text = afterSql;

            var diffLines = TextDiffBuilder.BuildLineDiff(beforeSql, afterSql);
            int added = diffLines.Count(l => l.Kind == DiffLineKind.Added);
            int removed = diffLines.Count(l => l.Kind == DiffLineKind.Removed);

            DiffSummaryBadge.Text = added == 0 && removed == 0
                ? "Sin diferencias DDL detectadas"
                : $"+{added} agregada(s)  /  -{removed} eliminada(s)";

            DiffLinesList.ItemsSource = diffLines.Select(DiffLineViewModel.FromDiffLine).ToList();
        }
    }
}
