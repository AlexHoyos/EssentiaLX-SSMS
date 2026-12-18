using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EssentiaLX.Core.Models;
using EssentiaLX.Core.Storage;

namespace EssentiaLX.Workspaces.Services
{
    public sealed class WorkspaceChangedEventArgs : EventArgs
    {
        public string ServerKey { get; set; }
        public string WorkspaceId { get; set; }
        public string FolderId { get; set; }
    }

    public sealed class WorkspaceManager
    {
        private readonly WorkspaceRepository _repository;
        private readonly Dictionary<string, ServerWorkspaceStore> _cache =
            new Dictionary<string, ServerWorkspaceStore>(StringComparer.OrdinalIgnoreCase);

        public event EventHandler<WorkspaceChangedEventArgs> WorkspacesChanged;

        public WorkspaceManager(WorkspaceRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public string WorkspacesDirectory => _repository.Paths.WorkspacesDirectory;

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
            SaveAndNotify(store, folderId: folder.Id);
            return folder;
        }

        public WorkspaceDefinition CreateWorkspace(string serverKey, string name, string folderId = null)
        {
            var store = GetStore(serverKey);
            var ws = new WorkspaceDefinition { Name = name.Trim(), FolderId = folderId };
            store.Workspaces.Add(ws);
            SaveAndNotify(store, workspaceId: ws.Id, folderId: folderId);
            return ws;
        }

        public void RenameWorkspace(string serverKey, string workspaceId, string newName)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            if (ws == null) return;
            ws.Name = newName.Trim();
            SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
        }

        public void DeleteWorkspace(string serverKey, string workspaceId)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            store.Workspaces.RemoveAll(w => w.Id == workspaceId);
            SaveAndNotify(store, folderId: ws?.FolderId);
        }

        public bool AddDatabaseObject(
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
                SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
                return true;
            }

            // Aún si ya existía, notificamos para asegurar que el nodo esté refrescado y expandido.
            WorkspacesChanged?.Invoke(this, new WorkspaceChangedEventArgs
            {
                ServerKey = store.ServerKey,
                WorkspaceId = workspaceId,
                FolderId = ws.FolderId
            });
            return false;
        }

        public bool ScriptExistsInWorkspace(string workspaceId, string scriptName)
        {
            string targetPath = _repository.Paths.GetWorkspaceScriptFilePath(workspaceId, scriptName);
            return File.Exists(targetPath);
        }

        public WorkspaceItem SaveScriptToWorkspace(
            string serverKey,
            string workspaceId,
            string scriptName,
            string content,
            bool overwrite = true)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId)
                ?? throw new InvalidOperationException("Zona de trabajo no encontrada.");

            string normalizedName = AppDataPaths.NormalizeSqlScriptFileName(scriptName);
            string targetPath = _repository.Paths.GetWorkspaceScriptFilePath(workspaceId, normalizedName);

            if (File.Exists(targetPath) && !overwrite)
            {
                throw new IOException($"Ya existe un script llamado '{normalizedName}' en esta zona de trabajo.");
            }

            File.WriteAllText(targetPath, content ?? string.Empty, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var existing = ws.Items.FirstOrDefault(i =>
                i.ItemType == WorkspaceItemType.SqlScript &&
                string.Equals(i.FilePath, targetPath, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                existing.DisplayName = normalizedName;
                SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
                return existing;
            }

            var item = new WorkspaceItem
            {
                ItemType = WorkspaceItemType.SqlScript,
                DisplayName = normalizedName,
                FilePath = targetPath
            };
            ws.Items.Add(item);
            SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
            return item;
        }

        public WorkspaceItem RenameSqlScript(string serverKey, string workspaceId, string itemId, string newName)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId)
                ?? throw new InvalidOperationException("Zona de trabajo no encontrada.");

            var item = ws.Items.FirstOrDefault(i => i.Id == itemId && i.ItemType == WorkspaceItemType.SqlScript)
                ?? throw new InvalidOperationException("Script no encontrado en la zona de trabajo.");

            string normalizedName = AppDataPaths.NormalizeSqlScriptFileName(newName);
            string oldPath = item.FilePath;

            if (!string.IsNullOrWhiteSpace(oldPath) && File.Exists(oldPath))
            {
                string wsScriptsDir = _repository.Paths.GetWorkspaceScriptsDirectory(workspaceId);
                bool isManagedInWorkspace = oldPath.StartsWith(wsScriptsDir, StringComparison.OrdinalIgnoreCase);

                if (isManagedInWorkspace)
                {
                    string newPath = Path.Combine(wsScriptsDir, normalizedName);
                    if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(newPath))
                        {
                            throw new IOException($"Ya existe un script llamado '{normalizedName}' en esta zona de trabajo.");
                        }

                        File.Move(oldPath, newPath);
                        item.FilePath = newPath;
                    }
                }
            }

            item.DisplayName = normalizedName;
            SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
            return item;
        }

        public bool AddSqlScript(string serverKey, string workspaceId, string filePath, string displayName = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Ruta de script inválida.", nameof(filePath));
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId)
                ?? throw new InvalidOperationException("Zona de trabajo no encontrada.");

            string effectiveName = string.IsNullOrWhiteSpace(displayName)
                ? Path.GetFileName(filePath)
                : AppDataPaths.NormalizeSqlScriptFileName(displayName);

            bool exists = ws.Items.Any(i =>
                i.ItemType == WorkspaceItemType.SqlScript &&
                string.Equals(i.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (!exists)
            {
                ws.Items.Add(new WorkspaceItem
                {
                    ItemType = WorkspaceItemType.SqlScript,
                    DisplayName = effectiveName,
                    FilePath = filePath
                });
                SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
                return true;
            }

            WorkspacesChanged?.Invoke(this, new WorkspaceChangedEventArgs
            {
                ServerKey = store.ServerKey,
                WorkspaceId = workspaceId,
                FolderId = ws.FolderId
            });
            return false;
        }

        public void RemoveItem(string serverKey, string workspaceId, string itemId)
        {
            var store = GetStore(serverKey);
            var ws = store.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            if (ws == null) return;
            ws.Items.RemoveAll(i => i.Id == itemId);
            SaveAndNotify(store, workspaceId: workspaceId, folderId: ws.FolderId);
        }

        private void SaveAndNotify(ServerWorkspaceStore store, string workspaceId = null, string folderId = null)
        {
            _repository.Save(store);
            WorkspacesChanged?.Invoke(this, new WorkspaceChangedEventArgs
            {
                ServerKey = store.ServerKey,
                WorkspaceId = workspaceId,
                FolderId = folderId
            });
        }

        private static string NormalizeKey(string serverKey) => AppDataPaths.NormalizeServerKey(serverKey);
    }
}
