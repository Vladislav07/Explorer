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
                    return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(hostPipe) || string.IsNullOrWhiteSpace(addinPipe))
            {
                Console.Error.WriteLine("[Bridge] invalid_pipe_name");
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
                var relay = new BridgeRelay(hostPipe, addinPipe, bridgeInstanceId);

                try
                {
                    return await relay.RunAsync(stopCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[Bridge] fatal " + ex.GetType().Name);
                    return 1;
                }
            }
        }
    }
}
