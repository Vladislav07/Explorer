using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Pil.Bridge
{
    /// <summary>
    /// Transport-only coordinator of two physical pipe links (T1 to Host pipe server, T2 to AddIn pipe server).
    /// Bridge owns NO secret, NO directional session key, NO HMAC/HKDF computation and NO PendingOperation table.
    /// Forwarded frames are written back as the exact original byte[] read from the other leg — never decrypted,
    /// never reassembled and never re-serialized. Only the outer frame wrapper is inspected to read MessageType
    /// (and outer E2E Direction) for the closed transport routing whitelist.
    /// FSM per _V1.md E.1: Created -> ConnectingToAddIn -> Running -> Stopping -> Exited.
    /// </summary>
    public sealed class BridgeRelay
    {
        public const string StateCreated = "Created";
        public const string StateConnectingToAddIn = "ConnectingToAddIn";
        public const string StateRunning = "Running";
        public const string StateStopping = "Stopping";
        public const string StateExited = "Exited";

        private sealed class PumpExit
        {
            public string LostLeg;          // "Host" (T1), "AddIn" (T2), or "Stop" (external stop / policy refusal)
            public bool AllowLinkNotice;    // best-effort PilLinkEvent before pipe close (never on protocol refusal)
            public string EventKind;        // LinkLost / LinkClosing / AddInDisconnected
            public string ReasonCode;       // short safe code (no Payload/secrets)
        }

        private readonly string _hostPipeName;
        private readonly string _addinPipeName;
        private readonly TimeSpan _connectTimeout;
        private readonly TimeSpan _writeTimeout = TimeSpan.FromSeconds(5);
        private readonly TimeSpan _linkNoticeTimeout = TimeSpan.FromSeconds(1);

        // T2 AddIn -> Host protected outer MessageTypes allowed for transport relay (B.3, C.3, D.2).
        private static readonly HashSet<string> AddInToHostProtectedTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            PilMessageTypes.AdapterRegistration,
            PilMessageTypes.PilGetCadStatusResponse,
            PilMessageTypes.PilPingResponse,
            PilMessageTypes.PilError
        };

        // Host -> T2 AddIn protected outer MessageTypes allowed for transport relay (B.2, B.3, D.2: AdapterRegistrationResult to AddIn).
        private static readonly HashSet<string> HostToAddInProtectedTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            PilMessageTypes.AdapterRegistrationResult,
            PilMessageTypes.PilGetCadStatus,
            PilMessageTypes.PilPing,
            PilMessageTypes.PilCancelOperation,
            PilMessageTypes.PilLinkEvent,
            PilMessageTypes.PilError
        };

        private string _state = StateCreated;
        private int _stoppedOnce;

        public string BridgeInstanceId { get; }
        public string State => Volatile.Read(ref _state);

        public BridgeRelay(
            string hostPipeName,
            string addinPipeName,
            string bridgeInstanceId = null,
            TimeSpan? connectTimeout = null)
        {
            if (string.IsNullOrWhiteSpace(hostPipeName)) throw new ArgumentException("hostPipeName required.", nameof(hostPipeName));
            if (string.IsNullOrWhiteSpace(addinPipeName)) throw new ArgumentException("addinPipeName required.", nameof(addinPipeName));
            _hostPipeName = hostPipeName;
            _addinPipeName = addinPipeName;
            _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
            BridgeInstanceId = string.IsNullOrWhiteSpace(bridgeInstanceId) ? Guid.NewGuid().ToString("D") : bridgeInstanceId;
        }

        /// <summary>
        /// Runs one Bridge process lifecycle. Returns process exit code:
        /// 0 on graceful stop, Host loss or AddIn link loss/closure after startup; 2 on startup/configuration failure.
        /// </summary>
        public async Task<int> RunAsync(CancellationToken stopToken)
        {
            var hostLink = new PipeLink(_hostPipeName);
            var addinLink = new PipeLink(_addinPipeName);

            try
            {
                // Physical pipes first (bounded retry ONLY for channel establishment, D.2 step 2).
                Volatile.Write(ref _state, StateConnectingToAddIn);
                try
                {
                    // T2 physical connection first, then T1 so Host's PreAuth timer is not consumed while AddIn is unavailable.
                    await addinLink.ConnectWithRetryAsync(_connectTimeout, stopToken).ConfigureAwait(false);
                    await hostLink.ConnectWithRetryAsync(_connectTimeout, stopToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 0;
                }
                catch (Exception)
                {
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 2; // startup error (E.1 Exited non-zero on startup error)
                }

                if (stopToken.IsCancellationRequested)
                {
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 0;
                }

                Volatile.Write(ref _state, StateRunning);

                using (var loopCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken))
                {
                    TaskCompletionSource<bool> externalStop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (stopToken.Register(() => externalStop.TrySetResult(true)))
                    {
                        // T2 transport greeting from pipe client Bridge to AddIn pipe server: communicates BridgeInstanceId.
                        // Consumed locally by AddIn (never forwarded to Host). AddIn answers with its own E2E PilHello.
                        try
                        {
                            byte[] greeting = PilMessageCodec.Encode(PilMessageCodec.Create(
                                PilMessageTypes.PilHello,
                                Guid.NewGuid().ToString("N"),
                                new PilHelloPayload
                                {
                                    AdapterKind = "solidworks",
                                    AdapterInstanceId = Guid.Empty.ToString("D"), // marker: AddIn fills its own instance ID in E2E PilHello
                                    BridgeInstanceId = BridgeInstanceId,
                                    ClientVersion = "solidpilot-bridge-1.0"
                                }));
                            await addinLink.WriteFrameAsync(greeting, _writeTimeout, loopCts.Token).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            return await TeardownAsync(hostLink, addinLink, loopCts,
                                new PumpExit { LostLeg = "AddIn", AllowLinkNotice = true, EventKind = "AddInDisconnected", ReasonCode = "AddInWriteFailed" },
                                tAddInToHost: Task.CompletedTask, tHostToAddIn: Task.CompletedTask).ConfigureAwait(false);
                        }

                        Task<PumpExit> pumpAddInToHost = PumpAddInToHostAsync(hostLink, addinLink, loopCts.Token);
                        Task<PumpExit> pumpHostToAddIn = PumpHostToAddInAsync(hostLink, addinLink, loopCts.Token);

                        Task firstCompleted = await Task.WhenAny(pumpAddInToHost, pumpHostToAddIn, externalStop.Task).ConfigureAwait(false);
                        PumpExit exitInfo;
                        if (ReferenceEquals(firstCompleted, externalStop.Task))
                        {
                            exitInfo = new PumpExit { LostLeg = "Stop", AllowLinkNotice = true, EventKind = "LinkClosing", ReasonCode = "GracefulShutdown" };
                        }
                        else
                        {
                            try
                            {
                                exitInfo = firstCompleted == pumpAddInToHost
                                    ? await pumpAddInToHost.ConfigureAwait(false)
                                    : await pumpHostToAddIn.ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                exitInfo = new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = "TransportError" };
                            }
                        }

                        return await TeardownAsync(hostLink, addinLink, loopCts, exitInfo, pumpAddInToHost, pumpHostToAddIn).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                CloseBoth(hostLink, addinLink);
                Volatile.Write(ref _state, StateExited);
                return 2;
            }
        }

        private async Task<int> TeardownAsync(
            PipeLink hostLink,
            PipeLink addinLink,
            CancellationTokenSource loopCts,
            PumpExit exitInfo,
            Task tAddInToHost,
            Task tHostToAddIn)
        {
            if (Interlocked.CompareExchange(ref _stoppedOnce, 1, 0) == 0)
            {
                Volatile.Write(ref _state, StateStopping);
                // Stop relaying immediately; send best-effort PilLinkEvent (1 s budget) only for link loss / graceful stop,
                // never on protocol/whitelist refusal (those close pipes immediately, fail-closed).
                if (exitInfo.AllowLinkNotice)
                {
                    if (string.Equals(exitInfo.LostLeg, "Host", StringComparison.Ordinal)
                        || string.Equals(exitInfo.LostLeg, "Stop", StringComparison.Ordinal))
                    {
                        await TrySendLinkEventAsync(addinLink, exitInfo.EventKind ?? "LinkLost", "HostBridge", exitInfo.ReasonCode ?? "HostEof").ConfigureAwait(false);
                    }
                    else if (string.Equals(exitInfo.LostLeg, "AddIn", StringComparison.Ordinal))
                    {
                        await TrySendLinkEventAsync(hostLink, exitInfo.EventKind ?? "AddInDisconnected", "BridgeAddIn", exitInfo.ReasonCode ?? "AddInEof").ConfigureAwait(false);
                    }
                }

                try { loopCts.Cancel(); } catch { }
                CloseBoth(hostLink, addinLink);

                try
                {
                    await Task.WhenAny(Task.WhenAll(tAddInToHost, tHostToAddIn), Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
                }
                catch { }

                Volatile.Write(ref _state, StateExited);
            }

            hostLink.Dispose();
            addinLink.Dispose();
            return 0;
        }

        private async Task<PumpExit> PumpAddInToHostAsync(PipeLink hostLink, PipeLink addinLink, CancellationToken ct)
        {
            bool protectedPhase = false;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    byte[] frameBytes = await addinLink.ReadFrameAsync(ct).ConfigureAwait(false);
                    if (frameBytes == null)
                        return new PumpExit { LostLeg = "AddIn", AllowLinkNotice = true, EventKind = "AddInDisconnected", ReasonCode = "AddInEof" };

                    bool isProtected = LooksLikeProtectedFrame(frameBytes);
                    if (!protectedPhase && !isProtected)
                    {
                        IpcEnvelope env;
                        try { env = PilMessageCodec.DecodeEnvelope(frameBytes); PilMessageCodec.ValidateEnvelope(env); }
                        catch (Exception) { return Refusal("AddInInvalidPreAuth"); }

                        // PreAuth AddIn -> Bridge -> Host: only PilHello / PilAuthResponse per Contracts whitelist.
                        if (!PilMessageTypes.IsPreAuthAllowed(env.MessageType)
                            || !PilMessageTypes.IsDirectionAllowed(env.MessageType, PilMessageTypes.DirectionBridgeToHost))
                            return Refusal("AddInPreAuthWhitelist");

                        await hostLink.WriteFrameAsync(frameBytes, _writeTimeout, ct).ConfigureAwait(false);
                    }
                    else if (isProtected)
                    {
                        PilProtectedFrame pf;
                        try { pf = PilProtectedFrameCodec.Decode(frameBytes); PilProtectedFrameCodec.ValidateFrameStructure(pf); }
                        catch (Exception) { return Refusal("AddInBadProtectedEnvelope"); }

                        // Inspect ONLY outer Direction and MessageType; forward original bytes unchanged.
                        if (!string.Equals(pf.Direction, PilEndToEndDirections.AddInToHost, StringComparison.Ordinal)
                            || !AddInToHostProtectedTypes.Contains(pf.MessageType)
                            || !PilMessageTypes.IsDirectionAllowed(pf.MessageType, PilMessageTypes.DirectionBridgeToHost))
                            return Refusal("AddInProtectedWhitelist");

                        protectedPhase = true; // monotonic latch: once protected traffic starts, open envelopes are refused
                        await hostLink.WriteFrameAsync(frameBytes, _writeTimeout, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        // Open IpcEnvelope after protected phase started on AddIn->Host (late handshake replay or unprotected text).
                        return Refusal("AddInUnprotectedPostHandshake");
                    }
                }

                return new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = "Cancelled" };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = "Cancelled" };
            }
            catch (Exception)
            {
                return new PumpExit { LostLeg = "AddIn", AllowLinkNotice = true, EventKind = "AddInDisconnected", ReasonCode = "AddInPipeError" };
            }
        }

        private async Task<PumpExit> PumpHostToAddInAsync(PipeLink hostLink, PipeLink addinLink, CancellationToken ct)
        {
            bool hostOutProtected = false;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    byte[] frameBytes = await hostLink.ReadFrameAsync(ct).ConfigureAwait(false);
                    if (frameBytes == null)
                        return new PumpExit { LostLeg = "Host", AllowLinkNotice = true, EventKind = "LinkLost", ReasonCode = "HostEof" };

                    bool isProtected = LooksLikeProtectedFrame(frameBytes);
                    if (!hostOutProtected)
                    {
                        if (isProtected) return Refusal("HostProtectedBeforeHandshakeDone");

                        IpcEnvelope env;
                        try { env = PilMessageCodec.DecodeEnvelope(frameBytes); PilMessageCodec.ValidateEnvelope(env); }
                        catch (Exception) { return Refusal("HostInvalidPreAuth"); }

                        if (!PilMessageTypes.IsPreAuthServerResponse(env.MessageType)
                            || !PilMessageTypes.IsDirectionAllowed(env.MessageType, PilMessageTypes.DirectionHostToBridge))
                            return Refusal("HostPreAuthWhitelist");

                        // Relay PreAuth response bytes verbatim FIRST; phase switch after write completion is race-free
                        // because AddIn sends protected frames only after receiving PilAuthResult.
                        await addinLink.WriteFrameAsync(frameBytes, _writeTimeout, ct).ConfigureAwait(false);
                        if (string.Equals(env.MessageType, PilMessageTypes.PilAuthResult, StringComparison.Ordinal))
                            hostOutProtected = true;
                    }
                    else
                    {
                        if (!isProtected) return Refusal("HostUnprotectedPostHandshake");

                        PilProtectedFrame pf;
                        try { pf = PilProtectedFrameCodec.Decode(frameBytes); PilProtectedFrameCodec.ValidateFrameStructure(pf); }
                        catch (Exception) { return Refusal("HostBadProtectedEnvelope"); }

                        if (!string.Equals(pf.Direction, PilEndToEndDirections.HostToAddIn, StringComparison.Ordinal)
                            || !HostToAddInProtectedTypes.Contains(pf.MessageType)
                            || !PilMessageTypes.IsDirectionAllowed(pf.MessageType, PilMessageTypes.DirectionHostToBridge))
                            return Refusal("HostProtectedWhitelist");

                        await addinLink.WriteFrameAsync(frameBytes, _writeTimeout, ct).ConfigureAwait(false);
                    }
                }

                return new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = "Cancelled" };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = "Cancelled" };
            }
            catch (Exception)
            {
                return new PumpExit { LostLeg = "Host", AllowLinkNotice = true, EventKind = "LinkLost", ReasonCode = "HostPipeError" };
            }
        }

        private static PumpExit Refusal(string shortCode)
        {
            return new PumpExit { LostLeg = "Stop", AllowLinkNotice = false, EventKind = "LinkLost", ReasonCode = shortCode };
        }

        private async Task TrySendLinkEventAsync(PipeLink link, string eventKind, string whichLink, string reason)
        {
            try
            {
                if (!link.IsOpen) return;
                byte[] bytes = PilMessageCodec.Encode(PilMessageCodec.Create(
                    PilMessageTypes.PilLinkEvent,
                    Guid.NewGuid().ToString("N"),
                    new PilLinkEventPayload
                    {
                        EventKind = eventKind,
                        WhichLink = whichLink,
                        TimestampUtc = DateTime.UtcNow.ToString("o"),
                        Reason = reason
                    }));
                using (var cts = new CancellationTokenSource(_linkNoticeTimeout))
                {
                    await link.WriteFrameAsync(bytes, _linkNoticeTimeout, cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Strictly best-effort: transport closure (EOF) follows immediately and is equivalent per L-Bridge-A.
            }
        }

        private static bool LooksLikeProtectedFrame(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;
            try
            {
                using (var doc = JsonDocument.Parse(bytes))
                {
                    return doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("Mac", out _)
                        && doc.RootElement.TryGetProperty("Sequence", out _);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void CloseBoth(PipeLink a, PipeLink b)
        {
            try { a.Close(); } catch { }
            try { b.Close(); } catch { }
        }
    }
}
