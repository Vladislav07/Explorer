using System;
using System.IO;

namespace SolidPilot.ApplicationHost.Persistence
{
    public static class DatabasePaths
    {
        public const string DefaultFileName = "solidpilot.db";
        public const string TestPathEnvironmentVariable = "SOLIDPILOT_DB_PATH";

        public static string GetDefaultDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot");
        }

        public static string GetDefaultDatabasePath()
        {
            return Path.Combine(GetDefaultDirectory(), DefaultFileName);
        }

        public static string ResolveDatabasePath()
        {
            // Non-secret path override used only to isolate automated test databases from user's real history.
            string overridePath = Environment.GetEnvironmentVariable(TestPathEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return Path.GetFullPath(overridePath.Trim());
            }

            return GetDefaultDatabasePath();
        }

        public static void EnsureDirectoryFor(string databasePath)
        {
            string dir = Path.GetDirectoryName(databasePath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                throw new InvalidOperationException("Database path must include a directory.");
            }

            Directory.CreateDirectory(dir);
        }
    }
}
