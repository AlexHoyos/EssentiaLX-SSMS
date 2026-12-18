using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EssentiaLX.Core.Storage;

namespace EssentiaLX.Workspaces.ObjectExplorer
{
    public sealed class ObjectExplorerSearchItem
    {
        public string DisplayText { get; set; }
        public string DedupKey { get; set; }
        public TreeNode TreeNode { get; set; }
        public NativeDatabaseObjectInfo DatabaseObject { get; set; }
        public string SqlScriptFilePath { get; set; }

        public override string ToString() => DisplayText ?? string.Empty;
    }

    /// <summary>
    /// Barra de búsqueda integrada en la parte superior del Object Explorer de SSMS.
    /// Filtra instantáneamente los nodos ya cargados/desglosados en el árbol (incluyendo Zonas de trabajo)
    /// y consulta de forma asíncrona objetos en el servidor aunque aún no hayan sido desglosados.
    /// </summary>
    internal sealed class ObjectExplorerSearchController : IDisposable
    {
        private const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private readonly TreeView _tree;
        private readonly FileLogger _logger;
        private readonly Func<string> _getActiveServerKey;
        private readonly Func<TreeNode, NativeDatabaseObjectInfo> _resolveNativeObject;
        private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> _searchServerObjects;
        private readonly Action<NativeDatabaseObjectInfo> _locateNativeObject;
        private readonly Action<string> _openSqlScript;
        private readonly Action<NativeDatabaseObjectInfo, NativeScriptMode> _includeObjectAsScript;
        private readonly Action<NativeDatabaseObjectInfo> _addNativeObjectReference;

        private Panel _searchBarPanel;
        private TextBox _searchTextBox;
        private Button _clearButton;
        private Panel _resultsPanel;
        private Label _statusLabel;
        private ListBox _resultsList;
        private System.Windows.Forms.Timer _debounceTimer;
        private CancellationTokenSource _searchCts;
        private bool _attached;
        private bool _hostedInsideTree;
        private bool _isAdjustingLayout;

        public ObjectExplorerSearchController(
            TreeView tree,
            FileLogger logger,
            Func<string> getActiveServerKey,
            Func<TreeNode, NativeDatabaseObjectInfo> resolveNativeObject,
            Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> searchServerObjects,
            Action<NativeDatabaseObjectInfo> locateNativeObject,
            Action<string> openSqlScript,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> includeObjectAsScript,
            Action<NativeDatabaseObjectInfo> addNativeObjectReference)
        {
            _tree = tree;
            _logger = logger;
            _getActiveServerKey = getActiveServerKey;
            _resolveNativeObject = resolveNativeObject;
            _searchServerObjects = searchServerObjects;
            _locateNativeObject = locateNativeObject;
            _openSqlScript = openSqlScript;
            _includeObjectAsScript = includeObjectAsScript;
            _addNativeObjectReference = addNativeObjectReference;
        }

