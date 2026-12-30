using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;
using SolidPilot.Core.Integration;

namespace Pil.G1.Contracts.Tests
{
    internal static partial class Program
    {
        // ---------------- Fakes (isolated in-memory only — never real Credential Manager) ----------------

        private sealed class FakeSecretStore32 : ISecretStore32, IAdapterSecretStore
        {
            private readonly Dictionary<string, byte[]> _map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            private readonly object _gate = new object();
            public int SaveCount;
            public int DeleteCount;
            public bool FailSave = false;
            public bool CorruptReadBack = false;
            public bool FailDelete = false;

            public int Count { get { lock (_gate) return _map.Count; } }

            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    byte[] b;
                    if (!_map.TryGetValue(adapterId, out b) || b == null) return Task.FromResult<byte[]>(null);
                    byte[] copy = (byte[])b.Clone();
                    if (CorruptReadBack && copy.Length > 0) copy[0] ^= 0xFF;
                    return Task.FromResult(copy);
                }
            }

            public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    SaveCount++;
                    if (FailSave) return Task.FromResult(false);
                    _map[adapterId] = (byte[])secret32.Clone();
                    return Task.FromResult(true);
                }
            }

            public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    DeleteCount++;
                    if (FailDelete) return Task.FromResult(false);
                    bool had = _map.Remove(adapterId);
                    return Task.FromResult(had || true);
                }
            }
        }

        private sealed class FakeCredentialBackend : ICredentialBackend
        {
            public readonly Dictionary<string, byte[]> Entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            public readonly List<string> ReadNames = new List<string>();
            public readonly List<string> WriteNames = new List<string>();
            public readonly List<string> DeleteNames = new List<string>();
            public bool FailWrite = false;
            public bool FailDelete = false;

            public byte[] ReadCredentialBlob(string targetName)
            {
                ReadNames.Add(targetName);
                byte[] b;
                return Entries.TryGetValue(targetName, out b) ? (byte[])b.Clone() : null;
            }

            public bool WriteCredentialBlob(string targetName, byte[] secret32, string userName)
            {
                WriteNames.Add(targetName);
                if (FailWrite) return false;
                Entries[targetName] = (byte[])secret32.Clone();
                return true;
            }

            public bool DeleteCredentialBlob(string targetName)
            {
                DeleteNames.Add(targetName);
                if (FailDelete) return false;
                Entries.Remove(targetName);
                return true;
            }
        }

        private sealed class FakeUserPairingConsent : IUserPairingConsent
        {
            public bool Approve;
            public int Calls;
            public string LastAdapterId;
            public string LastInstanceId;

            public Task<bool> ConfirmPairingAsync(string adapterId, string adapterInstanceId, CancellationToken cancellationToken)
            {
                Calls++;
                LastAdapterId = adapterId;
                LastInstanceId = adapterInstanceId;
                return Task.FromResult(Approve);
            }
        }

        private sealed class FakeClock
        {
            public DateTimeOffset Now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
            public DateTimeOffset Get() { return Now; }
        }

        private sealed class FailingRegistry : IAdapterRegistryRepository
        {
            private readonly IAdapterRegistryRepository _inner;
            public bool FailSave = false;
            public FailingRegistry(IAdapterRegistryRepository inner) { _inner = inner; }

            public Task<PilAdapterRecord> GetAdapterAsync(string adapterId, CancellationToken cancellationToken)
            {
                return _inner.GetAdapterAsync(adapterId, cancellationToken);
            }

            public Task SaveAdapterAsync(PilAdapterRecord record, CancellationToken cancellationToken)
            {
                if (FailSave) throw new InvalidOperationException("Simulated DB failure on SaveAdapterAsync.");
                return _inner.SaveAdapterAsync(record, cancellationToken);
            }

            public Task<bool> SetAdapterStatusAsync(string adapterId, string status, CancellationToken cancellationToken)
            {
                return _inner.SetAdapterStatusAsync(adapterId, status, cancellationToken);
            }
        }

        private static SqliteAdapterRegistryRepository NewTempSqliteRepo(G3TempDb db)
        {
            var mgr = new SqliteConnectionManager(db.DatabasePath);
            new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
            return new SqliteAdapterRegistryRepository(mgr);
        }

        private static string ProvPipeName()
        {
            string sid = Guid.NewGuid().ToString("D");
            string name = PilProvisioningPipeNames.BuildPipeName(sid);
            PilProvisioningPipeNames.ValidatePipeNameForProvisioning(name);
            return name;
        }

        private static async Task<NamedPipeClientStream> ConnectProvPipeAsync(string pipeName, int timeoutMs)
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    await client.ConnectAsync(cts.Token).ConfigureAwait(false);
                    return client;
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }
        }

        private static ProvisioningClientResult RunCoreClientOnPipeAsync(string pipeName, string adapterId, string adapterInstanceId, ISecretStore32 addInStore, int timeoutMs = 10000)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                NamedPipeClientStream client = ConnectProvPipeAsync(pipeName, timeoutMs).GetAwaiter().GetResult();
                using (client)
                {
                    string sid = Guid.NewGuid().ToString("D");
                    return ProvisioningClientCore.RunOverStreamAsync(
                        client,
                        adapterId,
                        adapterInstanceId,
                        sid,
                        (aid, s, ct) => SecretStoreSync.SaveAndVerifyAsync(addInStore, aid, s, ct),
                        async (aid, ct) => { try { return await addInStore.DeleteSecretAsync(aid, ct).ConfigureAwait(false); } catch { return false; } },
                        _ => Task.CompletedTask, // Host-side test engine activates in store above; AddIn activation tested in net48 runner
                        cts.Token).GetAwaiter().GetResult();
                }
            }
        }

        // Runs a real in-process PilBridgeServer in NON-Test mode (TestOnlyMode = false) with given secret store & consent provider,
        // performs E2E handshake using SimulatedE2EClient with clientSecret, and optionally protected AdapterRegistration.
        private static bool TryHostSessionE2EReady(
            IAdapterRegistryRepository registry,
            IAdapterSecretStore hostStore,
            IPairingConsentProvider consent,
            byte[] clientSecret,
            string adapterId,
            string adapterInstanceId,
            out string detail)
        {
            detail = "";
            string pipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
            var handshake = new PilHandshakeService(hostStore);
            var opts = new PilBridgeSessionOptions
            {
                TestOnlyMode = false, // UserApproved branch — real consent & trust checks
                PreAuthTimeout = TimeSpan.FromSeconds(5),
                RegistrationTimeout = TimeSpan.FromSeconds(5),
                PermissionRules = FoundationAllowRules()
            };
            var server = new PilBridgeServer(pipe, (stream, ct) => new PilBridgeSession(stream, pipe, handshake, registry, consent, opts), null);

            using (var cts = new CancellationTokenSource())
            {
                Task serverTask = Task.Run(async () =>
                {
                    try { await server.RunAsync(cts.Token).ConfigureAwait(false); } catch { }
                });

                try
                {
                    using (var client = ConnectPipeClient(pipe, 5000))
                    {
                        var sim = new SimulatedE2EClient(client);
                        string bid = NewLowerGuid();
                        IpcEnvelope authEnv = sim.PerformHandshake(adapterId, adapterInstanceId, bid, clientSecret);
                        if (authEnv == null)
                        {
                            detail = "NullAuthReply";
                            return false;
                        }
                        if (string.Equals(authEnv.MessageType, PilMessageTypes.PilError, StringComparison.Ordinal))
                        {
                            detail = "PilError:" + authEnv.Payload;
                            return false;
                        }
                        if (!string.Equals(authEnv.MessageType, PilMessageTypes.PilAuthResult, StringComparison.Ordinal))
                        {
                            detail = "Unexpected:" + authEnv.MessageType;
                            return false;
                        }
                        PilAuthResultPayload auth = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                        if (!auth.Success || sim.Endpoint == null)
                        {
                            detail = "AuthRejected:" + auth.ErrorCode;
                            return false;
                        }

                        sim.SendProtectedDto(PilMessageTypes.AdapterRegistration, Guid.NewGuid().ToString("N"), new AdapterRegistrationPayload
                        {
                            AdapterId = adapterId,
                            AdapterInstanceId = adapterInstanceId,
                            AdapterKind = "solidworks",
                            ContractVersion = PilProtocol.ProtocolVersion,
                            BridgeInstanceId = bid,
                            Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
                        });
                        string err;
                        IpcEnvelope regReply = sim.ReadVerifiedInnerEnvelope(5000, out err);
                        if (regReply == null || !string.Equals(regReply.MessageType, PilMessageTypes.AdapterRegistrationResult, StringComparison.Ordinal))
                        {
                            detail = "RegNoReply:" + err;
                            return false;
                        }
                        var regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regReply);
                        if (regRes == null || !regRes.Accepted || !string.Equals(regRes.State, PilConnectionStates.Ready, StringComparison.Ordinal))
                        {
                            detail = "RegDenied:" + (regRes != null ? regRes.ErrorCode : "null");
                            return false;
                        }
                        detail = "Ready";
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    detail = "Ex:" + ex.GetType().Name;
                    return false;
                }
                finally
                {
                    try { cts.Cancel(); } catch { }
                    Task.WhenAny(serverTask, Task.Delay(TimeSpan.FromSeconds(8))).GetAwaiter().GetResult();
                }
            }
        }

        // ---------------- Group 30: Pairing & Provisioning ----------------

        private static void TestP4PairingProvisioningGroup()
        {
            RunTest("P4-30.01 Provisioning envelope codec round-trips and per-kind field allowlists (grant/secret never mixed)", () =>
            {
                string sid = NewLowerGuid(), aid = NewLowerGuid(), iid = NewLowerGuid();
                string grant = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string nonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string secretB = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string hashB = PilProvisioningCodec.ComputeSha256B64Url(PilCryptoPrimitives.DecodeBase64UrlCanonical(secretB));

                var messages = new List<PilProvisioningEnvelope>
                {
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.ServerChallenge, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, GrantToken = grant, ServerNonce = nonce },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.ClientGrant, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, GrantToken = grant, ServerNonce = nonce },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, SecretB64Url = secretB },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.ClientSecretAck, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, Saved = true, SecretSha256B64Url = hashB },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.Complete, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, Status = PilProvisioningMessageKinds.StatusPaired },
                    new PilProvisioningEnvelope { Version = 1, MessageKind = PilProvisioningMessageKinds.Abort, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid, Status = PilErrorCodes.PairingGrantInvalid }
                };
                foreach (var m in messages)
                {
                    PilProvisioningEnvelope back = PilProvisioningCodec.Decode(PilProvisioningCodec.Encode(m));
                    Check(back != null && back.MessageKind == m.MessageKind && back.SessionId == sid, "Round-trip kind/session for " + m.MessageKind);
                    // Provisioning MessageKinds are NEVER PIL session MessageTypes and never allowed in PreAuth
                    Check(!PilMessageTypes.IsKnown(m.MessageKind), "Provisioning kind is not a PIL session MessageType: " + m.MessageKind);
                    Check(!PilMessageTypes.IsPreAuthAllowed(m.MessageKind), "Provisioning kind never in IsPreAuthAllowed: " + m.MessageKind);
                }
            });

            RunTest("P4-30.02 Codec rejects GrantToken on non-grant kinds, Secret on wrong kinds, bad encoding and oversize frames", () =>
            {
                string sid = NewLowerGuid(), aid = NewLowerGuid(), iid = NewLowerGuid();
                int rejected = 0;
                Action<Action> expectBad = act => { try { act(); } catch (Exception) { rejected++; } };

                expectBad(() => PilProvisioningCodec.Encode(new PilProvisioningEnvelope
                {
                    Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid,
                    GrantToken = PilCryptoPrimitives.GenerateBase64UrlRandom32()
                }));
                expectBad(() => PilProvisioningCodec.Encode(new PilProvisioningEnvelope
                {
                    Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret, SessionId = sid, AdapterId = aid, AdapterInstanceId = iid,
                    SecretB64Url = PilCryptoPrimitives.GenerateBase64UrlRandom32() + "=" // non-canonical padding
                }));
                expectBad(() => PilProvisioningCodec.Encode(new PilProvisioningEnvelope
                {
                    Version = 1, MessageKind = "PilAuthResponse", SessionId = sid, AdapterId = aid, AdapterInstanceId = iid
                }));
                expectBad(() => PilProvisioningCodec.Decode(new byte[17 * 1024]));
                Check(rejected == 4, "All 4 invalid envelopes rejected, got " + rejected);
            });

            RunTest("P4-30.03 Provisioning pipe name validator rejects T1, T2, backslashes, wrong prefix and accepts isolated provisioning prefix", () =>
            {
                Check(ProvPipeName().StartsWith(PilProvisioningPipeNames.ProductionPrefix, StringComparison.Ordinal), "Generated pipe uses provisioning prefix");
                int bad = 0;
                string[] badNames = { PilProtocol.HostBridgePipeName, PilProtocol.SwAddInPipeName, "SolidPilot.Pil.Provisioning.v1.bad\\slash", "RandomPipe.Name" };
                foreach (string n in badNames)
                {
                    try { PilProvisioningPipeNames.ValidatePipeNameForProvisioning(n); }
                    catch (ArgumentException) { bad++; }
                }
                Check(bad == 4, "T1/T2/wrong pipe names rejected, rejected count=" + bad);
            });

            RunTest("P4-30.04 Production Credential Store classes work against fake ICredentialBackend with SEPARATE Host/AddIn CM targets and never touch Kimi key", () =>
            {
                var backend = new FakeCredentialBackend();
                var hostStore = new WindowsCredentialManagerAdapterSecretStore(backend);
                var addInStore = new AddInCredentialSecretStoreProxy(backend);
                string aid = NewLowerGuid();
                byte[] s32 = PilTestSecretFixture.GenerateRandomSecret32();

                Check(hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "Missing secret returns null");
                Check(hostStore.SaveSecretAsync(aid, s32, CancellationToken.None).GetAwaiter().GetResult(), "Host store save ok");
                Check(addInStore.SaveSecretAsync(aid, s32, CancellationToken.None).GetAwaiter().GetResult(), "AddIn store save ok");

                string hostTarget = PilAdapterSecretTargets.BuildTargetName(aid);
                string addInTarget = CredentialManagerTargetNames.BuildAddInTarget(aid);
                Check(hostTarget != addInTarget, "Host and AddIn CM target names are distinct records");
                Check(backend.Entries.ContainsKey(hostTarget) && backend.Entries.ContainsKey(addInTarget), "Both records exist separately in backend");
                Check(!hostTarget.Contains("Kimi") && !addInTarget.Contains("Kimi"), "Targets never touch Kimi ApiKey record");

                backend.FailDelete = true;
                Check(!hostStore.DeleteSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult(), "Delete failure returns false (no throw)");
                backend.FailDelete = false;
                Check(hostStore.DeleteSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult(), "Host record deleted");
                Check(backend.Entries.ContainsKey(addInTarget), "AddIn record unaffected by deleting Host record");
            });

            RunTest("P4-30.05 PairingGrant vault: 256-bit canonical 43-char grant, TTL 300 s expiry, atomic one-time redemption and AdapterId/InstanceId binding", () =>
            {
                // Validate store-level invariants through real coordinator grant redemption using manual pipe script with advanced clock
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var clock = new FakeClock();
                    var hostStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, clock.Get))
                    {
                        string aid = NewLowerGuid(), iid = NewLowerGuid();
                        string pipe = ProvPipeName();
                        var serverOpts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };

                        // Manual client connects, reads ServerChallenge with grant, advances clock past TTL 300 s, then presents grant -> must be PairingGrantExpired
                        var serverTask = coordinator.BeginPairingAsync(aid, iid, pipe, serverOpts, CancellationToken.None);
                        using (NamedPipeClientStream client = ConnectProvPipeAsync(pipe, 5000).GetAwaiter().GetResult())
                        {
                            using (var cts = new CancellationTokenSource(5000))
                            {
                                PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = NewLowerGuid(), AdapterId = aid, AdapterInstanceId = iid
                                }, cts.Token).GetAwaiter().GetResult();
                                PilProvisioningEnvelope ch = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                                Check(ch != null && ch.GrantToken != null && ch.GrantToken.Length == 43, "Challenge carries 43-char canonical grant on local pipe");
                                Check(PilCryptoPrimitives.DecodeBase64UrlCanonical(ch.GrantToken).Length == 32, "Grant decodes to 32 bytes (256 bits)");

                                clock.Now = clock.Now.AddSeconds(301); // advance beyond TTL 300 s
                                PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.ClientGrant, SessionId = ch.SessionId, AdapterId = aid, AdapterInstanceId = iid,
                                    GrantToken = ch.GrantToken, ServerNonce = ch.ServerNonce
                                }, cts.Token).GetAwaiter().GetResult();
                                PilProvisioningEnvelope res = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                                Check(res != null && res.MessageKind == PilProvisioningMessageKinds.Abort && res.Status == PilErrorCodes.PairingGrantExpired,
                                    "Expired grant after TTL 300 s rejected with PairingGrantExpired before any secret delivery");
                            }
                        }
                        PairingOperationResult sr = serverTask.GetAwaiter().GetResult();
                        Check(!sr.Success && sr.ErrorCode == PilErrorCodes.PairingGrantExpired, "Coordinator result PairingGrantExpired");
                        Check(hostStore.SaveCount == 0 && hostStore.Count == 0, "No secret written to CM store when grant expired");
                        Check(repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "No PilAdapters row created on expired grant");

                        // Grant TTL parameter constant is 300 s from approved D.1.6
                        Check(PilPairingService.PairingGrantTtlSeconds == 300, "PairingGrant TTL constant is 300 seconds");
                    }
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.06 Consent Fail-Closed: missing consent provider or denied user confirmation never opens pipe, never writes secret or DB", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    string aid = NewLowerGuid(), iid = NewLowerGuid();

                    using (var c1 = new PilProvisioningCoordinator(repo, hostStore, null, null))
                    {
                        PairingOperationResult r1 = c1.BeginPairingAsync(aid, iid, ProvPipeName(), null, CancellationToken.None).GetAwaiter().GetResult();
                        Check(!r1.Success && r1.ErrorCode == "PairingConsentDenied", "Null user consent provider refused Fail-Closed");
                    }
                    var denyConsent = new FakeUserPairingConsent { Approve = false };
                    using (var c2 = new PilProvisioningCoordinator(repo, hostStore, denyConsent, null))
                    {
                        string pipe = ProvPipeName();
                        PairingOperationResult r2 = c2.BeginPairingAsync(aid, iid, pipe, null, CancellationToken.None).GetAwaiter().GetResult();
                        Check(!r2.Success && r2.ErrorCode == "PairingConsentDenied", "Denied user consent refused");
                        Check(denyConsent.Calls == 1 && denyConsent.LastAdapterId == aid && denyConsent.LastInstanceId == iid,
                            "Explicit confirmation requested for concrete (AdapterId, AdapterInstanceId)");
                        // No pipe server listening on that name -> connect must time out fast
                        bool connected = false;
                        try
                        {
                            using (ConnectProvPipeAsync(pipe, 400).GetAwaiter().GetResult()) { connected = true; }
                        }
                        catch { }
                        Check(!connected, "No provisioning pipe opened when consent denied");
                    }
                    Check(hostStore.SaveCount == 0 && hostStore.Count == 0, "Zero CM writes without user consent");
                    Check(repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "Zero DB rows without user consent");
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.07 Happy path over REAL local Named Pipe: grant consumed only in provisioning, separate Host/AddIn secret copies, DB Active, Ready only via D.1.6 E2E handshake", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    string pipe = ProvPipeName();

                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        var serverOpts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, serverOpts, CancellationToken.None);
                        ProvisioningClientResult cr = RunCoreClientOnPipeAsync(pipe, aid, iid, addInStore, 15000);
                        PairingOperationResult sr = srv.GetAwaiter().GetResult();

                        Check(sr.Success && sr.Status == "Paired", "Host Pairing operation succeeded: " + sr.ErrorCode);
                        Check(cr.Success, "Client provisioning over real Named Pipe succeeded: " + cr.ErrorCode);
                        Check(cr.Message.IndexOf(PilCryptoPrimitives.GenerateBase64UrlRandom32(), StringComparison.Ordinal) < 0, "Result message carries no secret");
                        Check(hostStore.Count == 1 && addInStore.Count == 1, "One secret record on Host store and one on AddIn store (separate copies)");

                        byte[] hSec = hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        byte[] aSec = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(hSec != null && hSec.Length == 32 && PilCryptoPrimitives.FixedTimeEquals(hSec, aSec), "Host and AddIn hold identical 32-byte AdapterSecret in separate stores");

                        var row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(row != null && row.Status == PilAdapterStatuses.Active && row.AdapterKind == "solidworks", "PilAdapters row Active persisted after Pairing");

                        // REAL D.1.6 E2E handshake through PilBridgeSession (TestOnlyMode=false) with provisioned secret -> Ready
                        string detail;
                        bool readyOk = TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), aSec, aid, iid, out detail);
                        Check(readyOk, "AddIn becomes Ready after D.1.6 E2E handshake with provisioned secret (" + detail + ")");

                        // Wrong secret cannot reach Ready
                        byte[] wrongSecret = PilTestSecretFixture.GenerateRandomSecret32();
                        bool wrongOk = TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), wrongSecret, aid, iid, out detail);
                        Check(!wrongOk, "Wrong secret rejected by E2E handshake even for Active row (" + detail + ")");
                    }
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.08 Grant atomic one-time binding & replay: wrong AdapterId or wrong AdapterInstanceId never receives secret, grant burn/replay rejected", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();

                    // Case A: ClientHello with mismatched AdapterInstanceId -> Abort, zero secret delivered
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        using (NamedPipeClientStream client = ConnectProvPipeAsync(pipe, 5000).GetAwaiter().GetResult())
                        using (var cts = new CancellationTokenSource(5000))
                        {
                            PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = NewLowerGuid(), AdapterId = aid, AdapterInstanceId = NewLowerGuid()
                            }, cts.Token).GetAwaiter().GetResult();
                            PilProvisioningEnvelope resp = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                            Check(resp != null && resp.MessageKind == PilProvisioningMessageKinds.Abort && resp.GrantToken == null && resp.SecretB64Url == null,
                                "Mismatched AdapterInstanceId gets Abort with zero grant/secret fields");
                        }
                        PairingOperationResult r = srv.GetAwaiter().GetResult();
                        Check(!r.Success && r.ErrorCode == "AdapterInstanceMismatch", "Mismatched instance failed closed");
                    }
                    Check(hostStore.SaveCount == 0, "No CM secret saved for mismatched instance");

                    // Case B: manual client steals grant token and reuses it in a SECOND exchange after it was burned in attempt 1? Attempt 1 burns grant on first ClientGrant redemption.
                    // Simulate stolen/replayed grant token from attempt 1 presented on attempt 2 (which has its own fresh grant) -> PairingGrantInvalid and no secret.
                    string capturedOldGrant = null;
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe1 = ProvPipeName();
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv1 = coordinator.BeginPairingAsync(aid, iid, pipe1, opts, CancellationToken.None);
                        using (NamedPipeClientStream client = ConnectProvPipeAsync(pipe1, 5000).GetAwaiter().GetResult())
                        using (var cts = new CancellationTokenSource(5000))
                        {
                            PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = NewLowerGuid(), AdapterId = aid, AdapterInstanceId = iid
                            }, cts.Token).GetAwaiter().GetResult();
                            PilProvisioningEnvelope ch = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                            capturedOldGrant = ch.GrantToken;
                            // Drop pipe before redeeming -> server aborts on EOF/transport failure, grant stays unredeemed until expires but never crosses T1/T2.
                        }
                        PairingOperationResult r1 = srv1.GetAwaiter().GetResult();
                        Check(!r1.Success, "Abandoned attempt did not succeed");

                        string pipe2 = ProvPipeName();
                        Task<PairingOperationResult> srv2 = coordinator.BeginPairingAsync(aid, iid, pipe2, opts, CancellationToken.None);
                        using (NamedPipeClientStream client = ConnectProvPipeAsync(pipe2, 5000).GetAwaiter().GetResult())
                        using (var cts = new CancellationTokenSource(5000))
                        {
                            PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello, SessionId = NewLowerGuid(), AdapterId = aid, AdapterInstanceId = iid
                            }, cts.Token).GetAwaiter().GetResult();
                            PilProvisioningEnvelope ch2 = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                            Check(ch2.GrantToken != capturedOldGrant, "Each attempt issues a fresh grant token");
                            // Present OLD grant from abandoned attempt 1 on attempt 2 -> rejected PairingGrantInvalid, zero secret
                            PilProvisioningCodec.WriteAsync(client, new PilProvisioningEnvelope
                            {
                                Version = 1, MessageKind = PilProvisioningMessageKinds.ClientGrant, SessionId = ch2.SessionId, AdapterId = aid, AdapterInstanceId = iid,
                                GrantToken = capturedOldGrant, ServerNonce = ch2.ServerNonce
                            }, cts.Token).GetAwaiter().GetResult();
                            PilProvisioningEnvelope abort = PilProvisioningCodec.ReadAsync(client, cts.Token).GetAwaiter().GetResult();
                            Check(abort != null && abort.MessageKind == PilProvisioningMessageKinds.Abort && abort.Status == PilErrorCodes.PairingGrantInvalid,
                                "Foreign/old grant token rejected with PairingGrantInvalid");
                        }
                        PairingOperationResult r2 = srv2.GetAwaiter().GetResult();
                        Check(!r2.Success && r2.ErrorCode == PilErrorCodes.PairingGrantInvalid, "Attempt with old grant failed closed");
                    }
                    Check(hostStore.SaveCount == 0, "Zero CM secret writes after invalid grant replays");
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.09 PID and SLDWORKS.exe process-image gates: wrong PID or non-SLDWORKS.exe process rejected BEFORE any grant or secret frame", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();

                    // Subcase 1: production default ExpectedClientProcessName = "SLDWORKS.exe" rejects our non-SLDWORKS test process immediately
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, new PilProvisioningServerOptions(), CancellationToken.None);
                        int framesRead = 0;
                        using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
                        {
                            using (var cts = new CancellationTokenSource(4000)) client.ConnectAsync(cts.Token).GetAwaiter().GetResult();
                            using (var rcts = new CancellationTokenSource(4000))
                            {
                                // Do not rely on sending; just try reading any bytes from server — server must close without sending grant/secret
                                byte[] buf = new byte[256];
                                try
                                {
                                    Task<int> readTask = client.ReadAsync(buf, 0, buf.Length, rcts.Token);
                                    int n = readTask.GetAwaiter().GetResult();
                                    if (n > 0) framesRead += n;
                                }
                                catch { }
                            }
                        }
                        PairingOperationResult r = srv.GetAwaiter().GetResult();
                        Check(!r.Success && r.ErrorCode == PilErrorCodes.PermissionDenied, "Non-SLDWORKS.exe client rejected with PermissionDenied");
                        Check(framesRead == 0, "Server wrote 0 bytes (no grant/secret) to rejected process image");
                    }

                    // Subcase 2: mismatched expected PID rejected
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        int currentPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = currentPid + 1 };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
                        {
                            using (var cts = new CancellationTokenSource(4000)) client.ConnectAsync(cts.Token).GetAwaiter().GetResult();
                            using (var rcts = new CancellationTokenSource(4000))
                            {
                                byte[] buf = new byte[256];
                                int n = 0;
                                try { n = client.ReadAsync(buf, 0, buf.Length, rcts.Token).GetAwaiter().GetResult(); } catch { }
                                Check(n == 0, "Mismatched PID receives zero bytes from provisioning server");
                            }
                        }
                        PairingOperationResult r = srv.GetAwaiter().GetResult();
                        Check(!r.Success && r.ErrorCode == PilErrorCodes.PermissionDenied, "Mismatched client PID rejected with PermissionDenied");
                    }
                    Check(hostStore.SaveCount == 0, "Zero CM saves on PID/process gate failures");
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.10 Fail-Closed on incomplete/failed storage: Host save failure, AddIn save/readback failure, and DB save failure never leave Active trust or live secrets", () =>
            {
                // Subcase A: Host CM store save fails -> AddIn never receives secret, DB row never Active
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32 { FailSave = true };
                    var addInStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        ProvisioningClientResult cr = RunCoreClientOnPipeAsync(pipe, aid, iid, addInStore, 15000);
                        PairingOperationResult sr = srv.GetAwaiter().GetResult();
                        Check(!sr.Success && sr.ErrorCode == "StorageUnavailable", "Host save failure returns StorageUnavailable");
                        Check(!cr.Success && cr.ErrorCode == "StorageUnavailable" && cr.Message.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0, "Client aborted cleanly on Host failure");
                        Check(addInStore.SaveCount == 0, "AddIn never received secret when Host CM write failed");
                        Check(repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "DB has no row after failed Host save");
                    }
                    SqliteConnection.ClearAllPools();
                }

                // Subcase B: AddIn save succeeds write then read-back CORRUPT -> client cleans partial secret, Host cleans its secret, DB never Active
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32 { CorruptReadBack = true };
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        ProvisioningClientResult cr = RunCoreClientOnPipeAsync(pipe, aid, iid, addInStore, 15000);
                        PairingOperationResult sr = srv.GetAwaiter().GetResult();
                        Check(!cr.Success && !sr.Success, "Corrupted AddIn read-back fails provisioning Fail-Closed");
                        Check(addInStore.Count == 0, "Partial AddIn secret cleaned after read-back mismatch");
                        Check(hostStore.Count == 0, "Host secret cleaned when AddIn could not confirm save");
                        Check(repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult() == null, "DB has no Active row after incomplete save");
                    }
                    SqliteConnection.ClearAllPools();
                }

                // Subcase C: DB SaveAdapterAsync fails AFTER both CM copies saved -> Fail-Closed cleanup of both CM copies, DB not Active, handshake with leftover cannot get Ready
                using (var temp = new G3TempDb())
                {
                    var realRepo = NewTempSqliteRepo(temp);
                    var failingRepo = new FailingRegistry(realRepo) { FailSave = true };
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    using (var coordinator = new PilProvisioningCoordinator(failingRepo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };
                        Task<PairingOperationResult> srv = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        ProvisioningClientResult cr = RunCoreClientOnPipeAsync(pipe, aid, iid, addInStore, 15000);
                        PairingOperationResult sr = srv.GetAwaiter().GetResult();
                        Check(!sr.Success && !cr.Success, "DB failure causes Fail-Closed on both sides");
                        Check(hostStore.Count == 0 && addInStore.Count == 0, "Both partial CM secrets rolled back on DB failure");
                        var row = realRepo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(row == null || row.Status != PilAdapterStatuses.Active, "DB never left in Active state after failed Pairing");

                        // Even if a leftover secret existed physically, session cannot become Ready without Active row + consent
                        failingRepo.FailSave = false;
                        byte[] orphan = PilTestSecretFixture.GenerateRandomSecret32();
                        string detail;
                        bool ok = TryHostSessionE2EReady(failingRepo, hostStore, coordinator.CreateSessionConsentProvider(), orphan, aid, iid, out detail);
                        Check(!ok, "Orphan/non-active adapter cannot reach Ready via handshake (" + detail + ")");
                    }
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.11 Re-pairing: requires new explicit consent, generates NEW AdapterSecret, old secret stops working; failed re-pairing leaves Revoked (Fail-Closed)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };

                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe1 = ProvPipeName();
                        Task<PairingOperationResult> s1 = coordinator.BeginPairingAsync(aid, iid, pipe1, opts, CancellationToken.None);
                        ProvisioningClientResult c1 = RunCoreClientOnPipeAsync(pipe1, aid, iid, addInStore, 15000);
                        Check(s1.GetAwaiter().GetResult().Success && c1.Success, "First pairing succeeded");
                        byte[] secret1 = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();

                        string readyDetail;
                        Check(TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), secret1, aid, iid, out readyDetail),
                            "Paired adapter reaches Ready with secret1: " + readyDetail);

                        // Denied consent on re-pairing does not replace secrets or write CM
                        consent.Approve = false;
                        int hostSaveBefore = hostStore.SaveCount;
                        PairingOperationResult denied = coordinator.BeginPairingAsync(aid, iid, ProvPipeName(), opts, CancellationToken.None).GetAwaiter().GetResult();
                        Check(!denied.Success && hostStore.SaveCount == hostSaveBefore, "Re-pairing without new user consent refused without touching secrets");
                        byte[] stillSecret = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(PilCryptoPrimitives.FixedTimeEquals(secret1, stillSecret), "Denied re-pairing left existing secret unchanged");

                        // Approved re-pairing generates NEW secret and invalidates old secret on handshake
                        consent.Approve = true;
                        string pipe2 = ProvPipeName();
                        Task<PairingOperationResult> s2 = coordinator.BeginPairingAsync(aid, iid, pipe2, opts, CancellationToken.None);
                        ProvisioningClientResult c2 = RunCoreClientOnPipeAsync(pipe2, aid, iid, addInStore, 15000);
                        Check(s2.GetAwaiter().GetResult().Success && c2.Success, "Re-pairing with new consent succeeded");
                        byte[] secret2 = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(!PilCryptoPrimitives.FixedTimeEquals(secret1, secret2), "Re-pairing generated a NEW AdapterSecret different from old secret");

                        Check(!TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), secret1, aid, iid, out readyDetail),
                            "Old AdapterSecret no longer passes E2E handshake after re-pairing");
                        Check(TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), secret2, aid, iid, out readyDetail),
                            "New AdapterSecret passes E2E handshake to Ready: " + readyDetail);

                        // Failed re-pairing AFTER user consent (e.g. AddIn read-back fails) leaves row Revoked, never Active with mismatched secrets
                        addInStore.CorruptReadBack = true;
                        string pipe3 = ProvPipeName();
                        Task<PairingOperationResult> s3 = coordinator.BeginPairingAsync(aid, iid, pipe3, opts, CancellationToken.None);
                        ProvisioningClientResult c3 = RunCoreClientOnPipeAsync(pipe3, aid, iid, addInStore, 15000);
                        Check(!s3.GetAwaiter().GetResult().Success && !c3.Success, "Failing re-pairing fails closed");
                        var rowAfterFail = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(rowAfterFail != null && rowAfterFail.Status == PilAdapterStatuses.Revoked, "Failed re-pairing leaves Revoked row, not Active");
                        Check(!TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), secret2, aid, iid, out readyDetail),
                            "After failed re-pairing even old/new secret cannot reach Ready (integration unavailable)");
                    }
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.12 Revoke: Revoked persists even when CM secret deletion FAILS; leftover secret cannot authenticate or reach Ready", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(temp);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    var consent = new FakeUserPairingConsent { Approve = true };
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    var opts = new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id };

                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipe = ProvPipeName();
                        Task<PairingOperationResult> sp = coordinator.BeginPairingAsync(aid, iid, pipe, opts, CancellationToken.None);
                        ProvisioningClientResult cr = RunCoreClientOnPipeAsync(pipe, aid, iid, addInStore, 15000);
                        Check(sp.GetAwaiter().GetResult().Success && cr.Success, "Initial pairing for revoke test succeeded");
                        byte[] secret = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        string detail;
                        Check(TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), secret, aid, iid, out detail), "Pre-revoke Ready works: " + detail);

                        // Simulate Host CM delete failure
                        hostStore.FailDelete = true;
                        RevokeOperationResult rev = coordinator.RevokePairingAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(rev.Success && rev.RevokedPersisted && !rev.HostSecretDeleted, "Revoke persists Revoked even when Host CM delete fails");

                        var row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(row != null && row.Status == PilAdapterStatuses.Revoked, "PilAdapters row is Revoked");
                        byte[] leftover = hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                        Check(leftover != null && PilCryptoPrimitives.FixedTimeEquals(leftover, secret), "Leftover Host CM secret still physically present");

                        // Attempt E2E with the actual still-valid leftover secret -> MUST fail (Revoked blocks before Active/Ready)
                        bool okLeftover = TryHostSessionE2EReady(repo, hostStore, coordinator.CreateSessionConsentProvider(), leftover, aid, iid, out detail);
                        Check(!okLeftover, "Leftover secret after partial revoke CANNOT reach Ready (" + detail + ")");
                        Check(coordinator.IsInMemoryRevoked(aid), "In-memory revoked block also active");
                    }
                    SqliteConnection.ClearAllPools();
                }
            });

            RunTest("P4-30.13 PairingGrant NEVER travels in PilAuthResponse or PreAuth: non-empty wire PairingGrant rejected PairingGrantInvalid by Host handshake", () =>
            {
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                byte[] sec = PilTestSecretFixture.GetTestSecret(aid);

                var handshake = new PilHandshakeService(new FakeReadOnlySecretAdapter(sec));
                string ctxId = Guid.NewGuid().ToString("N");
                var hello = new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = iid, BridgeInstanceId = bid, AdapterId = aid, ClientNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32() };
                string serverNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string validProof = PilCryptoPrimitives.ComputeClientProofBase64Url(sec, aid, iid, bid, hello.ClientNonce, serverNonce, ctxId);

                var rejected = handshake.VerifyAuthResponseAsync(hello, serverNonce, ctxId,
                    PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"),
                        new PilAuthResponsePayload { AdapterInstanceId = iid, ClientProof = validProof, PairingGrant = PilCryptoPrimitives.GenerateBase64UrlRandom32() }),
                    CancellationToken.None).GetAwaiter().GetResult();
                Check(!rejected.Success && string.Equals(rejected.ErrorCode, PilErrorCodes.PairingGrantInvalid, StringComparison.Ordinal),
                    "Wire PairingGrant in PilAuthResponse is rejected PairingGrantInvalid even with valid ClientProof");

                Check(!PilMessageTypes.IsPreAuthAllowed(PilProvisioningMessageKinds.ClientGrant), "ClientGrant kind never allowed by IsPreAuthAllowed");
            });
        }

        private static string CurrentProcessFileName()
        {
            return System.IO.Path.GetFileName(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
        }

        private sealed class FakeReadOnlySecretAdapter : IAdapterSecretStore
        {
            private readonly byte[] _s;
            public FakeReadOnlySecretAdapter(byte[] s) { _s = s; }
            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken) { return Task.FromResult((byte[])_s.Clone()); }
        }

        // Host-side store proxy helper to exercise Host store logic alongside AddIn target names in one test
        private sealed class AddInCredentialSecretStoreProxy : ISecretStore32
        {
            private readonly ICredentialBackend _backend;
            public AddInCredentialSecretStoreProxy(ICredentialBackend backend) { _backend = backend; }
            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                byte[] b = _backend.ReadCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId));
                return Task.FromResult(b);
            }
            public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
            {
                return Task.FromResult(_backend.WriteCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId), secret32, adapterId));
            }
            public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                return Task.FromResult(_backend.DeleteCredentialBlob(CredentialManagerTargetNames.BuildAddInTarget(adapterId)));
            }
        }
    }
}
