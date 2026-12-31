using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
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
        private int _exitSummaryLogged;

        // Pure diagnostic fields for the Bridge process exit record (never logged or derived from secrets/keys).
        public string LastExitReason { get; private set; }
        public string LastLostLeg { get; private set; }
        public string LastExitEventKind { get; private set; }
        public string LastExitReasonCode { get; private set; }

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
                string connectStage = "T2";
                BridgeDiagnostics.Write("bridge_connecting_addin", BridgeInstanceId, null, "reason=StateEntered", "state=ConnectingToAddIn; stage=T2");
                try
                {
                    // T2 physical connection first, then T1 so Host's PreAuth timer is not consumed while AddIn is unavailable.
                    await addinLink.ConnectWithRetryAsync(_connectTimeout, stopToken).ConfigureAwait(false);
                    BridgeDiagnostics.Write("bridge_t2_connected", BridgeInstanceId, null, "reason=Connected", "leg=T2; state=ConnectingToAddIn");
                    connectStage = "T1";
                    await hostLink.ConnectWithRetryAsync(_connectTimeout, stopToken).ConfigureAwait(false);
                    BridgeDiagnostics.Write("bridge_t1_connected", BridgeInstanceId, null, "reason=Connected", "leg=T1; stage=done");
                    connectStage = "done";
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    RecordExitSummaryOnce("Stop", "LinkClosing", "GracefulShutdown", "GracefulShutdown", connectStage, true);
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 0;
                }
                catch (Exception ex)
                {
                    string startReason = ex is TimeoutException ? "ConnectionTimeout" : "StartupFailure";
                    string failedLeg = string.Equals(connectStage, "T1", StringComparison.Ordinal)
                        ? "Host"
                        : (string.Equals(connectStage, "T2", StringComparison.Ordinal) ? "AddIn" : "Stop");
                    RecordExitSummaryOnce(failedLeg, "StartupFailed", ex.GetType().Name, startReason, connectStage, false);
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 2; // startup error (E.1 Exited non-zero on startup error)
                }

                if (stopToken.IsCancellationRequested)
                {
                    RecordExitSummaryOnce("Stop", "LinkClosing", "GracefulShutdown", "GracefulShutdown", "done", true);
                    CloseBoth(hostLink, addinLink);
                    Volatile.Write(ref _state, StateExited);
                    return 0;
                }

                Volatile.Write(ref _state, StateRunning);
                BridgeDiagnostics.Write("bridge_running", BridgeInstanceId, null, "reason=StateEntered", "state=Running");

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
            catch (Exception ex)
            {
                RecordExitSummaryOnce("Stop", "LinkLost", ex.GetType().Name, "TransportError", "run", false);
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
                RecordExitSummaryOnce(
                    exitInfo != null ? exitInfo.LostLeg : "Stop",
                    exitInfo != null ? exitInfo.EventKind : null,
                    exitInfo != null ? exitInfo.ReasonCode : null,
                    MapPumpExitToSafeReason(exitInfo, loopCts != null && loopCts.IsCancellationRequested),
                    "relay",
                    exitInfo != null && exitInfo.AllowLinkNotice);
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

        // Records terminal reason and original PumpExit fields EXACTLY ONCE per BridgeRelay instance.
        private void RecordExitSummaryOnce(
            string lostLeg,
            string eventKind,
            string reasonCode,
            string normalizedReason,
            string stage,
            bool linkNotice)
        {
            try
            {
                if (Interlocked.CompareExchange(ref _exitSummaryLogged, 1, 0) != 0) return;

                LastLostLeg = string.IsNullOrWhiteSpace(lostLeg) ? "-" : lostLeg;
                LastExitEventKind = string.IsNullOrWhiteSpace(eventKind) ? "-" : eventKind;
                LastExitReasonCode = string.IsNullOrWhiteSpace(reasonCode) ? "-" : reasonCode;
                LastExitReason = string.IsNullOrWhiteSpace(normalizedReason) ? "-" : normalizedReason;

                BridgeDiagnostics.Write("bridge_stopping", BridgeInstanceId, null, "reason=Stopping", "state=Stopping");
                BridgeDiagnostics.Write(
                    "bridge_exit_reason",
                    BridgeInstanceId,
                    null,
                    "reason=" + LastExitReason,
                    "lostLeg=" + LastLostLeg
                        + "; eventKind=" + LastExitEventKind
                        + "; reasonCode=" + LastExitReasonCode
                        + "; stage=" + (string.IsNullOrWhiteSpace(stage) ? "-" : stage)
                        + "; linkNotice=" + linkNotice.ToString().ToLowerInvariant());
            }
            catch
            {
                // Diagnostics never affect process exit codes or teardown.
            }
        }

        private static readonly HashSet<string> WhitelistRefusalCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "AddInInvalidPreAuth",
            "AddInPreAuthWhitelist",
            "AddInBadProtectedEnvelope",
            "AddInProtectedWhitelist",
            "AddInUnprotectedPostHandshake",
            "HostProtectedBeforeHandshakeDone",
            "HostInvalidPreAuth",
            "HostPreAuthWhitelist",
            "HostUnprotectedPostHandshake",
            "HostBadProtectedEnvelope",
            "HostProtectedWhitelist"
        };

        private static string MapPumpExitToSafeReason(PumpExit info, bool externalStopCancelled)
        {
            if (info == null) return "TransportError";
            string code = info.ReasonCode ?? string.Empty;

            if (string.Equals(code, "AddInWriteFailed", StringComparison.Ordinal)) return "AddInWriteFailed";
            if (string.Equals(code, "GracefulShutdown", StringComparison.Ordinal)
                || (string.Equals(info.LostLeg, "Stop", StringComparison.Ordinal) && externalStopCancelled))
            {
                return "GracefulShutdown";
            }
            if (string.Equals(info.LostLeg, "Host", StringComparison.Ordinal) && string.Equals(code, "HostEof", StringComparison.Ordinal))
                return "HostEof";
            if (string.Equals(info.LostLeg, "AddIn", StringComparison.Ordinal) && string.Equals(code, "AddInEof", StringComparison.Ordinal))
                return "AddInEof";
            if (!info.AllowLinkNotice
                && string.Equals(info.LostLeg, "Stop", StringComparison.Ordinal)
                && WhitelistRefusalCodes.Contains(code))
            {
                return "ProtocolRefusal";
            }
            if (string.Equals(code, "TransportError", StringComparison.Ordinal)
                || string.Equals(code, "HostPipeError", StringComparison.Ordinal)
                || string.Equals(code, "AddInPipeError", StringComparison.Ordinal))
            {
                return "TransportError";
            }

            // Remaining existing safe ReasonCode values (e.g. Cancelled) are preserved as-is.
            return string.IsNullOrWhiteSpace(code) ? "TransportError" : code;
        }
    }

    /// <summary>
    /// Bridge-local file diagnostics into bridge-diagnostics.log. Uses the exact same SOLIDPILOT_DIAGNOSTICS_DIR /
    /// SOLIDPILOT_TEST_ISOLATION directory resolution rules as Host DiagnosticLogger and AddIn AddInDiagnostics.
    /// P-8.6.1 (F-01): non-blocking bounded queue (DropNewest overflow, bounded enqueue lock wait) + background writer
    /// thread (IsBackground = true). Callers (pipe/connect/stop paths) perform NO file I/O and no heavy serialization.
    /// Lost/dropped and failed events are counted separately; FlushPending performs a bounded drain without file I/O.
    /// Never writes secrets, keys, proofs, nonces or Payload content; never throws to caller.
    /// </summary>
    internal static class BridgeDiagnostics
    {
        private const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        private const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";
        private const string LogFileName = "bridge-diagnostics.log";
        private const long MaxLogBytes = 2 * 1024 * 1024;

        private const int MaxQueueCapacity = 2048;
        private const int MaxBatchSize = 64;
        private const int EnqueueLockTimeoutMilliseconds = 5;
        private const int MutexWaitTimeoutMilliseconds = 1500;
        private const int WriterIdleWaitMilliseconds = 100; // periodic wake for lock-free deferred attempt closures

        private enum AttemptOutcome
        {
            Written = 0,
            Dropped = 1,
            WriteFailure = 2,
            MutexFailure = 3
        }

        private sealed class PendingLine
        {
            public readonly byte[] Bytes;
            public readonly long AttemptSeq;
            public PendingLine(byte[] bytes, long attemptSeq) { Bytes = bytes; AttemptSeq = attemptSeq; }
        }

        private static readonly object Sync = new object();
        private static readonly Queue<PendingLine> PendingLines = new Queue<PendingLine>();
        private static readonly SortedSet<long> OpenAttempts = new SortedSet<long>();
        private static long _lastRegisteredAttemptSeq;

        // Lock-free deferred closures for registered attempts that timed out on Sync TryEnter (never block on Sync).
        private static readonly ConcurrentQueue<KeyValuePair<long, AttemptOutcome>> PendingAttemptCloses =
            new ConcurrentQueue<KeyValuePair<long, AttemptOutcome>>();

        private static long _minDropAttemptSeq = long.MaxValue;
        private static long _minWriteFailureAttemptSeq = long.MaxValue;
        private static long _minMutexFailureAttemptSeq = long.MaxValue;

        // Non-readonly private field for isolated test fault injection via reflection (production behavior unchanged).
        private static UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Private thread-start delegate (default calls Thread.Start()). Not public API; enables deterministic startup-failure injection in tests.
        private static Action<Thread> WriterThreadStarter = delegate(Thread t) { t.Start(); };
        private static Mutex _writeMutex;

        private static long _enqueuedCount;
        private static long _completedCount;
        private static long _writtenCount;
        private static long _writeFailedCount;
        private static long _mutexFailureCount;
        private static long _droppedCount;
        private static bool _writerStarted;
        private static Thread _writerThread;

        static BridgeDiagnostics()
        {
            try { _writeMutex = new Mutex(false, @"Local\SolidPilot.BridgeDiagnostics.Write.v1"); }
            catch { _writeMutex = null; }

            try { AppDomain.CurrentDomain.ProcessExit += delegate { FlushPending(1500); }; }
            catch { }
        }

        public static string ResolveLogDirectory()
        {
            string overrideDir = Environment.GetEnvironmentVariable(DiagnosticsDirEnvironmentVariable);
            if (overrideDir != null)
            {
                if (string.IsNullOrWhiteSpace(overrideDir)) return null;
                try
                {
                    string full = Path.GetFullPath(overrideDir.Trim());
                    return Path.IsPathRooted(full) ? full : null;
                }
                catch
                {
                    return null;
                }
            }

            if (string.Equals(Environment.GetEnvironmentVariable(TestIsolationEnvironmentVariable), "1", StringComparison.Ordinal))
            {
                return null;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidPilot",
                "logs");
        }

        public static string CurrentLogPath
        {
            get
            {
                string dir = ResolveLogDirectory();
                return dir == null ? null : Path.Combine(dir, LogFileName);
            }
        }

        internal static long EnqueuedCount { get { return Interlocked.Read(ref _enqueuedCount); } }
        internal static long WrittenCount { get { return Interlocked.Read(ref _writtenCount); } }
        internal static long WriteFailedCount { get { return Interlocked.Read(ref _writeFailedCount); } }
        internal static long MutexFailureCount { get { return Interlocked.Read(ref _mutexFailureCount); } }
        internal static long DroppedCount { get { return Interlocked.Read(ref _droppedCount); } }
        internal static int PendingCount { get { lock (Sync) { return PendingLines.Count; } } }

        public static void Write(string eventName, string bridgeInstanceId, int? statusCode, string reasonAndCodeDetail, string extraDetail)
        {
            try
            {
                string dir = ResolveLogDirectory();
                if (dir == null) return; // isolation fail-closed: no fallback to user directory, no-op

                long attemptSeq = RegisterAttempt();
                if (attemptSeq < 0)
                {
                    // Attempt was registered and already closed with a sticky Failure outcome (writer start failed). Do not reprocess.
                    return;
                }
                if (attemptSeq == 0)
                {
                    Interlocked.Increment(ref _droppedCount); // registration lock timeout -> not a registered attempt
                    return;
                }

                RunRegisteredAttempt(attemptSeq, eventName, bridgeInstanceId, statusCode, reasonAndCodeDetail, extraDetail);
            }
            catch
            {
                // Logging failures are completely isolated from Bridge transport and exit logic.
            }
        }

        // Single linearization point of attempt registration, guarded by lock(Sync) taken with bounded TryEnter (F-01 fix).
        // If Sync cannot be acquired within EnqueueLockTimeoutMilliseconds, returns 0 (attempt NOT registered).
        private static long RegisterAttempt()
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (!lockTaken) return 0;
                long attemptSeq = ++_lastRegisteredAttemptSeq;
                OpenAttempts.Add(attemptSeq);
                bool writerOk;
                try { writerOk = EnsureWriterStartedLocked(); }
                catch { writerOk = false; }

                if (!writerOk)
                {
                    // Writer failed to start: attempt is already registered (has sequence number and is in OpenAttempts),
                    // and we ALREADY hold lock(Sync). Close it immediately as exactly one Failure outcome (no lost attempt,
                    // no open-attempt leak) and signal boundary. Return -1 so Write does not double-count or enqueue it.
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                    return -1;
                }
                return attemptSeq;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        private static void RunRegisteredAttempt(long attemptSeq, string eventName, string bridgeInstanceId, int? statusCode, string reasonAndCodeDetail, string extraDetail)
        {
            bool outcomeHandled = false;
            try
            {
                string detail = "bridgeId=" + (string.IsNullOrWhiteSpace(bridgeInstanceId) ? "-" : bridgeInstanceId);
                if (!string.IsNullOrWhiteSpace(reasonAndCodeDetail)) detail += "; " + reasonAndCodeDetail;
                if (!string.IsNullOrWhiteSpace(extraDetail)) detail += "; " + extraDetail;
                detail = Sanitize(detail);

                string line = string.Format(
                    "{0:O}\t{1}\tcat=Bridge\tstatus={2}\tcomponent=Bridge; pid={3}; {4}{5}",
                    DateTime.UtcNow,
                    Sanitize(eventName),
                    statusCode.HasValue ? statusCode.Value.ToString() : "-",
                    Environment.ProcessId,
                    detail,
                    Environment.NewLine);

                byte[] bytes = Utf8NoBom.GetBytes(line);
                TryEnqueueRegistered(bytes, attemptSeq);
                outcomeHandled = true; // enqueued (writer owns completion) or Drop closed synchronously
            }
            catch
            {
                // Closed by finally below.
            }
            finally
            {
                if (!outcomeHandled) CloseFailedAttemptSafe(attemptSeq);
            }
        }

        private static bool TryEnqueueRegistered(byte[] bytes, long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (!lockTaken)
                {
                    CloseDropAttemptWithLock(attemptSeq);
                    return false;
                }

                if (!EnsureWriterStartedLocked())
                {
                    // Writer could not be started while Sync is held: close this attempt as Failure immediately (never queue for a missing writer).
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                    return false;
                }

                if (PendingLines.Count >= MaxQueueCapacity)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.Dropped);
                    Monitor.PulseAll(Sync);
                    return false; // DropNewest overflow policy
                }

                PendingLines.Enqueue(new PendingLine(bytes, attemptSeq));
                Interlocked.Increment(ref _enqueuedCount);
                Monitor.Pulse(Sync);
                return true;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // F-02 fix: bounded TryEnter only — never unbounded lock(Sync). On lock timeout the attempt STAYS in OpenAttempts
        // (Flush continues treating it as unresolved, never false Success) and its outcome is deferred via lock-free queue.
        private static void CloseDropAttemptWithLock(long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (lockTaken)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.Dropped);
                    Monitor.PulseAll(Sync);
                }
                else
                {
                    PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.Dropped));
                }
            }
            catch
            {
                try { PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.Dropped)); } catch { }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        private static void CloseFailedAttemptSafe(long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (lockTaken)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                }
                else
                {
                    PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteFailure));
                }
            }
            catch
            {
                try { PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteFailure)); } catch { }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // MUST be called under lock(Sync). Single point updating outcome minimums/counters and removing from OpenAttempts.
        // Guarded by OpenAttempts.Remove: a second close attempt for the same attemptSeq never double-counts.
        private static bool CompleteAttemptLocked(long attemptSeq, AttemptOutcome outcome)
        {
            if (!OpenAttempts.Remove(attemptSeq)) return false;

            switch (outcome)
            {
                case AttemptOutcome.Written:
                    Interlocked.Increment(ref _writtenCount);
                    break;
                case AttemptOutcome.Dropped:
                    Interlocked.Increment(ref _droppedCount);
                    if (attemptSeq < _minDropAttemptSeq) _minDropAttemptSeq = attemptSeq;
                    break;
                case AttemptOutcome.WriteFailure:
                    Interlocked.Increment(ref _writeFailedCount);
                    if (attemptSeq < _minWriteFailureAttemptSeq) _minWriteFailureAttemptSeq = attemptSeq;
                    break;
                case AttemptOutcome.MutexFailure:
                    Interlocked.Increment(ref _mutexFailureCount);
                    if (attemptSeq < _minMutexFailureAttemptSeq) _minMutexFailureAttemptSeq = attemptSeq;
                    break;
            }
            Interlocked.Increment(ref _completedCount);
            return true;
        }

        /// <summary>
        /// P-8.6.4 bounded attempt-resolution barrier. Captures attemptBoundary under lock(Sync) (the same lock that
        /// registers attempts). Returns true ONLY when NO registered attempt with attemptSeq &lt;= attemptBoundary remains
        /// unresolved in OpenAttempts AND no failure/drop minimum falls within its sticky boundary. Bounded wait: returns
        /// false on timeout or stopped writer. Performs NO file I/O on the caller thread and never consumes shared state.
        /// </summary>
        internal static bool FlushPending(int timeoutMilliseconds = 1500)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

                long attemptBoundary;
                lock (Sync) { attemptBoundary = _lastRegisteredAttemptSeq; }

                while (true)
                {
                    lock (Sync)
                    {
                        if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                        {
                            return !(_minWriteFailureAttemptSeq <= attemptBoundary
                                || _minMutexFailureAttemptSeq <= attemptBoundary
                                || _minDropAttemptSeq <= attemptBoundary);
                        }
                    }

                    Thread wt = _writerThread;
                    if (_writerStarted && (wt == null || !wt.IsAlive)) return false; // writer stopped/unavailable

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        lock (Sync)
                        {
                            if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                            {
                                return !(_minWriteFailureAttemptSeq <= attemptBoundary
                                    || _minMutexFailureAttemptSeq <= attemptBoundary
                                    || _minDropAttemptSeq <= attemptBoundary);
                            }
                        }
                        return false; // timeout with unresolved attempts -> NEVER true
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        if (HasUnresolvedAttemptInBoundaryLocked(attemptBoundary)) Monitor.Wait(Sync, waitMs);
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool HasUnresolvedAttemptInBoundaryLocked(long attemptBoundary)
        {
            return OpenAttempts.Count > 0 && OpenAttempts.Min <= attemptBoundary;
        }

        // MUST be called under lock(Sync). Returns true iff writer thread is started and alive after the call.
        // P-8.6.4.2: _writerStarted and _writerThread are set ONLY after successful thread start; any startup exception
        // rolls back to (_writerStarted = false, _writerThread = null) so a later Write can retry starting the writer.
        // Never starts a second concurrent writer while an existing writer thread is alive. Queue and PendingAttemptCloses
        // are never cleared here (their items survive a failed start and are processed once a writer starts).
        private static bool EnsureWriterStartedLocked()
        {
            if (_writerStarted)
            {
                Thread existing = _writerThread;
                if (existing != null && existing.IsAlive) return true;
                // Flag claimed started but thread is not alive -> normalize inconsistent state before retry.
                _writerStarted = false;
                _writerThread = null;
            }

            Thread t;
            try
            {
                t = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "SolidPilot.BridgeDiagnostics.Writer"
                };

                Action<Thread> starter = WriterThreadStarter;
                starter(t); // default: Thread.Start() -> throws on startup failure

                _writerThread = t;
                _writerStarted = true;
                return true;
            }
            catch
            {
                _writerStarted = false;
                _writerThread = null;
                return false;
            }
        }

        private static void WriterLoop()
        {
            while (true)
            {
                if (!PendingAttemptCloses.IsEmpty)
                {
                    List<KeyValuePair<long, AttemptOutcome>> closes = null;
                    KeyValuePair<long, AttemptOutcome> kv;
                    while (PendingAttemptCloses.TryDequeue(out kv))
                    {
                        if (closes == null) closes = new List<KeyValuePair<long, AttemptOutcome>>();
                        closes.Add(kv);
                    }
                    if (closes != null && closes.Count > 0)
                    {
                        lock (Sync)
                        {
                            for (int i = 0; i < closes.Count; i++) CompleteAttemptLocked(closes[i].Key, closes[i].Value);
                            Monitor.PulseAll(Sync);
                        }
                    }
                }

                List<PendingLine> batch = null;
                lock (Sync)
                {
                    if (PendingLines.Count == 0)
                    {
                        Monitor.Wait(Sync, WriterIdleWaitMilliseconds);
                        continue;
                    }
                    int take = PendingLines.Count < MaxBatchSize ? PendingLines.Count : MaxBatchSize;
                    batch = new List<PendingLine>(take);
                    for (int i = 0; i < take; i++) batch.Add(PendingLines.Dequeue());
                }

                int raw = 1;
                try { raw = WriteBatchToFile(batch); } catch { raw = 1; }
                AttemptOutcome outcome = raw == 0
                    ? AttemptOutcome.Written
                    : (raw == 2 ? AttemptOutcome.MutexFailure : AttemptOutcome.WriteFailure);

                lock (Sync)
                {
                    for (int i = 0; i < batch.Count; i++) CompleteAttemptLocked(batch[i].AttemptSeq, outcome);
                    Monitor.PulseAll(Sync);
                }
            }
        }

        // 0 = written, 1 = write/directory error, 2 = mutex unavailable (never written without ownership)
        private static int WriteBatchToFile(List<PendingLine> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return 1; // directory unavailable: events NOT written
            if (_writeMutex == null) return 2; // fail-closed: never write without mutex

            int totalBytes = 0;
            foreach (PendingLine p in batch) totalBytes += p.Bytes.Length;
            byte[] combined = new byte[totalBytes];
            int offset = 0;
            foreach (PendingLine p in batch)
            {
                Buffer.BlockCopy(p.Bytes, 0, combined, offset, p.Bytes.Length);
                offset += p.Bytes.Length;
            }

            bool mutexHeld = false;
            try
            {
                try { mutexHeld = _writeMutex.WaitOne(MutexWaitTimeoutMilliseconds); }
                catch (AbandonedMutexException) { mutexHeld = true; }
                catch { mutexHeld = false; }

                if (!mutexHeld) return 2; // mutex timeout/error: never touch file

                try
                {
                    string logPath = Path.Combine(dir, LogFileName);
                    Directory.CreateDirectory(dir);
                    using (var fs = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        fs.Seek(0, SeekOrigin.End);
                        if (fs.Length > MaxLogBytes)
                        {
                            fs.SetLength(0);
                            fs.Seek(0, SeekOrigin.Begin);
                        }
                        fs.Write(combined, 0, combined.Length);
                        fs.Flush();
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }
            finally
            {
                if (mutexHeld) { try { _writeMutex.ReleaseMutex(); } catch { } }
            }
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string s = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return s.Length > 300 ? s.Substring(0, 300) : s;
        }
    }
}
