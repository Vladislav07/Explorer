using System;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Production AddIn-side secret store (32-byte AdapterSecret copy) using the shared Credential Manager backend.
    /// Writes to its OWN Credential Manager record ("SolidPilot.Pil.AddIn.Adapter.&lt;AdapterId&gt;"), separate from the Host's record
    /// and separate from AdapterIdentityTarget.
    /// P-4.1.1 Fix B: implements IAdapterSecretStatusStore — distinguishes Found / NotFound / Unavailable / Invalid.
    /// NotFound is produced ONLY on a proven missing record (never from catch). Wrong blob length -> Invalid.
    /// Tests must inject an in-memory fake backend — tests never touch real CM.
    /// Threat-model note (OQ-V1-01): Credential Manager does not isolate from a malicious process running as the same Windows user.
    /// </summary>
    public sealed class AddInCredentialSecretStore : ISecretStore32, IAdapterSecretStatusStore
    {
        private readonly ICredentialBackend _backend;

        public AddInCredentialSecretStore(ICredentialBackend backend = null)
        {
            _backend = backend ?? new WindowsCredentialBackend();
        }

        public Task<CredentialItemReadResult> ReadSecretStatusAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId))
                return Task.FromResult(CredentialItemReadResult.Invalid());

            string target = CredentialManagerTargetNames.BuildAddInTarget(adapterId);
            var statusBackend = _backend as ICredentialStatusBackend;
            if (statusBackend != null)
            {
                CredentialItemReadResult r;
                try { r = statusBackend.ReadBlobWithStatus(target); }
                catch { return Task.FromResult(CredentialItemReadResult.Unavailable()); }

                if (r == null) return Task.FromResult(CredentialItemReadResult.Unavailable());
                if (r.Status != CredentialItemStatus.Found) return Task.FromResult(r);

                byte[] blob = r.GetBlobCopy();
                bool ok = blob != null && blob.Length == 32;
                if (blob != null) Array.Clear(blob, 0, blob.Length);
                return Task.FromResult(ok ? r : CredentialItemReadResult.Invalid());
            }

            // Legacy ICredentialBackend fallback (existing test doubles): catch -> Unavailable (NEVER NotFound).
            try
            {
                byte[] b = _backend.ReadCredentialBlob(target);
                if (b == null) return Task.FromResult(CredentialItemReadResult.NotFound());
                if (b.Length != 32)
                {
                    Array.Clear(b, 0, b.Length);
                    return Task.FromResult(CredentialItemReadResult.Invalid());
                }
                var found = CredentialItemReadResult.Found(b);
                Array.Clear(b, 0, b.Length);
                return Task.FromResult(found);
            }
            catch
            {
                return Task.FromResult(CredentialItemReadResult.Unavailable());
            }
        }

        public async Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId)) return null;
            try
            {
                CredentialItemReadResult r = await ReadSecretStatusAsync(adapterId, cancellationToken).ConfigureAwait(false);
                if (r == null || r.Status != CredentialItemStatus.Found) return null; // Fail-Closed on NotFound/Unavailable/Invalid
                return r.GetBlobCopy();
            }
            catch
            {
                return null; // legacy ISecretStore32 caller still sees Fail-Closed null; candidate mode uses ReadSecretStatusAsync
            }
        }

        public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId) || secret32 == null || secret32.Length != 32) return Task.FromResult(false);
            try
            {
                byte[] copy = (byte[])secret32.Clone();
                bool ok = _backend.WriteCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId), copy, adapterId);
                Array.Clear(copy, 0, copy.Length);
                return Task.FromResult(ok);
            }
            catch
            {
                return Task.FromResult(false);
            }
        }

        public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId)) return Task.FromResult(false);
            try
            {
                return Task.FromResult(_backend.DeleteCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId)));
            }
            catch
            {
                return Task.FromResult(false);
            }
        }
    }
}
