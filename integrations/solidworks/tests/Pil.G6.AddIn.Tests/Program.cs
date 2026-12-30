using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using SolidPilot.Contracts.Pil;
using SolidPilot.Pil.SolidWorksAddIn;

namespace Pil.G6.AddIn.Tests
{
    internal static partial class Program
    {
        internal const string ApprovedClsid = "C44D1D03-1DD1-4D2B-9C12-495F3E768E68";
        internal const string ApprovedClsidLower = "c44d1d03-1dd1-4d2b-9c12-495f3e768e68";
        internal const string IswAddinGuidLower = "da306a0d-eac5-4406-8610-b1da805d9270";

        private const string ExpectedSlnSha = "d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4";
        private const string ExpectedContractsProjSha = "b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619";
        private const string ExpectedCoreProjSha = "9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838";
        private const string ExpectedHostProjSha = "b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0";
        private const string ExpectedUiProjSha = "bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92";

        private static int _passed;
        private static int _failed;
        private static string _currentGroup = "";
        private static string _groupPrefixFilter;
        private static readonly List<string> Failures = new List<string>();

        private static Control _mainStaControl;
        private static int _mainStaThreadId;
        private static int _exitCode = 1;
        private static readonly ManualResetEventSlim WorkerDone = new ManualResetEventSlim(false);

        // Baseline read-only safety snapshots (never opened for write, never touched in DB).
        private static string[] _regAddInsBefore;
        private static bool _regClsidExistsBefore;
        private static int[] _sldworksPidsBefore;
        private static bool _userDbExistsBefore;
        private static long _userDbLengthBefore;
        private static DateTime _userDbWriteUtcBefore;
        private static readonly List<int> TrackedBridgePids = new List<int>();
        private static readonly object TrackedPidGate = new object();

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            // Must run BEFORE any test: read-only snapshots of safety baselines.
            CaptureSafetyBaselines();

            if (args != null)
            {
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (string.Equals(args[i], "--group-prefix", StringComparison.Ordinal))
                    {
                        _groupPrefixFilter = args[i + 1];
                        break;
                    }
                }
            }

            _mainStaThreadId = Thread.CurrentThread.ManagedThreadId;
            _mainStaControl = new Control();
            IntPtr h = _mainStaControl.Handle;

            var startTimer = new System.Windows.Forms.Timer { Interval = 40 };
            startTimer.Tick += delegate
            {
                startTimer.Stop();
                var worker = new Thread(WorkerEntry);
                worker.IsBackground = true;
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            };
            startTimer.Start();

            try
            {
                // Real WinForms message loop on main STA — processes BeginInvoke from AddInStaDispatcher.
                Application.Run(new ApplicationContext());
            }
            finally
            {
                startTimer.Dispose();
                try { _mainStaControl.Dispose(); } catch { }
            }

