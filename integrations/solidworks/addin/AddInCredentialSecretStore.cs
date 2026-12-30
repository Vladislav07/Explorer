using System;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Production AddIn-side secret store (32-byte AdapterSecret copy) using the shared Credential Manager backend.
    /// Writes to its OWN Credential Manager record ("SolidPilot.Pil.AddIn.Adapter.&lt;AdapterId&gt;"), separate from the Host's record.
    /// Tests must inject an in-memory fake ISecretStore32 or ICredentialBackend — P-4 never touches real CM.
    /// Threat-model note (OQ-V1-01): Credential Manager does not isolate from a malicious process running as the same Windows user.
    /// </summary>
    public sealed class AddInCredentialSecretStore : ISecretStore32
    {
        private readonly ICredentialBackend _backend;

        public AddInCredentialSecretStore(ICredentialBackend backend = null)
        {
            _backend = backend ?? new WindowsCredentialBackend();
        }

        public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId)) return Task.FromResult<byte[]>(null);
            try
            {
                byte[] b = _backend.ReadCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId));
                if (b == null || b.Length != 32) return Task.FromResult<byte[]>(null);
                byte[] copy = (byte[])b.Clone();
                Array.Clear(b, 0, b.Length);
                return Task.FromResult(copy);
            }
            catch
            {
                return Task.FromResult<byte[]>(null); // Fail-Closed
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
