using System;

namespace SolidPilot.ApplicationHost.Persistence
{
    public sealed class ConversationPersistenceException : Exception
    {
        public string Code { get; }

        public ConversationPersistenceException(string code, string message, Exception innerException = null)
            : base(message, innerException)
        {
            Code = code;
        }
    }

    internal static class PersistenceSqlHelper
    {
        public static object Db(string value)
        {
            return value == null ? (object)DBNull.Value : value;
        }

        public static string Str(Microsoft.Data.Sqlite.SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        public static string NormalizeId(string id, string fieldName)
        {
            if (!Guid.TryParse(id, out Guid parsed))
            {
                throw new ConversationPersistenceException("InvalidId", "Некорректный идентификатор " + fieldName + " (ожидается GUID).");
            }

            return parsed.ToString("D").ToLowerInvariant();
        }

        public static string SafeShort(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            string s = value.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > maxChars ? s.Substring(0, maxChars) : s;
        }
    }
}