            WorkerDone.Wait(TimeSpan.FromSeconds(10));
            return _exitCode;
        }

        private static void WorkerEntry()
        {
            try
            {
                Console.WriteLine("MAIN_STA_THREAD_ID=" + _mainStaThreadId + " WORKER_THREAD_ID=" + Thread.CurrentThread.ManagedThreadId);
                RunGroup("1. AddIn project/metadata isolation, CLSID and dependencies", TestG6BuildAndMetadataGroup);
                RunGroup("2. AddIn lifecycle and STA execution", TestG6LifecycleAndStaGroup);
                RunGroup("3. AddIn admission guard (Idle/Suspended) and F-MIN-01 on production code", TestG6AdmissionAndFMin01Group);
                RunGroup("4. AddIn cancel, F-MIN-02 loss, new-session sync rules", TestG6CancelAndFMin02Group);
                RunGroup("5. AddIn Stop() bounded without hang (idle and silent client)", TestG6StopGroup);
                RunGroup("6. Production AddIn end-to-end with external Bridge G-5 process", TestG6WithExternalBridgeGroup);
                RunGroup("7. Side-effects, registry, DB metadata and process hygiene", TestG6SideEffectsGroup);
                RunGroup("8. P-4 AddIn provisioning client, secret store and D.1.6 Ready gate", TestP4AddInProvisioningGroup);
                RunGroup("9. P-4.1 AddIn candidate mode (net48, fake stores, bounded loop, stop after Pairing)", TestP41AddInCandidateModeGroup);
                RunGroup("10. P-4.1.1 AddIn identity persistence, secret 4-state classification and heartbeat shutdown", TestP411AddInReliabilityGroup);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FATAL-WORKER] " + ex.GetType().Name + ": " + ex.Message);
                _failed++;
            }
            finally
            {
                _exitCode = _failed == 0 ? 0 : 1;
                Console.WriteLine("=====================================================");
                Console.WriteLine(string.Format("SUMMARY: Passed = {0}, Failed = {1}, Total = {2}, Skipped = 0", _passed, _failed, _passed + _failed));
                if (_failed > 0)
                {
                    foreach (string f in Failures) Console.WriteLine("  FAILED: " + f);
                }
                WorkerDone.Set();
                try
                {
                    if (_mainStaControl != null && !_mainStaControl.IsDisposed)
                        _mainStaControl.BeginInvoke((Action)(() => Application.ExitThread()));
                }
                catch
                {
                    try { Application.ExitThread(); } catch { }
                }
            }
        }

        private static void RunGroup(string name, Action body)
        {
            if (!string.IsNullOrEmpty(_groupPrefixFilter) && !name.StartsWith(_groupPrefixFilter, StringComparison.Ordinal)) return;
            _currentGroup = name;
            int p0 = _passed, f0 = _failed;
            Console.WriteLine("=== GROUP: " + name + " ===");
            try { body(); }
            catch (Exception ex)
            {
                _failed++;
                Failures.Add(name + " group exception: " + ex);
                Console.WriteLine("[GROUP-ERROR] " + ex);
            }
            Console.WriteLine(string.Format("Group result ({0}): Passed = {1}, Failed = {2}", name, _passed - p0, _failed - f0));
        }

        private static void RunTest(string name, Action testBody)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                testBody();
                sw.Stop();
                _passed++;
                Console.WriteLine(string.Format("[PASS] {0} ({1} ms)", name, sw.ElapsedMilliseconds));
            }
            catch (Exception ex)
            {
                sw.Stop();
                _failed++;
                string msg = string.Format("{0} / {1} -> {2}: {3}", _currentGroup, name, ex.GetType().Name, ex.Message);
                Failures.Add(msg);
                Console.WriteLine("[FAIL] " + msg + " (" + sw.ElapsedMilliseconds + " ms)");
            }
        }

        private static void Check(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException("Check failed: " + what);
        }

        private static void CheckEq<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new InvalidOperationException(string.Format("Check failed ({0}): expected <{1}> but was <{2}>", what, expected, actual));
        }

        /// <summary>
        /// Marshals work onto main STA and blocks ONLY the calling background test thread (never main STA).
        /// </summary>
        internal static T RunOnMainSta<T>(Func<T> work, int timeoutMs = 10000)
        {
            if (Thread.CurrentThread.ManagedThreadId == _mainStaThreadId)
                throw new InvalidOperationException("RunOnMainSta must not be called on main STA thread (would block message pump).");
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _mainStaControl.BeginInvoke((Action)(() =>
            {
                try { tcs.TrySetResult(work()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));
            if (!tcs.Task.Wait(timeoutMs)) throw new TimeoutException("Timed out waiting for main STA work.");
            return tcs.Task.GetAwaiter().GetResult();
        }

        internal static AddInRuntimeController StartControllerOnMainSta(string pipeName, string adapterId, byte[] secret, FakeCadStatusSource fake)
        {
            return RunOnMainSta(() =>
            {
                fake.ExpectedStaThreadId = _mainStaThreadId;
                var controller = new AddInRuntimeController(pipeName, adapterId, secret);
                bool ok = controller.StartOnCurrentStaThread(fake);
                if (!ok) throw new InvalidOperationException("StartOnCurrentStaThread returned false.");
                return controller;
            });
        }

        internal static string NewLowerGuid() { return Guid.NewGuid().ToString("D"); }

        internal static string NewTestPipe(string role)
        {
            string n = "SolidPilot.Test." + role + ".G6." + Guid.NewGuid().ToString("N");
            if (!n.StartsWith("SolidPilot.Test.", StringComparison.Ordinal)
                || string.Equals(n, PilProtocol.SwAddInPipeName, StringComparison.Ordinal)
                || string.Equals(n, PilProtocol.HostBridgePipeName, StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe pipe name.");
            return n;
        }

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "SolidPilot.sln"))) return Path.GetFullPath(dir);
                dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            throw new InvalidOperationException("SolidPilot.sln repo root not found.");
        }

        private static string LocateExternalBridgeExe()
        {
            string root = FindRepoRoot();
            string publish = Path.Combine(root, "integrations", "solidworks", "bridge", "bin", "Release", "net10.0", "publish", "SolidPilot.Pil.Bridge.exe");
            if (File.Exists(publish)) return publish;
            string bin = Path.Combine(root, "integrations", "solidworks", "bridge", "bin", "Release", "net10.0", "SolidPilot.Pil.Bridge.exe");
            if (File.Exists(bin)) return bin;
            throw new FileNotFoundException("External Bridge G-5 exe not found; publish Bridge first.", publish);
        }

        private static Process LaunchExternalBridge(string bridgeExe, string t1Pipe, string addinPipe)
        {
            var psi = new ProcessStartInfo(bridgeExe, "--host-pipe \"" + t1Pipe + "\" --addin-pipe \"" + addinPipe + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            Process p = Process.Start(psi);
            if (p == null) throw new InvalidOperationException("Process.Start returned null for external Bridge.");
            lock (TrackedPidGate) TrackedBridgePids.Add(p.Id);
            return p;
        }

        private static void StopTrackedProcessOnly(Process p, int gracefulMs = 3000)
        {
            if (p == null) return;
            try
            {
                bool exited = false;
                try { exited = p.HasExited; } catch { exited = true; }
                if (!exited)
                {
                    try { p.StandardInput.Close(); } catch { }
                    try { p.WaitForExit(gracefulMs); } catch { }
                    try { exited = p.HasExited; } catch { exited = true; }
                    if (!exited)
                    {
                        try { p.Kill(); } catch { }
                        try { p.WaitForExit(5000); } catch { }
                    }
                }
            }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }

        private static bool IsPidExited(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid)) return p.HasExited;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
        }

        private static void StopControllerBounded(AddInRuntimeController controller)
        {
            if (controller == null) return;
            try { controller.Stop(); } catch { }
            try { controller.Dispose(); } catch { }
        }

        private static HostSideE2EPeer DirectHandshakeToReady(AddInRuntimeController controller, byte[] secret, out string error)
        {
            string aid = controller.Session.AdapterId;
            string bid = NewLowerGuid();
            HostSideE2EPeer peer = HostSideE2EPeer.ConnectDirectT2(controller.PipeName, 8000);
            try
            {
                peer.SendBridgeT2Greeting(bid);
                if (!peer.DoHostHandshakeToAuthResult(aid, secret, null, out error)) { peer.Dispose(); return null; }
                if (peer.CompleteRegistration(aid, NewLowerGuid(), out error) == null) { peer.Dispose(); return null; }
                if (!Net48PipeFactory.WaitUntil(() => controller.State == AddInSessionState.StateReady, 8000))
                {
                    error = "TimeoutWaitingReady";
                    peer.Dispose();
                    return null;
                }
                error = null;
                return peer;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                peer.Dispose();
                return null;
            }
        }

        private static void CaptureSafetyBaselines()
        {
            _regAddInsBefore = ReadAddInsRegistryKeyNamesReadOnly();
            _regClsidExistsBefore = RegistryKeyExistsReadOnly(@"SOFTWARE\Classes\CLSID\{" + ApprovedClsid + "}");
            _sldworksPidsBefore = GetProcessIdsSafe("SLDWORKS");

            string dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot", "solidpilot.db");
            var fi = new FileInfo(dbPath); // FileInfo metadata only — never opened as SQLite
            _userDbExistsBefore = fi.Exists;
            if (fi.Exists)
            {
                _userDbLengthBefore = fi.Length;
                _userDbWriteUtcBefore = fi.LastWriteTimeUtc;
            }
        }

        private static string[] ReadAddInsRegistryKeyNamesReadOnly()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\SolidWorks\AddIns", false))
            {
                if (key == null) return new string[0];
                return key.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        private static bool RegistryKeyExistsReadOnly(string subKeyPath)
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(subKeyPath, false))
                return key != null;
        }

        private static int[] GetProcessIdsSafe(string processName)
        {
            Process[] procs = Process.GetProcessesByName(processName);
            try { return procs.Select(p => p.Id).OrderBy(i => i).ToArray(); }
            finally { foreach (Process p in procs) { try { p.Dispose(); } catch { } } }
        }

        private static string Sha256OfFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        // ---------------- Group 1: metadata / dependencies / CLSID ----------------

        private static void TestG6BuildAndMetadataGroup()
        {
            RunTest("Metadata: assembly ComVisible(false), SwAddinEntry ComVisible(true), exact approved CLSID, ISwAddin GUID and no ComRegisterFunction", () =>
            {
                Assembly addInAsm = typeof(SwAddinEntry).Assembly;
                var asmCom = (ComVisibleAttribute)Attribute.GetCustomAttribute(addInAsm, typeof(ComVisibleAttribute));
                Check(asmCom != null && !asmCom.Value, "Assembly-level ComVisible attribute must be false");

                Type entry = typeof(SwAddinEntry);
                var clsCom = (ComVisibleAttribute)Attribute.GetCustomAttribute(entry, typeof(ComVisibleAttribute));
                Check(clsCom != null && clsCom.Value, "SwAddinEntry must have ComVisible(true)");

                var guidAttr = (GuidAttribute)Attribute.GetCustomAttribute(entry, typeof(GuidAttribute));
                Check(guidAttr != null && string.Equals(guidAttr.Value, ApprovedClsid, StringComparison.OrdinalIgnoreCase),
                    "GuidAttribute equals approved CLSID " + ApprovedClsid + " (actual " + (guidAttr != null ? guidAttr.Value : "null") + ")");
                Check(entry.GUID == Guid.Parse(ApprovedClsid), "Type.GUID equals approved CLSID");

                var prog = (ProgIdAttribute)Attribute.GetCustomAttribute(entry, typeof(ProgIdAttribute));
                Check(prog != null && prog.Value == "SolidPilot.SolidWorks.AddIn", "ProgId attribute present and correct");
                var ci = (ClassInterfaceAttribute)Attribute.GetCustomAttribute(entry, typeof(ClassInterfaceAttribute));
                Check(ci != null && ci.Value == ClassInterfaceType.None, "ClassInterfaceType.None attribute");

                Type[] interfaces = entry.GetInterfaces();
                Type isw = interfaces.FirstOrDefault(t => t.Name == "ISwAddin" && t.Assembly == addInAsm);
                Check(isw != null, "SwAddinEntry implements embedded ISwAddin from its own assembly (EmbedInteropTypes=true)");
                Check(isw.GUID.ToString("D").ToLowerInvariant() == IswAddinGuidLower, "ISwAddin interface GUID == da306a0d-...");

                var m1 = entry.GetMethod("ConnectToSW", new[] { typeof(object), typeof(int) });
                var m2 = entry.GetMethod("DisconnectFromSW", Type.EmptyTypes);
                Check(m1 != null && m1.ReturnType == typeof(bool) && m2 != null && m2.ReturnType == typeof(bool), "ISwAddin method signatures bool ConnectToSW(object,int) / bool DisconnectFromSW()");

                var regMethods = entry.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Where(m => Attribute.IsDefined(m, typeof(ComRegisterFunctionAttribute), false) || Attribute.IsDefined(m, typeof(ComUnregisterFunctionAttribute), false));
                Check(!regMethods.Any(), "SwAddinEntry has zero [ComRegisterFunction]/[ComUnregisterFunction] methods");
            });

            RunTest("References/dependencies: csproj only Contracts + BCL + embedded Interop, DLL assembly refs no Sqlite/Host/Core, embedded Interop types present", () =>
            {
                string root = FindRepoRoot();
                Assembly addInAsm = typeof(SwAddinEntry).Assembly;
                string[] refs = addInAsm.GetReferencedAssemblies().Select(r => r.Name).ToArray();
                Console.WriteLine("AddIn referenced assemblies: " + string.Join(", ", refs));
                Check(!refs.Contains("Microsoft.Data.Sqlite") && !refs.Contains("SolidPilot.ApplicationHost") && !refs.Contains("SolidPilot.Core") && !refs.Contains("SolidWorks.Interop.sldworks") && !refs.Contains("SolidWorks.Interop.swpublished"),
                    "AddIn.dll has no Sqlite/Host/Core or non-embedded Interop assembly references");
                Check(refs.Contains("SolidPilot.Contracts") && refs.Contains("System.Windows.Forms"), "AddIn.dll references SolidPilot.Contracts and System.Windows.Forms");

                Type sourceType = typeof(SwCadStatusSource);
                var isldCtor = sourceType.GetConstructors();
                Check(isldCtor.Length == 1 && isldCtor[0].GetParameters()[0].ParameterType == typeof(object), "SwCadStatusSource ctor(object) signature");
                MethodInfo mSnap = sourceType.GetMethod("GetStatusSnapshot");
                Check(mSnap != null && mSnap.GetParameters().Length == 2 && mSnap.GetParameters()[0].ParameterType == typeof(CancellationToken) && mSnap.ReturnType == typeof(CadStatusSnapshot),
                    "ICadStatusSource.GetStatusSnapshot signature verified");
                Check(sourceType.GetMethod("VerifyStateForNewSession") != null, "ICadStatusSource.VerifyStateForNewSession present");

                string realAddInProj = Path.Combine(root, "integrations", "solidworks", "addin", "SolidPilot.Pil.SolidWorksAddIn.csproj");
                string xml = File.ReadAllText(realAddInProj);
                Check(!xml.Contains("PackageReference"), "AddIn csproj has zero PackageReference strings");
                Check(!xml.Contains("swconst"), "AddIn csproj does not reference swconst");
                Check(xml.Contains("<EmbedInteropTypes>true</EmbedInteropTypes>") && xml.Contains("<Private>false</Private>"), "EmbedInteropTypes=true and Private=false configured");

                Check(Sha256OfFile(Path.Combine(root, "SolidPilot.sln")) == ExpectedSlnSha, "SolidPilot.sln unchanged");
                Check(Sha256OfFile(Path.Combine(root, "src", "SolidPilot.Contracts", "SolidPilot.Contracts.csproj")) == ExpectedContractsProjSha, "Contracts.csproj unchanged");
                Check(Sha256OfFile(Path.Combine(root, "src", "SolidPilot.Core", "SolidPilot.Core.csproj")) == ExpectedCoreProjSha, "Core.csproj unchanged");
                Check(Sha256OfFile(Path.Combine(root, "src", "SolidPilot.ApplicationHost", "SolidPilot.ApplicationHost.csproj")) == ExpectedHostProjSha, "ApplicationHost.csproj unchanged");
                Check(Sha256OfFile(Path.Combine(root, "src", "SolidPilot.UI", "SolidPilot.UI.csproj")) == ExpectedUiProjSha, "UI.csproj unchanged");
            });

            RunTest("Build output folders contain AddIn.dll + Contracts.dll and NO Interop copies / NO Sqlite DLL", () =>
            {
                string runnerDir = AppContext.BaseDirectory;
                Check(File.Exists(Path.Combine(runnerDir, "SolidPilot.Pil.SolidWorksAddIn.dll")), "Runner output has SolidPilot.Pil.SolidWorksAddIn.dll");
                Check(File.Exists(Path.Combine(runnerDir, "SolidPilot.Contracts.dll")), "Runner output has SolidPilot.Contracts.dll");

                string root = FindRepoRoot();
                string addInBin = Path.Combine(root, "integrations", "solidworks", "addin", "bin", "Release", "net48");
                Check(File.Exists(Path.Combine(addInBin, "SolidPilot.Pil.SolidWorksAddIn.dll")), "AddIn Release/net48 output has SolidPilot.Pil.SolidWorksAddIn.dll");

                foreach (string folder in new[] { runnerDir, addInBin })
                {
                    Check(!File.Exists(Path.Combine(folder, "SolidWorks.Interop.sldworks.dll")), "No SolidWorks.Interop.sldworks.dll in " + folder);
                    Check(!File.Exists(Path.Combine(folder, "SolidWorks.Interop.swpublished.dll")), "No SolidWorks.Interop.swpublished.dll in " + folder);
                    Check(!File.Exists(Path.Combine(folder, "SolidWorks.Interop.swconst.dll")), "No SolidWorks.Interop.swconst.dll in " + folder);
                    Check(!File.Exists(Path.Combine(folder, "Microsoft.Data.Sqlite.dll")), "No Microsoft.Data.Sqlite.dll in " + folder);
                }
            });

            RunTest("CLSID uniqueness via read-only registry snapshot and non-equality with foreign template GUID", () =>
            {
                string[] keys = ReadAddInsRegistryKeyNamesReadOnly();
                string braces = "{" + ApprovedClsid + "}";
                Check(!keys.Any(k => string.Equals(k, braces, StringComparison.OrdinalIgnoreCase)), "Approved CLSID not among registered AddIns subkeys (count=" + keys.Length + ")");
                Check(!string.Equals(ApprovedClsidLower, "5e5c75c4-8b5d-4f5b-9b32-201900000001", StringComparison.OrdinalIgnoreCase), "Approved CLSID is NOT foreign template CLSID");
                Check(!RegistryKeyExistsReadOnly(@"SOFTWARE\Classes\CLSID\{" + ApprovedClsid + "}"), "Approved CLSID is not registered in HKLM Classes\\CLSID");
            });
        }
    }
}
