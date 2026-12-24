using System;

namespace SolidPilot.Contracts.Ipc
{
    public sealed class IpcProtocolException : Exception
    {
        public string ErrorCode { get; }

        public IpcProtocolException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = errorCode;
        }
    }
}
