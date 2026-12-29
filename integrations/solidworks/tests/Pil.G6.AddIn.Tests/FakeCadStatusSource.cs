using System;
using System.Collections.Generic;
using System.Threading;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal enum FakeWorkMode
    {
        Normal = 0,
        CooperativeCancellable = 1,
        NonCancellableStep = 2
    }

    /// <summary>
    /// In-memory test CAD status source. Records ManagedThreadId and ApartmentState on every call so tests verify
    /// STA execution on the main STA thread (never on the background pipe thread). Never touches COM or SOLIDWORKS.
    /// </summary>
    internal sealed class FakeCadStatusSource : ICadStatusSource
    {
        private readonly object _sync = new object();
        private int _getStatusCallCount;
        private int _stateSyncCallCount;
        private readonly HashSet<int> _statusThreadIds = new HashSet<int>();
        private readonly ManualResetEventSlim _uninterruptibleGate = new ManualResetEventSlim(false);
        private int _enteredUninterruptible;

        public FakeWorkMode Mode { get; set; } = FakeWorkMode.Normal;
        public int ExpectedStaThreadId { get; set; }
        public bool StateSyncResult { get; set; } = true;
        public int CancellableLoopMaxMs { get; set; } = 15000;

        public string FakeRevision { get; set; } = "fake-sw-revision-2019-test";
        public string FakeDocumentTitle { get; set; } = "FakePart.SLDPRT";

        public int GetStatusCallCount => Volatile.Read(ref _getStatusCallCount); // ExecutionCount
        public int StateSyncCallCount => Volatile.Read(ref _stateSyncCallCount);
        public bool EnteredUninterruptibleStep => Volatile.Read(ref _enteredUninterruptible) == 1;
        public bool SawCancellationInSource { get; private set; }
        public bool TokenCancelledCallbackFired { get; private set; }
        public int LastManagedThreadId { get; private set; }
        public ApartmentState LastApartmentState { get; private set; }
        public int LastStateSyncManagedThreadId { get; private set; }
        public bool AllCallsOnExpectedSta { get; private set; } = true;
        public string ActiveDocumentKindLastRequested { get; private set; }

        public CadStatusSnapshot GetStatusSnapshot(CancellationToken cancellationToken, bool includeActiveDocument)
        {
            int tid = Thread.CurrentThread.ManagedThreadId;
            ApartmentState ap = Thread.CurrentThread.GetApartmentState();

            lock (_sync)
            {
                _getStatusCallCount++;
                _statusThreadIds.Add(tid);
                LastManagedThreadId = tid;
                LastApartmentState = ap;
                ActiveDocumentKindLastRequested = includeActiveDocument ? "include-doc" : "no-doc";
                if (ExpectedStaThreadId != 0 && tid != ExpectedStaThreadId) AllCallsOnExpectedSta = false;
                if (ap != ApartmentState.STA) AllCallsOnExpectedSta = false;
            }

            using (cancellationToken.Register(delegate { lock (_sync) { TokenCancelledCallbackFired = true; } }))
            {
                if (Mode == FakeWorkMode.CooperativeCancellable)
                {
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(CancellableLoopMaxMs);
                    while (DateTime.UtcNow < deadline)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            SawCancellationInSource = true;
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        Thread.Sleep(15);
                    }
                    SawCancellationInSource = true;
                    cancellationToken.ThrowIfCancellationRequested();
                }
                else if (Mode == FakeWorkMode.NonCancellableStep)
                {
                    Volatile.Write(ref _enteredUninterruptible, 1);
                    // Uninterruptible synchronous step: does NOT obey cancellation until released by the test.
                    _uninterruptibleGate.Wait(TimeSpan.FromSeconds(12));
                }
            }

            return new CadStatusSnapshot
            {
                SwRevision = FakeRevision,
                SwProcessId = 777001,
                StartupCompleted = true,
                CommandInProgress = false,
                ActiveDocumentTitle = includeActiveDocument ? FakeDocumentTitle : null,
                ActiveDocumentKind = includeActiveDocument ? "Part" : null,
                ActiveDocumentSaveFlag = includeActiveDocument ? (bool?)false : null
            };
        }

        public bool VerifyStateForNewSession(out string failureReason)
        {
            lock (_sync)
            {
                _stateSyncCallCount++;
                LastStateSyncManagedThreadId = Thread.CurrentThread.ManagedThreadId;
            }
            failureReason = StateSyncResult ? null : "Fake source state sync configured to fail.";
            return StateSyncResult;
        }

        public void ReleaseUninterruptibleStep()
        {
            try { _uninterruptibleGate.Set(); } catch { }
        }

        public void ResetForNextCommandMode(FakeWorkMode mode)
        {
            Mode = mode;
            lock (_sync)
            {
                TokenCancelledCallbackFired = false;
                SawCancellationInSource = false;
            }
            try { _uninterruptibleGate.Reset(); } catch { }
            Volatile.Write(ref _enteredUninterruptible, 0);
        }

        public int DistinctStatusThreadCount()
        {
            lock (_sync) return _statusThreadIds.Count;
        }
    }
}
