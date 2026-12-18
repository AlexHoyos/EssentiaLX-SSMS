using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Workspaces.ObjectExplorer
{
    public sealed class WorkspaceNodeTag
    {
        public string Kind { get; set; } // Root, Folder, Workspace, DatabaseObject, SqlScript
        public string ServerKey { get; set; }
        public string FolderId { get; set; }
        public string WorkspaceId { get; set; }
        public WorkspaceItem Item { get; set; }
    }

    public sealed class WorkspaceTreeIcons
    {
        public int FolderImageIndex { get; set; } = -1;
        public int FolderSelectedImageIndex { get; set; } = -1;
        public string FolderImageKey { get; set; }
        public string FolderSelectedImageKey { get; set; }
        public string ObjectImageKey { get; set; }
        public string ScriptImageKey { get; set; }
        public Color TextColor { get; set; } = Color.Empty;

        public void ApplyTextStyle(TreeNode node)
        {
            if (node == null) return;
            if (TextColor != Color.Empty)
            {
                node.ForeColor = TextColor;
            }
            node.BackColor = Color.Empty;
        }

        public void ApplyFolderIcon(TreeNode node)
        {
            if (node == null) return;
            ApplyTextStyle(node);

            if (!string.IsNullOrEmpty(FolderImageKey))
            {
                node.ImageKey = FolderImageKey;
                node.SelectedImageKey = !string.IsNullOrEmpty(FolderSelectedImageKey)
                    ? FolderSelectedImageKey
                    : FolderImageKey;
            }
            else if (FolderImageIndex >= 0)
            {
                node.ImageIndex = FolderImageIndex;
                node.SelectedImageIndex = FolderSelectedImageIndex >= 0
                    ? FolderSelectedImageIndex
                    : FolderImageIndex;
            }
        }

        public void ApplyItemIcon(TreeNode node, WorkspaceItemType itemType)
        {
            if (node == null) return;
            ApplyTextStyle(node);

            string key = itemType == WorkspaceItemType.SqlScript ? ScriptImageKey : ObjectImageKey;
            if (!string.IsNullOrEmpty(key))
            {
                node.ImageKey = key;
                node.SelectedImageKey = key;
            }
            else if (FolderImageIndex >= 0)
            {
                node.ImageIndex = FolderImageIndex;
                node.SelectedImageIndex = FolderSelectedImageIndex >= 0
                    ? FolderSelectedImageIndex
                    : FolderImageIndex;
            }
        }
    }

    public static class WorkspaceTreeNodeFactory
    {
        public const string RootNodeText = "Zonas de trabajo";

        public static TreeNode BuildRootNode(ServerWorkspaceStore store, WorkspaceTreeIcons icons = null)
        {
            var root = new TreeNode(RootNodeText)
            {
                Tag = new WorkspaceNodeTag { Kind = "Root", ServerKey = store.ServerKey }
            };
            icons?.ApplyFolderIcon(root);
            PopulateRootChildren(root, store, icons);
            return root;
        }

        public static void PopulateRootChildren(TreeNode root, ServerWorkspaceStore store, WorkspaceTreeIcons icons = null)
        {
            if (root == null || store == null) return;
            root.Tag = new WorkspaceNodeTag { Kind = "Root", ServerKey = store.ServerKey };
            icons?.ApplyFolderIcon(root);

            root.Nodes.Clear();
            PopulateFolders(root, store, parentFolderId: null, icons);
            PopulateWorkspaces(root, store, folderId: null, icons);
        }

        private static void PopulateFolders(TreeNode parent, ServerWorkspaceStore store, string parentFolderId, WorkspaceTreeIcons icons)
        {
            foreach (var folder in store.Folders.Where(f => string.Equals(f.ParentFolderId, parentFolderId, StringComparison.Ordinal)))
            {
                var folderNode = new TreeNode(folder.Name)
                {
                    Tag = new WorkspaceNodeTag { Kind = "Folder", ServerKey = store.ServerKey, FolderId = folder.Id }
                };
                icons?.ApplyFolderIcon(folderNode);
                PopulateFolders(folderNode, store, folder.Id, icons);
                PopulateWorkspaces(folderNode, store, folder.Id, icons);
                parent.Nodes.Add(folderNode);
            }
        }

        private static void PopulateWorkspaces(TreeNode parent, ServerWorkspaceStore store, string folderId, WorkspaceTreeIcons icons)
        {
            foreach (var ws in store.Workspaces.Where(w => string.Equals(w.FolderId, folderId, StringComparison.Ordinal)))
            {
                var wsNode = new TreeNode(ws.Name)
                {
                    Tag = new WorkspaceNodeTag { Kind = "Workspace", ServerKey = store.ServerKey, WorkspaceId = ws.Id, FolderId = folderId }
                };
                icons?.ApplyFolderIcon(wsNode);

                foreach (var item in ws.Items)
                {
                    string label = item.GetEffectiveLabel();
                    if (item.ItemType == WorkspaceItemType.SqlScript && !File.Exists(item.FilePath))
                    {
                        label += " (Archivo no encontrado)";
                    }

                    var itemNode = new TreeNode(label)
                    {
                        Tag = new WorkspaceNodeTag
                        {
                            Kind = item.ItemType == WorkspaceItemType.SqlScript ? "SqlScript" : "DatabaseObject",
                            ServerKey = store.ServerKey,
                            WorkspaceId = ws.Id,
                            Item = item
                        }
                    };
                    icons?.ApplyItemIcon(itemNode, item.ItemType);

                    if (item.ItemType == WorkspaceItemType.DatabaseObject)
                    {
                        var loadingNode = new TreeNode("Cargando...");
                        icons?.ApplyTextStyle(loadingNode);
                        itemNode.Nodes.Add(loadingNode);
                    }

                    wsNode.Nodes.Add(itemNode);
                }

                parent.Nodes.Add(wsNode);
            }
        }
    }
}
