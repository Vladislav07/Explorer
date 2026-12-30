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
        public const string CreateConversation = "CreateConversation";
        public const string ListConversations = "ListConversations";
        public const string GetConversation = "GetConversation";
        public const string RenameConversation = "RenameConversation";
        public const string DeleteConversation = "DeleteConversation";
        public const string PairingCandidatesRequest = "PairingCandidatesRequest";
        public const string PairingDecisionRequest = "PairingDecisionRequest";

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
        public const string ConversationCreated = "ConversationCreated";
        public const string ConversationListResponse = "ConversationListResponse";
        public const string ConversationDetails = "ConversationDetails";
        public const string ConversationRenamed = "ConversationRenamed";
        public const string ConversationDeleted = "ConversationDeleted";
        public const string PersistenceWarning = "PersistenceWarning";
        public const string PairingCandidatesResponse = "PairingCandidatesResponse";
        public const string PairingStatus = "PairingStatus";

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
                case CreateConversation:
                case ListConversations:
                case GetConversation:
                case RenameConversation:
                case DeleteConversation:
                case ConversationCreated:
                case ConversationListResponse:
                case ConversationDetails:
                case ConversationRenamed:
                case ConversationDeleted:
                case PersistenceWarning:
                case PairingCandidatesRequest:
                case PairingDecisionRequest:
                case PairingCandidatesResponse:
                case PairingStatus:
                    return true;
                default:
                    return false;
            }
        }
    }
}
