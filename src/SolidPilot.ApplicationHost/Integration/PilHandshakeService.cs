using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// Pure cryptographic helpers per approved OQ-V1-03 and G-4 E2E correction (§3):
    /// - Shared Adapter secret is the HKDF-Extract IKM (input keying material) — NEVER replaced by public nonces.
    /// - Nonces form the HKDF salt/context (SHA-256 over ClientNonce||ServerNonce).
    /// - HKDF-Expand produces TWO independent 32-byte directional keys with distinct domain/info labels.
    /// - HMAC-SHA256 proofs are 32 bytes Base64URL without padding, bound to roles, purpose, message type,
    ///   protocol version, identifiers, both nonces and handshake context; compared in constant time.
    /// </summary>
    public static class PilCryptoPrimitives
    {
        public const int NonceBytes = 32;
        public const int HmacBytes = 32;
        public const int SessionKeyBytes = 32;

        private const string HmacDomain = "SolidPilot.PIL.E2E.Handshake.HMAC.v1";
        private const string HkdfKeyDomain = "SolidPilot.PIL.E2E.DirectionalKey.v1";

        public const string AddInRole = "AddIn";
        public const string HostRole = "Host";

        public static string EncodeBase64Url(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        /// <summary>
        /// Strict Base64URL decoder: rejects standard Base64 characters (+, /), '=' padding, invalid length
        /// and non-canonical trailing bits (re-encoded string must match input byte-for-byte).
        /// </summary>
        public static byte[] DecodeBase64UrlCanonical(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length % 4 == 1)
                throw new FormatException("Invalid Base64URL string.");

            foreach (char c in value)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) throw new FormatException("Non-Base64URL character in value.");
            }

            string std = value.Replace('-', '+').Replace('_', '/');
            int pad = (4 - (std.Length % 4)) % 4;
            byte[] bytes = Convert.FromBase64String(std.PadRight(std.Length + pad, '='));
            if (!string.Equals(EncodeBase64Url(bytes), value, StringComparison.Ordinal))
                throw new FormatException("Base64URL value is not canonical.");

            return bytes;
        }

        public static string GenerateBase64UrlRandom32()
        {
            return EncodeBase64Url(RandomNumberGenerator.GetBytes(NonceBytes));
        }

        public static byte[] DecodeNonce32(string base64UrlNonce)
        {
            byte[] bytes = DecodeBase64UrlCanonical(base64UrlNonce);
            if (bytes.Length != NonceBytes) throw new FormatException("Nonce must decode to exactly 32 bytes.");
            return bytes;
        }

        public static string ComputeClientProofBase64Url(
            byte[] sharedSecret,
            string adapterId,
            string adapterInstanceId,
            string bridgeInstanceId,
            string clientNonceB64,
            string serverNonceB64,
            string handshakeContextId)
        {
            byte[] raw = ComputeProof(
                sharedSecret, "ClientProof", AddInRole, PilMessageTypes.PilAuthResponse, handshakeContextId,
                adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64);
            return EncodeBase64Url(raw);
        }

        public static string ComputeServerProofBase64Url(
            byte[] sharedSecret,
            string adapterId,
            string adapterInstanceId,
            string bridgeInstanceId,
            string clientNonceB64,
            string serverNonceB64,
            string handshakeContextId)
        {
            byte[] raw = ComputeProof(
                sharedSecret, "ServerProof", HostRole, PilMessageTypes.PilChallenge, handshakeContextId,
                adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64);
            return EncodeBase64Url(raw);
        }

        private static byte[] ComputeProof(
            byte[] sharedSecret,
            string purposeLabel,
            string roleLabel,
            string messageType,
            string handshakeContextId,
            string adapterId,
            string adapterInstanceId,
            string bridgeInstanceId,
            string clientNonceB64,
            string serverNonceB64)
        {
            if (sharedSecret == null || sharedSecret.Length != NonceBytes)
                throw new ArgumentException("Shared secret must be exactly 32 bytes.", nameof(sharedSecret));
            if (string.IsNullOrWhiteSpace(handshakeContextId))
                throw new ArgumentException("Handshake context ID must be non-empty.", nameof(handshakeContextId));

            byte[] clientNonce = DecodeNonce32(clientNonceB64);
            byte[] serverNonce = DecodeNonce32(serverNonceB64);

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, new UTF8Encoding(false)))
            {
                WriteStringField(bw, HmacDomain);
                WriteStringField(bw, roleLabel);       // participant role: Host vs AddIn
                WriteStringField(bw, purposeLabel);    // ServerProof vs ClientProof
                WriteStringField(bw, messageType);     // PilChallenge vs PilAuthResponse
                bw.Write(PilProtocol.ProtocolVersion); // int32 little-endian
                WriteStringField(bw, handshakeContextId); // session-specific handshake context ID
                WriteStringField(bw, adapterId);
                WriteStringField(bw, adapterInstanceId);
                WriteStringField(bw, bridgeInstanceId ?? string.Empty);
                bw.Write(clientNonce); // raw 32 bytes
                bw.Write(serverNonce); // raw 32 bytes
                bw.Flush();

                using (var hmac = new HMACSHA256(sharedSecret))
                {
                    return hmac.ComputeHash(ms.ToArray());
                }
            }
        }

        private static void WriteStringField(BinaryWriter bw, string value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value ?? string.Empty);
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }

        /// <summary>
        /// Correct HKDF-SHA256 per RFC 5869 and §3.1 of G-4 correction:
        /// - IKM (input keying material) IS the 32-byte shared Adapter secret. Nonces NEVER replace it.
        /// - HKDF-Extract: salt = SHA256(ClientNonce || ServerNonce), PRK = HMAC-SHA256(key = salt, data = sharedSecret).
        /// - HKDF-Expand: separate info per direction (K_HostToAddIn vs K_AddInToHost) plus protocol version and participant IDs.
        /// Two independent 32-byte directional keys are returned (send/receive on opposite sides use swapped pairs).
        /// </summary>
        public static void DeriveDirectionalSessionKeys(
            byte[] sharedSecret,
            byte[] clientNonce32,
            byte[] serverNonce32,
            string adapterId,
            string adapterInstanceId,
            string bridgeInstanceId,
            string handshakeContextId,
            out byte[] hostToAddInKey,
            out byte[] addInToHostKey)
        {
            if (sharedSecret == null || sharedSecret.Length != SessionKeyBytes)
                throw new ArgumentException("Shared Adapter secret (IKM) must be exactly 32 bytes.", nameof(sharedSecret));
            if (clientNonce32 == null || clientNonce32.Length != NonceBytes)
                throw new ArgumentException("ClientNonce must be 32 bytes.", nameof(clientNonce32));
            if (serverNonce32 == null || serverNonce32.Length != NonceBytes)
                throw new ArgumentException("ServerNonce must be 32 bytes.", nameof(serverNonce32));
            if (string.IsNullOrWhiteSpace(adapterId) || string.IsNullOrWhiteSpace(adapterInstanceId)
                || string.IsNullOrWhiteSpace(bridgeInstanceId) || string.IsNullOrWhiteSpace(handshakeContextId))
                throw new ArgumentException("AdapterId, AdapterInstanceId, BridgeInstanceId and handshakeContextId are required in HKDF context.");

            byte[] nonceConcat = new byte[clientNonce32.Length + serverNonce32.Length];
            Buffer.BlockCopy(clientNonce32, 0, nonceConcat, 0, clientNonce32.Length);
            Buffer.BlockCopy(serverNonce32, 0, nonceConcat, clientNonce32.Length, serverNonce32.Length);

            byte[] salt;
            using (var sha = SHA256.Create())
            {
                salt = sha.ComputeHash(nonceConcat);
            }

            // RFC 5869 Extract: HMAC-Hash(salt, IKM) — IKM is the Adapter shared secret itself.
            byte[] prk;
            using (var extractHmac = new HMACSHA256(salt))
            {
                prk = extractHmac.ComputeHash(sharedSecret);
            }

            hostToAddInKey = HkdfExpandSha256SingleBlock32(prk, BuildKeyInfo("K_HostToAddIn", adapterId, adapterInstanceId, bridgeInstanceId, handshakeContextId));
            addInToHostKey = HkdfExpandSha256SingleBlock32(prk, BuildKeyInfo("K_AddInToHost", adapterId, adapterInstanceId, bridgeInstanceId, handshakeContextId));

            // Defensive invariant (cryptographically guaranteed by distinct info labels): keys must never coincide.
            if (CryptographicOperations.FixedTimeEquals(hostToAddInKey, addInToHostKey))
                throw new CryptographicException("Directional HKDF keys unexpectedly coincide.");
        }

        private static byte[] BuildKeyInfo(string directionKeyLabel, string adapterId, string adapterInstanceId, string bridgeInstanceId, string handshakeContextId)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, new UTF8Encoding(false)))
            {
                WriteStringField(bw, HkdfKeyDomain);
                WriteStringField(bw, directionKeyLabel);
                bw.Write(PilProtocol.ProtocolVersion);
                WriteStringField(bw, adapterId);
                WriteStringField(bw, adapterInstanceId);
                WriteStringField(bw, bridgeInstanceId);
                WriteStringField(bw, handshakeContextId);
                bw.Flush();
                return ms.ToArray();
            }
        }

        private static byte[] HkdfExpandSha256SingleBlock32(byte[] prk32, byte[] info)
        {
            byte[] t1Input = new byte[info.Length + 1];
            Buffer.BlockCopy(info, 0, t1Input, 0, info.Length);
            t1Input[t1Input.Length - 1] = 0x01; // counter 0x01 for first 32-byte block
            using (var hmac = new HMACSHA256(prk32))
            {
                return hmac.ComputeHash(t1Input);
            }
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            return CryptographicOperations.FixedTimeEquals(a, b);
        }
    }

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

            if (!CryptographicOperations.FixedTimeEquals(expected, proof))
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
