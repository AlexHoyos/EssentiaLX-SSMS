using System;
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

    public static class WorkspaceTreeNodeFactory
    {
        public const string RootNodeText = "Zonas de trabajo";

        public static TreeNode BuildRootNode(ServerWorkspaceStore store)
        {
            var root = new TreeNode(RootNodeText)
            {
                Tag = new WorkspaceNodeTag { Kind = "Root", ServerKey = store.ServerKey }
            };

            PopulateFolders(root, store, parentFolderId: null);
            PopulateWorkspaces(root, store, folderId: null);
            return root;
        }

        private static void PopulateFolders(TreeNode parent, ServerWorkspaceStore store, string parentFolderId)
        {
            foreach (var folder in store.Folders.Where(f => string.Equals(f.ParentFolderId, parentFolderId, StringComparison.Ordinal)))
            {
                var folderNode = new TreeNode(folder.Name)
                {
                    Tag = new WorkspaceNodeTag { Kind = "Folder", ServerKey = store.ServerKey, FolderId = folder.Id }
                };
                PopulateFolders(folderNode, store, folder.Id);
                PopulateWorkspaces(folderNode, store, folder.Id);
                parent.Nodes.Add(folderNode);
            }
        }

        private static void PopulateWorkspaces(TreeNode parent, ServerWorkspaceStore store, string folderId)
        {
            foreach (var ws in store.Workspaces.Where(w => string.Equals(w.FolderId, folderId, StringComparison.Ordinal)))
            {
                var wsNode = new TreeNode(ws.Name)
                {
                    Tag = new WorkspaceNodeTag { Kind = "Workspace", ServerKey = store.ServerKey, WorkspaceId = ws.Id }
                };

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

                    // Placeholder para expansión bajo demanda delegada al nodo nativo por URN.
                    if (item.ItemType == WorkspaceItemType.DatabaseObject)
                    {
                        itemNode.Nodes.Add(new TreeNode("Cargando..."));
                    }

                    wsNode.Nodes.Add(itemNode);
                }

                parent.Nodes.Add(wsNode);
            }
        }
    }
}
