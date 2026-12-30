using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Context;
using SolidPilot.Core.Context;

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
        private readonly KimiProvider _llmProvider;
        private readonly KimiProviderOptions _kimiOptions;
        private readonly ConversationPersistenceService _persistence;
        private readonly ModelContextLimitResolver _modelLimits;
        private readonly ITokenEstimator _remoteTokenEstimator;

        /// <summary>Optional Pairing UI service, bound late after integration components are constructed (P-4.1).</summary>
        public PairingUiIpcService PairingUiService { get; set; }

        public IpcServer(
            string pipeName,
            CancellationTokenSource hostShutdownCts,
            KimiProvider llmProvider = null,
            KimiProviderOptions kimiOptions = null,
            ConversationPersistenceService persistence = null,
            ModelContextLimitResolver modelLimits = null,
            ITokenEstimator remoteTokenEstimator = null)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                throw new ArgumentException("Pipe name must be non-empty.", nameof(pipeName));
            }

            _pipeName = pipeName;
            _hostShutdownCts = hostShutdownCts ?? throw new ArgumentNullException(nameof(hostShutdownCts));
            _llmProvider = llmProvider;
            _kimiOptions = kimiOptions;
            _persistence = persistence;
            _modelLimits = modelLimits;
            _remoteTokenEstimator = remoteTokenEstimator;
        }

        public async Task RunAsync(CancellationToken shutdownToken)
        {
            while (!shutdownToken.IsCancellationRequested)
            {
                NamedPipeServerStream serverStream;
                try
                {
                    serverStream = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                        65536,
                        65536);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Pipe name may still be briefly held by OS teardown from a previous instance. Retry with bound.
                    Console.WriteLine("[Host] Waiting to create pipe instance (" + ex.Message + ")...");
                    try
                    {
                        await Task.Delay(200, shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    continue;
                }

                using (serverStream)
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
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        // Transient accept failure: recreate server pipe instance and keep listening.
                        Console.WriteLine("[Host] Pipe accept failed: " + ex.Message);
                        try
                        {
                            await Task.Delay(100, shutdownToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        continue;
                    }

                    Console.WriteLine("[Host] Client connected.");

                    var session = new IpcClientSession(serverStream, _hostShutdownCts, _llmProvider, _kimiOptions, _persistence, _modelLimits, _remoteTokenEstimator, PairingUiService);
                    try
                    {
                        await session.RunAsync(shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        Console.WriteLine("[Host] Client connection ended: " + ex.Message);
                    }
                    catch (Exception ex)
                    {
                        // Isolate a faulty session so one connection can never take down the Host process.
                        Console.WriteLine("[Host] Session terminated with error: " + ex.GetType().Name + ": " + ex.Message);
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
