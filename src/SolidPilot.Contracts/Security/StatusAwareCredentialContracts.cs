using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Contracts.Security
{
    /// <summary>
    /// Four mutually exclusive credential-item states (P-4.1.1 Fix B / Fix A).
    /// NotFound is produced ONLY on a proven missing record (e.g. Win32 ERROR_NOT_FOUND=1168), never from a generic catch.
    /// </summary>
    public enum CredentialItemStatus
    {
        Found = 0,
        NotFound = 1,
        Unavailable = 2,
        Invalid = 3
    }

    /// <summary>
    /// Immutable result of a status-aware credential read. Carries raw bytes only on Found (defensive copy).
    /// Diagnostics never include blob content.
    /// </summary>
    public sealed class CredentialItemReadResult
    {
        private readonly byte[] _blob;

        private CredentialItemReadResult(CredentialItemStatus status, byte[] blob)
        {
            Status = status;
            _blob = blob != null ? (byte[])blob.Clone() : null;
        }

        public CredentialItemStatus Status { get; }
        public int ByteLength => _blob != null ? _blob.Length : 0;

        public byte[] GetBlobCopy()
        {
            return _blob != null ? (byte[])_blob.Clone() : null;
        }

        public static CredentialItemReadResult Found(byte[] blob)
        {
            if (blob == null) throw new ArgumentNullException(nameof(blob));
            return new CredentialItemReadResult(CredentialItemStatus.Found, blob);
        }

        public static CredentialItemReadResult NotFound()
        {
            return new CredentialItemReadResult(CredentialItemStatus.NotFound, null);
        }

        public static CredentialItemReadResult Unavailable()
        {
            return new CredentialItemReadResult(CredentialItemStatus.Unavailable, null);
        }

        public static CredentialItemReadResult Invalid()
        {
            return new CredentialItemReadResult(CredentialItemStatus.Invalid, null);
        }
    }

    /// <summary>
    /// Status-aware raw credential backend (variable-length byte blobs) implemented by WindowsCredentialBackend
    /// and by in-memory fakes in isolated tests. Distinct from ICredentialBackend (which is strictly 32-byte blobs)
    /// so existing ICredentialBackend implementations never break (minimal backward-compatible interface extension).
    /// </summary>
    public interface ICredentialStatusBackend
    {
        /// <summary>Returns Found/NotFound/Unavailable (Invalid only for corrupted native pointer/size structures). Never throws for backend IO errors.</summary>
        CredentialItemReadResult ReadBlobWithStatus(string targetName);

        /// <summary>Writes exact byte length of blob. Returns false on failure; never reports failure as NotFound.</summary>
        bool WriteBlobWithStatus(string targetName, byte[] blob, string userName);
    }

    /// <summary>Optional status-aware extension for ISecretStore32 (AddIn secret store). Existing ISecretStore32 stays unchanged.</summary>
    public interface IAdapterSecretStatusStore
    {
        Task<CredentialItemReadResult> ReadSecretStatusAsync(string adapterId, CancellationToken cancellationToken);
    }

    /// <summary>Separate minimal contract for persistent AddIn AdapterId (never mixes AdapterId with AdapterSecret storage).</summary>
    public interface IAdapterIdentityStore
    {
        /// <summary>Returns Found (with 36-byte canonical lowercase GUID text), NotFound (proven absent), Unavailable (read error), or Invalid (corrupt value).</summary>
        Task<CredentialItemReadResult> ReadIdentityAsync(CancellationToken cancellationToken);

        /// <summary>Writes canonical lowercase AdapterId GUID and verifies via read-back; returns true ONLY when persisted and verified.</summary>
        Task<bool> SaveIdentityAsync(string adapterId, CancellationToken cancellationToken);
    }

    public static class AdapterIdentityRecordCodec
    {
        public const int EncodedLength = 36; // 36 ASCII chars of canonical lowercase 'D' GUID

        public static byte[] EncodeCanonicalGuid(string canonicalGuid)
        {
            string c = RequireCanonicalGuid(canonicalGuid);
            return Encoding.ASCII.GetBytes(c);
        }

        public static bool TryDecodeCanonicalGuid(byte[] blob, out string canonicalGuid)
        {
            canonicalGuid = null;
            if (blob == null || blob.Length != EncodedLength) return false;
            for (int i = 0; i < blob.Length; i++)
                if (blob[i] < 0x20 || blob[i] > 0x7E) return false;

            string text;
            try { text = Encoding.ASCII.GetString(blob, 0, blob.Length); }
            catch { return false; }

            Guid g;
            if (!Guid.TryParseExact(text, "D", out g) || g == Guid.Empty) return false;
            if (!string.Equals(text, g.ToString("D"), StringComparison.Ordinal)) return false;
            canonicalGuid = text;
            return true;
        }

        public static string RequireCanonicalGuid(string value)
        {
            Guid g;
            if (string.IsNullOrEmpty(value) || !Guid.TryParseExact(value, "D", out g) || g == Guid.Empty
                || !string.Equals(value, g.ToString("D"), StringComparison.Ordinal))
                throw new ArgumentException("Value must be a non-empty canonical lowercase 'D' GUID.", nameof(value));
            return value;
        }

        public static bool IsCanonicalGuid(string value)
        {
            try { RequireCanonicalGuid(value); return true; }
            catch { return false; }
        }
    }

    /// <summary>
    /// Shared reader that maps an ISecretStore32 to the 4 explicit states without ever deriving NotFound from catch.
    /// Uses IAdapterSecretStatusStore when available (production AddInCredentialSecretStore does implement it).
    /// For legacy ISecretStore32-only stores (in-memory test doubles): exceptions and non-32 lengths are NEVER NotFound.
    /// </summary>
    public static class AdapterSecretStatusReader
    {
        public static async Task<CredentialItemReadResult> ReadAsync(ISecretStore32 store, string adapterId, CancellationToken cancellationToken)
        {
            if (store == null || string.IsNullOrWhiteSpace(adapterId))
                return CredentialItemReadResult.Unavailable();

            var statusStore = store as IAdapterSecretStatusStore;
            if (statusStore != null)
            {
                CredentialItemReadResult r;
                try { r = await statusStore.ReadSecretStatusAsync(adapterId, cancellationToken).ConfigureAwait(false); }
                catch { return CredentialItemReadResult.Unavailable(); }

                return NormalizeSecretResult(r);
            }

            byte[] legacy;
            try
            {
                legacy = await store.GetSecretAsync(adapterId, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                return CredentialItemReadResult.Unavailable(); // catch NEVER becomes NotFound
            }

            if (legacy == null) return CredentialItemReadResult.NotFound();
            if (legacy.Length != 32)
            {
                Array.Clear(legacy, 0, legacy.Length);
                return CredentialItemReadResult.Invalid();
            }
            CredentialItemReadResult found = CredentialItemReadResult.Found(legacy);
            Array.Clear(legacy, 0, legacy.Length);
            return found;
        }

        public static CredentialItemReadResult NormalizeSecretResult(CredentialItemReadResult r)
        {
            if (r == null) return CredentialItemReadResult.Unavailable();
            if (r.Status != CredentialItemStatus.Found) return r;
            if (r.ByteLength != 32) return CredentialItemReadResult.Invalid();
            byte[] copy = r.GetBlobCopy();
            if (copy == null || copy.Length != 32)
            {
                if (copy != null) Array.Clear(copy, 0, copy.Length);
                return CredentialItemReadResult.Invalid();
            }
            Array.Clear(copy, 0, copy.Length);
            return r;
        }
    }
}
