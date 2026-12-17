using System;
using System.IO;
using System.Text;

namespace EssentiaLX.Core.Storage
{
    public sealed class FileLogger
    {
        private readonly AppDataPaths _paths;
        private readonly object _sync = new object();

        public FileLogger(AppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }

        public void Info(string message) => Write("INFO", message, null);
        public void Warn(string message) => Write("WARN", message, null);
        public void Error(string message, Exception ex = null) => Write("ERROR", message, ex);

        private void Write(string level, string message, Exception ex)
        {
            try
            {
                lock (_sync)
                {
                    _paths.EnsureDirectories();
                    string file = Path.Combine(_paths.LogsDirectory, $"essentialx-{DateTime.UtcNow:yyyyMMdd}.log");
                    var sb = new StringBuilder();
                    sb.AppendFormat("[{0:yyyy-MM-dd HH:mm:ss.fff} UTC] [{1}] {2}", DateTime.UtcNow, level, message);
                    sb.AppendLine();
                    if (ex != null)
                    {
                        sb.AppendLine(ex.ToString());
                    }
                    File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
                // Nunca propagar errores de logging al host de SSMS.
            }
        }
    }
}
