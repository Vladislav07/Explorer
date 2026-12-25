namespace SolidPilot.Contracts.Ipc
{
    public static class IpcMessageTypes
    {
        // UI -> Host
        public const string PingRequest = "PingRequest";
        public const string StartOperationRequest = "StartOperationRequest";
        public const string CancelRequest = "CancelRequest";
        public const string HostShutdownRequest = "HostShutdownRequest";
        public const string ChatCompletionRequest = "ChatCompletionRequest";
        public const string SetApiKeyRequest = "SetApiKeyRequest";
        public const string GetApiKeyStatusRequest = "GetApiKeyStatusRequest";
        public const string DeleteApiKeyRequest = "DeleteApiKeyRequest";
        public const string ValidateProviderRequest = "ValidateProviderRequest";

        // Host -> UI
        public const string PingResponse = "PingResponse";
        public const string OperationStarted = "OperationStarted";
        public const string OperationProgress = "OperationProgress";
        public const string OperationCompleted = "OperationCompleted";
        public const string OperationFailed = "OperationFailed";
        public const string HostShutdownResponse = "HostShutdownResponse";
        public const string ChatStreamChunk = "ChatStreamChunk";
        public const string ChatCompletionCompleted = "ChatCompletionCompleted";
        public const string ChatCompletionFailed = "ChatCompletionFailed";
        public const string ApiKeyStatusResponse = "ApiKeyStatusResponse";
        public const string ProviderStatus = "ProviderStatus";

        public static bool IsKnown(string messageType)
        {
            switch (messageType)
            {
                case PingRequest:
                case StartOperationRequest:
                case CancelRequest:
                case HostShutdownRequest:
                case PingResponse:
                case OperationStarted:
                case OperationProgress:
                case OperationCompleted:
                case OperationFailed:
                case HostShutdownResponse:
                case ChatCompletionRequest:
                case SetApiKeyRequest:
                case GetApiKeyStatusRequest:
                case DeleteApiKeyRequest:
                case ValidateProviderRequest:
                case ChatStreamChunk:
                case ChatCompletionCompleted:
                case ChatCompletionFailed:
                case ApiKeyStatusResponse:
                case ProviderStatus:
                    return true;
                default:
                    return false;
            }
        }
    }
}
