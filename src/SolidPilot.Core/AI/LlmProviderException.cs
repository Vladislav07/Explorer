using System;

namespace SolidPilot.Core.AI
{
    public enum LlmErrorCategory
    {
        MissingApiKey,
        Authentication,
        PermissionDenied,
        ModelOrEndpointNotFound,
        RateLimitOrQuota,
        InvalidRequest,
        ServerError,
        Timeout,
        Network,
        InvalidResponse,
        StreamInterrupted,
        HttpError
    }

    public sealed class LlmProviderException : Exception
    {
        public LlmErrorCategory Category { get; }

        public int? HttpStatusCode { get; }

        public string ProviderErrorType { get; }

        public int? RetryAfterSeconds { get; }

        // Message must be user-safe: never include API keys, Authorization headers or full prompts/stack traces.
        public LlmProviderException(
            LlmErrorCategory category,
            string message,
            int? httpStatusCode = null,
            string providerErrorType = null,
            int? retryAfterSeconds = null,
            Exception innerException = null)
            : base(message, innerException)
        {
            Category = category;
            HttpStatusCode = httpStatusCode;
            ProviderErrorType = providerErrorType;
            RetryAfterSeconds = retryAfterSeconds;
        }
    }
}
