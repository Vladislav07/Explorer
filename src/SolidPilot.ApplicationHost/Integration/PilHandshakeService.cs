using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.ApplicationHost.Integration
{
    // Pure protocol primitives PilCryptoPrimitives live in SolidPilot.Contracts.Pil (netstandard2.0, C# 7.3, BCL-only)
    // so the future net48 AddIn uses the exact same HKDF-SHA256 / HMAC-SHA256 implementation.

    /// <summary>
    /// INTERNAL test-only secret store backed by deterministic public test vectors. Program.cs may instantiate it
    /// ONLY for pipe names starting with "SolidPilot.Test.". Never touches Windows Credential Manager.
    /// </summary>
    internal sealed class PilTestFixtureSecretStore : IAdapterSecretStore
    {
        public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] secret = string.IsNullOrWhiteSpace(adapterId) ? null : PilTestSecretFixture.GetTestSecret(adapterId);
            return Task.FromResult(secret);
        }
    }

    /// <summary>
    /// Host-side handshake service on test data for END-TO-END Host &lt;-&gt; AddIn authentication.
    /// Bridge (transport proxy) never receives the secret store and never computes these proofs.
    /// Proofs bind roles, nonces, IDs, ProtocolVersion and handshakeContextId (PilHello RequestId).
    /// Derives two independent directional keys via HKDF with the shared secret as IKM.
    /// Host-only component: stays in ApplicationHost because it reads IAdapterSecretStore and performs server trust flow.
    /// </summary>
    public sealed class PilHandshakeService
    {
        private readonly IAdapterSecretStore _secretStore;
        private readonly object _nonceGate = new object();
        private readonly HashSet<string> _recentServerNonces = new HashSet<string>(StringComparer.Ordinal);

        public PilHandshakeService(IAdapterSecretStore secretStore)
        {
            _secretStore = secretStore;
        }

        public PilHelloPayload ValidateHelloEnvelope(IpcEnvelope envelope)
        {
            PilMessageCodec.ValidateEnvelope(envelope);
            if (!string.Equals(envelope.MessageType, PilMessageTypes.PilHello, StringComparison.Ordinal))
                throw new IpcProtocolException(PilErrorCodes.PayloadTypeMismatch, "Expected PilHello in handshake step 1.");

            PilHelloPayload hello = PilMessageCodec.GetPayload<PilHelloPayload>(envelope);

            if (!string.Equals(hello.AdapterKind, "solidworks", StringComparison.Ordinal))
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "AdapterKind must be 'solidworks'.");
            if (string.IsNullOrWhiteSpace(hello.AdapterId))
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "AdapterId is required for trust evaluation.");
            if (string.IsNullOrWhiteSpace(hello.BridgeInstanceId))
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "BridgeInstanceId is required on Bridge relay context.");

            try
            {
                PilCryptoPrimitives.DecodeNonce32(hello.ClientNonce);
            }
            catch (Exception)
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "ClientNonce must be 32-byte Base64URL without padding.");
            }

            return hello;
        }

        public PilChallengePayload BuildChallenge(PilHelloPayload hello, string handshakeContextId, out string serverNonce)
        {
            while (true)
            {
                string candidate = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                lock (_nonceGate)
                {
                    if (_recentServerNonces.Add(candidate))
                    {
                        if (_recentServerNonces.Count > 4096)
                        {
                            var trimmed = new HashSet<string>(StringComparer.Ordinal) { candidate };
                            foreach (string item in _recentServerNonces)
                            {
                                if (trimmed.Count >= 2048) break;
                                trimmed.Add(item);
                            }
                            _recentServerNonces.Clear();
                            foreach (string item in trimmed) _recentServerNonces.Add(item);
                        }

                        serverNonce = candidate;
                        break;
                    }
                }
            }

            string serverProof = null;
            if (_secretStore != null)
            {
                byte[] secret = _secretStore.GetSecretAsync(hello.AdapterId, CancellationToken.None).GetAwaiter().GetResult();
                if (secret != null)
                {
                    serverProof = PilCryptoPrimitives.ComputeServerProofBase64Url(
                        secret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, hello.ClientNonce, serverNonce, handshakeContextId);
                }
            }

            return new PilChallengePayload
            {
                AdapterInstanceId = hello.AdapterInstanceId,
                ServerNonce = serverNonce,
                ServerProof = serverProof
            };
        }

        public async Task<PilAuthResultPayload> VerifyAuthResponseAsync(
            PilHelloPayload hello,
            string serverNonce,
            string handshakeContextId,
            IpcEnvelope envelope,
            CancellationToken cancellationToken)
        {
            PilAuthResponsePayload response = PilMessageCodec.GetPayload<PilAuthResponsePayload>(envelope);

            if (!string.Equals(response.AdapterInstanceId, hello.AdapterInstanceId, StringComparison.Ordinal))
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AdapterInstanceMismatch, "Adapter instance does not match handshake.");
            }

            if (!string.IsNullOrWhiteSpace(response.PairingGrant))
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.PairingGrantInvalid, "PairingGrant redemption is not available.");
            }

            byte[] proof;
            try
            {
                proof = PilCryptoPrimitives.DecodeBase64UrlCanonical(response.ClientProof);
                if (proof.Length != PilCryptoPrimitives.HmacBytes)
                    return Failure(hello.AdapterInstanceId, PilErrorCodes.AuthFailed, "Authentication failed.");
            }
            catch (Exception)
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AuthFailed, "Authentication failed.");
            }

            if (_secretStore == null)
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AuthFailed, "Authentication failed.");
            }

            byte[] secret = await _secretStore.GetSecretAsync(hello.AdapterId, cancellationToken).ConfigureAwait(false);
            if (secret == null || secret.Length != PilCryptoPrimitives.NonceBytes)
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AuthFailed, "Authentication failed.");
            }

            byte[] expected = PilCryptoPrimitives.DecodeBase64UrlCanonical(PilCryptoPrimitives.ComputeClientProofBase64Url(
                secret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, hello.ClientNonce, serverNonce, handshakeContextId));

            if (!PilCryptoPrimitives.FixedTimeEquals(expected, proof))
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AuthFailed, "Authentication failed.");
            }

            return new PilAuthResultPayload
            {
                Success = true,
                AdapterInstanceId = hello.AdapterInstanceId,
                AdapterId = hello.AdapterId,
                State = PilConnectionStates.Authenticated
            };
        }

        /// <summary>
        /// Derives the two directional session keys AFTER ClientProof succeeded.
        /// Returns null if no shared secret is available. Keys never leave endpoint memory via Bridge classes.
        /// </summary>
        public async Task<PilDirectionalKeyPair> DeriveDirectionalKeysAsync(PilHelloPayload hello, string serverNonceB64, string handshakeContextId, CancellationToken cancellationToken)
        {
            if (_secretStore == null) return null;
            byte[] secret = await _secretStore.GetSecretAsync(hello.AdapterId, cancellationToken).ConfigureAwait(false);
            if (secret == null || secret.Length != PilCryptoPrimitives.SessionKeyBytes) return null;

            byte[] cn = PilCryptoPrimitives.DecodeNonce32(hello.ClientNonce);
            byte[] sn = PilCryptoPrimitives.DecodeNonce32(serverNonceB64);
            byte[] h2a, a2h;
            PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn, sn, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, handshakeContextId, out h2a, out a2h);
            return new PilDirectionalKeyPair(h2a, a2h);
        }

        private static PilAuthResultPayload Failure(string adapterInstanceId, string code, string message)
        {
            return new PilAuthResultPayload
            {
                Success = false,
                AdapterInstanceId = adapterInstanceId,
                State = PilConnectionStates.Disconnected,
                ErrorCode = code,
                Message = message
            };
        }
    }

    public sealed class PilDirectionalKeyPair
    {
        public readonly byte[] HostToAddInKey;
        public readonly byte[] AddInToHostKey;

        public PilDirectionalKeyPair(byte[] hostToAddInKey, byte[] addInToHostKey)
        {
            HostToAddInKey = (byte[])hostToAddInKey.Clone();
            AddInToHostKey = (byte[])addInToHostKey.Clone();
        }
    }
}
