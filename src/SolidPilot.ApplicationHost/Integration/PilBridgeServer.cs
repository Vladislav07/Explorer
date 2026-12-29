using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.ApplicationHost.Integration
{
    public sealed class PilBridgeServerOptions
    {
        public TimeSpan PreAuthTimeout { get; set; } = TimeSpan.FromSeconds(Contracts.Pil.PilProtocol.PreAuthTimeoutSeconds);

        // Optional auxiliary image-path barrier (checked only in addition to CurrentUserOnly ACL, OQ-V1-01).
        public string ExpectedClientImagePath { get; set; }
    }

    /// <summary>
    /// Dedicated Named Pipe server on the Host side for leg T1 (Host &lt;-&gt; Bridge).
    /// Separate from UI IpcServer; uses PipeOptions.CurrentUserOnly and a sequential single-instance accept loop
    /// (maxNumberOfServerInstances = 1). Bounded pipe creation retries on busy name so chat UI is never stalled.
    /// Approved V1 model (F-MAJ-02): STRICTLY SEQUENTIAL single active connection — a new connection NEVER evicts
    /// or replaces a live session (even for the same AdapterId); the next connection is accepted only after the previous
    /// session terminated or its pipe loss was detected. No per-AdapterId session registry and no session eviction exist
    /// (this supersedes older R-09 displacement wording; governing docs are not edited here).
    /// Does NOT handle UI HostShutdownRequest, KIMI or chat commands — PilBridgeSession enforces PIL envelope validation.
    /// </summary>
    public sealed class PilBridgeServer
    {
        private readonly string _pipeName;
        private readonly Func<Stream, CancellationToken, PilBridgeSession> _sessionFactory;
        private readonly PilBridgeServerOptions _options;

        public string PipeName => _pipeName;
        public PilBridgeSession LastSession { get; private set; }
        public string LastAcceptError { get; private set; }

        public event Action<PilBridgeSession> SessionCreated;

        public PilBridgeServer(
            string pipeName,
            Func<Stream, CancellationToken, PilBridgeSession> sessionFactory,
            PilBridgeServerOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
            _pipeName = pipeName;
            _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
            _options = options ?? new PilBridgeServerOptions();
        }

        public async Task RunAsync(CancellationToken shutdownToken)
        {
            int consecutiveCreateFailures = 0;

            while (!shutdownToken.IsCancellationRequested)
            {
                NamedPipeServerStream serverStream = null;
                try
                {
                    serverStream = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1, // maxNumberOfServerInstances = 1 (simple sequential loop, per plan F.2)
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                        65536,
                        65536);
                    consecutiveCreateFailures = 0;
                    LastAcceptError = null;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    try { if (serverStream != null) serverStream.Dispose(); } catch { }
                    LastAcceptError = ex.GetType().Name;
                    consecutiveCreateFailures++;

                    // Bounded retries (at most 3) instead of endless 200ms waiting — never block chat UI.
                    if (consecutiveCreateFailures >= 3)
                    {
                        throw new PilIntegrationException(PilIntegrationErrorCodes.ProtocolViolation, "PilBridgeServer could not create pipe instance (name busy).", ex);
                    }

                    try { await Task.Delay(200, shutdownToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }

                using (serverStream)
                {
                    // Ensure cancellation always unblocks WaitForConnectionAsync / ReadAsync immediately.
                    using (shutdownToken.Register(() => { try { serverStream.Dispose(); } catch { } }))
                    {
                        try
                        {
                            await serverStream.WaitForConnectionAsync(shutdownToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (Exception) when (shutdownToken.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (IOException)
                        {
                            continue; // transient accept failure before connection; recreate server pipe
                        }
                        catch (ObjectDisposedException) when (!shutdownToken.IsCancellationRequested)
                        {
                            continue;
                        }

                        int clientPid = TryGetClientProcessId(serverStream);

                        // Optional auxiliary client image path check (never a substitute for HMAC/permissions).
                        if (!string.IsNullOrWhiteSpace(_options.ExpectedClientImagePath) && clientPid > 0)
                        {
                            string actualImage = TryGetProcessImagePath(clientPid);
                            if (!string.Equals(actualImage, _options.ExpectedClientImagePath, StringComparison.OrdinalIgnoreCase))
                            {
                                try { serverStream.Dispose(); } catch { }
                                continue; // reject mismatched client process image immediately
                            }
                        }

                        PilBridgeSession session;
                        try
                        {
                            session = _sessionFactory(serverStream, shutdownToken);
                            session.ClientProcessId = clientPid;
                        }
                        catch
                        {
                            try { serverStream.Dispose(); } catch { }
                            continue;
                        }

                        LastSession = session;
                        Action<PilBridgeSession> created = SessionCreated;
                        if (created != null) { try { created(session); } catch { } }

                        try
                        {
                            await session.RunAsync(shutdownToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                        {
                            break;
                        }
                        catch
                        {
                            // Session failures are isolated to this session; server keeps listening for next Bridge.
                        }
                    }
                }
            }
        }

        private static int TryGetClientProcessId(NamedPipeServerStream serverStream)
        {
            try
            {
                uint pid;
                if (GetNamedPipeClientProcessId(serverStream.SafePipeHandle, out pid) && pid <= int.MaxValue)
                    return (int)pid;
            }
            catch
            {
                // Auxiliary only; failure to query PID does not bypass CurrentUserOnly or HMAC.
            }
            return 0;
        }

        private static string TryGetProcessImagePath(int pid)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                const uint ProcessQueryLimitedInformation = 0x1000;
                handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (handle == IntPtr.Zero) return null;

                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(handle, 0, sb, ref size))
                    return sb.ToString(0, size);
            }
            catch
            {
            }
            finally
            {
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
            return null;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle Pipe, out uint ClientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
