using System;

namespace SolidPilot.Contracts.Pil
{
    /// <summary>
    /// Constants of the PIL integration protocol. Independent from UI IPC v1 IpcDefaults
    /// so that the integration channel can evolve without affecting the UI pipe.
    /// </summary>
    public static class PilProtocol
    {
        public const int ProtocolVersion = 1;

        public const string HostBridgePipeName = "SolidPilot.ApplicationHost.bridge.v1";

        public const string SwAddInPipeName = "SolidPilot.Pil.SwAddIn.v1";

        public const int PreAuthTimeoutSeconds = 10;

        // Default command timeout (seconds) proposed in plan C.3; overridable by session configuration later.
        public const int DefaultCommandTimeoutSeconds = 30;
    }

    /// <summary>
    /// Closed set of PIL MessageType values and direction/state routing predicates.
    /// Deliberately separate from IpcMessageTypes so no PIL type is accepted on the UI pipe.
    /// </summary>
    public static class PilMessageTypes
    {
        public const string PilHello = "PilHello";
        public const string PilChallenge = "PilChallenge";
        public const string PilAuthResponse = "PilAuthResponse";
        public const string PilAuthResult = "PilAuthResult";

        public const string AdapterRegistration = "AdapterRegistration";
        public const string AdapterRegistrationResult = "AdapterRegistrationResult";
        public const string AdapterConnectionState = "AdapterConnectionState";

        public const string PilPing = "PilPing";
        public const string PilPingResponse = "PilPingResponse";

        public const string PilGetCadStatus = "PilGetCadStatus";
        public const string PilGetCadStatusResponse = "PilGetCadStatusResponse";

        public const string PilCancelOperation = "PilCancelOperation";
        public const string PilLinkEvent = "PilLinkEvent";
        public const string PilError = "PilError";

        // Leg directions (T1: Host <-> Bridge, T2: Bridge <-> AddIn; on both legs Bridge is pipe client).
        public const string DirectionHostToBridge = "HostToBridge";
        public const string DirectionBridgeToHost = "BridgeToHost";
        public const string DirectionBridgeToAddIn = "BridgeToAddIn";
        public const string DirectionAddInToBridge = "AddInToBridge";

        private static readonly string[] AllMessageTypes =
        {
            PilHello,
            PilChallenge,
            PilAuthResponse,
            PilAuthResult,
            AdapterRegistration,
            AdapterRegistrationResult,
            AdapterConnectionState,
            PilPing,
            PilPingResponse,
            PilGetCadStatus,
            PilGetCadStatusResponse,
            PilCancelOperation,
            PilLinkEvent,
            PilError
        };

        /// <summary>Returns a new array with all 14 known PIL message types.</summary>
        public static string[] GetAll()
        {
            return (string[])AllMessageTypes.Clone();
        }

