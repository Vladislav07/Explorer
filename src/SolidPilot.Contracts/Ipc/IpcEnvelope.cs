using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Ipc
{
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class IpcEnvelope
    {
        [DataMember(Order = 1)]
        public int ProtocolVersion { get; set; }

        [DataMember(Order = 2)]
        public string MessageId { get; set; }

        [DataMember(Order = 3)]
        public string MessageType { get; set; }

        [DataMember(Order = 4)]
        public string RequestId { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string ConversationId { get; set; }

        // JSON-serialized explicit payload DTO; decoded via IpcMessageCodec.GetPayload<TPayload>.
        [DataMember(Order = 6)]
        public string Payload { get; set; }
    }
}
