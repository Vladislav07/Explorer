using System;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil;

namespace SolidPilot.Pil.Bridge
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            try
            {
                string hostPipe = PilProtocol.HostBridgePipeName;
                string addinPipe = PilProtocol.SwAddInPipeName;

                // Strict parameter parsing: no secrets accepted on command line, only transport pipe names.
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--host-pipe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        hostPipe = args[++i];
                    }
                    else if (string.Equals(a, "--addin-pipe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        addinPipe = args[++i];
                    }
                    else
                    {
                        Console.Error.WriteLine("[Bridge] invalid_args");
                        BridgeDiagnostics.Write("bridge_process_exited", null, 2, "reason=ConfigurationFailure", "exitCode=2");
                        return 2;
                    }
                }

                if (string.IsNullOrWhiteSpace(hostPipe) || string.IsNullOrWhiteSpace(addinPipe))
                {
                    Console.Error.WriteLine("[Bridge] invalid_pipe_name");
                    BridgeDiagnostics.Write("bridge_process_exited", null, 2, "reason=ConfigurationFailure", "exitCode=2");
                    return 2;
                }

                using (var stopCts = new CancellationTokenSource())
                {
                    Console.CancelKeyPress += (sender, e) =>
                    {
                        e.Cancel = true;
                        try { stopCts.Cancel(); } catch { }
                    };

                    // L-Bridge-A graceful stop from Host: BridgeProcessController closes child stdin (EOF) first.
                    _ = Task.Run(() =>
                    {
                        try { Console.In.Read(); } catch { }
                        try { stopCts.Cancel(); } catch { }
                    });

                    string bridgeInstanceId = Guid.NewGuid().ToString("D");
                    BridgeDiagnostics.Write("bridge_process_started", bridgeInstanceId, null, "reason=ProcessStarted", "state=Created");
                    var relay = new BridgeRelay(hostPipe, addinPipe, bridgeInstanceId);

                    try
                    {
                        int exitCode = await relay.RunAsync(stopCts.Token).ConfigureAwait(false);
                        string exitReason = string.IsNullOrWhiteSpace(relay.LastExitReason) ? "ProcessCompleted" : relay.LastExitReason;
                        BridgeDiagnostics.Write("bridge_process_exited", bridgeInstanceId, exitCode, "reason=" + exitReason, "exitCode=" + exitCode + "; state=Exited");
                        return exitCode;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("[Bridge] fatal " + ex.GetType().Name);
                        BridgeDiagnostics.Write("bridge_process_exited", bridgeInstanceId, 1, "reason=BridgeUnhandledFatalException", "exitCode=1; state=Exited");
                        return 1;
                    }
                }
            }
            finally
            {
                // P-8.6.1 (F-01): bounded drain of pending async Bridge log lines before process exit (never blocks indefinitely).
                try { BridgeDiagnostics.FlushPending(1500); } catch { }
            }
        }
    }
}
