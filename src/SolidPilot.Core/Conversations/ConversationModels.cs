namespace SolidPilot.Core.Conversations
{
    public static class ConversationMessageStatuses
    {
        public const string Pending = "Pending";
        public const string Streaming = "Streaming";
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
        public const string Failed = "Failed";
        public const string Interrupted = "Interrupted";
    }

    public sealed class ConversationRecord
    {
        public string Id { get; set; }

        public string Title { get; set; }

        public string CreatedUtc { get; set; }

        public string UpdatedUtc { get; set; }

        public string LastMessageUtc { get; set; }

        public string LastModel { get; set; }

        public bool TitleManuallySet { get; set; }

        public int MessageCount { get; set; }
    }

    public sealed class MessageRecord
    {
        public string Id { get; set; }

        public string ConversationId { get; set; }

        public long Sequence { get; set; }

        public string Role { get; set; }

        public string Content { get; set; }

        public string ReasoningContent { get; set; }

        public string Status { get; set; }

        public string Model { get; set; }

        public string FinishReason { get; set; }

        public string ErrorCategory { get; set; }

        public string ErrorMessage { get; set; }

        public long? PromptTokens { get; set; }

        public long? CompletionTokens { get; set; }

        public long? TotalTokens { get; set; }

        public string CreatedUtc { get; set; }

        public string UpdatedUtc { get; set; }

        public string RequestId { get; set; }
    }

    public sealed class ConversationListPage
    {
        public System.Collections.Generic.List<ConversationRecord> Items { get; set; } = new System.Collections.Generic.List<ConversationRecord>();

        public int TotalCount { get; set; }

        public int Offset { get; set; }

        public int Limit { get; set; }
    }

    public sealed class ConversationHistoryPage
    {
        public ConversationRecord Conversation { get; set; }

        public System.Collections.Generic.List<MessageRecord> Messages { get; set; } = new System.Collections.Generic.List<MessageRecord>();

        public int TotalMessages { get; set; }

        public int Offset { get; set; }

        public bool HasMore { get; set; }
    }

    public sealed class ConversationTurnStart
    {
        public bool Success { get; set; }

        public string ErrorCode { get; set; }

        public string ErrorMessage { get; set; }

        public string UserMessageId { get; set; }

        public string AssistantMessageId { get; set; }

        public bool TitleChanged { get; set; }

        public string Title { get; set; }
    }
}
