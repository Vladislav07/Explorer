namespace SolidPilot.Contracts.Ipc
{
    public static class IpcDefaults
    {
        public const int ProtocolVersion = 1;

        public const string PipeName = "SolidPilot.ApplicationHost.ipc.v1";

        // Maximum size of a single JSON frame payload (1 MiB).
        public const int MaxMessageBytes = 1024 * 1024;
    }
}
