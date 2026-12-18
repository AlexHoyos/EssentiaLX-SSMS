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
        public string Category { get; set; }
        public string DedupKey { get; set; }
        public TreeNode TreeNode { get; set; }
        public NativeDatabaseObjectInfo DatabaseObject { get; set; }
        public string SqlScriptFilePath { get; set; }

        public override string ToString() => DisplayText ?? string.Empty;
    }

    /// <summary>
    /// Barra de búsqueda integrada en la parte superior del Object Explorer de SSMS.
    /// Filtra instantáneamente los nodos ya cargados/desglosados y consulta objetos del servidor
    /// (aunque aún no hayan sido desglosados), agrupando los resultados por categoría.
    /// </summary>
    internal sealed class ObjectExplorerSearchController : IDisposable
    {
        private const int EM_SETCUEBANNER = 0x1501;

        private const string CatTables = "Tablas";
        private const string CatStoredProcedures = "Procedimientos almacenados";
        private const string CatFunctions = "Funciones";
        private const string CatDataTypes = "Tipos de datos";
        private const string CatViews = "Vistas";
        private const string CatTriggers = "Triggers";
        private const string CatWorkspaces = "Zonas de trabajo y Scripts";
        private const string CatOther = "Otros";

        private static readonly string[] CategoryOrder =
        {
            CatTables,
            CatStoredProcedures,
            CatFunctions,
            CatDataTypes,
            CatViews,
            CatTriggers,
            CatWorkspaces,
            CatOther
        };

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr hWndFrom, IntPtr hWndTo, ref RECT lpPoints, uint cPoints);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private sealed class TreeHostSubclass : NativeWindow
        {
            private readonly ObjectExplorerSearchController _owner;

            public TreeHostSubclass(ObjectExplorerSearchController owner)
            {
                _owner = owner;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_WINDOWPOSCHANGING)
                {
                    _owner.HandleTreeWindowPosChanging(ref m);
                }
                base.WndProc(ref m);
            }
        }

        private readonly TreeView _tree;
        private readonly FileLogger _logger;
        private readonly Func<string> _getActiveServerKey;
        private readonly Func<TreeNode, NativeDatabaseObjectInfo> _resolveNativeObject;
        private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> _searchServerObjects;
        private readonly Action<NativeDatabaseObjectInfo> _locateNativeObject;
        private readonly Action<string> _openSqlScript;
        private readonly Action<NativeDatabaseObjectInfo, NativeScriptMode> _includeObjectAsScript;
        private readonly Action<NativeDatabaseObjectInfo, NativeScriptMode> _generateObjectScriptOnly;
        private readonly Action<NativeDatabaseObjectInfo> _addNativeObjectReference;

        private Panel _searchBarPanel;
        private TextBox _searchTextBox;
        private Button _clearButton;
        private ToolTip _toolTip;
        private Panel _resultsPanel;
        private Label _statusLabel;
        private TreeView _resultsTree;
        private Font _categoryFont;
        private Color _categoryTextColor = Color.CornflowerBlue;
        private Color _itemTextColor = Color.White;
        private Color _barBorderColor = Color.Gray;
        private System.Windows.Forms.Timer _debounceTimer;
        private CancellationTokenSource _searchCts;
        private bool _attached;
        private bool _hostedInNativeParent;
        private bool _hostedInsideTree;
        private bool _isAdjustingLayout;
        private IntPtr _nativeParentHwnd = IntPtr.Zero;
        private TreeHostSubclass _treeSubclass;
        private int _expectedTreeLeft = int.MinValue;
        private int _expectedTreeTop = int.MinValue;
        private int _expectedTreeWidth = int.MinValue;
        private int _expectedTreeHeight = int.MinValue;

        public ObjectExplorerSearchController(
            TreeView tree,
            FileLogger logger,
            Func<string> getActiveServerKey,
            Func<TreeNode, NativeDatabaseObjectInfo> resolveNativeObject,
            Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> searchServerObjects,
            Action<NativeDatabaseObjectInfo> locateNativeObject,
            Action<string> openSqlScript,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> includeObjectAsScript,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> generateObjectScriptOnly,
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
            _generateObjectScriptOnly = generateObjectScriptOnly;
            _addNativeObjectReference = addNativeObjectReference;
        }

        public void Attach()
        {
            if (_attached || _tree == null || _tree.IsDisposed) return;

            try
            {
                _hostedInsideTree = _tree.Parent == null;
                _hostedInNativeParent = false;
                Control host = _hostedInsideTree ? (Control)_tree : _tree.Parent;

                _toolTip = new ToolTip();

                _searchBarPanel = new Panel
                {
                    Dock = DockStyle.None,
                    Height = 38,
                    Padding = new Padding(6, 6, 6, 7),
                    Visible = true
                };
                _searchBarPanel.Paint += OnSearchBarPanelPaint;

                _clearButton = new Button
                {
                    Text = "✕",
                    Dock = DockStyle.Right,
                    Width = 26,
                    Height = 26,
                    FlatStyle = FlatStyle.Flat,
                    TabStop = false,
                    Cursor = Cursors.Hand
                };
                _clearButton.FlatAppearance.BorderSize = 0;
                _clearButton.Click += (_, __) => ClearSearch(focusTree: true);
                _toolTip.SetToolTip(_clearButton, "Limpiar búsqueda (Esc)");

                _searchTextBox = new TextBox
                {
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                    Height = 26
                };
                _searchTextBox.HandleCreated += (_, __) =>
                {
                    try
                    {
                        SendMessage(_searchTextBox.Handle, EM_SETCUEBANNER, (IntPtr)1, "Buscar tablas, SPs, funciones, tipos...");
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

                _resultsTree = new TreeView
                {
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.None,
                    FullRowSelect = true,
                    HideSelection = false,
                    ShowLines = true,
                    ShowPlusMinus = true,
                    ShowRootLines = true
                };
                _resultsTree.NodeMouseDoubleClick += OnResultsTreeDoubleClick;
                _resultsTree.MouseUp += OnResultsTreeMouseUp;
                _resultsTree.KeyDown += OnResultsTreeKeyDown;

                _resultsPanel.Controls.Add(_resultsTree);
                _resultsPanel.Controls.Add(_statusLabel);

                if (_hostedInsideTree && _tree.IsHandleCreated)
                {
                    _nativeParentHwnd = GetParent(_tree.Handle);
                }

                if (_hostedInsideTree && _nativeParentHwnd != IntPtr.Zero)
                {
                    // Alojamos la barra y el panel de resultados como hermanos Win32 de _tree dentro del contenedor nativo del ToolWindowPane
                    // y desplazamos _tree hacia abajo mediante WM_WINDOWPOSCHANGING para que la barra sea un bloque real sin cubrir elementos.
                    _hostedInNativeParent = true;
                    _hostedInsideTree = false;

                    _searchBarPanel.CreateControl();
                    _resultsPanel.CreateControl();
                    SetParent(_searchBarPanel.Handle, _nativeParentHwnd);
                    SetParent(_resultsPanel.Handle, _nativeParentHwnd);

                    _treeSubclass = new TreeHostSubclass(this);
                    _treeSubclass.AssignHandle(_tree.Handle);
                }
                else
                {
                    host.Controls.Add(_searchBarPanel);
                    host.Controls.Add(_resultsPanel);

                    if (_hostedInsideTree)
                    {
                        _searchBarPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                        _searchBarPanel.BringToFront();
                        _resultsPanel.BringToFront();
                    }
                    else
                    {
                        _searchBarPanel.Dock = DockStyle.Top;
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
                }

                _tree.Resize += OnTreeLayoutChanged;
                _tree.LocationChanged += OnTreeLayoutChanged;

                _debounceTimer = new System.Windows.Forms.Timer { Interval = 260 };
                _debounceTimer.Tick += OnDebounceTimerTick;

                _attached = true;
                ApplyTheme();

                if (_tree.IsHandleCreated)
                {
                    _tree.BeginInvoke(new Action(EnsureSearchBarVisible));
                }
                else
                {
                    EnsureSearchBarVisible();
                }

                _logger?.Info($"Barra de búsqueda adjuntada en bloque superior (NativeParent={_hostedInNativeParent}, InsideTree={_hostedInsideTree}).");
            }
            catch (Exception ex)
            {
                _logger?.Error("No se pudo adjuntar la barra de búsqueda al Object Explorer.", ex);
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

            _itemTextColor = fg;
            _categoryTextColor = isDark ? Color.FromArgb(120, 185, 255) : Color.FromArgb(0, 90, 165);
            _barBorderColor = isDark ? Color.FromArgb(70, 70, 74) : Color.FromArgb(204, 204, 204);

            _searchBarPanel.BackColor = barBg;
            _searchBarPanel.Invalidate();
            _searchTextBox.BackColor = inputBg;
            _searchTextBox.ForeColor = fg;
            _clearButton.BackColor = barBg;
            _clearButton.ForeColor = fg;

            _resultsPanel.BackColor = treeBg;
            _statusLabel.BackColor = barBg;
            _statusLabel.ForeColor = mutedFg;
            _resultsTree.BackColor = treeBg;
            _resultsTree.ForeColor = fg;

            _categoryFont?.Dispose();
            _categoryFont = new Font(_resultsTree.Font, FontStyle.Bold);

            foreach (TreeNode catNode in _resultsTree.Nodes)
            {
                catNode.ForeColor = _categoryTextColor;
                catNode.NodeFont = _categoryFont;
                foreach (TreeNode child in catNode.Nodes)
                {
                    child.ForeColor = _itemTextColor;
                }
            }
        }

        private void OnHostLayout(object sender, LayoutEventArgs e)
        {
            EnsureSearchBarVisible();
        }

        private void OnTreeLayoutChanged(object sender, EventArgs e)
        {
            EnsureSearchBarVisible();
        }

        private void OnSearchBarPanelPaint(object sender, PaintEventArgs e)
        {
            if (_searchBarPanel == null) return;
            using (var pen = new Pen(_barBorderColor, 1f))
            {
                int y = _searchBarPanel.ClientSize.Height - 1;
                e.Graphics.DrawLine(pen, 0, y, _searchBarPanel.ClientSize.Width, y);
            }
        }

        private int GetPreferredSearchBarHeight()
        {
            int tbHeight = _searchTextBox != null ? _searchTextBox.PreferredHeight : 22;
            return Math.Max(38, tbHeight + 14);
        }

        private void HandleTreeWindowPosChanging(ref Message m)
        {
            if (!_hostedInNativeParent || _isAdjustingLayout || _nativeParentHwnd == IntPtr.Zero) return;

            var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            bool noMove = (wp.flags & SWP_NOMOVE) != 0;
            bool noSize = (wp.flags & SWP_NOSIZE) != 0;
            if (noMove && noSize) return;

            if (!noMove && !noSize &&
                wp.x == _expectedTreeLeft &&
                wp.y == _expectedTreeTop &&
                wp.cx == _expectedTreeWidth &&
                wp.cy == _expectedTreeHeight)
            {
                return;
            }

            int barHeight = GetPreferredSearchBarHeight();
            int baseLeft = noMove ? (_expectedTreeLeft == int.MinValue ? 0 : _expectedTreeLeft) : wp.x;
            int baseTop = noMove ? (_expectedTreeTop == int.MinValue ? 0 : Math.Max(0, _expectedTreeTop - barHeight)) : wp.y;
            int baseWidth = noSize ? (_expectedTreeWidth == int.MinValue ? _tree.Width : _expectedTreeWidth) : wp.cx;
            int baseHeight = noSize ? (_expectedTreeHeight == int.MinValue ? _tree.Height : _expectedTreeHeight + barHeight) : wp.cy;

            if (baseWidth <= 20 || baseHeight <= barHeight + 20) return;

            int newTreeTop = baseTop + barHeight;
            int newTreeHeight = baseHeight - barHeight;

            _expectedTreeLeft = baseLeft;
            _expectedTreeTop = newTreeTop;
            _expectedTreeWidth = baseWidth;
            _expectedTreeHeight = newTreeHeight;

            wp.x = baseLeft;
            wp.y = newTreeTop;
            wp.cx = baseWidth;
            wp.cy = newTreeHeight;
            wp.flags &= ~(SWP_NOMOVE | SWP_NOSIZE);
            Marshal.StructureToPtr(wp, m.LParam, false);

            PositionNativeSiblingPanels(baseLeft, baseTop, baseWidth, barHeight, newTreeHeight);
        }

        private void PositionNativeSiblingPanels(int left, int top, int width, int barHeight, int treeHeight)
        {
            if (_searchBarPanel != null && !_searchBarPanel.IsDisposed && _searchBarPanel.IsHandleCreated)
            {
                SetWindowPos(_searchBarPanel.Handle, IntPtr.Zero, left, top, width, barHeight, SWP_NOACTIVATE);
                _searchBarPanel.Visible = true;
            }

            if (_resultsPanel != null && !_resultsPanel.IsDisposed && _resultsPanel.IsHandleCreated)
            {
                SetWindowPos(_resultsPanel.Handle, IntPtr.Zero, left, top + barHeight, width, Math.Max(40, treeHeight), SWP_NOACTIVATE);
            }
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
                int barHeight = GetPreferredSearchBarHeight();

                if (_hostedInNativeParent && _nativeParentHwnd != IntPtr.Zero && _tree.IsHandleCreated)
                {
                    if (GetWindowRect(_tree.Handle, out RECT rc))
                    {
                        MapWindowPoints(IntPtr.Zero, _nativeParentHwnd, ref rc, 2);
                        int curW = rc.Right - rc.Left;
                        int curH = rc.Bottom - rc.Top;

                        bool alreadyShifted = rc.Left == _expectedTreeLeft && rc.Top == _expectedTreeTop && curW == _expectedTreeWidth && curH == _expectedTreeHeight;
                        if (!alreadyShifted && curW > 20 && curH > barHeight + 20)
                        {
                            int baseLeft = rc.Left;
                            int baseTop = rc.Top;
                            int newTreeTop = baseTop + barHeight;
                            int newTreeHeight = curH - barHeight;

                            _expectedTreeLeft = baseLeft;
                            _expectedTreeTop = newTreeTop;
                            _expectedTreeWidth = curW;
                            _expectedTreeHeight = newTreeHeight;

                            PositionNativeSiblingPanels(baseLeft, baseTop, curW, barHeight, newTreeHeight);
                            SetWindowPos(_tree.Handle, IntPtr.Zero, baseLeft, newTreeTop, curW, newTreeHeight, SWP_NOZORDER | SWP_NOACTIVATE);
                        }
                    }
                    return;
                }

                if (_hostedInsideTree)
                {
                    int w = Math.Max(80, _tree.ClientSize.Width);
                    _searchBarPanel.SetBounds(0, 0, w, barHeight);
                    _searchBarPanel.Visible = true;
                    _searchBarPanel.BringToFront();
                }
                else
                {
                    _searchBarPanel.Height = barHeight;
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

        private void SyncResultsPanelBounds()
        {
            if (_resultsPanel == null || _tree == null || _tree.IsDisposed) return;
            if (_hostedInNativeParent)
            {
                if (_expectedTreeWidth > 0 && _expectedTreeHeight > 0 && _resultsPanel.IsHandleCreated)
                {
                    SetWindowPos(_resultsPanel.Handle, IntPtr.Zero, _expectedTreeLeft, _expectedTreeTop, _expectedTreeWidth, _expectedTreeHeight, SWP_NOACTIVATE);
                }
                return;
            }

            if (_hostedInsideTree)
            {
                int barHeight = _searchBarPanel?.Height ?? GetPreferredSearchBarHeight();
                int w = Math.Max(80, _tree.ClientSize.Width);
                int h = Math.Max(40, _tree.ClientSize.Height - barHeight);
                _resultsPanel.SetBounds(0, barHeight, w, h);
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
                _resultsTree.Nodes.Clear();
                return;
            }

            SyncResultsPanelBounds();
            _resultsPanel.Visible = true;
            _resultsPanel.BringToFront();
            _searchBarPanel.BringToFront();

            // Fase 1: Filtrado instantáneo sobre los nodos ya cargados/desglosados en el árbol.
            var localMatches = SearchLoadedTreeNodes(query);
            PopulateGroupedResults(localMatches);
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
                    if (cts.IsCancellationRequested || _resultsTree == null || _resultsTree.IsDisposed) return;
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
                                    DisplayText = $"{obj.Schema}.{obj.Name} [{obj.Database}]",
                                    Category = MapObjectTypeToCategory(obj.ObjectType),
                                    DedupKey = key,
                                    DatabaseObject = obj
                                });
                            }
                        }
                    }

                    PopulateGroupedResults(merged);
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
                // Búsqueda cancelada por nueva pulsación.
            }
            catch (Exception ex)
            {
                _logger?.Error("Error en búsqueda de objetos en servidor desde Object Explorer.", ex);
                if (_statusLabel != null && !_statusLabel.IsDisposed)
                {
                    Action errAction = () =>
                    {
                        _statusLabel.Text = "Mostrando resultados locales (no se pudo consultar servidor).";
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
                        string wsName = FindParentWorkspaceName(node);

                        if (wsTag.Kind == "SqlScript" && wsTag.Item != null)
                        {
                            string key = $"SCRIPT|{wsTag.WorkspaceId}|{wsTag.Item.FilePath}";
                            if (seen.Add(key))
                            {
                                string label = string.IsNullOrWhiteSpace(wsName) ? text : $"{text} [{wsName}]";
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = label,
                                    Category = CatWorkspaces,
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
                            string key = $"WSOBJ|{wsTag.WorkspaceId}|{info.Database}|{info.ObjectType}|{info.Schema}.{info.Name}";
                            if (seen.Add(key))
                            {
                                string label = string.IsNullOrWhiteSpace(wsName) ? text : $"{text} [{wsName}]";
                                results.Add(new ObjectExplorerSearchItem
                                {
                                    DisplayText = label,
                                    Category = CatWorkspaces,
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
                                    DisplayText = text,
                                    Category = CatWorkspaces,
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
                                    DisplayText = $"{nativeInfo.Schema}.{nativeInfo.Name} [{nativeInfo.Database}]",
                                    Category = MapObjectTypeToCategory(nativeInfo.ObjectType),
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
                                    Category = CatOther,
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

        private void PopulateGroupedResults(List<ObjectExplorerSearchItem> items)
        {
            _resultsTree.BeginUpdate();
            try
            {
                _resultsTree.Nodes.Clear();

                var grouped = items
                    .GroupBy(i => string.IsNullOrEmpty(i.Category) ? CatOther : i.Category)
                    .ToDictionary(g => g.Key, g => g.OrderBy(x => x.DisplayText, StringComparer.OrdinalIgnoreCase).ToList());

                TreeNode firstItemNode = null;

                foreach (string category in CategoryOrder)
                {
                    if (!grouped.TryGetValue(category, out var catItems) || catItems.Count == 0)
                    {
                        continue;
                    }

                    var catNode = new TreeNode($"{category} ({catItems.Count})")
                    {
                        ForeColor = _categoryTextColor,
                        NodeFont = _categoryFont
                    };

                    foreach (var item in catItems)
                    {
                        var itemNode = new TreeNode(item.DisplayText)
                        {
                            Tag = item,
                            ForeColor = _itemTextColor
                        };
                        catNode.Nodes.Add(itemNode);
                        if (firstItemNode == null) firstItemNode = itemNode;
                    }

                    _resultsTree.Nodes.Add(catNode);
                    catNode.Expand();
                }

                if (firstItemNode != null)
                {
                    _resultsTree.SelectedNode = firstItemNode;
                }
            }
            finally
            {
                _resultsTree.EndUpdate();
            }
        }

        private static string MapObjectTypeToCategory(string objectType)
        {
            switch ((objectType ?? string.Empty).ToLowerInvariant())
            {
                case "table": return CatTables;
                case "storedprocedure": return CatStoredProcedures;
                case "function": return CatFunctions;
                case "datatype":
                case "userdefineddatatype":
                case "userdefinedtabletype": return CatDataTypes;
                case "view": return CatViews;
                case "trigger": return CatTriggers;
                default: return CatOther;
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
            else if (e.KeyCode == Keys.Down && _resultsTree.Nodes.Count > 0)
            {
                e.Handled = true;
                _resultsTree.Focus();
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_resultsTree.SelectedNode?.Tag is ObjectExplorerSearchItem selected)
                {
                    ActivateSearchItem(selected);
                }
            }
        }

        private void OnResultsTreeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                ClearSearch(focusTree: true);
            }
            else if (e.KeyCode == Keys.Enter && _resultsTree.SelectedNode?.Tag is ObjectExplorerSearchItem selected)
            {
                e.Handled = true;
                ActivateSearchItem(selected);
            }
        }

        private void OnResultsTreeDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node?.Tag is ObjectExplorerSearchItem selected)
            {
                ActivateSearchItem(selected);
            }
        }

        private void OnResultsTreeMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;

            TreeNode clickedNode = _resultsTree.GetNodeAt(e.X, e.Y) ?? _resultsTree.GetNodeAt(24, e.Y);
            if (clickedNode == null) return;

            _resultsTree.SelectedNode = clickedNode;
            if (!(clickedNode.Tag is ObjectExplorerSearchItem item)) return;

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

                if (_generateObjectScriptOnly != null)
                {
                    var genOnlyMenu = new ToolStripMenuItem("Generar script como");
                    ObjectExplorerBridge.PopulateScriptModeSubMenu(genOnlyMenu, item.DatabaseObject, _generateObjectScriptOnly);
                    menu.Items.Add(genOnlyMenu);
                }

                if (_includeObjectAsScript != null)
                {
                    var includeSubMenu = new ToolStripMenuItem("Generar script y agregar a zona de trabajo como");
                    ObjectExplorerBridge.PopulateScriptModeSubMenu(includeSubMenu, item.DatabaseObject, _includeObjectAsScript);
                    menu.Items.Add(includeSubMenu);
                }

                if (_addNativeObjectReference != null)
                {
                    menu.Items.Add($"Agregar {item.DatabaseObject.DisplayTypeEs} a zona de trabajo...", null, (_, __) =>
                        _addNativeObjectReference(item.DatabaseObject));
                }
            }

            if (menu.Items.Count > 0)
            {
                ObjectExplorerBridge.ApplyThemeToContextMenu(menu, _tree?.BackColor ?? SystemColors.Window);
                menu.Show(_resultsTree, e.Location);
            }
        }

        private static string FindParentWorkspaceName(TreeNode node)
        {
            TreeNode cur = node?.Parent;
            while (cur != null)
            {
                if (cur.Tag is WorkspaceNodeTag tag && tag.Kind == "Workspace")
                {
                    return cur.Text;
                }
                cur = cur.Parent;
            }
            return null;
        }

        private void ActivateSearchItem(ObjectExplorerSearchItem item)
        {
            if (item == null) return;

            if (!string.IsNullOrWhiteSpace(item.SqlScriptFilePath))
            {
                _openSqlScript?.Invoke(item.SqlScriptFilePath);
                return;
            }

            // Doble clic sobre un objeto encontrado abre por defecto su script CREATE.
            if (item.DatabaseObject != null && _generateObjectScriptOnly != null)
            {
                _generateObjectScriptOnly(item.DatabaseObject, NativeScriptMode.Create);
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
            if (_treeSubclass != null)
            {
                _treeSubclass.ReleaseHandle();
                _treeSubclass = null;
            }
            if (_debounceTimer != null)
            {
                _debounceTimer.Stop();
                _debounceTimer.Dispose();
                _debounceTimer = null;
            }
            _categoryFont?.Dispose();
            _toolTip?.Dispose();
            if (_tree != null)
            {
                if (!_hostedInsideTree && !_hostedInNativeParent && _tree.Parent != null && !_tree.Parent.IsDisposed)
                {
                    _tree.Parent.Layout -= OnHostLayout;
                }
                _tree.Resize -= OnTreeLayoutChanged;
                _tree.LocationChanged -= OnTreeLayoutChanged;
            }
            if (_hostedInNativeParent)
            {
                _searchBarPanel?.Dispose();
                _resultsPanel?.Dispose();
            }
        }
    }
}
