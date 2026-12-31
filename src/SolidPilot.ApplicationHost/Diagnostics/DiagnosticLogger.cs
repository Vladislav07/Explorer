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
    /// Unchanged from P-8.6.1 (names and numeric values preserved for compatibility).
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
    /// P-8.6.1: bounded queue (DropNewest), fail-closed named mutex ownership (never writes without mutex), separate counters.
    /// P-8.6.2: per-call sequence-boundary flush semantics WITHOUT a shared consumable error watermark. Each write attempt
    /// gets a monotonic sequence number and publishes its actual outcome into a fixed ring. Each Flush snapshots boundarySeq
    /// at entry and accumulates the outcome of seq in [1..boundarySeq] ONLY into its own local state: parallel and repeated
    /// Flush calls never hide errors from each other, and events with seq > boundarySeq never contaminate an earlier Flush.
    /// </summary>
    public static class DiagnosticLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const string LogFileName = "host-diagnostics.log";
        public const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        public const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";

        // Bounded queue / writer limits.
        private const int MaxQueueCapacity = 4096;
        private const int MaxBatchSize = 256;
        private const int EnqueueLockTimeoutMilliseconds = 10;
        private const int MutexWaitTimeoutMilliseconds = 1500;

        // Per-sequence outcome ring (seqlock-published by sequence tag).
        private const int OutcomeRingCapacity = 32768;
        private const int OutcomeNone = 0;
        private const int OutcomeWritten = 1;
        private const int OutcomeWriteError = 2;
        private const int OutcomeDirectoryUnavailable = 3;
        private const int OutcomeMutexUnavailable = 4;
        private const int OutcomeDropped = 5;

        private enum BatchWriteOutcome
        {
            // Numeric values intentionally match ring outcome codes.
            Written = 1,
            WriteError = 2,
            DirectoryUnavailable = 3,
            MutexUnavailable = 4
        }

        private sealed class PendingLine
        {
            public readonly byte[] Bytes;
            public readonly long Seq;

            public PendingLine(byte[] bytes, long seq)
            {
                Bytes = bytes;
                Seq = seq;
            }
        }

        private static readonly object Sync = new object();
        private static readonly Queue<PendingLine> PendingLines = new Queue<PendingLine>();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Monotonic per-process sequence of write requests accepted for logging (dir != null).
        private static long _seqCounter;

        // Outcome ring: a slot is valid for sequence s iff RingSeqTag[s % N] == s and RingOutcome[s % N] != 0.
        private static readonly long[] RingSeqTag = new long[OutcomeRingCapacity];
        private static readonly int[] RingOutcome = new int[OutcomeRingCapacity];

        // Monotonic diagnostic counters (Interlocked). Never used by Flush to decide pass/fail.
        private static long _enqueuedCount;     // events actually enqueued into background queue
        private static long _completedCount;    // events whose write attempt finished (written + failed + mutex-failed)
        private static long _writtenCount;      // events successfully written AND flushed (never incremented on failure)
        private static long _writeFailedCount;  // events failed due to directory unavailable or file I/O error
        private static long _mutexFailureCount; // events NOT written because mutex was unavailable / timed out
        private static long _droppedCount;      // events dropped before enqueue (queue full / enqueue lock timeout)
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
                // Fail-closed: if mutex cannot be created, file writes are NEVER attempted without it.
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

        // Internal diagnostic counters (read-only; not part of Contracts).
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
            if (dir == null) return; // fail-closed isolation no-op: no sequence allocated, never user directory

            long seq = 0;
            bool outcomePublished = false;
            try
            {
                seq = Interlocked.Increment(ref _seqCounter);

                // Lightweight in-memory formatting with call-time UTC timestamp (no file I/O).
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
                        PublishOutcome(seq, OutcomeDropped);
                        outcomePublished = true;
                        Interlocked.Increment(ref _droppedCount);
                        Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);
                        return; // bounded enqueue time: drop rather than block PIL thread
                    }

                    EnsureWriterStartedLocked();
                    if (PendingLines.Count >= MaxQueueCapacity)
                    {
                        PublishOutcome(seq, OutcomeDropped);
                        outcomePublished = true;
                        Interlocked.Increment(ref _droppedCount);
                        Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);
                        Monitor.PulseAll(Sync); // wake any Flush whose boundary covers this dropped seq
                        return; // DropNewest overflow policy
                    }

                    PendingLines.Enqueue(new PendingLine(bytes, seq));
                    outcomePublished = true; // ownership of outcome publication now belongs to WriterLoop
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
                // Never leave an issued sequence without an outcome; never crash application operations.
                if (seq > 0 && !outcomePublished)
                {
                    try
                    {
                        PublishOutcome(seq, OutcomeDropped);
                        Interlocked.Increment(ref _droppedCount);
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Sequence-bounded barrier flush. Captures boundarySeq at entry and waits (up to timeoutMilliseconds) until all
        /// sequences in [1..boundarySeq] have a published outcome. Returns Success ONLY if every outcome in that boundary
        /// was Written (and completed within timeout with an available writer). Never consumes shared error state, so
        /// concurrent and repeated Flush calls with overlapping boundaries are fully independent.
        /// Performs NO file I/O itself.
        /// </summary>
        public static FlushDiagnosticsResult FlushDiagnostics(int timeoutMilliseconds = 2000)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                Stopwatch sw = Stopwatch.StartNew();

                long boundarySeq = Interlocked.Read(ref _seqCounter);
                long nextSeq = 1;
                bool hasFailure = false;
                FlushDiagnosticsResult failureKind = FlushDiagnosticsResult.Success;

                while (true)
                {
                    while (nextSeq <= boundarySeq)
                    {
                        int outcome = TryReadOutcome(nextSeq);
                        if (outcome == OutcomeNone) break;
                        if (outcome != OutcomeWritten && !hasFailure)
                        {
                            hasFailure = true;
                            failureKind = MapOutcomeToResult(outcome);
                        }
                        nextSeq++;
                    }

                    if (nextSeq > boundarySeq)
                    {
                        return hasFailure ? failureKind : FlushDiagnosticsResult.Success;
                    }

                    // Events within our boundary are still pending.
                    Thread wt = _writerThread;
                    if (!_writerStarted || wt == null || !wt.IsAlive)
                    {
                        return FlushDiagnosticsResult.WriterUnavailable;
                    }

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        // One immediate re-check without sleep before declaring Timeout.
                        bool stillPending = false;
                        for (long s = nextSeq; s <= boundarySeq; s++)
                        {
                            if (TryReadOutcome(s) == OutcomeNone) { stillPending = true; break; }
                        }
                        if (stillPending) return FlushDiagnosticsResult.Timeout;
                        continue;
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        Monitor.Wait(Sync, waitMs);
                    }
                }
            }
            catch
            {
                // Never propagate flush failures or claim success on unexpected internal error.
                return FlushDiagnosticsResult.WriteError;
            }
        }

        private static FlushDiagnosticsResult MapOutcomeToResult(int outcome)
        {
            switch (outcome)
            {
                case OutcomeWriteError: return FlushDiagnosticsResult.WriteError;
                case OutcomeDirectoryUnavailable: return FlushDiagnosticsResult.DirectoryUnavailable;
                case OutcomeMutexUnavailable: return FlushDiagnosticsResult.MutexUnavailable;
                case OutcomeDropped: return FlushDiagnosticsResult.EventsDropped;
                default: return FlushDiagnosticsResult.WriteError;
            }
        }

        // Publishes an outcome for seq. Tag is written LAST via volatile write so a reader that observes matching
        // tag before AND after reading the outcome is guaranteed to see this outcome (seqlock pattern).
        private static void PublishOutcome(long seq, int outcomeCode)
        {
            int idx = (int)(seq % OutcomeRingCapacity);
            Volatile.Write(ref RingSeqTag[idx], 0L);
            RingOutcome[idx] = outcomeCode;
            Volatile.Write(ref RingSeqTag[idx], seq);
        }

        private static int TryReadOutcome(long seq)
        {
            int idx = (int)(seq % OutcomeRingCapacity);
            long tagBefore = Volatile.Read(ref RingSeqTag[idx]);
            if (tagBefore != seq) return OutcomeNone;
            int outcome = Volatile.Read(ref RingOutcome[idx]);
            long tagAfter = Volatile.Read(ref RingSeqTag[idx]);
            if (tagAfter != seq || outcome == OutcomeNone) return OutcomeNone;
            return outcome;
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
                    for (int i = 0; i < batch.Count; i++)
                    {
                        PublishOutcome(batch[i].Seq, (int)outcome);
                    }
                    Monitor.PulseAll(Sync);
                }
            }
        }

        private static BatchWriteOutcome WriteBatchToFile(List<PendingLine> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return BatchWriteOutcome.DirectoryUnavailable; // batch NOT written

            // F-03 fail-closed: never write to shared log without a valid mutex.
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
                    // Current writer thread now owns the mutex; file position and length are re-read below.
                    mutexHeld = true;
                    Interlocked.Increment(ref _abandonedMutexCount);
                }
                catch
                {
                    mutexHeld = false;
                }

                // Never open or write the file without confirmed mutex ownership.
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
