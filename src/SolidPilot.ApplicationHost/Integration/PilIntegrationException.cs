using System;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// Minimal integration exception with a machine-readable Code (modeled on ConversationPersistenceException)
    /// so PIL integration errors never mix with chat persistence errors. Messages are safe (no secrets/nonces).
    /// </summary>
    public sealed class PilIntegrationException : Exception
    {
        public string Code { get; }

        public PilIntegrationException(string code, string message, Exception innerException = null)
            : base(message, innerException)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
        }
    }

    public static class PilIntegrationErrorCodes
    {
        public const string StorageUnavailable = "StorageUnavailable";
        public const string AdapterNotRegistered = "AdapterNotRegistered";
        public const string AdapterRevoked = "AdapterRevoked";
        public const string AdapterTrustUnconfirmed = "AdapterTrustUnconfirmed";
        public const string AuthFailed = "AuthFailed";
        public const string StaleSequence = "StaleSequence";
        public const string SequenceExhausted = "SequenceExhausted";
        public const string InvalidStateTransition = "InvalidStateTransition";
        public const string PairingConsentDenied = "PairingConsentDenied";
        public const string PairingGrantInvalid = "PairingGrantInvalid";
        public const string PairingGrantExpired = "PairingGrantExpired";
        public const string ProtocolViolation = "ProtocolViolation";
        public const string BridgeProcessUnavailable = "BridgeProcessUnavailable";
        public const string ClientProcessMismatch = "ClientProcessMismatch";
    }
}
