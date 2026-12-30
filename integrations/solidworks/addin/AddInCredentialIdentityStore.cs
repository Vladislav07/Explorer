using System;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Production persistent AddIn AdapterId store (P-4.1.1 Fix A).
    /// Uses its OWN fixed versioned Credential Manager record ("SolidPilot.Pil.AddIn.AdapterIdentity.v1"),
    /// separate from AdapterSecret records and from Host/LLM records.
    /// Content is ONLY 36 ASCII bytes of canonical lowercase 'D' GUID — never a secret.
    /// NotFound comes ONLY from proven absence reported by ICredentialStatusBackend (Win32 1168), never from catch.
    /// Corrupted/non-canonical values return Invalid (caller must Fail-Closed, never auto-replace).
    /// </summary>
    public sealed class AddInCredentialIdentityStore : IAdapterIdentityStore
    {
        public const string TargetName = CredentialManagerTargetNames.AddInIdentityTarget;

        private readonly ICredentialStatusBackend _backend;

        public AddInCredentialIdentityStore(ICredentialStatusBackend backend = null)
        {
            _backend = backend ?? new WindowsCredentialBackend();
        }

        public Task<CredentialItemReadResult> ReadIdentityAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ReadIdentityCore());
        }

        public Task<bool> SaveIdentityAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AdapterIdentityRecordCodec.IsCanonicalGuid(adapterId))
                return Task.FromResult(false);

            byte[] bytes;
            try { bytes = AdapterIdentityRecordCodec.EncodeCanonicalGuid(adapterId); }
            catch { return Task.FromResult(false); }

            bool wrote;
            try { wrote = _backend.WriteBlobWithStatus(TargetName, bytes, "SolidPilot.AddIn"); }
            catch { wrote = false; }
            finally { Array.Clear(bytes, 0, bytes.Length); }

            if (!wrote) return Task.FromResult(false);

            // Read-back verification: identity is confirmed persisted ONLY if read-back yields exact same GUID.
            try
            {
                CredentialItemReadResult back = ReadIdentityCore();
                if (back == null || back.Status != CredentialItemStatus.Found) return Task.FromResult(false);
                byte[] backBytes = back.GetBlobCopy();
                string backId;
                bool ok = AdapterIdentityRecordCodec.TryDecodeCanonicalGuid(backBytes, out backId);
                if (backBytes != null) Array.Clear(backBytes, 0, backBytes.Length);
                return Task.FromResult(ok && string.Equals(backId, adapterId, StringComparison.Ordinal));
            }
            catch
            {
                return Task.FromResult(false);
            }
        }

        private CredentialItemReadResult ReadIdentityCore()
        {
            CredentialItemReadResult raw;
            try { raw = _backend.ReadBlobWithStatus(TargetName); }
            catch { return CredentialItemReadResult.Unavailable(); }

            if (raw == null) return CredentialItemReadResult.Unavailable();
            if (raw.Status == CredentialItemStatus.NotFound) return CredentialItemReadResult.NotFound();
            if (raw.Status == CredentialItemStatus.Unavailable) return CredentialItemReadResult.Unavailable();
            if (raw.Status != CredentialItemStatus.Found) return CredentialItemReadResult.Invalid();

            byte[] bytes = raw.GetBlobCopy();
            string id;
            bool ok = AdapterIdentityRecordCodec.TryDecodeCanonicalGuid(bytes, out id);
            if (bytes != null) Array.Clear(bytes, 0, bytes.Length);
            if (!ok) return CredentialItemReadResult.Invalid();

            return CredentialItemReadResult.Found(AdapterIdentityRecordCodec.EncodeCanonicalGuid(id));
        }
    }
}
