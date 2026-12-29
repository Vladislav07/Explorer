using System;
using System.Threading;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        // ---------------- Group 2: lifecycle and STA ----------------

        private static void TestG6LifecycleAndStaGroup()
        {
            RunTest("A. Lifecycle Uninitialized -> Idle -> Ready -> Suspended -> Stopping on production AddIn", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource { Mode = FakeWorkMode.Normal };

                var controller = new AddInRuntimeController(pipe, aid, secret);
                CheckEq("Uninitialized", controller.State, "initial state before StartOnCurrentStaThread");
                // Start that exact instance on main STA via helper wrapper: construct inside RunOnMainSta for identity, so use started from now.
                AddInRuntimeController started = StartControllerOnMainSta(pipe, aid, secret, fake);
                controller.Dispose();
                controller = started;
                HostSideE2EPeer peer = null;
                try
                {
                    CheckEq("Idle", controller.State, "state after StartOnCurrentStaThread");

                    peer = DirectHandshakeToReady(controller, secret, out string err);
                    Check(peer != null, "Reached Ready: " + err);
                    CheckEq("Ready", controller.State, "state after handshake + registration + Source sync");
                    Check(controller.CanAcceptOperations && controller.CurrentHostSessionId != null, "Ready allows operations and has HostSessionId");

                    peer.CloseAbruptly();
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Lost pipe client -> Suspended without DisconnectFromSW");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "Suspended blocks operations and clears HostSessionId");

                    long t0 = Environment.TickCount;
                    controller.Stop();
                    long elapsed = Environment.TickCount - t0;
                    CheckEq("Stopping", controller.State, "state after Stop()");
                    Check(elapsed < 3000, "Stop completed under 3s (" + elapsed + " ms)");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("B. STA execution: StartOnCurrentStaThread on main STA, Fake runs on that STA thread (not pipe thread) and STA guard enforced", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource { Mode = FakeWorkMode.Normal };

                // Negative check: calling StartOnCurrentStaThread from non-STA thread throws InvalidOperationException.
                bool threwOnMta = false;
                var bg = new Thread(() =>
                {
                    try
                    {
                        var c = new AddInRuntimeController(NewTestPipe("AddIn"), aid, secret);
                        c.StartOnCurrentStaThread(new FakeCadStatusSource());
                    }
                    catch (InvalidOperationException) { threwOnMta = true; }
                });
                bg.SetApartmentState(ApartmentState.MTA);
                bg.Start();
                Check(bg.Join(5000) && threwOnMta, "StartOnCurrentStaThread rejects non-STA thread");

                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    CheckEq(_mainStaThreadId, controller.CurrentStaThreadId, "Controller dispatcher STA thread id == main STA thread id");

                    peer = DirectHandshakeToReady(controller, secret, out string err);
                    Check(peer != null, "Reached Ready for STA test: " + err);
                    CheckEq(0, fake.GetStatusCallCount, "Fake status source not called before commands");

                    string reqId = Guid.NewGuid().ToString("N");
                    string opId = NewLowerGuid();
                    peer.SendProtectedDto(PilMessageTypes.PilGetCadStatus, reqId,
                        new PilGetCadStatusRequestPayload { OperationId = opId, IncludeActiveDocument = true });

                    string rerr;
                    SolidPilot.Contracts.Ipc.IpcEnvelope resp = peer.ReadVerifiedInner(6000, out rerr);
                    Check(resp != null, "Verified protected response received: " + rerr);
                    CheckEq(PilMessageTypes.PilGetCadStatusResponse, resp.MessageType, "response message type");
                    CheckEq(reqId, resp.RequestId, "response RequestId correlation");

                    var dto = PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(resp);
                    CheckEq(PilOperationStatuses.Completed, dto.Status, "response status Completed");
                    CheckEq(opId, dto.OperationId, "response OperationId");
                    CheckEq(fake.FakeRevision, dto.SwRevision, "response SwRevision from Fake");
                    CheckEq(fake.FakeDocumentTitle, dto.ActiveDocumentTitle, "response ActiveDocumentTitle from Fake");
                    Check(dto.SwProcessId.HasValue && dto.SwProcessId.Value == 777001, "response SwProcessId from Fake");

                    CheckEq(1, fake.GetStatusCallCount, "Fake status called exactly once");
                    CheckEq(_mainStaThreadId, fake.LastManagedThreadId, "Fake ran on main STA ManagedThreadId");
                    CheckEq(ApartmentState.STA, fake.LastApartmentState, "Fake thread ApartmentState == STA");
                    Check(fake.AllCallsOnExpectedSta && fake.DistinctStatusThreadCount() == 1, "All Fake status calls on single expected STA thread");
                    Check(fake.LastManagedThreadId != Thread.CurrentThread.ManagedThreadId, "Fake did not execute on background test/worker thread");
                    CheckEq(_mainStaThreadId, fake.LastStateSyncManagedThreadId, "Source state sync also ran on main STA");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });
        }

        // ---------------- Group 3: admission and F-MIN-01 ----------------

        private static void TestG6AdmissionAndFMin01Group()
        {
            RunTest("C1. Admission in Idle before Ready: session gate refuses with AdapterNotReady and open pre-Ready wire command gets no result (Fake never called)", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    CheckEq(AddInSessionState.StateIdle, controller.State, "AddIn starts in Idle (not Ready)");
                    Check(!controller.CanAcceptOperations, "CanAcceptOperations false in Idle");

                    // 1) Production session admission gate directly refuses in Idle.
                    AddInSessionState.ActiveOperationHandle h;
                    string reject;
                    bool started = controller.Session.TryStartOperation(NewLowerGuid(), Guid.NewGuid().ToString("N"), out h, out reject);
                    Check(!started && h == null && reject == PilErrorCodes.AdapterNotReady, "TryStartOperation refused in Idle with AdapterNotReady");
                    CheckEq(0, fake.GetStatusCallCount, "Fake not called by Idle admission refusal");

                    // 2) Wire-level: unauthenticated open command before handshake is rejected by AddIn T2 transport (pipe closes, no status response).
                    peer = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    peer.SendOpenEnvelope(PilMessageCodec.Create(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"),
                        new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true }));
                    byte[] rawReply = peer.ReadNextRawOrEof(3000, out bool timedOut);
                    Check(!timedOut && rawReply == null, "Pre-Ready open command rejected by pipe close with no response on wire");
                    Check(controller.State != AddInSessionState.StateReady, "Session is NOT in Ready after refused pre-handshake command (state=" + controller.State + ")");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "Still no HostSessionId / admission");
                    CheckEq(0, fake.GetStatusCallCount, "FakeCadStatusSource never called in Idle path");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("C2. Admission in Suspended after link loss: session gate refuses AdapterNotReady and pipe loop stays Suspended (Fake call count unchanged)", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer p1 = null;
                HostSideE2EPeer p2 = null;
                try
                {
                    p1 = DirectHandshakeToReady(controller, secret, out string err);
                    Check(p1 != null, "Initial session Ready: " + err);
                    p1.CloseAbruptly();
                    p1.Dispose();
                    p1 = null;
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Entered Suspended after pipe loss");
                    int statusCallsBefore = fake.GetStatusCallCount;

                    AddInSessionState.ActiveOperationHandle h;
                    string reject;
                    bool started = controller.Session.TryStartOperation(NewLowerGuid(), Guid.NewGuid().ToString("N"), out h, out reject);
                    Check(!started && h == null && reject == PilErrorCodes.AdapterNotReady, "Production session gate refuses in Suspended with AdapterNotReady");
                    CheckEq(statusCallsBefore, fake.GetStatusCallCount, "Fake status call count unchanged by Suspended gate");

                    // New physical connection must still remain in Suspended (not auto-Ready) before full handshake + sync.
                    p2 = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    p2.SendOpenEnvelope(PilMessageCodec.Create(PilMessageTypes.PilPing, Guid.NewGuid().ToString("N"),
                        new PilPingRequestPayload { Message = "non-greeting-probe" }));
                    byte[] rawReply = p2.ReadNextRawOrEof(3000, out bool timedOut);
                    Check(!timedOut && rawReply == null, "Non-handshake frame while Suspended rejected with pipe close, no result");
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "AddIn remains Suspended");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "No admission and no HostSessionId");
                    CheckEq(statusCallsBefore, fake.GetStatusCallCount, "Fake status calls still unchanged");
                }
                finally
                {
                    if (p1 != null) p1.Dispose();
                    if (p2 != null) p2.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("G1. F-MIN-01 on production AddIn: wrong ServerProof -> wire EOF without PilAuthResponse, 0 ClientProof, 0 keys, not Authenticated, pipe survives for next session", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer badPeer = null;
                HostSideE2EPeer goodPeer = null;
                try
                {
                    badPeer = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    badPeer.SendBridgeT2Greeting(NewLowerGuid());
                    string wrongProof = PilCryptoPrimitives.GenerateBase64UrlRandom32(); // valid Base64URL, wrong HMAC value
                    bool hsResult = badPeer.DoHostHandshakeToAuthResult(aid, secret, wrongProof, out string herror);
                    Check(!hsResult, "Bad-proof helper returned false as expected");

                    byte[] after = badPeer.ReadNextRawOrEof(4000, out bool timedOut);
                    Check(!timedOut, "Pipe was NOT left open/hanging after ServerProof failure — AddIn closed T2 promptly");
                    Check(after == null, "ZERO bytes/frames sent back by AddIn after bad ServerProof (no PilAuthResponse on wire)");
                    CheckEq(0, badPeer.PilAuthResponseFramesReceived, "0 PilAuthResponse frames received by test peer");

                    CheckEq(1, controller.Session.ServerProofRejectedCount, "ServerProofRejectedCount == 1");
                    CheckEq(0, controller.Session.ClientProofComputedCount, "ClientProofComputedCount == 0");
                    CheckEq(0, controller.Session.AuthResponseSentCount, "AuthResponseSentCount == 0");
                    CheckEq(0, controller.Session.KeyDerivationsCount, "KeyDerivationsCount == 0 (HKDF never ran)");
                    Check(!controller.Session.HasSessionKeys && !controller.IsAuthenticated && !controller.Session.EverEnteredAuthenticated,
                        "No session keys endpoint and never Authenticated");
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "State == Suspended (not Authenticated/Ready)");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "CanAcceptOperations false and HostSessionId null");
                    CheckEq(0, fake.GetStatusCallCount, "Source not called");
                    CheckEq(0, fake.StateSyncCallCount, "Source sync not called on rejected auth");

                    // Attempt by Bridge/test actor to continue handshake on the closed pipe — must not yield a session or response.
                    try
                    {
                        badPeer.SendOpenEnvelope(PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"),
                            new PilAuthResponsePayload { AdapterInstanceId = controller.Session.AdapterInstanceId, ClientProof = wrongProof }));
                    }
                    catch { }
                    byte[] retryFrame = badPeer.ReadNextRawOrEof(500, out bool retryTimedOut);
                    Check(retryFrame == null, "No response from AddIn on continuation attempt over dead pipe");
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "Still Suspended after continuation attempt");

                    // Fresh clean connection to same AddIn pipe server must succeed (pipe server survived refusal).
                    badPeer.Dispose();
                    badPeer = null;
                    goodPeer = DirectHandshakeToReady(controller, secret, out string gerr);
                    Check(goodPeer != null, "Fresh session after F-MIN-01 refusal reaches Ready normally: " + gerr);
                    Check(controller.State == AddInSessionState.StateReady && controller.CanAcceptOperations, "Production AddIn healthy after negative test");
                }
                finally
                {
                    if (badPeer != null) badPeer.Dispose();
                    if (goodPeer != null) goodPeer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("G2. F-MIN-01 on production AddIn: malformed/non-canonical ServerProof value rejected before ClientProof/keys", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    peer = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    peer.SendBridgeT2Greeting(NewLowerGuid());
                    string nonCanonical = PilCryptoPrimitives.GenerateBase64UrlRandom32() + "="; // padding not allowed
                    Check(!peer.DoHostHandshakeToAuthResult(aid, secret, nonCanonical, out string herror), "Sent non-canonical proof");

                    byte[] after = peer.ReadNextRawOrEof(4000, out bool timedOut);
                    Check(!timedOut && after == null, "Pipe closed with zero frames in reply (no PilAuthResponse)");
                    CheckEq(0, controller.Session.ClientProofComputedCount, "ClientProof not computed for non-canonical proof");
                    CheckEq(0, controller.Session.AuthResponseSentCount, "PilAuthResponse never written to transport");
                    CheckEq(0, controller.Session.KeyDerivationsCount, "Keys never derived for non-canonical proof");
                    Check(!controller.IsAuthenticated && !controller.Session.HasSessionKeys && controller.State == AddInSessionState.StateSuspended,
                        "Not Authenticated, no keys, Suspended");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });
        }

        // ---------------- Group 4: cancellation, F-MIN-02 and new session ----------------

        private static void TestG6CancelAndFMin02Group()
        {
            RunTest("D1. Cancellable operation + PilCancelOperation -> Cancelled response on wire, ExecutionCount = 1, session stays Ready", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    peer = DirectHandshakeToReady(controller, secret, out string err);
                    Check(peer != null, "Session Ready: " + err);
                    fake.ResetForNextCommandMode(FakeWorkMode.CooperativeCancellable);
                    fake.CancellableLoopMaxMs = 12000;

                    string opId = NewLowerGuid();
                    string cmdReqId = Guid.NewGuid().ToString("N");
                    peer.SendProtectedDto(PilMessageTypes.PilGetCadStatus, cmdReqId,
                        new PilGetCadStatusRequestPayload { OperationId = opId, IncludeActiveDocument = true });

                    Check(Net48PipeFactory.WaitUntil(() => fake.GetStatusCallCount == 1, 5000), "Source command started once");
                    Thread.Sleep(80); // ensure inside cooperative loop

                    peer.SendProtectedDto(PilMessageTypes.PilCancelOperation, Guid.NewGuid().ToString("N"),
                        new PilCancelOperationPayload { OperationId = opId, Reason = "g6-cancel-test" });

                    string verr;
                    SolidPilot.Contracts.Ipc.IpcEnvelope resp = peer.ReadVerifiedInner(6000, out verr);
                    Check(resp != null, "Received Cancelled protected response via pipe: " + verr);
                    CheckEq(PilMessageTypes.PilGetCadStatusResponse, resp.MessageType, "response type");
                    CheckEq(cmdReqId, resp.RequestId, "Cancelled response uses original command RequestId");

                    var dto = PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(resp);
                    CheckEq(PilOperationStatuses.Cancelled, dto.Status, "Status == Cancelled");
                    CheckEq(opId, dto.OperationId, "OperationId matches cancelled op");

                    CheckEq(1, fake.GetStatusCallCount, "ExecutionCount == 1 (no retry)");
                    Check(fake.SawCancellationInSource, "Source observed CancellationToken cancellation");
                    CheckEq(1, controller.Session.CancelHandledOnReadThreadCount, "Cancel handled on pipe read thread");
                    CheckEq(1, controller.Session.OperationsCancelledSentCount, "Exactly one Cancelled response sent by production AddIn");
                    CheckEq(0, controller.Session.OperationsCompletedSentCount, "No Completed response for cancelled command");
                    CheckEq(AddInSessionState.StateReady, controller.State, "Session remains Ready after explicit cancel");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("D2+H. F-MIN-02 (non-cancellable step + EOF pipe loss): Suspended, cancel attempted, NO post-actions after step, ExecutionCount = 1", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    peer = DirectHandshakeToReady(controller, secret, out string err);
                    Check(peer != null, "Session Ready: " + err);
                    fake.ResetForNextCommandMode(FakeWorkMode.NonCancellableStep);

                    peer.SendProtectedDto(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"),
                        new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true });
                    Check(Net48PipeFactory.WaitUntil(() => fake.EnteredUninterruptibleStep, 5000), "Uninterruptible step entered");
                    CheckEq(1, fake.GetStatusCallCount, "ExecutionCount == 1 before loss");

                    string oldHostSession = controller.CurrentHostSessionId;
                    long genBefore = controller.Session.SessionGeneration;
                    int completedBefore = controller.Session.OperationsCompletedSentCount;

                    peer.CloseAbruptly(); // link loss (EOF) without completing command
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Entered Suspended on loss");

                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "New ops refused, HostSessionId cleared");
                    Check(!controller.IsAuthenticated, "IsAuthenticated cleared on loss (old session not usable)");
                    Check(controller.Session.SessionGeneration > genBefore, "Session generation bumped on loss");
                    CheckEq(1, controller.Session.SafeCancelAttemptCount, "Safe cancellation attempt performed on production AddIn");
                    Check(Net48PipeFactory.WaitUntil(() => fake.TokenCancelledCallbackFired, 2000), "CancellationToken passed to source was signalled");
                    Check(controller.Session.OutcomeUnknownCount >= 1, "Interrupted outcome marked unknown");

                    // Release uninterruptible step AFTER loss — AddIn must do NOTHING further.
                    fake.ReleaseUninterruptibleStep();
                    Check(Net48PipeFactory.WaitUntil(() => controller.Session.PostLossActionSuppressedCount >= 1, 5000),
                        "Post-step actions suppressed by production AddIn (PostLossActionSuppressedCount >= 1)");
                    Thread.Sleep(200);
                    CheckEq(1, fake.GetStatusCallCount, "ExecutionCount stays 1 after step ends (no auto-retry)");
                    CheckEq(completedBefore, controller.Session.OperationsCompletedSentCount, "No Completed result written after uninterruptible step");
                    CheckEq(0, controller.Session.OperationsCancelledSentCount, "No Cancelled result written onto dead old session");
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "AddIn stays Suspended until new session + sync");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    fake.ReleaseUninterruptibleStep();
                    StopControllerBounded(controller);
                }
            });

            RunTest("E. Return to Ready only via new session, new HostSessionId and exactly one Source sync (and refusal when sync fails)", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer p1 = null;
                HostSideE2EPeer p2 = null;
                HostSideE2EPeer pBadSync = null;
                try
                {
                    p1 = DirectHandshakeToReady(controller, secret, out string err);
                    Check(p1 != null, "Session 1 Ready: " + err);
                    string oldHostSession = controller.CurrentHostSessionId;
                    int syncCountAfterS1 = fake.StateSyncCallCount;
                    CheckEq(1, syncCountAfterS1, "Source sync called once for session 1");

                    // After link loss -> Suspended, no Ready while sitting idle.
                    p1.CloseAbruptly();
                    p1.Dispose();
                    p1 = null;
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Suspended after loss");
                    Thread.Sleep(300);
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "Never auto-transitions back to Ready");

                    // New full session -> exactly ONE additional Source sync and NEW HostSessionId.
                    p2 = DirectHandshakeToReady(controller, secret, out err);
                    Check(p2 != null, "Session 2 reached Ready after full handshake: " + err);
                    Check(controller.CurrentHostSessionId != oldHostSession, "New HostSessionId differs from old one");
                    CheckEq(syncCountAfterS1 + 1, fake.StateSyncCallCount, "Source sync called exactly once more before new Ready admission");
                    CheckEq(_mainStaThreadId, fake.LastStateSyncManagedThreadId, "State sync executed on STA");

                    // Negative: next new session with Source sync returning false must NOT enter Ready.
                    p2.CloseAbruptly();
                    p2.Dispose();
                    p2 = null;
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Suspended again");
                    int syncBeforeBad = fake.StateSyncCallCount;
                    fake.StateSyncResult = false;

                    string bid = NewLowerGuid();
                    pBadSync = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    pBadSync.SendBridgeT2Greeting(bid);
                    Check(pBadSync.DoHostHandshakeToAuthResult(aid, secret, null, out err), "Auth ok for negative sync test: " + err);
                    Check(pBadSync.CompleteRegistration(aid, NewLowerGuid(), out err) != null, "Sent registration result to AddIn");

                    bool becameReady = Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateReady, 1500);
                    Check(!becameReady, "AddIn MUST NOT become Ready when Source state sync fails");
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 3000), "AddIn is Suspended after failed Source sync");
                    CheckEq(syncBeforeBad + 1, fake.StateSyncCallCount, "Source sync attempted once and rejected");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "Admission denied without HostSessionId");
                }
                finally
                {
                    if (p1 != null) p1.Dispose();
                    if (p2 != null) p2.Dispose();
                    if (pBadSync != null) pBadSync.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("F-MIN-02 link notice vs EOF on production AddIn: open transport PilLinkEvent triggers Suspended and never acts as command", () =>
            {
                string pipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, aid, secret, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    peer = DirectHandshakeToReady(controller, secret, out string err);
                    Check(peer != null, "Ready: " + err);

                    // Bridge-style open transport loss notification (B.2 G-6.0 boundary).
                    peer.SendOpenEnvelope(PilMessageCodec.Create(PilMessageTypes.PilLinkEvent, Guid.NewGuid().ToString("N"),
                        new PilLinkEventPayload { EventKind = "LinkLost", WhichLink = "HostBridge", TimestampUtc = DateTime.UtcNow.ToString("o"), Reason = "HostEof" }));

                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 5000), "Transport PilLinkEvent -> Suspended");
                    CheckEq(1, controller.Session.TransportLinkNoticeReceivedCount, "Transport link notice counted once");
                    CheckEq("HostBridge", controller.Session.LastTransportNoticeWhichLink, "WhichLink HostBridge recorded");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null && !controller.IsAuthenticated,
                        "Suspended state clean after transport notice");
                    CheckEq(0, fake.GetStatusCallCount, "Open transport notice never invoked Fake as a command");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });
        }

        // ---------------- Group 5: bounded Stop ----------------

        private static void TestG6StopGroup()
        {
            RunTest("F1. Stop() with NO client connected finishes pipe loop in <= 3 seconds without hang", () =>
            {
                string pipe = NewTestPipe("AddIn");
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(pipe, NewLowerGuid(), PilCryptoPrimitivesHelperSecret(), fake);
                Check(!controller.PipeServer.IsClientConnected, "No client connected before Stop");
                Thread.Sleep(120); // pipe loop is inside WaitForConnectionAsync

                var sw = System.Diagnostics.Stopwatch.StartNew();
                controller.Stop();
                sw.Stop();
                Console.WriteLine("Stop(no-client) elapsed ms = " + sw.ElapsedMilliseconds);
                Check(sw.ElapsedMilliseconds < 3000, "Stop elapsed < 3000 ms (actual " + sw.ElapsedMilliseconds + ")");
                Check(controller.PipeServer.IsLoopCompleted, "PipeServer background loop task completed");
                CheckEq(AddInSessionState.StateStopping, controller.State, "State == Stopping after Stop");
            });

            RunTest("F2. Stop() while client holds silent open pipe finishes in <= 3 seconds without hang (2 iterations)", () =>
            {
                for (int iteration = 1; iteration <= 2; iteration++)
                {
                    string pipe = NewTestPipe("AddIn");
                    var fake = new FakeCadStatusSource();
                    AddInRuntimeController controller = StartControllerOnMainSta(pipe, NewLowerGuid(), PilCryptoPrimitivesHelperSecret(), fake);
                    System.IO.Pipes.NamedPipeClientStream silentClient = null;
                    try
                    {
                        silentClient = Net48PipeFactory.ConnectClient(pipe, 5000);
                        Check(Net48PipeFactory.WaitUntil(() => controller.PipeServer.IsClientConnected, 4000), "Silent client connected and recognized by pipe server (iteration " + iteration + ")");
                        Thread.Sleep(100); // pipe thread blocked reading silent pipe

                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        controller.Stop();
                        sw.Stop();
                        Console.WriteLine("Stop(silent-client) iteration " + iteration + " elapsed ms = " + sw.ElapsedMilliseconds);
                        Check(sw.ElapsedMilliseconds < 3000, "Stop elapsed < 3000 ms (actual " + sw.ElapsedMilliseconds + ")");
                        Check(controller.PipeServer.IsLoopCompleted, "PipeServer background loop completed on silent client stop");
                        CheckEq(AddInSessionState.StateStopping, controller.State, "State == Stopping");

                        byte[] afterStop = Net48PipeFactory.ReadFrameOrEof(silentClient, 1000);
                        Check(afterStop == null, "Client side observes pipe closed after Stop");
                    }
                    finally
                    {
                        if (silentClient != null) silentClient.Dispose();
                        StopControllerBounded(controller);
                    }
                }
            });
        }

        private static int SessionCounterRejected(AddInRuntimeController c) { return c.Session.RejectedNotReadyCommandCount; }
        private static byte[] PilCryptoPrimitivesHelperSecret()
        {
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                byte[] b = new byte[32];
                rng.GetBytes(b);
                return b;
            }
        }
    }
}
