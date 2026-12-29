using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace SolidPilot.Contracts.Pil.E2E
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
    /// Bridge-specific protected transport envelope (NOT IpcEnvelope; never alters UI IPC or envelope serialization).
    /// Wire DataContract namespace and member Order/names are unchanged: moving this type to SolidPilot.Contracts
    /// (CLR namespace SolidPilot.Contracts.Pil.E2E, assembly SolidPilot.Contracts) does NOT change serialized JSON bytes.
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
        private const int MaxJsonDepth = 64; // matches System.Text.Json default MaxDepth = 64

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
            if (!PilCryptoPrimitives.FixedTimeEquals(expectedMac, macBytes))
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

        /// <summary>
        /// BCL-only equivalent of previous System.Text.Json TryGetProperty("OperationId") lookup:
        /// - only top-level object property named "OperationId" (after JSON string unescaping of the key) is considered;
        /// - last duplicate key wins (System.Text.Json TryGetProperty semantics); if its value is not a string, returns null;
        /// - nested properties named "OperationId" are ignored; non-object root, malformed JSON, trailing tokens or depth &gt; 64 return null.
        /// Uses ONLY System/StringBuilder (netstandard2.0 / .NET Framework 4.8 BCL) — no System.Text.Json package.
        /// </summary>
        public static string ExtractOperationId(string payloadJson)
        {
            if (string.IsNullOrWhiteSpace(payloadJson)) return null;
            try
            {
                int pos = 0;
                SkipWhitespace(payloadJson, ref pos);
                if (pos >= payloadJson.Length || payloadJson[pos] != '{') return null;
                pos++;

                bool found = false;
                string result = null;

                SkipWhitespace(payloadJson, ref pos);
                if (pos < payloadJson.Length && payloadJson[pos] == '}')
                {
                    pos++;
                }
                else
                {
                    while (true)
                    {
                        SkipWhitespace(payloadJson, ref pos);
                        string key;
                        if (!TryReadJsonString(payloadJson, ref pos, out key)) return null;

                        SkipWhitespace(payloadJson, ref pos);
                        if (pos >= payloadJson.Length || payloadJson[pos] != ':') return null;
                        pos++;
                        SkipWhitespace(payloadJson, ref pos);
                        if (pos >= payloadJson.Length) return null;

                        bool isStringValue = false;
                        string stringValue = null;
                        if (payloadJson[pos] == '"')
                        {
                            if (!TryReadJsonString(payloadJson, ref pos, out stringValue)) return null;
                            isStringValue = true;
                        }
                        else
                        {
                            if (!SkipJsonValue(payloadJson, ref pos, 1)) return null;
                        }

                        if (string.Equals(key, "OperationId", StringComparison.Ordinal))
                        {
                            found = true;
                            result = isStringValue ? stringValue : null; // last definition wins, even if non-string
                        }

                        SkipWhitespace(payloadJson, ref pos);
                        if (pos >= payloadJson.Length) return null;
                        if (payloadJson[pos] == '}')
                        {
                            pos++;
                            break;
                        }
                        if (payloadJson[pos] != ',') return null;
                        pos++;
                    }
                }

                SkipWhitespace(payloadJson, ref pos);
                if (pos != payloadJson.Length) return null; // trailing tokens rejected like JsonDocument.Parse
                return found ? result : null;
            }
            catch
            {
                return null;
            }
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

        private static void SkipWhitespace(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r') pos++;
                else break;
            }
        }

        private static bool TryReadJsonString(string s, ref int pos, out string value)
        {
            value = null;
            if (pos >= s.Length || s[pos] != '"') return false;
            pos++;
            var sb = new StringBuilder();

            while (pos < s.Length)
            {
                char c = s[pos++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (c < 0x20) return false; // unescaped control character invalid in JSON string

                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }

                if (pos >= s.Length) return false;
                char esc = s[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length) return false;
                        int code = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int hex = HexValue(s[pos++]);
                            if (hex < 0) return false;
                            code = (code << 4) | hex;
                        }
                        sb.Append((char)code);
                        break;
                    default:
                        return false;
                }
            }
            return false;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static bool SkipJsonValue(string s, ref int pos, int depth)
        {
            if (depth > MaxJsonDepth || pos >= s.Length) return false;

            char c = s[pos];
            if (c == '"') return TryReadJsonString(s, ref pos, out _);

            if (c == '{')
            {
                pos++;
                SkipWhitespace(s, ref pos);
                if (pos < s.Length && s[pos] == '}') { pos++; return true; }
                while (true)
                {
                    SkipWhitespace(s, ref pos);
                    string ignoredKey;
                    if (!TryReadJsonString(s, ref pos, out ignoredKey)) return false;
                    SkipWhitespace(s, ref pos);
                    if (pos >= s.Length || s[pos] != ':') return false;
                    pos++;
                    SkipWhitespace(s, ref pos);
                    if (!SkipJsonValue(s, ref pos, depth + 1)) return false;
                    SkipWhitespace(s, ref pos);
                    if (pos >= s.Length) return false;
                    if (s[pos] == '}') { pos++; return true; }
                    if (s[pos] != ',') return false;
                    pos++;
                }
            }

            if (c == '[')
            {
                pos++;
                SkipWhitespace(s, ref pos);
                if (pos < s.Length && s[pos] == ']') { pos++; return true; }
                while (true)
                {
                    SkipWhitespace(s, ref pos);
                    if (!SkipJsonValue(s, ref pos, depth + 1)) return false;
                    SkipWhitespace(s, ref pos);
                    if (pos >= s.Length) return false;
                    if (s[pos] == ']') { pos++; return true; }
                    if (s[pos] != ',') return false;
                    pos++;
                }
            }

            if (MatchesLiteral(s, ref pos, "true")) return true;
            if (MatchesLiteral(s, ref pos, "false")) return true;
            if (MatchesLiteral(s, ref pos, "null")) return true;

            return SkipJsonNumber(s, ref pos);
        }

        private static bool MatchesLiteral(string s, ref int pos, string literal)
        {
            if (pos + literal.Length > s.Length) return false;
            for (int i = 0; i < literal.Length; i++)
            {
                if (s[pos + i] != literal[i]) return false;
            }
            pos += literal.Length;
            return true;
        }

        private static bool SkipJsonNumber(string s, ref int pos)
        {
            int start = pos;
            if (pos < s.Length && s[pos] == '-') pos++;
            if (pos >= s.Length) return false;

            if (s[pos] == '0')
            {
                pos++;
                if (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') return false; // leading zero invalid
            }
            else if (s[pos] >= '1' && s[pos] <= '9')
            {
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
            }
            else
            {
                return false;
            }

            if (pos < s.Length && s[pos] == '.')
            {
                pos++;
                int fracStart = pos;
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
                if (pos == fracStart) return false;
            }

            if (pos < s.Length && (s[pos] == 'e' || s[pos] == 'E'))
            {
                pos++;
                if (pos < s.Length && (s[pos] == '+' || s[pos] == '-')) pos++;
                int expStart = pos;
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
                if (pos == expStart) return false;
            }

            return pos > start;
        }
    }
}
