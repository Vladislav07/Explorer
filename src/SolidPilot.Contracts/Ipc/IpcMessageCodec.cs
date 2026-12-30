using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace SolidPilot.Contracts.Ipc
{
    /// <summary>
    /// Central JSON serialization, deserialization and validation for IPC envelopes and payloads.
    /// Shared by UI (.NET Framework 4.8) and Host (.NET 10) via netstandard2.0 DataContractJsonSerializer.
    /// </summary>
    public static class IpcMessageCodec
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Dictionary<string, Type> PayloadTypesByMessageType =
            new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { IpcMessageTypes.PingRequest, typeof(PingRequestPayload) },
                { IpcMessageTypes.PingResponse, typeof(PingResponsePayload) },
                { IpcMessageTypes.StartOperationRequest, typeof(StartOperationRequestPayload) },
                { IpcMessageTypes.CancelRequest, typeof(CancelRequestPayload) },
                { IpcMessageTypes.HostShutdownRequest, typeof(HostShutdownRequestPayload) },
                { IpcMessageTypes.HostShutdownResponse, typeof(HostShutdownResponsePayload) },
                { IpcMessageTypes.OperationStarted, typeof(OperationStartedPayload) },
                { IpcMessageTypes.OperationProgress, typeof(OperationProgressPayload) },
                { IpcMessageTypes.OperationCompleted, typeof(OperationCompletedPayload) },
                { IpcMessageTypes.OperationFailed, typeof(OperationFailedPayload) },
                { IpcMessageTypes.ChatCompletionRequest, typeof(ChatCompletionRequestPayload) },
                { IpcMessageTypes.ChatStreamChunk, typeof(ChatStreamChunkPayload) },
                { IpcMessageTypes.ChatCompletionCompleted, typeof(ChatCompletionCompletedPayload) },
                { IpcMessageTypes.ChatCompletionFailed, typeof(ChatCompletionFailedPayload) },
                { IpcMessageTypes.SetApiKeyRequest, typeof(SetApiKeyRequestPayload) },
                { IpcMessageTypes.GetApiKeyStatusRequest, typeof(EmptyPayload) },
                { IpcMessageTypes.DeleteApiKeyRequest, typeof(EmptyPayload) },
                { IpcMessageTypes.ApiKeyStatusResponse, typeof(ApiKeyStatusResponsePayload) },
                { IpcMessageTypes.ValidateProviderRequest, typeof(ValidateProviderRequestPayload) },
                { IpcMessageTypes.ProviderStatus, typeof(ProviderStatusPayload) },
                { IpcMessageTypes.CreateConversation, typeof(CreateConversationRequestPayload) },
                { IpcMessageTypes.ConversationCreated, typeof(ConversationHistoryPayload) },
                { IpcMessageTypes.ListConversations, typeof(ListConversationsRequestPayload) },
                { IpcMessageTypes.ConversationListResponse, typeof(ListConversationsResponsePayload) },
                { IpcMessageTypes.GetConversation, typeof(GetConversationRequestPayload) },
                { IpcMessageTypes.ConversationDetails, typeof(ConversationHistoryPayload) },
                { IpcMessageTypes.RenameConversation, typeof(RenameConversationRequestPayload) },
                { IpcMessageTypes.ConversationRenamed, typeof(RenameConversationResponsePayload) },
                { IpcMessageTypes.DeleteConversation, typeof(DeleteConversationRequestPayload) },
                { IpcMessageTypes.ConversationDeleted, typeof(DeleteConversationResponsePayload) },
                { IpcMessageTypes.PersistenceWarning, typeof(PersistenceWarningPayload) },
                { IpcMessageTypes.PairingCandidatesRequest, typeof(EmptyPayload) },
                { IpcMessageTypes.PairingCandidatesResponse, typeof(PairingCandidatesResponsePayload) },
                { IpcMessageTypes.PairingDecisionRequest, typeof(PairingDecisionRequestPayload) },
                { IpcMessageTypes.PairingStatus, typeof(PairingStatusPayload) }
            };

        public static IpcEnvelope Create<TPayload>(
            string messageType,
            string requestId,
            TPayload payload,
            string conversationId = null)
            where TPayload : class
        {
            if (string.IsNullOrWhiteSpace(requestId))
            {
                throw new ArgumentException("RequestId must be non-empty.", nameof(requestId));
            }

            Type expectedType = ResolvePayloadType(messageType);
            if (expectedType == null)
            {
                throw new IpcProtocolException(IpcErrorCodes.UnknownMessageType, "Unknown message type: " + messageType);
            }

            if (payload == null || payload.GetType() != expectedType)
            {
                throw new ArgumentException("Payload type does not match message type " + messageType + ".", nameof(payload));
            }

            return new IpcEnvelope
            {
                ProtocolVersion = IpcDefaults.ProtocolVersion,
                MessageId = Guid.NewGuid().ToString("N"),
                MessageType = messageType,
                RequestId = requestId,
                ConversationId = conversationId,
                Payload = SerializeToJson(payload, expectedType)
            };
        }

        public static byte[] Encode(IpcEnvelope envelope)
        {
            if (envelope == null)
            {
                throw new ArgumentNullException(nameof(envelope));
            }

            return Utf8NoBom.GetBytes(SerializeToJson(envelope, typeof(IpcEnvelope)));
        }

        public static IpcEnvelope DecodeEnvelope(byte[] utf8Json)
        {
            if (utf8Json == null || utf8Json.Length == 0)
            {
                throw new IpcProtocolException(IpcErrorCodes.MalformedMessage, "Empty message payload.");
            }

            object raw;
            try
            {
                using (var ms = new MemoryStream(utf8Json, false))
                {
                    var serializer = new DataContractJsonSerializer(typeof(IpcEnvelope));
                    raw = serializer.ReadObject(ms);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // Untrusted wire JSON can surface XmlException/InvalidDataException in addition to SerializationException.
                throw new IpcProtocolException(IpcErrorCodes.MalformedMessage, "Envelope is not valid IPC JSON.");
            }

            var envelope = raw as IpcEnvelope;
            if (envelope == null)
            {
                throw new IpcProtocolException(IpcErrorCodes.MalformedMessage, "Envelope root is not an object.");
            }

            return envelope;
        }

        public static void ValidateEnvelope(IpcEnvelope envelope)
        {
            if (envelope == null)
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidEnvelope, "Envelope is null.");
            }

            if (envelope.ProtocolVersion != IpcDefaults.ProtocolVersion)
            {
                throw new IpcProtocolException(
                    IpcErrorCodes.UnsupportedProtocolVersion,
                    "Unsupported ProtocolVersion " + envelope.ProtocolVersion + ". Expected " + IpcDefaults.ProtocolVersion + ".");
            }

            if (string.IsNullOrWhiteSpace(envelope.MessageId))
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidEnvelope, "MessageId is required.");
            }

            if (!IpcMessageTypes.IsKnown(envelope.MessageType))
            {
                throw new IpcProtocolException(IpcErrorCodes.UnknownMessageType, "Unknown or empty MessageType.");
            }

            if (string.IsNullOrWhiteSpace(envelope.RequestId))
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidEnvelope, "RequestId is required.");
            }
        }

        public static TPayload GetPayload<TPayload>(IpcEnvelope envelope) where TPayload : class
        {
            if (envelope == null)
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidEnvelope, "Envelope is null.");
            }

            Type expectedType = ResolvePayloadType(envelope.MessageType);
            if (expectedType == null || expectedType != typeof(TPayload))
            {
                throw new IpcProtocolException(
                    IpcErrorCodes.PayloadTypeMismatch,
                    "Payload of type " + typeof(TPayload).Name + " cannot be read for message type " + envelope.MessageType + ".");
            }

            if (string.IsNullOrWhiteSpace(envelope.Payload))
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidPayload, "Payload JSON is empty.");
            }

            try
            {
                byte[] bytes = Utf8NoBom.GetBytes(envelope.Payload);
                using (var ms = new MemoryStream(bytes, false))
                {
                    var serializer = new DataContractJsonSerializer(typeof(TPayload));
                    return (TPayload)serializer.ReadObject(ms);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new IpcProtocolException(IpcErrorCodes.InvalidPayload, "Payload does not match DTO " + typeof(TPayload).Name + ".");
            }
        }

        public static string FormatEnvelopeLog(IpcEnvelope envelope)
        {
            if (envelope == null)
            {
                return "<null envelope>";
            }

            string shortRequest = envelope.RequestId != null && envelope.RequestId.Length > 12
                ? envelope.RequestId.Substring(0, 8) + "..."
                : envelope.RequestId;
            return string.Format("v{0} {1} (req={2})", envelope.ProtocolVersion, envelope.MessageType, shortRequest);
        }

        private static Type ResolvePayloadType(string messageType)
        {
            Type type;
            return messageType != null && PayloadTypesByMessageType.TryGetValue(messageType, out type) ? type : null;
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
