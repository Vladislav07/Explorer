using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Threading;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        private static void TestG6WithExternalBridgeGroup()
        {
            RunTest("I1. Through REAL external Bridge G-5: handshake -> Ready, STA Fake status, PilCancelOperation -> Cancelled and T1-loss notice/EOF -> Suspended", () =>
            {
                string bridgeExe = LocateExternalBridgeExe();
                string t1Pipe = NewTestPipe("Bridge");
                string addinPipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(addinPipe, aid, secret, fake);

                NamedPipeServerStream t1Server = Net48PipeFactory.CreateServer(t1Pipe);
                Process bridge = null;
                HostSideE2EPeer hostPeer = null;
                try
                {
                    bridge = LaunchExternalBridge(bridgeExe, t1Pipe, addinPipe);
                    hostPeer = HostSideE2EPeer.AcceptAsT1Server(t1Pipe, t1Server, 15000);

                    Check(hostPeer.ClientPidFromPipeServer == bridge.Id && hostPeer.ClientPidFromPipeServer > 0,
                        "T1 pipe client PID is the external Bridge PID");
                    Check(Net48PipeFactory.WaitUntil(() => controller.PipeServer.LastClientPid == bridge.Id, 5000),
                        "T2 AddIn pipe client PID is the SAME external Bridge PID");

                    Check(hostPeer.DoHostHandshakeToAuthResult(aid, secret, null, out string herror), "E2E handshake through external Bridge: " + herror);
                    Check(hostPeer.CompleteRegistration(aid, NewLowerGuid(), out string rerror) != null, "Registration through external Bridge: " + rerror);
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateReady, 10000),
                        "Production AddIn reached Ready through external Bridge");
                    Check(controller.CurrentHostSessionId == hostPeer.HostSessionId, "HostSessionId matches across real Bridge");

                    // Read-only status via Bridge executed on STA
                    string reqId = Guid.NewGuid().ToString("N");
                    peerSendStatus(hostPeer, reqId);
                    string verr;
                    SolidPilot.Contracts.Ipc.IpcEnvelope resp = hostPeer.ReadVerifiedInner(8000, out verr);
                    Check(resp != null, "Protected status response via Bridge MAC/sequence verified: " + verr);
                    CheckEq(reqId, resp.RequestId, "RequestId correlated across Bridge");
                    var dto = PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(resp);
                    CheckEq(PilOperationStatuses.Completed, dto.Status, "Status Completed across Bridge");
                    CheckEq(fake.FakeRevision, dto.SwRevision, "Fake SwRevision delivered across Bridge");
                    CheckEq(_mainStaThreadId, fake.LastManagedThreadId, "Production AddIn executed source on main STA thread through Bridge");

                    // Cancel via Bridge
                    fake.ResetForNextCommandMode(FakeWorkMode.CooperativeCancellable);
                    fake.CancellableLoopMaxMs = 12000;
                    string op2 = NewLowerGuid();
                    string req2 = Guid.NewGuid().ToString("N");
                    hostPeer.SendProtectedDto(PilMessageTypes.PilGetCadStatus, req2, new PilGetCadStatusRequestPayload { OperationId = op2, IncludeActiveDocument = true });
                    Check(Net48PipeFactory.WaitUntil(() => fake.GetStatusCallCount == 2, 5000), "Second long command started via Bridge");
                    hostPeer.SendProtectedDto(PilMessageTypes.PilCancelOperation, Guid.NewGuid().ToString("N"), new PilCancelOperationPayload { OperationId = op2, Reason = "g6-bridge-cancel" });

                    SolidPilot.Contracts.Ipc.IpcEnvelope respCancel = hostPeer.ReadVerifiedInner(8000, out string cerr);
                    Check(respCancel != null, "Cancel response via Bridge verified: " + cerr);
                    CheckEq(PilOperationStatuses.Cancelled, PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(respCancel).Status,
                        "Cancel through external Bridge returns Cancelled at Host peer");

                    // Loss of Host T1 while Bridge alive -> Bridge best-effort PilLinkEvent -> production AddIn Suspended; Bridge exits on its own.
                    hostPeer.CloseAbruptly();
                    hostPeer.Dispose();
                    hostPeer = null;

                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 8000),
                        "Production AddIn entered Suspended after Bridge detected Host T1 loss");
                    Check(controller.Session.TransportLinkNoticeReceivedCount >= 1
                        && controller.Session.LastTransportNoticeWhichLink == "HostBridge",
                        "PilLinkEvent transport notice received from Bridge with WhichLink=HostBridge (count=" + controller.Session.TransportLinkNoticeReceivedCount + ")");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null, "Suspended blocks ops and clears HostSessionId");
                    Check(Net48PipeFactory.WaitUntil(() => bridge.HasExited, 10000), "External Bridge exited on its own after Host T1 loss (no orphan)");
                }
                finally
                {
                    if (hostPeer != null) hostPeer.Dispose();
                    StopTrackedProcessOnly(bridge);
                    try { t1Server.Dispose(); } catch { }
                    StopControllerBounded(controller);
                }
            });

            RunTest("I2. Through REAL external Bridge G-5 — F-MIN-01: wrong ServerProof -> AddIn closes T2 before PilAuthResponse, Bridge cannot continue and exits", () =>
            {
                string bridgeExe = LocateExternalBridgeExe();
                string t1Pipe = NewTestPipe("Bridge");
                string addinPipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(addinPipe, aid, secret, fake);

                NamedPipeServerStream t1Server = Net48PipeFactory.CreateServer(t1Pipe);
                Process bridge = null;
                HostSideE2EPeer hostPeer = null;
                try
                {
                    bridge = LaunchExternalBridge(bridgeExe, t1Pipe, addinPipe);
                    hostPeer = HostSideE2EPeer.AcceptAsT1Server(t1Pipe, t1Server, 15000);

                    string wrongProof = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                    Check(!hostPeer.DoHostHandshakeToAuthResult(aid, secret, wrongProof, out string herror), "Sent wrong ServerProof from Host side via Bridge");

                    // Bridge G-5 may send its best-effort transport PilLinkEvent(AddInDisconnected) then closes T1.
                    // Read until EOF and verify: pipe is CLOSED (Bridge did not keep session alive) and ZERO PilAuthResponse/protected frames crossed.
                    var seenTypes = new List<string>();
                    bool sawEof = false;
                    bool timedOut = false;
                    for (int i = 0; i < 10; i++)
                    {
                        byte[] raw = hostPeer.ReadNextRawOrEof(5000, out timedOut);
                        if (timedOut) break;
                        if (raw == null) { sawEof = true; break; }
                        string mt;
                        try { mt = PilMessageCodec.DecodeEnvelope(raw).MessageType; }
                        catch { mt = "<protected-or-non-envelope>"; }
                        seenTypes.Add(mt);
                    }
                    Console.WriteLine("I2 frames received on T1 after bad ServerProof before EOF: " + string.Join(",", seenTypes));
                    Check(sawEof && !timedOut, "Bridge closed T1 pipe after AddIn refusal (session not kept alive; sawEof=" + sawEof + ")");
                    Check(!seenTypes.Contains(PilMessageTypes.PilAuthResponse), "ZERO PilAuthResponse frames crossed Bridge after bad ServerProof (seen=" + string.Join(",", seenTypes) + ")");
                    Check(!seenTypes.Contains("<protected-or-non-envelope>"), "ZERO protected/forged frames crossed Bridge");
                    CheckEq(0, hostPeer.PilAuthResponseFramesReceived, "PilAuthResponseFramesReceived == 0 across Bridge");

                    CheckEq(1, controller.Session.ServerProofRejectedCount, "Production AddIn rejected ServerProof");
                    CheckEq(0, controller.Session.ClientProofComputedCount, "ClientProofComputedCount == 0 on production AddIn");
                    CheckEq(0, controller.Session.AuthResponseSentCount, "AuthResponseSentCount == 0 on production AddIn");
                    CheckEq(0, controller.Session.KeyDerivationsCount, "KeyDerivationsCount == 0 on production AddIn");
                    Check(!controller.Session.HasSessionKeys && !controller.IsAuthenticated && !controller.Session.EverEnteredAuthenticated,
                        "No keys, never Authenticated on production AddIn");
                    CheckEq(AddInSessionState.StateSuspended, controller.State, "Production AddIn Suspended");
                    CheckEq(0, fake.GetStatusCallCount, "Source never called");

                    Check(Net48PipeFactory.WaitUntil(() => bridge.HasExited, 10000), "External Bridge terminated (could not continue handshake on behalf of AddIn)");
                    CheckEq(0, bridge.ExitCode, "Bridge exited with clean code 0 on link termination");
                }
                finally
                {
                    if (hostPeer != null) hostPeer.Dispose();
                    StopTrackedProcessOnly(bridge);
                    try { t1Server.Dispose(); } catch { }
                    StopControllerBounded(controller);
                }
            });

            RunTest("I3. Through REAL external Bridge G-5 — F-MIN-02 (Kill Bridge mid non-cancellable step -> EOF Suspended -> new Bridge/new session Ready, no replay)", () =>
            {
                string bridgeExe = LocateExternalBridgeExe();
                string t1Pipe = NewTestPipe("Bridge");
                string addinPipe = NewTestPipe("AddIn");
                byte[] secret = PilCryptoPrimitivesHelperSecret();
                string aid = NewLowerGuid();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartControllerOnMainSta(addinPipe, aid, secret, fake);

                NamedPipeServerStream t1Server1 = Net48PipeFactory.CreateServer(t1Pipe);
                Process bridge1 = null;
                Process bridge2 = null;
                HostSideE2EPeer hostPeer1 = null;
                HostSideE2EPeer hostPeer2 = null;
                try
                {
                    bridge1 = LaunchExternalBridge(bridgeExe, t1Pipe, addinPipe);
                    hostPeer1 = HostSideE2EPeer.AcceptAsT1Server(t1Pipe, t1Server1, 15000);
                    Check(hostPeer1.DoHostHandshakeToAuthResult(aid, secret, null, out string herror), "Session 1 handshake via Bridge: " + herror);
                    Check(hostPeer1.CompleteRegistration(aid, NewLowerGuid(), out string rerror) != null, "Session 1 registration via Bridge: " + rerror);
                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateReady, 10000), "Session 1 Ready via Bridge");

                    string oldHostSession = controller.CurrentHostSessionId;
                    fake.ResetForNextCommandMode(FakeWorkMode.NonCancellableStep);
                    hostPeer1.SendProtectedDto(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"),
                        new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true });
                    Check(Net48PipeFactory.WaitUntil(() => fake.EnteredUninterruptibleStep, 5000), "Command started via Bridge and entered uninterruptible step");
                    CheckEq(1, fake.GetStatusCallCount, "ExecutionCount == 1 before Bridge crash");

                    bridge1.Kill(); // abrupt crash of external Bridge -> no PilLinkEvent -> EOF on T2
                    bridge1.WaitForExit(5000);

                    Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateSuspended, 8000),
                        "Production AddIn entered Suspended on Bridge death");
                    Check(controller.Session.TransportLinkNoticeReceivedCount == 0, "Crash path was pure EOF (no PilLinkEvent received)");
                    Check(!controller.CanAcceptOperations && controller.CurrentHostSessionId == null && !controller.IsAuthenticated,
                        "HostSessionId cleared, operations blocked, not authenticated");
                    CheckEq(1, controller.Session.SafeCancelAttemptCount, "Safe cancel attempted by production AddIn");
                    Check(Net48PipeFactory.WaitUntil(() => fake.TokenCancelledCallbackFired, 2000), "Operation token cancelled");

                    fake.ReleaseUninterruptibleStep();
                    Check(Net48PipeFactory.WaitUntil(() => controller.Session.PostLossActionSuppressedCount >= 1, 5000),
                        "Post-step actions suppressed after uninterruptible step");
                    CheckEq(1, fake.GetStatusCallCount, "ExecutionCount still 1 — no auto-retry after step release");

                    // Recover through a NEW external Bridge process and new HostSessionId.
                    // Close old T1 server handle first so pipe instance name is released.
                    if (hostPeer1 != null) { hostPeer1.Dispose(); hostPeer1 = null; }
                    try { t1Server1.Dispose(); } catch { }

                    NamedPipeServerStream t1Server2 = null;
                    for (int attempt = 0; attempt < 30; attempt++)
                    {
                        try { t1Server2 = Net48PipeFactory.CreateServer(t1Pipe); break; }
                        catch (IOException) { Thread.Sleep(100); }
                    }
                    Check(t1Server2 != null, "Re-created T1 pipe server instance for new session");
                    try
                    {
                        bridge2 = LaunchExternalBridge(bridgeExe, t1Pipe, addinPipe);
                        hostPeer2 = HostSideE2EPeer.AcceptAsT1Server(t1Pipe, t1Server2, 15000);
                        Check(hostPeer2.DoHostHandshakeToAuthResult(aid, secret, null, out string h2error), "Session 2 handshake via new Bridge: " + h2error);
                        Check(hostPeer2.CompleteRegistration(aid, NewLowerGuid(), out string r2error) != null, "Session 2 registration via new Bridge: " + r2error);
                        Check(Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateReady, 10000), "AddIn reached new Ready via new Bridge");

                        Check(controller.CurrentHostSessionId != oldHostSession && controller.CurrentHostSessionId == hostPeer2.HostSessionId,
                            "Recovery produced new HostSessionId (old session not reused)");
                        CheckEq(2, fake.StateSyncCallCount, "Source state sync ran once more before new Ready");
                        Thread.Sleep(300);
                        CheckEq(1, fake.GetStatusCallCount, "Old interrupted command NEVER replayed on new session");
                    }
                    finally
                    {
                        if (hostPeer2 != null) { hostPeer2.Dispose(); hostPeer2 = null; }
                        StopTrackedProcessOnly(bridge2);
                        try { t1Server2.Dispose(); } catch { }
                    }
                }
                finally
                {
                    fake.ReleaseUninterruptibleStep();
                    if (hostPeer1 != null) hostPeer1.Dispose();
                    StopTrackedProcessOnly(bridge1);
                    try { t1Server1.Dispose(); } catch { }
                    StopControllerBounded(controller);
                }
            });
        }

        private static void peerSendStatus(HostSideE2EPeer peer, string requestId)
        {
            peer.SendProtectedDto(PilMessageTypes.PilGetCadStatus, requestId,
                new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true });
        }

        // ---------------- Group 7: side effects ----------------

        private static void TestG6SideEffectsGroup()
        {
            RunTest("J. Zero side effects: registry keys identical, CLSID unregistered, SLDWORKS PIDs unchanged, RegAsm never ran, user SQLite metadata untouched, no leaked Bridge PIDs", () =>
            {
                string[] regAfter = ReadAddInsRegistryKeyNamesReadOnly();
                Check(_regAddInsBefore.SequenceEqual(regAfter), "HKLM\\SOFTWARE\\SolidWorks\\AddIns key list identical before/after tests (" + regAfter.Length + " keys)");
                CheckEq(_regClsidExistsBefore, RegistryKeyExistsReadOnly(@"SOFTWARE\Classes\CLSID\{" + ApprovedClsid + "}"), "Approved CLSID still not registered in HKLM Classes\\CLSID");

                int[] sldAfter = GetProcessIdsSafe("SLDWORKS");
                Check(_sldworksPidsBefore.SequenceEqual(sldAfter),
                    "SLDWORKS process PIDs unchanged (never launched/closed/connected to; before=" + string.Join(",", _sldworksPidsBefore) + ", after=" + string.Join(",", sldAfter) + ")");

                int[] regAsmAfter = GetProcessIdsSafe("RegAsm");
                Check(regAsmAfter.Length == 0, "RegAsm.exe process count is 0");

                string dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot", "solidpilot.db");
                var fi = new FileInfo(dbPath);
                CheckEq(_userDbExistsBefore, fi.Exists, "User SQLite existence flag unchanged");
                if (fi.Exists)
                {
                    CheckEq(_userDbLengthBefore, fi.Length, "User SQLite length unchanged (metadata only)");
                    CheckEq(_userDbWriteUtcBefore, fi.LastWriteTimeUtc, "User SQLite LastWriteTimeUtc unchanged (metadata only)");
                }

                int stillRunning = 0;
                List<int> leaked = new List<int>();
                lock (TrackedPidGate)
                {
                    foreach (int pid in TrackedBridgePids.Distinct())
                        if (!IsPidExited(pid)) { stillRunning++; leaked.Add(pid); }
                }
                CheckEq(0, stillRunning, "Zero leaked external Bridge PIDs from tests (leaked: " + string.Join(",", leaked) + ")");

                Assembly runnerAsm = typeof(Program).Assembly;
                string[] runnerRefs = runnerAsm.GetReferencedAssemblies().Select(r => r.Name).ToArray();
                Check(!runnerRefs.Contains("Microsoft.Data.Sqlite") && !runnerRefs.Contains("SolidPilot.ApplicationHost"),
                    "net48 test runner assembly itself has NO references to Microsoft.Data.Sqlite or ApplicationHost");
            });
        }
    }
}
