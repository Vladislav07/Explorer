using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace SolidPilot.ApplicationHost.Security
{
    /// <summary>
    /// Windows Credential Manager Generic Credentials access for the current Windows user.
    /// Keys are never written to files, logs, command lines, SQLite or IPC responses.
    /// </summary>
    public static class WindowsCredentialStore
    {
        public const string CredentialTargetName = "SolidPilot.Kimi.ApiKey";

        // Isolated target name used ONLY by automated mock tests so a real user key is never read or modified.
        public const string TestCredentialTargetName = "SolidPilot.Kimi.ApiKey.Tests";

        private static string EffectiveTargetName
        {
            get
            {
                // Whitelist-only selection: no arbitrary target names can be injected.
                string requested = Environment.GetEnvironmentVariable("SOLIDPILOT_CRED_TARGET");
                return requested == TestCredentialTargetName ? TestCredentialTargetName : CredentialTargetName;
            }
        }

        private const uint CRED_TYPE_GENERIC = 1;
        private const uint CRED_PERSIST_LOCAL_MACHINE = 2;
        private const int ERROR_NOT_FOUND = 1168;
        private const int MaxBlobBytes = 2500;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetAlias;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite([In] ref CREDENTIAL credential, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string targetName, uint type, uint reservedFlag, out IntPtr credentialPtr);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string targetName, uint type, uint flags);

        [DllImport("advapi32.dll", SetLastError = false)]
        private static extern void CredFree(IntPtr cred);

        public static void SaveApiKey(string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new ArgumentException("API-ключ не может быть пустым.", nameof(apiKey));
            }

            byte[] blob = Encoding.UTF8.GetBytes(apiKey.Trim());
            if (blob.Length == 0 || blob.Length > MaxBlobBytes)
            {
                throw new ArgumentException("Недопустимая длина API-ключа.", nameof(apiKey));
            }

            IntPtr ptr = Marshal.AllocHGlobal(blob.Length);
            try
            {
                Marshal.Copy(blob, 0, ptr, blob.Length);
                var cred = new CREDENTIAL
                {
                    Flags = 0,
                    Type = CRED_TYPE_GENERIC,
                    TargetName = EffectiveTargetName,
                    Comment = "SolidPilot KIMI.AI API key",
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = ptr,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    AttributeCount = 0,
                    Attributes = IntPtr.Zero,
                    TargetAlias = null,
                    UserName = "kimi-api"
                };

                if (!CredWrite(ref cred, 0))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось сохранить ключ в Windows Credential Manager.");
                }
            }
            finally
            {
                // Wipe native buffer before freeing.
                byte[] zeros = new byte[blob.Length];
                Marshal.Copy(zeros, 0, ptr, zeros.Length);
                Marshal.FreeHGlobal(ptr);
                Array.Clear(blob, 0, blob.Length);
            }
        }

        public static string ReadApiKey()
        {
            IntPtr credPtr = IntPtr.Zero;
            try
            {
                if (!CredRead(EffectiveTargetName, CRED_TYPE_GENERIC, 0, out credPtr))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_NOT_FOUND)
                    {
                        return null;
                    }

                    throw new Win32Exception(err, "Не удалось прочитать ключ из Windows Credential Manager.");
                }

                CREDENTIAL cred = Marshal.PtrToStructure<CREDENTIAL>(credPtr);
                if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0)
                {
                    return null;
                }

                int size = (int)cred.CredentialBlobSize;
                if (size > MaxBlobBytes * 2)
                {
                    throw new Win32Exception(ERROR_NOT_FOUND, "Повреждён размер сохранённого ключа в Credential Manager.");
                }

                byte[] bytes = new byte[size];
                try
                {
                    Marshal.Copy(cred.CredentialBlob, bytes, 0, size);
                    return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                }
                finally
                {
                    Array.Clear(bytes, 0, bytes.Length);
                }
            }
            finally
            {
                if (credPtr != IntPtr.Zero)
                {
                    CredFree(credPtr);
                }
            }
        }

        public static bool HasApiKey()
        {
            return ReadApiKey() != null;
        }

        /// <summary>Returns true if an existing key was removed; false if no key was stored.</summary>
        public static bool DeleteApiKey()
        {
            if (!CredDelete(EffectiveTargetName, CRED_TYPE_GENERIC, 0))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_NOT_FOUND)
                {
                    return false;
                }

                throw new Win32Exception(err, "Не удалось удалить ключ из Windows Credential Manager.");
            }

            return true;
        }
    }
}
