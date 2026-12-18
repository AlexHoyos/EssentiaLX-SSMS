using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EssentiaLX.Core.Storage;
using EssentiaLX.Workspaces.Services;

namespace EssentiaLX.Workspaces.ObjectExplorer
{
    public enum NativeScriptMode
    {
        Insert,
        Update,
        Create,
        AlterOrCreate,
        Drop,
        DropAndCreate
    }

    public sealed class NativeDatabaseObjectInfo
    {
        public string ServerKey { get; set; }
        public string Database { get; set; }
        public string Schema { get; set; }
        public string Name { get; set; }
        public string ObjectType { get; set; }
        public string Urn { get; set; }

        public string DisplayTypeEs
        {
            get
            {
                switch ((ObjectType ?? string.Empty).ToLowerInvariant())
                {
                    case "table": return "Tabla";
                    case "view": return "Vista";
                    case "storedprocedure": return "Procedimiento";
                    case "function": return "Función";
                    case "trigger": return "Trigger";
                    case "datatype":
                    case "userdefineddatatype":
                    case "userdefinedtabletype": return "Tipo de dato";
                    default: return "Objeto";
                }
            }
        }
    }

    /// <summary>
    /// Puente de integración con el Object Explorer de SSMS para inyectar la carpeta
    /// "Zonas de trabajo", delegar subnodos/menús nativos por URN y manejar acciones contextuales.
    /// </summary>
    public sealed class ObjectExplorerBridge : IDisposable
    {
        private const string FolderIconKey = "EssentiaLX_Folder";
        private const string ObjectIconKey = "EssentiaLX_DatabaseObject";
        private const string ScriptIconKey = "EssentiaLX_SqlScript";
        private const string NativeMenuItemTag = "EssentiaLX_NativeMenu";

