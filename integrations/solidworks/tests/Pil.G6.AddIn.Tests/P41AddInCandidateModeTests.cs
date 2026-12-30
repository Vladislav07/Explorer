using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        private static string P41AddInCandPipe()
        {
            string n = PairingCandidatePipeNames.TestPrefix + Guid.NewGuid().ToString("N");
            PairingCandidatePipeNames.ValidatePipeName(n);
            return n;
        }

        private static async Task<PilProvisioningEnvelope> P41ReadProvHelloSkippingCandidateHeartbeatAsync(Stream stream, CancellationToken ct)
        {
            for (int i = 0; i < 12; i++)
            {
                byte[] raw = await IpcFraming.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (raw == null) return null;
                try
                {
                    return PilProvisioningCodec.Decode(raw);
                }
                catch (InvalidDataException)
                {
                    try
                    {
                        PairingCandidateEnvelope cand = PairingCandidateCodec.Decode(raw);
                        if (cand.Kind == PairingCandidateMessageKinds.CandidateHeartbeat) continue;
                    }
                    catch (InvalidDataException) { }
                    throw new InvalidDataException("Unexpected non-provisioning frame during candidate handoff");
                }
            }
            throw new InvalidDataException("Too many heartbeats while waiting for ClientHello");
        }

        private static void TestP41AddInCandidateModeGroup()
        {
            RunTest("P4.1-9.01 Candidate mode does NOT run when secret already exists in store or store is null", () =>
            {
                string nonExistentPipe = P41AddInCandPipe(); // server never created: any connect attempt would fail/timeout
                string aid = NewLowerGuid();
                var store = new AddInFakeSecretStore();
                byte[] existing = RandomSecret32Bytes();
                store.SaveSecretAsync(aid, existing, CancellationToken.None).GetAwaiter().GetResult();
                int savesBefore = store.SaveCalls;

                var ctrl = new AddInRuntimeController(NewTestPipe("AddIn"), aid, null);
                ctrl.UseSecretStore(store);
                try
                {
                    var opts = new AddInCandidateOptions { CandidatePipeName = nonExistentPipe, MaxConnectAttempts = 5, ConnectTimeout = TimeSpan.FromMilliseconds(300), RetryDelay = TimeSpan.FromMilliseconds(100) };
                    AddInCandidateResult res = ctrl.StartCandidateMode(opts, CancellationToken.None).GetAwaiter().GetResult();
                    Check(!res.Success && res.StopReason == "SecretAlreadyPresent", "Candidate mode refused to run when store already has secret (got " + res.StopReason + ")");
                    Check(res.AttemptsMade == 0, "Zero pipe connection attempts when secret already exists");
                    Check(store.SaveCalls == savesBefore, "No extra secret writes when candidate mode skipped");
                    Check(!ctrl.IsCandidateModeRunning, "CandidateModeRunning false after skip");
                }
                finally
                {
                    ctrl.Stop();
                }

                // Also when session already holds an active secret in memory:
                var ctrlSessionHas = new AddInRuntimeController(NewTestPipe("AddIn"), aid, existing);
                ctrlSessionHas.UseSecretStore(new AddInFakeSecretStore());
                AddInCandidateResult res2 = ctrlSessionHas.StartCandidateMode(new AddInCandidateOptions { CandidatePipeName = nonExistentPipe }).GetAwaiter().GetResult();
                Check(!res2.Success && res2.StopReason == "SecretAlreadyPresent" && res2.AttemptsMade == 0, "Candidate mode skipped when session already holds active secret");
                ctrlSessionHas.Stop();

                // Null store -> StorageUnavailable Fail-Closed, never attempts connection:
                var ctrlNoStore = new AddInRuntimeController(NewTestPipe("AddIn"), NewLowerGuid(), null);
                AddInCandidateResult res3 = ctrlNoStore.StartCandidateMode(new AddInCandidateOptions { CandidatePipeName = nonExistentPipe }).GetAwaiter().GetResult();
                Check(!res3.Success && res3.LastErrorCode == "StorageUnavailable", "Null secret store fails closed StorageUnavailable");
                ctrlNoStore.Stop();
            });

            RunTest("P4.1-9.02 Bounded candidate retry loop stops on MaxAttemptsReached and never blocks main STA thread", () =>
            {
                string nonExistentPipe = P41AddInCandPipe();
                string aid = NewLowerGuid();
                var store = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aid, store, new FakeCadStatusSource());
                try
                {
                    var opts = new AddInCandidateOptions
                    {
                        CandidatePipeName = nonExistentPipe,
                        MaxConnectAttempts = 4,
                        MaxWindowDuration = TimeSpan.FromSeconds(20),
                        ConnectTimeout = TimeSpan.FromMilliseconds(250),
                        RetryDelay = TimeSpan.FromMilliseconds(500),
                        HeartbeatInterval = TimeSpan.FromMilliseconds(100)
                    };
                    Task<AddInCandidateResult> task = controller.StartCandidateMode(opts, CancellationToken.None);
                    Check(controller.IsCandidateModeRunning || task.IsCompleted, "Candidate task started");

                    // While background loop is still retrying, main STA must respond immediately (< 2 s):
                    Stopwatch swSta = Stopwatch.StartNew();
                    int staAnswer = RunOnMainSta(() => 42, timeoutMs: 2000);
                    swSta.Stop();
                    Check(staAnswer == 42 && swSta.ElapsedMilliseconds < 2000, "Main STA thread remained responsive during background candidate retries");

                    var sw = Stopwatch.StartNew();
                    AddInCandidateResult res = task.GetAwaiter().GetResult();
                    sw.Stop();
                    Check(!res.Success && res.StopReason == "MaxAttemptsReached", "Candidate mode stopped on bounded MaxAttemptsReached (got " + res.StopReason + ")");
                    Check(res.AttemptsMade == 4, "Exactly MaxConnectAttempts=4 attempts made (attempts=" + res.AttemptsMade + ")");
                    Check(sw.ElapsedMilliseconds < 8000, "Bounded retry loop completed well within bound (" + sw.ElapsedMilliseconds + " ms)");
                    Check(!controller.IsCandidateModeRunning, "IsCandidateModeRunning false after bounded loop finished");
                    Check(store.SaveCalls == 0, "Candidate retries never write anything to secret store");
                }
                finally
                {
                    StopControllerBounded(controller);
                }
            });

            RunTest("P4.1-9.03 Full net48 candidate flow: heartbeat -> CandidateApproved -> provisioning -> stops mode -> D.1.6 Ready", () =>
            {
                string candPipe = P41AddInCandPipe();
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                var fake = new FakeCadStatusSource();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aid, addInStore, fake);
                HostSideE2EPeer peer = null;

                TaskCompletionSource<bool> sawHeartbeat = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<string> serverTask = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                    using (NamedPipeServerStream server = Net48PipeFactory.CreateServer(candPipe))
                    {
                        await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                        PairingCandidateEnvelope hello = await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        if (hello == null || hello.Kind != PairingCandidateMessageKinds.CandidateHello) return "BadCandidateHello";
                        if (hello.AdapterId != controller.Session.AdapterId || hello.AdapterInstanceId != controller.Session.AdapterInstanceId) return "HelloIdMismatch";

                        // Observe at least one liveness heartbeat on the held connection before approval.
                        using (var hbCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                        {
                            hbCts.CancelAfter(TimeSpan.FromSeconds(4));
                            PairingCandidateEnvelope hb = await PairingCandidateCodec.ReadAsync(server, hbCts.Token).ConfigureAwait(false);
                            if (hb == null || hb.Kind != PairingCandidateMessageKinds.CandidateHeartbeat) return "NoHeartbeatObserved";
                            sawHeartbeat.TrySetResult(true);
                        }

                        // Send explicit Host approval on the held socket:
                        await PairingCandidateCodec.WriteAsync(server, new PairingCandidateEnvelope
                        {
                            Version = PairingCandidateCodec.ProtocolVersion,
                            Kind = PairingCandidateMessageKinds.CandidateApproved,
                            AdapterId = hello.AdapterId,
                            AdapterInstanceId = hello.AdapterInstanceId
                        }, cts.Token).ConfigureAwait(false);

                        // Existing provisioning protocol on SAME open stream:
                        PilProvisioningEnvelope chReq = await P41ReadProvHelloSkippingCandidateHeartbeatAsync(server, cts.Token).ConfigureAwait(false);
                        if (chReq == null || chReq.MessageKind != PilProvisioningMessageKinds.ClientHello) return "NoProvClientHello";
                        if (chReq.AdapterId != hello.AdapterId || chReq.AdapterInstanceId != hello.AdapterInstanceId) return "ProvClientIdsMismatch";

                        string grant = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                        string nonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.ServerChallenge,
                            SessionId = chReq.SessionId, AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId,
                            GrantToken = grant, ServerNonce = nonce
                        }, cts.Token).ConfigureAwait(false);

                        PilProvisioningEnvelope cg = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        if (cg == null || cg.MessageKind != PilProvisioningMessageKinds.ClientGrant || cg.GrantToken != grant || cg.ServerNonce != nonce)
                            return "BadClientGrant";

                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret,
                            SessionId = chReq.SessionId, AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId,
                            SecretB64Url = PilCryptoPrimitives.EncodeBase64Url(secret32)
                        }, cts.Token).ConfigureAwait(false);

                        PilProvisioningEnvelope ack = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        if (ack == null || ack.MessageKind != PilProvisioningMessageKinds.ClientSecretAck || !ack.Saved
                            || ack.SecretSha256B64Url != PilProvisioningCodec.ComputeSha256B64Url(secret32))
                            return "BadSecretAck";

                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.Complete,
                            SessionId = chReq.SessionId, AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId,
                            Status = PilProvisioningMessageKinds.StatusPaired
                        }, cts.Token).ConfigureAwait(false);
                        await Task.Delay(100).ConfigureAwait(false);
                        return "OK";
                    }
                });

                try
                {
                    var opts = new AddInCandidateOptions
                    {
                        CandidatePipeName = candPipe,
                        MaxConnectAttempts = 5,
                        MaxWindowDuration = TimeSpan.FromSeconds(20),
                        ConnectTimeout = TimeSpan.FromSeconds(2),
                        RetryDelay = TimeSpan.FromMilliseconds(150),
                        HeartbeatInterval = TimeSpan.FromMilliseconds(100),
                        ExchangeTimeout = TimeSpan.FromSeconds(12)
                    };
                    Task<AddInCandidateResult> modeTask = controller.StartCandidateMode(opts, CancellationToken.None);
                    AddInCandidateResult res = modeTask.GetAwaiter().GetResult();
                    Check(sawHeartbeat.Task.IsCompleted, "Candidate heartbeats flowed on held pipe before user approval");
                    Check(serverTask.GetAwaiter().GetResult() == "OK", "Fake Host candidate+provisioning server exchange succeeded");
                    Check(res.Success && res.StopReason == "Provisioned", "Candidate mode completed provisioning (StopReason=" + res.StopReason + ")");
                    Check(!controller.IsCandidateModeRunning && modeTask.IsCompleted, "Candidate mode stopped permanently after successful provisioning");
                    Check(controller.Session.HasActiveSecret && addInStore.Count == 1, "Provisioned secret stored and active in session");
                    byte[] stored = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                    Check(stored != null && PilCryptoPrimitives.FixedTimeEquals(secret32, stored), "Stored secret equals provisioned AdapterSecret");

                    // Still NOT Ready immediately after provisioning:
                    Check(!controller.CanAcceptOperations && controller.State != AddInSessionState.StateReady, "AddIn NOT Ready right after candidate provisioning");

                    // Existing D.1.6 handshake unchanged -> Ready:
                    string err;
                    peer = DirectHandshakeToReady(controller, secret32, out err);
                    Check(peer != null && controller.State == AddInSessionState.StateReady && controller.CanAcceptOperations,
                        "AddIn reached Ready via unchanged D.1.6 handshake after candidate provisioning: " + err);
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("P4.1-9.04 Candidate mode Fail-Closed on mismatched CandidateApproved IDs and on Abort before Complete", () =>
            {
                // Subcase A: Host sends CandidateApproved for a DIFFERENT AdapterInstanceId -> AddIn refuses to enter provisioning, writes no secret.
                string pipeA = P41AddInCandPipe();
                string aidA = NewLowerGuid();
                var storeA = new AddInFakeSecretStore();
                AddInRuntimeController controllerA = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aidA, storeA, new FakeCadStatusSource());
                Task<string> serverA = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                    using (NamedPipeServerStream server = Net48PipeFactory.CreateServer(pipeA))
                    {
                        // Serve 2 candidate attempts (MaxConnectAttempts = 2):
                        for (int attempt = 0; attempt < 2; attempt++)
                        {
                            await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                            PairingCandidateEnvelope hello = await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                            if (hello == null) return "EOFOnHello" + attempt;
                            await PairingCandidateCodec.WriteAsync(server, new PairingCandidateEnvelope
                            {
                                Version = 1, Kind = PairingCandidateMessageKinds.CandidateApproved,
                                AdapterId = hello.AdapterId, AdapterInstanceId = NewLowerGuid() // WRONG instance ID
                            }, cts.Token).ConfigureAwait(false);

                            // Verify client does NOT send ProvisionClientHello:
                            bool gotProvHello = false;
                            using (var rcts = new CancellationTokenSource(500))
                            {
                                try
                                {
                                    byte[] raw = await IpcFraming.ReadFrameAsync(server, rcts.Token).ConfigureAwait(false);
                                    if (raw != null)
                                    {
                                        try
                                        {
                                            var prov = PilProvisioningCodec.Decode(raw);
                                            if (prov.MessageKind == PilProvisioningMessageKinds.ClientHello) gotProvHello = true;
                                        }
                                        catch (InvalidDataException) { }
                                    }
                                }
                                catch { }
                            }
                            if (gotProvHello) return "ProvisioningStartedOnMismatchedApproval";
                            server.Disconnect();
                        }
                        return "OK";
                    }
                });
                try
                {
                    AddInCandidateResult res = controllerA.StartCandidateMode(new AddInCandidateOptions
                    {
                        CandidatePipeName = pipeA, MaxConnectAttempts = 2, MaxWindowDuration = TimeSpan.FromSeconds(15),
                        ConnectTimeout = TimeSpan.FromSeconds(2), RetryDelay = TimeSpan.FromMilliseconds(100), HeartbeatInterval = TimeSpan.FromMilliseconds(100)
                    }, CancellationToken.None).GetAwaiter().GetResult();
                    Check(serverA.GetAwaiter().GetResult() == "OK", "Server verified AddIn never sent ClientHello on wrong approval instance ID");
                    Check(!res.Success && res.AttemptsMade == 2 && res.LastErrorCode == "AdapterInstanceMismatch", "Candidate mode failed closed with AdapterInstanceMismatch (" + res.LastErrorCode + ")");
                    Check(storeA.SaveCalls == 0 && storeA.Count == 0 && !controllerA.Session.HasActiveSecret, "Zero secret writes or activation on mismatched approval");
                }
                finally
                {
                    StopControllerBounded(controllerA);
                }

                // Subcase B: Host delivers secret then sends Abort instead of Complete(Paired) -> partial local secret cleaned, never activated.
                string pipeB = P41AddInCandPipe();
                string aidB = NewLowerGuid();
                byte[] secretB = RandomSecret32Bytes();
                var storeB = new AddInFakeSecretStore();
                AddInRuntimeController controllerB = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aidB, storeB, new FakeCadStatusSource());
                Task<string> serverB = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                    using (NamedPipeServerStream server = Net48PipeFactory.CreateServer(pipeB))
                    {
                        await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                        PairingCandidateEnvelope hello = await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        await PairingCandidateCodec.WriteAsync(server, new PairingCandidateEnvelope
                        {
                            Version = 1, Kind = PairingCandidateMessageKinds.CandidateApproved,
                            AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId
                        }, cts.Token).ConfigureAwait(false);

                        PilProvisioningEnvelope ch = await P41ReadProvHelloSkippingCandidateHeartbeatAsync(server, cts.Token).ConfigureAwait(false);
                        string sid = ch.SessionId;
                        string grant = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                        string nonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.ServerChallenge, SessionId = sid,
                            AdapterId = aidB, AdapterInstanceId = hello.AdapterInstanceId, GrantToken = grant, ServerNonce = nonce
                        }, cts.Token).ConfigureAwait(false);
                        await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false); // ClientGrant
                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret, SessionId = sid,
                            AdapterId = aidB, AdapterInstanceId = hello.AdapterInstanceId,
                            SecretB64Url = PilCryptoPrimitives.EncodeBase64Url(secretB)
                        }, cts.Token).ConfigureAwait(false);
                        PilProvisioningEnvelope ack = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        if (ack == null || !ack.Saved) return "ExpectedSavedAckBeforeAbort";

                        await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                        {
                            Version = 1, MessageKind = PilProvisioningMessageKinds.Abort, SessionId = sid,
                            AdapterId = aidB, AdapterInstanceId = hello.AdapterInstanceId, Status = "PairingConsentDenied"
                        }, cts.Token).ConfigureAwait(false);
                        await Task.Delay(200).ConfigureAwait(false);
                        return "OK";
                    }
                });
                try
                {
                    AddInCandidateResult resB = controllerB.StartCandidateMode(new AddInCandidateOptions
                    {
                        CandidatePipeName = pipeB, MaxConnectAttempts = 1, MaxWindowDuration = TimeSpan.FromSeconds(10),
                        ConnectTimeout = TimeSpan.FromSeconds(2), RetryDelay = TimeSpan.FromMilliseconds(100),
                        HeartbeatInterval = TimeSpan.FromMilliseconds(100), ExchangeTimeout = TimeSpan.FromSeconds(8)
                    }, CancellationToken.None).GetAwaiter().GetResult();
                    Check(serverB.GetAwaiter().GetResult() == "OK", "Server delivered secret then sent Abort before Complete");
                    Check(!resB.Success, "Candidate mode did not report success on server Abort");
                    Check(storeB.Count == 0, "Partially saved AddIn secret cleaned from store on Abort (count=" + storeB.Count + ")");
                    Check(!controllerB.Session.HasActiveSecret, "Secret never activated in session without Complete(Paired)");
                    Check(controllerB.State != AddInSessionState.StateReady, "Session not Ready on aborted pairing");
                }
                finally
                {
                    StopControllerBounded(controllerB);
                }
            });

            RunTest("P4.1-9.05 Controller.Stop() cancels idle open candidate connection promptly (bounded < 3 s)", () =>
            {
                string candPipe = P41AddInCandPipe();
                string aid = NewLowerGuid();
                var store = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aid, store, new FakeCadStatusSource());
                TaskCompletionSource<bool> gotHello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task serverTask = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    using (NamedPipeServerStream server = Net48PipeFactory.CreateServer(candPipe))
                    {
                        try
                        {
                            await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                            await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                            gotHello.TrySetResult(true);
                            // Hold connection open until client closes it (Stop()):
                            while (!cts.IsCancellationRequested)
                            {
                                PairingCandidateEnvelope f = await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                                if (f == null) break;
                            }
                        }
                        catch { gotHello.TrySetResult(true); }
                    }
                });

                try
                {
                    Task<AddInCandidateResult> modeTask = controller.StartCandidateMode(new AddInCandidateOptions
                    {
                        CandidatePipeName = candPipe, MaxConnectAttempts = 100, MaxWindowDuration = TimeSpan.FromMinutes(2),
                        ConnectTimeout = TimeSpan.FromSeconds(3), RetryDelay = TimeSpan.FromSeconds(2), HeartbeatInterval = TimeSpan.FromMilliseconds(100)
                    }, CancellationToken.None);
                    Check(gotHello.Task.GetAwaiter().GetResult(), "Candidate connected and server received CandidateHello");
                    Check(controller.IsCandidateModeRunning, "Candidate mode active before Stop()");

                    var sw = Stopwatch.StartNew();
                    controller.Stop();
                    bool finished = modeTask.Wait(TimeSpan.FromSeconds(3000));
                    sw.Stop();
                    Check(finished, "Candidate mode task finished within 3 s after controller.Stop()");
                    Check(!modeTask.Result.Success, "Stopped candidate mode returns Success=false (Fail-Closed)");
                    Check(sw.ElapsedMilliseconds < 3000, "controller.Stop() plus candidate teardown bounded (" + sw.ElapsedMilliseconds + " ms)");
                    Check(store.SaveCalls == 0, "Stop() before approval wrote zero secrets");
                }
                finally
                {
                    StopControllerBounded(controller);
                    try { serverTask.Wait(3000); } catch { }
                }
            });
        }

    }
}
