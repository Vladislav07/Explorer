using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.ApplicationHost.Integration
{
    public static class PilPairingConsentModes
    {
        public const string TestOnly = "TestOnly";
        public const string UserApproved = "UserApproved";
    }

    /// <summary>
    /// Consent abstraction separating explicit user approval (real Pairing, NOT implemented in G-4)
    /// from the isolated TestOnly provider on SolidPilot.Test.* pipes.
    /// </summary>
    public interface IPairingConsentProvider
    {
        bool HasExplicitConsent(string adapterId, string consentMode);
    }

    /// <summary>
    /// TestOnly consent provider: hard-confined to pipes whose name starts with "SolidPilot.Test." and to TestOnly mode.
    /// Cannot ever grant UserApproved consent. Does NOT imitate real Pairing (OQ-V1-04).
    /// </summary>
    public sealed class TestOnlyPairingConsentProvider : IPairingConsentProvider
    {
        private readonly string _pipeName;

        public TestOnlyPairingConsentProvider(string pipeName)
        {
            if (string.IsNullOrEmpty(pipeName) || !pipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
            {
                throw new ArgumentException("TestOnlyPairingConsentProvider is allowed only on SolidPilot.Test.* pipes.", nameof(pipeName));
            }

            _pipeName = pipeName;
        }

        public bool HasExplicitConsent(string adapterId, string consentMode)
        {
            return string.Equals(consentMode, PilPairingConsentModes.TestOnly, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(adapterId);
        }
    }

    /// <summary>
    /// In-memory-only PairingGrant model for Foundation G-4 test boundaries.
    /// OQ-V1-03 parameters: 256-bit grant (32 bytes CSPRNG, Base64URL without padding), TTL 5 minutes (300 s),
    /// one-time atomic redemption. Unredeemed grants live ONLY in process memory and disappear on process exit.
    /// Real PairingGrant issuance to users and real Pairing are NOT implemented (OQ-V1-04, task G-4 §10).
    /// This class has NO repository reference and physically CANNOT create or modify rows in PilAdapters.
    /// </summary>
    public sealed class PilPairingService
    {
        public const int PairingGrantTtlSeconds = 300; // 5 minutes per approved OQ-V1-03

        private sealed class UnredeemedGrant
        {
            public string AdapterId;
            public DateTimeOffset ExpiresAtUtc;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, UnredeemedGrant> _grants = new Dictionary<string, UnredeemedGrant>(StringComparer.Ordinal);
        private readonly string _pipeName;
        private readonly bool _testMode;
        private readonly IPairingConsentProvider _consentProvider;
        private readonly Func<DateTimeOffset> _clock;

        public PilPairingService(
            string pipeName,
            IPairingConsentProvider consentProvider = null,
            Func<DateTimeOffset> clock = null,
            bool testMode = false)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
            }

            if (testMode && !pipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
            {
                throw new ArgumentException("TestMode PairingService is allowed only on SolidPilot.Test.* pipes.", nameof(pipeName));
            }

            _pipeName = pipeName;
            _testMode = testMode;
            _consentProvider = consentProvider;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public string PipeName => _pipeName;

        /// <summary>
        /// Generates a test-only 256-bit PairingGrant (32 CSPRNG bytes, Base64URL without padding) in memory.
        /// Refuses outside explicit test mode and requires TestOnly consent. Never creates a PilAdapters record.
        /// </summary>
        public Task<string> CreateTestOnlyGrantAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_testMode)
            {
                throw new PilIntegrationException(PilIntegrationErrorCodes.PairingConsentDenied, "Grant generation is allowed only in TestOnly mode.");
            }

            if (string.IsNullOrWhiteSpace(adapterId))
            {
                throw new ArgumentException("AdapterId must not be empty.", nameof(adapterId));
            }

            if (_consentProvider == null || !_consentProvider.HasExplicitConsent(adapterId, PilPairingConsentModes.TestOnly))
            {
                throw new PilIntegrationException(PilIntegrationErrorCodes.PairingConsentDenied, "TestOnly consent provider did not approve.");
            }

            string token = PilCryptoPrimitives.GenerateBase64UrlRandom32();
            byte[] hash = ComputeTokenHash(token);
            string key = Convert.ToBase64String(hash);

            DateTimeOffset expiresAt = _clock().AddSeconds(PairingGrantTtlSeconds);
            lock (_gate)
            {
                // Clean already-expired grants opportunistically to bound memory.
                var expiredKeys = new List<string>();
                foreach (KeyValuePair<string, UnredeemedGrant> kv in _grants)
                {
                    if (_clock() >= kv.Value.ExpiresAtUtc)
                    {
                        expiredKeys.Add(kv.Key);
                    }
                }
                foreach (string k in expiredKeys) _grants.Remove(k);

                _grants[key] = new UnredeemedGrant { AdapterId = adapterId, ExpiresAtUtc = expiresAt };
            }

            return Task.FromResult(token);
        }

        /// <summary>
        /// Atomically redeems a grant at most once for the matching AdapterId with matching consent mode.
        /// Rejects unknown/already-used grants (PairingGrantInvalid), expired grants (PairingGrantExpired, TTL 5 min)
        /// and missing/negative consent (PairingConsentDenied). Never writes to PilAdapters.
        /// </summary>
        public Task RedeemAsync(string token, string adapterId, string consentMode, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(adapterId))
            {
                throw new PilIntegrationException(PilIntegrationErrorCodes.PairingGrantInvalid, "Grant token and AdapterId must be non-empty.");
            }

            // Consent check happens before consuming the grant so rejected consent never burns a grant.
            if (_consentProvider == null || !_consentProvider.HasExplicitConsent(adapterId, consentMode))
            {
                throw new PilIntegrationException(PilIntegrationErrorCodes.PairingConsentDenied, "Explicit pairing consent is required.");
            }

            string key;
            try
            {
                byte[] raw = PilCryptoPrimitives.DecodeBase64UrlCanonical(token);
                if (raw.Length != 32) throw new FormatException("Grant length is not 32 bytes.");
                key = Convert.ToBase64String(ComputeTokenHash(token));
            }
            catch (Exception)
            {
                throw new PilIntegrationException(PilIntegrationErrorCodes.PairingGrantInvalid, "Malformed grant token.");
            }

            lock (_gate)
            {
                UnredeemedGrant record;
                if (!_grants.TryGetValue(key, out record))
                {
                    throw new PilIntegrationException(PilIntegrationErrorCodes.PairingGrantInvalid, "Grant is unknown, already used or expired.");
                }

                if (_clock() >= record.ExpiresAtUtc)
                {
                    _grants.Remove(key);
                    throw new PilIntegrationException(PilIntegrationErrorCodes.PairingGrantExpired, "Grant expired (TTL exceeded).");
                }

                if (!string.Equals(record.AdapterId, adapterId, StringComparison.Ordinal))
                {
                    // Binding to AdapterId: do not consume a valid grant presented for a different AdapterId.
                    throw new PilIntegrationException(PilIntegrationErrorCodes.PairingGrantInvalid, "Grant is bound to a different AdapterId.");
                }

                // Atomic one-time consumption inside lock.
                _grants.Remove(key);
                return Task.CompletedTask;
            }
        }

        private static byte[] ComputeTokenHash(string token)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(token);
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(bytes);
            }
        }
    }
}
