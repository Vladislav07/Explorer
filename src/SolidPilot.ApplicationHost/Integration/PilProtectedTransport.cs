using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SolidPilot.Contracts.Pil;

namespace SolidPilot.ApplicationHost.Integration
{
    public static class PilEndToEndDirections
    {
        public const string HostToAddIn = "HostToAddIn";
        public const string AddInToHost = "AddInToHost";

        public static bool IsKnown(string direction)
        {
            return string.Equals(direction, HostToAddIn, StringComparison.Ordinal)
                || string.Equals(direction, AddInToHost, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Bridge-specific protected transport envelope (NOT IpcEnvelope; never alters UI IPC or Contracts).
    /// Carried on pipe via transport length-prefix IpcFraming. Bridge relays its exact bytes unchanged.
    /// Every post-handshake working message between Host and AddIn travels inside this envelope.
    /// </summary>
    [DataContract(Namespace = "urn:solidpilot:pil.e2e.transport")]
    public sealed class PilProtectedFrame
    {
        [DataMember(Order = 1, IsRequired = true)]
        public int Version { get; set; }

        [DataMember(Order = 2, IsRequired = true)]
        public string Direction { get; set; }

        [DataMember(Order = 3, IsRequired = true)]
        public long Sequence { get; set; }

        [DataMember(Order = 4, IsRequired = true)]
        public string MessageType { get; set; }

        [DataMember(Order = 5, IsRequired = true)]
        public string MessageId { get; set; }

        [DataMember(Order = 6, IsRequired = true)]
        public string RequestId { get; set; }

        // Optional OperationId; explicit null is distinguished from "" in MAC canonical binary input.
        [DataMember(Order = 7, EmitDefaultValue = false)]
        public string OperationId { get; set; }

        [DataMember(Order = 8, IsRequired = true)]
        public string Payload { get; set; }

        [DataMember(Order = 9, IsRequired = true)]
        public string Mac { get; set; }
    }

    public sealed class PilInboundVerificationResult
    {
        public bool Accepted { get; set; }
        public string ErrorCode { get; set; }
        public string MessageType { get; set; }
        public string MessageId { get; set; }
        public string RequestId { get; set; }
        public string OperationId { get; set; }
        public string Payload { get; set; }
    }

    /// <summary>
    /// Standalone serializer for PilProtectedFrame (UTF-8 without BOM, DataContractJsonSerializer).
    /// Uses its own serializer instance — IpcMessageCodec and IpcEnvelope serialization are NOT modified.
    /// </summary>
    public static class PilProtectedFrameCodec
    {
        public const int EnvelopeFormatVersion = 1;

        private const string MacDomain = "SolidPilot.PIL.E2E.FrameMAC.v1";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, true);

        public static byte[] Encode(PilProtectedFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            var ser = new DataContractJsonSerializer(typeof(PilProtectedFrame));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, frame);
                return ms.ToArray();
            }
        }

        public static PilProtectedFrame Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ArgumentException("Protected frame bytes must be non-empty.", nameof(bytes));

            string text = Utf8NoBom.GetString(bytes);
            string trimmed = text.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '{')
                throw new ArgumentException("Protected frame JSON root must be an object.");

            var ser = new DataContractJsonSerializer(typeof(PilProtectedFrame));
            PilProtectedFrame frame;
            using (var ms = new MemoryStream(bytes))
            {
                frame = (PilProtectedFrame)ser.ReadObject(ms);
            }

