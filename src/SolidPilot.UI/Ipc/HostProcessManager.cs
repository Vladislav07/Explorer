using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SolidPilot.UI.Ipc
{
    /// <summary>
    /// Starts, monitors and stops an owned SolidPilot.ApplicationHost process.
    /// Lifetime guarantee: every Host is created suspended, placed into a dedicated Windows Job Object with
    /// JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE before its first thread runs, and only then resumed.
    /// If UI exits for any reason (normal close, crash, Stop-Process -Force), the OS closes UI's Job handle
    /// and terminates only the processes belonging to that Job Object.
    /// </summary>
    public sealed class HostProcessManager : IDisposable
    {
        private const uint CREATE_SUSPENDED = 0x00000004;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint STARTF_USESTDHANDLES = 0x00000100;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const uint STILL_ACTIVE = 259;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WaitNamedPipe(string lpNamedPipeName, int nTimeOut);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeJobHandle CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            SafeJobHandle hJob,
            int jobObjectInfoClass,
            IntPtr lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeJobHandle hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(SafeJobHandle hJob, uint uExitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, BestFitMapping = false)]
        private static extern bool CreateProcess(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(
            out IntPtr hReadPipe,
            out IntPtr hWritePipe,
            ref SECURITY_ATTRIBUTES lpPipeAttributes,
            uint nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public uint dwFlags;
            public ushort wShowWindow;
            public ushort cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public IntPtr MinimumWorkingSetSize;
            public IntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr AffinityLimit;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public IntPtr ProcessMemoryLimit;
            public IntPtr JobMemoryLimit;
            public IntPtr PeakProcessMemoryUsed;
            public IntPtr PeakJobMemoryUsed;
        }

        private sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeKernelHandle() : base(true)
            {
            }

            public SafeKernelHandle(IntPtr preexistingHandle) : base(true)
            {
                SetHandle(preexistingHandle);
            }

            protected override bool ReleaseHandle()
            {
                return CloseHandle(handle);
            }
        }

        private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeJobHandle() : base(true)
            {
            }

            protected override bool ReleaseHandle()
            {
                return CloseHandle(handle);
            }
        }

        private sealed class HostSession
        {
            public int ProcessId;
            public SafeKernelHandle ProcessHandle;
            public SafeJobHandle JobHandle;
            public readonly List<StreamReader> Readers = new List<StreamReader>();
            public readonly List<Stream> Streams = new List<Stream>();
            public CancellationTokenSource MonitorCts;
            public int ExitedNotified;
        }

        private HostSession _session;
        private readonly object _gate = new object();

        public event Action<string> OutputLineReceived;
        public event Action<int?> Exited;

        public bool IsRunning
        {
            get
            {
                lock (_gate)
                {
                    return IsSessionAlive(_session);
                }
            }
        }

        public int? ProcessId
        {
            get
            {
                lock (_gate)
                {
                    return _session?.ProcessId;
                }
            }
        }

        public async Task StartHostAsync(TimeSpan timeout, string pipeName, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (IsSessionAlive(_session))
                {
                    return;
                }

                CleanupSessionNoLock(_session);
                _session = null;
            }

            string exePath = ResolveHostExecutablePath();
            var startedSession = new HostSession();

            SafeJobHandle jobHandle = null;
            IntPtr hThread = IntPtr.Zero;
            SafeKernelHandle processHandle = null;
            IntPtr outRead = IntPtr.Zero, outWrite = IntPtr.Zero;
            IntPtr errRead = IntPtr.Zero, errWrite = IntPtr.Zero;
            IntPtr inRead = IntPtr.Zero, inWrite = IntPtr.Zero;

            try
            {
                // 1. Dedicated Job Object with KILL_ON_JOB_CLOSE, non-inheritable handle.
                jobHandle = CreateKillOnCloseJob();

                // 2. Redirect stdout/stderr/stdin using inheritable write ends only.
                CreateRedirectPipe(out outRead, out outWrite);
                CreateRedirectPipe(out errRead, out errWrite);
                CreateRedirectPipe(out inRead, out inWrite, childGetsReadEnd: true);

                string commandLine = "\"" + exePath + "\"" +
                    (string.IsNullOrEmpty(pipeName) ? string.Empty : " --pipe \"" + pipeName + "\"");
                var cmdBuilder = new StringBuilder(commandLine, Math.Max(1024, commandLine.Length + 32));

                var startupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                    dwFlags = STARTF_USESTDHANDLES,
                    hStdInput = inRead,
                    hStdOutput = outWrite,
                    hStdError = errWrite
                };

                PROCESS_INFORMATION pi;
                bool created = CreateProcess(
                    exePath,
                    cmdBuilder,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    true,
                    CREATE_SUSPENDED | CREATE_NO_WINDOW,
                    IntPtr.Zero,
                    Path.GetDirectoryName(exePath),
                    ref startupInfo,
                    out pi);

                if (!created)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess для ApplicationHost не удался");
                }

                hThread = pi.hThread;
                processHandle = new SafeKernelHandle(pi.hProcess);
                startedSession.ProcessId = (int)pi.dwProcessId;
                startedSession.ProcessHandle = processHandle;

                // Parent must close its copies of child pipe ends immediately so EOF works correctly.
                CloseRaw(ref outWrite);
                CloseRaw(ref errWrite);
                CloseRaw(ref inRead);
                CloseRaw(ref inWrite);

                // 3. Critical: assign SUSPENDED process to Job BEFORE it executes a single instruction.
                if (!AssignProcessToJobObject(jobHandle, processHandle.DangerousGetHandle()))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "AssignProcessToJobObject не удался (Host не запущен вне Job Object).");
                }

                // 4. Only now resume the primary thread. No race window exists.
                if (ResumeThread(hThread) == uint.MaxValue)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread для Host не удался");
                }

                CloseRaw(ref hThread);
                startedSession.JobHandle = jobHandle;
                jobHandle = null; // Ownership transferred to session (released on cleanup).
            }
            catch
            {
                // Fail-safe: if process was created suspended but failed to join Job Object, it is terminated while still suspended.
                if (processHandle != null && !processHandle.IsInvalid)
                {
                    TerminateProcess(processHandle.DangerousGetHandle(), 1);
                    WaitForSingleObject(processHandle.DangerousGetHandle(), 3000);
                }

                if (jobHandle != null)
                {
                    jobHandle.Dispose();
                }

                if (processHandle != null)
                {
                    processHandle.Dispose();
                }

                CloseRaw(ref hThread);
                CloseRaw(ref outRead);
                CloseRaw(ref outWrite);
                CloseRaw(ref errRead);
                CloseRaw(ref errWrite);
                CloseRaw(ref inRead);
                CloseRaw(ref inWrite);
                throw;
            }

            // Ownership successfully established on session.
            lock (_gate)
            {
                _session = startedSession;
                startedSession.MonitorCts = new CancellationTokenSource();
            }

            try
            {
                // 5. Start output readers and process exit monitor.
                StartOutputReader(startedSession, new SafeFileHandleHolder(outRead).MoveStream(), "out: ");
                StartOutputReader(startedSession, new SafeFileHandleHolder(errRead).MoveStream(), "err: ");
                outRead = IntPtr.Zero;
                errRead = IntPtr.Zero;
                StartProcessMonitor(startedSession);

                // 6. Wait for Pipe Server readiness via WaitNamedPipe (no dummy pipe connection).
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
            catch
            {
                KillOwnedProcess();
                throw;
            }
        }

        public bool WaitForExit(int milliseconds)
        {
            HostSession session;
            lock (_gate)
            {
                session = _session;
            }

            if (session?.ProcessHandle == null)
            {
                return true;
            }

            try
            {
                if (session.ProcessHandle.IsInvalid)
                {
                    return true;
                }

                return WaitForSingleObject(session.ProcessHandle.DangerousGetHandle(), (uint)Math.Max(0, milliseconds)) == WAIT_OBJECT_0;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        public string TryGetExitCode()
        {
            HostSession session;
            lock (_gate)
            {
                session = _session;
            }

            int? code = TryReadExitCodeFromSession(session);
            return code.HasValue ? code.Value.ToString() : "unknown";
        }

        /// <summary>
        /// Terminates only processes inside this UI instance's Job Object (never external processes).
        /// </summary>
        public void KillOwnedProcess()
        {
            HostSession session;
            lock (_gate)
            {
                session = _session;
            }

            if (session == null)
            {
                return;
            }

            try
            {
                if (session.JobHandle != null && !session.JobHandle.IsInvalid)
                {
                    TerminateJobObject(session.JobHandle, 1);
                }

                if (session.ProcessHandle != null && !session.ProcessHandle.IsInvalid &&
                    IsProcessHandleAlive(session.ProcessHandle.DangerousGetHandle()))
                {
                    TerminateProcess(session.ProcessHandle.DangerousGetHandle(), 1);
                }
            }
            catch (ObjectDisposedException)
            {
                // Already terminated and cleaned up.
            }
        }

        private SafeJobHandle CreateKillOnCloseJob()
        {
            SafeJobHandle job = CreateJobObject(IntPtr.Zero, null);
            if (job == null || job.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject не удался");
            }

            try
            {
                // Job handle must NOT be inherited by child processes (otherwise last-handle semantics break on UI crash).
                if (!SetHandleInformation(job.DangerousGetHandle(), HANDLE_FLAG_INHERIT, 0))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetHandleInformation для Job Object не удался");
                }

                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

                int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                    {
                        throw new Win32Exception(
                            Marshal.GetLastWin32Error(),
                            "SetInformationJobObject(JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) не удался");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }

                return job;
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        private static void CreateRedirectPipe(out IntPtr hRead, out IntPtr hWrite, bool childGetsReadEnd = false)
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                bInheritHandle = true
            };

            if (!CreatePipe(out hRead, out hWrite, ref sa, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe для перенаправления ввода-вывода не удался");
            }

            // Keep handles NOT given to child non-inheritable in parent.
            if (!childGetsReadEnd)
            {
                SetHandleInformation(hRead, HANDLE_FLAG_INHERIT, 0);
            }
            else
            {
                SetHandleInformation(hWrite, HANDLE_FLAG_INHERIT, 0);
            }
        }

        private void StartOutputReader(HostSession session, Stream stream, string prefix)
        {
            lock (_gate)
            {
                session.Streams.Add(stream);
            }

            Task.Run(async () =>
            {
                var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, false);
                lock (_gate)
                {
                    session.Readers.Add(reader);
                }

                try
                {
                    while (true)
                    {
                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (line == null)
                        {
                            break;
                        }

                        if (line.Length > 0)
                        {
                            RaiseOutput(prefix + line);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // Stream closed on process exit or cleanup.
                }
            });
        }

        private void StartProcessMonitor(HostSession session)
        {
            SafeKernelHandle processHandle = session.ProcessHandle;
            Task.Run(() =>
            {
                int exitCode = 0;
                try
                {
                    while (session.MonitorCts == null || !session.MonitorCts.IsCancellationRequested)
                    {
                        uint waitResult;
                        try
                        {
                            waitResult = WaitForSingleObject(processHandle.DangerousGetHandle(), 500);
                        }
                        catch (Exception)
                        {
                            return;
                        }

                        if (waitResult == WAIT_OBJECT_0)
                        {
                            break;
                        }

                        if (waitResult != WAIT_TIMEOUT)
                        {
                            return;
                        }
                    }

                    int? code = TryReadExitCodeFromHandle(processHandle.DangerousGetHandle());
                    if (code.HasValue)
                    {
                        exitCode = code.Value;
                    }
                }
                catch (Exception)
                {
                    return;
                }

                // Notify only if this session is still the manager's current session.
                bool isCurrent;
                lock (_gate)
                {
                    isCurrent = ReferenceEquals(_session, session);
                }

                if (isCurrent && Interlocked.Exchange(ref session.ExitedNotified, 1) == 0)
                {
                    try
                    {
                        Exited?.Invoke(exitCode);
                    }
                    catch
                    {
                        // Subscriber failures must not terminate monitor task abnormally.
                    }
                }
            });
        }

        private static bool IsSessionAlive(HostSession session)
        {
            return session?.ProcessHandle != null && !session.ProcessHandle.IsInvalid &&
                IsProcessHandleAlive(session.ProcessHandle.DangerousGetHandle());
        }

        private static bool IsProcessHandleAlive(IntPtr processHandle)
        {
            uint exitCode;
            return GetExitCodeProcess(processHandle, out exitCode) && exitCode == STILL_ACTIVE;
        }

        private static int? TryReadExitCodeFromSession(HostSession session)
        {
            if (session?.ProcessHandle == null || session.ProcessHandle.IsInvalid)
            {
                return null;
            }

            return TryReadExitCodeFromHandle(session.ProcessHandle.DangerousGetHandle());
        }

        private static int? TryReadExitCodeFromHandle(IntPtr processHandle)
        {
            uint exitCode;
            if (!GetExitCodeProcess(processHandle, out exitCode))
            {
                return null;
            }

            return exitCode == STILL_ACTIVE ? (int?)null : (int)(int)exitCode;
        }

        private void CleanupSessionNoLock(HostSession session)
        {
            if (session == null)
            {
                return;
            }

            try
            {
                session.MonitorCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            foreach (var reader in session.Readers)
            {
                try
                {
                    reader.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            foreach (var stream in session.Streams)
            {
                try
                {
                    stream.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            session.Readers.Clear();
            session.Streams.Clear();

            session.MonitorCts?.Dispose();
            session.MonitorCts = null;

            if (session.ProcessHandle != null)
            {
                session.ProcessHandle.Dispose();
                session.ProcessHandle = null;
            }

            // Closing Job handle after process exit terminates any remaining members of OUR job only.
            if (session.JobHandle != null)
            {
                session.JobHandle.Dispose();
                session.JobHandle = null;
            }
        }

        private static void CloseRaw(ref IntPtr handle)
        {
            if (handle != IntPtr.Zero)
            {
                CloseHandle(handle);
                handle = IntPtr.Zero;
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

        private void RaiseOutput(string line)
        {
            try
            {
                OutputLineReceived?.Invoke(line);
            }
            catch
            {
                // Subscriber callbacks must not crash output reader loops.
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (IsSessionAlive(_session))
                {
                    KillOwnedProcess();
                    if (_session.ProcessHandle != null && !_session.ProcessHandle.IsInvalid)
                    {
                        WaitForSingleObject(_session.ProcessHandle.DangerousGetHandle(), 3000);
                    }
                }

                CleanupSessionNoLock(_session);
                _session = null;
            }
        }

        // Small helper so pipe handles created via CreatePipe become SafeFileHandle-owned streams cleanly.
        private sealed class SafeFileHandleHolder
        {
            private IntPtr _handle;

            public SafeFileHandleHolder(IntPtr handle)
            {
                _handle = handle;
            }

            public Stream MoveStream()
            {
                IntPtr h = _handle;
                _handle = IntPtr.Zero;
                return new FileStream(new SafeFileHandle(h, true), FileAccess.Read, 4096, false);
            }
        }
    }
}
