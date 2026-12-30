using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Contracts.Pil.Provisioning
{
    /// <summary>
    /// Provisioning-only message kinds on the dedicated local Windows Named Pipe provisioning channel.
    /// These strings are intentionally NOT PIL session MessageTypes and are NEVER sent through T1/T2 or Bridge.
    /// </summary>
    public static class PilProvisioningMessageKinds
    {
        public const string ClientHello = "ProvisionClientHello";
        public const string ServerChallenge = "ProvisionServerChallenge";
        public const string ClientGrant = "ProvisionClientGrant";
        public const string DeliverSecret = "ProvisionDeliverSecret";
        public const string ClientSecretAck = "ProvisionClientSecretAck";
        public const string Complete = "ProvisionComplete";
        public const string Abort = "ProvisionAbort";

        public const string StatusPaired = "Paired";
    }

    /// <summary>
    /// Single strict envelope for the separate local provisioning protocol (outside T1/T2 and PilAuthResponse).
    /// Namespace and DataContract namespace are separate from SolidPilot.Contracts.Pil so the G-1 14-DTO invariant is preserved.
    /// </summary>
    [DataContract(Namespace = "urn:solidpilot:pil:provisioning:v1")]
    public sealed class PilProvisioningEnvelope
    {
        [DataMember(Order = 1, IsRequired = true)]
        public int Version { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string MessageKind { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string SessionId { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string AdapterId { get; set; }

        [DataMember(Order = 5, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string GrantToken { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string ServerNonce { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string SecretB64Url { get; set; }

        [DataMember(Order = 9, EmitDefaultValue = false)]
        public string SecretSha256B64Url { get; set; }

        [DataMember(Order = 10, EmitDefaultValue = false)]
        public bool Saved { get; set; }

        [DataMember(Order = 11, EmitDefaultValue = false)]
        public string Status { get; set; }

        [DataMember(Order = 12, EmitDefaultValue = false)]
        public string Message { get; set; }
    }

    public static class PilProvisioningPipeNames
    {
        public const string ProductionPrefix = "SolidPilot.Pil.Provisioning.v1.";
        public const string TestPrefix = "SolidPilot.Test.Provisioning.";

        public static string BuildPipeName(string sessionId)
        {
            RequireCanonicalGuid(sessionId, nameof(sessionId));
            return ProductionPrefix + sessionId;
        }

        public static void ValidatePipeNameForProvisioning(string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > 200)
                throw new ArgumentException("Provisioning pipe name is empty or too long.", nameof(pipeName));
            if (pipeName.IndexOf('\\') >= 0 || pipeName.IndexOf('/') >= 0 || pipeName.IndexOf('"') >= 0)
                throw new ArgumentException("Provisioning pipe name contains invalid characters.", nameof(pipeName));
            if (string.Equals(pipeName, PilProtocol.HostBridgePipeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pipeName, PilProtocol.SwAddInPipeName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Provisioning pipe must never be a T1 or T2 session pipe.", nameof(pipeName));
            if (!pipeName.StartsWith(ProductionPrefix, StringComparison.Ordinal)
                && !pipeName.StartsWith(TestPrefix, StringComparison.Ordinal))
                throw new ArgumentException("Provisioning pipe name must use the provisioning prefix.", nameof(pipeName));
        }

        public static void RequireCanonicalGuid(string value, string name)
        {
            if (string.IsNullOrEmpty(value) || !Guid.TryParseExact(value, "D", out Guid g) || g == Guid.Empty
                || !string.Equals(value, g.ToString("D"), StringComparison.Ordinal))
            {
                throw new InvalidDataException(name + " must be a non-empty canonical lowercase 'D' GUID.");
            }
        }
    }

    /// <summary>
    /// Strict codec for the local provisioning Named Pipe (own DataContractJsonSerializer UTF-8 without BOM over IpcFraming).
    /// Enforces per-message-kind field allowlists: GrantToken is allowed ONLY on ServerChallenge/ClientGrant,
    /// SecretB64Url ONLY on DeliverSecret. Nothing here uses PilMessageCodec, PilAuthResponse or PilProtectedFrame.
    /// </summary>
    public static class PilProvisioningCodec
    {
        public const int MaxFrameBytes = 16 * 1024;
        public const int ProtocolVersion = 1;

        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(PilProvisioningEnvelope));

        public static byte[] Encode(PilProvisioningEnvelope env)
        {
            ValidateEnvelope(env);
            using (var ms = new MemoryStream())
            {
                Serializer.WriteObject(ms, env);
                byte[] bytes = ms.ToArray();
                if (bytes.Length > MaxFrameBytes) throw new InvalidDataException("Provisioning frame exceeds size cap.");
                return bytes;
            }
        }

        public static PilProvisioningEnvelope Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxFrameBytes)
                throw new InvalidDataException("Provisioning frame is empty or exceeds size cap.");
            PilProvisioningEnvelope env;
            using (var ms = new MemoryStream(bytes, false))
            {
                try
                {
                    env = (PilProvisioningEnvelope)Serializer.ReadObject(ms);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("Provisioning frame is not valid JSON payload (" + ex.GetType().Name + ").");
                }
            }
            ValidateEnvelope(env);
            return env;
        }

        public static async Task WriteAsync(Stream stream, PilProvisioningEnvelope env, CancellationToken cancellationToken)
        {
            byte[] bytes = Encode(env);
            await IpcFraming.WriteFrameAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
        }

        public static async Task<PilProvisioningEnvelope> ReadAsync(Stream stream, CancellationToken cancellationToken)
        {
            byte[] bytes = await IpcFraming.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            if (bytes == null) return null;
            return Decode(bytes);
        }

        public static string ComputeSha256B64Url(byte[] secret32)
        {
            if (secret32 == null || secret32.Length != 32) throw new ArgumentException("Secret must be 32 bytes.", nameof(secret32));
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                return PilCryptoPrimitives.EncodeBase64Url(sha.ComputeHash(secret32));
            }
        }

        public static void ValidateEnvelope(PilProvisioningEnvelope env)
        {
            if (env == null) throw new InvalidDataException("Provisioning envelope is null.");
            if (env.Version != ProtocolVersion) throw new InvalidDataException("Provisioning envelope Version must be 1.");

            try
            {
                PilProvisioningPipeNames.RequireCanonicalGuid(env.SessionId, "SessionId");
                PilProvisioningPipeNames.RequireCanonicalGuid(env.AdapterId, "AdapterId");
                PilProvisioningPipeNames.RequireCanonicalGuid(env.AdapterInstanceId, "AdapterInstanceId");
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new InvalidDataException("Provisioning envelope identifier is not a canonical GUID.");
            }

            if (env.Message != null && env.Message.Length > 200)
                throw new InvalidDataException("Provisioning Message field is too long.");

            string k = env.MessageKind;
            if (string.Equals(k, PilProvisioningMessageKinds.ClientHello, StringComparison.Ordinal))
            {
                RequireAllNull(env.GrantToken, env.ServerNonce, env.SecretB64Url, env.SecretSha256B64Url, env.Status);
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.ServerChallenge, StringComparison.Ordinal))
            {
                RequireValidB64Url32(env.GrantToken, "GrantToken");
                RequireValidB64Url32(env.ServerNonce, "ServerNonce");
                RequireAllNull(env.SecretB64Url, env.SecretSha256B64Url, env.Status);
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.ClientGrant, StringComparison.Ordinal))
            {
                RequireValidB64Url32(env.GrantToken, "GrantToken");
                RequireValidB64Url32(env.ServerNonce, "ServerNonce");
                RequireAllNull(env.SecretB64Url, env.SecretSha256B64Url, env.Status);
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.DeliverSecret, StringComparison.Ordinal))
            {
                RequireValidB64Url32(env.SecretB64Url, "SecretB64Url");
                RequireAllNull(env.GrantToken, env.ServerNonce, env.SecretSha256B64Url, env.Status);
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.ClientSecretAck, StringComparison.Ordinal))
            {
                RequireAllNull(env.GrantToken, env.ServerNonce, env.SecretB64Url, env.Status);
                if (env.Saved) RequireValidB64Url32(env.SecretSha256B64Url, "SecretSha256B64Url");
                else if (env.SecretSha256B64Url != null) throw new InvalidDataException("Unsaved ack must not carry a secret hash.");
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.Complete, StringComparison.Ordinal))
            {
                if (!string.Equals(env.Status, PilProvisioningMessageKinds.StatusPaired, StringComparison.Ordinal))
                    throw new InvalidDataException("Complete status must be 'Paired'.");
                RequireAllNull(env.GrantToken, env.ServerNonce, env.SecretB64Url, env.SecretSha256B64Url);
            }
            else if (string.Equals(k, PilProvisioningMessageKinds.Abort, StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(env.Status) || env.Status.Length > 64) throw new InvalidDataException("Abort requires a short status code.");
                foreach (char ch in env.Status)
                {
                    if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_')
                        throw new InvalidDataException("Abort status contains invalid characters.");
                }
                RequireAllNull(env.GrantToken, env.ServerNonce, env.SecretB64Url, env.SecretSha256B64Url);
            }
            else
            {
                throw new InvalidDataException("Unknown provisioning MessageKind.");
            }
        }

        private static void RequireAllNull(params string[] values)
        {
            foreach (string v in values)
            {
                if (v != null) throw new InvalidDataException("Field not allowed for this provisioning MessageKind is present.");
            }
        }

        private static void RequireValidB64Url32(string value, string field)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 43)
                throw new InvalidDataException(field + " must be canonical Base64URL of 32 bytes (43 chars, no padding).");
            try
            {
                byte[] b = PilCryptoPrimitives.DecodeBase64UrlCanonical(value);
                if (b == null || b.Length != 32) throw new FormatException();
            }
            catch
            {
                throw new InvalidDataException(field + " is not canonical Base64URL of 32 bytes.");
            }
        }
    }
}
