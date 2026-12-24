using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.ApplicationHost.Ipc
{
    /// <summary>
    /// Local-only Named Pipe server. Serves one client connection at a time and returns to
    /// listening after a client disconnects so reconnects work without restarting Host.
    /// </summary>
    public sealed class IpcServer
    {
        private readonly string _pipeName;
        private readonly CancellationTokenSource _hostShutdownCts;

        public IpcServer(string pipeName, CancellationTokenSource hostShutdownCts)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                throw new ArgumentException("Pipe name must be non-empty.", nameof(pipeName));
            }

            _pipeName = pipeName;
            _hostShutdownCts = hostShutdownCts ?? throw new ArgumentNullException(nameof(hostShutdownCts));
        }

        public async Task RunAsync(CancellationToken shutdownToken)
        {
            while (!shutdownToken.IsCancellationRequested)
            {
                using (var serverStream = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    65536,
                    65536))
                {
                    Console.WriteLine("[Host] Waiting for client on pipe " + _pipeName + "...");

                    try
                    {
                        await serverStream.WaitForConnectionAsync(shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                    {
                        break;
                    }

                    Console.WriteLine("[Host] Client connected.");

                    var session = new IpcClientSession(serverStream, _hostShutdownCts);
                    try
                    {
                        await session.RunAsync(shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is System.IO.IOException || ex is ObjectDisposedException)
                    {
                        Console.WriteLine("[Host] Client connection ended: " + ex.Message);
                    }

                    Console.WriteLine("[Host] Client session finished.");

                    // If client requested graceful shutdown, stop accept loop after response was sent.
                    if (session.ShutdownRequested)
                    {
                        _hostShutdownCts.Cancel();
                        break;
                    }
                }
            }
        }
    }
}
