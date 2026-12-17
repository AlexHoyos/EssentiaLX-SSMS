using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;
using EssentiaLX.Core.Storage;
using EssentiaLX.Workspaces.Services;

namespace EssentiaLX.Workspaces.ObjectExplorer
{
    /// <summary>
    /// Puente de integración con el Object Explorer de SSMS para inyectar la carpeta
    /// "Zonas de trabajo", delegar subnodos/menús nativos por URN y manejar acciones contextuales.
    /// </summary>
    public sealed class ObjectExplorerBridge : IDisposable
    {
        private const string FolderIconKey = "EssentiaLX_Folder";
        private const string ObjectIconKey = "EssentiaLX_DatabaseObject";
        private const string ScriptIconKey = "EssentiaLX_SqlScript";

        private readonly WorkspaceManager _workspaceManager;
        private readonly FileLogger _logger;
        private readonly Action<string, string> _onRequestAddObjectDialog;
        private readonly Action<string, string> _onRequestAddScriptDialog;
        private readonly Action<string> _onOpenSqlScript;
        private readonly Action<string, string, string> _onRequestRenameWorkspace;
        private readonly Action<string, string, string, string> _onRequestRenameScript;
        private TreeView _objectExplorerTree;

        public ObjectExplorerBridge(
            WorkspaceManager workspaceManager,
            FileLogger logger,
            Action<string, string> onRequestAddObjectDialog,
            Action<string, string> onRequestAddScriptDialog,
            Action<string> onOpenSqlScript,
            Action<string, string, string> onRequestRenameWorkspace = null,
            Action<string, string, string, string> onRequestRenameScript = null)
        {
            _workspaceManager = workspaceManager;
            _logger = logger;
            _onRequestAddObjectDialog = onRequestAddObjectDialog;
            _onRequestAddScriptDialog = onRequestAddScriptDialog;
            _onOpenSqlScript = onOpenSqlScript;
            _onRequestRenameWorkspace = onRequestRenameWorkspace;
            _onRequestRenameScript = onRequestRenameScript;
            _workspaceManager.WorkspacesChanged += OnWorkspacesChanged;
        }

        public void AttachToObjectExplorerService(object objectExplorerService)
        {
            if (objectExplorerService == null) return;
            try
            {
                // Obtiene el TreeView interno del Object Explorer de SSMS de forma defensiva vía reflexión.
                var treeProp = objectExplorerService.GetType().GetProperty("Tree", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _objectExplorerTree = treeProp?.GetValue(objectExplorerService) as TreeView;
                if (_objectExplorerTree == null) return;

                _objectExplorerTree.AfterExpand += OnTreeAfterExpand;
                _objectExplorerTree.NodeMouseDoubleClick += OnNodeDoubleClick;
                _objectExplorerTree.NodeMouseClick += OnNodeMouseClick;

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
                return current.Text;
            }

            if (_objectExplorerTree.Nodes.Count > 0 && !string.IsNullOrWhiteSpace(_objectExplorerTree.Nodes[0].Text))
            {
                return _objectExplorerTree.Nodes[0].Text;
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
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;

            _objectExplorerTree.BeginUpdate();
            try
            {
                foreach (TreeNode serverNode in _objectExplorerTree.Nodes)
                {
                    if (!string.IsNullOrWhiteSpace(targetServerKey) &&
                        !string.Equals(serverNode.Text?.Trim(), targetServerKey.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    EnsureWorkspacesRootNode(serverNode, expandWorkspaceId, expandFolderId);
                }
            }
            finally
            {
                _objectExplorerTree.EndUpdate();
                _objectExplorerTree.Invalidate();
            }
        }

        private void EnsureWorkspacesRootNode(TreeNode serverNode, string expandWorkspaceId = null, string expandFolderId = null)
        {
            if (serverNode == null) return;

            string serverKey = serverNode.Text;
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
            var rebuilt = WorkspaceTreeNodeFactory.BuildRootNode(store, icons);

            if (existing != null)
            {
                int idx = serverNode.Nodes.IndexOf(existing);
                serverNode.Nodes.RemoveAt(idx);
                serverNode.Nodes.Insert(idx, rebuilt);
            }
            else
            {
                serverNode.Nodes.Insert(0, rebuilt);
            }

            bool shouldExpandRoot = wasRootExpanded
                || !string.IsNullOrWhiteSpace(expandWorkspaceId)
                || !string.IsNullOrWhiteSpace(expandFolderId);

            if (shouldExpandRoot)
            {
                rebuilt.Expand();
            }

            TreeNode targetNode = RestoreExpandedState(rebuilt, expandedFolders, expandedWorkspaces, expandWorkspaceId, expandFolderId);
            if (targetNode != null)
            {
                EnsureAncestorsExpanded(targetNode);
                targetNode.Expand();
                targetNode.EnsureVisible();
            }
        }

        private WorkspaceTreeIcons ResolveTreeIcons(TreeNode serverNode)
        {
            EnsureFallbackIconsRegistered();

            var icons = new WorkspaceTreeIcons
            {
                FolderImageKey = FolderIconKey,
                FolderSelectedImageKey = FolderIconKey,
                ObjectImageKey = ObjectIconKey,
                ScriptImageKey = ScriptIconKey
            };

            // Si SSMS ya pobló carpetas nativas hermanas (Bases de datos, Seguridad, etc.), reutilizamos su ícono nativo de carpeta.
            foreach (TreeNode sibling in serverNode.Nodes)
            {
                if (sibling.Tag is WorkspaceNodeTag) continue;

                if (!string.IsNullOrEmpty(sibling.ImageKey))
                {
                    icons.FolderImageKey = sibling.ImageKey;
                    icons.FolderSelectedImageKey = !string.IsNullOrEmpty(sibling.SelectedImageKey)
                        ? sibling.SelectedImageKey
                        : sibling.ImageKey;
                    break;
                }

                if (sibling.ImageIndex >= 0)
                {
                    icons.FolderImageKey = null;
                    icons.FolderSelectedImageKey = null;
                    icons.FolderImageIndex = sibling.ImageIndex;
                    icons.FolderSelectedImageIndex = sibling.SelectedImageIndex >= 0
                        ? sibling.SelectedImageIndex
                        : sibling.ImageIndex;
                    break;
                }
            }

            return icons;
        }

        private void EnsureFallbackIconsRegistered()
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;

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
            if (e.Node?.Parent == null)
            {
                _objectExplorerTree.BeginUpdate();
                try
                {
                    EnsureWorkspacesRootNode(e.Node);
                }
                finally
                {
                    _objectExplorerTree.EndUpdate();
                }
            }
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
            if (!(e.Node.Tag is WorkspaceNodeTag tag)) return;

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
                menu.Items.Add("Quitar de zona de trabajo", null, (_, __) =>
                {
                    if (tag.Item != null) _workspaceManager.RemoveItem(tag.ServerKey, tag.WorkspaceId, tag.Item.Id);
                });
            }

            if (menu.Items.Count > 0)
            {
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

            if (_objectExplorerTree.InvokeRequired)
            {
                _objectExplorerTree.BeginInvoke(refreshAction);
            }
            else
            {
                refreshAction();
            }
        }

        public void Dispose()
        {
            _workspaceManager.WorkspacesChanged -= OnWorkspacesChanged;
            if (_objectExplorerTree != null)
            {
                _objectExplorerTree.AfterExpand -= OnTreeAfterExpand;
                _objectExplorerTree.NodeMouseDoubleClick -= OnNodeDoubleClick;
                _objectExplorerTree.NodeMouseClick -= OnNodeMouseClick;
            }
        }
    }
}