            ValidateFrameStructure(frame);
            return frame;
        }

        public static void ValidateFrameStructure(PilProtectedFrame frame)
        {
            if (frame == null) throw new ArgumentException("Protected frame is null.");
            if (frame.Version != EnvelopeFormatVersion) throw new ArgumentException("Unsupported protected frame Version.");
            if (!PilEndToEndDirections.IsKnown(frame.Direction)) throw new ArgumentException("Unknown protected frame Direction.");
            if (frame.Sequence < 1) throw new ArgumentException("Sequence must be >= 1.");
            if (string.IsNullOrWhiteSpace(frame.MessageType)) throw new ArgumentException("MessageType is required.");
            if (string.IsNullOrWhiteSpace(frame.MessageId)) throw new ArgumentException("MessageId is required.");
            if (string.IsNullOrWhiteSpace(frame.RequestId)) throw new ArgumentException("RequestId is required.");
            if (string.IsNullOrEmpty(frame.Payload)) throw new ArgumentException("Payload is required.");
            byte[] mac = PilCryptoPrimitives.DecodeBase64UrlCanonical(frame.Mac);
            if (mac.Length != PilCryptoPrimitives.HmacBytes) throw new ArgumentException("MAC must be 32-byte Base64URL.");
        }

        public static string ComputeMacBase64Url(byte[] key32, PilProtectedFrame frame)
        {
            byte[] raw = ComputeMacBytes(key32, frame);
            return PilCryptoPrimitives.EncodeBase64Url(raw);
        }

        public static byte[] ComputeMacBytes(byte[] key32, PilProtectedFrame frame)
        {
            if (key32 == null || key32.Length != PilCryptoPrimitives.SessionKeyBytes)
                throw new ArgumentException("Directional MAC key must be 32 bytes.", nameof(key32));

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, new UTF8Encoding(false)))
            {
                WriteStringField(bw, MacDomain);
                bw.Write(PilProtocol.ProtocolVersion);      // protocol version included explicitly
                bw.Write(frame.Version);                    // transport envelope format version (int32 LE)
                WriteStringField(bw, frame.Direction);
                bw.Write(frame.Sequence);                   // sequence number covered by MAC (int64 LE)
                WriteStringField(bw, frame.MessageType);    // message type covered
                WriteStringField(bw, frame.MessageId);      // message id covered
                WriteStringField(bw, frame.RequestId);      // correlation/request id covered
                WriteNullableStringField(bw, frame.OperationId); // operation id covered (null vs "" distinct)
                byte[] payloadBytes = new UTF8Encoding(false).GetBytes(frame.Payload ?? string.Empty);
                bw.Write(payloadBytes.Length);              // exact payload UTF-8 bytes length + bytes covered
                bw.Write(payloadBytes);
                bw.Flush();

                using (var hmac = new HMACSHA256(key32))
                {
                    return hmac.ComputeHash(ms.ToArray());
                }
            }
        }

        private static void WriteStringField(BinaryWriter bw, string value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value ?? string.Empty);
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }

        private static void WriteNullableStringField(BinaryWriter bw, string value)
        {
            if (value == null)
            {
                bw.Write((byte)0); // explicit null marker
            }
            else
            {
                bw.Write((byte)1); // non-null marker
                byte[] bytes = new UTF8Encoding(false).GetBytes(value);
                bw.Write(bytes.Length);
                bw.Write(bytes);
            }
        }
    }

    /// <summary>
    /// Endpoint (Host or AddIn) of the end-to-end protected channel.
    /// Holds two directional keys privately (never exposed via public properties — Bridge cannot read them).
    /// Order of checks on receive: (1) structure/Mac decode, (2) MAC verified with directional receive key,
    /// (3) direction match check, (4) atomic sequence check+update in PilSessionSequenceGuard — ONLY THEN caller dispatches.
    /// Bad MAC / wrong direction NEVER modifies the sequence counter. On sequence exhaustion session must refuse/close.
    /// </summary>
    public sealed class PilEndToEndEndpoint
    {
        private readonly byte[] _sendKey;
        private readonly byte[] _receiveKey;
        private readonly string _sendDirection;
        private readonly string _receiveDirection;
        private readonly PilSessionSequenceGuard _sendGuard;
        private readonly PilSessionSequenceGuard _receiveGuard;

        private PilEndToEndEndpoint(string sendDirection, byte[] sendKey, string receiveDirection, byte[] receiveKey)
        {
            if (!PilEndToEndDirections.IsKnown(sendDirection) || !PilEndToEndDirections.IsKnown(receiveDirection)
                || string.Equals(sendDirection, receiveDirection, StringComparison.Ordinal))
                throw new ArgumentException("Send and receive directions must be two distinct E2E directions.");
            if (sendKey == null || sendKey.Length != PilCryptoPrimitives.SessionKeyBytes
                || receiveKey == null || receiveKey.Length != PilCryptoPrimitives.SessionKeyBytes)
                throw new ArgumentException("Both directional keys must be 32 bytes.");

            _sendDirection = sendDirection;
            _receiveDirection = receiveDirection;
            _sendKey = (byte[])sendKey.Clone();
            _receiveKey = (byte[])receiveKey.Clone();
            _sendGuard = new PilSessionSequenceGuard(sendDirection);
            _receiveGuard = new PilSessionSequenceGuard(receiveDirection);
        }

        public static PilEndToEndEndpoint CreateForHost(byte[] hostToAddInKey, byte[] addInToHostKey)
        {
            // Host sends with K_HostToAddIn and verifies incoming AddIn frames with K_AddInToHost.
            return new PilEndToEndEndpoint(PilEndToEndDirections.HostToAddIn, hostToAddInKey, PilEndToEndDirections.AddInToHost, addInToHostKey);
        }

        public static PilEndToEndEndpoint CreateForAddIn(byte[] hostToAddInKey, byte[] addInToHostKey)
        {
            // AddIn sends with K_AddInToHost and verifies incoming Host frames with K_HostToAddIn.
            return new PilEndToEndEndpoint(PilEndToEndDirections.AddInToHost, addInToHostKey, PilEndToEndDirections.HostToAddIn, hostToAddInKey);
        }

        public long LastReceivedSequence => _receiveGuard.LastInboundSequence;
        public long LastSentSequence => _sendGuard.LastOutboundSequence;
        public string SendDirection => _sendDirection;
        public string ReceiveDirection => _receiveDirection;

        public PilProtectedFrame CreateProtectedFrame(string messageType, string requestId, string operationId, string payloadJson)
        {
            if (string.IsNullOrWhiteSpace(messageType)) throw new ArgumentException("MessageType must not be empty.", nameof(messageType));
            if (string.IsNullOrWhiteSpace(requestId)) requestId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(payloadJson)) throw new ArgumentException("Payload JSON must not be empty.", nameof(payloadJson));

            long sequence;
            if (!_sendGuard.TryNextOutbound(out sequence))
            {
                // Overflow is never allowed — caller must terminate session with refusal.
                throw new PilIntegrationException(PilIntegrationErrorCodes.SequenceExhausted, "Outbound sequence counter exhausted.");
            }

            var frame = new PilProtectedFrame
            {
                Version = PilProtectedFrameCodec.EnvelopeFormatVersion,
                Direction = _sendDirection,
                Sequence = sequence,
                MessageType = messageType,
                MessageId = Guid.NewGuid().ToString("D"),
                RequestId = requestId,
                OperationId = operationId,
                Payload = payloadJson
            };
            frame.Mac = PilProtectedFrameCodec.ComputeMacBase64Url(_sendKey, frame);
            return frame;
        }

        public PilInboundVerificationResult VerifyInboundFrame(PilProtectedFrame frame)
        {
            // 1. Structural validation (no counter side effect)
            try
            {
                PilProtectedFrameCodec.ValidateFrameStructure(frame);
            }
            catch (Exception)
            {
                return Reject(PilErrorCodes.InvalidPayload);
            }

            // 2. MAC verified FIRST (before counter update and before any dispatch)
            byte[] macBytes;
            try { macBytes = PilCryptoPrimitives.DecodeBase64UrlCanonical(frame.Mac); }
            catch (Exception) { return Reject(PilErrorCodes.AuthFailed); }

            byte[] expectedMac = PilProtectedFrameCodec.ComputeMacBytes(_receiveKey, frame);
            if (!CryptographicOperations.FixedTimeEquals(expectedMac, macBytes))
            {
                // Counter remains unchanged.
                return Reject(PilErrorCodes.AuthFailed);
            }

            // 3. Direction check (MAC already verified — an inbound frame for the opposite direction is a reflection/relay error)
            if (!string.Equals(frame.Direction, _receiveDirection, StringComparison.Ordinal))
            {
                return Reject(PilErrorCodes.PermissionDenied);
            }

            // 4. Atomic sequence check and update (repeated or smaller sequence rejected without touching counter).
            if (!_receiveGuard.TryAcceptInbound(frame.Sequence))
            {
                string code = _receiveGuard.IsInboundExhausted || frame.Sequence == long.MaxValue
                    ? PilIntegrationErrorCodes.SequenceExhausted
                    : PilIntegrationErrorCodes.StaleSequence;
                return Reject(code);
            }

            return new PilInboundVerificationResult
            {
                Accepted = true,
                MessageType = frame.MessageType,
                MessageId = frame.MessageId,
                RequestId = frame.RequestId,
                OperationId = frame.OperationId,
                Payload = frame.Payload
            };
        }

        private static PilInboundVerificationResult Reject(string errorCode)
        {
            return new PilInboundVerificationResult { Accepted = false, ErrorCode = errorCode };
        }

        public static string ExtractOperationId(string payloadJson)
        {
            if (string.IsNullOrWhiteSpace(payloadJson)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(payloadJson))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("OperationId", out JsonElement el)
                        && el.ValueKind == JsonValueKind.String)
                    {
                        return el.GetString();
                    }
                }
            }
            catch
            {
                // Inner GetPayload<T> validates payload JSON strictly after MAC/sequence anyway.
            }
            return null;
        }

        public static string SerializeInnerDto<T>(T dto)
        {
            var ser = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, dto);
                return new UTF8Encoding(false).GetString(ms.ToArray());
            }
        }
    }
}
