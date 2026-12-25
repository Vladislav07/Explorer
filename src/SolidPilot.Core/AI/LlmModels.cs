using System.Collections.Generic;

namespace SolidPilot.Core.AI
{
    public static class LlmRoles
    {
        public const string System = "system";
        public const string User = "user";
        public const string Assistant = "assistant";

        public static bool IsValid(string role)
        {
            return role == System || role == User || role == Assistant;
        }
    }

    public sealed class LlmMessage
    {
        public string Role { get; set; }

        public string Content { get; set; }

        // Optional reasoning trace retained for providers with preserved-thinking multi-turn semantics.
        public string ReasoningContent { get; set; }
    }

    public sealed class LlmCompletionRequest
    {
        public string Model { get; set; }

        public IList<LlmMessage> Messages { get; set; } = new List<LlmMessage>();

        public int? MaxCompletionTokens { get; set; }

        public string ReasoningEffort { get; set; }

        // Per-request timeout override; null uses provider configured timeout.
        public System.TimeSpan? Timeout { get; set; }
    }

    public sealed class LlmUsage
    {
        public long PromptTokens { get; set; }

        public long CompletionTokens { get; set; }

        public long TotalTokens { get; set; }
    }

    public sealed class LlmCompletionResponse
    {
        public string Model { get; set; }

        public string Content { get; set; }

        public string ReasoningContent { get; set; }

        public string FinishReason { get; set; }

        public LlmUsage Usage { get; set; }
    }

    public enum LlmStreamEventType
    {
        ContentDelta,
        ReasoningDelta,
        Completed
    }

    public sealed class LlmStreamEvent
    {
        public LlmStreamEventType Type { get; set; }

        public string ContentDelta { get; set; }

        public string ReasoningDelta { get; set; }

        public string Model { get; set; }

        public string FinishReason { get; set; }

        public LlmUsage Usage { get; set; }

        public string ReasoningContent { get; set; }
    }

    public sealed class LlmModelInfo
    {
        public string Id { get; set; }

        public long ContextLength { get; set; }
    }

    public sealed class LlmConnectionStatus
    {
        public bool IsConnected { get; set; }

        public string Message { get; set; }

        public IReadOnlyList<LlmModelInfo> Models { get; set; } = new List<LlmModelInfo>();
    }
}
