using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.Contracts.Pil
{
    /// <summary>
    /// Typed codec for PIL channel messages. Uses its own closed MessageType -> DTO map and its own
    /// envelope validation (PilProtocol.ProtocolVersion and PilMessageTypes.IsKnown), never calling
    /// IpcMessageCodec.Create / GetPayload / ValidateEnvelope.
    /// Only envelope byte serialization reuses IpcMessageCodec.Encode / DecodeEnvelope (envelope-only),
    /// and DataContractJsonSerializer handles concrete payloads as UTF-8 without BOM.
    /// Required field presence is enforced by DataMember(IsRequired = true) during deserialization,
    /// and semantic non-empty/GUID checks are explicitly applied to the deserialized result.
    /// </summary>
    public static class PilMessageCodec
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Dictionary<string, Type> PayloadTypesByMessageType =
            new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { PilMessageTypes.PilHello, typeof(PilHelloPayload) },
                { PilMessageTypes.PilChallenge, typeof(PilChallengePayload) },
                { PilMessageTypes.PilAuthResponse, typeof(PilAuthResponsePayload) },
                { PilMessageTypes.PilAuthResult, typeof(PilAuthResultPayload) },
                { PilMessageTypes.AdapterRegistration, typeof(AdapterRegistrationPayload) },
                { PilMessageTypes.AdapterRegistrationResult, typeof(AdapterRegistrationResultPayload) },
                { PilMessageTypes.AdapterConnectionState, typeof(AdapterConnectionStatePayload) },
                { PilMessageTypes.PilPing, typeof(PilPingRequestPayload) },
                { PilMessageTypes.PilPingResponse, typeof(PilPingResponsePayload) },
                { PilMessageTypes.PilGetCadStatus, typeof(PilGetCadStatusRequestPayload) },
                { PilMessageTypes.PilGetCadStatusResponse, typeof(PilGetCadStatusResponsePayload) },
                { PilMessageTypes.PilCancelOperation, typeof(PilCancelOperationPayload) },
                { PilMessageTypes.PilLinkEvent, typeof(PilLinkEventPayload) },
                { PilMessageTypes.PilError, typeof(PilErrorPayload) }
            };

        public static Type GetPayloadType(string messageType)
        {
            Type type;
            return messageType != null && PayloadTypesByMessageType.TryGetValue(messageType, out type) ? type : null;
        }

        public static IpcEnvelope Create<TPayload>(string messageType, string requestId, TPayload payload)
            where TPayload : class
        {
            if (string.IsNullOrWhiteSpace(requestId))
            {
                throw new ArgumentException("RequestId must be non-empty.", nameof(requestId));
            }

            Type expectedType = GetPayloadType(messageType);
            if (expectedType == null || !PilMessageTypes.IsKnown(messageType))
            {
                throw new IpcProtocolException(PilErrorCodes.UnknownMessageType, "Unknown PIL message type: " + messageType);
            }

            if (payload == null || payload.GetType() != expectedType)
            {
                throw new ArgumentException("Payload type does not match PIL message type " + messageType + ".", nameof(payload));
            }

            return new IpcEnvelope
            {
                ProtocolVersion = PilProtocol.ProtocolVersion,
                MessageId = Guid.NewGuid().ToString("N"),
                MessageType = messageType,
                RequestId = requestId,
                ConversationId = null,
                Payload = SerializeToJson(payload, expectedType)
            };
        }

        public static void ValidateEnvelope(IpcEnvelope envelope)
        {
            if (envelope == null)
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidEnvelope, "Envelope is null.");
            }

            if (envelope.ProtocolVersion != PilProtocol.ProtocolVersion)
            {
                throw new IpcProtocolException(
                    PilErrorCodes.UnsupportedProtocolVersion,
                    "Unsupported PIL ProtocolVersion " + envelope.ProtocolVersion + ". Expected " + PilProtocol.ProtocolVersion + ".");
            }

            if (string.IsNullOrWhiteSpace(envelope.MessageId))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidEnvelope, "MessageId is required.");
            }

            if (!PilMessageTypes.IsKnown(envelope.MessageType))
            {
                throw new IpcProtocolException(PilErrorCodes.UnknownMessageType, "Unknown or empty PIL MessageType.");
            }

            if (string.IsNullOrWhiteSpace(envelope.RequestId))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidEnvelope, "RequestId is required.");
            }
        }

        public static TPayload GetPayload<TPayload>(IpcEnvelope envelope)
            where TPayload : class
        {
            ValidateEnvelope(envelope);

            Type expectedType = GetPayloadType(envelope.MessageType);
            if (expectedType == null || expectedType != typeof(TPayload))
            {
                throw new IpcProtocolException(
                    PilErrorCodes.PayloadTypeMismatch,
                    "Payload of type " + typeof(TPayload).Name + " cannot be read for PIL message type " + envelope.MessageType + ".");
            }

            if (string.IsNullOrWhiteSpace(envelope.Payload))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Payload JSON is empty.");
            }

            string trimmedPayload = envelope.Payload.TrimStart();
            if (trimmedPayload.Length == 0 || trimmedPayload[0] != '{')
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Payload JSON root must be an object '{...}'.");
            }

            TPayload result;
            try
            {
                byte[] bytes = Utf8NoBom.GetBytes(envelope.Payload);
                using (var ms = new MemoryStream(bytes, false))
                {
                    var serializer = new DataContractJsonSerializer(typeof(TPayload));
                    result = (TPayload)serializer.ReadObject(ms);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Payload does not match PIL DTO " + typeof(TPayload).Name + ".");
            }

            if (result == null)
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Payload deserialized to null.");
            }

            ValidatePayloadSemantics(result);
            return result;
        }

        public static byte[] Encode(IpcEnvelope envelope)
        {
            if (envelope == null)
            {
                throw new ArgumentNullException(nameof(envelope));
            }

            return IpcMessageCodec.Encode(envelope);
        }

        public static IpcEnvelope DecodeEnvelope(byte[] utf8Json)
        {
            return IpcMessageCodec.DecodeEnvelope(utf8Json);
        }

        private static void ValidatePayloadSemantics(object payload)
        {
            if (payload is PilHelloPayload hello)
            {
                RequireNonEmptyString(hello.AdapterKind, "AdapterKind");
                RequireCanonicalGuid(hello.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(hello.ClientNonce, "ClientNonce");
                ValidateOptionalGuid(hello.AdapterId, "AdapterId");
                ValidateOptionalGuid(hello.BridgeInstanceId, "BridgeInstanceId");
            }
            else if (payload is PilChallengePayload challenge)
            {
                RequireCanonicalGuid(challenge.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(challenge.ServerNonce, "ServerNonce");
            }
            else if (payload is PilAuthResponsePayload authResponse)
            {
                RequireCanonicalGuid(authResponse.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(authResponse.ClientProof, "ClientProof");
            }
            else if (payload is PilAuthResultPayload authResult)
            {
                RequireCanonicalGuid(authResult.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(authResult.State, "State");
                ValidateOptionalGuid(authResult.AdapterId, "AdapterId");
            }
            else if (payload is AdapterRegistrationPayload registration)
            {
                RequireCanonicalGuid(registration.AdapterId, "AdapterId");
                RequireCanonicalGuid(registration.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(registration.AdapterKind, "AdapterKind");
                RequireCanonicalGuid(registration.BridgeInstanceId, "BridgeInstanceId");
            }
            else if (payload is AdapterRegistrationResultPayload registrationResult)
            {
                RequireCanonicalGuid(registrationResult.AdapterId, "AdapterId");
                RequireCanonicalGuid(registrationResult.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(registrationResult.State, "State");
                ValidateOptionalGuid(registrationResult.HostSessionId, "HostSessionId");
            }
            else if (payload is AdapterConnectionStatePayload connectionState)
            {
                RequireCanonicalGuid(connectionState.AdapterId, "AdapterId");
                RequireCanonicalGuid(connectionState.AdapterInstanceId, "AdapterInstanceId");
                RequireNonEmptyString(connectionState.HostLinkState, "HostLinkState");
                RequireNonEmptyString(connectionState.AddInLinkState, "AddInLinkState");
                RequireNonEmptyString(connectionState.OverallState, "OverallState");
                RequireNonEmptyString(connectionState.TimestampUtc, "TimestampUtc");
                ValidateOptionalGuid(connectionState.BridgeInstanceId, "BridgeInstanceId");
            }
            else if (payload is PilPingRequestPayload pingRequest)
            {
                RequireNonEmptyString(pingRequest.Message, "Message");
            }
            else if (payload is PilPingResponsePayload pingResponse)
            {
                RequireNonEmptyString(pingResponse.Echo, "Echo");
                RequireNonEmptyString(pingResponse.ResponderRole, "ResponderRole");
                RequireNonEmptyString(pingResponse.RespondedUtc, "RespondedUtc");
            }
            else if (payload is PilGetCadStatusRequestPayload statusRequest)
            {
                RequireCanonicalGuid(statusRequest.OperationId, "OperationId");
            }
            else if (payload is PilGetCadStatusResponsePayload statusResponse)
            {
                RequireCanonicalGuid(statusResponse.OperationId, "OperationId");
                RequireNonEmptyString(statusResponse.Status, "Status");
                RequireNonEmptyString(statusResponse.CompletedUtc, "CompletedUtc");
            }
            else if (payload is PilCancelOperationPayload cancel)
            {
                RequireCanonicalGuid(cancel.OperationId, "OperationId");
            }
            else if (payload is PilLinkEventPayload linkEvent)
            {
                RequireNonEmptyString(linkEvent.EventKind, "EventKind");
                RequireNonEmptyString(linkEvent.WhichLink, "WhichLink");
                RequireNonEmptyString(linkEvent.TimestampUtc, "TimestampUtc");
            }
            else if (payload is PilErrorPayload error)
            {
                RequireNonEmptyString(error.ErrorCode, "ErrorCode");
                RequireNonEmptyString(error.Message, "Message");
            }
        }

        private static void RequireNonEmptyString(string value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Required string field " + fieldName + " must not be null or empty.");
            }
        }

        private static void RequireCanonicalGuid(string value, string fieldName)
        {
            RequireNonEmptyString(value, fieldName);
            if (!IsCanonicalLowercaseGuid(value))
            {
                throw new IpcProtocolException(PilErrorCodes.InvalidPayload, "Field " + fieldName + " must be a canonical lowercase GUID ('D' format).");
            }
        }

        private static void ValidateOptionalGuid(string value, string fieldName)
        {
            if (value != null)
            {
                RequireCanonicalGuid(value, fieldName);
            }
        }

        private static bool IsCanonicalLowercaseGuid(string value)
        {
            Guid parsed;
            if (string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value, out parsed))
            {
                return false;
            }

            // Additional canonical representation check: exact lowercase hyphenated "D" string, no braces/no uppercase/no extra chars.
            return string.Equals(value, parsed.ToString("D"), StringComparison.Ordinal);
        }

        private static string SerializeToJson(object value, Type type)
        {
            using (var ms = new MemoryStream())
            {
                var serializer = new DataContractJsonSerializer(type);
                serializer.WriteObject(ms, value);
                return Utf8NoBom.GetString(ms.ToArray());
            }
        }
    }
}
