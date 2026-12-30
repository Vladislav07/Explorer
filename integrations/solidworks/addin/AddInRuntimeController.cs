using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Lifecycle and orchestration of production AddIn (created by SwAddinEntry on COM path or directly on STA in offline tests).
    /// Owns AddInSessionState, AddInStaDispatcher (created on caller's STA thread) and AddInPipeServer (T2 pipe server).
    /// Stop() stops pipe loop bounded by closing streams (<= ~2 s internal bound, target <= 3 s) and cancels active work tokens.
    /// Never touches Windows Credential Manager, SQLite, registry or SOLIDWORKS process lifetime.
    /// </summary>
    public sealed class AddInRuntimeController : IDisposable
    {
        private static int _assemblyResolveRegistered;
        private readonly string _pipeName;
        private readonly object _lifecycleGate = new object();

        private AddInStaDispatcher _dispatcher;
        private ICadStatusSource _source;
        private ISecretStore32 _secretStore;
        private CancellationTokenSource _candidateCts;
        private Task<AddInCandidateResult> _candidateTask;
        private AddInCandidateClient _lastCandidateClient;
        private readonly object _candidateStreamGate = new object();
        private Stream _activeCandidateStream;
        private int _started;
        private int _stopped;

        public AddInSessionState Session { get; }
        public AddInPipeServer PipeServer { get; private set; }

        public string PipeName => _pipeName;
        public string State => Session.State;
        public bool IsAuthenticated => Session.IsAuthenticated;
        public bool CanAcceptOperations => Session.CanAcceptOperations;
        public string CurrentHostSessionId => Session.CurrentHostSessionId;
        public int CurrentStaThreadId => _dispatcher != null ? _dispatcher.StaManagedThreadId : 0;
        public bool IsStopped => Volatile.Read(ref _stopped) == 1;

        /// <summary>
        /// Test/offline and internal ctor. In production SwAddinEntry uses defaults (standard pipe name, adapter ID GUID and
        /// secret=null -> Fail-Closed handshake until secret is provisioned by approved future flow; CM is never touched here).
        /// Tests pass explicit isolated pipe name, canonical adapterId and in-memory test secret.
        /// </summary>
        public AddInRuntimeController(string pipeName = null, string adapterId = null, byte[] sharedSecret = null)
        {
            _pipeName = string.IsNullOrWhiteSpace(pipeName) ? PilProtocol.SwAddInPipeName : pipeName;
            string effectiveAdapterId = string.IsNullOrWhiteSpace(adapterId) ? Guid.NewGuid().ToString("D") : adapterId;
            Session = new AddInSessionState(effectiveAdapterId, sharedSecret);
        }

        /// <summary>
        /// Configures the AddIn secret store used for on-demand handshake secret loading and local provisioning.
        /// Tests inject in-memory ISecretStore32 implementations; P-4 never passes a live CM backend in tests.
        /// </summary>
        public void UseSecretStore(ISecretStore32 secretStore)
        {
            if (secretStore == null) throw new ArgumentNullException(nameof(secretStore));
            _secretStore = secretStore;
            Session.SetSecretResolver(id =>
            {
                try { return secretStore.GetSecretAsync(id, CancellationToken.None).GetAwaiter().GetResult(); }
                catch { return null; }
            });
        }

        /// <summary>
        /// Runs the separate local provisioning client against Host's provisioning pipe.
        /// Does NOT start Bridge and does NOT mark session Ready; Ready comes only from subsequent D.1.6 handshake.
        /// </summary>
        public Task<ProvisioningClientResult> ProvisionSecretAsync(string provisioningPipeName, CancellationToken cancellationToken = default(CancellationToken))
        {
            ISecretStore32 store = _secretStore;
            if (store == null)
            {
                return Task.FromResult(new ProvisioningClientResult { Success = false, ErrorCode = "StorageUnavailable", Message = "AddIn secret store is not configured." });
            }
            var client = new AddInProvisioningClient(provisioningPipeName, Session, store);
            return client.ProvisionAsync(cancellationToken);
        }

        /// <summary>
        /// Runs AddIn candidate mode on a background thread pool task (never blocks STA or SOLIDWORKS UI thread).
        /// Only runs when a secret store is configured and no secret is present. Single-flight: repeated calls while
        /// an instance is running return the same Task. Stops completely after successful provisioning.
        /// </summary>
        public Task<AddInCandidateResult> StartCandidateMode(AddInCandidateOptions options = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            ISecretStore32 store = _secretStore;
            if (store == null)
            {
                return Task.FromResult(new AddInCandidateResult { Success = false, StopReason = "StorageUnavailable", LastErrorCode = "StorageUnavailable", Message = "AddIn secret store is not configured." });
            }

            lock (_lifecycleGate)
            {
                if (Volatile.Read(ref _stopped) == 1)
                    return Task.FromResult(new AddInCandidateResult { Success = false, StopReason = "Stopped", LastErrorCode = "OperationCanceled", Message = "Controller is stopped." });

                if (_candidateTask != null && !_candidateTask.IsCompleted)
                    return _candidateTask;

                _candidateCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var client = new AddInCandidateClient(Session, store, options, OnCandidateStreamChanged);
                _lastCandidateClient = client;
                CancellationToken token = _candidateCts.Token;
                _candidateTask = Task.Run(() => client.RunAsync(token));
                return _candidateTask;
            }
        }

        public bool IsCandidateModeRunning
        {
            get
            {
                Task<AddInCandidateResult> t = _candidateTask;
                return t != null && !t.IsCompleted;
            }
        }

        public Task<AddInCandidateResult> CandidateModeTask => _candidateTask;

        public bool LastProvisioningStartedAfterConfirmedHeartbeatStop =>
            _lastCandidateClient != null && _lastCandidateClient.LastProvisioningStartedAfterConfirmedHeartbeatStop;

        private void OnCandidateStreamChanged(Stream s)
        {
            lock (_candidateStreamGate)
            {
                _activeCandidateStream = s;
                bool cancelRequested = Volatile.Read(ref _stopped) == 1
                    || (_candidateCts != null && _candidateCts.IsCancellationRequested);
                if (s != null && cancelRequested)
                {
                    try { s.Dispose(); } catch { }
                    if (ReferenceEquals(_activeCandidateStream, s)) _activeCandidateStream = null;
                }
            }
        }

        /// <summary>
        /// Best-effort local secret deletion on AddIn side; clears in-memory secret/keys so this instance cannot keep using them.
        /// Failure to delete CM copy never touches Host's Revoked status (Host enforces Revoked in PilAdapters).
        /// </summary>
        public async Task<bool> DeleteLocalSecretAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            Session.ClearSharedSecretLocal();
            ISecretStore32 store = _secretStore;
            if (store == null) return false;
            try { return await store.DeleteSecretAsync(Session.AdapterId, cancellationToken).ConfigureAwait(false); }
            catch { return false; }
        }

        public static void EnsureAssemblyResolveRegistered()
        {
            if (Interlocked.CompareExchange(ref _assemblyResolveRegistered, 1, 0) != 0) return;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                string simpleName = new AssemblyName(args.Name).Name;
                if (!string.Equals(simpleName, "SolidPilot.Contracts", StringComparison.Ordinal)) return null;

                string dir = Path.GetDirectoryName(typeof(AddInRuntimeController).Assembly.Location);
                string candidate = Path.Combine(dir, "SolidPilot.Contracts.dll");
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Must be invoked on the main STA thread. Creates the STA dispatcher and pipe server on that thread
        /// and transitions state Uninitialized -> Idle. Never performs any COM calls itself.
        /// </summary>
        public bool StartOnCurrentStaThread(ICadStatusSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("StartOnCurrentStaThread must be called on an STA thread.");
            if (Volatile.Read(ref _stopped) == 1)
                throw new InvalidOperationException("Controller was already stopped.");

            lock (_lifecycleGate)
            {
                if (Volatile.Read(ref _started) == 1) return false;
                _source = source;
                EnsureAssemblyResolveRegistered();
                _dispatcher = new AddInStaDispatcher(); // binds to this STA thread's message loop
                Session.InitializeToIdle();            // Uninitialized -> Idle
                PipeServer = new AddInPipeServer(_pipeName, this);
                PipeServer.Start();
                Volatile.Write(ref _started, 1);
                return true;
            }
        }

        internal async Task<bool> RunSourceStateSyncOnStaAsync(CancellationToken ct)
        {
            if (_source == null || _dispatcher == null) return false;
            bool ok;
            try
            {
                ok = await _dispatcher.InvokeAsync(() =>
                {
                    string failureReason;
                    return _source.VerifyStateForNewSession(out failureReason);
                }, ct).ConfigureAwait(false);
            }
            catch
            {
                ok = false;
            }
            Session.NoteSourceStateSyncOutcome(ok);
            return ok;
        }

        internal void HandleGetCadStatusOnReadThread(AddInPipeServer.ConnectionContext conn, SolidPilot.Contracts.Ipc.IpcEnvelope inner)
        {
            PilGetCadStatusRequestPayload req;
            try { req = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(inner); }
            catch { return; } // malformed inner payload never calls Source

            AddInSessionState.ActiveOperationHandle handle;
            string rejectCode;
            if (!Session.TryStartOperation(req.OperationId, inner.RequestId, out handle, out rejectCode))
            {
                // Refused before execution (Idle / Suspended / single-flight busy) — ICadStatusSource is NOT invoked.
                _ = Task.Run(() => SendTerminalResponseSafeAsync(conn, handle, req.OperationId, inner.RequestId, PilOperationStatuses.Failed, rejectCode, null, false));
                return;
            }

            _ = Task.Run(() => RunOperationWorkerAsync(conn, handle, req.IncludeActiveDocument));
        }

        private async Task RunOperationWorkerAsync(AddInPipeServer.ConnectionContext conn, AddInSessionState.ActiveOperationHandle handle, bool includeActiveDocument)
        {
            CancellationToken opToken = handle.Cts.Token;
            CadStatusSnapshot snapshot = null;
            bool faulted = false;
            bool cancelExceptionSeen = false;

            try
            {
                // Background worker awaits STA execution — it NEVER blocks the STA thread and never calls Source off-STA.
                snapshot = await _dispatcher.InvokeAsync(() => _source.GetStatusSnapshot(opToken, includeActiveDocument), opToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelExceptionSeen = true;
            }
            catch (Exception)
            {
                faulted = true;
            }

            try
            {
                bool cancelled = cancelExceptionSeen || opToken.IsCancellationRequested;
                bool stillCurrent = Session.IsHandleSessionCurrent(handle, conn.Generation, !conn.IsClosed);

                if (cancelled)
                {
                    if (stillCurrent && Session.TrySetOperationTerminalStatus(handle, PilOperationStatuses.Cancelled))
                    {
                        await SendTerminalResponseSafeAsync(conn, handle, handle.OperationId, handle.RequestId, PilOperationStatuses.Cancelled, null, null, false).ConfigureAwait(false);
                        Session.NoteCancelledResponseSent();
                    }
                    else
                    {
                        // Link lost / session replaced: cancellation suppresses any post-work action, write or retry.
                        Session.ClearActiveOperation(handle);
                        Session.NotePostLossActionSuppressed();
                        return;
                    }
                }
                else if (faulted || snapshot == null)
                {
                    if (stillCurrent && Session.TrySetOperationTerminalStatus(handle, PilOperationStatuses.Failed))
                    {
                        await SendTerminalResponseSafeAsync(conn, handle, handle.OperationId, handle.RequestId, PilOperationStatuses.Failed, PilErrorCodes.OperationException, null, false).ConfigureAwait(false);
                    }
                    else
                    {
                        Session.ClearActiveOperation(handle);
                        Session.NotePostLossActionSuppressed();
                        return;
                    }
                }
                else
                {
                    if (stillCurrent && Session.TrySetOperationTerminalStatus(handle, PilOperationStatuses.Completed))
                    {
                        await SendTerminalResponseSafeAsync(conn, handle, handle.OperationId, handle.RequestId, PilOperationStatuses.Completed, null, snapshot, true).ConfigureAwait(false);
                        Session.NoteCompletedResponseSent();
                    }
                    else
                    {
                        // E.g. uninterruptible step returned after link loss: AddIn performs NO post-step action.
                        Session.ClearActiveOperation(handle);
                        Session.NotePostLossActionSuppressed();
                        return;
                    }
                }

                Session.ClearActiveOperation(handle);
            }
            catch
            {
                Session.ClearActiveOperation(handle);
            }
        }

        private async Task SendTerminalResponseSafeAsync(
            AddInPipeServer.ConnectionContext conn,
            AddInSessionState.ActiveOperationHandle handle,
            string operationId,
            string requestId,
            string status,
            string errorCode,
            CadStatusSnapshot snapshot,
            bool includeDocumentFields)
        {
            if (conn == null || conn.IsClosed || PipeServer == null) return;
            try
            {
                var dto = new PilGetCadStatusResponsePayload
                {
                    OperationId = operationId,
                    Status = status,
                    ModelStateUnknown = string.Equals(status, PilOperationStatuses.Failed, StringComparison.Ordinal),
                    CompletedUtc = DateTime.UtcNow.ToString("o"),
                    ErrorCode = errorCode
                };
                if (snapshot != null)
                {
                    dto.SwRevision = snapshot.SwRevision;
                    dto.SwProcessId = snapshot.SwProcessId;
                    dto.StartupCompleted = snapshot.StartupCompleted;
                    dto.CommandInProgress = snapshot.CommandInProgress;
                    dto.ActiveDocumentTitle = snapshot.ActiveDocumentTitle;
                    dto.ActiveDocumentKind = snapshot.ActiveDocumentKind;
                    dto.ActiveDocumentSaveFlag = snapshot.ActiveDocumentSaveFlag;
                }

                byte[] bytes = Session.CreateProtectedDtoBytes(PilMessageTypes.PilGetCadStatusResponse, requestId, dto);
                await PipeServer.WriteRawFrameAsync(conn, bytes).ConfigureAwait(false);
            }
            catch
            {
                // Session/transport closed concurrently -> never retry, never write to another connection.
            }
        }

        /// <summary>
        /// Stops intake, cancels active work and stops pipe server bounded (stream disposal unblocks net48 reads).
        /// Never blocks on STA message pump and never calls CloseDoc/ExitApp/COM.
        /// </summary>
        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            CancellationTokenSource cts = _candidateCts;
            if (cts != null) { try { cts.Cancel(); } catch { } }
            lock (_candidateStreamGate)
            {
                if (_activeCandidateStream != null)
                {
                    try { _activeCandidateStream.Dispose(); } catch { }
                    _activeCandidateStream = null;
                }
            }
            try { Session.BeginStopping(); } catch { }
            AddInPipeServer ps = PipeServer;
            if (ps != null)
            {
                try { ps.Stop(TimeSpan.FromSeconds(2)); } catch { }
            }
            try { if (_dispatcher != null) _dispatcher.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
