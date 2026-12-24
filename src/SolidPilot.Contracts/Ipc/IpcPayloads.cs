using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Ipc
{
    public static class OperationOutcomes
    {
        public const string Succeeded = "Succeeded";
        public const string Cancelled = "Cancelled";
    }

    public static class IpcErrorCodes
    {
        public const string MalformedMessage = "MalformedMessage";
        public const string InvalidEnvelope = "InvalidEnvelope";
        public const string InvalidPayload = "InvalidPayload";
        public const string PayloadTypeMismatch = "PayloadTypeMismatch";
        public const string UnsupportedProtocolVersion = "UnsupportedProtocolVersion";
        public const string UnknownMessageType = "UnknownMessageType";
        public const string InvalidFrameLength = "InvalidFrameLength";
        public const string FrameTooLarge = "FrameTooLarge";
        public const string DuplicateRequestId = "DuplicateRequestId";
        public const string OperationNotFound = "OperationNotFound";
        public const string OperationException = "OperationException";
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PingRequestPayload
    {
        [DataMember(Order = 1)]
        public string Message { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string ClientTimestampUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PingResponsePayload
    {
        [DataMember(Order = 1)]
        public string Echo { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string ClientTimestampUtc { get; set; }

        [DataMember(Order = 3)]
        public string HostTimestampUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class StartOperationRequestPayload
    {
        [DataMember(Order = 1)]
        public int TotalSteps { get; set; }

        [DataMember(Order = 2)]
        public int StepDelayMilliseconds { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class CancelRequestPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public string TargetRequestId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string Reason { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class OperationStartedPayload
    {
        [DataMember(Order = 1)]
        public int TotalSteps { get; set; }

        [DataMember(Order = 2)]
        public string StartedAtUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class OperationProgressPayload
    {
        [DataMember(Order = 1)]
        public int CurrentStep { get; set; }

        [DataMember(Order = 2)]
        public int TotalSteps { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string Message { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class OperationCompletedPayload
    {
        [DataMember(Order = 1)]
        public string Outcome { get; set; }

        [DataMember(Order = 2)]
        public int CompletedSteps { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string Message { get; set; }

        [DataMember(Order = 4)]
        public string CompletedAtUtc { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class OperationFailedPayload
    {
        [DataMember(Order = 1)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 2)]
        public string Message { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class HostShutdownRequestPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public string Reason { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class HostShutdownResponsePayload
    {
        [DataMember(Order = 1)]
        public bool Accepted { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string Message { get; set; }
    }
}
