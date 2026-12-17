using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EssentiaLX.Core.Storage
{
    public sealed class AppDataPaths
    {
        public string RootDirectory { get; }
        public string TemplatesDirectory => Path.Combine(RootDirectory, "templates");
        public string WorkspacesDirectory => Path.Combine(RootDirectory, "workspaces");
        public string WorkspaceScriptsDirectory => Path.Combine(WorkspacesDirectory, "scripts");
        public string LogsDirectory => Path.Combine(RootDirectory, "logs");
        public string SettingsFilePath => Path.Combine(RootDirectory, "settings.json");

        public AppDataPaths(string customRoot = null)
        {
            RootDirectory = string.IsNullOrWhiteSpace(customRoot)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EssentiaLX-SSMS")
                : customRoot;
            EnsureDirectories();
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(TemplatesDirectory);
            Directory.CreateDirectory(WorkspacesDirectory);
            Directory.CreateDirectory(WorkspaceScriptsDirectory);
            Directory.CreateDirectory(LogsDirectory);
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

        public string GetWorkspaceFilePath(string serverKey)
        {
            string normalized = (serverKey ?? "default").Trim().ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return Path.Combine(WorkspacesDirectory, $"{sb}.json");
            }
        }
    }
}
