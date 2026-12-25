using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Ipc
{
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ConversationSummaryDto
    {
        [DataMember(Order = 1)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2)]
        public string Title { get; set; }

        [DataMember(Order = 3)]
        public string CreatedUtc { get; set; }

        [DataMember(Order = 4)]
        public string UpdatedUtc { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string LastMessageUtc { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string LastModel { get; set; }

        [DataMember(Order = 7)]
        public int MessageCount { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ConversationMessageDto
    {
        [DataMember(Order = 1)]
        public string MessageId { get; set; }

        [DataMember(Order = 2)]
        public string ConversationId { get; set; }

        [DataMember(Order = 3)]
        public long Sequence { get; set; }

        [DataMember(Order = 4)]
        public string Role { get; set; }

        [DataMember(Order = 5)]
        public string Content { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string ReasoningContent { get; set; }

        [DataMember(Order = 7)]
        public string Status { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string Model { get; set; }

        [DataMember(Order = 9, EmitDefaultValue = false)]
        public string FinishReason { get; set; }

        [DataMember(Order = 10, EmitDefaultValue = false)]
        public string ErrorCategory { get; set; }

        [DataMember(Order = 11, EmitDefaultValue = false)]
        public string ErrorMessage { get; set; }

        [DataMember(Order = 12, EmitDefaultValue = false)]
        public long? PromptTokens { get; set; }

        [DataMember(Order = 13, EmitDefaultValue = false)]
        public long? CompletionTokens { get; set; }

        [DataMember(Order = 14, EmitDefaultValue = false)]
        public long? TotalTokens { get; set; }

        [DataMember(Order = 15)]
        public string CreatedUtc { get; set; }

        [DataMember(Order = 16, EmitDefaultValue = false)]
        public string UpdatedUtc { get; set; }

        [DataMember(Order = 17, EmitDefaultValue = false)]
        public string RequestId { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class CreateConversationRequestPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string Title { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string ModelId { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ListConversationsRequestPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public int? Limit { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public int? Offset { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ListConversationsResponsePayload
    {
        [DataMember(Order = 1)]
        public List<ConversationSummaryDto> Conversations { get; set; } = new List<ConversationSummaryDto>();

        [DataMember(Order = 2)]
        public int TotalCount { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class GetConversationRequestPayload
    {
        [DataMember(Order = 1)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public int? Limit { get; set; }

        // When omitted (null), the latest page (tail of conversation) is returned.
        [DataMember(Order = 3, EmitDefaultValue = false)]
        public int? Offset { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ConversationHistoryPayload
    {
        [DataMember(Order = 1)]
        public ConversationSummaryDto Conversation { get; set; }

        [DataMember(Order = 2)]
        public List<ConversationMessageDto> Messages { get; set; } = new List<ConversationMessageDto>();

        [DataMember(Order = 3)]
        public int TotalMessages { get; set; }

        [DataMember(Order = 4)]
        public int Offset { get; set; }

        [DataMember(Order = 5)]
        public bool HasMore { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class RenameConversationRequestPayload
    {
        [DataMember(Order = 1)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2)]
        public string Title { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class RenameConversationResponsePayload
    {
        [DataMember(Order = 1)]
        public ConversationSummaryDto Conversation { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class DeleteConversationRequestPayload
    {
        [DataMember(Order = 1)]
        public string ConversationId { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class DeleteConversationResponsePayload
    {
        [DataMember(Order = 1)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2)]
        public bool Deleted { get; set; }
    }

    // Host -> UI notification about persistence degradation/failure (never contains conversation text or secrets).
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class PersistenceWarningPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public string ConversationId { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string RequestId { get; set; }

        [DataMember(Order = 3)]
        public string Message { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string ErrorCategory { get; set; }
    }
}
