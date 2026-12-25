using System.Runtime.Serialization;

namespace SolidPilot.ApplicationHost.AI
{
    // OpenAI-compatible wire DTOs private to KimiProvider — never exposed outside provider adapter.

    [DataContract]
    internal sealed class KimiStreamOptions
    {
        [DataMember(Name = "include_usage", Order = 1)]
        public bool IncludeUsage { get; set; }
    }

    [DataContract]
    internal sealed class KimiChatRequest
    {
        [DataMember(Name = "model", Order = 1)]
        public string Model { get; set; }

        [DataMember(Name = "messages", Order = 2)]
        public System.Collections.Generic.List<KimiMessageDto> Messages { get; set; }

        [DataMember(Name = "stream", Order = 3)]
        public bool Stream { get; set; }

        // Omitted when null: stream_options sent ONLY for streaming requests.
        [DataMember(Name = "stream_options", Order = 4, EmitDefaultValue = false)]
        public KimiStreamOptions StreamOptions { get; set; }

        [DataMember(Name = "max_completion_tokens", Order = 5, EmitDefaultValue = false)]
        public int? MaxCompletionTokens { get; set; }

        [DataMember(Name = "reasoning_effort", Order = 6, EmitDefaultValue = false)]
        public string ReasoningEffort { get; set; }
        // NOTE: temperature, top_p, n, presence_penalty, frequency_penalty, thinking are intentionally NOT sent —
        // for K3 models they are fixed by the platform and passing other values causes HTTP 400.
    }

    [DataContract]
    internal sealed class KimiMessageDto
    {
        [DataMember(Name = "role", Order = 1)]
        public string Role { get; set; }

        [DataMember(Name = "content", Order = 2)]
        public string Content { get; set; }

        [DataMember(Name = "reasoning_content", Order = 3, EmitDefaultValue = false)]
        public string ReasoningContent { get; set; }
    }

    [DataContract]
    internal sealed class KimiUsageDto
    {
        [DataMember(Name = "prompt_tokens")]
        public long PromptTokens { get; set; }

        [DataMember(Name = "completion_tokens")]
        public long CompletionTokens { get; set; }

        [DataMember(Name = "total_tokens")]
        public long TotalTokens { get; set; }
    }

    [DataContract]
    internal sealed class KimiDeltaOrMessageDto
    {
        [DataMember(Name = "role")]
        public string Role { get; set; }

        [DataMember(Name = "content")]
        public string Content { get; set; }

        [DataMember(Name = "reasoning_content")]
        public string ReasoningContent { get; set; }
    }

    [DataContract]
    internal sealed class KimiChoiceDto
    {
        [DataMember(Name = "index")]
        public int Index { get; set; }

        [DataMember(Name = "message")]
        public KimiDeltaOrMessageDto Message { get; set; }

        [DataMember(Name = "delta")]
        public KimiDeltaOrMessageDto Delta { get; set; }

        [DataMember(Name = "finish_reason")]
        public string FinishReason { get; set; }

        [DataMember(Name = "usage")]
        public KimiUsageDto Usage { get; set; }
    }

    [DataContract]
    internal sealed class KimiChatCompletionDto
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "model")]
        public string Model { get; set; }

        [DataMember(Name = "choices")]
        public System.Collections.Generic.List<KimiChoiceDto> Choices { get; set; }

        [DataMember(Name = "usage")]
        public KimiUsageDto Usage { get; set; }
    }

    [DataContract]
    internal sealed class KimiErrorDto
    {
        [DataMember(Name = "message")]
        public string Message { get; set; }

        [DataMember(Name = "type")]
        public string Type { get; set; }
        // 'code' omitted intentionally: servers may encode it as string or number.
    }

    [DataContract]
    internal sealed class KimiErrorEnvelopeDto
    {
        [DataMember(Name = "error")]
        public KimiErrorDto Error { get; set; }
    }

    [DataContract]
    internal sealed class KimiModelDto
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "context_length")]
        public long ContextLength { get; set; }
    }

    [DataContract]
    internal sealed class KimiModelsResponseDto
    {
        [DataMember(Name = "data")]
        public System.Collections.Generic.List<KimiModelDto> Data { get; set; }
    }
}