        public void Attach()
        {
            if (_attached || _tree == null || _tree.IsDisposed) return;

            try
            {
                // En SSMS, ObjectExplorerControl hereda directamente de TreeView y su Parent WinForms es null
                // porque el ToolWindowPane aloja su HWND directamente. En ese caso alojamos la barra dentro de _tree.Controls
                // acoplada en la parte inferior para que sea siempre visible sin tapar los nodos superiores.
                _hostedInsideTree = _tree.Parent == null;
                Control host = _hostedInsideTree ? (Control)_tree : _tree.Parent;

                _searchBarPanel = new Panel
                {
                    Dock = _hostedInsideTree ? DockStyle.Bottom : DockStyle.Top,
                    Height = 28,
                    Padding = new Padding(4, 3, 4, 3),
                    Visible = true
                };

                _clearButton = new Button
                {
                    Text = "✕",
                    Dock = DockStyle.Right,
                    Width = 24,
                    FlatStyle = FlatStyle.Flat,
                    TabStop = false,
                    Cursor = Cursors.Hand
                };
                _clearButton.FlatAppearance.BorderSize = 0;
                _clearButton.Click += (_, __) => ClearSearch(focusTree: true);

                _searchTextBox = new TextBox
                {
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.FixedSingle
                };
                _searchTextBox.HandleCreated += (_, __) =>
                {
                    try
                    {
                        SendMessage(_searchTextBox.Handle, EM_SETCUEBANNER, (IntPtr)1, "Buscar objetos en el servidor...");
                    }
                    catch
                    {
                        // Ignorar si la plataforma no soporta cue banner.
                    }
                };
                _searchTextBox.TextChanged += OnSearchTextChanged;
                _searchTextBox.KeyDown += OnSearchTextBoxKeyDown;

                _searchBarPanel.Controls.Add(_searchTextBox);
                _searchBarPanel.Controls.Add(_clearButton);

                _resultsPanel = new Panel
                {
                    Visible = false,
                    BorderStyle = BorderStyle.None
                };

                _statusLabel = new Label
                {
                    Dock = DockStyle.Top,
                    Height = 20,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(6, 0, 4, 0)
                };

                _resultsList = new ListBox
                {
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.None,
                    IntegralHeight = false
                };
                _resultsList.DoubleClick += OnResultsListDoubleClick;
                _resultsList.KeyDown += OnResultsListKeyDown;
                _resultsList.MouseUp += OnResultsListMouseUp;

                _resultsPanel.Controls.Add(_resultsList);
                _resultsPanel.Controls.Add(_statusLabel);

                host.Controls.Add(_searchBarPanel);
                host.Controls.Add(_resultsPanel);

                if (_hostedInsideTree)
                {
                    _searchBarPanel.Dock = DockStyle.None;
                    _searchBarPanel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
                    _searchBarPanel.BringToFront();
                    _resultsPanel.BringToFront();
                }
                else
                {
                    int treeIdx = host.Controls.GetChildIndex(_tree, false);
                    if (treeIdx >= 0 && _tree.Dock == DockStyle.Fill)
                    {
                        host.Controls.SetChildIndex(_searchBarPanel, Math.Min(host.Controls.Count - 1, treeIdx + 1));
                    }
                    else
                    {
                        _searchBarPanel.BringToFront();
                    }
                    _resultsPanel.BringToFront();
                    host.Layout += OnHostLayout;
                }

                _tree.Resize += OnTreeLayoutChanged;
                _tree.LocationChanged += OnTreeLayoutChanged;

                _debounceTimer = new System.Windows.Forms.Timer { Interval = 260 };
                _debounceTimer.Tick += OnDebounceTimerTick;

                _attached = true;
                ApplyTheme();

                if (host.IsHandleCreated)
                {
                    host.BeginInvoke(new Action(EnsureSearchBarVisible));
                }
                else
                {
                    EnsureSearchBarVisible();
                }

                _logger?.Info($"Barra de búsqueda adjuntada en {host.GetType().Name} (HostedInsideTree={_hostedInsideTree}, Tree={_tree.GetType().Name}, Size={_tree.ClientSize}).");
            }
            catch (Exception ex)
            {
                _logger?.Error("No se pudo adjuntar la barra de búsqueda al Object Explorer.", ex);
            }
        }

        private void OnHostLayout(object sender, LayoutEventArgs e)
        {
            EnsureSearchBarVisible();
        }

