using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SolidPilot.ApplicationHost.Diagnostics
{
    /// <summary>
    /// Result of DiagnosticLogger.FlushDiagnostics (lives in ApplicationHost assembly, NOT part of public Contracts).
    /// Unchanged from P-8.6.1 / P-8.6.2 (names and numeric values preserved for compatibility).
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
    /// Minimal local diagnostic journal for technical errors (category, HTTP status, provider error type, error class).
    /// Never writes API keys, Authorization headers or full prompt/conversation content.
    /// Bounded queue (DropNewest), fail-closed named mutex ownership, background writer.
    /// P-8.6.3: outcome history is NOT stored in a fixed ring. Instead, for sticky boundary semantics ([1..enqBoundary]
    /// for enqueued events and [1..attemptBoundary] for DropNewest attempts) only O(1) aggregated monotonic state is kept:
    /// - enqSeq assigned under lock(Sync) strictly on enqueue (contiguous 1,2,3...) + _lastCompletedEnqSeq watermark;
    /// - minimum enqSeq per failure type (WriteError, DirectoryUnavailable, MutexUnavailable);
    /// - monotonic write-attempt counter and minimum attemptSeq among dropped attempts.
    /// No ring to overwrite, fixed memory for arbitrary process lifetime, concurrent/repeated Flush never consume state.
    /// </summary>
    public static class DiagnosticLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const string LogFileName = "host-diagnostics.log";
        public const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        public const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";

        // Bounded queue / writer limits (unchanged from P-8.6.1/P-8.6.2).
        private const int MaxQueueCapacity = 4096;
        private const int MaxBatchSize = 256;
        private const int EnqueueLockTimeoutMilliseconds = 10;
        private const int MutexWaitTimeoutMilliseconds = 1500;

        private enum BatchWriteOutcome
        {
            Written = 0,
            WriteError = 1,
            DirectoryUnavailable = 2,
            MutexUnavailable = 3
        }

        private sealed class PendingLine
        {
            public readonly byte[] Bytes;
            public readonly long EnqSeq;

            public PendingLine(byte[] bytes, long enqSeq)
            {
                Bytes = bytes;
                EnqSeq = enqSeq;
            }
        }

        private static readonly object Sync = new object();
        private static readonly Queue<PendingLine> PendingLines = new Queue<PendingLine>();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Contiguous sequence numbers for ENQUEUED events only (assigned under lock(Sync), step 1).
        private static long _lastEnqueuedSeq;
        // Watermark: all enqueued events with enqSeq <= _lastCompletedEnqSeq finished their write attempt.
        private static long _lastCompletedEnqSeq;

        // Monotonic count of write attempts (dir != null), and minimum attemptSeq among dropped attempts.
        private static long _writeAttempts;
        private static long _minDropAttemptSeq = long.MaxValue;

        // Minimum enqSeq for each failure type of enqueued events (long.MaxValue = never occurred).
        // Sticky historical semantics: these minimums never reset and never turn an old failure into success,
        // while boundaries smaller than the minimum are not contaminated by it.
        private static long _minWriteErrorEnqSeq = long.MaxValue;
        private static long _minDirUnavailableEnqSeq = long.MaxValue;
        private static long _minMutexFailureEnqSeq = long.MaxValue;

        // Monotonic diagnostic counters (Interlocked). WrittenCount is NEVER incremented on failure.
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
            string dir = ResolveLogDirectory();
            if (dir == null) return; // fail-closed isolation no-op: no attempt counted, never user directory

            try
            {
                long attemptSeq = Interlocked.Increment(ref _writeAttempts);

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

                bool lockTaken = false;
                try
                {
                    lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                    if (!lockTaken)
                    {
                        RecordDrop(attemptSeq);
                        return; // bounded enqueue time: never block PIL thread
                    }

                    EnsureWriterStartedLocked();
                    if (PendingLines.Count >= MaxQueueCapacity)
                    {
                        RecordDrop(attemptSeq);
                        Monitor.PulseAll(Sync);
                        return; // DropNewest overflow policy
                    }

                    long enqSeq = ++_lastEnqueuedSeq; // contiguous, monotonic under lock(Sync)
                    PendingLines.Enqueue(new PendingLine(bytes, enqSeq));
                    Interlocked.Increment(ref _enqueuedCount);
                    Monitor.Pulse(Sync);
                }
                finally
                {
                    if (lockTaken) Monitor.Exit(Sync);
                }
            }
            catch
            {
                // Diagnostic logging must never crash application operations.
            }
        }

        /// <summary>
        /// Bounded sequence-bounded barrier flush (unchanged signature and result enum from P-8.6.1/P-8.6.2).
        /// Captures (enqBoundary, attemptBoundary) at entry. Waits up to timeoutMilliseconds until _lastCompletedEnqSeq
        /// reaches enqBoundary, then evaluates failures using sticky boundary semantics (minimum failure sequences
        /// <= boundary). Performs NO file I/O itself and NEVER consumes shared error state.
        /// </summary>
        public static FlushDiagnosticsResult FlushDiagnostics(int timeoutMilliseconds = 2000)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                Stopwatch sw = Stopwatch.StartNew();

                long enqBoundary;
                long attemptBoundary;
                lock (Sync)
                {
                    enqBoundary = _lastEnqueuedSeq;
                    attemptBoundary = Interlocked.Read(ref _writeAttempts);
                }

                while (Interlocked.Read(ref _lastCompletedEnqSeq) < enqBoundary)
                {
                    Thread wt = _writerThread;
                    if (!_writerStarted || wt == null || !wt.IsAlive)
                    {
                        return FlushDiagnosticsResult.WriterUnavailable;
                    }

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        if (Interlocked.Read(ref _lastCompletedEnqSeq) >= enqBoundary) break;
                        return FlushDiagnosticsResult.Timeout;
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        if (Interlocked.Read(ref _lastCompletedEnqSeq) < enqBoundary)
                        {
                            Monitor.Wait(Sync, waitMs);
                        }
                    }
                }

                return EvaluateBoundary(enqBoundary, attemptBoundary);
            }
            catch
            {
                return FlushDiagnosticsResult.WriteError;
            }
        }

        // Deterministic sticky boundary evaluation: a failure type is in this boundary iff its minimum sequence
        // number (of that failure type) is <= boundary. Fixed priority order documented in P-8.6.3 report.
        private static FlushDiagnosticsResult EvaluateBoundary(long enqBoundary, long attemptBoundary)
        {
            if (Interlocked.Read(ref _minWriteErrorEnqSeq) <= enqBoundary)
                return FlushDiagnosticsResult.WriteError;
            if (Interlocked.Read(ref _minDirUnavailableEnqSeq) <= enqBoundary)
                return FlushDiagnosticsResult.DirectoryUnavailable;
            if (Interlocked.Read(ref _minMutexFailureEnqSeq) <= enqBoundary)
                return FlushDiagnosticsResult.MutexUnavailable;
            if (Interlocked.Read(ref _minDropAttemptSeq) <= attemptBoundary)
                return FlushDiagnosticsResult.EventsDropped;

            return FlushDiagnosticsResult.Success;
        }

        private static void RecordDrop(long attemptSeq)
        {
            Interlocked.Increment(ref _droppedCount);
            Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);

            // Atomic minimum update (CAS loop) so concurrent DropNewest producers never overwrite a smaller minimum.
            long currentMin = Interlocked.Read(ref _minDropAttemptSeq);
            while (attemptSeq < currentMin)
            {
                long observed = Interlocked.CompareExchange(ref _minDropAttemptSeq, attemptSeq, currentMin);
                if (observed == currentMin) break;
                currentMin = observed;
            }
        }

        private static void EnsureWriterStartedLocked()
        {
            if (_writerStarted) return;
            _writerStarted = true;
            var t = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "SolidPilot.DiagnosticLogger.Writer"
            };
            _writerThread = t;
            t.Start();
        }

        private static void WriterLoop()
        {
            while (true)
            {
                List<PendingLine> batch;
                lock (Sync)
                {
                    while (PendingLines.Count == 0)
                    {
                        Monitor.Wait(Sync);
                    }

                    int take = PendingLines.Count < MaxBatchSize ? PendingLines.Count : MaxBatchSize;
                    batch = new List<PendingLine>(take);
                    for (int i = 0; i < take; i++)
                    {
                        batch.Add(PendingLines.Dequeue());
                    }
                }

                BatchWriteOutcome outcome;
                try
                {
                    outcome = WriteBatchToFile(batch);
                }
                catch
                {
                    outcome = BatchWriteOutcome.WriteError;
                }

                // F-02 counters strictly reflect actual outcome (Written never incremented on failure).
                if (outcome == BatchWriteOutcome.Written)
                {
                    Interlocked.Add(ref _writtenCount, batch.Count);
                }
                else
                {
                    if (outcome == BatchWriteOutcome.MutexUnavailable)
                    {
                        Interlocked.Add(ref _mutexFailureCount, batch.Count);
                        Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.MutexUnavailable);
                    }
                    else
                    {
                        Interlocked.Add(ref _writeFailedCount, batch.Count);
                        Volatile.Write(
                            ref _lastFailureKindValue,
                            (int)(outcome == BatchWriteOutcome.DirectoryUnavailable
                                ? FlushDiagnosticsResult.DirectoryUnavailable
                                : FlushDiagnosticsResult.WriteError));
                    }
                }
                Interlocked.Add(ref _completedCount, batch.Count);

                lock (Sync)
                {
                    long firstEnqSeq = batch[0].EnqSeq;
                    if (outcome == BatchWriteOutcome.WriteError)
                    {
                        if (firstEnqSeq < _minWriteErrorEnqSeq) _minWriteErrorEnqSeq = firstEnqSeq;
                    }
                    else if (outcome == BatchWriteOutcome.DirectoryUnavailable)
                    {
                        if (firstEnqSeq < _minDirUnavailableEnqSeq) _minDirUnavailableEnqSeq = firstEnqSeq;
                    }
                    else if (outcome == BatchWriteOutcome.MutexUnavailable)
                    {
                        if (firstEnqSeq < _minMutexFailureEnqSeq) _minMutexFailureEnqSeq = firstEnqSeq;
                    }

                    // Published LAST via volatile write after failure minimums -> readers observing this watermark
                    // are guaranteed to see the failure minimums of all completed batches up to this watermark.
                    Volatile.Write(ref _lastCompletedEnqSeq, batch[batch.Count - 1].EnqSeq);
                    Monitor.PulseAll(Sync);
                }
            }
        }

        private static BatchWriteOutcome WriteBatchToFile(List<PendingLine> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return BatchWriteOutcome.DirectoryUnavailable;

            // Fail-closed: never write to shared log without a valid mutex.
            if (_writeMutex == null) return BatchWriteOutcome.MutexUnavailable;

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

                if (!mutexHeld) return BatchWriteOutcome.MutexUnavailable;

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
                    return BatchWriteOutcome.Written;
                }
                catch
                {
                    return BatchWriteOutcome.WriteError;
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
