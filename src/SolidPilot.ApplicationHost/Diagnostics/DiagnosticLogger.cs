using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SolidPilot.ApplicationHost.Diagnostics
{
    /// <summary>
    /// P-8.6.1 result of DiagnosticLogger.FlushDiagnostics (internal to ApplicationHost, not part of public Contracts).
    /// Flush returns Success ONLY when every event enqueued before the Flush call completed a write attempt AND
    /// no write failures or drops were observed since the previous non-successful Flush report.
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
    /// P-8.6.1: bounded in-memory queue (DropNewest overflow policy, bounded enqueue lock wait, never blocks PIL).
    /// Background writer writes batches only while holding the inter-process named mutex (never writes without ownership),
    /// counts Written vs Failed vs MutexFailed vs Dropped separately (never increments Written in finally), and FlushDiagnostics
    /// reports actual outcome with a bounded timeout. ProcessExit performs a bounded drain.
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

        private enum BatchWriteOutcome
        {
            Written = 0,
            WriteError = 1,
            DirectoryUnavailable = 2,
            MutexUnavailable = 3
        }

        private static readonly object Sync = new object();
        private static readonly Queue<byte[]> PendingLines = new Queue<byte[]>();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Monotonic counters (updated via Interlocked; read via Interlocked.Read).
        private static long _enqueuedCount;     // events actually enqueued (reached background queue)
        private static long _completedCount;    // events whose write attempt finished (written + failed + mutex-failed)
        private static long _writtenCount;      // events successfully written AND flushed to file (never incremented on failure)
        private static long _writeFailedCount;  // events failed due to directory unavailable or file I/O error
        private static long _mutexFailureCount; // events NOT written because mutex was unavailable / timed out
        private static long _droppedCount;      // events dropped before enqueue (queue full / enqueue lock timeout)
        private static long _abandonedMutexCount;

        // Failure reporting watermark so Flush reports failures/drops since last reported Flush (no sticky stale error).
        private static long _failureEpoch;
        private static long _reportedFailureEpoch;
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
                // F-03 fail-closed: if mutex cannot be created, file writes are NEVER attempted without it.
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
        public static FlushDiagnosticsResult LastFailureKind
        {
            get { return (FlushDiagnosticsResult)Volatile.Read(ref _lastFailureKindValue); }
        }

        public static void Write(string eventName, string category, int? statusCode, string detail)
        {
            try
            {
                string dir = ResolveLogDirectory();
                if (dir == null) return; // fail-closed isolation: never fall back to user log directory

                // Lightweight in-memory formatting with call-time UTC timestamp (no file I/O, no heavy serialization).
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
                        RecordDrop();
                        return; // bounded enqueue time: drop rather than block PIL thread
                    }

                    EnsureWriterStartedLocked();
                    if (PendingLines.Count >= MaxQueueCapacity)
                    {
                        RecordDrop(); // DropNewest overflow policy: predictable, non-blocking
                        return;
                    }

                    PendingLines.Enqueue(bytes);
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
        /// Waits (bounded by timeoutMilliseconds) until all events enqueued BEFORE this call finish their write attempt,
        /// then reports the actual result. Returns Success ONLY if those events were not lost/failed and no unreported
        /// write/mutex failures or drops occurred. Never writes files itself and never waits indefinitely.
        /// </summary>
        public static FlushDiagnosticsResult FlushDiagnostics(int timeoutMilliseconds = 2000)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                Stopwatch sw = Stopwatch.StartNew();

                long targetEnqueued;
                lock (Sync)
                {
                    targetEnqueued = Interlocked.Read(ref _enqueuedCount);
                }

                while (Interlocked.Read(ref _completedCount) < targetEnqueued)
                {
                    Thread wt = _writerThread;
                    if (!_writerStarted || wt == null || !wt.IsAlive)
                    {
                        return FlushDiagnosticsResult.WriterUnavailable;
                    }

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        return Interlocked.Read(ref _completedCount) >= targetEnqueued
                            ? EvaluateFailureWatermark()
                            : FlushDiagnosticsResult.Timeout;
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        if (Interlocked.Read(ref _completedCount) < targetEnqueued)
                        {
                            Monitor.Wait(Sync, waitMs);
                        }
                    }
                }

                return EvaluateFailureWatermark();
            }
            catch
            {
                // Never propagate flush failures or claim success on unexpected error.
                return FlushDiagnosticsResult.WriteError;
            }
        }

        private static FlushDiagnosticsResult EvaluateFailureWatermark()
        {
            long currentEpoch = Interlocked.Read(ref _failureEpoch);
            long reportedEpoch = Interlocked.Read(ref _reportedFailureEpoch);
            if (currentEpoch != reportedEpoch)
            {
                Interlocked.Exchange(ref _reportedFailureEpoch, currentEpoch);
                return LastFailureKind;
            }

            return FlushDiagnosticsResult.Success;
        }

        private static void RecordDrop()
        {
            Interlocked.Increment(ref _droppedCount);
            Volatile.Write(ref _lastFailureKindValue, (int)FlushDiagnosticsResult.EventsDropped);
            Interlocked.Increment(ref _failureEpoch);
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
                List<byte[]> batch;
                lock (Sync)
                {
                    while (PendingLines.Count == 0)
                    {
                        Monitor.Wait(Sync);
                    }

                    int take = PendingLines.Count < MaxBatchSize ? PendingLines.Count : MaxBatchSize;
                    batch = new List<byte[]>(take);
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

                // F-02: counters updated strictly by ACTUAL outcome — Written is NEVER incremented on failure or in finally.
                if (outcome == BatchWriteOutcome.Written)
                {
                    Interlocked.Add(ref _writtenCount, batch.Count);
                    Interlocked.Add(ref _completedCount, batch.Count);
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

                    // Failed events are NOT written; completedCount marks finished attempt only so Flush never hangs.
                    Interlocked.Add(ref _completedCount, batch.Count);
                    Interlocked.Increment(ref _failureEpoch);
                }

                lock (Sync)
                {
                    Monitor.PulseAll(Sync);
                }
            }
        }

        private static BatchWriteOutcome WriteBatchToFile(List<byte[]> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return BatchWriteOutcome.DirectoryUnavailable; // events NOT written -> failed, not written

            // F-03 fail-closed: never write to shared log without a valid mutex.
            if (_writeMutex == null) return BatchWriteOutcome.MutexUnavailable;

            string logPath = Path.Combine(dir, LogFileName);

            // Concatenate batch into a single buffer (memory only; done before mutex acquisition).
            int totalBytes = 0;
            foreach (byte[] b in batch) totalBytes += b.Length;
            byte[] combined = new byte[totalBytes];
            int offset = 0;
            foreach (byte[] b in batch)
            {
                Buffer.BlockCopy(b, 0, combined, offset, b.Length);
                offset += b.Length;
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
                    // F-03: current writer thread now owns the mutex. Prior state may have been inconsistent;
                    // file position and length are re-read from scratch below while we hold ownership.
                    mutexHeld = true;
                    Interlocked.Increment(ref _abandonedMutexCount);
                }
                catch
                {
                    mutexHeld = false;
                }

                // F-03: mutex timeout or error -> NEVER open or write the file without ownership.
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
                // Release ONLY on confirmed ownership (this writer thread).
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
