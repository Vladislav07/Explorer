using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SolidPilot.ApplicationHost.Diagnostics
{
    /// <summary>
    /// Minimal local diagnostic journal for technical errors (category, HTTP status, provider error type, error class).
    /// Never writes API keys, Authorization headers or full prompt/conversation content.
    /// P-8.6: caller only enqueues pre-formatted lines (no file I/O on handshake threads). Background writer flushes
    /// batches by opening and closing the file under an inter-process named mutex so multiple processes never overwrite
    /// each other's file offsets; ProcessExit and terminal FlushDiagnostics barriers guarantee delivery before exit.
    /// </summary>
    public static class DiagnosticLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private const string LogFileName = "host-diagnostics.log";
        public const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        public const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";

        private static readonly object Sync = new object();
        private static readonly Queue<byte[]> PendingLines = new Queue<byte[]>();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static long _queuedCount;
        private static long _writtenCount;
        private static bool _writerStarted;
        private static Mutex _writeMutex;

        static DiagnosticLogger()
        {
            try
            {
                _writeMutex = new Mutex(false, @"Local\SolidPilot.DiagnosticLogger.Write.v1");
            }
            catch
            {
                _writeMutex = null; // graceful fallback: file is still appended per batch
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

        public static void Write(string eventName, string category, int? statusCode, string detail)
        {
            try
            {
                string dir = ResolveLogDirectory();
                if (dir == null) return; // fail-closed isolation: never fall back to user log directory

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
                lock (Sync)
                {
                    EnsureWriterStartedLocked();
                    PendingLines.Enqueue(bytes);
                    _queuedCount++;
                    Monitor.Pulse(Sync);
                }
            }
            catch
            {
                // Diagnostic logging must never crash application operations.
            }
        }

        public static void FlushDiagnostics(int timeoutMilliseconds = 2000)
        {
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                lock (Sync)
                {
                    if (!_writerStarted) return;
                    long target = _queuedCount;
                    while (_writtenCount < target)
                    {
                        int remaining = timeoutMilliseconds - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0) return;
                        Monitor.Wait(Sync, remaining > 50 ? 50 : remaining);
                    }
                }
            }
            catch
            {
                // Never propagate flush failures to caller.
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
                    batch = new List<byte[]>(PendingLines.Count);
                    while (PendingLines.Count > 0) batch.Add(PendingLines.Dequeue());
                }

                try
                {
                    WriteBatchToFile(batch);
                }
                catch
                {
                    // File error must not kill the writer loop.
                }
                finally
                {
                    lock (Sync)
                    {
                        _writtenCount += batch.Count;
                        Monitor.PulseAll(Sync);
                    }
                }
            }
        }

        private static void WriteBatchToFile(List<byte[]> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return;
            string logPath = Path.Combine(dir, LogFileName);

            // Concatenate batch into a single buffer for a single atomic append sequence.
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
                if (_writeMutex != null)
                {
                    try
                    {
                        mutexHeld = _writeMutex.WaitOne(1500);
                    }
                    catch (AbandonedMutexException)
                    {
                        mutexHeld = true;
                    }
                }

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