        private static readonly Regex UrnDatabaseRegex = new Regex(
            @"Database\[@Name='(?<db>(?:''|[^'])+)'\]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UrnObjectRegex = new Regex(
            @"/(?<type>Table|View|StoredProcedure|UserDefinedFunction|Trigger|UserDefinedDataType|UserDefinedTableType)\[@Name='(?<name>(?:''|[^'])+)'(?:\s+and\s+@Schema='(?<schema>(?:''|[^'])+)')?\]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly WorkspaceManager _workspaceManager;
        private readonly FileLogger _logger;
        private readonly Action<string, string> _onRequestAddObjectDialog;
        private readonly Action<string, string> _onRequestAddScriptDialog;
        private readonly Action<string> _onOpenSqlScript;
        private readonly Action<string, string, string> _onRequestRenameWorkspace;
        private readonly Action<string, string, string, string> _onRequestRenameScript;
        private readonly Action<NativeDatabaseObjectInfo, NativeScriptMode> _onRequestIncludeObjectAsScript;
        private readonly Action<NativeDatabaseObjectInfo, NativeScriptMode> _onRequestGenerateObjectScriptOnly;
        private readonly Action<NativeDatabaseObjectInfo> _onRequestAddNativeObjectReference;
        private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> _onSearchServerObjects;
        private readonly Action<string, string> _onRequestGenerateScripts;
        private readonly HashSet<ContextMenuStrip> _hookedContextMenus = new HashSet<ContextMenuStrip>();
        private readonly HashSet<ContextMenu> _hookedLegacyContextMenus = new HashSet<ContextMenu>();
        private object _objectExplorerService;
        private TreeView _objectExplorerTree;
        private TreeNode _lastRightClickedNativeNode;
        private ObjectExplorerSearchController _searchController;
        private bool _isRefreshing;

        public ObjectExplorerBridge(
            WorkspaceManager workspaceManager,
            FileLogger logger,
            Action<string, string> onRequestAddObjectDialog,
            Action<string, string> onRequestAddScriptDialog,
            Action<string> onOpenSqlScript,
            Action<string, string, string> onRequestRenameWorkspace = null,
            Action<string, string, string, string> onRequestRenameScript = null,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> onRequestIncludeObjectAsScript = null,
            Action<NativeDatabaseObjectInfo> onRequestAddNativeObjectReference = null,
            Func<string, string, CancellationToken, Task<IReadOnlyList<NativeDatabaseObjectInfo>>> onSearchServerObjects = null,
            Action<string, string> onRequestGenerateScripts = null,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> onRequestGenerateObjectScriptOnly = null)
        {
            _workspaceManager = workspaceManager;
            _logger = logger;
            _onRequestAddObjectDialog = onRequestAddObjectDialog;
            _onRequestAddScriptDialog = onRequestAddScriptDialog;
            _onOpenSqlScript = onOpenSqlScript;
            _onRequestRenameWorkspace = onRequestRenameWorkspace;
            _onRequestRenameScript = onRequestRenameScript;
            _onRequestIncludeObjectAsScript = onRequestIncludeObjectAsScript;
            _onRequestAddNativeObjectReference = onRequestAddNativeObjectReference;
            _onSearchServerObjects = onSearchServerObjects;
            _onRequestGenerateScripts = onRequestGenerateScripts;
            _onRequestGenerateObjectScriptOnly = onRequestGenerateObjectScriptOnly;
            _workspaceManager.WorkspacesChanged += OnWorkspacesChanged;
        }

        public bool IsAttached => _objectExplorerTree != null && !_objectExplorerTree.IsDisposed;

        public void AttachToObjectExplorerService(object objectExplorerService)
        {
            if (objectExplorerService == null || IsAttached) return;
            try
            {
                _objectExplorerService = objectExplorerService;

                // Obtiene el TreeView interno del Object Explorer de SSMS de forma defensiva vía reflexión.
                var treeProp = objectExplorerService.GetType().GetProperty("Tree", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _objectExplorerTree = treeProp?.GetValue(objectExplorerService) as TreeView;
                if (_objectExplorerTree == null)
                {
                    _logger.Info($"ObjectExplorerService ({objectExplorerService.GetType().Name}) aún no expone TreeView.");
                    return;
                }

                _logger.Info($"ObjectExplorerBridge enlazado a {_objectExplorerTree.GetType().Name} (Parent={_objectExplorerTree.Parent?.GetType().Name ?? "<null>"}).");

                _objectExplorerTree.AfterExpand += OnTreeAfterExpand;
                _objectExplorerTree.NodeMouseDoubleClick += OnNodeDoubleClick;
                _objectExplorerTree.NodeMouseClick += OnNodeMouseClick;
                _objectExplorerTree.ContextMenuStripChanged += OnTreeContextMenuStripChanged;
                _objectExplorerTree.ContextMenuChanged += OnTreeLegacyContextMenuChanged;
                _objectExplorerTree.BackColorChanged += OnTreeColorsChanged;
                _objectExplorerTree.ForeColorChanged += OnTreeColorsChanged;
                AttachNativeContextMenuHook(_objectExplorerTree.ContextMenuStrip);
                AttachLegacyContextMenuHook(_objectExplorerTree.ContextMenu);

                _searchController = new ObjectExplorerSearchController(
                    _objectExplorerTree,
                    _logger,
                    GetSelectedOrFirstServerKey,
                    TryResolveNativeDatabaseObject,
                    _onSearchServerObjects,
                    LocateNativeObjectInTree,
                    _onOpenSqlScript,
                    _onRequestIncludeObjectAsScript,
                    _onRequestGenerateObjectScriptOnly,
                    _onRequestAddNativeObjectReference);
                _searchController.Attach();

                InjectWorkspacesIntoAllServerNodes();
            }
            catch (Exception ex)
            {
                _logger.Error("Error al enlazar ObjectExplorerBridge con SSMS.", ex);
            }
        }

        public string GetSelectedOrFirstServerKey()
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return "default";

            TreeNode current = _objectExplorerTree.SelectedNode;
            while (current != null && current.Parent != null)
            {
                current = current.Parent;
            }

            if (current != null && !string.IsNullOrWhiteSpace(current.Text))
            {
                return AppDataPaths.NormalizeServerKey(current.Text);
            }

            if (_objectExplorerTree.Nodes.Count > 0 && !string.IsNullOrWhiteSpace(_objectExplorerTree.Nodes[0].Text))
            {
                return AppDataPaths.NormalizeServerKey(_objectExplorerTree.Nodes[0].Text);
            }

            return "default";
        }

        public string TryGetServerConnectionString(string serverKey = null)
        {
            try
            {
                TreeNode serverNode = FindServerNode(serverKey);
                if (serverNode != null)
                {
                    string fromConn = ExtractConnectionStringFromNode(serverNode);
                    if (!string.IsNullOrWhiteSpace(fromConn))
                    {
                        return EnsureTrustServerCertificate(fromConn);
                    }

                    string parsedServer = ParseServerNameFromNodeText(serverNode.Text);
                    if (!string.IsNullOrWhiteSpace(parsedServer))
                    {
                        return $"Server={parsedServer};Database=master;Integrated Security=True;TrustServerCertificate=True;";
                    }
                }

                if (!string.IsNullOrWhiteSpace(serverKey) && !string.Equals(serverKey, "default", StringComparison.OrdinalIgnoreCase))
                {
                    string parsed = ParseServerNameFromNodeText(serverKey);
                    if (!string.IsNullOrWhiteSpace(parsed))
                    {
                        return $"Server={parsed};Database=master;Integrated Security=True;TrustServerCertificate=True;";
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error obteniendo cadena de conexión desde Object Explorer.", ex);
            }

            return "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;";
        }

        public void InjectWorkspacesIntoAllServerNodes(string targetServerKey = null, string expandWorkspaceId = null, string expandFolderId = null)
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed || _isRefreshing) return;

            _isRefreshing = true;
            _objectExplorerTree.BeginUpdate();
            try
            {
                string normalizedTarget = string.IsNullOrWhiteSpace(targetServerKey)
                    ? null
                    : AppDataPaths.NormalizeServerKey(targetServerKey);

                bool matchedAny = false;
                foreach (TreeNode serverNode in _objectExplorerTree.Nodes)
                {
                    if (normalizedTarget != null)
                    {
                        string nodeKey = AppDataPaths.NormalizeServerKey(serverNode.Text);
                        if (!string.Equals(nodeKey, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    matchedAny = true;
                    EnsureWorkspacesRootNode(serverNode, expandWorkspaceId, expandFolderId);
                }

                // Si ningún nodo coincidió exactamente con targetServerKey, refrescamos todos para no perder la actualización.
                if (!matchedAny && normalizedTarget != null)
                {
                    foreach (TreeNode serverNode in _objectExplorerTree.Nodes)
                    {
                        EnsureWorkspacesRootNode(serverNode, expandWorkspaceId, expandFolderId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error al refrescar nodos de Zonas de trabajo en Object Explorer.", ex);
            }
            finally
            {
                _objectExplorerTree.EndUpdate();
                _objectExplorerTree.Invalidate(true);
                _objectExplorerTree.Update();
                _isRefreshing = false;
            }
        }

        private void EnsureWorkspacesRootNode(TreeNode serverNode, string expandWorkspaceId = null, string expandFolderId = null)
        {
            if (serverNode == null) return;

            string serverKey = AppDataPaths.NormalizeServerKey(serverNode.Text);
            TreeNode existing = null;
            foreach (TreeNode child in serverNode.Nodes)
            {
                if (child.Tag is WorkspaceNodeTag tag && tag.Kind == "Root")
                {
                    existing = child;
                    break;
                }
            }

            bool wasRootExpanded = existing?.IsExpanded == true;
            var expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var expandedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existing != null)
            {
                CaptureExpandedState(existing, expandedFolders, expandedWorkspaces);
            }

            var store = _workspaceManager.GetStore(serverKey);
            var icons = ResolveTreeIcons(serverNode);

            TreeNode rootNode;
            if (existing != null)
            {
                // Actualizamos IN-PLACE para evitar corromper/duplicar nodos en el NavigableTreeView nativo de SSMS.
                WorkspaceTreeNodeFactory.PopulateRootChildren(existing, store, icons);
                rootNode = existing;
            }
            else
            {
                rootNode = WorkspaceTreeNodeFactory.BuildRootNode(store, icons);
                serverNode.Nodes.Insert(0, rootNode);
            }

            bool shouldExpandRoot = wasRootExpanded
                || !string.IsNullOrWhiteSpace(expandWorkspaceId)
                || !string.IsNullOrWhiteSpace(expandFolderId);

            if (shouldExpandRoot && !rootNode.IsExpanded)
            {
                rootNode.Expand();
            }

            TreeNode targetNode = RestoreExpandedState(rootNode, expandedFolders, expandedWorkspaces, expandWorkspaceId, expandFolderId);
            if (targetNode != null)
            {
                EnsureAncestorsExpanded(targetNode);
                if (!targetNode.IsExpanded)
                {
                    targetNode.Expand();
                }
                targetNode.EnsureVisible();
            }
        }

        private WorkspaceTreeIcons ResolveTreeIcons(TreeNode serverNode)
        {
            var icons = new WorkspaceTreeIcons
            {
                TextColor = ResolveReadableTextColor(serverNode)
            };

            bool foundNativeFolderIcon = false;

            // Si SSMS ya pobló carpetas nativas hermanas (Bases de datos, Seguridad, etc.), reutilizamos su ícono nativo de carpeta sin alterar el ImageList de SSMS.
            foreach (TreeNode sibling in serverNode.Nodes)
            {
                if (sibling.Tag is WorkspaceNodeTag) continue;

                if (!string.IsNullOrEmpty(sibling.ImageKey))
                {
                    icons.FolderImageKey = sibling.ImageKey;
                    icons.FolderSelectedImageKey = !string.IsNullOrEmpty(sibling.SelectedImageKey)
                        ? sibling.SelectedImageKey
                        : sibling.ImageKey;
                    foundNativeFolderIcon = true;
                    break;
                }

                if (sibling.ImageIndex >= 0)
                {
                    icons.FolderImageIndex = sibling.ImageIndex;
                    icons.FolderSelectedImageIndex = sibling.SelectedImageIndex >= 0
                        ? sibling.SelectedImageIndex
                        : sibling.ImageIndex;
                    foundNativeFolderIcon = true;
                    break;
                }
            }

            // Registramos íconos propios para objetos/scripts y respaldo de carpeta si SSMS no tenía hermanos poblados.
            if (TryEnsureFallbackIconsRegistered())
            {
                if (!foundNativeFolderIcon)
                {
                    icons.FolderImageKey = FolderIconKey;
                    icons.FolderSelectedImageKey = FolderIconKey;
                }
                icons.ObjectImageKey = ObjectIconKey;
                icons.ScriptImageKey = ScriptIconKey;
            }

            return icons;
        }

        private Color ResolveReadableTextColor(TreeNode serverNode)
        {
            Color bg = _objectExplorerTree?.BackColor ?? SystemColors.Window;
            bool isDarkBg = GetLuminance(bg) < 128.0;

            // 1. Intentar tomar el ForeColor de una carpeta nativa hermana si contrasta con el fondo.
            if (serverNode != null)
            {
                foreach (TreeNode sibling in serverNode.Nodes)
                {
                    if (sibling.Tag is WorkspaceNodeTag) continue;
                    if (HasGoodContrast(sibling.ForeColor, isDarkBg))
                    {
                        return sibling.ForeColor;
                    }
                }

                if (HasGoodContrast(serverNode.ForeColor, isDarkBg))
                {
                    return serverNode.ForeColor;
                }
            }

            // 2. ForeColor del TreeView si contrasta con el fondo.
            if (_objectExplorerTree != null && HasGoodContrast(_objectExplorerTree.ForeColor, isDarkBg))
            {
                return _objectExplorerTree.ForeColor;
            }

            // 3. Respaldo de alto contraste según tema Oscuro o Claro.
            return isDarkBg ? Color.FromArgb(241, 241, 241) : Color.FromArgb(30, 30, 30);
        }

        private static bool HasGoodContrast(Color fore, bool isDarkBg)
        {
            if (fore.IsEmpty || fore.A == 0) return false;
            double luma = GetLuminance(fore);
            return isDarkBg ? luma >= 160.0 : luma <= 110.0;
        }

        private static double GetLuminance(Color c)
        {
            return (0.299 * c.R) + (0.587 * c.G) + (0.114 * c.B);
        }

        private bool TryEnsureFallbackIconsRegistered()
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return false;

            try
            {
                if (_objectExplorerTree.ImageList == null)
                {
                    _objectExplorerTree.ImageList = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };
                }

                var images = _objectExplorerTree.ImageList.Images;
                if (!images.ContainsKey(FolderIconKey))
                {
                    images.Add(FolderIconKey, CreateFolderBitmap());
                }
                if (!images.ContainsKey(ObjectIconKey))
                {
                    images.Add(ObjectIconKey, CreateDatabaseObjectBitmap());
                }
                if (!images.ContainsKey(ScriptIconKey))
                {
                    images.Add(ScriptIconKey, CreateSqlScriptBitmap());
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Bitmap CreateFolderBitmap()
        {
            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var backBrush = new SolidBrush(Color.FromArgb(220, 170, 50)))
                using (var frontBrush = new SolidBrush(Color.FromArgb(245, 200, 75)))
                using (var borderPen = new Pen(Color.FromArgb(165, 120, 25), 1f))
                {
                    // Pestaña superior de carpeta
                    g.FillRectangle(backBrush, 1, 3, 6, 3);
                    g.DrawRectangle(borderPen, 1, 3, 6, 3);

                    // Cuerpo de carpeta
                    g.FillRectangle(frontBrush, 1, 5, 13, 9);
                    g.DrawRectangle(borderPen, 1, 5, 13, 9);
                }
            }
            return bmp;
        }

        private static Bitmap CreateDatabaseObjectBitmap()
        {
            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var headerBrush = new SolidBrush(Color.FromArgb(65, 125, 195)))
                using (var bodyBrush = new SolidBrush(Color.White))
                using (var borderPen = new Pen(Color.FromArgb(55, 95, 145), 1f))
                {
                    g.FillRectangle(bodyBrush, 2, 2, 11, 11);
                    g.FillRectangle(headerBrush, 2, 2, 11, 3);
                    g.DrawRectangle(borderPen, 2, 2, 11, 11);
                    g.DrawLine(borderPen, 2, 8, 13, 8);
                    g.DrawLine(borderPen, 7, 5, 7, 13);
                }
            }
            return bmp;
        }

        private static Bitmap CreateSqlScriptBitmap()
        {
            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var pageBrush = new SolidBrush(Color.White))
                using (var borderPen = new Pen(Color.FromArgb(90, 110, 130), 1f))
                using (var linePen = new Pen(Color.FromArgb(65, 125, 195), 1f))
                {
                    g.FillRectangle(pageBrush, 3, 1, 10, 13);
                    g.DrawRectangle(borderPen, 3, 1, 10, 13);
                    g.DrawLine(linePen, 5, 5, 11, 5);
                    g.DrawLine(linePen, 5, 8, 11, 8);
                    g.DrawLine(linePen, 5, 11, 9, 11);
                }
            }
            return bmp;
        }

        private static void CaptureExpandedState(TreeNode node, HashSet<string> expandedFolders, HashSet<string> expandedWorkspaces)
        {
            foreach (TreeNode child in node.Nodes)
            {
                if (child.Tag is WorkspaceNodeTag tag)
                {
                    if (child.IsExpanded)
                    {
                        if (tag.Kind == "Folder" && !string.IsNullOrEmpty(tag.FolderId))
                        {
                            expandedFolders.Add(tag.FolderId);
                        }
                        else if (tag.Kind == "Workspace" && !string.IsNullOrEmpty(tag.WorkspaceId))
                        {
                            expandedWorkspaces.Add(tag.WorkspaceId);
                        }
                    }

                    CaptureExpandedState(child, expandedFolders, expandedWorkspaces);
                }
            }
        }

        private static TreeNode RestoreExpandedState(
            TreeNode node,
            HashSet<string> expandedFolders,
            HashSet<string> expandedWorkspaces,
            string expandWorkspaceId,
            string expandFolderId)
        {
            TreeNode foundTarget = null;

            foreach (TreeNode child in node.Nodes)
            {
                if (child.Tag is WorkspaceNodeTag tag)
                {
                    if (tag.Kind == "Folder" && !string.IsNullOrEmpty(tag.FolderId))
                    {
                        if (expandedFolders.Contains(tag.FolderId) ||
                            string.Equals(tag.FolderId, expandFolderId, StringComparison.OrdinalIgnoreCase))
                        {
                            child.Expand();
                        }
                        if (string.Equals(tag.FolderId, expandFolderId, StringComparison.OrdinalIgnoreCase) && foundTarget == null)
                        {
                            foundTarget = child;
                        }
                    }
                    else if (tag.Kind == "Workspace" && !string.IsNullOrEmpty(tag.WorkspaceId))
                    {
                        if (expandedWorkspaces.Contains(tag.WorkspaceId) ||
                            string.Equals(tag.WorkspaceId, expandWorkspaceId, StringComparison.OrdinalIgnoreCase))
                        {
                            child.Expand();
                        }
                        if (string.Equals(tag.WorkspaceId, expandWorkspaceId, StringComparison.OrdinalIgnoreCase))
                        {
                            foundTarget = child;
                        }
                    }

                    var nested = RestoreExpandedState(child, expandedFolders, expandedWorkspaces, expandWorkspaceId, expandFolderId);
                    if (nested != null)
                    {
                        foundTarget = nested;
                    }
                }
            }

            return foundTarget;
        }

        private static void EnsureAncestorsExpanded(TreeNode node)
        {
            TreeNode current = node?.Parent;
            while (current != null)
            {
                if (!current.IsExpanded)
                {
                    current.Expand();
                }
                current = current.Parent;
            }
        }

        private TreeNode FindServerNode(string serverKey)
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return null;

            if (!string.IsNullOrWhiteSpace(serverKey))
            {
                foreach (TreeNode node in _objectExplorerTree.Nodes)
                {
                    if (string.Equals(node.Text?.Trim(), serverKey.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return node;
                    }
                }
            }

            return _objectExplorerTree.Nodes.Count > 0 ? _objectExplorerTree.Nodes[0] : null;
        }

        private static string ExtractConnectionStringFromNode(TreeNode node)
        {
            if (node == null) return null;

            var connProp = node.GetType().GetProperty("Connection", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object connObj = connProp?.GetValue(node);
            if (connObj == null)
            {
                var infoProp = node.GetType().GetProperty("NodeInformation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object infoObj = infoProp?.GetValue(node);
                connObj = infoObj?.GetType().GetProperty("Connection", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(infoObj);
            }

            if (connObj == null) return null;

            var csProp = connObj.GetType().GetProperty("ConnectionString", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string cs = csProp?.GetValue(connObj) as string;
            if (!string.IsNullOrWhiteSpace(cs))
            {
                return cs;
            }

            string serverName = connObj.GetType().GetProperty("ServerName")?.GetValue(connObj) as string;
            if (string.IsNullOrWhiteSpace(serverName)) return null;

            bool useIntegrated = true;
            var intProp = connObj.GetType().GetProperty("UseIntegratedSecurity");
            if (intProp != null && intProp.GetValue(connObj) is bool b)
            {
                useIntegrated = b;
            }

            if (useIntegrated)
            {
                return $"Server={serverName};Database=master;Integrated Security=True;TrustServerCertificate=True;";
            }

            string user = connObj.GetType().GetProperty("UserName")?.GetValue(connObj) as string;
            string pwd = connObj.GetType().GetProperty("Password")?.GetValue(connObj) as string;
            return $"Server={serverName};Database=master;User ID={user};Password={pwd};TrustServerCertificate=True;";
        }

        private static string EnsureTrustServerCertificate(string connectionString)
        {
            if (connectionString.IndexOf("TrustServerCertificate", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return connectionString;
            }
            return connectionString.TrimEnd(';') + ";TrustServerCertificate=True;";
        }

        private static string ParseServerNameFromNodeText(string nodeText)
        {
            if (string.IsNullOrWhiteSpace(nodeText)) return null;
            int parenIdx = nodeText.IndexOf(" (", StringComparison.Ordinal);
            return (parenIdx > 0 ? nodeText.Substring(0, parenIdx) : nodeText).Trim();
        }

        private void OnTreeAfterExpand(object sender, TreeViewEventArgs e)
        {
            if (_isRefreshing) return;
            if (e.Node?.Parent == null)
            {
                InjectWorkspacesIntoAllServerNodes(e.Node.Text);
            }
        }

        private void OnTreeColorsChanged(object sender, EventArgs e)
        {
            _searchController?.ApplyTheme();
            if (_isRefreshing) return;
            InjectWorkspacesIntoAllServerNodes();
        }

        private void LocateNativeObjectInTree(NativeDatabaseObjectInfo obj)
        {
            if (obj == null || _objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;

            try
            {
                // 1. Intentar localizar mediante IObjectExplorerService.FindNode(urn) si está disponible.
                if (_objectExplorerService != null && !string.IsNullOrWhiteSpace(obj.Urn))
                {
                    var findMethod = _objectExplorerService.GetType().GetMethod("FindNode", new[] { typeof(string) });
                    object found = findMethod?.Invoke(_objectExplorerService, new object[] { obj.Urn });
                    if (found is TreeNode directNode)
                    {
                        SelectAndFocusNode(directNode);
                        return;
                    }
                }

                // 2. Respaldo: navegar y expandir Server -> Bases de datos -> DB -> carpeta de tipo -> objeto.
                TreeNode serverNode = FindServerNode(obj.ServerKey);
                if (serverNode == null) return;
                if (!serverNode.IsExpanded) serverNode.Expand();

                TreeNode dbsFolder = FindChildByNames(serverNode, "Databases", "Bases de datos");
                if (dbsFolder == null) return;
                if (!dbsFolder.IsExpanded) dbsFolder.Expand();

                TreeNode dbNode = FindChildByNames(dbsFolder, obj.Database);
                if (dbNode == null)
                {
                    SelectAndFocusNode(dbsFolder);
                    return;
                }
                if (!dbNode.IsExpanded) dbNode.Expand();

                TreeNode typeFolder = FindObjectTypeFolder(dbNode, obj.ObjectType);
                if (typeFolder == null)
                {
                    SelectAndFocusNode(dbNode);
                    return;
                }
                if (!typeFolder.IsExpanded) typeFolder.Expand();

                string expectedFull = $"{obj.Schema}.{obj.Name}";
                TreeNode targetObjNode = FindChildByNames(typeFolder, expectedFull, obj.Name);
                SelectAndFocusNode(targetObjNode ?? typeFolder);
            }
            catch (Exception ex)
            {
                _logger?.Error($"No se pudo ubicar el objeto '{obj.Schema}.{obj.Name}' en Object Explorer.", ex);
            }
        }

        private void SelectAndFocusNode(TreeNode node)
        {
            if (node == null || _objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;
            EnsureAncestorsExpanded(node);
            _objectExplorerTree.SelectedNode = node;
            node.EnsureVisible();
            _objectExplorerTree.Focus();
        }

        private static TreeNode FindChildByNames(TreeNode parent, params string[] names)
        {
            if (parent == null || names == null) return null;
            foreach (TreeNode child in parent.Nodes)
            {
                foreach (string name in names)
                {
                    if (!string.IsNullOrWhiteSpace(name) &&
                        string.Equals(child.Text?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return child;
                    }
                }
            }
            return null;
        }

        private static TreeNode FindObjectTypeFolder(TreeNode dbNode, string objectType)
        {
            string lower = (objectType ?? string.Empty).ToLowerInvariant();
            if (lower == "table") return FindChildByNames(dbNode, "Tables", "Tablas");
            if (lower == "view") return FindChildByNames(dbNode, "Views", "Vistas");

            TreeNode prog = FindChildByNames(dbNode, "Programmability", "Programación");
            if (prog != null)
            {
                if (!prog.IsExpanded) prog.Expand();
                if (lower == "storedprocedure") return FindChildByNames(prog, "Stored Procedures", "Procedimientos almacenados");
                if (lower == "function") return FindChildByNames(prog, "Functions", "Funciones");
                if (lower == "datatype") return FindChildByNames(prog, "Types", "Tipos");
                if (lower == "trigger") return FindChildByNames(prog, "Database Triggers", "Desencadenadores de base de datos");
            }
            return null;
        }

        private void OnTreeColorsChanged(object sender, EventArgs e)
        {
            if (_isRefreshing) return;
            InjectWorkspacesIntoAllServerNodes();
        }

        private void OnNodeDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node?.Tag is WorkspaceNodeTag tag && tag.Kind == "SqlScript" && tag.Item != null)
            {
                _onOpenSqlScript?.Invoke(tag.Item.FilePath);
            }
        }

        private void OnNodeMouseClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.Node == null) return;
            if (!(e.Node.Tag is WorkspaceNodeTag tag))
            {
                _lastRightClickedNativeNode = e.Node;
                AttachNativeContextMenuHook(e.Node.ContextMenuStrip);
                AttachNativeContextMenuHook(_objectExplorerTree?.ContextMenuStrip);
                AttachLegacyContextMenuHook(_objectExplorerTree?.ContextMenu);
                return;
            }

            _objectExplorerTree.SelectedNode = e.Node;

            var menu = new ContextMenuStrip();
            if (tag.Kind == "Root" || tag.Kind == "Folder")
            {
                menu.Items.Add("Nueva zona de trabajo...", null, (_, __) =>
                {
                    _workspaceManager.CreateWorkspace(tag.ServerKey, "Nueva zona de trabajo", tag.FolderId);
                });
                menu.Items.Add("Nueva carpeta...", null, (_, __) =>
                {
                    _workspaceManager.CreateFolder(tag.ServerKey, "Nueva carpeta", tag.FolderId);
                });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Refrescar", null, (_, __) =>
                {
                    InjectWorkspacesIntoAllServerNodes(tag.ServerKey, expandFolderId: tag.FolderId);
                });
                if (tag.Kind == "Root")
                {
                    menu.Items.Add("Abrir carpeta en el Explorador...", null, (_, __) =>
                    {
                        try
                        {
                            Process.Start("explorer.exe", _workspaceManager.WorkspacesDirectory);
                        }
                        catch (Exception ex)
                        {
                            _logger.Error("No se pudo abrir la carpeta de zonas de trabajo.", ex);
                        }
                    });
                }
            }
            else if (tag.Kind == "Workspace")
            {
                menu.Items.Add("Agregar objeto...", null, (_, __) => _onRequestAddObjectDialog?.Invoke(tag.ServerKey, tag.WorkspaceId));
                menu.Items.Add("Agregar script...", null, (_, __) => _onRequestAddScriptDialog?.Invoke(tag.ServerKey, tag.WorkspaceId));
                menu.Items.Add(new ToolStripSeparator());
                if (_onRequestRenameWorkspace != null)
                {
                    menu.Items.Add("Cambiar nombre...", null, (_, __) => _onRequestRenameWorkspace(tag.ServerKey, tag.WorkspaceId, e.Node.Text));
                }
                menu.Items.Add("Refrescar", null, (_, __) =>
                {
                    InjectWorkspacesIntoAllServerNodes(tag.ServerKey, expandWorkspaceId: tag.WorkspaceId);
                });
                menu.Items.Add("Eliminar zona de trabajo", null, (_, __) => _workspaceManager.DeleteWorkspace(tag.ServerKey, tag.WorkspaceId));
            }
            else if (tag.Kind == "DatabaseObject" || tag.Kind == "SqlScript")
            {
                if (tag.Kind == "SqlScript" && tag.Item != null)
                {
                    menu.Items.Add("Abrir script", null, (_, __) => _onOpenSqlScript?.Invoke(tag.Item.FilePath));
                    if (_onRequestRenameScript != null)
                    {
                        menu.Items.Add("Cambiar nombre...", null, (_, __) =>
                            _onRequestRenameScript(tag.ServerKey, tag.WorkspaceId, tag.Item.Id, tag.Item.GetEffectiveLabel()));
                    }
                    menu.Items.Add(new ToolStripSeparator());
                }
                else if (tag.Kind == "DatabaseObject" && tag.Item != null)
                {
                    var objInfo = new NativeDatabaseObjectInfo
                    {
                        ServerKey = tag.ServerKey,
                        Database = tag.Item.Database,
                        Schema = tag.Item.Schema,
                        Name = tag.Item.Name,
                        ObjectType = tag.Item.ObjectType,
                        Urn = tag.Item.Urn
                    };

                    if (_onRequestGenerateObjectScriptOnly != null)
                    {
                        var genOnlyMenu = new ToolStripMenuItem("Generar script como");
                        PopulateScriptModeSubMenu(genOnlyMenu, objInfo, _onRequestGenerateObjectScriptOnly);
                        menu.Items.Add(genOnlyMenu);
                    }

                    if (_onRequestIncludeObjectAsScript != null)
                    {
                        var genAndAddMenu = new ToolStripMenuItem("Generar script y agregar a zona de trabajo como");
                        PopulateScriptModeSubMenu(genAndAddMenu, objInfo, _onRequestIncludeObjectAsScript);
                        menu.Items.Add(genAndAddMenu);
                    }

                    menu.Items.Add(new ToolStripSeparator());
                }

                menu.Items.Add("Quitar de zona de trabajo", null, (_, __) =>
                {
                    if (tag.Item != null) _workspaceManager.RemoveItem(tag.ServerKey, tag.WorkspaceId, tag.Item.Id);
                });
            }

            if (menu.Items.Count > 0)
            {
                ApplyThemeToContextMenu(menu, _objectExplorerTree?.BackColor ?? SystemColors.Window);
                menu.Show(_objectExplorerTree, e.Location);
            }
        }

        private void OnWorkspacesChanged(object sender, WorkspaceChangedEventArgs e)
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;

            Action refreshAction = () => InjectWorkspacesIntoAllServerNodes(
                targetServerKey: e?.ServerKey,
                expandWorkspaceId: e?.WorkspaceId,
                expandFolderId: e?.FolderId);

            // Usamos BeginInvoke cuando el handle existe para permitir que menús contextuales o modales terminen de cerrarse antes de repintar el árbol.
            if (_objectExplorerTree.IsHandleCreated)
            {
                _objectExplorerTree.BeginInvoke(refreshAction);
            }
            else if (_objectExplorerTree.InvokeRequired)
            {
                _objectExplorerTree.Invoke(refreshAction);
            }
            else
            {
                refreshAction();
            }
        }

        private void OnTreeContextMenuStripChanged(object sender, EventArgs e)
        {
            AttachNativeContextMenuHook(_objectExplorerTree?.ContextMenuStrip);
        }

        private void OnTreeLegacyContextMenuChanged(object sender, EventArgs e)
        {
            AttachLegacyContextMenuHook(_objectExplorerTree?.ContextMenu);
        }

        private void AttachLegacyContextMenuHook(ContextMenu menu)
        {
            if (menu == null) return;
            if (_hookedLegacyContextMenus.Add(menu))
            {
                menu.Popup += OnLegacyContextMenuPopup;
            }
        }

        private void OnLegacyContextMenuPopup(object sender, EventArgs e)
        {
            if (!(sender is ContextMenu menu)) return;

            try
            {
                for (int i = menu.MenuItems.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(menu.MenuItems[i].Tag as string, NativeMenuItemTag, StringComparison.Ordinal))
                    {
                        menu.MenuItems.RemoveAt(i);
                    }
                }

                TreeNode targetNode = _objectExplorerTree?.SelectedNode ?? _lastRightClickedNativeNode;
                if (targetNode == null || targetNode.Tag is WorkspaceNodeTag) return;

                var info = TryResolveNativeDatabaseObject(targetNode);
                if (info == null) return;

                menu.MenuItems.Add(new MenuItem("-") { Tag = NativeMenuItemTag });

                if (_onRequestGenerateObjectScriptOnly != null)
                {
                    var genOnly = new MenuItem($"Generar script de {info.DisplayTypeEs} como") { Tag = NativeMenuItemTag };
                    PopulateLegacyScriptModeSubMenu(genOnly, info, _onRequestGenerateObjectScriptOnly);
                    menu.MenuItems.Add(genOnly);
                }

                if (_onRequestIncludeObjectAsScript != null)
                {
                    var genAndAdd = new MenuItem($"Generar script y agregar {info.DisplayTypeEs} a zona de trabajo como") { Tag = NativeMenuItemTag };
                    PopulateLegacyScriptModeSubMenu(genAndAdd, info, _onRequestIncludeObjectAsScript);
                    menu.MenuItems.Add(genAndAdd);
                }

                if (_onRequestAddNativeObjectReference != null)
                {
                    var addRef = new MenuItem($"Agregar {info.DisplayTypeEs} a zona de trabajo...", (_, __) => _onRequestAddNativeObjectReference(info))
                    {
                        Tag = NativeMenuItemTag
                    };
                    menu.MenuItems.Add(addRef);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error al inyectar opciones en ContextMenu nativo de Object Explorer.", ex);
            }
        }

        private static void PopulateLegacyScriptModeSubMenu(
            MenuItem parentMenu,
            NativeDatabaseObjectInfo info,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> handler)
        {
            string type = (info.ObjectType ?? string.Empty).ToLowerInvariant();
            if (type == "table")
            {
                parentMenu.MenuItems.Add(new MenuItem("INSERT", (_, __) => handler(info, NativeScriptMode.Insert)));
                parentMenu.MenuItems.Add(new MenuItem("UPDATE", (_, __) => handler(info, NativeScriptMode.Update)));
                parentMenu.MenuItems.Add(new MenuItem("-"));
                parentMenu.MenuItems.Add(new MenuItem("CREATE", (_, __) => handler(info, NativeScriptMode.Create)));
                parentMenu.MenuItems.Add(new MenuItem("DROP", (_, __) => handler(info, NativeScriptMode.Drop)));
                parentMenu.MenuItems.Add(new MenuItem("DROP AND CREATE", (_, __) => handler(info, NativeScriptMode.DropAndCreate)));
            }
            else if (type == "view" || type == "storedprocedure" || type == "function" || type == "trigger")
            {
                parentMenu.MenuItems.Add(new MenuItem("CREATE", (_, __) => handler(info, NativeScriptMode.Create)));
                parentMenu.MenuItems.Add(new MenuItem("ALTER OR CREATE", (_, __) => handler(info, NativeScriptMode.AlterOrCreate)));
                parentMenu.MenuItems.Add(new MenuItem("DROP", (_, __) => handler(info, NativeScriptMode.Drop)));
                parentMenu.MenuItems.Add(new MenuItem("DROP AND CREATE", (_, __) => handler(info, NativeScriptMode.DropAndCreate)));
            }
            else
            {
                parentMenu.MenuItems.Add(new MenuItem("CREATE", (_, __) => handler(info, NativeScriptMode.Create)));
                parentMenu.MenuItems.Add(new MenuItem("DROP", (_, __) => handler(info, NativeScriptMode.Drop)));
                parentMenu.MenuItems.Add(new MenuItem("DROP AND CREATE", (_, __) => handler(info, NativeScriptMode.DropAndCreate)));
            }
        }

        private void AttachNativeContextMenuHook(ContextMenuStrip menu)
        {
            if (menu == null || menu.IsDisposed) return;
            if (_hookedContextMenus.Add(menu))
            {
                menu.Opening += OnNativeContextMenuOpening;
            }
        }

        private void OnNativeContextMenuOpening(object sender, CancelEventArgs e)
        {
            if (!(sender is ContextMenuStrip menu) || menu.IsDisposed) return;

            try
            {
                RemoveInjectedNativeMenuItems(menu);

                TreeNode targetNode = _objectExplorerTree?.SelectedNode ?? _lastRightClickedNativeNode;
                if (targetNode == null || targetNode.Tag is WorkspaceNodeTag) return;

                var info = TryResolveNativeDatabaseObject(targetNode);
                if (info == null) return;

                var sep = new ToolStripSeparator { Tag = NativeMenuItemTag };
                menu.Items.Add(sep);

                if (_onRequestGenerateObjectScriptOnly != null)
                {
                    var genOnlyMenu = new ToolStripMenuItem($"Generar script de {info.DisplayTypeEs} como")
                    {
                        Tag = NativeMenuItemTag
                    };
                    PopulateScriptModeSubMenu(genOnlyMenu, info, _onRequestGenerateObjectScriptOnly);
                    menu.Items.Add(genOnlyMenu);
                }

                if (_onRequestIncludeObjectAsScript != null)
                {
                    var includeSubMenu = new ToolStripMenuItem($"Generar script y agregar {info.DisplayTypeEs} a zona de trabajo como")
                    {
                        Tag = NativeMenuItemTag
                    };
                    PopulateScriptModeSubMenu(includeSubMenu, info, _onRequestIncludeObjectAsScript);
                    menu.Items.Add(includeSubMenu);
                }

                if (_onRequestAddNativeObjectReference != null)
                {
                    var addRefItem = new ToolStripMenuItem($"Agregar {info.DisplayTypeEs} a zona de trabajo...")
                    {
                        Tag = NativeMenuItemTag
                    };
                    addRefItem.Click += (_, __) => _onRequestAddNativeObjectReference(info);
                    menu.Items.Add(addRefItem);
                }

                if (_onRequestGenerateScripts != null)
                {
                    var genScriptItem = new ToolStripMenuItem("EssentiaLX: Generar Scripts con Plantillas y Filtros...")
                    {
                        Tag = NativeMenuItemTag
                    };
                    genScriptItem.Click += (_, __) => _onRequestGenerateScripts(info.ServerKey, info.Database);
                    menu.Items.Add(genScriptItem);
                }

                Color itemFore = ResolveReadableTextColor(targetNode?.Parent);
                foreach (ToolStripItem injected in menu.Items)
                {
                    if (string.Equals(injected.Tag as string, NativeMenuItemTag, StringComparison.Ordinal))
                    {
                        ApplyForeColorRecursive(injected, itemFore);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error al inyectar opciones de EssentiaLX en menú contextual de Object Explorer.", ex);
            }
        }

        internal static void ApplyThemeToContextMenu(ContextMenuStrip menu, Color treeBackColor)
        {
            if (menu == null) return;

            bool isDark = GetLuminance(treeBackColor) < 128.0;
            Color bg = isDark ? Color.FromArgb(45, 45, 48) : Color.FromArgb(246, 246, 246);
            Color hoverBg = isDark ? Color.FromArgb(62, 62, 66) : Color.FromArgb(216, 230, 242);
            Color border = isDark ? Color.FromArgb(72, 72, 76) : Color.FromArgb(204, 204, 204);
            Color fg = isDark ? Color.FromArgb(241, 241, 241) : Color.FromArgb(30, 30, 30);

            var renderer = new ThemedContextMenuRenderer(bg, hoverBg, border, fg);
            menu.Renderer = renderer;
            menu.BackColor = bg;
            menu.ForeColor = fg;

            foreach (ToolStripItem item in menu.Items)
            {
                ApplyMenuItemThemeRecursive(item, renderer, bg, fg);
            }
        }

        private static void ApplyMenuItemThemeRecursive(ToolStripItem item, ToolStripRenderer renderer, Color bg, Color fg)
        {
            if (item == null) return;
            item.ForeColor = fg;
            item.BackColor = bg;

            if (item is ToolStripMenuItem menuItem && menuItem.HasDropDownItems)
            {
                menuItem.DropDown.Renderer = renderer;
                menuItem.DropDown.BackColor = bg;
                menuItem.DropDown.ForeColor = fg;
                foreach (ToolStripItem child in menuItem.DropDownItems)
                {
                    ApplyMenuItemThemeRecursive(child, renderer, bg, fg);
                }
            }
        }

        private static void ApplyForeColorRecursive(ToolStripItem item, Color fg)
        {
            if (item == null) return;
            item.ForeColor = fg;
            if (item is ToolStripMenuItem menuItem && menuItem.HasDropDownItems)
            {
                foreach (ToolStripItem child in menuItem.DropDownItems)
                {
                    ApplyForeColorRecursive(child, fg);
                }
            }
        }

        private sealed class ThemedMenuColorTable : ProfessionalColorTable
        {
            private readonly Color _bg;
            private readonly Color _hoverBg;
            private readonly Color _border;

            public ThemedMenuColorTable(Color bg, Color hoverBg, Color border)
            {
                _bg = bg;
                _hoverBg = hoverBg;
                _border = border;
                UseSystemColors = false;
            }

            public override Color ToolStripDropDownBackground => _bg;
            public override Color ImageMarginGradientBegin => _bg;
            public override Color ImageMarginGradientMiddle => _bg;
            public override Color ImageMarginGradientEnd => _bg;
            public override Color MenuBorder => _border;
            public override Color MenuItemBorder => _hoverBg;
            public override Color MenuItemSelected => _hoverBg;
            public override Color MenuItemSelectedGradientBegin => _hoverBg;
            public override Color MenuItemSelectedGradientEnd => _hoverBg;
            public override Color SeparatorDark => _border;
            public override Color SeparatorLight => _bg;
        }

        private sealed class ThemedContextMenuRenderer : ToolStripProfessionalRenderer
        {
            private readonly Color _fg;

            public ThemedContextMenuRenderer(Color bg, Color hoverBg, Color border, Color fg)
                : base(new ThemedMenuColorTable(bg, hoverBg, border))
            {
                _fg = fg;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? _fg : Color.Gray;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = _fg;
                base.OnRenderArrow(e);
            }
        }

        internal static void PopulateScriptModeSubMenu(
            ToolStripMenuItem parentMenu,
            NativeDatabaseObjectInfo info,
            Action<NativeDatabaseObjectInfo, NativeScriptMode> handler)
        {
            if (parentMenu == null || info == null || handler == null) return;

            string type = (info.ObjectType ?? string.Empty).ToLowerInvariant();
            if (type == "table")
            {
                parentMenu.DropDownItems.Add("INSERT", null, (_, __) => handler(info, NativeScriptMode.Insert));
                parentMenu.DropDownItems.Add("UPDATE", null, (_, __) => handler(info, NativeScriptMode.Update));
                parentMenu.DropDownItems.Add(new ToolStripSeparator());
                parentMenu.DropDownItems.Add("CREATE", null, (_, __) => handler(info, NativeScriptMode.Create));
                parentMenu.DropDownItems.Add("DROP", null, (_, __) => handler(info, NativeScriptMode.Drop));
                parentMenu.DropDownItems.Add("DROP AND CREATE", null, (_, __) => handler(info, NativeScriptMode.DropAndCreate));
            }
            else if (type == "view" || type == "storedprocedure" || type == "function" || type == "trigger")
            {
                parentMenu.DropDownItems.Add("CREATE", null, (_, __) => handler(info, NativeScriptMode.Create));
                parentMenu.DropDownItems.Add("ALTER OR CREATE", null, (_, __) => handler(info, NativeScriptMode.AlterOrCreate));
                parentMenu.DropDownItems.Add("DROP", null, (_, __) => handler(info, NativeScriptMode.Drop));
                parentMenu.DropDownItems.Add("DROP AND CREATE", null, (_, __) => handler(info, NativeScriptMode.DropAndCreate));
            }
            else
            {
                parentMenu.DropDownItems.Add("CREATE", null, (_, __) => handler(info, NativeScriptMode.Create));
                parentMenu.DropDownItems.Add("DROP", null, (_, __) => handler(info, NativeScriptMode.Drop));
                parentMenu.DropDownItems.Add("DROP AND CREATE", null, (_, __) => handler(info, NativeScriptMode.DropAndCreate));
            }
        }

        private static void RemoveInjectedNativeMenuItems(ContextMenuStrip menu)
        {
            for (int i = menu.Items.Count - 1; i >= 0; i--)
            {
                if (string.Equals(menu.Items[i].Tag as string, NativeMenuItemTag, StringComparison.Ordinal))
                {
                    menu.Items.RemoveAt(i);
                }
            }
        }

        private static NativeDatabaseObjectInfo TryResolveNativeDatabaseObject(TreeNode node)
        {
            if (node == null) return null;

            TreeNode root = node;
            while (root.Parent != null) root = root.Parent;
            string serverKey = AppDataPaths.NormalizeServerKey(root.Text);

            // Estrategia 1: URN / Context desde el nodo nativo de SSMS
            string urn = ExtractUrnFromNode(node);
            if (!string.IsNullOrWhiteSpace(urn))
            {
                var objMatch = UrnObjectRegex.Match(urn);
                var dbMatch = UrnDatabaseRegex.Match(urn);
                if (objMatch.Success && dbMatch.Success)
                {
                    string rawType = objMatch.Groups["type"].Value;
                    string normalizedType = string.Equals(rawType, "UserDefinedFunction", StringComparison.OrdinalIgnoreCase)
                        ? "Function"
                        : (string.Equals(rawType, "UserDefinedDataType", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(rawType, "UserDefinedTableType", StringComparison.OrdinalIgnoreCase))
                            ? "DataType"
                            : rawType;
                    string schema = objMatch.Groups["schema"].Success
                        ? objMatch.Groups["schema"].Value.Replace("''", "'")
                        : "dbo";
                    string name = objMatch.Groups["name"].Value.Replace("''", "'");
                    string db = dbMatch.Groups["db"].Value.Replace("''", "'");

                    return new NativeDatabaseObjectInfo
                    {
                        ServerKey = serverKey,
                        Database = db,
                        Schema = schema,
                        Name = name,
                        ObjectType = normalizedType,
                        Urn = urn
                    };
                }
            }

            // Estrategia 2: Resolver por jerarquía de carpetas del árbol (ES / EN)
            string parentText = (node.Parent?.Text ?? string.Empty).Trim();
            string inferredType = InferObjectTypeFromParentFolder(parentText);
            if (string.IsNullOrEmpty(inferredType)) return null;

            string database = FindDatabaseAncestorName(node);
            if (string.IsNullOrWhiteSpace(database)) return null;

            string nodeText = (node.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(nodeText)) return null;

            string parsedSchema = "dbo";
            string parsedName = nodeText;
            int dot = nodeText.IndexOf('.');
            if (dot > 0 && dot < nodeText.Length - 1)
            {
                parsedSchema = nodeText.Substring(0, dot).Trim('[', ']', ' ');
                parsedName = nodeText.Substring(dot + 1).Trim('[', ']', ' ');
            }

            return new NativeDatabaseObjectInfo
            {
                ServerKey = serverKey,
                Database = database,
                Schema = parsedSchema,
                Name = parsedName,
                ObjectType = inferredType,
                Urn = $"Server[@Name='{serverKey}']/Database[@Name='{database}']/{inferredType}[@Name='{parsedName}' and @Schema='{parsedSchema}']"
            };
        }

        private static string ExtractUrnFromNode(TreeNode node)
        {
            if (node == null) return null;

            var t = node.GetType();
            foreach (string propName in new[] { "Context", "Urn", "InvariantName" })
            {
                var p = t.GetProperty(propName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object val = p?.GetValue(node);
                if (val != null)
                {
                    string s = val.ToString();
                    if (!string.IsNullOrWhiteSpace(s) && s.IndexOf("Database[@Name=", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return s;
                    }
                }
            }

            var infoProp = t.GetProperty("NodeInformation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object infoObj = infoProp?.GetValue(node) ?? node.Tag;
            if (infoObj != null)
            {
                foreach (string propName in new[] { "Context", "Urn", "InvariantName" })
                {
                    var p = infoObj.GetType().GetProperty(propName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    object val = p?.GetValue(infoObj);
                    if (val != null)
                    {
                        string s = val.ToString();
                        if (!string.IsNullOrWhiteSpace(s) && s.IndexOf("Database[@Name=", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return s;
                        }
                    }
                }
            }

            return null;
        }

        private static string InferObjectTypeFromParentFolder(string folderText)
        {
            if (string.IsNullOrWhiteSpace(folderText)) return null;
            string lower = folderText.ToLowerInvariant();
            if (lower == "tables" || lower == "tablas") return "Table";
            if (lower == "views" || lower == "vistas") return "View";
            if (lower == "stored procedures" || lower == "procedimientos almacenados") return "StoredProcedure";
            if (lower.Contains("function") || lower.Contains("funci")) return "Function";
            if (lower.Contains("data type") || lower.Contains("table type") || lower.Contains("tipos de datos") || lower.Contains("tipos de tabla")) return "DataType";
            if (lower == "triggers" || lower == "desencadenadores") return "Trigger";
            return null;
        }

        private static string FindDatabaseAncestorName(TreeNode node)
        {
            TreeNode current = node?.Parent;
            while (current != null && current.Parent != null)
            {
                string parentText = (current.Parent.Text ?? string.Empty).Trim().ToLowerInvariant();
                if (parentText == "databases" || parentText == "bases de datos")
                {
                    return current.Text;
                }
                current = current.Parent;
            }
            return null;
        }

        public void Dispose()
        {
            _workspaceManager.WorkspacesChanged -= OnWorkspacesChanged;
            _searchController?.Dispose();
            foreach (var menu in _hookedContextMenus)
            {
                if (menu != null && !menu.IsDisposed)
                {
                    menu.Opening -= OnNativeContextMenuOpening;
                }
            }
            _hookedContextMenus.Clear();

            foreach (var legacyMenu in _hookedLegacyContextMenus)
            {
                if (legacyMenu != null)
                {
                    legacyMenu.Popup -= OnLegacyContextMenuPopup;
                }
            }
            _hookedLegacyContextMenus.Clear();

            if (_objectExplorerTree != null)
            {
                _objectExplorerTree.AfterExpand -= OnTreeAfterExpand;
                _objectExplorerTree.NodeMouseDoubleClick -= OnNodeDoubleClick;
                _objectExplorerTree.NodeMouseClick -= OnNodeMouseClick;
                _objectExplorerTree.ContextMenuStripChanged -= OnTreeContextMenuStripChanged;
                _objectExplorerTree.ContextMenuChanged -= OnTreeLegacyContextMenuChanged;
                _objectExplorerTree.BackColorChanged -= OnTreeColorsChanged;
                _objectExplorerTree.ForeColorChanged -= OnTreeColorsChanged;
            }
        }
    }
}
