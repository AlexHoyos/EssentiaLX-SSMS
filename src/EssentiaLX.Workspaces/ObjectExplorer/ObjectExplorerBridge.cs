using System;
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
        private readonly WorkspaceManager _workspaceManager;
        private readonly FileLogger _logger;
        private readonly Action<string, string> _onRequestAddObjectDialog;
        private readonly Action<string, string> _onRequestAddScriptDialog;
        private readonly Action<string> _onOpenSqlScript;
        private TreeView _objectExplorerTree;

        public ObjectExplorerBridge(
            WorkspaceManager workspaceManager,
            FileLogger logger,
            Action<string, string> onRequestAddObjectDialog,
            Action<string, string> onRequestAddScriptDialog,
            Action<string> onOpenSqlScript)
        {
            _workspaceManager = workspaceManager;
            _logger = logger;
            _onRequestAddObjectDialog = onRequestAddObjectDialog;
            _onRequestAddScriptDialog = onRequestAddScriptDialog;
            _onOpenSqlScript = onOpenSqlScript;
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

        public void InjectWorkspacesIntoAllServerNodes()
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;

            foreach (TreeNode serverNode in _objectExplorerTree.Nodes)
            {
                EnsureWorkspacesRootNode(serverNode);
            }
        }

        private void EnsureWorkspacesRootNode(TreeNode serverNode)
        {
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

            var store = _workspaceManager.GetStore(serverKey);
            var rebuilt = WorkspaceTreeNodeFactory.BuildRootNode(store);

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
        }

        private void OnTreeAfterExpand(object sender, TreeViewEventArgs e)
        {
            if (e.Node?.Parent == null)
            {
                EnsureWorkspacesRootNode(e.Node);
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
            }
            else if (tag.Kind == "Workspace")
            {
                menu.Items.Add("Agregar objeto...", null, (_, __) => _onRequestAddObjectDialog?.Invoke(tag.ServerKey, tag.WorkspaceId));
                menu.Items.Add("Agregar script...", null, (_, __) => _onRequestAddScriptDialog?.Invoke(tag.ServerKey, tag.WorkspaceId));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Eliminar zona de trabajo", null, (_, __) => _workspaceManager.DeleteWorkspace(tag.ServerKey, tag.WorkspaceId));
            }
            else if (tag.Kind == "DatabaseObject" || tag.Kind == "SqlScript")
            {
                if (tag.Kind == "SqlScript" && tag.Item != null)
                {
                    menu.Items.Add("Abrir script", null, (_, __) => _onOpenSqlScript?.Invoke(tag.Item.FilePath));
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

        private void OnWorkspacesChanged(object sender, string serverKey)
        {
            if (_objectExplorerTree == null || _objectExplorerTree.IsDisposed) return;
            if (_objectExplorerTree.InvokeRequired)
            {
                _objectExplorerTree.BeginInvoke(new Action(InjectWorkspacesIntoAllServerNodes));
            }
            else
            {
                InjectWorkspacesIntoAllServerNodes();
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
