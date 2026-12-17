using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Core.Storage
{
    public sealed class TemplateRepository
    {
        private readonly AppDataPaths _paths;
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        public TemplateRepository(AppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public IReadOnlyList<ScriptingTemplate> GetAll()
        {
            _paths.EnsureDirectories();
            var result = new List<ScriptingTemplate>();
            foreach (string file in Directory.GetFiles(_paths.TemplatesDirectory, "*.json"))
            {
                try
                {
                    var tpl = JsonSerializer.Deserialize<ScriptingTemplate>(File.ReadAllText(file), JsonOptions);
                    if (tpl != null) result.Add(tpl);
                }
                catch
                {
                    // Omitir archivos corruptos sin detener la carga.
                }
            }
            return result.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public ScriptingTemplate GetById(string id)
        {
            string file = GetTemplatePath(id);
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<ScriptingTemplate>(File.ReadAllText(file), JsonOptions);
        }

        public void Save(ScriptingTemplate template)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (string.IsNullOrWhiteSpace(template.Id)) template.Id = Guid.NewGuid().ToString("N");
            template.UpdatedAt = DateTime.UtcNow;
            _paths.EnsureDirectories();
            string json = JsonSerializer.Serialize(template, JsonOptions);
            File.WriteAllText(GetTemplatePath(template.Id), json);
        }

        public void Delete(string id)
        {
            string file = GetTemplatePath(id);
            if (File.Exists(file)) File.Delete(file);
        }

        public ScriptingTemplate Duplicate(string id, string newName)
        {
            var source = GetById(id) ?? throw new FileNotFoundException($"Plantilla no encontrada: {id}");
            string raw = JsonSerializer.Serialize(source, JsonOptions);
            var copy = JsonSerializer.Deserialize<ScriptingTemplate>(raw, JsonOptions);
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = string.IsNullOrWhiteSpace(newName) ? $"{source.Name} (Copia)" : newName;
            copy.CreatedAt = DateTime.UtcNow;
            copy.UpdatedAt = DateTime.UtcNow;
            Save(copy);
            return copy;
        }

        public void Export(string id, string destinationPath)
        {
            var template = GetById(id) ?? throw new FileNotFoundException($"Plantilla no encontrada: {id}");
            string json = JsonSerializer.Serialize(template, JsonOptions);
            File.WriteAllText(destinationPath, json);
        }

        public ScriptingTemplate Import(string sourcePath)
        {
            string json = File.ReadAllText(sourcePath);
            var template = JsonSerializer.Deserialize<ScriptingTemplate>(json, JsonOptions)
                ?? throw new InvalidDataException("El archivo JSON no contiene una plantilla válida.");

            if (string.IsNullOrWhiteSpace(template.Id) || GetById(template.Id) != null)
            {
                template.Id = Guid.NewGuid().ToString("N");
            }
            Save(template);
            return template;
        }

        private string GetTemplatePath(string id)
        {
            string safe = string.Concat((id ?? string.Empty).Split(Path.GetInvalidFileNameChars()));
            return Path.Combine(_paths.TemplatesDirectory, $"{safe}.json");
        }
    }
}
