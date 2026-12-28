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
    /// Pure cryptographic helpers per approved OQ-V1-03 parameters:
    /// HMAC-SHA256 (32 bytes, Base64URL no padding), 32-byte CSPRNG secret/nonce, Base64URL without padding,
    /// HKDF-SHA256 session key derivation, domain/purpose binding on message type and protocol version.
    /// </summary>
    public static class PilCryptoPrimitives
    {
        public const int NonceBytes = 32;
        public const int HmacBytes = 32;
        public const int SessionKeyBytes = 32;

        private const string HmacDomain = "SolidPilot.PIL.Handshake.HMAC.v1";
        private const string HkdfInfo = "SolidPilot.PIL.SessionKey.v1";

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

        public static byte[] ComputeClientProof(
            byte[] secret, string adapterId, string adapterInstanceId, string bridgeInstanceId,
            string clientNonceB64, string serverNonceB64)
        {
            return ComputeProof(secret, "ClientProof", PilMessageTypes.PilAuthResponse,
                adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64);
        }

        public static byte[] ComputeServerProof(
            byte[] secret, string adapterId, string adapterInstanceId, string bridgeInstanceId,
            string clientNonceB64, string serverNonceB64)
        {
            return ComputeProof(secret, "ServerProof", PilMessageTypes.PilChallenge,
                adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64);
        }

        public static string ComputeClientProofBase64Url(
            byte[] secret, string adapterId, string adapterInstanceId, string bridgeInstanceId,
            string clientNonceB64, string serverNonceB64)
        {
            return EncodeBase64Url(ComputeClientProof(secret, adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64));
        }

        public static string ComputeServerProofBase64Url(
            byte[] secret, string adapterId, string adapterInstanceId, string bridgeInstanceId,
            string clientNonceB64, string serverNonceB64)
        {
            return EncodeBase64Url(ComputeServerProof(secret, adapterId, adapterInstanceId, bridgeInstanceId, clientNonceB64, serverNonceB64));
        }

        private static byte[] ComputeProof(
            byte[] secret, string purposeLabel, string messageType,
            string adapterId, string adapterInstanceId, string bridgeInstanceId,
            string clientNonceB64, string serverNonceB64)
        {
            if (secret == null || secret.Length != NonceBytes)
                throw new ArgumentException("Shared secret must be exactly 32 bytes.", nameof(secret));

            byte[] clientNonce = DecodeNonce32(clientNonceB64);
            byte[] serverNonce = DecodeNonce32(serverNonceB64);

            byte[] input;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, new UTF8Encoding(false)))
            {
                WriteStringField(bw, HmacDomain);
                WriteStringField(bw, purposeLabel);
                WriteStringField(bw, messageType);
                bw.Write(PilProtocol.ProtocolVersion); // 4-byte little-endian int32
                WriteStringField(bw, adapterId);
                WriteStringField(bw, adapterInstanceId);
                WriteStringField(bw, bridgeInstanceId ?? string.Empty);
                bw.Write(clientNonce); // fixed 32 bytes verified above
                bw.Write(serverNonce); // fixed 32 bytes verified above
                bw.Flush();
                input = ms.ToArray();
            }

            using (var hmac = new HMACSHA256(secret))
            {
                return hmac.ComputeHash(input);
            }
        }

        private static void WriteStringField(BinaryWriter bw, string value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value ?? string.Empty);
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }

        /// <summary>
        /// RFC 5869 HKDF-SHA256 Extract+Expand for 32-byte session key. Salt is ServerNonce (32 bytes),
        /// info binds domain and protocol version. Used only with test secrets at G-4.
        /// </summary>
        public static byte[] DeriveSessionKey(byte[] sharedSecret, byte[] clientNonce32, byte[] serverNonce32)
        {
            if (sharedSecret == null || sharedSecret.Length != NonceBytes)
                throw new ArgumentException("Shared secret must be 32 bytes.", nameof(sharedSecret));
            if (clientNonce32 == null || clientNonce32.Length != NonceBytes)
                throw new ArgumentException("ClientNonce must be 32 bytes.", nameof(clientNonce32));
            if (serverNonce32 == null || serverNonce32.Length != NonceBytes)
                throw new ArgumentException("ServerNonce must be 32 bytes.", nameof(serverNonce32));

            // IKM bound to both fresh nonces (client + server transcript binding); salt = serverNonce.
            byte[] ikm = new byte[clientNonce32.Length + serverNonce32.Length];
            Buffer.BlockCopy(clientNonce32, 0, ikm, 0, clientNonce32.Length);
            Buffer.BlockCopy(serverNonce32, 0, ikm, clientNonce32.Length, serverNonce32.Length);

            byte[] info = new UTF8Encoding(false).GetBytes(HkdfInfo + "|" + PilProtocol.ProtocolVersion);
            byte[] prk;
            using (var extractHmac = new HMACSHA256(serverNonce32))
            {
                prk = extractHmac.ComputeHash(ikm);
            }

            // Output length = 32 bytes => single T(1) block: HMAC(PRK, info || 0x01).
            byte[] expandInput = new byte[info.Length + 1];
            Buffer.BlockCopy(info, 0, expandInput, 0, info.Length);
            expandInput[expandInput.Length - 1] = 0x01;

            using (var expandHmac = new HMACSHA256(prk))
            {
                return expandHmac.ComputeHash(expandInput);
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
    /// Host-side handshake service on test data: validates PilHello (version, AdapterKind, canonical GUIDs
    /// AdapterId/AdapterInstanceId/BridgeInstanceId, 32-byte Base64URL ClientNonce), issues fresh CSPRNG ServerNonce
    /// with HMAC-SHA256 ServerProof, verifies ClientProof in constant time.
    /// Never contacts Windows Credential Manager and never persists secrets or Pairing records.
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
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "BridgeInstanceId is required on Bridge handshake.");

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

        public PilChallengePayload BuildChallenge(PilHelloPayload hello, out string serverNonce)
        {
            // Loop to guarantee uniqueness among recent ServerNonce values (defense-in-depth alongside 256-bit CSPRNG).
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
                        secret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, hello.ClientNonce, serverNonce);
                }
            }

            return new PilChallengePayload
            {
                AdapterInstanceId = hello.AdapterInstanceId,
                ServerNonce = serverNonce,
                ServerProof = serverProof
            };
        }

        /// <summary>
        /// Verifies PilAuthResponse proof in constant time. Returns a structured PilAuthResultPayload
        /// (Success=false with a safe ErrorCode and generic Message on failure — never echoes nonces or proofs).
        /// </summary>
        public async Task<PilAuthResultPayload> VerifyAuthResponseAsync(
            PilHelloPayload hello,
            string serverNonce,
            IpcEnvelope envelope,
            CancellationToken cancellationToken)
        {
            PilAuthResponsePayload response = PilMessageCodec.GetPayload<PilAuthResponsePayload>(envelope);

            if (!string.Equals(response.AdapterInstanceId, hello.AdapterInstanceId, StringComparison.Ordinal))
            {
                return Failure(hello.AdapterInstanceId, PilErrorCodes.AdapterInstanceMismatch, "Adapter instance does not match handshake.");
            }

            // Real PairingGrant redemption is NOT implemented at G-4: wire-supplied PairingGrant is never accepted.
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

            byte[] expected = PilCryptoPrimitives.ComputeClientProof(
                secret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, hello.ClientNonce, serverNonce);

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
}
