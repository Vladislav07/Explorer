using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.ApplicationHost.Security
{
    /// <summary>
    /// Abstraction for storing Adapter secrets (per OQ-V1-01 secrets belong in Windows Credential Manager
    /// at the stage of approved real Pairing, NOT on G-4).
    /// Security boundary note: Credential Manager (DPAPI user scope) does not isolate secrets from other
    /// processes running under the same Windows user account (threat model OQ-V1-01).
    /// At G-4 NO Windows Credential Manager implementation is created and CM is never called
    /// (per task G-4 §6/§10). Only this interface and pure target-name computation exist here;
    /// tests use an in-memory fake and deterministic test-only fixture vectors.
    /// </summary>
    public interface IAdapterSecretStore
    {
        /// <summary>
        /// Returns the 32-byte Adapter secret, or null if no secret is stored for AdapterId.
        /// Implementations return a copy; callers must not mutate store-owned buffers.
        /// </summary>
        Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Pure string helper for deterministic Credential Manager target names (used only when a real
    /// CM-backed store is later approved — G-4 performs no CM calls).
    /// </summary>
    public static class PilAdapterSecretTargets
    {
        public const string Prefix = "SolidPilot.Pil.Adapter.";

        public static string BuildTargetName(string adapterId)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
            {
                throw new ArgumentException("AdapterId must not be null, empty or whitespace.", nameof(adapterId));
            }

            return Prefix + adapterId;
        }
    }

    /// <summary>
    /// TEST FIXTURE ONLY: deterministic 32-byte test vector derived solely from public domain label + AdapterId.
    /// It is NOT a production secret and must never be used for a production Adapter or outside explicit
    /// SolidPilot.Test.* pipe test mode. Used so a child Host test process and the test client share the exact
    /// same in-memory test vector without passing secrets on a command line or touching Credential Manager.
    /// </summary>
    public static class PilTestSecretFixture
    {
        private const string Domain = "SolidPilot.Pil.G4.TestSecretVector.v1|";

        public static byte[] GetTestSecret(string adapterId)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
            {
                throw new ArgumentException("AdapterId must not be empty for a test fixture secret.", nameof(adapterId));
            }

            byte[] input = System.Text.Encoding.UTF8.GetBytes(Domain + adapterId);
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(input);
            }
        }

        public static byte[] GenerateRandomSecret32()
        {
            return RandomNumberGenerator.GetBytes(32);
        }
    }

    /// <summary>
    /// Write/delete extension used ONLY by the approved Pairing/Revoke coordinator in ApplicationHost.
    /// PilBridgeSession / PilHandshakeService keep using read-only IAdapterSecretStore.
    /// </summary>
    public interface IWritableAdapterSecretStore : IAdapterSecretStore
    {
        Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken);
        Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Production Host Credential Manager secret store (32-byte AdapterSecret) using the shared advapi32 backend.
    /// Separate record from AddIn (Host target prefix "SolidPilot.Pil.Adapter." vs AddIn "SolidPilot.Pil.AddIn.Adapter.").
    /// Tests must inject an in-memory fake ICredentialBackend; P-4 never calls real CM write/delete.
    /// </summary>
    public sealed class WindowsCredentialManagerAdapterSecretStore : IWritableAdapterSecretStore, Contracts.Security.ISecretStore32
    {
        private readonly Contracts.Security.ICredentialBackend _backend;

        public WindowsCredentialManagerAdapterSecretStore(Contracts.Security.ICredentialBackend backend = null)
        {
            _backend = backend ?? new Contracts.Security.WindowsCredentialBackend();
        }

        public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId)) return Task.FromResult<byte[]>(null);
            try
            {
                byte[] b = _backend.ReadCredentialBlob(PilAdapterSecretTargets.BuildTargetName(adapterId));
                if (b == null || b.Length != 32) return Task.FromResult<byte[]>(null);
                byte[] copy = (byte[])b.Clone();
                Array.Clear(b, 0, b.Length);
                return Task.FromResult(copy);
            }
            catch
            {
                return Task.FromResult<byte[]>(null); // Fail-Closed on CM read error
            }
        }

        public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(adapterId) || secret32 == null || secret32.Length != 32) return Task.FromResult(false);
            try
            {
                byte[] copy = (byte[])secret32.Clone();
                bool ok = _backend.WriteCredentialBlob(PilAdapterSecretTargets.BuildTargetName(adapterId), copy, adapterId);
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
                return Task.FromResult(_backend.DeleteCredentialBlob(PilAdapterSecretTargets.BuildTargetName(adapterId)));
            }
            catch
            {
                return Task.FromResult(false);
            }
        }
    }
}
