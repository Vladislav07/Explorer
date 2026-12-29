using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SolidPilot.Contracts.Pil.E2E
{
    /// <summary>
    /// Pure protocol cryptographic helpers per approved OQ-V1-03 and G-4 E2E model (HKDF-SHA256 + HMAC-SHA256),
    /// placed in SolidPilot.Contracts (netstandard2.0, C# 7.3, BCL only) so BOTH Host (net10.0) and a future AddIn
    /// (.NET Framework 4.8) execute the exact same code with zero new NuGet dependencies.
    /// - Shared Adapter secret is the HKDF-Extract IKM (input keying material) — NEVER replaced by public nonces.
    /// - Nonces form the HKDF salt/context (SHA-256 over ClientNonce||ServerNonce).
    /// - HKDF-Expand produces TWO independent 32-byte directional keys with distinct domain/info labels.
    /// - HMAC-SHA256 proofs are 32 bytes Base64URL without padding, bound to roles, purpose, message type,
    ///   protocol version, identifiers, both nonces and handshake context; compared in constant time.
    /// Compatibility note (netstandard2.0 / net48): CSPRNG uses RandomNumberGenerator.Create().GetBytes(byte[])
    /// and constant-time comparison uses an XOR-accumulator C# loop (no CryptographicOperations dependency).
    /// Cryptographic algorithms, domains and binary wire inputs are byte-for-byte identical to G-4.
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
            byte[] bytes = new byte[NonceBytes];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return EncodeBase64Url(bytes);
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
            if (FixedTimeEquals(hostToAddInKey, addInToHostKey))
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

        /// <summary>
        /// Constant-time byte equality using an XOR accumulator loop (available in netstandard2.0 and .NET Framework 4.8,
        /// where CryptographicOperations.FixedTimeEquals is absent; plan _V1.md line 521 explicitly prescribes this loop).
        /// No early exit on content mismatch; length mismatch returns false without content-dependent timing branches.
        /// </summary>
        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null)
                return a == b;

            int diff = a.Length ^ b.Length;
            int minLen = a.Length < b.Length ? a.Length : b.Length;
            for (int i = 0; i < minLen; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }
    }
}
