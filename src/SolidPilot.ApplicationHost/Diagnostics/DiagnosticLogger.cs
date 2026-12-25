using System;
using System.IO;
using System.Text;

namespace SolidPilot.ApplicationHost.Diagnostics
{
    /// <summary>
    /// Minimal local diagnostic journal for technical errors (category, HTTP status, provider error type, error class).
    /// Never writes API keys, Authorization headers or full prompt/conversation content.
    /// </summary>
    public static class DiagnosticLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private static readonly object Sync = new object();
        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SolidPilot",
            "logs");
        private static readonly string LogPath = Path.Combine(LogDirectory, "host-diagnostics.log");

        public static string CurrentLogPath => LogPath;

        public static void Write(string eventName, string category, int? statusCode, string detail)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(LogDirectory);
                    var info = new FileInfo(LogPath);
                    if (info.Exists && info.Length > MaxLogBytes)
                    {
                        File.WriteAllText(LogPath, string.Empty, Encoding.UTF8);
                    }

                    string safeDetail = Sanitize(detail);
                    string line = string.Format(
                        "{0:O}\t{1}\tcat={2}\tstatus={3}\t{4}{5}",
                        DateTime.UtcNow,
                        Sanitize(eventName),
                        Sanitize(category),
                        statusCode.HasValue ? statusCode.Value.ToString() : "-",
                        safeDetail,
                        Environment.NewLine);

                    File.AppendAllText(LogPath, line, Encoding.UTF8);
                }
            }
            catch
            {
                // Diagnostic logging must never crash application operations.
            }
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string s = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return s.Length > 300 ? s.Substring(0, 300) : s;
        }
    }
}
