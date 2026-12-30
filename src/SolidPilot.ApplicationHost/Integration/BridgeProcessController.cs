using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// L-Bridge-A child Bridge process controller owned exclusively by ApplicationHost (never UI).
    /// Starts at most one child process per controller instance and never auto-restarts Bridge on crash/exit.
    /// Path selection (test --bridge-exe vs fixed standard relative path from Host exe dir) is decided by Program.cs;
    /// direct null/empty path passed to constructor still means "do not start" (preserves G5.15 test contract).
    /// Stop order: BeginGracefulStop/_stopping BEFORE any IPC teardown or stdin close, then graceful stdin EOF ->
    /// bounded wait (default 5 s) -> Kill() of ONLY tracked child PID -> bounded wait (5 s).
    /// Stderr is NOT redirected (RedirectStandardError = false); no stderr reader tasks exist.
    /// </summary>
    public sealed class BridgeProcessController
    {
        /// <summary>The exact 5 files of framework-dependent Bridge publish that must be present before standard launch.</summary>
        public static readonly string[] RequiredPublishFiles =
        {
            "SolidPilot.Pil.Bridge.exe",
            "SolidPilot.Pil.Bridge.dll",
            "SolidPilot.Pil.Bridge.runtimeconfig.json",
            "SolidPilot.Pil.Bridge.deps.json",
            "SolidPilot.Contracts.dll"
        };

        private readonly string _bridgeExePath;
        private readonly string _bridgePipeName;
        private readonly string _addinPipeName;
        private readonly TimeSpan _gracefulStopTimeout;
        private readonly object _processSync = new object();

        private Process _process;
        private int _started;
        private int _stopped;
        private int _stopping;
        private string _lastFailureCode;
        private string _lastFailureDetail;
        private int? _lastExitCode;
        private int _exitedUnexpectedly;
        private int _forcedKillUsed;

        public event Action<int?> BridgeExited;

        public int? ChildProcessId { get { lock (_processSync) return _process != null ? (int?)_process.Id : null; } }
        public bool IsStarted => Volatile.Read(ref _started) == 1;
        public int RestartCount => 0; // auto-restart is never performed by design
        public bool IsStopping => Volatile.Read(ref _stopping) == 1;
        public string LastFailureCode { get { lock (_processSync) return _lastFailureCode; } }
        public string LastFailureDetail { get { lock (_processSync) return _lastFailureDetail; } }
        public int? LastExitCode { get { lock (_processSync) return _lastExitCode; } }
        public bool ExitedUnexpectedly => Volatile.Read(ref _exitedUnexpectedly) == 1;
        public bool ForcedKillUsed => Volatile.Read(ref _forcedKillUsed) == 1;

        public bool IsBridgeProcessAlive
        {
            get
            {
                lock (_processSync)
                {
                    if (_process == null) return false;
                    try { return !_process.HasExited; } catch { return false; }
                }
            }
        }

        public BridgeProcessController(
            string bridgeExePath,
            string bridgePipeName,
            string addinPipeName = null,
            TimeSpan? gracefulStopTimeout = null)
        {
            if (string.IsNullOrWhiteSpace(bridgePipeName))
                throw new ArgumentException("Bridge pipe name must not be empty.", nameof(bridgePipeName));

            _bridgeExePath = bridgeExePath;
            _bridgePipeName = bridgePipeName;
            _addinPipeName = addinPipeName;
            _gracefulStopTimeout = gracefulStopTimeout ?? TimeSpan.FromSeconds(5);
        }

        // ---------------- Path resolution helpers (pure, side-effect-free path computation) ----------------

        public static string BuildStandardBridgeExePath(string hostExeDirectory)
        {
            if (string.IsNullOrWhiteSpace(hostExeDirectory)) throw new ArgumentException("Host exe directory required.", nameof(hostExeDirectory));
            string baseDir = Path.GetFullPath(hostExeDirectory);
            string candidate = Path.GetFullPath(Path.Combine(baseDir, "integrations", "solidworks", "bridge", "SolidPilot.Pil.Bridge.exe"));

            string prefix = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Standard Bridge path escaped the Host directory.");

            return candidate;
        }

        public static string ResolveStandardBridgeExePathFromProcess()
        {
            string processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath)) return null;
            string full = Path.GetFullPath(processPath);
            if (!Path.IsPathRooted(full)) return null;
            string dir = Path.GetDirectoryName(full);
            return string.IsNullOrEmpty(dir) ? null : BuildStandardBridgeExePath(dir);
        }

        public static string[] GetMissingPublishFiles(string bridgeDirectory)
        {
            if (string.IsNullOrWhiteSpace(bridgeDirectory)) return (string[])RequiredPublishFiles.Clone();
            var missing = new List<string>();
            foreach (string name in RequiredPublishFiles)
            {
                try
                {
                    if (!File.Exists(Path.Combine(bridgeDirectory, name))) missing.Add(name);
                }
                catch
                {
                    missing.Add(name);
                }
            }
            return missing.ToArray();
        }

        // ---------------- Lifecycle ----------------

        /// <summary>
        /// Marks intentional shutdown BEFORE closing any IPC or signalling process termination.
        /// Safe and idempotent to call from Program.cs finally BEFORE bridgeCts.Cancel().
        /// </summary>
        public void BeginGracefulStop()
        {
            Volatile.Write(ref _stopping, 1);
        }

        /// <summary>
        /// Starts the child Bridge process once. Returns false when no exe path was supplied (Bridge not started).
        /// Throws PilIntegrationException if a supplied exe path does not exist or Process.Start fails.
        /// </summary>
        public bool Start()
        {
            if (string.IsNullOrWhiteSpace(_bridgeExePath))
                return false; // Explicit test/unit contract: null path never starts a Bridge process.

            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            {
                SetFailureLocked("BridgeProcessController can start only one Bridge process instance.");
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "BridgeProcessController can start only one Bridge process instance.");
            }

            if (!File.Exists(_bridgeExePath))
            {
                Volatile.Write(ref _started, 0);
                SetFailureLocked("Configured Bridge executable does not exist.");
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "Configured Bridge executable does not exist.");
            }

            var psi = new ProcessStartInfo(Path.GetFullPath(_bridgeExePath))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_bridgeExePath))
            };
            psi.ArgumentList.Add("--host-pipe");
            psi.ArgumentList.Add(_bridgePipeName);
            if (!string.IsNullOrWhiteSpace(_addinPipeName))
            {
                psi.ArgumentList.Add("--addin-pipe");
                psi.ArgumentList.Add(_addinPipeName);
            }

            Process p;
            try
            {
                p = Process.Start(psi);
            }
            catch (Exception ex)
            {
                SetFailureLocked("Process.Start failed (" + ex.GetType().Name + ").");
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "Process.Start failed for Bridge executable.", ex);
            }

            if (p == null)
            {
                SetFailureLocked("Process.Start returned null for Bridge process.");
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "Process.Start returned null for Bridge process.");
            }

            lock (_processSync)
            {
                _process = p;
            }
            _ = MonitorExitAsync(p);
            return true;
        }

        /// <summary>
        /// Stops ONLY our tracked child process with bounded time (never throws so Host shutdown always completes).
        /// Order: mark _stopping first -> close stdin (EOF) -> bounded wait -> Kill only tracked PID -> bounded wait -> Dispose.
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            BeginGracefulStop();

            if (Interlocked.CompareExchange(ref _stopped, 1, 0) != 0)
            {
                return; // idempotent
            }

            Process p;
            lock (_processSync)
            {
                p = _process;
            }
            if (p == null) return;

            try
            {
                if (p.HasExited)
                {
                    p.Dispose();
                    return;
                }

                try { p.StandardInput.Close(); } catch { }

                if (await WaitForExitBoundedAsync(p, _gracefulStopTimeout).ConfigureAwait(false))
                {
                    p.Dispose();
                    return;
                }

                if (!p.HasExited)
                {
                    Volatile.Write(ref _forcedKillUsed, 1);
                    try { p.Kill(); } catch { }
                }

                await WaitForExitBoundedAsync(p, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch
            {
                // Swallow process teardown races; Host process must not crash during shutdown.
            }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            try { StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        }

        private async Task MonitorExitAsync(Process p)
        {
            try
            {
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                return; // concurrent teardown/disposal or handle failure; never throw from monitor
            }

            int? code = null;
            try { code = p.ExitCode; } catch { }

            bool unexpected = Volatile.Read(ref _stopping) == 0;
            lock (_processSync)
            {
                _lastExitCode = code;
                if (unexpected)
                {
                    _exitedUnexpectedly = 1;
                    _lastFailureCode = PilIntegrationErrorCodes.BridgeProcessUnavailable;
                    _lastFailureDetail = "Bridge process exited without Host shutdown request (ExitCode=" + (code.HasValue ? code.Value.ToString() : "unknown") + ").";
                }
            }

            Action<int?> handler = BridgeExited;
            if (handler != null)
            {
                try { handler(code); } catch { }
            }
        }

        private void SetFailureLocked(string safeDetail)
        {
            lock (_processSync)
            {
                _lastFailureCode = PilIntegrationErrorCodes.BridgeProcessUnavailable;
                _lastFailureDetail = safeDetail;
            }
        }

        private static async Task<bool> WaitForExitBoundedAsync(Process p, TimeSpan timeout)
        {
            if (p.HasExited) return true;

            Task exitTask = p.WaitForExitAsync(CancellationToken.None);
            Task completed = await Task.WhenAny(exitTask, Task.Delay(timeout)).ConfigureAwait(false);
            return ReferenceEquals(completed, exitTask) || p.HasExited;
        }
    }
}
