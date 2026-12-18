using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EssentiaLX.Core.Models;

namespace EssentiaLX.Core.Storage
{
    public sealed class TrackingSessionRepository
    {
        private const string ManifestFileName = "session.json";
        private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly AppDataPaths _paths;
        public AppDataPaths Paths => _paths;

        public TrackingSessionRepository(AppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public string SaveCompletedSession(
            TrackingSessionManifest manifest,
            IReadOnlyDictionary<string, string> beforeScriptsByUniqueKey,
            IReadOnlyDictionary<string, string> afterScriptsByUniqueKey)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            _paths.EnsureDirectories();

            string baseFolder = BuildUniqueSessionFolderName(manifest.Name, manifest.StoppedAtUtc);
            manifest.FolderName = baseFolder;

            string sessionDir = _paths.GetTrackingSessionDirectory(baseFolder);
            string beforeDir = Path.Combine(sessionDir, "before");
            string afterDir = Path.Combine(sessionDir, "after");
            string queriesDir = Path.Combine(sessionDir, "queries");

            Directory.CreateDirectory(beforeDir);
            Directory.CreateDirectory(afterDir);
            Directory.CreateDirectory(queriesDir);

            foreach (var entry in manifest.AffectedObjects)
            {
                string key = entry.BuildUniqueKey();
                string safeFileBase = BuildObjectScriptFileName(entry);

                if (entry.ExecutedQueries != null && entry.ExecutedQueries.Count > 0)
                {
                    string rel = Path.Combine("queries", safeFileBase);
                    entry.QueriesRelativeFile = rel;
                    string fullPath = Path.Combine(sessionDir, rel);
                    File.WriteAllText(fullPath, FormatTableQueriesFile(entry), Utf8WithBom);
                }

                bool hasBeforeAfter = entry.ObjectType != TrackedObjectType.Table || entry.HasDdlChanges;
                if (hasBeforeAfter)
                {
                    string beforeRel = Path.Combine("before", safeFileBase);
                    string afterRel = Path.Combine("after", safeFileBase);
                    entry.BeforeScriptRelativeFile = beforeRel;
                    entry.AfterScriptRelativeFile = afterRel;

                    string beforeContent = beforeScriptsByUniqueKey != null && beforeScriptsByUniqueKey.TryGetValue(key, out string b)
                        ? (b ?? string.Empty)
                        : string.Empty;
                    string afterContent = afterScriptsByUniqueKey != null && afterScriptsByUniqueKey.TryGetValue(key, out string a)
                        ? (a ?? string.Empty)
                        : string.Empty;

                    File.WriteAllText(Path.Combine(sessionDir, beforeRel), beforeContent, Utf8WithBom);
                    File.WriteAllText(Path.Combine(sessionDir, afterRel), afterContent, Utf8WithBom);
                }
            }

            string manifestPath = Path.Combine(sessionDir, ManifestFileName);
            string json = JsonSerializer.Serialize(manifest, JsonOptions);
            File.WriteAllText(manifestPath, json, Utf8WithBom);

            return sessionDir;
        }

