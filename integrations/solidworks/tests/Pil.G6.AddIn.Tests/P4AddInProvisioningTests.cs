using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        private sealed class AddInFakeSecretStore : ISecretStore32
        {
            private readonly object _gate = new object();
            private byte[] _blob;
            public bool FailSave = false;
            public bool CorruptReadBack = false;
            public bool FailDelete = false;
            public int SaveCalls;
            public int DeleteCalls;

            public int Count { get { lock (_gate) return _blob != null ? 1 : 0; } }

            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    if (_blob == null) return Task.FromResult<byte[]>(null);
                    byte[] c = (byte[])_blob.Clone();
                    if (CorruptReadBack && c.Length > 0) c[0] ^= 0x55;
                    return Task.FromResult(c);
                }
            }

            public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    SaveCalls++;
                    if (FailSave) return Task.FromResult(false);
                    _blob = (byte[])secret32.Clone();
                    return Task.FromResult(true);
                }
            }

            public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    DeleteCalls++;
                    if (FailDelete) return Task.FromResult(false);
                    _blob = null;
                    return Task.FromResult(true);
                }
            }
        }

        private sealed class AddInFakeCredentialBackend : ICredentialBackend
        {
            public readonly Dictionary<string, byte[]> Entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            public bool FailWrite = false;
            public bool FailDelete = false;

            public byte[] ReadCredentialBlob(string targetName)
            {
                byte[] b;
                return Entries.TryGetValue(targetName, out b) ? (byte[])b.Clone() : null;
            }

            public bool WriteCredentialBlob(string targetName, byte[] secret32, string userName)
            {
                if (FailWrite) return false;
                Entries[targetName] = (byte[])secret32.Clone();
                return true;
            }

            public bool DeleteCredentialBlob(string targetName)
            {
                if (FailDelete) return false;
                Entries.Remove(targetName);
                return true;
            }
        }

        private sealed class FakeProvServerHandle
        {
            public volatile bool AckSaved;
            public volatile bool CompletedSent;
            public string AbortCodeAfterGrant;
            public bool SendWrongInstanceInChallenge;
            public Task<string> Completion;
        }

        private static FakeProvServerHandle StartFakeHostProvServer(string pipeName, byte[] secretToSend)
        {
            var handle = new FakeProvServerHandle();
            handle.Completion = Task.Run(async () =>
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    NamedPipeServerStream server = Net48PipeFactory.CreateServer(pipeName);
                    using (server)
                    using (cts.Token.Register(delegate { try { server.Dispose(); } catch { } }))
                    {
                        try
                        {
                            await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                            string grant = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                            string nonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();

                            PilProvisioningEnvelope hello = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                            if (hello == null) return "EOFBeforeHello";

                            string sid = hello.SessionId;
                            string serverInstance = handle.SendWrongInstanceInChallenge ? NewLowerGuid() : hello.AdapterInstanceId;

                            await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.ServerChallenge, SessionId = sid,
                                AdapterId = hello.AdapterId, AdapterInstanceId = serverInstance, GrantToken = grant, ServerNonce = nonce
                            }, cts.Token).ConfigureAwait(false);

                            if (handle.SendWrongInstanceInChallenge)
                            {
                                // Client will abort with AdapterInstanceMismatch; just observe until EOF or timeout briefly
                                return "SentWrongInstance";
                            }

                            PilProvisioningEnvelope cg = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                            if (cg == null || !string.Equals(cg.GrantToken, grant, StringComparison.Ordinal))
                            {
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.Abort, SessionId = sid,
                                    AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId, Status = PilErrorCodes.PairingGrantInvalid
                                }, cts.Token).ConfigureAwait(false);
                                return "BadGrantFromClient";
                            }

                            if (!string.IsNullOrEmpty(handle.AbortCodeAfterGrant))
                            {
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.Abort, SessionId = sid,
                                    AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId, Status = handle.AbortCodeAfterGrant
                                }, cts.Token).ConfigureAwait(false);
                                await Task.Delay(150, cts.Token).ConfigureAwait(false);
                                return handle.AbortCodeAfterGrant;
                            }

                            await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret, SessionId = sid,
                                AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId,
                                SecretB64Url = PilCryptoPrimitives.EncodeBase64Url(secretToSend)
                            }, cts.Token).ConfigureAwait(false);

                            PilProvisioningEnvelope ack = await PilProvisioningCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                            if (ack != null && ack.Saved)
                            {
                                handle.AckSaved = true;
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.Complete, SessionId = sid,
                                    AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId, Status = PilProvisioningMessageKinds.StatusPaired
                                }, cts.Token).ConfigureAwait(false);
                                handle.CompletedSent = true;
                                await Task.Delay(120, cts.Token).ConfigureAwait(false);
                                return "Completed";
                            }

                            await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.Abort, SessionId = sid,
                                AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId, Status = "StorageUnavailable"
                            }, cts.Token).ConfigureAwait(false);
                            await Task.Delay(120, cts.Token).ConfigureAwait(false);
                            return "ClientAckedUnsaved";
                        }
                        catch (OperationCanceledException) { return "Timeout"; }
                        catch (Exception ex) { return "ServerEx:" + ex.GetType().Name; }
                    }
                }
            });
            return handle;
        }

        private static AddInRuntimeController StartUnprovisionedControllerWithStore(string pipe, string aid, ISecretStore32 store, FakeCadStatusSource fake)
        {
            return RunOnMainSta(() =>
            {
                fake.ExpectedStaThreadId = _mainStaThreadId;
                var ctrl = new AddInRuntimeController(pipe, aid, null); // secret initially NULL — must not pair/handshake until provisioned
                ctrl.UseSecretStore(store);
                if (!ctrl.StartOnCurrentStaThread(fake)) throw new InvalidOperationException("StartOnCurrentStaThread failed");
                return ctrl;
            });
        }

        private static byte[] RandomSecret32Bytes()
        {
            byte[] b = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        private static void TestP4AddInProvisioningGroup()
        {
            RunTest("P4-8.01 AddInCredentialSecretStore production class uses SEPARATE CM record from Host and works over fake backend (no real CM)", () =>
            {
                var backend = new AddInFakeCredentialBackend();
                var store = new AddInCredentialSecretStore(backend);
                string aid = NewLowerGuid();
                byte[] s32 = RandomSecret32Bytes();

                Check(store.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "No secret initially");
                Check(store.SaveSecretAsync(aid, s32, CancellationToken.None).GetAwaiter().GetResult(), "Save ok on fake backend");
                string addInTarget = CredentialManagerTargetNames.BuildAddInTarget(aid);
                string hostTarget = CredentialManagerTargetNames.BuildHostTarget(aid);
                Check(addInTarget != hostTarget && addInTarget.StartsWith(CredentialManagerTargetNames.AddInPrefix, StringComparison.Ordinal), "AddIn target differs from Host target");
                Check(backend.Entries.ContainsKey(addInTarget) && !backend.Entries.ContainsKey(hostTarget), "Stored only under AddIn CM target");
                Check(!addInTarget.Contains("Kimi") && !hostTarget.Contains("Kimi"), "Never touches Kimi credential target");

                byte[] read = store.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                Check(read != null && PilCryptoPrimitives.FixedTimeEquals(s32, read), "Read-back matches stored 32 bytes");

                backend.FailDelete = true;
                Check(!store.DeleteSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult(), "Backend delete failure returns false (no throw)");
                backend.FailDelete = false;
                Check(store.DeleteSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult(), "Delete ok when backend healthy");
            });

            RunTest("P4-8.02 Full net48 AddIn provisioning over real Named Pipe -> session NOT Ready until subsequent D.1.6 E2E handshake -> Ready", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var fake = new FakeCadStatusSource();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, fake);
                HostSideE2EPeer peer = null;
                try
                {
                    // Before provisioning: handshake with some secret fails (no secret provisioned in AddIn store/session)
                    string provPipe = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle server = StartFakeHostProvServer(provPipe, secret32);

                    ProvisioningClientResult result = controller.ProvisionSecretAsync(provPipe, CancellationToken.None).GetAwaiter().GetResult();
                    Check(result.Success, "AddIn provisioning client succeeded: " + result.ErrorCode);
                    Check(server.Completion.GetAwaiter().GetResult() == "Completed" && server.AckSaved, "Host provisioning peer completed after verified ack");

                    Check(addInStore.Count == 1, "AddIn secret saved in AddIn store");
                    byte[] stored = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                    Check(PilCryptoPrimitives.FixedTimeEquals(secret32, stored), "AddIn stored copy equals provisioned AdapterSecret");
                    Check(controller.Session.HasActiveSecret, "Session has active secret loaded after provisioning commit");

                    // Provisioning ALONE never marks Ready
                    Check(!controller.CanAcceptOperations && controller.State != AddInSessionState.StateReady, "AddIn is NOT Ready immediately after provisioning (state=" + controller.State + ")");
                    Check(!controller.Session.HasSessionKeys && !controller.IsAuthenticated, "No session keys or Authenticated before D.1.6 handshake");

                    // Now existing D.1.6 E2E handshake over T2 -> Ready
                    string err;
                    peer = DirectHandshakeToReady(controller, secret32, out err);
                    Check(peer != null && controller.State == AddInSessionState.StateReady && controller.CanAcceptOperations,
                        "AddIn reached Ready via real D.1.6 E2E handshake with provisioned secret: " + err);
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("P4-8.03 AddIn store read-back mismatch (corrupted CM write) cleans partial secret and leaves session Fail-Closed without secret", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore { CorruptReadBack = true };
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, new FakeCadStatusSource());
                try
                {
                    string provPipe = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle server = StartFakeHostProvServer(provPipe, secret32);

                    ProvisioningClientResult result = controller.ProvisionSecretAsync(provPipe, CancellationToken.None).GetAwaiter().GetResult();
                    Check(!result.Success && result.ErrorCode == "StorageUnavailable", "Corrupt read-back rejected with StorageUnavailable");
                    string srvOutcome = server.Completion.GetAwaiter().GetResult();
                    Check(srvOutcome == "ClientAckedUnsaved", "Server observed Saved=false ack from client (got " + srvOutcome + ")");
                    Check(addInStore.Count == 0, "Partially written secret cleaned from AddIn store");
                    Check(!controller.Session.HasActiveSecret, "Session secret never activated on failed save");
                    Check(controller.State != AddInSessionState.StateReady, "Session not Ready after failed provisioning");

                    // Handshake cannot reach Ready with the intended secret because store is empty and session has no active secret
                    string err;
                    HostSideE2EPeer p = DirectHandshakeToReady(controller, secret32, out err);
                    if (p != null) p.Dispose();
                    Check(p == null, "Unprovisioned/corrupted save cannot produce Ready session");
                }
                finally { StopControllerBounded(controller); }
            });

            RunTest("P4-8.04 Server rejects/expired PairingGrant with Abort(PairingGrantExpired) in local pipe -> client stores nothing and session unchanged", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, new FakeCadStatusSource());
                try
                {
                    string provPipe = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle server = StartFakeHostProvServer(provPipe, secret32);
                    server.AbortCodeAfterGrant = PilErrorCodes.PairingGrantExpired;

                    ProvisioningClientResult result = controller.ProvisionSecretAsync(provPipe, CancellationToken.None).GetAwaiter().GetResult();
                    Check(!result.Success && result.ErrorCode == PilErrorCodes.PairingGrantExpired, "Client surfaces PairingGrantExpired abort code");
                    Check(addInStore.Count == 0, "Zero secrets saved when server aborted before delivery");
                    Check(!controller.Session.HasActiveSecret, "Session secret untouched");
                }
                finally { StopControllerBounded(controller); }
            });

            RunTest("P4-8.05 Challenge identifiers mismatch in provisioning (AdapterInstanceId differs) rejected before secret save", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, new FakeCadStatusSource());
                try
                {
                    string provPipe = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle server = StartFakeHostProvServer(provPipe, secret32);
                    server.SendWrongInstanceInChallenge = true;

                    ProvisioningClientResult result = controller.ProvisionSecretAsync(provPipe, CancellationToken.None).GetAwaiter().GetResult();
                    Check(!result.Success && result.ErrorCode == "AdapterInstanceMismatch", "Mismatch on AdapterInstanceId in challenge rejected Fail-Closed");
                    Check(addInStore.Count == 0, "No secret stored on instance mismatch");
                    Check(!controller.Session.HasActiveSecret, "Session secret not activated");
                }
                finally { StopControllerBounded(controller); }
            });

            RunTest("P4-8.06 Re-pairing replaces session secret (old keys cleared), OLD secret fails handshake and NEW secret reaches Ready", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] s1 = RandomSecret32Bytes();
                byte[] s2 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, new FakeCadStatusSource());
                HostSideE2EPeer p1 = null;
                try
                {
                    string prov1 = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle srv1 = StartFakeHostProvServer(prov1, s1);
                    Check(controller.ProvisionSecretAsync(prov1, CancellationToken.None).GetAwaiter().GetResult().Success, "First provisioning ok");
                    srv1.Completion.GetAwaiter().GetResult();

                    string err;
                    p1 = DirectHandshakeToReady(controller, s1, out err);
                    Check(p1 != null && controller.State == AddInSessionState.StateReady, "Session Ready with secret S1: " + err);
                    p1.Dispose();
                    p1 = null;
                    Check(Net48PipeFactory.WaitUntil(() => controller.State != AddInSessionState.StateReady, 5000), "Session left Ready after peer close");

                    // Second provisioning (re-pairing with new AdapterSecret S2)
                    string prov2 = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    FakeProvServerHandle srv2 = StartFakeHostProvServer(prov2, s2);
                    ProvisioningClientResult r2 = controller.ProvisionSecretAsync(prov2, CancellationToken.None).GetAwaiter().GetResult();
                    Check(r2.Success, "Second provisioning ok: " + r2.ErrorCode);
                    Check(!controller.Session.HasSessionKeys && !controller.IsAuthenticated, "Old session keys/auth cleared on SetProvisionedSecret");

                    // OLD secret S1 must now fail AddIn's ServerProof verification (F-MIN-01 gate before ClientProof)
                    int proofSentBefore = controller.Session.AuthResponseSentCount;
                    HostSideE2EPeer oldPeer = HostSideE2EPeer.ConnectDirectT2(pipe, 8000);
                    bool oldOk;
                    try
                    {
                        oldPeer.SendBridgeT2Greeting(NewLowerGuid());
                        oldOk = oldPeer.DoHostHandshakeToAuthResult(aid, s1, null, out err);
                    }
                    catch { oldOk = false; }
                    finally { try { oldPeer.Dispose(); } catch { } }
                    Check(!oldOk, "Handshake with OLD secret S1 rejected after re-pairing to S2");
                    CheckEq(proofSentBefore, controller.Session.AuthResponseSentCount, "No PilAuthResponse computed/sent for old secret after re-pairing");

                    // NEW secret S2 reaches Ready via D.1.6 handshake
                    p1 = DirectHandshakeToReady(controller, s2, out err);
                    Check(p1 != null && controller.State == AddInSessionState.StateReady, "New secret S2 reaches Ready after re-pairing: " + err);
                }
                finally
                {
                    if (p1 != null) p1.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("P4-8.07 Local secret deletion failure on AddIn never throws and still clears session secret/state (cannot continue Ready)", () =>
            {
                string pipe = NewTestPipe("AddIn");
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(pipe, aid, addInStore, new FakeCadStatusSource());
                HostSideE2EPeer peer = null;
                try
                {
                    string prov = PilProvisioningPipeNames.BuildPipeName(NewLowerGuid());
                    StartFakeHostProvServer(prov, secret32);
                    Check(controller.ProvisionSecretAsync(prov, CancellationToken.None).GetAwaiter().GetResult().Success, "Provisioned ok");

                    string err;
                    peer = DirectHandshakeToReady(controller, secret32, out err);
                    Check(peer != null && controller.State == AddInSessionState.StateReady, "Ready before local delete: " + err);
                    peer.Dispose();
                    peer = null;
                    Net48PipeFactory.WaitUntil(() => controller.State != AddInSessionState.StateReady, 5000);

                    // Simulate CM delete failure on AddIn side
                    addInStore.FailDelete = true;
                    bool deleted = controller.DeleteLocalSecretAsync(CancellationToken.None).GetAwaiter().GetResult();
                    Check(!deleted, "Failed CM delete reported false without throwing");
                    Check(!controller.Session.HasActiveSecret && controller.State != AddInSessionState.StateReady,
                        "Session in-memory secret cleared and Ready impossible despite failed CM delete");
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });
        }
    }
}
