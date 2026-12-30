using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        // In-memory fake implementing BOTH legacy 32-byte ICredentialBackend and status-aware ICredentialStatusBackend.
        // Never calls advapi32 / real Credential Manager.
        private sealed class P411FakeDualCredentialBackend : ICredentialBackend, ICredentialStatusBackend
        {
            public readonly Dictionary<string, byte[]> Map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            private readonly object _gate = new object();
            public readonly List<string> Calls = new List<string>();
            public int WriteCalls { get { lock (_gate) return Calls.Count(c => c.StartsWith("W:", StringComparison.Ordinal)); } }
            public bool ThrowOnRead;
            public bool ReturnUnavailableOnRead;
            public bool FailWrite;
            public bool ThrowOnWrite;
            public bool CorruptIdentityAfterWrite;

            public int ReadCountFor(string target)
            {
                lock (_gate) return Calls.Count(c => c == "R:" + target);
            }

            public byte[] ReadCredentialBlob(string targetName)
            {
                lock (_gate)
                {
                    Calls.Add("R:" + targetName);
                    if (ThrowOnRead) throw new Win32Exception(5, "Access denied");
                    byte[] b;
                    if (!Map.TryGetValue(targetName, out b)) return null;
                    if (b.Length != 32) throw new InvalidDataException("not 32 bytes");
                    return (byte[])b.Clone();
                }
            }

            public bool WriteCredentialBlob(string targetName, byte[] secret32, string userName)
            {
                lock (_gate)
                {
                    Calls.Add("W:" + targetName);
                    if (secret32 == null || secret32.Length != 32) throw new ArgumentException("32 bytes required");
                    if (FailWrite || ThrowOnWrite) return false;
                    Map[targetName] = (byte[])secret32.Clone();
                    return true;
                }
            }

            public bool DeleteCredentialBlob(string targetName)
            {
                lock (_gate)
                {
                    Map.Remove(targetName);
                    return true;
                }
            }

            public CredentialItemReadResult ReadBlobWithStatus(string targetName)
            {
                lock (_gate)
                {
                    Calls.Add("R:" + targetName);
                    if (ThrowOnRead) throw new Win32Exception(5, "Access denied");
                    if (ReturnUnavailableOnRead) return CredentialItemReadResult.Unavailable();
                    byte[] b;
                    if (!Map.TryGetValue(targetName, out b)) return CredentialItemReadResult.NotFound();
                    return CredentialItemReadResult.Found(b);
                }
            }

            public bool WriteBlobWithStatus(string targetName, byte[] blob, string userName)
            {
                lock (_gate)
                {
                    Calls.Add("W:" + targetName);
                    if (ThrowOnWrite) throw new IOException("Simulated write failure");
                    if (FailWrite) return false;
                    Map[targetName] = (byte[])blob.Clone();
                    if (CorruptIdentityAfterWrite && targetName == AddInCredentialIdentityStore.TargetName && blob.Length > 0)
                    {
                        byte[] c = (byte[])blob.Clone();
                        c[0] = (byte)'X';
                        Map[targetName] = c;
                    }
                    return true;
                }
            }

            public int WriteAttemptsCount()
            {
                lock (_gate) return WriteCalls;
            }

            public void PutRawBlob(string target, byte[] raw)
            {
                lock (_gate) Map[target] = raw != null ? (byte[])raw.Clone() : null;
            }

            public byte[] GetRawBlob(string target)
            {
                lock (_gate)
                {
                    byte[] b;
                    return Map.TryGetValue(target, out b) && b != null ? (byte[])b.Clone() : null;
                }
            }

            public List<string> SnapshotCalls()
            {
                lock (_gate) return new List<string>(Calls);
            }
        }

        // Fake store for controller-level 4-state candidate gate tests (legacy fallback variants supported too).
        private sealed class P411FourStateSecretStore : ISecretStore32, IAdapterSecretStatusStore
        {
            public CredentialItemStatus State = CredentialItemStatus.NotFound;
            public byte[] Secret32;
            public bool ThrowOnStatusRead;
            public int SaveCalls;
            private readonly object _gate = new object();

            public Task<CredentialItemReadResult> ReadSecretStatusAsync(string adapterId, CancellationToken cancellationToken)
            {
                if (ThrowOnStatusRead) throw new IOException("Simulated CM read exception");
                CredentialItemStatus s = State;
                if (s == CredentialItemStatus.Found)
                    return Task.FromResult(CredentialItemReadResult.Found(Secret32 ?? new byte[32]));
                if (s == CredentialItemStatus.NotFound) return Task.FromResult(CredentialItemReadResult.NotFound());
                if (s == CredentialItemStatus.Unavailable) return Task.FromResult(CredentialItemReadResult.Unavailable());
                return Task.FromResult(CredentialItemReadResult.Invalid());
            }

            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate)
                {
                    if (State == CredentialItemStatus.Found && Secret32 != null) return Task.FromResult((byte[])Secret32.Clone());
                    return Task.FromResult<byte[]>(null);
                }
            }

            public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken)
            {
                lock (_gate) { SaveCalls++; Secret32 = (byte[])secret32.Clone(); State = CredentialItemStatus.Found; return Task.FromResult(true); }
            }

            public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                lock (_gate) { Secret32 = null; State = CredentialItemStatus.NotFound; return Task.FromResult(true); }
            }
        }

        // Legacy ISecretStore32 without status interface to verify AdapterSecretStatusReader fallback behavior.
        private sealed class P411LegacySecretStoreOnly : ISecretStore32
        {
            public byte[] Value;
            public bool ThrowOnGet;
            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                if (ThrowOnGet) throw new Win32Exception(5, "Simulated legacy read error");
                return Task.FromResult(Value != null ? (byte[])Value.Clone() : null);
            }
            public Task<bool> SaveSecretAsync(string adapterId, byte[] secret32, CancellationToken cancellationToken) { return Task.FromResult(false); }
            public Task<bool> DeleteSecretAsync(string adapterId, CancellationToken cancellationToken) { return Task.FromResult(false); }
        }

        private sealed class P411TrackingStream : MemoryStream
        {
            public int WriteCalls;
            public bool WasDisposed;
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                WriteCalls++;
                return base.WriteAsync(buffer, offset, count, cancellationToken);
            }
            protected override void Dispose(bool disposing)
            {
                WasDisposed = true;
                base.Dispose(disposing);
            }
        }

        private static string P411AddInCandPipe() => PairingCandidatePipeNames.TestPrefix + Guid.NewGuid().ToString("N");

        private static void TestP411AddInReliabilityGroup()
        {
            RunTest("P4.1.1-10.01 Persistent AdapterId: first run creates+saves, restart restores, secret order strict, secret found by restored ID -> Ready", () =>
            {
                var backend = new P411FakeDualCredentialBackend();
                var idStore1 = new AddInCredentialIdentityStore(backend);
                var secStore1 = new AddInCredentialSecretStore(backend);

                Check(AddInCredentialIdentityStore.TargetName == "SolidPilot.Pil.AddIn.AdapterIdentity.v1", "Fixed versioned identity CM target name");
                Check(AddInCredentialIdentityStore.TargetName != CredentialManagerTargetNames.BuildAddInTarget("x") && !AddInCredentialIdentityStore.TargetName.Contains("Kimi"), "Identity target separate from secret and Kimi targets");

                // First run: no identity in CM -> creates + saves -> confirms -> reads secret -> NotFound -> candidate allowed.
                AddInBootstrapResult r1 = AddInIdentityBootstrap.ResolveAsync(idStore1, secStore1, CancellationToken.None).GetAwaiter().GetResult();
                Check(r1.Success && r1.IdentityStatus == CredentialItemStatus.Found && r1.SecretStatus == CredentialItemStatus.NotFound && r1.CanStartCandidateMode,
                    "First run persisted identity and allowed candidate mode: " + r1.ErrorCode);
                string id1 = r1.AdapterId;
                Check(AdapterIdentityRecordCodec.IsCanonicalGuid(id1), "AdapterId is canonical lowercase 'D' GUID");

                byte[] idRecordRaw = backend.GetRawBlob(AddInCredentialIdentityStore.TargetName);
                Check(idRecordRaw != null && idRecordRaw.Length == 36 && Encoding.ASCII.GetString(idRecordRaw) == id1, "Identity record contains ONLY 36-byte ASCII GUID and no secret");

                List<string> calls1 = backend.SnapshotCalls();
                int firstIdentityWriteIdx = calls1.FindIndex(c => c == "W:" + AddInCredentialIdentityStore.TargetName);
                string secTarget1 = CredentialManagerTargetNames.BuildAddInTarget(id1);
                int firstSecretReadIdx = calls1.FindIndex(c => c == "R:" + secTarget1);
                Check(firstIdentityWriteIdx >= 0 && firstSecretReadIdx > firstIdentityWriteIdx,
                    "Strict order: AdapterSecret for this AdapterId was NEVER read before AdapterId save succeeded");

                // Second run (fresh stores = simulated process restart): SAME AdapterId restored, no new write.
                int writesBefore2 = backend.WriteAttemptsCount();
                var idStore2 = new AddInCredentialIdentityStore(backend);
                var secStore2 = new AddInCredentialSecretStore(backend);
                AddInBootstrapResult r2 = AddInIdentityBootstrap.ResolveSync(idStore2, secStore2, CancellationToken.None);
                Check(r2.Success && r2.AdapterId == id1 && r2.CanStartCandidateMode, "Second run restored exact same AdapterId");
                Check(backend.WriteAttemptsCount() == writesBefore2, "Second run did NOT rewrite existing identity");

                // Simulate completed Pairing: 32-byte secret saved in AddIn secret record (in-memory fake backend, zero real CM).
                byte[] secret32 = RandomSecret32Bytes();
                Check(secStore2.SaveSecretAsync(id1, secret32, CancellationToken.None).GetAwaiter().GetResult(), "Saved fake AdapterSecret under restored AdapterId");

                // Third run after Pairing (another simulated restart): same AdapterId AND existing secret Found, candidate mode NOT started.
                var secStore3 = new AddInCredentialSecretStore(backend);
                AddInBootstrapResult r3 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(backend), secStore3, CancellationToken.None);
                Check(r3.Success && r3.AdapterId == id1 && r3.SecretStatus == CredentialItemStatus.Found && !r3.CanStartCandidateMode,
                    "After Pairing + restart: same AdapterId restored and secret Found -> candidate mode disabled");

                // End-to-end proof that previously saved AdapterSecret is found and usable via D.1.6 handshake without pre-loading in ctor:
                string err = null;
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), r3.AdapterId, secStore3, new FakeCadStatusSource());
                Check(controller.Session.AdapterId == id1, "Controller session constructed with restored persistent AdapterId");
                HostSideE2EPeer peer = null;
                try
                {
                    Check(!controller.Session.HasActiveSecret, "Session secret not pre-injected in constructor (loaded lazily from store resolver)");
                    peer = DirectHandshakeToReady(controller, secret32, out err);
                    Check(peer != null && controller.State == AddInSessionState.StateReady, "Restored secret loaded from store and reached Ready via D.1.6: " + err);
                }
                finally
                {
                    if (peer != null) peer.Dispose();
                    StopControllerBounded(controller);
                }
            });

            RunTest("P4.1.1-10.02 Identity read error (Unavailable status or backend exception) -> Fail-Closed, no new ID, no secret read", () =>
            {
                // A: status backend reports Unavailable
                var b1 = new P411FakeDualCredentialBackend { ReturnUnavailableOnRead = true };
                var r1 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b1), new AddInCredentialSecretStore(b1), CancellationToken.None);
                Check(!r1.Success && r1.ErrorCode == "AdapterIdentityUnavailable" && r1.AdapterId == null && !r1.CanStartCandidateMode, "Unavailable identity status refused Fail-Closed");
                Check(b1.WriteAttemptsCount() == 0 && b1.Map.Count == 0, "No new AdapterId generated/written on Unavailable identity read");

                // B: backend throws Win32Exception -> catch must yield Unavailable, NEVER NotFound (and IAdapterIdentityStore must not create ID)
                var b2 = new P411FakeDualCredentialBackend { ThrowOnRead = true };
                CredentialItemReadResult direct = new AddInCredentialIdentityStore(b2).ReadIdentityAsync(CancellationToken.None).GetAwaiter().GetResult();
                Check(direct.Status == CredentialItemStatus.Unavailable && direct.Status != CredentialItemStatus.NotFound, "Backend exception mapped to Unavailable, not NotFound");
                var r2 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b2), new AddInCredentialSecretStore(b2), CancellationToken.None);
                Check(!r2.Success && r2.ErrorCode == "AdapterIdentityUnavailable" && r2.AdapterId == null && !r2.CanStartCandidateMode, "Identity read exception fails closed");
                Check(b2.WriteAttemptsCount() == 0 && b2.ReadCountFor(CredentialManagerTargetNames.BuildAddInTarget(Guid.Empty.ToString("D"))) == 0, "Zero writes on identity read error");
                // Also verify NO secret target was read at all during failed identity bootstrap:
                Check(!b2.SnapshotCalls().Any(c => c.StartsWith("R:" + CredentialManagerTargetNames.AddInPrefix, StringComparison.Ordinal)),
                    "AdapterSecret was never read when identity read failed");
            });

            RunTest("P4.1.1-10.03 Identity save failure (false, exception, bad read-back) -> Fail-Closed with AdapterId=null and zero secret reads", () =>
            {
                var b1 = new P411FakeDualCredentialBackend { FailWrite = true };
                var r1 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b1), new AddInCredentialSecretStore(b1), CancellationToken.None);
                Check(!r1.Success && r1.ErrorCode == "IdentitySaveFailed" && r1.AdapterId == null && !r1.CanStartCandidateMode, "SaveIdentityAsync false -> unsaved random ID never exposed for runtime use");
                Check(b1.GetRawBlob(AddInCredentialIdentityStore.TargetName) == null, "Failed save left no identity record");
                Check(!b1.SnapshotCalls().Any(c => c.StartsWith("R:" + CredentialManagerTargetNames.AddInPrefix, StringComparison.Ordinal)), "No secret read after failed identity save");

                var b2 = new P411FakeDualCredentialBackend { ThrowOnWrite = true };
                var r2 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b2), new AddInCredentialSecretStore(b2), CancellationToken.None);
                Check(!r2.Success && r2.AdapterId == null && !r2.CanStartCandidateMode, "Write exception during identity save fails closed");

                var b3 = new P411FakeDualCredentialBackend { CorruptIdentityAfterWrite = true };
                var r3 = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b3), new AddInCredentialSecretStore(b3), CancellationToken.None);
                Check(!r3.Success && r3.AdapterId == null && !r3.CanStartCandidateMode, "Read-back mismatch after write caught by verification and failed closed");
                Check(!b3.SnapshotCalls().Any(c => c.StartsWith("R:" + CredentialManagerTargetNames.AddInPrefix, StringComparison.Ordinal)), "No secret read after failed read-back verification");

                // SaveIdentityAsync rejects non-canonical / Guid.Empty input directly:
                Check(!new AddInCredentialIdentityStore(new P411FakeDualCredentialBackend()).SaveIdentityAsync("not-guid", CancellationToken.None).GetAwaiter().GetResult(), "Invalid AdapterId rejected on save");
                Check(!new AddInCredentialIdentityStore(new P411FakeDualCredentialBackend()).SaveIdentityAsync(Guid.Empty.ToString("D"), CancellationToken.None).GetAwaiter().GetResult(), "Guid.Empty rejected on save");
            });

            RunTest("P4.1.1-10.04 Corrupted or non-canonical identity record -> Invalid Fail-Closed and NEVER auto-replaced", () =>
            {
                string validId = NewLowerGuid();
                var badPayloads = new List<byte[]>
                {
                    Encoding.ASCII.GetBytes("not-a-guid-at-all-padded-36-bytes-xxxxx!".PadRight(36, 'x')),
                    Encoding.ASCII.GetBytes(validId.ToUpperInvariant()),          // non-canonical uppercase
                    Encoding.ASCII.GetBytes(Guid.Empty.ToString("D")),            // Guid.Empty forbidden
                    Encoding.ASCII.GetBytes(validId.Substring(0, 32)),            // wrong length 32
                    new byte[36],                                                 // all zeros (NUL bytes, non-printable ASCII)
                    Encoding.ASCII.GetBytes(validId + "      "),                  // padded length 42
                    new byte[0]                                                   // zero-length existing blob (not NotFound!)
                };
                foreach (byte[] raw in badPayloads)
                {
                    var b = new P411FakeDualCredentialBackend();
                    b.PutRawBlob(AddInCredentialIdentityStore.TargetName, raw);
                    var r = AddInIdentityBootstrap.ResolveSync(new AddInCredentialIdentityStore(b), new AddInCredentialSecretStore(b), CancellationToken.None);
                    Check(!r.Success && r.ErrorCode == "AdapterIdentityInvalid" && r.AdapterId == null && !r.CanStartCandidateMode,
                        "Corrupted identity rejected Fail-Closed (payload len=" + raw.Length + ")");
                    Check(b.WriteAttemptsCount() == 0, "Corrupted identity was NOT auto-replaced or overwritten (writeCalls=0)");
                    byte[] after = b.GetRawBlob(AddInCredentialIdentityStore.TargetName);
                    Check(after != null && after.Length == raw.Length && after.SequenceEqual(raw), "Original corrupt bytes untouched");
                    Check(!b.SnapshotCalls().Any(c => c.StartsWith("R:" + CredentialManagerTargetNames.AddInPrefix, StringComparison.Ordinal)), "No secret read on corrupt identity");
                }
            });

            RunTest("P4.1.1-10.05 AdapterSecret 4 states + wrong length + legacy catch classification through controller candidate gate", () =>
            {
                string aid = NewLowerGuid();
                byte[] sec32 = RandomSecret32Bytes();
                string secTarget = CredentialManagerTargetNames.BuildAddInTarget(aid);
                string nonPipe = P411AddInCandPipe();

                // Store-level status classification on real AddInCredentialSecretStore with status-aware fake backend:
                var b = new P411FakeDualCredentialBackend();
                var store = new AddInCredentialSecretStore(b);
                Check(store.ReadSecretStatusAsync(aid, CancellationToken.None).GetAwaiter().GetResult().Status == CredentialItemStatus.NotFound, "Absent secret -> NotFound");
                b.PutRawBlob(secTarget, sec32);
                var foundR = store.ReadSecretStatusAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                Check(foundR.Status == CredentialItemStatus.Found && foundR.ByteLength == 32, "32-byte secret -> Found");
                b.PutRawBlob(secTarget, new byte[16]); // wrong length!
                Check(store.ReadSecretStatusAsync(aid, CancellationToken.None).GetAwaiter().GetResult().Status == CredentialItemStatus.Invalid, "16-byte secret -> Invalid (wrong length Fail-Closed)");
                b.ThrowOnRead = true;
                var unavailR = store.ReadSecretStatusAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                Check(unavailR.Status == CredentialItemStatus.Unavailable && unavailR.Status != CredentialItemStatus.NotFound, "Throwing CM backend -> Unavailable (NEVER NotFound from catch)");
                b.ThrowOnRead = false;

                // Controller-level StartCandidateMode behavior per state (real AddInCandidateClient loop):
                Func<P411FourStateSecretStore, AddInCandidateResult> runWithState = st =>
                {
                    var ctrl = new AddInRuntimeController(NewTestPipe("AddIn"), aid, null);
                    ctrl.UseSecretStore(st);
                    try
                    {
                        return ctrl.StartCandidateMode(new AddInCandidateOptions
                        {
                            CandidatePipeName = nonPipe, MaxConnectAttempts = 1,
                            ConnectTimeout = TimeSpan.FromMilliseconds(150), RetryDelay = TimeSpan.FromMilliseconds(20)
                        }, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    finally { ctrl.Stop(); }
                };

                var stFound = new P411FourStateSecretStore { State = CredentialItemStatus.Found, Secret32 = (byte[])sec32.Clone() };
                AddInCandidateResult rFound = runWithState(stFound);
                Check(!rFound.Success && rFound.StopReason == "SecretAlreadyPresent" && rFound.AttemptsMade == 0 && stFound.SaveCalls == 0, "Found -> candidate mode does NOT run (0 pipe attempts)");

                var stNotFound = new P411FourStateSecretStore { State = CredentialItemStatus.NotFound };
                AddInCandidateResult rNf = runWithState(stNotFound);
                Check(!rNf.Success && rNf.StopReason == "MaxAttemptsReached" && rNf.AttemptsMade == 1 && stNotFound.SaveCalls == 0, "NotFound -> candidate mode permitted (1 bounded attempt, 0 secret writes)");

                var stUnav = new P411FourStateSecretStore { State = CredentialItemStatus.Unavailable };
                AddInCandidateResult rUn = runWithState(stUnav);
                Check(!rUn.Success && rUn.StopReason == "SecretStoreUnavailable" && rUn.AttemptsMade == 0 && stUnav.SaveCalls == 0, "Unavailable -> candidate mode forbidden (0 pipe attempts, Fail-Closed)");

                var stInv = new P411FourStateSecretStore { State = CredentialItemStatus.Invalid };
                AddInCandidateResult rIv = runWithState(stInv);
                Check(!rIv.Success && rIv.StopReason == "SecretStoreInvalid" && rIv.AttemptsMade == 0 && stInv.SaveCalls == 0, "Invalid -> candidate mode forbidden (0 pipe attempts, Fail-Closed)");

                var stThrow = new P411FourStateSecretStore { State = CredentialItemStatus.NotFound, ThrowOnStatusRead = true };
                AddInCandidateResult rTh = runWithState(stThrow);
                Check(!rTh.Success && rTh.StopReason == "SecretStoreUnavailable" && rTh.AttemptsMade == 0, "Status store throwing exception -> Unavailable Fail-Closed, candidate mode not started");

                // Legacy ISecretStore32-only stores via AdapterSecretStatusReader / controller:
                var legacyThrow = new P411LegacySecretStoreOnly { ThrowOnGet = true };
                Check(AdapterSecretStatusReader.ReadAsync(legacyThrow, aid, CancellationToken.None).GetAwaiter().GetResult().Status == CredentialItemStatus.Unavailable,
                    "Legacy store GetSecretAsync exception maps to Unavailable (not NotFound)");
                var legacyBadLen = new P411LegacySecretStoreOnly { Value = new byte[12] };
                Check(AdapterSecretStatusReader.ReadAsync(legacyBadLen, aid, CancellationToken.None).GetAwaiter().GetResult().Status == CredentialItemStatus.Invalid,
                    "Legacy store wrong-length secret maps to Invalid");
                var legacyNull = new P411LegacySecretStoreOnly { Value = null };
                Check(AdapterSecretStatusReader.ReadAsync(legacyNull, aid, CancellationToken.None).GetAwaiter().GetResult().Status == CredentialItemStatus.NotFound,
                    "Legacy store proven null maps to NotFound");

                // Diagnostics never expose secret bytes (Base64URL or UTF8 text):
                string secB64 = PilCryptoPrimitives.EncodeBase64Url(sec32);
                foreach (string msg in new[] { rFound.Message, rNf.Message, rUn.Message, rIv.Message, rUn.LastErrorCode, rIv.LastErrorCode })
                {
                    Check(string.IsNullOrEmpty(msg) || (!msg.Contains(secB64) && !msg.Contains("SecretB64Url")), "Diagnostic strings contain no secret material");
                }
            });

            RunTest("P4.1.1-10.06 Secret state changing to Unavailable/Invalid right at CandidateApproved blocks Pairing start", () =>
            {
                foreach (CredentialItemStatus badState in new[] { CredentialItemStatus.Unavailable, CredentialItemStatus.Invalid })
                {
                    string pipe = P411AddInCandPipe();
                    string aid = NewLowerGuid();
                    var store = new P411FourStateSecretStore { State = CredentialItemStatus.NotFound };
                    AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aid, store, new FakeCadStatusSource());
                    var allowApproval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var helloReadByServer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    bool sawProvClientHello = false;

                    Task<string> server = Task.Run(async () =>
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                        using (NamedPipeServerStream srv = Net48PipeFactory.CreateServer(pipe))
                        {
                            await srv.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                            await PairingCandidateCodec.ReadAsync(srv, cts.Token).ConfigureAwait(false); // CandidateHello
                            helloReadByServer.TrySetResult(true); // client passed initial NotFound gate and is now in idle read loop
                            await allowApproval.Task.ConfigureAwait(false);

                            // Store state is ALREADY Unavailable/Invalid before Host approval arrives:
                            await PairingCandidateCodec.WriteAsync(srv, new PairingCandidateEnvelope
                            {
                                Version = 1, Kind = PairingCandidateMessageKinds.CandidateApproved,
                                AdapterId = controller.Session.AdapterId, AdapterInstanceId = controller.Session.AdapterInstanceId
                            }, cts.Token).ConfigureAwait(false);

                            // Verify client never starts provisioning (no ClientHello written; EOF or only trailing heartbeat before close):
                            using (var rcts = new CancellationTokenSource(2500))
                            {
                                try
                                {
                                    while (true)
                                    {
                                        byte[] raw = await IpcFraming.ReadFrameAsync(srv, rcts.Token).ConfigureAwait(false);
                                        if (raw == null) break;
                                        try
                                        {
                                            var p = PilProvisioningCodec.Decode(raw);
                                            if (p.MessageKind == PilProvisioningMessageKinds.ClientHello) { sawProvClientHello = true; break; }
                                        }
                                        catch (InvalidDataException) { } // trailing heartbeat
                                    }
                                }
                                catch { }
                            }
                            return sawProvClientHello ? "LeakedClientHello" : "NoPairingStarted";
                        }
                    });

                    try
                    {
                                                Task<AddInCandidateResult> mode = controller.StartCandidateMode(new AddInCandidateOptions
                        {
                            CandidatePipeName = pipe, MaxConnectAttempts = 5, RetryDelay = TimeSpan.FromMilliseconds(100),
                            HeartbeatInterval = TimeSpan.FromMilliseconds(100), HeartbeatShutdownTimeout = TimeSpan.FromSeconds(2)
                        }, CancellationToken.None);
                        // Deterministic: first ensure client connected with initial NotFound gate (server read CandidateHello),
                        // THEN flip secret state to Unavailable/Invalid BEFORE allowing server to send CandidateApproved.
                        helloReadByServer.Task.GetAwaiter().GetResult();
                        store.State = badState;
                        allowApproval.TrySetResult(true);
                        AddInCandidateResult res = mode.GetAwaiter().GetResult();
                        Check(server.GetAwaiter().GetResult() == "NoPairingStarted" && !sawProvClientHello, "Provisioning ClientHello never sent when secret state not NotFound after approval");
                        Check(!res.Success && res.LastErrorCode == (badState == CredentialItemStatus.Unavailable ? "SecretStoreUnavailable" : "SecretStoreInvalid") && store.SaveCalls == 0,
                            "Candidate mode stopped Fail-Closed with gate code and zero secret writes: " + res.LastErrorCode);
                        Check(!controller.LastProvisioningStartedAfterConfirmedHeartbeatStop, "Provisioning start flag remained false on blocked gate");
                    }
                    finally { StopControllerBounded(controller); }
                }
            });

            RunTest("P4.1.1-10.07 Heartbeat shutdown unit proofs: dedicated CTS cancel, full completion before stream use, timeout closes stream and runs no provisioning", () =>
            {
                // Case A: dedicated hbCts cancels delay, heartbeat finishes its async cleanup fully, and StopHeartbeatAndProvisionAsync runs provisioning AFTER that.
                var client = new AddInCandidateClient(new AddInSessionState(NewLowerGuid(), null), new P411FourStateSecretStore { State = CredentialItemStatus.NotFound },
                    new AddInCandidateOptions { CandidatePipeName = P411AddInCandPipe(), HeartbeatShutdownTimeout = TimeSpan.FromSeconds(2) });

                using (var hbCts = new CancellationTokenSource())
                {
                    bool delayCancelledByDedicatedCts = false;
                    bool hbWorkFullyFinished = false;
                    Task hbTask = Task.Run(async () =>
                    {
                        try { await Task.Delay(TimeSpan.FromSeconds(30), hbCts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { delayCancelledByDedicatedCts = hbCts.IsCancellationRequested; }
                        await Task.Delay(70).ConfigureAwait(false); // simulated slow post-cancel cleanup of heartbeat writer
                        hbWorkFullyFinished = true;
                    });

                    var tracking = new P411TrackingStream();
                    var sw = Stopwatch.StartNew();
                    ProvisioningClientResult provRes = client.StopHeartbeatAndProvisionAsync(
                        tracking, hbCts, hbTask,
                        new AddInCandidateOptions { HeartbeatShutdownTimeout = TimeSpan.FromSeconds(2) },
                        new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).GetAwaiter().GetResult();
                    sw.Stop();

                    Check(delayCancelledByDedicatedCts, "Dedicated heartbeat CTS actually cancelled (separate from session/exchange token)");
                    Check(hbWorkFullyFinished && hbTask.Status == TaskStatus.RanToCompletion, "Heartbeat task reached FULL RanToCompletion before provisioning ran");
                    Check(client.LastProvisioningStartedAfterConfirmedHeartbeatStop, "Provisioning start flag set ONLY after confirmed clean heartbeat stop");
                    Check(!provRes.Success && provRes.ErrorCode == "PairingTransportClosed", "Provisioning started and wrote ClientHello to tracking stream (then hit MemoryStream EOF)");
                    Check(tracking.WriteCalls > 0 && tracking.Length > 0 && !tracking.WasDisposed, "Provisioning DID write ClientHello after clean heartbeat stop (stream not closed on clean path)");

                    // Confirm first bytes written into tracking stream decode to ProvisionClientHello (real protocol started after hb stop):
                    byte[] all = tracking.ToArray();
                    int len = all[0] | (all[1] << 8) | (all[2] << 16) | (all[3] << 24);
                    byte[] payload = new byte[len];
                    Array.Copy(all, 4, payload, 0, len);
                    var env = PilProvisioningCodec.Decode(payload);
                    Check(env.MessageKind == PilProvisioningMessageKinds.ClientHello, "First provisioning bytes after heartbeat completion are ProvisionClientHello");
                }

                // Case B: heartbeat task ignores cancellation and never completes in bound -> close connection, 0 provisioning bytes, Fail-Closed.
                using (var hbCts2 = new CancellationTokenSource())
                using (var release = new ManualResetEventSlim(false))
                {
                    Task stuckHb = Task.Factory.StartNew(() => { release.Wait(TimeSpan.FromSeconds(10)); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    var trackingTimeout = new P411TrackingStream();
                    var swTimeout = Stopwatch.StartNew();
                    ProvisioningClientResult resTimeout = client.StopHeartbeatAndProvisionAsync(
                        trackingTimeout, hbCts2, stuckHb,
                        new AddInCandidateOptions { HeartbeatShutdownTimeout = TimeSpan.FromMilliseconds(150) },
                        CancellationToken.None).GetAwaiter().GetResult();
                    swTimeout.Stop();

                    bool wasStillIncompleteAtReturn = !stuckHb.IsCompleted;
                    release.Set(); // unblock helper thread now

                    Check(wasStillIncompleteAtReturn, "Timeout path returned BEFORE heartbeat task finished (not Task.WhenAny continuation on completion)");
                    Check(!resTimeout.Success && resTimeout.ErrorCode == "HeartbeatShutdownTimeout", "Heartbeat shutdown timeout returns Fail-Closed HeartbeatShutdownTimeout");
                    Check(trackingTimeout.WasDisposed, "Connection stream was CLOSED on heartbeat timeout (Fail-Closed)");
                    Check(trackingTimeout.WriteCalls == 0 && !client.LastProvisioningStartedAfterConfirmedHeartbeatStop, "ZERO provisioning bytes written and provisioning never started on heartbeat timeout");
                    Check(swTimeout.ElapsedMilliseconds < 2000, "Heartbeat shutdown timeout respected bounded time (" + swTimeout.ElapsedMilliseconds + " ms)");

                    // Also static helper direct check:
                    using (var hbCts3 = new CancellationTokenSource())
                    {
                        Task stuck3 = Task.Factory.StartNew(() => { release.Wait(TimeSpan.FromSeconds(5)); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                        release.Reset();
                        bool closed = false;
                        bool ok = AddInCandidateClient.StopHeartbeatBeforeProvisioningAsync(hbCts3, stuck3, TimeSpan.FromMilliseconds(100), () => { closed = true; }).GetAwaiter().GetResult();
                        release.Set();
                        Check(!ok && closed, "Static StopHeartbeatBeforeProvisioningAsync returns false and invokes close callback on timeout");
                    }
                }

                // Case C: heartbeat task faults (not RanToCompletion) -> not accepted as clean stop, provisioning never runs.
                using (var hbCts4 = new CancellationTokenSource())
                {
                    Task faultedHb = Task.FromException(new IOException("Simulated heartbeat write failure"));
                    var trackingFault = new P411TrackingStream();
                    ProvisioningClientResult resFault = client.StopHeartbeatAndProvisionAsync(
                        trackingFault, hbCts4, faultedHb,
                        new AddInCandidateOptions { HeartbeatShutdownTimeout = TimeSpan.FromSeconds(1) },
                        CancellationToken.None).GetAwaiter().GetResult();
                    Check(!resFault.Success && trackingFault.WasDisposed && trackingFault.WriteCalls == 0, "Faulted heartbeat task never treated as clean stop; stream closed, no provisioning");
                }

                // Case D: heartbeat completed cleanly, but secret gate became Unavailable before provisioning -> provisioning never runs, 0 stream writes.
                using (var hbCts5 = new CancellationTokenSource())
                {
                    Task doneHb = Task.Run(() => { });
                    doneHb.GetAwaiter().GetResult();
                    var secGateStore = new P411FourStateSecretStore { State = CredentialItemStatus.Unavailable };
                    var clientGate = new AddInCandidateClient(new AddInSessionState(NewLowerGuid(), null), secGateStore,
                        new AddInCandidateOptions { CandidatePipeName = P411AddInCandPipe() });
                    var trackingGate = new P411TrackingStream();
                    ProvisioningClientResult resGate = clientGate.StopHeartbeatAndProvisionAsync(
                        trackingGate, hbCts5, doneHb, new AddInCandidateOptions(), CancellationToken.None).GetAwaiter().GetResult();
                    Check(!resGate.Success && resGate.ErrorCode == "SecretStoreUnavailable" && trackingGate.WriteCalls == 0,
                        "Secret gate Unavailable after heartbeat stop blocks provisioning with zero stream writes");
                }
            });

            RunTest("P4.1.1-10.08 Wire-level net48 integration: heartbeats flow before approval, zero heartbeats after provisioning starts, mode stops", () =>
            {
                string candPipe = P411AddInCandPipe();
                string aid = NewLowerGuid();
                byte[] secret32 = RandomSecret32Bytes();
                var addInStore = new AddInFakeSecretStore();
                AddInRuntimeController controller = StartUnprovisionedControllerWithStore(NewTestPipe("AddIn"), aid, addInStore, new FakeCadStatusSource());

                int heartbeatsBeforeApproval = 0;
                int heartbeatsAfterProvStart = 0;
                bool sawClientHello = false;

                Task<string> serverTask = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    using (NamedPipeServerStream server = Net48PipeFactory.CreateServer(candPipe))
                    {
                        await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                        PairingCandidateEnvelope hello = await PairingCandidateCodec.ReadAsync(server, cts.Token).ConfigureAwait(false);
                        if (hello == null || hello.Kind != PairingCandidateMessageKinds.CandidateHello) return "BadHello";

                        // Collect at least one heartbeat before approval (proves heartbeats were active on held connection):
                        using (var hbCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                        {
                            hbCts.CancelAfter(TimeSpan.FromSeconds(3));
                            while (heartbeatsBeforeApproval < 2)
                            {
                                PairingCandidateEnvelope hb = await PairingCandidateCodec.ReadAsync(server, hbCts.Token).ConfigureAwait(false);
                                if (hb != null && hb.Kind == PairingCandidateMessageKinds.CandidateHeartbeat) heartbeatsBeforeApproval++;
                            }
                        }

                        await PairingCandidateCodec.WriteAsync(server, new PairingCandidateEnvelope
                        {
                            Version = PairingCandidateCodec.ProtocolVersion,
                            Kind = PairingCandidateMessageKinds.CandidateApproved,
                            AdapterId = hello.AdapterId, AdapterInstanceId = hello.AdapterInstanceId
                        }, cts.Token).ConfigureAwait(false);

                        // Read provisioning frames; classify EVERY raw frame so we can count heartbeats after ClientHello starts:
                        string sid = null, grant = PilCryptoPrimitives.GenerateBase64UrlRandom32(), nonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                        int stage = 0; // 0 wait ClientHello, 1 wait ClientGrant, 2 wait Ack, 3 done
                        while (stage < 3)
                        {
                            byte[] raw = await IpcFraming.ReadFrameAsync(server, cts.Token).ConfigureAwait(false);
                            if (raw == null) return "EOFAtStage" + stage;
                            bool isProv = false;
                            PilProvisioningEnvelope prov = null;
                            try { prov = PilProvisioningCodec.Decode(raw); isProv = true; } catch (InvalidDataException) { }

                            if (isProv && string.Equals(prov.MessageKind, PilProvisioningMessageKinds.ClientHello, StringComparison.Ordinal)) sawClientHello = true;

                            if (!isProv)
                            {
                                PairingCandidateEnvelope cand = PairingCandidateCodec.Decode(raw);
                                if (cand.Kind == PairingCandidateMessageKinds.CandidateHeartbeat && sawClientHello) heartbeatsAfterProvStart++;
                                continue; // tolerate any pre-ClientHello trailing frame, but never after ClientHello (checked by count==0)
                            }

                            if (stage == 0)
                            {
                                if (prov.MessageKind != PilProvisioningMessageKinds.ClientHello) return "ExpectedClientHelloGot" + prov.MessageKind;
                                sid = prov.SessionId;
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.ServerChallenge, SessionId = sid,
                                    AdapterId = aid, AdapterInstanceId = hello.AdapterInstanceId, GrantToken = grant, ServerNonce = nonce
                                }, cts.Token).ConfigureAwait(false);
                                stage = 1;
                            }
                            else if (stage == 1)
                            {
                                if (prov.MessageKind != PilProvisioningMessageKinds.ClientGrant || prov.GrantToken != grant) return "BadClientGrant";
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.DeliverSecret, SessionId = sid,
                                    AdapterId = aid, AdapterInstanceId = hello.AdapterInstanceId,
                                    SecretB64Url = PilCryptoPrimitives.EncodeBase64Url(secret32)
                                }, cts.Token).ConfigureAwait(false);
                                stage = 2;
                            }
                            else if (stage == 2)
                            {
                                if (prov.MessageKind != PilProvisioningMessageKinds.ClientSecretAck || !prov.Saved) return "BadAck";
                                await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.Complete, SessionId = sid,
                                    AdapterId = aid, AdapterInstanceId = hello.AdapterInstanceId,
                                    Status = PilProvisioningMessageKinds.StatusPaired
                                }, cts.Token).ConfigureAwait(false);
                                await Task.Delay(100).ConfigureAwait(false);
                                stage = 3;
                            }
                        }
                        return "OK";
                    }
                });

                try
                {
                    AddInCandidateResult res = controller.StartCandidateMode(new AddInCandidateOptions
                    {
                        CandidatePipeName = candPipe, MaxConnectAttempts = 5, MaxWindowDuration = TimeSpan.FromSeconds(15),
                        ConnectTimeout = TimeSpan.FromSeconds(2), RetryDelay = TimeSpan.FromMilliseconds(100),
                        HeartbeatInterval = TimeSpan.FromMilliseconds(80), HeartbeatShutdownTimeout = TimeSpan.FromSeconds(3),
                        ExchangeTimeout = TimeSpan.FromSeconds(10)
                    }, CancellationToken.None).GetAwaiter().GetResult();

                    Check(serverTask.GetAwaiter().GetResult() == "OK", "Server wire exchange completed cleanly");
                    Check(heartbeatsBeforeApproval >= 1, "Heartbeats flowed on held candidate pipe before CandidateApproved (count=" + heartbeatsBeforeApproval + ")");
                    Check(heartbeatsAfterProvStart == 0, "ZERO heartbeats arrived after provisioning ClientHello started on stream (actual=" + heartbeatsAfterProvStart + ")");
                    Check(controller.LastProvisioningStartedAfterConfirmedHeartbeatStop, "Client confirms provisioning started ONLY after heartbeat shutdown completed");
                    Check(res.Success && res.StopReason == "Provisioned" && !controller.IsCandidateModeRunning, "Provisioning succeeded and candidate mode stopped");
                }
                finally { StopControllerBounded(controller); }
            });
        }
    }
}
