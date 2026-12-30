using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Contracts.Security
{
    /// <summary>
    /// 32-byte secret storage contract shared by Host (ApplicationHost) and AddIn (net48) implementations.
    /// In isolated P-4 tests only in-memory/fake implementations are used; real Credential Manager is never called by tests.
    /// </summary>
    public interface ISecretStore32
    {
        Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken);
        Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken);
        Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Seam over native Windows Credential Manager generic-credential calls so production store code can be
    /// exercised in offline tests against an in-memory fake backend without calling advapi32 at all.
    /// </summary>
    public interface ICredentialBackend
    {
        byte[] ReadCredentialBlob(string targetName);
        bool WriteCredentialBlob(string targetName, byte[] secret32, string userName);
        bool DeleteCredentialBlob(string targetName);
    }

    /// <summary>
    /// Deterministic Credential Manager target naming for the TWO separate records of the same AdapterSecret:
    /// Host keeps its own record under HostPrefix; AddIn keeps its own copy under AddInPrefix.
    /// Neither uses or touches SolidPilot.Kimi.ApiKey.
    /// </summary>
    public static class CredentialManagerTargetNames
    {
        public const string HostPrefix = "SolidPilot.Pil.Adapter.";
        public const string AddInPrefix = "SolidPilot.Pil.AddIn.Adapter.";

        public static string BuildHostTarget(string adapterId)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
                throw new ArgumentException("AdapterId must be non-empty.", nameof(adapterId));
            return HostPrefix + adapterId;
        }

        public static string BuildAddInTarget(string adapterId)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
                throw new ArgumentException("AdapterId must be non-empty.", nameof(adapterId));
            return AddInPrefix + adapterId;
        }
    }

    public static class SecretStoreSync
    {
        /// <summary>
        /// Saves a 32-byte secret and immediately verifies it by reading it back from the store for adapterId.
        /// Returns false on any exception or read-back mismatch (Fail-Closed).
        /// </summary>
        public static async Task<bool> SaveAndVerifyAsync(ISecretStore32 store, string adapterId, byte[] secret32, CancellationToken cancellationToken)
        {
            if (store == null || string.IsNullOrWhiteSpace(adapterId) || secret32 == null || secret32.Length != 32) return false;
            try
            {
                byte[] copy = (byte[])secret32.Clone();
                bool ok = await store.SaveSecretAsync(adapterId, copy, cancellationToken).ConfigureAwait(false);
                if (!ok) return false;
                byte[] back = await store.GetSecretAsync(adapterId, cancellationToken).ConfigureAwait(false);
                return back != null && back.Length == 32 && PilCryptoPrimitives.FixedTimeEquals(secret32, back);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Production Windows Credential Manager backend (CredReadW/CredWriteW/CredDeleteW generic credentials, 32-byte blobs).
    /// This class is NEVER invoked by P-4 tests — tests inject an in-memory fake ICredentialBackend.
    /// Threat-model boundary (OQ-V1-01): CM does not isolate secrets from a malicious process running as the same Windows user.
    /// </summary>
    public sealed class WindowsCredentialBackend : ICredentialBackend
    {
        private const uint CredTypeGeneric = 1;
        private const uint CredPersistLocalMachine = 2;
        private const int ErrorNotFound = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NativeCredential
        {
            public uint Flags;
            public uint Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        public byte[] ReadCredentialBlob(string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName)) throw new ArgumentException("TargetName required.", nameof(targetName));
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (!CredReadW(targetName, CredTypeGeneric, 0, out ptr))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorNotFound) return null;
                    throw new Win32Exception(err, "CredReadW failed for adapter target.");
                }

                NativeCredential c = (NativeCredential)Marshal.PtrToStructure(ptr, typeof(NativeCredential));
                if (c.CredentialBlobSize != 32 || c.CredentialBlob == IntPtr.Zero)
                    throw new InvalidDataException("Stored adapter secret blob is not 32 bytes.");
                byte[] bytes = new byte[32];
                Marshal.Copy(c.CredentialBlob, bytes, 0, 32);
                return bytes;
            }
            finally
            {
                if (ptr != IntPtr.Zero) CredFree(ptr);
            }
        }

        public bool WriteCredentialBlob(string targetName, byte[] secret32, string userName)
        {
            if (string.IsNullOrWhiteSpace(targetName)) throw new ArgumentException("TargetName required.", nameof(targetName));
            if (secret32 == null || secret32.Length != 32) throw new ArgumentException("Secret must be 32 bytes.", nameof(secret32));

            IntPtr blobPtr = Marshal.AllocHGlobal(32);
            try
            {
                Marshal.Copy(secret32, 0, blobPtr, 32);
                var c = new NativeCredential
                {
                    Flags = 0,
                    Type = CredTypeGeneric,
                    TargetName = targetName,
                    Comment = null,
                    CredentialBlobSize = 32,
                    CredentialBlob = blobPtr,
                    Persist = CredPersistLocalMachine,
                    AttributeCount = 0,
                    Attributes = IntPtr.Zero,
                    TargetAlias = null,
                    UserName = string.IsNullOrEmpty(userName) ? "SolidPilot" : userName
                };
                bool ok = CredWriteW(ref c, 0);
                return ok;
            }
            finally
            {
                for (int i = 0; i < 32; i++) Marshal.WriteByte(blobPtr, i, 0);
                Marshal.FreeHGlobal(blobPtr);
            }
        }

        public bool DeleteCredentialBlob(string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName)) throw new ArgumentException("TargetName required.", nameof(targetName));
            if (CredDeleteW(targetName, CredTypeGeneric, 0)) return true;
            return Marshal.GetLastWin32Error() == ErrorNotFound;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWriteW(ref NativeCredential credential, uint flags);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDeleteW(string targetName, uint type, uint flags);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);
    }
}
