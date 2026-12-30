using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.Contracts.Pil.Provisioning
{
    /// <summary>
    /// Fixed local Windows Named Pipe names for discovery of live unpaired AddIn candidates (P-4.1, OQ decision Variant A).
    /// Completely separate from T1/T2, Bridge and the per-session provisioning pipe names.
    /// </summary>
    public static class PairingCandidatePipeNames
    {
        public const string ProductionPipeName = "SolidPilot.Pil.PairingCandidates.v1";
        public const string ProductionPrefix = "SolidPilot.Pil.PairingCandidates.";
        public const string TestPrefix = "SolidPilot.Test.PairingCandidates.";

        /// <summary>
        /// Production (non-test bridge pipe): always the fixed production candidate pipe name.
        /// Test bridge pipe (SolidPilot.Test.*): deterministic isolated test candidate pipe name so parallel
        /// isolated Host processes never collide with each other or with a production candidate pipe.
        /// </summary>
        public static string ResolveDefaultPipeName(string bridgePipeName)
        {
            if (!string.IsNullOrEmpty(bridgePipeName) && bridgePipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
            {
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Encoding.ASCII.GetBytes(bridgePipeName));
                    var sb = new StringBuilder(32);
                    for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                    return TestPrefix + sb.ToString();
                }
            }
            return ProductionPipeName;
        }

        public static void ValidatePipeName(string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > 200)
                throw new ArgumentException("Candidate pipe name is empty or too long.", nameof(pipeName));
            if (pipeName.IndexOf('\\') >= 0 || pipeName.IndexOf('/') >= 0 || pipeName.IndexOf('"') >= 0)
                throw new ArgumentException("Candidate pipe name contains invalid characters.", nameof(pipeName));
            if (string.Equals(pipeName, PilProtocol.HostBridgePipeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pipeName, PilProtocol.SwAddInPipeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pipeName, IpcDefaults.PipeName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Candidate pipe must never be a T1, T2 or UI chat pipe.", nameof(pipeName));

            bool okProduction = string.Equals(pipeName, ProductionPipeName, StringComparison.Ordinal);
            bool okTest = pipeName.StartsWith(TestPrefix, StringComparison.Ordinal)
                && pipeName.Length > TestPrefix.Length;
            if (!okProduction && !okTest)
                throw new ArgumentException("Candidate pipe name must be the fixed production name or use the test prefix.", nameof(pipeName));
        }
    }

    /// <summary>
    /// Message kinds used ONLY on the local candidate discovery/approval pipe (never T1/T2, Bridge or PilAuthResponse).
    /// </summary>
    public static class PairingCandidateMessageKinds
    {
        public const string CandidateHello = "PairingCandidateHello";
        public const string CandidateHeartbeat = "PairingCandidateHeartbeat";
        public const string CandidateApproved = "PairingCandidateApproved";
        public const string CandidateClosed = "PairingCandidateClosed";
    }

    /// <summary>
    /// Envelope of the pre-provisioning candidate channel. Intentionally has NO secret or PairingGrant fields at all.
    /// After Host sends CandidateApproved, both ends switch to the existing PilProvisioningCodec protocol on the SAME open stream.
    /// </summary>
    [DataContract(Namespace = "urn:solidpilot:pil:pairing-candidate:v1")]
    public sealed class PairingCandidateEnvelope
    {
        [DataMember(Order = 1, IsRequired = true)]
        public int Version { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string Kind { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string AdapterId { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string Status { get; set; }
    }

    public static class PairingCandidateCodec
    {
        public const int MaxFrameBytes = 4 * 1024;
        public const int ProtocolVersion = 1;

        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(PairingCandidateEnvelope));

        public static byte[] Encode(PairingCandidateEnvelope env)
        {
            ValidateEnvelope(env);
            using (var ms = new MemoryStream())
            {
                Serializer.WriteObject(ms, env);
                byte[] bytes = ms.ToArray();
                if (bytes.Length > MaxFrameBytes) throw new InvalidDataException("Candidate frame exceeds size cap.");
                return bytes;
            }
        }

        public static PairingCandidateEnvelope Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxFrameBytes)
                throw new InvalidDataException("Candidate frame is empty or exceeds size cap.");
            PairingCandidateEnvelope env;
            using (var ms = new MemoryStream(bytes, false))
            {
                try
                {
                    env = (PairingCandidateEnvelope)Serializer.ReadObject(ms);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("Candidate frame is not valid JSON (" + ex.GetType().Name + ").");
                }
            }
            ValidateEnvelope(env);
            return env;
        }

        public static async Task WriteAsync(Stream stream, PairingCandidateEnvelope env, CancellationToken cancellationToken)
        {
            byte[] bytes = Encode(env);
            await IpcFraming.WriteFrameAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
        }

        public static async Task<PairingCandidateEnvelope> ReadAsync(Stream stream, CancellationToken cancellationToken)
        {
            byte[] bytes = await IpcFraming.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
            if (bytes == null) return null;
            return Decode(bytes);
        }

        public static void ValidateEnvelope(PairingCandidateEnvelope env)
        {
            if (env == null) throw new InvalidDataException("Candidate envelope is null.");
            if (env.Version != ProtocolVersion) throw new InvalidDataException("Candidate envelope Version must be 1.");

            string k = env.Kind;
            if (string.Equals(k, PairingCandidateMessageKinds.CandidateHello, StringComparison.Ordinal))
            {
                RequireGuid(env.AdapterId, "AdapterId");
                RequireGuid(env.AdapterInstanceId, "AdapterInstanceId");
                RequireNull(env.Status);
            }
            else if (string.Equals(k, PairingCandidateMessageKinds.CandidateHeartbeat, StringComparison.Ordinal))
            {
                RequireNull(env.AdapterId, env.AdapterInstanceId, env.Status);
            }
            else if (string.Equals(k, PairingCandidateMessageKinds.CandidateApproved, StringComparison.Ordinal))
            {
                RequireGuid(env.AdapterId, "AdapterId");
                RequireGuid(env.AdapterInstanceId, "AdapterInstanceId");
                RequireNull(env.Status);
            }
            else if (string.Equals(k, PairingCandidateMessageKinds.CandidateClosed, StringComparison.Ordinal))
            {
                RequireNull(env.AdapterId, env.AdapterInstanceId);
                if (string.IsNullOrWhiteSpace(env.Status) || env.Status.Length > 64)
                    throw new InvalidDataException("CandidateClosed requires a short status code.");
                foreach (char ch in env.Status)
                {
                    if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_')
                        throw new InvalidDataException("CandidateClosed status has invalid characters.");
                }
            }
            else
            {
                throw new InvalidDataException("Unknown candidate message kind.");
            }
        }

        private static void RequireNull(params string[] values)
        {
            foreach (string v in values)
                if (v != null) throw new InvalidDataException("Field not allowed for this candidate message kind.");
        }

        private static void RequireGuid(string value, string field)
        {
            PilProvisioningPipeNames.RequireCanonicalGuid(value, field);
        }
    }
}