        private void EnsureSearchBarVisible()
        {
            if (!_attached || _isAdjustingLayout || _tree == null || _tree.IsDisposed || _searchBarPanel == null || _searchBarPanel.IsDisposed)
            {
                return;
            }

            _isAdjustingLayout = true;
            try
            {
                int barHeight = 28;

                if (_hostedInsideTree)
                {
                    int w = Math.Max(80, _tree.ClientSize.Width);
                    int h = Math.Max(barHeight, _tree.ClientSize.Height);
                    _searchBarPanel.SetBounds(0, h - barHeight, w, barHeight);
                    _searchBarPanel.Visible = true;
                    _searchBarPanel.BringToFront();
                }
                else
                {
                    bool overlapped = _searchBarPanel.Height <= 0
                        || _searchBarPanel.Width <= 0
                        || _tree.Bounds.IntersectsWith(_searchBarPanel.Bounds);

                    if (overlapped)
                    {
                        int barTop = Math.Max(0, _tree.Top);
                        int barLeft = Math.Max(0, _tree.Left);
                        int barWidth = Math.Max(100, _tree.Width);

                        _searchBarPanel.Dock = DockStyle.None;
                        _searchBarPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                        _searchBarPanel.SetBounds(barLeft, barTop, barWidth, barHeight);
                        _searchBarPanel.Visible = true;
                        _searchBarPanel.BringToFront();

                        if (_tree.Height > barHeight + 40)
                        {
                            _tree.SetBounds(barLeft, barTop + barHeight, barWidth, _tree.Height - barHeight);
                        }
                    }
                    else
                    {
                        _searchBarPanel.Visible = true;
                    }
                }

                SyncResultsPanelBounds();
            }
            finally
            {
                _isAdjustingLayout = false;
            }
        }

        public void ApplyTheme()
        {
            if (!_attached || _tree == null || _tree.IsDisposed) return;

            Color treeBg = _tree.BackColor;
            bool isDark = ((0.299 * treeBg.R) + (0.587 * treeBg.G) + (0.114 * treeBg.B)) < 128.0;

            Color barBg = isDark ? Color.FromArgb(45, 45, 48) : Color.FromArgb(240, 240, 240);
            Color inputBg = isDark ? Color.FromArgb(30, 30, 30) : Color.White;
            Color fg = isDark ? Color.FromArgb(241, 241, 241) : Color.FromArgb(30, 30, 30);
            Color mutedFg = isDark ? Color.FromArgb(180, 180, 180) : Color.FromArgb(90, 90, 90);

            _searchBarPanel.BackColor = barBg;
            _searchTextBox.BackColor = inputBg;
            _searchTextBox.ForeColor = fg;
            _clearButton.BackColor = barBg;
            _clearButton.ForeColor = fg;

            _resultsPanel.BackColor = treeBg;
            _statusLabel.BackColor = barBg;
            _statusLabel.ForeColor = mutedFg;
            _resultsList.BackColor = treeBg;
            _resultsList.ForeColor = fg;
        }

        private void OnTreeLayoutChanged(object sender, EventArgs e)
        {
            EnsureSearchBarVisible();
        }

        private void SyncResultsPanelBounds()
        {
            if (_resultsPanel == null || _tree == null || _tree.IsDisposed) return;
            if (_hostedInsideTree)
            {
                int barHeight = _searchBarPanel?.Height ?? 28;
                int w = Math.Max(80, _tree.ClientSize.Width);
                int h = Math.Max(40, _tree.ClientSize.Height - barHeight);
                _resultsPanel.SetBounds(0, 0, w, h);
            }
            else
            {
                _resultsPanel.Bounds = _tree.Bounds;
            }
        }

        private void OnSearchTextChanged(object sender, EventArgs e)
        {
            string query = (_searchTextBox.Text ?? string.Empty).Trim();
            CancelPendingServerSearch();

            if (string.IsNullOrEmpty(query))
            {
                _debounceTimer.Stop();
                _resultsPanel.Visible = false;
                _resultsList.Items.Clear();
                return;
            }

            SyncResultsPanelBounds();
            _resultsPanel.Visible = true;
            _resultsPanel.BringToFront();

            // Fase 1: Filtrado instantáneo sobre los nodos ya cargados/desglosados en el árbol (incluyendo Zonas de trabajo).
            var localMatches = SearchLoadedTreeNodes(query);
            PopulateResultsList(localMatches);
            _statusLabel.Text = query.Length >= 2 && _searchServerObjects != null
                ? $"{localMatches.Count} en árbol — buscando en el servidor..."
                : $"{localMatches.Count} coincidencia(s) en el árbol.";

            if (query.Length >= 2 && _searchServerObjects != null)
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
        }

        private void OnDebounceTimerTick(object sender, EventArgs e)
        {
            _debounceTimer.Stop();
            string query = (_searchTextBox.Text ?? string.Empty).Trim();
            if (query.Length < 2 || _searchServerObjects == null) return;

            _ = RunServerSearchAsync(query);
        }

