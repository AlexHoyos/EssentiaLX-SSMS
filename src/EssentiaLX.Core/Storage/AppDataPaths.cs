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
            Directory.CreateDirectory(LogsDirectory);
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
