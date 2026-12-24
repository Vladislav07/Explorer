using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.UI.Ipc
{
    /// <summary>
    /// Starts and monitors the owned SolidPilot.ApplicationHost process and detects Pipe Server readiness
    /// via WaitNamedPipe without creating dummy pipe connections. Never stops processes not started by this instance.
    /// </summary>
    public sealed class HostProcessManager : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WaitNamedPipe(string lpNamedPipeName, int nTimeOut);

        private Process _process;

        public event Action<string> OutputLineReceived;
        public event Action<int?> Exited;

        public bool IsRunning
        {
            get
            {
                try
                {
                    return _process != null && !_process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        public int? ProcessId
        {
            get
            {
                try
                {
                    return _process?.Id;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        public async Task StartHostAsync(TimeSpan timeout, string pipeName, CancellationToken cancellationToken)
        {
            if (IsRunning)
            {
                return;
            }

            if (_process != null)
            {
                _process.Dispose();
                _process = null;
            }

            string exePath = ResolveHostExecutablePath();
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = string.IsNullOrEmpty(pipeName) ? string.Empty : "--pipe \"" + pipeName + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exePath)
            };

            var proc = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            proc.OutputDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    RaiseOutput(e.Data);
                }
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    RaiseOutput("stderr: " + e.Data);
                }
            };
            proc.Exited += (s, e) =>
            {
                int? code = TryReadExitCode(proc);
                Exited?.Invoke(code);
            };

            _process = proc;
            if (!proc.Start())
            {
                throw new InvalidOperationException("Не удалось запустить процесс Host: " + exePath);
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            DateTime deadline = DateTime.UtcNow + timeout;
            string fullPipePath = @"\\.\pipe\" + pipeName;

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsRunning)
                {
                    throw new InvalidOperationException(
                        "Процесс Host завершился во время запуска (ExitCode=" + TryGetExitCode() + ").");
                }

                if (WaitNamedPipe(fullPipePath, 200))
                {
                    return;
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }

            KillOwnedProcess();
            throw new TimeoutException("Pipe Server не стал доступен за " + timeout.TotalSeconds + " с (" + pipeName + ").");
        }

        public bool WaitForExit(int milliseconds)
        {
            try
            {
                return _process == null || _process.WaitForExit(milliseconds);
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        public string TryGetExitCode()
        {
            int? code = TryReadExitCode(_process);
            return code.HasValue ? code.Value.ToString() : "unknown";
        }

        public void KillOwnedProcess()
        {
            try
            {
                if (_process != null && !_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
                // Process exited between checks.
            }
        }

        private static string ResolveHostExecutablePath()
        {
            string overridePath = Environment.GetEnvironmentVariable("SOLIDPILOT_HOST_EXE");
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                if (File.Exists(overridePath))
                {
                    return Path.GetFullPath(overridePath);
                }

                throw new FileNotFoundException("Host не найден по SOLIDPILOT_HOST_EXE.", overridePath);
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string config = baseDir.IndexOf("\\Release\\", StringComparison.OrdinalIgnoreCase) >= 0 ? "Release" : "Debug";
            string otherConfig = config == "Debug" ? "Release" : "Debug";

            DirectoryInfo dir = new DirectoryInfo(baseDir);
            while (dir != null)
            {
                string candidate1 = Path.Combine(dir.FullName, "src", "SolidPilot.ApplicationHost", "bin", config,
                    "net10.0", "SolidPilot.ApplicationHost.exe");
                string candidate2 = Path.Combine(dir.FullName, "src", "SolidPilot.ApplicationHost", "bin", otherConfig,
                    "net10.0", "SolidPilot.ApplicationHost.exe");

                if (File.Exists(candidate1))
                {
                    return candidate1;
                }

                if (File.Exists(candidate2))
                {
                    return candidate2;
                }

                dir = dir.Parent;
            }

            throw new FileNotFoundException(
                "Не найден исполняемый файл SolidPilot.ApplicationHost.exe. Соберите Solution целиком (проверялись пути src\\SolidPilot.ApplicationHost\\bin\\<config>\\net10.0 относительно каталога Solution).");
        }

        private static int? TryReadExitCode(Process proc)
        {
            try
            {
                return proc == null || !proc.HasExited ? (int?)null : proc.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private void RaiseOutput(string line)
        {
            try
            {
                OutputLineReceived?.Invoke(line);
            }
            catch
            {
                // Subscriber callbacks must not crash async read callbacks.
            }
        }

        public void Dispose()
        {
            if (_process != null)
            {
                _process.Dispose();
                _process = null;
            }
        }
    }
}
