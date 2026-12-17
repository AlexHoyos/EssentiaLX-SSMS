using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;

namespace EssentiaLX.Workspaces.Services
{
    public sealed class WorkspaceManager
    {
        private readonly WorkspaceRepository _repository;
        private readonly Dictionary<string, ServerWorkspaceStore> _cache =
            new Dictionary<string, ServerWorkspaceStore>(StringComparer.OrdinalIgnoreCase);

        public event EventHandler<string> WorkspacesChanged;

        public WorkspaceManager(WorkspaceRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public ServerWorkspaceStore GetStore(string serverKey)
        {
            string key = NormalizeKey(serverKey);
            if (!_cache.TryGetValue(key, out var store))
            {
                store = _repository.Load(key);
                _cache[key] = store;
            }
            return store;
        }

        public WorkspaceFolder CreateFolder(string serverKey, string name, string parentFolderId = null)
        {
            var store = GetStore(serverKey);
            var folder = new WorkspaceFolder { Name = name.Trim(), ParentFolderId = parentFolderId };
            store.Folders.Add(folder);
            SaveAndNotify(store);
            return folder;
        }

        public WorkspaceDefinition CreateWorkspace(string serverKey, string name, string folderId = null)
        {
            var store = GetStore(serverKey);
            var ws = new WorkspaceDefinition { Name = name.Trim(), FolderId = folderId };
            store.Workspaces.Add(ws);
            SaveAndNotify(store);
            return ws;
        }

        public void RenameWorkspace(string serverKey, string workspaceId, string newName)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            if (ws == null) return;
            ws.Name = newName.Trim();
            SaveAndNotify(store);
        }

        public void DeleteWorkspace(string serverKey, string workspaceId)
        {
            var store = GetStore(serverKey);
            store.Workspaces.RemoveAll(w => w.Id == workspaceId);
            SaveAndNotify(store);
        }

        public void AddDatabaseObject(
            string serverKey,
            string workspaceId,
            string database,
            string schema,
            string name,
            string objectType,
            string urn)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId)
                ?? throw new InvalidOperationException("Zona de trabajo no encontrada.");

            bool exists = ws.Items.Any(i =>
                i.ItemType == WorkspaceItemType.DatabaseObject &&
                string.Equals(i.Urn, urn, StringComparison.OrdinalIgnoreCase));

            if (!exists)
            {
                ws.Items.Add(new WorkspaceItem
                {
                    ItemType = WorkspaceItemType.DatabaseObject,
                    Database = database,
                    Schema = schema,
                    Name = name,
                    ObjectType = objectType,
                    Urn = urn
                });
                SaveAndNotify(store);
            }
        }

        public void AddSqlScript(string serverKey, string workspaceId, string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Ruta de script inválida.", nameof(filePath));
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId)
                ?? throw new InvalidOperationException("Zona de trabajo no encontrada.");

            bool exists = ws.Items.Any(i =>
                i.ItemType == WorkspaceItemType.SqlScript &&
                string.Equals(i.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (!exists)
            {
                ws.Items.Add(new WorkspaceItem
                {
                    ItemType = WorkspaceItemType.SqlScript,
                    DisplayName = Path.GetFileName(filePath),
                    FilePath = filePath
                });
                SaveAndNotify(store);
            }
        }

        public void RemoveItem(string serverKey, string workspaceId, string itemId)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            if (ws == null) return;
            ws.Items.RemoveAll(i => i.Id == itemId);
            SaveAndNotify(store);
        }

        private void SaveAndNotify(ServerWorkspaceStore store)
        {
            _repository.Save(store);
            WorkspacesChanged?.Invoke(this, store.ServerKey);
        }

        private static string NormalizeKey(string serverKey) => (serverKey ?? "default").Trim();
    }
}
