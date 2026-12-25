using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SolidPilot.Contracts.Ipc
{
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class EmptyPayload
    {
    }

    public static class ApiKeyStatuses
    {
        public const string NotConfigured = "NotConfigured";
        public const string Configured = "Configured";
        public const string Saved = "Saved";
        public const string Deleted = "Deleted";
        public const string Unavailable = "Unavailable";
        public const string SaveError = "SaveError";
        public const string DeleteError = "DeleteError";
    }

    public static class ChatOutcomes
    {
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ChatMessageDto
    {
        [DataMember(Order = 1)]
        public string Role { get; set; }

        [DataMember(Order = 2)]
        public string Content { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string ReasoningContent { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ChatCompletionRequestPayload
    {
        [DataMember(Order = 1)]
        public List<ChatMessageDto> Messages { get; set; } = new List<ChatMessageDto>();

        [DataMember(Order = 2)]
        public string Model { get; set; }

        [DataMember(Order = 3)]
        public bool Stream { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string SystemPrompt { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public int? MaxCompletionTokens { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public string ReasoningEffort { get; set; }

        // Additive optional fields for Host-owned SQLite persistence (default false/null keeps legacy behavior).
        [DataMember(Order = 7, EmitDefaultValue = false)]
        public bool PersistToHistory { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public string UserMessage { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ChatStreamChunkPayload
    {
        [DataMember(Order = 1)]
        public int Sequence { get; set; }

        [DataMember(Order = 2)]
        public string ContentDelta { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string Model { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ChatCompletionCompletedPayload
    {
        [DataMember(Order = 1)]
        public string Outcome { get; set; }

        [DataMember(Order = 2)]
        public string FullContent { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string FinishReason { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string Model { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string ReasoningContent { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public long? PromptTokens { get; set; }

        [DataMember(Order = 7, EmitDefaultValue = false)]
        public long? CompletionTokens { get; set; }

        [DataMember(Order = 8, EmitDefaultValue = false)]
        public long? TotalTokens { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ChatCompletionFailedPayload
    {
        [DataMember(Order = 1)]
        public string Category { get; set; }

        [DataMember(Order = 2)]
        public string Message { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public int? HttpStatusCode { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string ProviderErrorType { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string PartialContent { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public int? RetryAfterSeconds { get; set; }
    }

    // Dedicated configuration command ONLY: never logged, never persisted by Host outside Credential Manager,
    // never echoed back in responses.
    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class SetApiKeyRequestPayload
    {
        [DataMember(Order = 1)]
        public string ApiKey { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ApiKeyStatusResponsePayload
    {
        [DataMember(Order = 1)]
        public bool HasKey { get; set; }

        [DataMember(Order = 2)]
        public string Status { get; set; }

        [DataMember(Order = 3)]
        public string Message { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string BaseUrl { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string DefaultModel { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ValidateProviderRequestPayload
    {
        [DataMember(Order = 1, EmitDefaultValue = false)]
        public string Model { get; set; }
    }

    [DataContract(Namespace = "urn:solidpilot:ipc")]
    public sealed class ProviderStatusPayload
    {
        [DataMember(Order = 1)]
        public bool Success { get; set; }

        [DataMember(Order = 2)]
        public string Category { get; set; }

        [DataMember(Order = 3)]
        public string Message { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string BaseUrl { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string Model { get; set; }

        [DataMember(Order = 6)]
        public bool RequestedModelAvailable { get; set; }

        [DataMember(Order = 7)]
        public List<string> AvailableModels { get; set; } = new List<string>();
    }
}
