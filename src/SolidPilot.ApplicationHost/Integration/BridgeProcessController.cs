using System;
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
    /// Starts at most one child process from an explicitly supplied existing executable path
    /// (in tests via --bridge-exe from the test runner; no default production path invented per OQ-V1-07).
    /// Never auto-restarts Bridge on crash/exit. Stops ONLY its own tracked child PID on Host shutdown:
    /// graceful stdin EOF first, bounded wait (default 5 s), then Kill() of that exact PID only.
    /// </summary>
    public sealed class BridgeProcessController
    {
        private readonly string _bridgeExePath;
        private readonly string _bridgePipeName;
        private readonly string _addinPipeName;
        private readonly TimeSpan _gracefulStopTimeout;
        private Process _process;
        private int _started;
        private int _stopped;

        public int? ChildProcessId => _process != null ? (int?)_process.Id : null;
        public bool IsStarted => Volatile.Read(ref _started) == 1;
        public int RestartCount => 0; // auto-restart is never performed by design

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

        /// <summary>
        /// Starts the child Bridge process once. Returns false when no exe path was supplied (Bridge not started).
        /// Throws PilIntegrationException if a supplied exe path does not exist.
        /// </summary>
        public bool Start()
        {
            if (string.IsNullOrWhiteSpace(_bridgeExePath))
                return false; // Without --bridge-exe no Bridge process is started; Host & UI pipe run normally.

            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "BridgeProcessController can start only one Bridge process instance.");

            if (!File.Exists(_bridgeExePath))
            {
                Volatile.Write(ref _started, 0);
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "Configured Bridge executable does not exist.");
            }

            string args = "--host-pipe \"" + _bridgePipeName + "\"";
            if (!string.IsNullOrWhiteSpace(_addinPipeName))
                args += " --addin-pipe \"" + _addinPipeName + "\"";

            var psi = new ProcessStartInfo(_bridgeExePath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true, // closing stdin is a graceful EOF signal for our stub; ignored harmlessly otherwise
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };

            Process p = Process.Start(psi);
            if (p == null)
                throw new PilIntegrationException(PilIntegrationErrorCodes.BridgeProcessUnavailable, "Process.Start returned null for Bridge process.");

            _process = p;
            return true;
        }

        /// <summary>
        /// Stops ONLY our tracked child process with bounded time (never throws so Host shutdown always completes).
        /// Order: close stdin (best-effort EOF) -> wait up to gracefulStopTimeout -> Kill only tracked PID if still alive.
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.CompareExchange(ref _stopped, 1, 0) != 0)
            {
                return; // idempotent
            }

            Process p = _process;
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

                // Only now force-terminate our own tracked PID (never any other PID).
                if (!p.HasExited)
                {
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
            // Synchronous wrapper for non-async Dispose paths.
            try { StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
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