        private async Task RunServerSearchAsync(string query)
        {
            CancelPendingServerSearch();
            var cts = new CancellationTokenSource();
            _searchCts = cts;

            try
            {
                string serverKey = _getActiveServerKey?.Invoke() ?? "default";
                var serverMatches = await _searchServerObjects(serverKey, query, cts.Token);
                if (cts.IsCancellationRequested || _tree == null || _tree.IsDisposed) return;

                Action applyAction = () =>
                {
                    if (cts.IsCancellationRequested || _resultsList == null || _resultsList.IsDisposed) return;
                    string currentQuery = (_searchTextBox.Text ?? string.Empty).Trim();
                    if (!string.Equals(currentQuery, query, StringComparison.OrdinalIgnoreCase)) return;

                    var merged = SearchLoadedTreeNodes(query);
                    var seenKeys = new HashSet<string>(
                        merged.Where(m => !string.IsNullOrEmpty(m.DedupKey)).Select(m => m.DedupKey),
                        StringComparer.OrdinalIgnoreCase);

                    if (serverMatches != null)
                    {
                        foreach (var obj in serverMatches)
                        {
                            string key = BuildObjectKey(obj.Database, obj.Schema, obj.Name, obj.ObjectType);
                            if (seenKeys.Add(key))
                            {
                                merged.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = $"{obj.Schema}.{obj.Name} [{obj.Database}] ({obj.DisplayTypeEs})",
                                    DedupKey = key,
                                    DatabaseObject = obj
                                });
                            }
                        }
                    }

                    PopulateResultsList(merged);
                    _statusLabel.Text = merged.Count == 0
                        ? $"Sin resultados para '{query}'."
                        : $"{merged.Count} coincidencia(s) (árbol + servidor).";
                };

