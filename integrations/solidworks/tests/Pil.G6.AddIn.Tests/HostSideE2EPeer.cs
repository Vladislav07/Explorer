using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace Pil.G6.AddIn.Tests
{
    internal static class Net48PipeFactory
    {
        public static PipeSecurity CurrentUserOnlySecurity()
        {
            SecurityIdentifier sid = WindowsIdentity.GetCurrent().User;
            var sec = new PipeSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(sid);
            sec.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
            return sec;
        }

        public static NamedPipeServerStream CreateServer(string pipeName)
        {
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 65536, 65536, CurrentUserOnlySecurity());
        }

        public static NamedPipeClientStream ConnectClient(string pipeName, int timeoutMs = 8000)
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                    client.ConnectAsync(cts.Token).GetAwaiter().GetResult();
                return client;
            }
            catch
            {
                try { client.Dispose(); } catch { }
                throw;
            }
        }

        public static void WriteFrame(Stream stream, byte[] bytes, int timeoutMs = 5000)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
                IpcFraming.WriteFrameAsync(stream, bytes, cts.Token).GetAwaiter().GetResult();
        }

        /// <summary>Returns null on clean EOF or broken pipe; throws TimeoutException if pipe stays silent.</summary>
        public static byte[] ReadFrameOrEof(Stream stream, int timeoutMs)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    return IpcFraming.ReadFrameAsync(stream, cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("Pipe frame read timed out after " + timeoutMs + " ms.");
                }
                catch (IOException)
                {
                    return null;
                }
                catch (ObjectDisposedException)
                {
                    return null;
                }
            }
        }

        public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 25)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                try { if (condition()) return true; } catch { }
                await Task.Delay(pollMs).ConfigureAwait(false);
            }
            try { return condition(); } catch { return false; }
        }

        public static bool WaitUntil(Func<bool> condition, int timeoutMs, int pollMs = 25)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                try { if (condition()) return true; } catch { }
                Thread.Sleep(pollMs);
            }
            try { return condition(); } catch { return false; }
        }
    }

    /// <summary>
    /// Test-only Host-side endpoint over a pipe Stream. Used in two arrangements:
    /// (a) direct T2 pipe client simulating Bridge transport greeting + Host endpoint (isolated AddIn tests A-H);
    /// (b) T1 pipe server peer facing the REAL external Bridge G-5 process (Bridge relays AddIn T2 traffic to/from T1).
    /// Uses ONLY Contracts (PilMessageCodec, PilCryptoPrimitives, PilEndToEndEndpoint) and BCL.
    /// </summary>
    internal sealed class HostSideE2EPeer : IDisposable
    {
        private readonly Stream _stream;
        private readonly object _writeSync = new object();
        private PilEndToEndEndpoint _endpoint;

        public string HostSessionId { get; private set; }
        public string PeerAdapterInstanceId { get; private set; }
        public string PeerBridgeInstanceId { get; private set; }
        public int PilAuthResponseFramesReceived { get; private set; }
        public int RejectedInboundProtectedCount { get; private set; }
        public string LastErrorCode { get; private set; }
        public int ClientPidFromPipeServer { get; private set; }

        public HostSideE2EPeer(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        public static HostSideE2EPeer ConnectDirectT2(string addinPipeName, int connectTimeoutMs = 8000)
        {
            var c = new HostSideE2EPeer(Net48PipeFactory.ConnectClient(addinPipeName, connectTimeoutMs));
            return c;
        }

        public static HostSideE2EPeer AcceptAsT1Server(string t1PipeName, NamedPipeServerStream server, int timeoutMs = 15000)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
                server.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            var p = new HostSideE2EPeer(server);
            p.ClientPidFromPipeServer = GetClientPidSafe(server);
            return p;
        }

        private static int GetClientPidSafe(NamedPipeServerStream server)
        {
            try
            {
                uint pid;
                if (GetNamedPipeClientProcessId(server.SafePipeHandle, out pid) && pid <= int.MaxValue) return (int)pid;
            }
            catch { }
            return 0;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle Pipe, out uint ClientProcessId);

        public void SendBridgeT2Greeting(string bridgeInstanceId)
        {
            // Matches Bridge G-5 BridgeRelay.cs T2 leg-init greeting byte-for-byte fields.
            WriteOpen(PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"),
                new PilHelloPayload
                {
                    AdapterKind = "solidworks",
                    AdapterInstanceId = Guid.Empty.ToString("D"),
                    BridgeInstanceId = bridgeInstanceId,
                    ClientVersion = "solidpilot-bridge-1.0"
                }));
        }

        /// <summary>
        /// Executes the Host side of PreAuth handshake up to PilAuthResult (and keys derivation on peer).
        /// If wrongServerProofMode == true, sends a wrong/malformed ServerProof and returns outcome of what AddIn sent next
        /// (returns false; check DidPeerReceiveAuthResponseAfterBadProof / ReadRawAfterHandshakeAbort separately).
        /// </summary>
        public bool DoHostHandshakeToAuthResult(string adapterId, byte[] sharedSecret, string badServerProofOverride, out string error)
        {
            error = null;
            byte[] helloRaw = Net48PipeFactory.ReadFrameOrEof(_stream, 8000);
            if (helloRaw == null) { error = "EofBeforePilHello"; return false; }
            IpcEnvelope helloEnv = PilMessageCodec.DecodeEnvelope(helloRaw);
            if (helloEnv.MessageType != PilMessageTypes.PilHello) { error = "ExpectedPilHello"; return false; }
            PilHelloPayload hello = PilMessageCodec.GetPayload<PilHelloPayload>(helloEnv);
            PeerAdapterInstanceId = hello.AdapterInstanceId;
            PeerBridgeInstanceId = hello.BridgeInstanceId;

            string serverNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
            string serverProof;
            if (badServerProofOverride != null)
            {
                serverProof = badServerProofOverride;
            }
            else
            {
                serverProof = PilCryptoPrimitives.ComputeServerProofBase64Url(
                    sharedSecret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId,
                    hello.ClientNonce, serverNonce, helloEnv.RequestId);
            }

            WriteOpen(PilMessageCodec.Create(PilMessageTypes.PilChallenge, helloEnv.RequestId,
                new PilChallengePayload
                {
                    AdapterInstanceId = hello.AdapterInstanceId,
                    ServerNonce = serverNonce,
                    ServerProof = serverProof
                }));

            if (badServerProofOverride != null)
            {
                // Caller checks wire EOF and PilAuthResponseFramesReceived == 0 (we do not read here).
                return false;
            }

            byte[] authRespRaw = Net48PipeFactory.ReadFrameOrEof(_stream, 5000);
            if (authRespRaw == null) { error = "EofBeforePilAuthResponse"; return false; }
            IpcEnvelope authEnv = PilMessageCodec.DecodeEnvelope(authRespRaw);
            if (authEnv.MessageType == PilMessageTypes.PilAuthResponse) PilAuthResponseFramesReceived++;
            if (authEnv.MessageType != PilMessageTypes.PilAuthResponse) { error = "ExpectedPilAuthResponseGot:" + authEnv.MessageType; return false; }

            PilAuthResponsePayload authResp = PilMessageCodec.GetPayload<PilAuthResponsePayload>(authEnv);
            string expectedClientProof = PilCryptoPrimitives.ComputeClientProofBase64Url(
                sharedSecret, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId,
                hello.ClientNonce, serverNonce, helloEnv.RequestId);
            byte[] expB = PilCryptoPrimitives.DecodeBase64UrlCanonical(expectedClientProof);
            byte[] actB;
            try { actB = PilCryptoPrimitives.DecodeBase64UrlCanonical(authResp.ClientProof); } catch { actB = null; }
            if (actB == null || !PilCryptoPrimitives.FixedTimeEquals(expB, actB))
            {
                error = "ClientProofMismatchOnTestHost";
                LastErrorCode = PilErrorCodes.AuthFailed;
                WriteOpen(PilMessageCodec.Create(PilMessageTypes.PilAuthResult, authEnv.RequestId,
                    new PilAuthResultPayload { Success = false, AdapterInstanceId = hello.AdapterInstanceId, State = PilConnectionStates.Disconnected, ErrorCode = PilErrorCodes.AuthFailed, Message = "ClientProof invalid." }));
                return false;
            }

            byte[] cn = PilCryptoPrimitives.DecodeNonce32(hello.ClientNonce);
            byte[] sn = PilCryptoPrimitives.DecodeNonce32(serverNonce);
            byte[] h2a, a2h;
            PilCryptoPrimitives.DeriveDirectionalSessionKeys(
                sharedSecret, cn, sn, hello.AdapterId, hello.AdapterInstanceId, hello.BridgeInstanceId, helloEnv.RequestId, out h2a, out a2h);
            _endpoint = PilEndToEndEndpoint.CreateForHost(h2a, a2h);

            WriteOpen(PilMessageCodec.Create(PilMessageTypes.PilAuthResult, authEnv.RequestId,
                new PilAuthResultPayload
                {
                    Success = true,
                    AdapterInstanceId = hello.AdapterInstanceId,
                    AdapterId = hello.AdapterId,
                    State = PilConnectionStates.Authenticated
                }));
            return true;
        }

        /// <summary>
        /// Sends protected AdapterRegistrationResult AFTER reading and MAC-verifying protected AdapterRegistration from AddIn.
        /// Returns parsed response envelope or null on failure.
        /// </summary>
        public AdapterRegistrationResultPayload CompleteRegistration(string adapterId, string hostSessionId, out string error)
        {
            error = null;
            IpcEnvelope regEnv = ReadVerifiedInner(timeoutMs: 8000, out error);
            if (regEnv == null || regEnv.MessageType != PilMessageTypes.AdapterRegistration) return null;
            AdapterRegistrationPayload reg = PilMessageCodec.GetPayload<AdapterRegistrationPayload>(regEnv);
            if (reg.AdapterId != adapterId || reg.BridgeInstanceId != PeerBridgeInstanceId || reg.AdapterInstanceId != PeerAdapterInstanceId)
            {
                error = "RegistrationIdentityMismatch";
                return null;
            }

            HostSessionId = hostSessionId;
            SendProtectedDto(PilMessageTypes.AdapterRegistrationResult, regEnv.RequestId,
                new AdapterRegistrationResultPayload
                {
                    Accepted = true,
                    AdapterId = adapterId,
                    AdapterInstanceId = PeerAdapterInstanceId,
                    State = PilConnectionStates.Ready,
                    HostSessionId = hostSessionId
                });
            return new AdapterRegistrationResultPayload { Accepted = true, HostSessionId = hostSessionId };
        }

        public void SendProtectedDto<T>(string messageType, string requestId, T dto) where T : class
        {
            string json = PilEndToEndEndpoint.SerializeInnerDto(dto);
            lock (_writeSync)
            {
                PilProtectedFrame frame = _endpoint.CreateProtectedFrame(messageType, requestId, PilEndToEndEndpoint.ExtractOperationId(json), json);
                Net48PipeFactory.WriteFrame(_stream, PilProtectedFrameCodec.Encode(frame));
            }
        }

        public void SendRawFrame(byte[] rawBytes)
        {
            lock (_writeSync) Net48PipeFactory.WriteFrame(_stream, rawBytes);
        }

        public void SendOpenEnvelope(IpcEnvelope env)
        {
            WriteOpen(env);
        }

        public IpcEnvelope ReadVerifiedInner(int timeoutMs, out string errorCode)
        {
            errorCode = null;
            byte[] raw = Net48PipeFactory.ReadFrameOrEof(_stream, timeoutMs);
            if (raw == null) { errorCode = "EOF"; return null; }
            PilProtectedFrame pf;
            try { pf = PilProtectedFrameCodec.Decode(raw); }
            catch (Exception) { errorCode = PilErrorCodes.InvalidPayload; RejectedInboundProtectedCount++; return null; }

            PilInboundVerificationResult vr = _endpoint.VerifyInboundFrame(pf);
            if (!vr.Accepted) { errorCode = vr.ErrorCode; RejectedInboundProtectedCount++; return null; }
            return new IpcEnvelope
            {
                ProtocolVersion = PilProtocol.ProtocolVersion,
                MessageId = vr.MessageId,
                MessageType = vr.MessageType,
                RequestId = vr.RequestId,
                Payload = vr.Payload
            };
        }

        public byte[] ReadNextRawOrEof(int timeoutMs, out bool timedOut)
        {
            timedOut = false;
            try { return Net48PipeFactory.ReadFrameOrEof(_stream, timeoutMs); }
            catch (TimeoutException) { timedOut = true; return null; }
        }

        public void CloseAbruptly()
        {
            try { _stream.Dispose(); } catch { }
        }

        private void WriteOpen(IpcEnvelope env)
        {
            lock (_writeSync) Net48PipeFactory.WriteFrame(_stream, PilMessageCodec.Encode(env));
        }

        public void Dispose()
        {
            try { _stream.Dispose(); } catch { }
        }
    }
}
