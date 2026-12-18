using System;
using System.IO;
using System.Text;

namespace EssentiaLX.Core.Storage
{
    public sealed class AppDataPaths
    {
        public string RootDirectory { get; }
        public string TemplatesDirectory => Path.Combine(RootDirectory, "templates");
        public string WorkspacesDirectory => Path.Combine(RootDirectory, "workspaces");
        public string WorkspaceScriptsDirectory => Path.Combine(WorkspacesDirectory, "scripts");
        public string TrackingDirectory => Path.Combine(RootDirectory, "tracking");
        public string LogsDirectory => Path.Combine(RootDirectory, "logs");
        public string SettingsFilePath => Path.Combine(RootDirectory, "settings.json");

        public AppDataPaths(string customRoot = null)
        {
            RootDirectory = string.IsNullOrWhiteSpace(customRoot)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EssentiaLX")
                : customRoot;
            EnsureDirectories();
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(TemplatesDirectory);
            Directory.CreateDirectory(WorkspacesDirectory);
            Directory.CreateDirectory(WorkspaceScriptsDirectory);
            Directory.CreateDirectory(TrackingDirectory);
            Directory.CreateDirectory(LogsDirectory);
        }

        public string GetTrackingSessionDirectory(string sessionFolderName)
        {
            string safe = SanitizeFileName(string.IsNullOrWhiteSpace(sessionFolderName) ? "session" : sessionFolderName);
            if (string.IsNullOrWhiteSpace(safe)) safe = "session";
            string dir = Path.Combine(TrackingDirectory, safe);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string SanitizeSafeFileName(string name)
        {
            return SanitizeFileName(name ?? string.Empty).Replace("\\", "_").Replace("/", "_").Replace(":", "_");
        }

        public static string NormalizeServerKey(string serverKey)
        {
            if (string.IsNullOrWhiteSpace(serverKey)) return "default";
            string trimmed = serverKey.Trim();
            int parenIdx = trimmed.IndexOf(" (", StringComparison.Ordinal);
            if (parenIdx > 0)
            {
                trimmed = trimmed.Substring(0, parenIdx).Trim();
            }
            return string.IsNullOrWhiteSpace(trimmed) ? "default" : trimmed;
        }

        public string GetWorkspaceFilePath(string serverKey)
        {
            string normalized = NormalizeServerKey(serverKey);
            string safe = SanitizeFileName(normalized).Replace("\\", "_").Replace("/", "_").Replace(":", "_");
            if (string.IsNullOrWhiteSpace(safe)) safe = "default";
            return Path.Combine(WorkspacesDirectory, $"{safe}.json");
        }

        public string GetWorkspaceScriptsDirectory(string workspaceId)
        {
            string safeWs = SanitizeFileName(string.IsNullOrWhiteSpace(workspaceId) ? "default" : workspaceId);
            string dir = Path.Combine(WorkspaceScriptsDirectory, safeWs);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public string GetWorkspaceScriptFilePath(string workspaceId, string scriptName)
        {
            string normalizedName = NormalizeSqlScriptFileName(scriptName);
            return Path.Combine(GetWorkspaceScriptsDirectory(workspaceId), normalizedName);
        }

        public static string NormalizeSqlScriptFileName(string scriptName)
        {
            string trimmed = (scriptName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                trimmed = $"Script_{DateTime.Now:yyyyMMdd_HHmmss}.sql";
            }

            string safe = SanitizeFileName(trimmed);
            if (string.IsNullOrWhiteSpace(safe))
            {
                safe = $"Script_{DateTime.Now:yyyyMMdd_HHmmss}.sql";
            }

            if (!safe.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                safe += ".sql";
            }

            return safe;
        }

        private static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }
            return sb.ToString().Trim();
        }
    }
}
