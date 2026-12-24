namespace SolidPilot.Contracts.Ipc
{
    public static class IpcMessageTypes
    {
        // UI -> Host
        public const string PingRequest = "PingRequest";
        public const string StartOperationRequest = "StartOperationRequest";
        public const string CancelRequest = "CancelRequest";
        public const string HostShutdownRequest = "HostShutdownRequest";

        // Host -> UI
        public const string PingResponse = "PingResponse";
        public const string OperationStarted = "OperationStarted";
        public const string OperationProgress = "OperationProgress";
        public const string OperationCompleted = "OperationCompleted";
        public const string OperationFailed = "OperationFailed";
        public const string HostShutdownResponse = "HostShutdownResponse";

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
                    return true;
                default:
                    return false;
            }
        }
    }
}