                if (_tree.InvokeRequired)
                {
                    _tree.BeginInvoke(applyAction);
                }
                else
                {
                    applyAction();
                }
            }
            catch (OperationCanceledException)
            {
                // Búsqueda cancelada por una nueva pulsación de tecla.
            }
            catch (Exception ex)
            {
                _logger?.Error("Error en búsqueda de objetos en servidor desde Object Explorer.", ex);
                if (_statusLabel != null && !_statusLabel.IsDisposed)
                {
                    Action errAction = () =>
                    {
                        _statusLabel.Text = $"{_resultsList.Items.Count} en árbol (no se pudo consultar servidor).";
                    };
                    if (_statusLabel.InvokeRequired) _statusLabel.BeginInvoke(errAction);
                    else errAction();
                }
            }
        }

        private List<ObjectExplorerSearchItem> SearchLoadedTreeNodes(string query)
        {
            var results = new List<ObjectExplorerSearchItem>();
            if (_tree == null || _tree.IsDisposed) return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (TreeNode serverNode in _tree.Nodes)
            {
                CollectMatchingNodes(serverNode, query, results, seen);
            }
            return results;
        }

        private void CollectMatchingNodes(
            TreeNode parent,
            string query,
            List<ObjectExplorerSearchItem> results,
            HashSet<string> seen)
        {
            foreach (TreeNode node in parent.Nodes)
            {
                string text = node.Text ?? string.Empty;
                if (string.Equals(text, "Cargando...", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (node.Tag is WorkspaceNodeTag wsTag)
                    {
                        if (wsTag.Kind == "SqlScript" && wsTag.Item != null)
                        {
                            string key = $"SCRIPT|{wsTag.Item.FilePath}";
                            if (seen.Add(key))
                            {
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = $"{text} (Script en Zona)",
                                    DedupKey = key,
                                    TreeNode = node,
                                    SqlScriptFilePath = wsTag.Item.FilePath
                                });
                            }
                        }
                        else if (wsTag.Kind == "DatabaseObject" && wsTag.Item != null)
                        {
                            var info = new NativeDatabaseObjectInfo
                            {
                                ServerKey = wsTag.ServerKey,
                                Database = wsTag.Item.Database,
                                Schema = wsTag.Item.Schema,
                                Name = wsTag.Item.Name,
                                ObjectType = wsTag.Item.ObjectType,
                                Urn = wsTag.Item.Urn
                            };
                            string key = BuildObjectKey(info.Database, info.Schema, info.Name, info.ObjectType);
                            if (seen.Add(key))
                            {
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = $"{text} (Zona de trabajo)",
                                    DedupKey = key,
                                    TreeNode = node,
                                    DatabaseObject = info
                                });
                            }
                        }
                        else if (wsTag.Kind == "Workspace" || wsTag.Kind == "Folder")
                        {
                            string key = $"WS|{wsTag.Kind}|{wsTag.WorkspaceId ?? wsTag.FolderId}";
                            if (seen.Add(key))
                            {
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = $"{text} ({(wsTag.Kind == "Workspace" ? "Zona de trabajo" : "Carpeta")})",
                                    DedupKey = key,
                                    TreeNode = node
                                });
                            }
                        }
                    }
                    else
                    {
                        var nativeInfo = _resolveNativeObject?.Invoke(node);
                        if (nativeInfo != null)
                        {
                            string key = BuildObjectKey(nativeInfo.Database, nativeInfo.Schema, nativeInfo.Name, nativeInfo.ObjectType);
                            if (seen.Add(key))
                            {
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = $"{nativeInfo.Schema}.{nativeInfo.Name} [{nativeInfo.Database}] ({nativeInfo.DisplayTypeEs})",
                                    DedupKey = key,
                                    TreeNode = node,
                                    DatabaseObject = nativeInfo
                                });
                            }
                        }
                        else
                        {
                            string key = $"NODE|{node.FullPath}";
                            if (seen.Add(key))
                            {
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = text,
                                    DedupKey = key,
                                    TreeNode = node
                                });
                            }
                        }
                    }
                }

                if (node.Nodes.Count > 0)
                {
                    CollectMatchingNodes(node, query, results, seen);
                }
            }
        }

        private void PopulateResultsList(List<ObjectExplorerSearchItem> items)
        {
            _resultsList.BeginUpdate();
            try
            {
                _resultsList.Items.Clear();
                foreach (var item in items)
                {
                    _resultsList.Items.Add(item);
                }
                if (_resultsList.Items.Count > 0)
                {
                    _resultsList.SelectedIndex = 0;
                }
            }
            finally
            {
                _resultsList.EndUpdate();
            }
        }

        private void OnSearchTextBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                ClearSearch(focusTree: true);
            }
            else if (e.KeyCode == Keys.Down && _resultsList.Items.Count > 0)
            {
                e.Handled = true;
                _resultsList.Focus();
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_resultsList.SelectedItem is ObjectExplorerSearchItem selected)
                {
                    ActivateSearchItem(selected);
                }
            }
        }

        private void OnResultsListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                ClearSearch(focusTree: true);
            }
            else if (e.KeyCode == Keys.Enter && _resultsList.SelectedItem is ObjectExplorerSearchItem selected)
            {
                e.Handled = true;
                ActivateSearchItem(selected);
            }
        }

        private void OnResultsListDoubleClick(object sender, EventArgs e)
        {
            if (_resultsList.SelectedItem is ObjectExplorerSearchItem selected)
            {
                ActivateSearchItem(selected);
            }
        }

        private void OnResultsListMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            int idx = _resultsList.IndexFromPoint(e.Location);
            if (idx < 0 || idx >= _resultsList.Items.Count) return;

            _resultsList.SelectedIndex = idx;
            if (!(_resultsList.Items[idx] is ObjectExplorerSearchItem item)) return;

            var menu = new ContextMenuStrip();

            if (!string.IsNullOrWhiteSpace(item.SqlScriptFilePath))
            {
                menu.Items.Add("Abrir script", null, (_, __) => _openSqlScript?.Invoke(item.SqlScriptFilePath));
            }

            if (item.TreeNode != null || item.DatabaseObject != null)
            {
                menu.Items.Add("Ubicar en Object Explorer", null, (_, __) => LocateSearchItem(item));
            }

            if (item.DatabaseObject != null)
            {
                menu.Items.Add(new ToolStripSeparator());
                var includeSubMenu = new ToolStripMenuItem($"Incluir {item.DatabaseObject.DisplayTypeEs} a la zona de trabajo como");
                if (string.Equals(item.DatabaseObject.ObjectType, "Table", StringComparison.OrdinalIgnoreCase))
                {
                    includeSubMenu.DropDownItems.Add("INSERT", null, (_, __) =>
                        _includeObjectAsScript?.Invoke(item.DatabaseObject, NativeScriptMode.Insert));
                }
                includeSubMenu.DropDownItems.Add("CREATE", null, (_, __) =>
                    _includeObjectAsScript?.Invoke(item.DatabaseObject, NativeScriptMode.Create));
                includeSubMenu.DropDownItems.Add("ALTER OR CREATE", null, (_, __) =>
                    _includeObjectAsScript?.Invoke(item.DatabaseObject, NativeScriptMode.AlterOrCreate));
                menu.Items.Add(includeSubMenu);

                if (_addNativeObjectReference != null)
                {
                    menu.Items.Add($"Agregar {item.DatabaseObject.DisplayTypeEs} a zona de trabajo...", null, (_, __) =>
                        _addNativeObjectReference(item.DatabaseObject));
                }
            }

            if (menu.Items.Count > 0)
            {
                menu.Show(_resultsList, e.Location);
            }
        }

        private void ActivateSearchItem(ObjectExplorerSearchItem item)
        {
            if (item == null) return;

            if (!string.IsNullOrWhiteSpace(item.SqlScriptFilePath))
            {
                _openSqlScript?.Invoke(item.SqlScriptFilePath);
                return;
            }

            LocateSearchItem(item);
        }

        private void LocateSearchItem(ObjectExplorerSearchItem item)
        {
            if (item == null) return;
            _resultsPanel.Visible = false;

            if (item.TreeNode != null && item.TreeNode.TreeView == _tree)
            {
                TreeNode cur = item.TreeNode.Parent;
                while (cur != null)
                {
                    if (!cur.IsExpanded) cur.Expand();
                    cur = cur.Parent;
                }
                _tree.SelectedNode = item.TreeNode;
                item.TreeNode.EnsureVisible();
                _tree.Focus();
                return;
            }

            if (item.DatabaseObject != null)
            {
                _locateNativeObject?.Invoke(item.DatabaseObject);
            }
        }

        private void ClearSearch(bool focusTree)
        {
            CancelPendingServerSearch();
            _debounceTimer?.Stop();
            if (_searchTextBox != null && !_searchTextBox.IsDisposed)
            {
                _searchTextBox.Clear();
            }
            if (_resultsPanel != null && !_resultsPanel.IsDisposed)
            {
                _resultsPanel.Visible = false;
            }
            if (focusTree && _tree != null && !_tree.IsDisposed)
            {
                _tree.Focus();
            }
        }

        private void CancelPendingServerSearch()
        {
            if (_searchCts != null)
            {
                try { _searchCts.Cancel(); } catch { }
                try { _searchCts.Dispose(); } catch { }
                _searchCts = null;
            }
        }

        private static string BuildObjectKey(string db, string schema, string name, string type)
        {
            return $"{db ?? string.Empty}|{type ?? string.Empty}|{schema ?? string.Empty}.{name ?? string.Empty}";
        }

        public void Dispose()
        {
            CancelPendingServerSearch();
            if (_debounceTimer != null)
            {
                _debounceTimer.Stop();
                _debounceTimer.Dispose();
                _debounceTimer = null;
            }
            if (_tree != null)
            {
                if (!_hostedInsideTree && _tree.Parent != null && !_tree.Parent.IsDisposed)
                {
                    _tree.Parent.Layout -= OnHostLayout;
                }
                _tree.Resize -= OnTreeLayoutChanged;
                _tree.LocationChanged -= OnTreeLayoutChanged;
            }
        }
    }
}
