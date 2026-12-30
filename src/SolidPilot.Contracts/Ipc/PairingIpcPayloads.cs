using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Ipc
{
    /// <summary>
    /// Safe UI-visible description of one LIVE unpaired AddIn candidate (P-4.1).
    /// Never carries AdapterSecret or PairingGrant. PromptToken is only an opaque one-time UI confirmation reference
    /// (stored hashed on Host, TTL-bound and tied to connection generation) — not a credential and never a grant token.
    /// </summary>
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PairingCandidateInfo
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterId { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public int ClientProcessId { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string ImageName { get; set; }

        [DataMember(Order = 5, IsRequired = true)]
        public string DiscoveredUtc { get; set; }

        [DataMember(Order = 6, IsRequired = true)]
        public long ConnectionGeneration { get; set; }

        [DataMember(Order = 7, IsRequired = true)]
        public string PromptToken { get; set; }

        [DataMember(Order = 8, IsRequired = true)]
        public string PromptExpiresUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PairingCandidatesResponsePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public List<PairingCandidateInfo> Candidates { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string ServerTimeUtc { get; set; }
    }

    /// <summary>
    /// Explicit user decision on the candidate shown in UI: Approved=true only on an explicit user button click;
    /// Approved=false cancels/rejects the prompt and invalidates the one-time PromptToken on Host.
    /// </summary>
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PairingDecisionRequestPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string PromptToken { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public bool Approved { get; set; }
    }

    public static class PairingUiOutcomes
    {
        public const string Started = "Started";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";
        public const string Cancelled = "Cancelled";
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PairingStatusPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string Outcome { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public bool Success { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string Message { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string AdapterId { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public int? ClientProcessId { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string TimestampUtc { get; set; }
    }
}
