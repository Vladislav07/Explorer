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
}
