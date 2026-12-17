using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Core.Storage
{
    public sealed class WorkspaceRepository
    {
        private readonly AppDataPaths _paths;
        public AppDataPaths Paths => _paths;
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        public WorkspaceRepository(AppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public ServerWorkspaceStore Load(string serverKey)
        {
            string path = _paths.GetWorkspaceFilePath(serverKey);
            if (!File.Exists(path))
            {
                return new ServerWorkspaceStore { ServerKey = serverKey ?? string.Empty };
            }

            string json = File.ReadAllText(path);
            var store = JsonSerializer.Deserialize<ServerWorkspaceStore>(json, JsonOptions)
                ?? new ServerWorkspaceStore();
            if (string.IsNullOrWhiteSpace(store.ServerKey))
            {
                store.ServerKey = serverKey ?? string.Empty;
            }
            return store;
        }

        public void Save(ServerWorkspaceStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            _paths.EnsureDirectories();
            string path = _paths.GetWorkspaceFilePath(store.ServerKey);
            string json = JsonSerializer.Serialize(store, JsonOptions);
            File.WriteAllText(path, json);
        }
    }
}