        public IReadOnlyList<TrackingSessionManifest> GetAllSessions()
        {
            _paths.EnsureDirectories();
            var list = new List<TrackingSessionManifest>();

            if (!Directory.Exists(_paths.TrackingDirectory))
            {
                return list;
            }

            foreach (string dir in Directory.GetDirectories(_paths.TrackingDirectory))
            {
                string folderName = Path.GetFileName(dir);
                if (string.Equals(folderName, "_active", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string manifestPath = Path.Combine(dir, ManifestFileName);
                if (!File.Exists(manifestPath)) continue;

                try
                {
                    string json = File.ReadAllText(manifestPath);
                    var manifest = JsonSerializer.Deserialize<TrackingSessionManifest>(json, JsonOptions);
                    if (manifest != null)
                    {
                        if (string.IsNullOrWhiteSpace(manifest.FolderName))
                        {
                            manifest.FolderName = folderName;
                        }
                        list.Add(manifest);
                    }
                }
                catch
                {
                    // Omitir carpetas corruptas sin interrumpir la carga de sesiones.
                }
            }

            return list
                .OrderByDescending(s => s.StoppedAtUtc)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public string GetSessionFolderPath(TrackingSessionManifest session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.FolderName))
            {
                return _paths.TrackingDirectory;
            }
            return Path.Combine(_paths.TrackingDirectory, session.FolderName);
        }

        public string ReadBeforeScript(TrackingSessionManifest session, TrackedObjectEntry entry)
        {
            return ReadRelativeFile(session, entry?.BeforeScriptRelativeFile);
        }

        public string ReadAfterScript(TrackingSessionManifest session, TrackedObjectEntry entry)
        {
            return ReadRelativeFile(session, entry?.AfterScriptRelativeFile);
        }

        public string ReadTableQueriesFile(TrackingSessionManifest session, TrackedObjectEntry entry)
        {
            string fromDisk = ReadRelativeFile(session, entry?.QueriesRelativeFile);
            if (!string.IsNullOrEmpty(fromDisk))
            {
                return fromDisk;
            }
            return entry != null ? FormatTableQueriesFile(entry) : string.Empty;
        }

        public void DeleteSession(TrackingSessionManifest session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.FolderName)) return;
            string dir = GetSessionFolderPath(session);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        private string ReadRelativeFile(TrackingSessionManifest session, string relativePath)
        {
            if (session == null || string.IsNullOrWhiteSpace(relativePath)) return string.Empty;
            string fullPath = Path.Combine(GetSessionFolderPath(session), relativePath);
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : string.Empty;
        }

        private string BuildUniqueSessionFolderName(string sessionName, DateTime timestampUtc)
        {
            string cleanName = AppDataPaths.SanitizeSafeFileName(string.IsNullOrWhiteSpace(sessionName) ? "Sesion" : sessionName.Trim());
            if (string.IsNullOrWhiteSpace(cleanName)) cleanName = "Sesion";

            string baseCandidate = $"{cleanName}_{timestampUtc.ToLocalTime():yyyyMMdd_HHmmss}";
            string candidate = baseCandidate;
            int counter = 2;
            while (Directory.Exists(Path.Combine(_paths.TrackingDirectory, candidate)))
            {
                candidate = $"{baseCandidate}_{counter}";
                counter++;
            }
            return candidate;
        }

        private static string BuildObjectScriptFileName(TrackedObjectEntry entry)
        {
            string dbPart = string.IsNullOrWhiteSpace(entry.Database) ? "default" : AppDataPaths.SanitizeSafeFileName(entry.Database);
            string schemaPart = string.IsNullOrWhiteSpace(entry.Schema) ? "dbo" : AppDataPaths.SanitizeSafeFileName(entry.Schema);
            string parentPart = string.IsNullOrWhiteSpace(entry.ParentObjectName)
                ? string.Empty
                : AppDataPaths.SanitizeSafeFileName(entry.ParentObjectName) + ".";
            string namePart = AppDataPaths.SanitizeSafeFileName(entry.Name);
            return $"{dbPart}.{schemaPart}.{parentPart}{namePart}_{entry.ObjectType}.sql";
        }

        public static string FormatTableQueriesFile(TrackedObjectEntry entry)
        {
            if (entry?.ExecutedQueries == null || entry.ExecutedQueries.Count == 0)
            {
                return "-- No hay sentencias DML registradas para esta tabla.";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"-- Tabla: {entry.DisplayName}");
            sb.AppendLine($"-- Total de consultas DML ejecutadas: {entry.ExecutedQueries.Count}");
            sb.AppendLine();

            for (int i = 0; i < entry.ExecutedQueries.Count; i++)
            {
                var q = entry.ExecutedQueries[i];
                sb.AppendLine($"-- [{i + 1}] {q.ExecutedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {q.Operation.ToString().ToUpperInvariant()}");
                sb.AppendLine((q.SqlText ?? string.Empty).Trim());
                sb.AppendLine("GO");
                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }
    }
}