        public static bool IsKnown(string messageType)
        {
            switch (messageType)
            {
                case PilHello:
                case PilChallenge:
                case PilAuthResponse:
                case PilAuthResult:
                case AdapterRegistration:
                case AdapterRegistrationResult:
                case AdapterConnectionState:
                case PilPing:
                case PilPingResponse:
                case PilGetCadStatus:
                case PilGetCadStatusResponse:
                case PilCancelOperation:
                case PilLinkEvent:
                case PilError:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Strict client-to-server whitelist allowed while the session is in PreAuth.
        /// Per Foundation rule only PilHello and PilAuthResponse are allowed here.
        /// </summary>
        public static bool IsPreAuthAllowed(string messageType)
        {
            return string.Equals(messageType, PilHello, StringComparison.Ordinal)
                || string.Equals(messageType, PilAuthResponse, StringComparison.Ordinal);
        }

        /// <summary>
        /// Server-to-client messages that can appear during PreAuth (challenge/auth result or protocol error).
        /// They are responses to the client handshake, never incoming client PreAuth requests (IsPreAuthAllowed is false for them).
        /// </summary>
        public static bool IsPreAuthServerResponse(string messageType)
        {
            switch (messageType)
            {
                case PilChallenge:
                case PilAuthResult:
                case PilError:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Stateless direction table for message types on leg T1 (HostToBridge / BridgeToHost)
        /// or leg T2 (BridgeToAddIn / AddInToBridge). Enforces plan C.3 direction rules,
        /// for example AddIn never sends commands (PilGetCadStatus, PilCancelOperation) to Host,
        /// and only Bridge sends AdapterRegistration to Host (never from Host direction).
        /// </summary>
        public static bool IsDirectionAllowed(string messageType, string direction)
        {
            if (!IsKnown(messageType) || string.IsNullOrEmpty(direction))
            {
                return false;
            }

            bool toBridgeOrAddIn = string.Equals(direction, DirectionHostToBridge, StringComparison.Ordinal)
                || string.Equals(direction, DirectionBridgeToAddIn, StringComparison.Ordinal);
            bool toHostOrAddIn = string.Equals(direction, DirectionBridgeToHost, StringComparison.Ordinal)
                || string.Equals(direction, DirectionAddInToBridge, StringComparison.Ordinal);
            bool clientToServer = string.Equals(direction, DirectionBridgeToHost, StringComparison.Ordinal)
                || string.Equals(direction, DirectionBridgeToAddIn, StringComparison.Ordinal);
            bool serverToClient = string.Equals(direction, DirectionHostToBridge, StringComparison.Ordinal)
                || string.Equals(direction, DirectionAddInToBridge, StringComparison.Ordinal);
            bool t1Leg = string.Equals(direction, DirectionHostToBridge, StringComparison.Ordinal)
                || string.Equals(direction, DirectionBridgeToHost, StringComparison.Ordinal);
            bool knownLeg = t1Leg
                || string.Equals(direction, DirectionBridgeToAddIn, StringComparison.Ordinal)
                || string.Equals(direction, DirectionAddInToBridge, StringComparison.Ordinal);

            if (!knownLeg)
            {
                return false;
            }

            switch (messageType)
            {
                case PilHello:
                case PilAuthResponse:
                    // Pipe client (Bridge on both legs) -> pipe server (Host on T1, AddIn on T2).
                    return clientToServer;

                case PilChallenge:
                case PilAuthResult:
                    // Pipe server -> pipe client during PreAuth.
                    return serverToClient;

                case AdapterRegistration:
                    // Only Bridge registers adapter with Host on T1.
                    return string.Equals(direction, DirectionBridgeToHost, StringComparison.Ordinal);

                case AdapterRegistrationResult:
                    // Only Host answers registration result to Bridge on T1.
                    return string.Equals(direction, DirectionHostToBridge, StringComparison.Ordinal);

                case AdapterConnectionState:
                    // Connection state summary is exchanged on T1 in either direction.
                    return t1Leg;

                case PilPing:
                    // Ping towards a target node: Host->Bridge (ping Bridge) or Bridge->AddIn (ping AddIn).
                    return toBridgeOrAddIn;

                case PilPingResponse:
                    // Response back along the pipeline: AddIn->Bridge and Bridge->Host.
                    return toHostOrAddIn;

                case PilGetCadStatus:
                    // Host->Bridge and Bridge->AddIn only; never AddIn->Bridge or Bridge->Host as a command.
                    return toBridgeOrAddIn;

                case PilGetCadStatusResponse:
                    // AddIn->Bridge and Bridge->Host only.
                    return toHostOrAddIn;

                case PilCancelOperation:
                    // Host->Bridge and Bridge->AddIn only; AddIn never originates CancelOperation.
                    return toBridgeOrAddIn;

                case PilLinkEvent:
                    // Lifecycle link notifications: Bridge->AddIn, Bridge->Host, and Host shutdown notice Host->Bridge.
                    return string.Equals(direction, DirectionBridgeToAddIn, StringComparison.Ordinal)
                        || string.Equals(direction, DirectionBridgeToHost, StringComparison.Ordinal)
                        || string.Equals(direction, DirectionHostToBridge, StringComparison.Ordinal);

                case PilError:
                    // Protocol errors can be returned by either peer on either leg.
                    return true;

                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Closed string error codes for PIL channel and operations. Framing/validation values match
    /// existing IpcErrorCodes strings so IpcFraming exceptions can be handled uniformly.
    /// </summary>
    public static class PilErrorCodes
    {
        public const string MalformedMessage = "MalformedMessage";
        public const string InvalidEnvelope = "InvalidEnvelope";
        public const string InvalidPayload = "InvalidPayload";
        public const string PayloadTypeMismatch = "PayloadTypeMismatch";
        public const string UnsupportedProtocolVersion = "UnsupportedProtocolVersion";
        public const string UnknownMessageType = "UnknownMessageType";
        public const string InvalidFrameLength = "InvalidFrameLength";
        public const string FrameTooLarge = "FrameTooLarge";
        public const string DuplicateRequestId = "DuplicateRequestId";

        public const string PreAuthRequired = "PreAuthRequired";
        public const string AuthFailed = "AuthFailed";
        public const string PairingRequired = "PairingRequired";
        public const string PairingGrantInvalid = "PairingGrantInvalid";
        public const string PairingGrantExpired = "PairingGrantExpired";

        public const string AdapterAlreadyConnected = "AdapterAlreadyConnected";
        public const string AdapterInstanceMismatch = "AdapterInstanceMismatch";
        public const string AdapterNotReady = "AdapterNotReady";

        public const string PermissionDenied = "PermissionDenied";
        public const string MutatingCommandDenied = "MutatingCommandDenied";

        public const string OperationBusy = "OperationBusy";
        public const string OperationNotFound = "OperationNotFound";
        public const string OperationTimeout = "OperationTimeout";
        public const string OperationInterrupted = "OperationInterrupted";
        public const string DuplicateOperation = "DuplicateOperation";
        public const string OperationException = "OperationException";

        public const string StorageUnavailable = "StorageUnavailable";
        public const string StateMismatch = "StateMismatch";
        public const string ContextBlocked = "ContextBlocked";
        public const string ComCallFailed = "ComCallFailed";
        public const string InvalidStateTransition = "InvalidStateTransition";
    }

    /// <summary>
    /// Terminal operation statuses on the wire.
    /// Neither Failed nor Interrupted guarantees the absence of partial changes in the model.
    /// Intentionally separate from OperationOutcomes (Succeeded/Cancelled).
    /// </summary>
    public static class PilOperationStatuses
    {
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
        public const string Interrupted = "Interrupted";
        public const string Failed = "Failed";

        public static bool IsTerminal(string status)
        {
            switch (status)
            {
                case Completed:
                case Cancelled:
                case Interrupted:
                case Failed:
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Values for physical channel and adapter connection state DTO fields.
    /// </summary>
    public static class PilConnectionStates
    {
        public const string Disconnected = "Disconnected";
        public const string PreAuth = "PreAuth";
        public const string Authenticated = "Authenticated";
        public const string Registering = "Registering";
        public const string Ready = "Ready";
        public const string Suspended = "Suspended";
        public const string Stopping = "Stopping";

        public static bool IsKnown(string state)
        {
            switch (state)
            {
                case Disconnected:
                case PreAuth:
                case Authenticated:
                case Registering:
                case Ready:
                case Suspended:
                case Stopping:
                    return true;
                default:
                    return false;
            }
        }
    }
}
