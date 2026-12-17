using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Core.Storage
{
    public sealed class SettingsRepository
    {
        private readonly AppDataPaths _paths;
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        public SettingsRepository(AppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public EssentiaLxSettings Load()
        {
            if (!File.Exists(_paths.SettingsFilePath))
            {
                return new EssentiaLxSettings();
            }

            string json = File.ReadAllText(_paths.SettingsFilePath);
            return JsonSerializer.Deserialize<EssentiaLxSettings>(json, JsonOptions) ?? new EssentiaLxSettings();
        }

        public void Save(EssentiaLxSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _paths.EnsureDirectories();
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_paths.SettingsFilePath, json);
        }
    }
}
