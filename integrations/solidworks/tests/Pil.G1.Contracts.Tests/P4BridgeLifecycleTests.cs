using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Core.Integration;

namespace Pil.G1.Contracts.Tests
{
    internal static partial class Program
    {
        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                // Never copy any nested external integrations folder into fresh Host dir
                File.Copy(file, Path.Combine(destDir, name), true);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(dir);
                if (string.Equals(name, "integrations", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirectoryRecursive(dir, Path.Combine(destDir, name));
            }
        }

        private static string CreateSafeGuidTempDir()
        {
            string name = Guid.NewGuid().ToString("N");
            string dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), name));
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string localSolidPilot = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot"));
            if (!dir.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(localSolidPilot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe temp directory path.");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDeleteTempDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir);
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(leaf, "N", out _)) return;
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch { }
        }

        private static void InitSeededChildDb(string dbPath, string adapterId)
        {
            var mgr = new SqliteConnectionManager(dbPath);
            new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(adapterId))
            {
                new SqliteAdapterRegistryRepository(mgr).SaveAdapterAsync(new PilAdapterRecord
                {
                    AdapterId = adapterId,
                    AdapterKind = "solidworks",
                    Status = PilAdapterStatuses.Active
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            SqliteConnection.ClearAllPools();
        }

        private static Process StartIsolatedHostFromDir(string hostExePath, string uiPipe, string bridgePipe, string addinPipe, string childDbPath)
        {
            string args = "--pipe \"" + uiPipe + "\" --bridge-pipe \"" + bridgePipe + "\" --addin-pipe \"" + addinPipe + "\"";
            var psi = new ProcessStartInfo(hostExePath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                WorkingDirectory = Path.GetDirectoryName(hostExePath)
            };
            psi.Environment["SOLIDPILOT_DB_PATH"] = childDbPath;
            return Process.Start(psi);
        }

        private static void TestP4BridgeLifecycleGroup()
        {
            RunTest("P4-31.01 Standard Bridge path computed relative to Host exe dir (with spaces, independent of CWD) and 5-file publish checker", () =>
            {
                string fakeHostExeDir = Path.Combine("C:\\", "Program Files", "SolidPilot Host App", "bin");
                string expected = Path.GetFullPath(Path.Combine(fakeHostExeDir, "integrations", "solidworks", "bridge", "SolidPilot.Pil.Bridge.exe"));
                string actual = BridgeProcessController.BuildStandardBridgeExePath(fakeHostExeDir);
                Check(string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase), "Standard Bridge path matches fixed relative location: " + actual);

                string liveResolved = BridgeProcessController.ResolveStandardBridgeExePathFromProcess();
                Check(!string.IsNullOrWhiteSpace(liveResolved) && Path.IsPathRooted(liveResolved)
                    && liveResolved.EndsWith(Path.Combine("integrations", "solidworks", "bridge", "SolidPilot.Pil.Bridge.exe"), StringComparison.OrdinalIgnoreCase),
                    "Live ProcessPath-based standard path ends with fixed relative path: " + liveResolved);

                string temp = CreateSafeGuidTempDir();
                try
                {
                    Check(BridgeProcessController.GetMissingPublishFiles(temp).Length == 5, "Empty dir reports all 5 files missing");
                    foreach (string f in BridgeProcessController.RequiredPublishFiles) File.WriteAllText(Path.Combine(temp, f), "x");
                    Check(BridgeProcessController.GetMissingPublishFiles(temp).Length == 0, "All 5 files present -> 0 missing");
                    File.Delete(Path.Combine(temp, "SolidPilot.Contracts.dll"));
                    Check(BridgeProcessController.GetMissingPublishFiles(temp).Length == 1
                        && BridgeProcessController.GetMissingPublishFiles(temp)[0] == "SolidPilot.Contracts.dll", "Missing Contracts.dll detected");
                }
                finally { SafeDeleteTempDir(temp); }
            });

            RunTest("P4-31.02 Static source guard: RedirectStandardError=false, no stderr reader, _stopping (BeginGracefulStop) before IPC close in Program.cs", () =>
            {
                string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(LocateHostExe()), "..", "..", "..", "..", ".."));
                // LocateHostExe may point to copied dir in other runs — fall back to walking up to SolidPilot.sln
                string dir = AppContext.BaseDirectory;
                while (!string.IsNullOrEmpty(dir) && !File.Exists(Path.Combine(dir, "SolidPilot.sln")))
                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Check(!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "SolidPilot.sln")), "Repo root with SolidPilot.sln found");
                repoRoot = dir;

                string progCs = File.ReadAllText(Path.Combine(repoRoot, "src", "SolidPilot.ApplicationHost", "Program.cs"));
                string ctrlCs = File.ReadAllText(Path.Combine(repoRoot, "src", "SolidPilot.ApplicationHost", "Integration", "BridgeProcessController.cs"));

                int finIdx = progCs.IndexOf("finally", progCs.IndexOf("await server.RunAsync(shutdownCts.Token)"), StringComparison.Ordinal);
                int stopFlagIdx = progCs.IndexOf("BeginGracefulStop()", finIdx, StringComparison.Ordinal);
                int cancelIdx = progCs.IndexOf("bridgeCts.Cancel()", finIdx, StringComparison.Ordinal);
                Check(finIdx > 0 && stopFlagIdx > finIdx && cancelIdx > stopFlagIdx, "_stopping (BeginGracefulStop) precedes bridgeCts.Cancel() in Program.cs finally");

                Check(ctrlCs.Contains("RedirectStandardError = false"), "RedirectStandardError = false in BridgeProcessController");
                Check(!ctrlCs.Contains("RedirectStandardError = true"), "RedirectStandardError = true never present");
                Check(ctrlCs.Contains("BeginGracefulStop();"), "StopAsync also sets BeginGracefulStop() internally");
                Check(BridgeProcessController.RequiredPublishFiles.Length == 5, "Exactly 5 required publish files defined");
            });

            RunTest("P4-31.03 Controller graceful stop: BeginGracefulStop set BEFORE closing IPC, child exits on EOF without Kill, ExitedUnexpectedly=false", () =>
            {
                string runnerExe = Process.GetCurrentProcess().MainModule.FileName;
                string pipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                string temp = CreateSafeGuidTempDir();
                string marker = Path.Combine(temp, "marker.txt");
                NamedPipeServerStream dummyT1 = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                BridgeProcessController ctrl = new BridgeProcessController(runnerExe, pipe, null, TimeSpan.FromSeconds(5));
                Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", marker);
                try
                {
                    Task acceptTask = dummyT1.WaitForConnectionAsync();
                    Check(ctrl.Start() && ctrl.IsStarted, "Controller started test Bridge stub");
                    int pid = ctrl.ChildProcessId.Value;

                    // Wait until marker file written and stub connected (or starting)
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!File.Exists(marker) && DateTime.UtcNow < deadline) Thread.Sleep(30);
                    Check(File.Exists(marker), "Marker file written by stub process");

                    // Required order: mark _stopping BEFORE closing IPC / stopping Bridge
                    ctrl.BeginGracefulStop();
                    Check(ctrl.IsStopping, "_stopping (IsStopping) already true immediately after BeginGracefulStop");
                    // StopAsync closes stdin (Bridge IPC) AFTER BeginGracefulStop already set _stopping above
                    ctrl.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                    try { dummyT1.Dispose(); } catch { }
                    Check(!ctrl.ExitedUnexpectedly, "Expected stop is NOT classified as unexpected exit");
                    Check(!ctrl.ForcedKillUsed, "Clean EOF stop did not need Kill");
                    Check(ctrl.RestartCount == 0, "RestartCount remains 0");
                    Check(!ctrl.IsBridgeProcessAlive, "Bridge process no longer alive");
                    Check(G5PidExited(pid), "Tracked child PID exited");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", null);
                    try { ctrl.Dispose(); } catch { }
                    try { dummyT1.Dispose(); } catch { }
                    SafeDeleteTempDir(temp);
                }
            });

            RunTest("P4-31.04 Controller unexpected exit monitor: abrupt child kill captured via ExitCode, BridgeExited event, NO auto-restart (RestartCount=0)", () =>
            {
                string runnerExe = Process.GetCurrentProcess().MainModule.FileName;
                string pipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                string temp = CreateSafeGuidTempDir();
                string marker = Path.Combine(temp, "marker.txt");
                NamedPipeServerStream dummyT1 = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                BridgeProcessController ctrl = new BridgeProcessController(runnerExe, pipe, null, TimeSpan.FromSeconds(5));
                using (var exitedSignal = new ManualResetEventSlim(false))
                {
                    int eventCount = 0;
                    ctrl.BridgeExited += code => { Interlocked.Increment(ref eventCount); exitedSignal.Set(); };

                    Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", marker);
                    try
                    {
                        Check(ctrl.Start(), "Controller started stub for abrupt-kill test");
                        int pid = ctrl.ChildProcessId.Value;

                        // Kill ONLY our own tracked stub child process to simulate abrupt Bridge crash
                        using (Process p = Process.GetProcessById(pid)) { p.Kill(); }

                        Check(exitedSignal.Wait(8000), "BridgeExited event fired after abrupt child exit");
                        Check(ctrl.ExitedUnexpectedly, "ExitedUnexpectedly == true after abrupt kill");
                        Check(ctrl.LastExitCode.HasValue, "LastExitCode captured by monitor");
                        Check(string.Equals(ctrl.LastFailureCode, "BridgeProcessUnavailable", StringComparison.Ordinal), "LastFailureCode = BridgeProcessUnavailable");

                        // Verify NO auto-restart after waiting beyond process exit
                        Thread.Sleep(1200);
                        Check(ctrl.RestartCount == 0, "RestartCount still 0 after abrupt exit");
                        Check(ctrl.ChildProcessId == pid, "Controller did not replace child PID with a restarted Bridge");
                        Check(G5PidExited(pid), "Original child PID remains exited (never restarted)");
                        Check(eventCount == 1, "Exit event fired once (not looped)");
                    }
                    finally
                    {
                        Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", null);
                        try { ctrl.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
                        try { dummyT1.Dispose(); } catch { }
                        SafeDeleteTempDir(temp);
                    }
                }
            });

            RunTest("P4-31.05 Controller hung child ignoring stdin EOF: bounded StopAsync escalates to Kill only own PID within limit and marks ForcedKillUsed", () =>
            {
                string runnerExe = Process.GetCurrentProcess().MainModule.FileName;
                string pipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                string temp = CreateSafeGuidTempDir();
                string marker = Path.Combine(temp, "marker.txt");
                BridgeProcessController ctrl = new BridgeProcessController(runnerExe, pipe, null, TimeSpan.FromMilliseconds(300));

                Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", marker);
                Environment.SetEnvironmentVariable("P4_TEST_HANG_IGNORE_STDIN", "1");
                var sw = Stopwatch.StartNew();
                try
                {
                    Check(ctrl.Start(), "Hung-mode stub started");
                    int pid = ctrl.ChildProcessId.Value;
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!File.Exists(marker) && DateTime.UtcNow < deadline) Thread.Sleep(25);

                    ctrl.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                    sw.Stop();
                    Check(ctrl.IsStopping, "IsStopping set");
                    Check(ctrl.ForcedKillUsed, "ForcedKillUsed set when process ignored stdin EOF past timeout");
                    Check(!ctrl.ExitedUnexpectedly, "Host-initiated Kill on shutdown is NOT classified as unexpected exit");
                    Check(G5PidExited(pid), "Hung child PID terminated");
                    Check(sw.ElapsedMilliseconds < 9000, "StopAsync completed within bounded time (<9s): " + sw.ElapsedMilliseconds + " ms");
                }
                finally
                {
                    sw.Stop();
                    Environment.SetEnvironmentVariable("P4_TEST_HANG_IGNORE_STDIN", null);
                    Environment.SetEnvironmentVariable("PIL_G4_BRIDGE_MARKER", null);
                    try { ctrl.Dispose(); } catch { }
                    SafeDeleteTempDir(temp);
                }
            });

            RunTest("P4-31.06 Child Host without --bridge-exe and incomplete publish set: Bridge NOT launched, publish diagnostic written, UI Ping and clean exit 0 work", () =>
            {
                string rootTemp = CreateSafeGuidTempDir();
                Process host = null;
                try
                {
                    string hostDir = Path.Combine(rootTemp, "host");
                    string hostExeSrc = LocateHostExe();
                    CopyDirectoryRecursive(Path.GetDirectoryName(hostExeSrc), hostDir);
                    string bridgeDestDir = Path.Combine(hostDir, "integrations", "solidworks", "bridge");
                    string bridgePubSrc = Path.GetDirectoryName(G5LocateBridgeExe());
                    CopyDirectoryRecursive(bridgePubSrc, bridgeDestDir);
                    // Remove ONE required file (.deps.json) while keeping .exe present — .exe must NEVER be launched
                    File.Delete(Path.Combine(bridgeDestDir, "SolidPilot.Pil.Bridge.deps.json"));
                    string[] missing = BridgeProcessController.GetMissingPublishFiles(bridgeDestDir);
                    Check(missing.Length == 1 && missing[0] == "SolidPilot.Pil.Bridge.deps.json", "Precondition: exactly deps.json missing in test publish set");

                    string logPath = SolidPilot.ApplicationHost.Diagnostics.DiagnosticLogger.CurrentLogPath;
                    long offsetBefore = File.Exists(logPath) ? new FileInfo(logPath).Length : 0L;

                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bPipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                    string aPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string dbPath = Path.Combine(rootTemp, "child.db");
                    InitSeededChildDb(dbPath, null);

                    host = StartIsolatedHostFromDir(Path.Combine(hostDir, "SolidPilot.ApplicationHost.exe"), uiPipe, bPipe, aPipe, dbPath);
                    using (var ui = ConnectPipeClient(uiPipe, 20000))
                    {
                        var ping = UiPing(ui, "p4-incomplete-ping");
                        Check(ping != null, "UI Ping works even when Bridge publish incomplete");
                        Thread.Sleep(1500); // give integration task time to run pre-launch check and log
                        var sh = UiShutdown(ui);
                        Check(sh.Accepted, "UI Shutdown accepted");
                        Check(host.WaitForExit(15000) && host.ExitCode == 0, "Host exited cleanly with code 0 despite missing Bridge files");
                    }

                    string newLog = "";
                    if (File.Exists(logPath))
                    {
                        using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            fs.Seek(Math.Min(offsetBefore, fs.Length), SeekOrigin.Begin);
                            using (var sr = new StreamReader(fs)) newLog = sr.ReadToEnd();
                        }
                    }
                    Check(newLog.Contains("bridge_publish_incomplete") && newLog.Contains("SolidPilot.Pil.Bridge.deps.json"),
                        "DiagnosticLogger recorded bridge_publish_incomplete naming missing deps.json");
                }
                finally
                {
                    if (host != null)
                    {
                        try { if (!host.HasExited) host.Kill(); } catch { }
                        host.Dispose();
                    }
                    SqliteConnection.ClearAllPools();
                    SafeDeleteTempDir(rootTemp);
                }
            });

            RunTest("P4-31.07 Child Host WITHOUT --bridge-exe and COMPLETE 5-file publish launches real Bridge from fixed relative path, reaches Ready and stops cleanly (L-Bridge-A)", () =>
            {
                string rootTemp = CreateSafeGuidTempDir();
                Process host = null;
                AddInSimulatorNode node = null;
                try
                {
                    string hostDir = Path.Combine(rootTemp, "host");
                    string hostExeSrc = LocateHostExe();
                    CopyDirectoryRecursive(Path.GetDirectoryName(hostExeSrc), hostDir);
                    string bridgeDestDir = Path.Combine(hostDir, "integrations", "solidworks", "bridge");
                    string bridgePubSrc = Path.GetDirectoryName(G5LocateBridgeExe());
                    CopyDirectoryRecursive(bridgePubSrc, bridgeDestDir);
                    Check(BridgeProcessController.GetMissingPublishFiles(bridgeDestDir).Length == 0, "All 5 publish files present at standard relative location");

                    string aid = NewLowerGuid();
                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bPipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                    string aPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string dbPath = Path.Combine(rootTemp, "child.db");
                    InitSeededChildDb(dbPath, aid);

                    node = new AddInSimulatorNode(aPipe, aid, PilTestSecretFixture.GetTestSecret(aid));
                    node.Start();

                    // NO --bridge-exe argument! Standard path inside copied Host directory must be used.
                    host = StartIsolatedHostFromDir(Path.Combine(hostDir, "SolidPilot.ApplicationHost.exe"), uiPipe, bPipe, aPipe, dbPath);

                    bool ready = WaitUntil(() => string.Equals(node.State, "Ready", StringComparison.Ordinal) && node.LastClientPid > 0, 25000);
                    Check(ready, "Real Bridge launched from standard relative path and reached Ready through E2E handshake (state=" + node.State + ")");
                    int bridgePid = node.LastClientPid;

                    using (var ui = ConnectPipeClient(uiPipe, 10000))
                    {
                        Check(UiPing(ui, "p4-std-ping") != null, "UI Ping works while standard Bridge running");
                        var sh = UiShutdown(ui);
                        Check(sh.Accepted, "HostShutdownRequest accepted");
                    }
                    Check(host.WaitForExit(15000) && host.ExitCode == 0, "Host stopped cleanly with exit code 0");
                    Check(WaitUntil(() => G5PidExited(bridgePid), 8000), "Child Bridge from standard relative path exited cleanly on Host shutdown (L-Bridge-A)");
                }
                finally
                {
                    if (node != null) { try { node.Dispose(); } catch { } }
                    if (host != null)
                    {
                        try { if (!host.HasExited) host.Kill(); } catch { }
                        host.Dispose();
                    }
                    SqliteConnection.ClearAllPools();
                    SafeDeleteTempDir(rootTemp);
                }
            });
        }
    }
}
