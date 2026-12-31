using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SolidPilot.ApplicationHost.Diagnostics
{
    /// <summary>
    /// Result of DiagnosticLogger.FlushDiagnostics (lives in ApplicationHost assembly, NOT part of public Contracts).
    /// Unchanged from P-8.6.1 / P-8.6.2 / P-8.6.3 (names and numeric values preserved for compatibility).
    /// </summary>
    public enum FlushDiagnosticsResult
    {
        Success = 0,
        WriteError = 1,
        Timeout = 2,
        DirectoryUnavailable = 3,
        WriterUnavailable = 4,
        MutexUnavailable = 5,
        EventsDropped = 6
    }

    /// <summary>
    /// Minimal local diagnostic journal. Bounded queue (DropNewest), fail-closed named mutex, background writer.
    /// P-8.6.4 attempt registration and resolution semantics:
    /// - Single linearization point of an attempt under lock(Sync): seq = ++_lastRegisteredAttemptSeq + OpenAttempts.Add(seq).
    /// - Flush captures attemptBoundary under the SAME lock(Sync) and cannot return Success while any attempt with
    ///   seq &lt;= attemptBoundary remains in OpenAttempts (unresolved). Waits bounded by timeout (Timeout on expiry).
    /// - Every registered attempt gets EXACTLY ONE outcome via CompleteAttemptLocked (guarded by OpenAttempts.Remove):
    ///   Written, Dropped, or Failure (WriteError/DirectoryUnavailable/MutexUnavailable). WriterLoop, DropNewest and
    ///   exception finally all close through this single method — double accounting is structurally impossible.
    /// - OpenAttempts stores ONLY currently unresolved attempts (bounded by queue capacity + in-flight callers), and
    ///   outcome history is kept as O(1) monotonic minimums per outcome category (sticky historical semantics unchanged).
    /// </summary>
    public static class DiagnosticLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const string LogFileName = "host-diagnostics.log";
        public const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        public const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";

        private const int MaxQueueCapacity = 4096;
        private const int MaxBatchSize = 256;
        private const int EnqueueLockTimeoutMilliseconds = 10;
        private const int MutexWaitTimeoutMilliseconds = 1500;
        private const int WriterIdleWaitMilliseconds = 100; // periodic wake for lock-free deferred attempt closures

        private enum AttemptOutcome
        {
            Written = 0,
            Dropped = 1,
            WriteError = 2,
            DirectoryUnavailable = 3,
            MutexUnavailable = 4
        }

        private sealed class PendingLine
        {
            public readonly byte[] Bytes;
            public readonly long AttemptSeq;

            public PendingLine(byte[] bytes, long attemptSeq)
            {
                Bytes = bytes;
                AttemptSeq = attemptSeq;
            }
        }

        private static readonly object Sync = new object();
        private static readonly Queue<PendingLine> PendingLines = new Queue<PendingLine>();

        // ONLY currently open (registered but unresolved) attempts, sorted by attemptSeq. Guarded by lock(Sync).
        // Removed from this set ONLY inside CompleteAttemptLocked when its outcome is registered (atomically with
        // updating the outcome minimum and counter for that attempt).
        private static readonly SortedSet<long> OpenAttempts = new SortedSet<long>();
        private static long _lastRegisteredAttemptSeq;

        // Lock-free queue of (attemptSeq, outcome) for registered attempts whose closure could not take Sync
        // within bounded TryEnter timeout. Writers never block on Sync for these; WriterLoop registers outcomes.
        private static readonly ConcurrentQueue<KeyValuePair<long, AttemptOutcome>> PendingAttemptCloses =
            new ConcurrentQueue<KeyValuePair<long, AttemptOutcome>>();

        // O(1) sticky minimums of attemptSeq per outcome category (long.MaxValue = never occurred).
        // Never reset, never consumed by Flush.
        private static long _minDropAttemptSeq = long.MaxValue;
        private static long _minWriteErrorAttemptSeq = long.MaxValue;
        private static long _minDirUnavailableAttemptSeq = long.MaxValue;
        private static long _minMutexFailureAttemptSeq = long.MaxValue;

        // Non-readonly private field so isolated tests can inject an encoding fault via reflection to verify
        // exception/finally handling on the real Write path. Production behavior is identical.
        private static UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Private thread-start delegate (default calls Thread.Start()). Not public API; enables deterministic startup-failure injection in tests.
        private static Action<Thread> WriterThreadStarter = delegate(Thread t) { t.Start(); };

        private static long _enqueuedCount;
        private static long _completedCount;
        private static long _writtenCount;
        private static long _writeFailedCount;
        private static long _mutexFailureCount;
        private static long _droppedCount;
        private static long _abandonedMutexCount;

        // Informational last-observed failure kind only; NEVER read by FlushDiagnostics.
        private static int _lastFailureKindValue = (int)FlushDiagnosticsResult.Success;

        private static bool _writerStarted;
        private static Thread _writerThread;
        private static Mutex _writeMutex;

        static DiagnosticLogger()
        {
            try
            {
                _writeMutex = new Mutex(false, @"Local\SolidPilot.DiagnosticLogger.Write.v1");
            }
            catch
            {
                _writeMutex = null;
            }

            try
            {
                AppDomain.CurrentDomain.ProcessExit += delegate { FlushDiagnostics(1500); };
            }
            catch { }
        }

        /// <summary>
        /// Unified per-process log directory resolution (same rules across Host, Bridge and AddIn):
        /// - SOLIDPILOT_DIAGNOSTICS_DIR set and valid absolute path -> use ONLY that directory;
        /// - SOLIDPILOT_DIAGNOSTICS_DIR set but empty/invalid -> null (no-op write, NEVER fallback to user logs);
        /// - SOLIDPILOT_TEST_ISOLATION == "1" and no valid override -> null (test isolation not configured, no-op write);
        /// - neither set -> default user directory %LOCALAPPDATA%\SolidPilot\logs (unchanged production default).
        /// </summary>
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

            if (string.Equals(
                Environment.GetEnvironmentVariable(TestIsolationEnvironmentVariable),
                "1",
                StringComparison.Ordinal))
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

        public static long EnqueuedCount { get { return Interlocked.Read(ref _enqueuedCount); } }
        public static long WrittenCount { get { return Interlocked.Read(ref _writtenCount); } }
        public static long WriteFailedCount { get { return Interlocked.Read(ref _writeFailedCount); } }
        public static long MutexFailureCount { get { return Interlocked.Read(ref _mutexFailureCount); } }
        public static long DroppedCount { get { return Interlocked.Read(ref _droppedCount); } }
        public static long AbandonedMutexCount { get { return Interlocked.Read(ref _abandonedMutexCount); } }
        public static int PendingCount { get { lock (Sync) { return PendingLines.Count; } } }

        /// <summary>Informational last observed failure kind (diagnostic only; FlushDiagnostics never depends on it).</summary>
        public static FlushDiagnosticsResult LastFailureKind
        {
            get { return (FlushDiagnosticsResult)Volatile.Read(ref _lastFailureKindValue); }
        }

        public static void Write(string eventName, string category, int? statusCode, string detail)
        {
            try
            {
                string dir = ResolveLogDirectory();
                if (dir == null) return; // fail-closed isolation no-op: never user directory

                // Step 1: atomic attempt registration under lock(Sync) (linearization point).
                long attemptSeq = RegisterAttempt();
                if (attemptSeq < 0)
                {
                    // Attempt was registered and already closed with a sticky Failure outcome (writer start failed). Do not reprocess.
                    return;
                }
                if (attemptSeq == 0)
                {
                    // Bounded registration lock timeout: attempt NOT registered (no seq, not in OpenAttempts),
                    // so it never belongs to any Flush boundary. Loss accounted safely via atomic counter without Sync.
                    Interlocked.Increment(ref _droppedCount);
                    Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);
                    return;
                }

                // Step 2: format + enqueue/drop under try/finally that guarantees an outcome for any exception
                // after registration (never leaves a registered attempt open).
                RunRegisteredAttempt(attemptSeq, eventName, category, statusCode, detail);
            }
            catch
            {
                // Diagnostic logging must never crash application operations. Registered attempts are closed
                // by RunRegisteredAttempt's finally before reaching here.
            }
        }

        // Linearization point of registration, guarded by lock(Sync) taken with bounded TryEnter (F-01 fix).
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
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteError);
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

        private static void RunRegisteredAttempt(long attemptSeq, string eventName, string category, int? statusCode, string detail)
        {
            bool outcomeHandled = false;
            try
            {
                string safeDetail = Sanitize(detail);
                string detailSuffix = safeDetail.Length > 0 ? "; " + safeDetail : string.Empty;
                string line = string.Format(
                    "{0:O}\t{1}\tcat={2}\tstatus={3}\tcomponent=ApplicationHost; pid={4}{5}{6}",
                    DateTime.UtcNow,
                    Sanitize(eventName),
                    Sanitize(category),
                    statusCode.HasValue ? statusCode.Value.ToString() : "-",
                    Environment.ProcessId,
                    detailSuffix,
                    Environment.NewLine);

                byte[] bytes = Utf8NoBom.GetBytes(line);

                // Enqueue into bounded queue (attempt stays open until WriterLoop closes it) or immediate DropNewest
                // (closed right here under the same lock). Returns true when queue now owns closure OR Drop was closed.
                TryEnqueueRegistered(bytes, attemptSeq);
                outcomeHandled = true; // either enqueued (writer owns completion) or Drop completed synchronously
            }
            catch
            {
                // Fall through to finally: outcomeHandled stays false, failure outcome will be registered once.
            }
            finally
            {
                if (!outcomeHandled)
                {
                    CloseFailedAttemptSafe(attemptSeq);
                }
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
                    // Cannot enqueue within bounded lock wait -> register Drop for this registered attempt.
                    CloseDropAttemptWithLock(attemptSeq);
                    return false;
                }

                if (!EnsureWriterStartedLocked())
                {
                    // Writer could not be started while Sync is held: close this attempt as Failure immediately (never queue for a missing writer).
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteError);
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
                return true; // attempt remains in OpenAttempts until WriterLoop records its outcome
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // F-02 fix: never falls back to an unbounded lock(Sync). Uses bounded TryEnter; if Sync is still unavailable,
        // KEEPS the attempt open in OpenAttempts (so Flush still treats it as unresolved and never reports false Success)
        // and defers outcome registration via lock-free PendingAttemptCloses (drained by background WriterLoop).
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
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteError);
                    Monitor.PulseAll(Sync);
                }
                else
                {
                    PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteError));
                }
            }
            catch
            {
                try { PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteError)); } catch { }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // SINGLE place that updates outcome counters/minimums and removes attempt from OpenAttempts.
        // MUST be called under lock(Sync). Returns false without touching counters if already closed (no double accounting).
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
                    Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);
                    break;

                case AttemptOutcome.WriteError:
                    Interlocked.Increment(ref _writeFailedCount);
                    if (attemptSeq < _minWriteErrorAttemptSeq) _minWriteErrorAttemptSeq = attemptSeq;
                    Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.WriteError);
                    break;

                case AttemptOutcome.DirectoryUnavailable:
                    Interlocked.Increment(ref _writeFailedCount);
                    if (attemptSeq < _minDirUnavailableAttemptSeq) _minDirUnavailableAttemptSeq = attemptSeq;
                    Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.DirectoryUnavailable);
                    break;

                case AttemptOutcome.MutexUnavailable:
                    Interlocked.Increment(ref _mutexFailureCount);
                    if (attemptSeq < _minMutexFailureAttemptSeq) _minMutexFailureAttemptSeq = attemptSeq;
                    Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.MutexUnavailable);
                    break;
            }

            Interlocked.Increment(ref _completedCount);
            return true;
        }

        /// <summary>
        /// Bounded barrier flush. Captures attemptBoundary under lock(Sync) — the SAME lock used to register attempts.
        /// Cannot return Success until NO attempt with attemptSeq &lt;= attemptBoundary remains unresolved in OpenAttempts
        /// (and no sticky failure/drop minimum in its boundary). Waits bounded by timeoutMilliseconds; on timeout or
        /// unavailable writer returns a non-Success result. Never consumes or alters shared failure minimums.
        /// Performs NO file I/O itself.
        /// </summary>
        public static FlushDiagnosticsResult FlushDiagnostics(int timeoutMilliseconds = 2000)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                Stopwatch sw = Stopwatch.StartNew();

                long attemptBoundary;
                lock (Sync)
                {
                    attemptBoundary = _lastRegisteredAttemptSeq;
                }

                while (true)
                {
                    lock (Sync)
                    {
                        if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                        {
                            return EvaluateBoundaryLocked(attemptBoundary);
                        }
                    }

                    Thread wt = _writerThread;
                    if (_writerStarted && (wt == null || !wt.IsAlive))
                    {
                        return FlushDiagnosticsResult.WriterUnavailable;
                    }

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        lock (Sync)
                        {
                            if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                            {
                                return EvaluateBoundaryLocked(attemptBoundary);
                            }
                        }
                        return FlushDiagnosticsResult.Timeout; // unresolved attempts remain -> NEVER Success
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        if (HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                        {
                            Monitor.Wait(Sync, waitMs);
                        }
                    }
                }
            }
            catch
            {
                return FlushDiagnosticsResult.WriteError;
            }
        }

        // Must be called under lock(Sync).
        private static bool HasUnresolvedAttemptInBoundaryLocked(long attemptBoundary)
        {
            return OpenAttempts.Count > 0 && OpenAttempts.Min <= attemptBoundary;
        }

        // Must be called under lock(Sync), only when no unresolved attempt <= attemptBoundary exists.
        // Preserved P-8.6.3 priority order of failure categories and sticky boundary semantics.
        private static FlushDiagnosticsResult EvaluateBoundaryLocked(long attemptBoundary)
        {
            if (_minWriteErrorAttemptSeq <= attemptBoundary) return FlushDiagnosticsResult.WriteError;
            if (_minDirUnavailableAttemptSeq <= attemptBoundary) return FlushDiagnosticsResult.DirectoryUnavailable;
            if (_minMutexFailureAttemptSeq <= attemptBoundary) return FlushDiagnosticsResult.MutexUnavailable;
            if (_minDropAttemptSeq <= attemptBoundary) return FlushDiagnosticsResult.EventsDropped;
            return FlushDiagnosticsResult.Success;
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
                    Name = "SolidPilot.DiagnosticLogger.Writer"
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
                // 1) Drain lock-free deferred attempt closures (produced by writers that timed out on Sync TryEnter).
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
                        // Bounded wait so deferred closures are checked even when Pulse was not possible.
                        Monitor.Wait(Sync, WriterIdleWaitMilliseconds);
                        continue;
                    }

                    int take = PendingLines.Count < MaxBatchSize ? PendingLines.Count : MaxBatchSize;
                    batch = new List<PendingLine>(take);
                    for (int i = 0; i < take; i++)
                    {
                        batch.Add(PendingLines.Dequeue());
                    }
                }

                AttemptOutcome outcome;
                try
                {
                    int raw = WriteBatchToFile(batch);
                    outcome = raw == 0
                        ? AttemptOutcome.Written
                        : (raw == 2
                            ? AttemptOutcome.MutexUnavailable
                            : (raw == 3 ? AttemptOutcome.DirectoryUnavailable : AttemptOutcome.WriteError));
                }
                catch
                {
                    outcome = AttemptOutcome.WriteError;
                }

                // Close each attempt in this batch EXACTLY ONCE through CompleteAttemptLocked (guarded by OpenAttempts.Remove).
                // Also publishes each minimum and counter atomically with removal under lock(Sync), then wakes all Flush calls.
                lock (Sync)
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        CompleteAttemptLocked(batch[i].AttemptSeq, outcome);
                    }
                    Monitor.PulseAll(Sync);
                }
            }
        }

        // 0 = written, 1 = file write error, 2 = mutex unavailable (never written without ownership), 3 = directory null/unavailable
        private static int WriteBatchToFile(List<PendingLine> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return 3;

            if (_writeMutex == null) return 2; // fail-closed: never write without mutex

            string logPath = Path.Combine(dir, LogFileName);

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
                try
                {
                    mutexHeld = _writeMutex.WaitOne(MutexWaitTimeoutMilliseconds);
                }
                catch (AbandonedMutexException)
                {
                    mutexHeld = true;
                    Interlocked.Increment(ref _abandonedMutexCount);
                }
                catch
                {
                    mutexHeld = false;
                }

                if (!mutexHeld) return 2;

                try
                {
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
                if (mutexHeld)
                {
                    try { _writeMutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string s = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return s.Length > 300 ? s.Substring(0, 300) : s;
        }
    }
}
