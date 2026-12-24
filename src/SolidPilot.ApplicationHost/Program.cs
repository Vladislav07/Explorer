using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Ipc;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.ApplicationHost
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            string pipeName = IpcDefaults.PipeName;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
                {
                    pipeName = args[i + 1];
                }
            }

            using (var shutdownCts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    shutdownCts.Cancel();
                };

                var server = new IpcServer(pipeName, shutdownCts);
                Console.WriteLine("[Host] Starting SolidPilot Application Host (.NET " +
                    Environment.Version + "), pipe=" + pipeName);

                try
                {
                    server.RunAsync(shutdownCts.Token).GetAwaiter().GetResult();
                    Console.WriteLine("[Host] Stopped cleanly.");
                    return 0;
                }
                catch (OperationCanceledException)
                {
                    Console.WriteLine("[Host] Stopped via cancellation.");
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[Host] Fatal startup/runtime error: " + ex.Message);
                    return 1;
                }
            }
        }
    }
}
