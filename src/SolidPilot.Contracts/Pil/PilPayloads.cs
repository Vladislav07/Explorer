using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Pil
{
    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilHelloPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterKind { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        // Optional at G-1 per plan line 909 (nonce presence depends on future crypto variant, OQ-V1-03); not required until protocol selection.
        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string ClientNonce { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string AdapterId { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string BridgeInstanceId { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string ClientVersion { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilChallengePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        // Optional at G-1 per plan line 909; presence/requiredness decided with the crypto handshake protocol.
        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string ServerNonce { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string ServerProof { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilAuthResponsePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        // Optional at G-1 per plan line 909; proof requirement enforced only after auth protocol is chosen (G-4/G-5).
        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string ClientProof { get; set; }

        // Optional PairingGrant: carried only during initial pairing redemption per approved protocol; never logged.
        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string PairingGrant { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilAuthResultPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public bool Success { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string State { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string AdapterId { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string Message { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class AdapterRegistrationPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterId { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string AdapterKind { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public int ContractVersion { get; set; }

        [DataMember(Order = 5, IsRequired = true)]
        public string BridgeInstanceId { get; set; }

        // Optional Capabilities: intentionally not initialized with an empty list, so absence stays null and is omitted.
        [DataMember(Order = 6, EmitDefaultValue = false)]
        public List<string> Capabilities { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string PackageVersion { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string CadRevision { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class AdapterRegistrationResultPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public bool Accepted { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterId { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string State { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string HostSessionId { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string Message { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class AdapterConnectionStatePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string AdapterId { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string AdapterInstanceId { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string HostLinkState { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string AddInLinkState { get; set; }

        [DataMember(Order = 5, IsRequired = true)]
        public string OverallState { get; set; }

        [DataMember(Order = 6, IsRequired = true)]
        public string TimestampUtc { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string BridgeInstanceId { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string SwRevision { get; set; }

        [DataMember(Order = 9, EmitDefaultValue = false)]
        public string ErrorCode { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilPingRequestPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string Message { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string SenderTimestampUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilPingResponsePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string Echo { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string ResponderRole { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string RespondedUtc { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string SenderTimestampUtc { get; set; }
    }

    // Read-only diagnostic request of Foundation. Contains no mutation-type flag and no mutating parameters.
    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilGetCadStatusRequestPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string OperationId { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public bool IncludeActiveDocument { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilGetCadStatusResponsePayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string OperationId { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string Status { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public bool ModelStateUnknown { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string CompletedUtc { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string ErrorMessage { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string SwRevision { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public int? SwProcessId { get; set; }

        [DataMember(Order = 9, EmitDefaultValue = false)]
        public bool? StartupCompleted { get; set; }

        [DataMember(Order = 10, EmitDefaultValue = false)]
        public string ActiveDocumentTitle { get; set; }

        [DataMember(Order = 11, EmitDefaultValue = false)]
        public string ActiveDocumentKind { get; set; }

        [DataMember(Order = 12, EmitDefaultValue = false)]
        public bool? ActiveDocumentSaveFlag { get; set; }

        [DataMember(Order = 13, EmitDefaultValue = false)]
        public bool? CommandInProgress { get; set; }

        [DataMember(Order = 14, EmitDefaultValue = false)]
        public string StartedUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilCancelOperationPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string OperationId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string Reason { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilLinkEventPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string EventKind { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string WhichLink { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public string TimestampUtc { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string Reason { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:pil")]
    public sealed class PilErrorPayload
    {
        [DataMember(Order = 1, IsRequired = true)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string Message { get; set; }
    }
}
