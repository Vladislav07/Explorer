using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using CoreOperationStatuses = SolidPilot.Core.Integration.PilOperationStatuses;
using PilOperationStatuses = SolidPilot.Contracts.Pil.PilOperationStatuses;

namespace Pil.G1.Contracts.Tests
{
    internal static partial class Program
    {
        private static readonly UTF8Encoding StrictUtf8NoBom = new UTF8Encoding(false, true);
        private static readonly List<string> Failures = new List<string>();
        private static int _passedCount;
        private static int _failedCount;
        private static string _currentGroup = "";
        private static string _groupPrefixFilter;

        private const string RichText =
            "Кириллица \"кавычки\" и 'апостроф'\nСтрока LF\r\nСтрока CRLF\tТабуляция\\Путь\\Файл <> & % @ # $ ^ { } [ ] / ; += | ~ ! ?" +
            "\r\nЮникод: 😀漢字🚀 Конец";

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            // Child Bridge stub mode (started by BridgeProcessController with standard --host-pipe / --addin-pipe args).
            // Never runs tests, never opens DB/CM/network — only loops on the given Named Pipe until EOF/stdin close.
            if (args != null && args.Contains("--host-pipe"))
            {
                return RunBridgeStubAsync(args).GetAwaiter().GetResult();
            }

            // Optional debugging filter (default null -> all groups run unchanged). Final user-DB check below always runs.
            for (int ai = 0; args != null && ai + 1 < args.Length; ai++)
            {
                if (string.Equals(args[ai], "--group-prefix", StringComparison.Ordinal)) { _groupPrefixFilter = args[ai + 1]; break; }
            }

            // G-3 DB safety guard: set SOLIDPILOT_DB_PATH to a brand-new temp file BEFORE any DB code runs,
            // never to the user's real DB. Every G-3 test uses its own verified %TEMP% GUID folder as well.
            // P-8.6 journal isolation guard: diagnostics directory MUST be explicitly supplied inside %TEMP%.
            // If isolation is missing/invalid, the runner aborts before running ANY group (never falls back to user logs).
            string tempRootFull = Path.GetFullPath(Path.GetTempPath());
            string tempRootWithSep = tempRootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string userSolidPilotRootForStringCompareOnly = Path.GetFullPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot"));

            string requestedDiagDir = Environment.GetEnvironmentVariable("SOLIDPILOT_DIAGNOSTICS_DIR");
            string resolvedDiagDir = null;
            try { resolvedDiagDir = string.IsNullOrWhiteSpace(requestedDiagDir) ? null : Path.GetFullPath(requestedDiagDir.Trim()); }
            catch { resolvedDiagDir = null; }

            bool diagDirInsideTemp = !string.IsNullOrEmpty(resolvedDiagDir)
                && (resolvedDiagDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)
                    .StartsWith(tempRootWithSep, StringComparison.OrdinalIgnoreCase)
                && !(resolvedDiagDir + Path.DirectorySeparatorChar)
                    .StartsWith(userSolidPilotRootForStringCompareOnly + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            if (!diagDirInsideTemp)
            {
                Console.Error.WriteLine("[P8.6 GUARD FAIL] SOLIDPILOT_DIAGNOSTICS_DIR must be explicitly set to a path inside %TEMP%. Tests NOT started.");
                return 2;
            }

            string guardDir = Path.Combine(resolvedDiagDir, "isolated-db");
            string guardDbPath = Path.Combine(guardDir, "guard.db");
            string previousEnvDbPath = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");
            try
            {
                Directory.CreateDirectory(resolvedDiagDir);
                Directory.CreateDirectory(guardDir);
                Environment.SetEnvironmentVariable("SOLIDPILOT_DIAGNOSTICS_DIR", resolvedDiagDir);
                Environment.SetEnvironmentVariable("SOLIDPILOT_TEST_ISOLATION", "1");
                Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", guardDbPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[P8.6 GUARD FAIL] Failed to configure isolated directories (" + ex.GetType().Name + "). Tests NOT started.");
                return 2;
            }

            string resolvedLoggerLogPath = null;
            try { resolvedLoggerLogPath = SolidPilot.ApplicationHost.Diagnostics.DiagnosticLogger.CurrentLogPath; } catch { }
            if (string.IsNullOrWhiteSpace(resolvedLoggerLogPath)
                || !Path.GetFullPath(Path.GetDirectoryName(resolvedLoggerLogPath)).Equals(
                    Path.GetFullPath(resolvedDiagDir), StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("[P8.6 GUARD FAIL] Host DiagnosticLogger.CurrentLogPath is outside isolated diag dir. Tests NOT started.");
                return 2;
            }

            Console.WriteLine("[P8.6 ISOLATION OK] SOLIDPILOT_DIAGNOSTICS_DIR=" + resolvedDiagDir);
            Console.WriteLine("[P8.6 ISOLATION OK] Host DiagnosticLogger.CurrentLogPath=" + resolvedLoggerLogPath);
            Console.WriteLine("[P8.6 ISOLATION OK] Bridge and AddIn use the same SOLIDPILOT_DIAGNOSTICS_DIR; SOLIDPILOT_TEST_ISOLATION=1");
            Console.WriteLine("[P8.6 ISOLATION OK] SOLIDPILOT_DB_PATH (guard)=" + guardDbPath);

            RunGroup("1. Registry and separation from UI IPC types", TestRegistryAndUiSeparation);
            RunGroup("2. PreAuth whitelist (IsPreAuthAllowed)", TestPreAuthWhitelist);
            RunGroup("3. Direction tables (IsDirectionAllowed)", TestDirectionTables);
            RunGroup("4. Status and state constants", TestConstants);
            RunGroup("5. Structural DTO invariants (DataContract, no IsMutating, no forbidden types)", TestStructuralInvariants);
            RunGroup("6. DTO serialization round-trips (all 14 DTOs, nullable edge cases, UTF-8 no BOM)", TestAllDtoRoundTrips);
            RunGroup("7. PilMessageCodec independence and negative validation", TestCodecIndependenceAndValidation);
            RunGroup("8. Framing IpcFraming in-memory cases (partial, EOF, oversize, version, payload mismatch)", TestFramingCases);
            RunGroup("9. Review remarks: required fields, canonical GUIDs, optional Capabilities", TestReviewRemarksGroup);
            RunGroup("10. Nonce/proof optional at G-1 per plan line 909", TestOptionalNonceProofGroup);
            RunGroup("11. G-2 Command classifier closed allowlist and conservative behavior", TestG2ClassifierGroup);
            RunGroup("12. G-2 Permission policy Default Deny, Deny Overrides, scope and signatures", TestG2PermissionPolicyGroup);
            RunGroup("13. G-2 Session operation rules, minimal models and Core dependency isolation", TestG2SessionRulesAndModelsGroup);
            RunGroup("14. G-2.1 Core policy hardening (closed allowlist, AdapterId, diagnostic domain)", TestG21HardeningGroup);
            RunGroup("15. G-3 SQLite schema v1->v2 migration on isolated temp DBs", TestG3SchemaMigrationGroup);
            RunGroup("16. G-3 SqliteAdapterRegistryRepository persistence and CHECK constraints", TestG3AdapterRepositoryGroup);
            RunGroup("17. G-4 Crypto OQ-V1-03 primitives, nonces, HMAC/HKDF and strict sequence model", TestG4CryptoAndSequenceGroup);
            RunGroup("18. G-4 Host Bridge session handshake, state machine, direction, EOF and link loss on test pipes", TestG4SessionScenariosGroup);
            RunGroup("19. G-4 Pairing test-only boundaries, consent modes and secret store isolation", TestG4PairingAndSecretBoundaryGroup);
            RunGroup("20. G-4 Real SQLite repository Fail-Closed for Ready (isolated temp DBs)", TestG4SqliteTrustFailClosedGroup);
            RunGroup("21. G-4 Real child ApplicationHost process, UI pipe isolation and L-Bridge-A lifecycle", TestG4ChildHostProcessGroup);
            RunGroup("22. G-4 E2E Host<->AddIn HKDF/HMAC, strict replay sequence and opaque Bridge relay", TestG4EndToEndSecurityGroup);
            RunGroup("23. G-4 final crypto fix: HKDF Bridge/context binding and strict sequence boundary refusal", TestG4FinalCryptoBoundaryGroup);
            RunGroup("24. G-4.3 F-MAJ-01 AdapterRegistration timeout (30s default, expiry, boundary, shutdown, reconnect, late)", TestG43RegistrationTimeoutGroup);
            RunGroup("25. G-4.3 F-MAJ-02 Strict serial single connection, no eviction, same AdapterId reconnect after close", TestG43SerialConnectionGroup);
            RunGroup("26. G-4.3 F-MAJ-03 Shared E2E code in Contracts netstandard2.0, vectors, wire format and BCL parity", TestG43SharedContractsE2eGroup);
            RunGroup("27. G-5 External Bridge isolation, publish purity, byte-transparent relay and routing whitelist", TestG5ExternalBridgeIsolationAndTransportGroup);
            RunGroup("28. G-5 End-to-end handshake and protected transport through external Bridge (incl. child Host) and F-MIN-01", TestG5EndToEndHandshakeAndFMin01Group);
            RunGroup("29. G-5 F-MIN-02 Suspended/loss, PilCancelOperation, PilLinkEvent, T2/T1 loss and abrupt Bridge crash lifecycle", TestG5LossCancelCrashAndFMin02Group);
            RunGroup("30. P-4 Pairing provisioning over local Named Pipe, CM stores (fakes), Fail-Closed and Revoke", TestP4PairingProvisioningGroup);
            RunGroup("31. P-4 Bridge Lifecycle standard path, 5-file check, _stopping order, monitor and stop bounds", TestP4BridgeLifecycleGroup);
            RunGroup("32. P-4.1 Pairing discovery, OS PID/image verification, PromptToken rules and pre-provisioning identity re-check", TestP41PairingDiscoveryAndTokenGroup);
            RunGroup("33. P-4.1 Pairing UI IPC integration, PairingUiPresenter, secret hygiene, regressions and WPF XAML checks", TestP41EndToEndUiIpcAndPresenterGroup);

            // Restore environment and verify isolation invariants without touching user DB metadata (Q7).
            Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", previousEnvDbPath);
            SqliteConnection.ClearAllPools();
            RunTest("P-8.6 Test isolation guard: diagnostics and guard DB paths stayed strictly inside isolated %TEMP% root", () =>
            {
                string currentDiagEnv = Environment.GetEnvironmentVariable("SOLIDPILOT_DIAGNOSTICS_DIR");
                Check(!string.IsNullOrWhiteSpace(currentDiagEnv)
                    && Path.GetFullPath(currentDiagEnv).Equals(Path.GetFullPath(resolvedDiagDir), StringComparison.OrdinalIgnoreCase),
                    "SOLIDPILOT_DIAGNOSTICS_DIR unchanged and inside explicit isolated %TEMP% directory");
                Check(string.Equals(Environment.GetEnvironmentVariable("SOLIDPILOT_TEST_ISOLATION"), "1", StringComparison.Ordinal),
                    "SOLIDPILOT_TEST_ISOLATION=1 preserved (prevents fallback to user log directory)");
                string currentHostLog = SolidPilot.ApplicationHost.Diagnostics.DiagnosticLogger.CurrentLogPath;
                Check(!string.IsNullOrWhiteSpace(currentHostLog)
                    && Path.GetFullPath(currentHostLog).StartsWith(resolvedDiagDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    "DiagnosticLogger.CurrentLogPath remained inside isolated directory");
                Check((Path.GetFullPath(guardDbPath) + Path.DirectorySeparatorChar)
                    .StartsWith((resolvedDiagDir + Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    || Path.GetFullPath(guardDbPath).StartsWith(resolvedDiagDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    "Guard DB path is inside isolated directory");
            });

            Console.WriteLine("=====================================================");
            Console.WriteLine(string.Format("SUMMARY: Passed = {0}, Failed = {1}, Total = {2}", _passedCount, _failedCount, _passedCount + _failedCount));
            if (_failedCount > 0)
            {
                Console.WriteLine("FAILED TESTS:");
                foreach (string f in Failures)
                {
                    Console.WriteLine("  - " + f);
                }
            }

            return _failedCount == 0 ? 0 : 1;
        }

        private static void RunGroup(string name, Action groupBody)
        {
            if (!string.IsNullOrEmpty(_groupPrefixFilter) && !name.StartsWith(_groupPrefixFilter, StringComparison.Ordinal)) return;
            _currentGroup = name;
            int beforeP = _passedCount;
            int beforeF = _failedCount;
            Console.WriteLine("--- Group: " + name + " ---");
            try
            {
                groupBody();
            }
            catch (Exception ex)
            {
                _failedCount++;
                string msg = name + " / UNEXPECTED GROUP ERROR: " + ex.GetType().Name + ": " + ex.Message;
                Failures.Add(msg);
                Console.WriteLine("[FAIL] " + msg);
            }
            Console.WriteLine(string.Format("Group result ({0}): Passed = {1}, Failed = {2}", name, _passedCount - beforeP, _failedCount - beforeF));
        }

        private static void Check(bool condition, string description)
        {
            if (condition)
            {
                _passedCount++;
                return;
            }

            _failedCount++;
            string full = _currentGroup + " -> " + description;
            Failures.Add(full);
            Console.WriteLine("[FAIL] " + full);
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passedCount++;
            }
            catch (Exception ex)
            {
                _failedCount++;
                string full = _currentGroup + " / " + name + " -> " + ex.GetType().Name + ": " + ex.Message;
                Failures.Add(full);
                Console.WriteLine("[FAIL] " + full);
            }
        }

        private static void AssertThrowsCode(string errorCode, Action action, string what)
        {
            try
            {
                action();
            }
            catch (IpcProtocolException ex)
            {
                Check(string.Equals(ex.ErrorCode, errorCode, StringComparison.Ordinal),
                    what + " (expected ErrorCode " + errorCode + ", got " + ex.ErrorCode + ")");
                return;
            }
            catch (Exception ex)
            {
                Check(false, what + " (expected IpcProtocolException " + errorCode + ", got " + ex.GetType().Name + ")");
                return;
            }

            Check(false, what + " (expected IpcProtocolException " + errorCode + ", but no exception thrown)");
        }

        private static void AssertThrowsType<TException>(Action action, string what) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                Check(true, what);
                return;
            }
            catch (Exception ex)
            {
                Check(false, what + " (expected " + typeof(TException).Name + ", got " + ex.GetType().Name + ")");
                return;
            }

            Check(false, what + " (expected " + typeof(TException).Name + ", but no exception thrown)");
        }

        private static void TestRegistryAndUiSeparation()
        {
            string[] allPilTypes = PilMessageTypes.GetAll();
            RunTest("Exactly 14 known PIL message types in closed set", () =>
            {
                Check(allPilTypes.Length == 14, "Expected 14 PIL message types, got " + allPilTypes.Length);
                Check(new HashSet<string>(allPilTypes).Count == 14, "All PIL message type strings must be distinct");
            });

            foreach (string mt in allPilTypes)
            {
                string captured = mt;
                RunTest("Type known to PIL and unknown to UI IPC: " + captured, () =>
                {
                    Check(PilMessageTypes.IsKnown(captured), "PilMessageTypes.IsKnown must be true for " + captured);
                    Check(!IpcMessageTypes.IsKnown(captured), "IpcMessageTypes.IsKnown must be false for " + captured);
                    Check(PilMessageCodec.GetPayloadType(captured) != null, "Codec must have DTO mapping for " + captured);
                });
            }

            RunTest("Unknown and UI message types rejected by PIL IsKnown", () =>
            {
                string[] notPil = { null, "", " ", "PingRequest", "PingResponse", "HostShutdownRequest", "SetApiKeyRequest", "ChatCompletionRequest", "CancelRequest", "UnknownPilType" };
                foreach (string s in notPil)
                {
                    Check(!PilMessageTypes.IsKnown(s), "PilMessageTypes.IsKnown should be false for '" + s + "'");
                }
            });

            RunTest("All 14 DTO mappings in codec are unique and complete", () =>
            {
                var seen = new HashSet<Type>();
                foreach (string mt in allPilTypes)
                {
                    Type t = PilMessageCodec.GetPayloadType(mt);
                    Check(t != null, "Null mapping for " + mt);
                    Check(seen.Add(t), "Duplicate DTO mapping type for " + mt + ": " + t);
                }
                Check(seen.Count == 14, "Expected 14 unique DTO types in codec map");
            });
        }

        private static void TestPreAuthWhitelist()
        {
            RunTest("IsPreAuthAllowed returns true ONLY for PilHello and PilAuthResponse", () =>
            {
                foreach (string mt in PilMessageTypes.GetAll())
                {
                    bool expected = mt == PilMessageTypes.PilHello || mt == PilMessageTypes.PilAuthResponse;
                    Check(PilMessageTypes.IsPreAuthAllowed(mt) == expected,
                        "IsPreAuthAllowed(" + mt + ") expected " + expected + ", got " + PilMessageTypes.IsPreAuthAllowed(mt));
                }
            });

            RunTest("Explicit forbidden PreAuth candidates are rejected", () =>
            {
                string[] forbidden = { PilMessageTypes.PilGetCadStatus, PilMessageTypes.AdapterRegistration, PilMessageTypes.PilChallenge, PilMessageTypes.PilAuthResult, PilMessageTypes.PilError, "HostShutdownRequest", "SetApiKeyRequest", "ChatCompletionRequest", "PingRequest", null, "", "garbage" };
                foreach (string mt in forbidden)
                {
                    Check(!PilMessageTypes.IsPreAuthAllowed(mt), "IsPreAuthAllowed must be false for " + (mt ?? "<null>"));
                }
            });

            RunTest("Server PreAuth responses are separate from client IsPreAuthAllowed", () =>
            {
                Check(PilMessageTypes.IsPreAuthServerResponse(PilMessageTypes.PilChallenge), "PilChallenge is server PreAuth response");
                Check(PilMessageTypes.IsPreAuthServerResponse(PilMessageTypes.PilAuthResult), "PilAuthResult is server PreAuth response");
                Check(PilMessageTypes.IsPreAuthServerResponse(PilMessageTypes.PilError), "PilError is allowed PreAuth error");
                Check(!PilMessageTypes.IsPreAuthServerResponse(PilMessageTypes.PilHello), "PilHello is client message, not server response");
            });
        }

        private static void TestDirectionTables()
        {
            string[] dirs =
            {
                PilMessageTypes.DirectionHostToBridge,
                PilMessageTypes.DirectionBridgeToHost,
                PilMessageTypes.DirectionBridgeToAddIn,
                PilMessageTypes.DirectionAddInToBridge
            };

            RunTest("Direction table only returns true for known MessageType and valid direction", () =>
            {
                foreach (string mt in PilMessageTypes.GetAll())
                {
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, "UnknownDirection"), "Invalid direction rejected for " + mt);
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, null), "Null direction rejected for " + mt);
                    bool any = false;
                    foreach (string d in dirs)
                    {
                        if (PilMessageTypes.IsDirectionAllowed(mt, d)) any = true;
                    }
                    Check(any, "Each known message type has at least one allowed direction: " + mt);
                }

                foreach (string d in dirs)
                {
                    Check(!PilMessageTypes.IsDirectionAllowed("PingRequest", d), "UI PingRequest never allowed by direction table");
                    Check(!PilMessageTypes.IsDirectionAllowed(null, d), "Null MessageType never allowed by direction table");
                }
            });

            RunTest("AddIn never sends commands to Host (PilGetCadStatus, PilCancelOperation)", () =>
            {
                foreach (string forbiddenDir in new[] { PilMessageTypes.DirectionAddInToBridge, PilMessageTypes.DirectionBridgeToHost })
                {
                    Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatus, forbiddenDir), "PilGetCadStatus forbidden in " + forbiddenDir);
                    Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilCancelOperation, forbiddenDir), "PilCancelOperation forbidden in " + forbiddenDir);
                }
                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatus, PilMessageTypes.DirectionHostToBridge), "PilGetCadStatus allowed HostToBridge");
                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatus, PilMessageTypes.DirectionBridgeToAddIn), "PilGetCadStatus allowed BridgeToAddIn");
            });

            RunTest("AdapterRegistration only Bridge->Host, result only Host->Bridge", () =>
            {
                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistration, PilMessageTypes.DirectionBridgeToHost), "AdapterRegistration allowed BridgeToHost");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistration, PilMessageTypes.DirectionHostToBridge), "AdapterRegistration forbidden HostToBridge");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistration, PilMessageTypes.DirectionBridgeToAddIn), "AdapterRegistration forbidden BridgeToAddIn");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistration, PilMessageTypes.DirectionAddInToBridge), "AdapterRegistration forbidden AddInToBridge");

                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistrationResult, PilMessageTypes.DirectionHostToBridge), "AdapterRegistrationResult allowed HostToBridge");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.AdapterRegistrationResult, PilMessageTypes.DirectionBridgeToHost), "AdapterRegistrationResult forbidden BridgeToHost");
            });

            RunTest("Handshake direction symmetry (client->server and server->client)", () =>
            {
                foreach (string mt in new[] { PilMessageTypes.PilHello, PilMessageTypes.PilAuthResponse })
                {
                    Check(PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionBridgeToHost), mt + " allowed BridgeToHost");
                    Check(PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionBridgeToAddIn), mt + " allowed BridgeToAddIn");
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionHostToBridge), mt + " forbidden HostToBridge");
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionAddInToBridge), mt + " forbidden AddInToBridge");
                }
                foreach (string mt in new[] { PilMessageTypes.PilChallenge, PilMessageTypes.PilAuthResult })
                {
                    Check(PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionHostToBridge), mt + " allowed HostToBridge");
                    Check(PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionAddInToBridge), mt + " allowed AddInToBridge");
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionBridgeToHost), mt + " forbidden BridgeToHost");
                    Check(!PilMessageTypes.IsDirectionAllowed(mt, PilMessageTypes.DirectionBridgeToAddIn), mt + " forbidden BridgeToAddIn");
                }
            });

            RunTest("Response and error direction rules", () =>
            {
                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatusResponse, PilMessageTypes.DirectionAddInToBridge), "PilGetCadStatusResponse allowed AddInToBridge");
                Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatusResponse, PilMessageTypes.DirectionBridgeToHost), "PilGetCadStatusResponse allowed BridgeToHost");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatusResponse, PilMessageTypes.DirectionHostToBridge), "PilGetCadStatusResponse forbidden HostToBridge");
                Check(!PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilGetCadStatusResponse, PilMessageTypes.DirectionBridgeToAddIn), "PilGetCadStatusResponse forbidden BridgeToAddIn");

                foreach (string d in new[] { PilMessageTypes.DirectionHostToBridge, PilMessageTypes.DirectionBridgeToHost, PilMessageTypes.DirectionBridgeToAddIn, PilMessageTypes.DirectionAddInToBridge })
                {
                    Check(PilMessageTypes.IsDirectionAllowed(PilMessageTypes.PilError, d), "PilError allowed in direction " + d);
                }
            });
        }

        private static void TestConstants()
        {
            RunTest("PilOperationStatuses exact strings and no Succeeded", () =>
            {
                Check(PilOperationStatuses.Completed == "Completed", "Completed value mismatch");
                Check(PilOperationStatuses.Cancelled == "Cancelled", "Cancelled value mismatch");
                Check(PilOperationStatuses.Interrupted == "Interrupted", "Interrupted value mismatch");
                Check(PilOperationStatuses.Failed == "Failed", "Failed value mismatch");
                Check(PilOperationStatuses.Completed != OperationOutcomes.Succeeded &&
                      PilOperationStatuses.Cancelled != OperationOutcomes.Succeeded &&
                      PilOperationStatuses.Interrupted != OperationOutcomes.Succeeded &&
                      PilOperationStatuses.Failed != OperationOutcomes.Succeeded, "None of PIL statuses may equal OperationOutcomes.Succeeded");
                Check(PilOperationStatuses.IsTerminal("Completed") && PilOperationStatuses.IsTerminal("Failed") && !PilOperationStatuses.IsTerminal("Succeeded"), "IsTerminal helper behavior");
            });

            RunTest("PilProtocol constants independent and present", () =>
            {
                Check(PilProtocol.ProtocolVersion == 1, "PilProtocol.ProtocolVersion should be 1");
                Check(PilProtocol.HostBridgePipeName == "SolidPilot.ApplicationHost.bridge.v1", "HostBridgePipeName mismatch");
                Check(PilProtocol.SwAddInPipeName == "SolidPilot.Pil.SwAddIn.v1", "SwAddInPipeName mismatch");
                Check(PilProtocol.PreAuthTimeoutSeconds == 10, "PreAuthTimeoutSeconds should be 10");
                Check(PilProtocol.DefaultCommandTimeoutSeconds == 30, "DefaultCommandTimeoutSeconds should be 30");
            });

            RunTest("PilConnectionStates seven expected values", () =>
            {
                Check(PilConnectionStates.Disconnected == "Disconnected" && PilConnectionStates.PreAuth == "PreAuth" &&
                      PilConnectionStates.Authenticated == "Authenticated" && PilConnectionStates.Registering == "Registering" &&
                      PilConnectionStates.Ready == "Ready" && PilConnectionStates.Suspended == "Suspended" &&
                      PilConnectionStates.Stopping == "Stopping", "PilConnectionStates values mismatch");
                Check(PilConnectionStates.IsKnown("Ready") && !PilConnectionStates.IsKnown("Succeeded"), "PilConnectionStates.IsKnown check");
            });

            RunTest("PilErrorCodes required codes present and non-empty", () =>
            {
                string[] codes =
                {
                    PilErrorCodes.MalformedMessage, PilErrorCodes.InvalidEnvelope, PilErrorCodes.InvalidPayload, PilErrorCodes.PayloadTypeMismatch,
                    PilErrorCodes.UnsupportedProtocolVersion, PilErrorCodes.UnknownMessageType, PilErrorCodes.InvalidFrameLength, PilErrorCodes.FrameTooLarge,
                    PilErrorCodes.PreAuthRequired, PilErrorCodes.PermissionDenied, PilErrorCodes.MutatingCommandDenied, PilErrorCodes.StorageUnavailable,
                    PilErrorCodes.AdapterNotReady, PilErrorCodes.PairingGrantInvalid, PilErrorCodes.PairingGrantExpired, PilErrorCodes.AuthFailed
                };
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (string c in codes)
                {
                    Check(!string.IsNullOrWhiteSpace(c), "Error code must be non-empty string");
                    Check(set.Add(c), "Error codes must be distinct: " + c);
                }
                Check(PilErrorCodes.FrameTooLarge == IpcErrorCodes.FrameTooLarge, "FrameTooLarge code matches framing code value");
            });
        }

        private static void TestStructuralInvariants()
        {
            RunTest("All 14 DTOs have DataContract urn:solidpilot:pil, are sealed and have ordered DataMembers", () =>
            {
                var dtoTypes = new List<Type>();
                foreach (Type t in typeof(PilProtocol).Assembly.GetTypes())
                {
                    if (t.Namespace == "SolidPilot.Contracts.Pil" && t.IsClass && Attribute.IsDefined(t, typeof(DataContractAttribute)))
                    {
                        dtoTypes.Add(t);
                    }
                }

                Check(dtoTypes.Count == 14, "Expected 14 DataContract DTO classes in SolidPilot.Contracts.Pil, found " + dtoTypes.Count);
                foreach (Type t in dtoTypes)
                {
                    var dc = (DataContractAttribute)t.GetCustomAttribute(typeof(DataContractAttribute));
                    Check(dc != null && dc.Namespace == "urn:solidpilot:pil", t.Name + " DataContract namespace must be urn:solidpilot:pil");
                    Check(t.IsSealed, t.Name + " must be sealed like existing Contracts DTOs");

                    var orders = new HashSet<int>();
                    foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var dm = (DataMemberAttribute)p.GetCustomAttribute(typeof(DataMemberAttribute));
                        Check(dm != null, t.Name + "." + p.Name + " must have [DataMember]");
                        if (dm != null)
                        {
                            Check(dm.Order >= 1 && orders.Add(dm.Order), t.Name + " DataMember Order must be unique positive for " + p.Name);
                        }

                        Check(!string.Equals(p.Name, "IsMutating", StringComparison.OrdinalIgnoreCase), t.Name + " must NOT contain IsMutating property");
                        string typeFullName = p.PropertyType.FullName ?? "";
                        Check(!typeFullName.Contains("SolidWorks") && !typeFullName.Contains("System.IO.Pipes") &&
                              !typeFullName.Contains("Sqlite") && !typeFullName.Contains("System.Data") && !typeFullName.Contains("Newtonsoft"),
                            t.Name + "." + p.Name + " must not use forbidden type namespace " + typeFullName);
                    }
                }
            });

            RunTest("Contracts assembly has no references to SW/COM/SQLite/Newtonsoft/NamedPipe assemblies", () =>
            {
                foreach (AssemblyName refAsm in typeof(PilProtocol).Assembly.GetReferencedAssemblies())
                {
                    string name = refAsm.Name ?? "";
                    Check(!name.Contains("SolidWorks") && !name.Contains("Sqlite") && !name.Contains("Newtonsoft") && !name.Contains("Pipes"),
                        "Unexpected referenced assembly in Contracts: " + name);
                }
            });
        }

        private static T RoundTrip<T>(string messageType, T payload) where T : class
        {
            IpcEnvelope env = PilMessageCodec.Create(messageType, Guid.NewGuid().ToString("N"), payload);
            if (env.ProtocolVersion != PilProtocol.ProtocolVersion || env.MessageType != messageType ||
                string.IsNullOrWhiteSpace(env.MessageId) || string.IsNullOrWhiteSpace(env.RequestId) || env.ConversationId != null)
            {
                throw new InvalidOperationException("Create produced invalid PIL envelope fields.");
            }

            byte[] encoded = PilMessageCodec.Encode(env);
            if (encoded.Length >= 3 && encoded[0] == 0xEF && encoded[1] == 0xBB && encoded[2] == 0xBF)
            {
                throw new InvalidOperationException("UTF-8 BOM detected in encoded envelope.");
            }

            // Strict decode proves valid UTF-8 without BOM; verify JSON object root and RequestId present.
            string utf8Text = StrictUtf8NoBom.GetString(encoded).TrimStart();
            if (!utf8Text.StartsWith("{", StringComparison.Ordinal) || !utf8Text.Contains(env.RequestId) || !utf8Text.Contains(env.MessageType))
            {
                throw new InvalidOperationException("Encoded envelope is not a valid PIL JSON object or is missing envelope fields.");
            }

            byte[] framed;
            using (var writeMs = new MemoryStream())
            {
                IpcFraming.WriteFrameAsync(writeMs, encoded, CancellationToken.None).GetAwaiter().GetResult();
                framed = writeMs.ToArray();
            }

            byte[] readFrame;
            using (var partialStream = new ChunkedReadStream(framed, 3))
            {
                readFrame = IpcFraming.ReadFrameAsync(partialStream, CancellationToken.None).GetAwaiter().GetResult();
            }

            IpcEnvelope decodedEnv = PilMessageCodec.DecodeEnvelope(readFrame);
            PilMessageCodec.ValidateEnvelope(decodedEnv);
            return PilMessageCodec.GetPayload<T>(decodedEnv);
        }

        private static void CompareDtoFields(object expected, object actual, string context)
        {
            foreach (PropertyInfo p in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                object ev = p.GetValue(expected, null);
                object av = p.GetValue(actual, null);

                if (ev is List<string> || av is List<string>)
                {
                    var el = ev as List<string>;
                    var al = av as List<string>;
                    bool same = (el == null && al == null) || (el != null && al != null && el.Count == al.Count);
                    if (same && el != null)
                    {
                        for (int i = 0; i < el.Count; i++)
                        {
                            if (!string.Equals(el[i], al[i], StringComparison.Ordinal)) same = false;
                        }
                    }
                    Check(same, context + " list property " + p.Name + " mismatch");
                    continue;
                }

                bool eq = Equals(ev, av);
                if (ev is string es && av is string as2)
                {
                    eq = string.Equals(es, as2, StringComparison.Ordinal);
                }
                Check(eq, context + " property " + p.Name + " mismatch (expected='" + (ev ?? "<null>") + "', actual='" + (av ?? "<null>") + "')");
            }
        }

        private static void RunRoundTripTest<T>(string label, string messageType, T expected) where T : class
        {
            RunTest(label, () =>
            {
                T actual = RoundTrip(messageType, expected);
                CompareDtoFields(expected, actual, label);
            });
        }

        private static void TestAllDtoRoundTrips()
        {
            string g1 = Guid.NewGuid().ToString("D");
            string g2 = Guid.NewGuid().ToString("D");
            string g3 = Guid.NewGuid().ToString("D");
            string ts = DateTime.UtcNow.ToString("O");

            RunRoundTripTest("PilHelloPayload full fields", PilMessageTypes.PilHello,
                new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = g1, ClientNonce = RichText, AdapterId = g2, BridgeInstanceId = g3, ClientVersion = RichText });
            RunRoundTripTest("PilHelloPayload sparse optional nulls", PilMessageTypes.PilHello,
                new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = g1, ClientNonce = "bm9uY2U=" });

            RunTest("PilHelloPayload omits null optional fields in JSON (EmitDefaultValue=false)", () =>
            {
                var env = PilMessageCodec.Create(PilMessageTypes.PilHello, g1, new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = g1, ClientNonce = "AA==" });
                Check(!env.Payload.Contains("AdapterId") && !env.Payload.Contains("BridgeInstanceId") && !env.Payload.Contains("ClientVersion"), "Null optional fields omitted in PilHello JSON: " + env.Payload);
            });

            RunRoundTripTest("PilChallengePayload with ServerProof", PilMessageTypes.PilChallenge,
                new PilChallengePayload { AdapterInstanceId = g1, ServerNonce = RichText, ServerProof = RichText });
            RunRoundTripTest("PilChallengePayload without ServerProof", PilMessageTypes.PilChallenge,
                new PilChallengePayload { AdapterInstanceId = g1, ServerNonce = "c2VydmVy" });

            RunRoundTripTest("PilAuthResponsePayload with PairingGrant", PilMessageTypes.PilAuthResponse,
                new PilAuthResponsePayload { AdapterInstanceId = g1, ClientProof = RichText, PairingGrant = RichText });
            RunRoundTripTest("PilAuthResponsePayload without PairingGrant (ClientProof string)", PilMessageTypes.PilAuthResponse,
                new PilAuthResponsePayload { AdapterInstanceId = g1, ClientProof = "proof-string-123" });

            RunRoundTripTest("PilAuthResultPayload Success=true", PilMessageTypes.PilAuthResult,
                new PilAuthResultPayload { Success = true, AdapterInstanceId = g1, State = PilConnectionStates.Authenticated, AdapterId = g2, Message = RichText });
            RunRoundTripTest("PilAuthResultPayload Success=false", PilMessageTypes.PilAuthResult,
                new PilAuthResultPayload { Success = false, AdapterInstanceId = g1, State = PilConnectionStates.Disconnected, ErrorCode = PilErrorCodes.AuthFailed, Message = RichText });

            RunRoundTripTest("AdapterRegistrationPayload with Capabilities list", PilMessageTypes.AdapterRegistration,
                new AdapterRegistrationPayload { AdapterId = g1, AdapterInstanceId = g2, AdapterKind = "solidworks", ContractVersion = 1, BridgeInstanceId = g3, Capabilities = new List<string> { "Diagnostic.Ping", RichText }, PackageVersion = "1.0.0", CadRevision = "27.5.1.0" });
            RunRoundTripTest("AdapterRegistrationPayload empty Capabilities and ContractVersion=0", PilMessageTypes.AdapterRegistration,
                new AdapterRegistrationPayload { AdapterId = g1, AdapterInstanceId = g2, AdapterKind = "solidworks", ContractVersion = 0, BridgeInstanceId = g3, Capabilities = new List<string>() });

            RunRoundTripTest("AdapterRegistrationResultPayload Accepted=true", PilMessageTypes.AdapterRegistrationResult,
                new AdapterRegistrationResultPayload { Accepted = true, AdapterId = g1, AdapterInstanceId = g2, State = PilConnectionStates.Ready, HostSessionId = g3 });
            RunRoundTripTest("AdapterRegistrationResultPayload Accepted=false", PilMessageTypes.AdapterRegistrationResult,
                new AdapterRegistrationResultPayload { Accepted = false, AdapterId = g1, AdapterInstanceId = g2, State = PilConnectionStates.Disconnected, ErrorCode = PilErrorCodes.PermissionDenied, Message = RichText });

            RunRoundTripTest("AdapterConnectionStatePayload full", PilMessageTypes.AdapterConnectionState,
                new AdapterConnectionStatePayload { AdapterId = g1, AdapterInstanceId = g2, HostLinkState = PilConnectionStates.Authenticated, AddInLinkState = PilConnectionStates.PreAuth, OverallState = PilConnectionStates.Registering, TimestampUtc = ts, BridgeInstanceId = g3, SwRevision = "27.5", ErrorCode = RichText });
            RunRoundTripTest("AdapterConnectionStatePayload sparse", PilMessageTypes.AdapterConnectionState,
                new AdapterConnectionStatePayload { AdapterId = g1, AdapterInstanceId = g2, HostLinkState = PilConnectionStates.Disconnected, AddInLinkState = PilConnectionStates.Disconnected, OverallState = PilConnectionStates.Disconnected, TimestampUtc = ts });

            RunRoundTripTest("PilPingRequestPayload rich text", PilMessageTypes.PilPing,
                new PilPingRequestPayload { Message = RichText, SenderTimestampUtc = ts });
            RunRoundTripTest("PilPingRequestPayload minimal with null optional", PilMessageTypes.PilPing,
                new PilPingRequestPayload { Message = "non-empty-ping" });

            RunRoundTripTest("PilPingResponsePayload Bridge role", PilMessageTypes.PilPingResponse,
                new PilPingResponsePayload { Echo = RichText, ResponderRole = "Bridge", RespondedUtc = ts, SenderTimestampUtc = ts });
            RunRoundTripTest("PilPingResponsePayload AddIn role", PilMessageTypes.PilPingResponse,
                new PilPingResponsePayload { Echo = "echo-ok", ResponderRole = "AddIn", RespondedUtc = ts });

            RunRoundTripTest("PilGetCadStatusRequestPayload IncludeActiveDocument=true", PilMessageTypes.PilGetCadStatus,
                new PilGetCadStatusRequestPayload { OperationId = g1, IncludeActiveDocument = true });
            RunRoundTripTest("PilGetCadStatusRequestPayload IncludeActiveDocument=false", PilMessageTypes.PilGetCadStatus,
                new PilGetCadStatusRequestPayload { OperationId = g2, IncludeActiveDocument = false });

            RunRoundTripTest("PilGetCadStatusResponsePayload nullables = null", PilMessageTypes.PilGetCadStatusResponse,
                new PilGetCadStatusResponsePayload { OperationId = g1, Status = PilOperationStatuses.Failed, ModelStateUnknown = true, CompletedUtc = ts, ErrorCode = PilErrorCodes.ComCallFailed, ErrorMessage = RichText });
            RunRoundTripTest("PilGetCadStatusResponsePayload nullable zero/false and empty strings preserved", PilMessageTypes.PilGetCadStatusResponse,
                new PilGetCadStatusResponsePayload { OperationId = g1, Status = PilOperationStatuses.Cancelled, ModelStateUnknown = false, CompletedUtc = ts, ErrorMessage = "", SwRevision = "", SwProcessId = 0, StartupCompleted = false, ActiveDocumentTitle = "", ActiveDocumentKind = "none", ActiveDocumentSaveFlag = false, CommandInProgress = false, StartedUtc = ts });
            RunRoundTripTest("PilGetCadStatusResponsePayload nullable true/int and negative int", PilMessageTypes.PilGetCadStatusResponse,
                new PilGetCadStatusResponsePayload { OperationId = g1, Status = PilOperationStatuses.Interrupted, ModelStateUnknown = false, CompletedUtc = ts, SwRevision = RichText, SwProcessId = -42, StartupCompleted = true, ActiveDocumentTitle = RichText, ActiveDocumentKind = "part", ActiveDocumentSaveFlag = true, CommandInProgress = true, StartedUtc = ts });

            foreach (string status in new[] { PilOperationStatuses.Completed, PilOperationStatuses.Cancelled, PilOperationStatuses.Interrupted, PilOperationStatuses.Failed })
            {
                string capturedStatus = status;
                RunRoundTripTest("Status round-trip preserves exact value: " + capturedStatus, PilMessageTypes.PilGetCadStatusResponse,
                    new PilGetCadStatusResponsePayload { OperationId = g1, Status = capturedStatus, ModelStateUnknown = false, CompletedUtc = ts });
            }

            RunRoundTripTest("PilCancelOperationPayload with Reason", PilMessageTypes.PilCancelOperation,
                new PilCancelOperationPayload { OperationId = g1, Reason = RichText });
            RunRoundTripTest("PilCancelOperationPayload without Reason", PilMessageTypes.PilCancelOperation,
                new PilCancelOperationPayload { OperationId = g1 });

            RunRoundTripTest("PilLinkEventPayload with Reason", PilMessageTypes.PilLinkEvent,
                new PilLinkEventPayload { EventKind = "LinkLost", WhichLink = "HostBridge", TimestampUtc = ts, Reason = RichText });
            RunRoundTripTest("PilLinkEventPayload without Reason", PilMessageTypes.PilLinkEvent,
                new PilLinkEventPayload { EventKind = "AddInConnected", WhichLink = "BridgeAddIn", TimestampUtc = ts });

            RunRoundTripTest("PilErrorPayload full text", PilMessageTypes.PilError,
                new PilErrorPayload { ErrorCode = PilErrorCodes.PermissionDenied, Message = RichText });

            RunTest("Nullable zero/false and null survive explicit codec round-trip", () =>
            {
                var p = new PilGetCadStatusResponsePayload { OperationId = g1, Status = PilOperationStatuses.Completed, ModelStateUnknown = false, CompletedUtc = ts, SwProcessId = 0, StartupCompleted = false };
                var env = PilMessageCodec.Create(PilMessageTypes.PilGetCadStatusResponse, g2, p);
                var decoded = PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(env);
                Check(decoded.SwProcessId.HasValue && decoded.SwProcessId.Value == 0, "SwProcessId == 0 must survive");
                Check(decoded.StartupCompleted.HasValue && !decoded.StartupCompleted.Value, "StartupCompleted == false must survive");
                Check(decoded.ActiveDocumentSaveFlag == null, "Unassigned nullable stays null");
            });
        }

        private static void TestCodecIndependenceAndValidation()
        {
            string reqId = Guid.NewGuid().ToString("N");

            RunTest("Valid PilPing accepted by PIL codec and rejected by old UI IPC codec", () =>
            {
                IpcEnvelope env = PilMessageCodec.Create(PilMessageTypes.PilPing, reqId, new PilPingRequestPayload { Message = "Проверка пинга", SenderTimestampUtc = "2026-12-28T10:00:00.0000000Z" });
                // PIL validation and typed read succeed (proves PIL codec does NOT delegate validation to UI codec).
                PilMessageCodec.ValidateEnvelope(env);
                byte[] bytes = PilMessageCodec.Encode(env);
                IpcEnvelope decodedEnv = PilMessageCodec.DecodeEnvelope(bytes);
                PilMessageCodec.ValidateEnvelope(decodedEnv);
                PilPingRequestPayload payload = PilMessageCodec.GetPayload<PilPingRequestPayload>(decodedEnv);
                Check(payload.Message == "Проверка пинга" && payload.SenderTimestampUtc == "2026-12-28T10:00:00.0000000Z", "PilPing payload round-trip values");

                // The old UI codec must reject this exact envelope at validation and payload resolution.
                AssertThrowsCode(IpcErrorCodes.UnknownMessageType, () => IpcMessageCodec.ValidateEnvelope(decodedEnv), "Old UI codec ValidateEnvelope rejects PilPing");
                AssertThrowsCode(IpcErrorCodes.UnknownMessageType, () => IpcMessageCodec.Create(PilMessageTypes.PilPing, reqId, new PilPingRequestPayload { Message = "x" }), "Old UI codec Create rejects PilPing");

                // PIL codec still accepts it afterwards (no shared mutable state or fallback to UI validation).
                PilMessageCodec.ValidateEnvelope(decodedEnv);
                Check(PilMessageCodec.GetPayload<PilPingRequestPayload>(decodedEnv).Message == "Проверка пинга", "PIL codec unaffected after UI codec rejection");
            });

            RunTest("UI message types rejected by PIL codec (reverse isolation)", () =>
            {
                AssertThrowsCode(PilErrorCodes.UnknownMessageType, () => PilMessageCodec.Create("PingRequest", reqId, new PingRequestPayload { Message = "x" }), "PIL Create rejects UI PingRequest");
                AssertThrowsCode(PilErrorCodes.UnknownMessageType, () => PilMessageCodec.Create("HostShutdownRequest", reqId, new HostShutdownRequestPayload()), "PIL Create rejects UI HostShutdownRequest");

                var uiEnv = new IpcEnvelope { ProtocolVersion = 1, MessageId = Guid.NewGuid().ToString("N"), MessageType = "HostShutdownRequest", RequestId = reqId, Payload = "{}" };
                AssertThrowsCode(PilErrorCodes.UnknownMessageType, () => PilMessageCodec.ValidateEnvelope(uiEnv), "PIL ValidateEnvelope rejects UI HostShutdownRequest");
            });

            RunTest("Create validates requestId and payload type", () =>
            {
                AssertThrowsType<ArgumentException>(() => PilMessageCodec.Create(PilMessageTypes.PilPing, "", new PilPingRequestPayload()), "Empty requestId rejected");
                AssertThrowsType<ArgumentException>(() => PilMessageCodec.Create(PilMessageTypes.PilPing, null, new PilPingRequestPayload()), "Null requestId rejected");
                AssertThrowsType<ArgumentException>(() => PilMessageCodec.Create(PilMessageTypes.PilPing, reqId, new PilGetCadStatusRequestPayload()), "Mismatched payload object type rejected by Create");
                AssertThrowsType<ArgumentException>(() => PilMessageCodec.Create(PilMessageTypes.PilPing, reqId, (PilPingRequestPayload)null), "Null payload rejected by Create");
            });

            RunTest("ValidateEnvelope rejects null, wrong version, missing fields", () =>
            {
                AssertThrowsCode(PilErrorCodes.InvalidEnvelope, () => PilMessageCodec.ValidateEnvelope(null), "Null envelope rejected");

                IpcEnvelope good = PilMessageCodec.Create(PilMessageTypes.PilPing, reqId, new PilPingRequestPayload { Message = "ok" });
                foreach (int badVer in new[] { 0, 2, 99, -1 })
                {
                    var env = new IpcEnvelope { ProtocolVersion = badVer, MessageId = good.MessageId, MessageType = good.MessageType, RequestId = good.RequestId, Payload = good.Payload };
                    AssertThrowsCode(PilErrorCodes.UnsupportedProtocolVersion, () => PilMessageCodec.ValidateEnvelope(env), "Wrong ProtocolVersion " + badVer + " rejected");
                }

                AssertThrowsCode(PilErrorCodes.InvalidEnvelope, () => PilMessageCodec.ValidateEnvelope(new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = " ", MessageType = PilMessageTypes.PilPing, RequestId = reqId }), "Whitespace MessageId rejected");
                AssertThrowsCode(PilErrorCodes.InvalidEnvelope, () => PilMessageCodec.ValidateEnvelope(new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = "id1", MessageType = PilMessageTypes.PilPing, RequestId = null }), "Null RequestId rejected");
                AssertThrowsCode(PilErrorCodes.UnknownMessageType, () => PilMessageCodec.ValidateEnvelope(new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = "id1", MessageType = null, RequestId = reqId }), "Null MessageType rejected");
            });

            RunTest("GetPayload rejects payload type mismatch and malformed/empty payload", () =>
            {
                IpcEnvelope pingEnv = PilMessageCodec.Create(PilMessageTypes.PilPing, reqId, new PilPingRequestPayload { Message = "abc" });
                AssertThrowsCode(PilErrorCodes.PayloadTypeMismatch, () => PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(pingEnv), "GetPayload wrong generic type rejected");

                IpcEnvelope helloEnv = PilMessageCodec.Create(PilMessageTypes.PilHello, reqId, new PilHelloPayload { AdapterKind = "solidworks" });
                AssertThrowsCode(PilErrorCodes.PayloadTypeMismatch, () => PilMessageCodec.GetPayload<PilPingRequestPayload>(helloEnv), "GetPayload hello envelope as Ping rejected");

                foreach (string badPayload in new[] { null, "", "   ", "{broken json", "123", "[1,2,3]", "\"just a string\"" })
                {
                    string p = badPayload;
                    var env = new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = "m1", MessageType = PilMessageTypes.PilPing, RequestId = reqId, Payload = p };
                    AssertThrowsCode(PilErrorCodes.InvalidPayload, () => PilMessageCodec.GetPayload<PilPingRequestPayload>(env), "Malformed payload rejected: " + (p ?? "<null>"));
                }

                var wrongFieldType = new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = "m2", MessageType = PilMessageTypes.PilGetCadStatus, RequestId = reqId, Payload = "{\"OperationId\":\"abc\",\"IncludeActiveDocument\":\"не_bool\"}" };
                AssertThrowsCode(PilErrorCodes.InvalidPayload, () => PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(wrongFieldType), "Invalid bool field type inside payload JSON rejected as InvalidPayload");
            });
        }

        private static byte[] FrameBytesOf(byte[] payload)
        {
            using (var ms = new MemoryStream())
            {
                IpcFraming.WriteFrameAsync(ms, payload, CancellationToken.None).GetAwaiter().GetResult();
                return ms.ToArray();
            }
        }

        private static byte[] MakeHeaderOnly(long length)
        {
            return new[]
            {
                (byte)(length & 0xFF),
                (byte)((length >> 8) & 0xFF),
                (byte)((length >> 16) & 0xFF),
                (byte)((length >> 24) & 0xFF)
            };
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        private static void TestFramingCases()
        {
            RunTest("Partial read of header and body (1-byte and 3-byte chunks)", () =>
            {
                byte[] payload = Encoding.UTF8.GetBytes(new string('а', 500) + "\"\\проверка");
                byte[] framed = FrameBytesOf(payload);

                foreach (int chunk in new[] { 1, 2, 3, 7 })
                {
                    using (var stream = new ChunkedReadStream(framed, chunk))
                    {
                        byte[] read = IpcFraming.ReadFrameAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                        Check(read != null && read.Length == payload.Length, "Frame length after partial read chunk=" + chunk);
                        bool same = read != null;
                        if (same)
                        {
                            for (int i = 0; i < payload.Length; i++) if (read[i] != payload[i]) { same = false; break; }
                        }
                        Check(same, "Frame bytes identical after partial read chunk=" + chunk);
                        byte[] next = IpcFraming.ReadFrameAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                        Check(next == null, "EOF after partial-read frame chunk=" + chunk);
                    }
                }

                // Large body (~64 KB) split into 13-byte chunks — proves ReadExact loop works over many iterations.
                byte[] bigPayload = new byte[65537];
                for (int i = 0; i < bigPayload.Length; i++) bigPayload[i] = (byte)(i % 251);
                byte[] bigFramed = FrameBytesOf(bigPayload);
                using (var bigStream = new ChunkedReadStream(bigFramed, 13))
                {
                    byte[] readBig = IpcFraming.ReadFrameAsync(bigStream, CancellationToken.None).GetAwaiter().GetResult();
                    Check(readBig != null && readBig.Length == bigPayload.Length, "Large frame length after 13-byte chunks");
                    bool bigSame = true;
                    for (int i = 0; i < bigPayload.Length; i++) if (readBig[i] != bigPayload[i]) { bigSame = false; break; }
                    Check(bigSame, "Large frame bytes identical after 13-byte chunks");
                }
            });

            RunTest("Two consecutive frames in one stream read sequentially", () =>
            {
                IpcEnvelope e1 = PilMessageCodec.Create(PilMessageTypes.PilPing, "req-1", new PilPingRequestPayload { Message = "первый кадр\nс переносом" });
                IpcEnvelope e2 = PilMessageCodec.Create(PilMessageTypes.PilGetCadStatus, "req-2", new PilGetCadStatusRequestPayload { OperationId = Guid.NewGuid().ToString("D"), IncludeActiveDocument = true });
                byte[] f1 = PilMessageCodec.Encode(e1);
                byte[] f2 = PilMessageCodec.Encode(e2);
                byte[] both = Concat(FrameBytesOf(f1), FrameBytesOf(f2));

                using (var stream = new ChunkedReadStream(both, 4))
                {
                    byte[] r1 = IpcFraming.ReadFrameAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                    byte[] r2 = IpcFraming.ReadFrameAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                    byte[] r3 = IpcFraming.ReadFrameAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                    Check(r1 != null && r2 != null && r3 == null, "Exactly two frames read then EOF");

                    var d1 = PilMessageCodec.DecodeEnvelope(r1);
                    var d2 = PilMessageCodec.DecodeEnvelope(r2);
                    PilMessageCodec.ValidateEnvelope(d1);
                    PilMessageCodec.ValidateEnvelope(d2);
                    Check(PilMessageCodec.GetPayload<PilPingRequestPayload>(d1).Message == "первый кадр\nс переносом", "Frame 1 payload intact");
                    Check(PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(d2).IncludeActiveDocument, "Frame 2 payload intact");
                }
            });

            RunTest("Clean EOF on empty stream returns null", () =>
            {
                using (var ms = new MemoryStream(new byte[0], false))
                {
                    byte[] r = IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                    Check(r == null, "Empty MemoryStream must return null");
                }
                using (var emptyChunked = new ChunkedReadStream(new byte[0], 1))
                {
                    byte[] r = IpcFraming.ReadFrameAsync(emptyChunked, CancellationToken.None).GetAwaiter().GetResult();
                    Check(r == null, "Chunked empty stream must return null");
                }
            });

            RunTest("Truncated header (1, 2, 3 bytes) throws IOException", () =>
            {
                byte[] fullHeader = MakeHeaderOnly(50);
                foreach (int cut in new[] { 1, 2, 3 })
                {
                    byte[] partial = new byte[cut];
                    Array.Copy(fullHeader, partial, cut);
                    using (var ms = new MemoryStream(partial, false))
                    {
                        AssertThrowsType<IOException>(() => IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult(), "Truncated header of " + cut + " bytes throws IOException");
                    }
                }
            });

            RunTest("Truncated body (0, 5, 19 bytes of declared 20) throws IOException", () =>
            {
                byte[] header = MakeHeaderOnly(20);
                foreach (int bodyLen in new[] { 0, 5, 19 })
                {
                    using (var ms = new MemoryStream(Concat(header, new byte[bodyLen]), false))
                    {
                        AssertThrowsType<IOException>(() => IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult(), "Truncated body with " + bodyLen + " bytes throws IOException");
                    }
                }
            });

            RunTest("Zero length header throws IpcProtocolException InvalidFrameLength", () =>
            {
                using (var ms = new MemoryStream(new byte[] { 0, 0, 0, 0 }, false))
                {
                    AssertThrowsCode(PilErrorCodes.InvalidFrameLength, () => IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult(), "Zero length rejected as InvalidFrameLength");
                }
            });

            RunTest("Oversize lengths (> 1 MiB, int.MaxValue, uint.MaxValue) rejected without large allocation", () =>
            {
                long[] oversizeValues = { (long)IpcDefaults.MaxMessageBytes + 1L, 10485760L, 2147483647L, 4294967295L };
                foreach (long length in oversizeValues)
                {
                    byte[] hdr = MakeHeaderOnly(length);
                    using (var ms = new MemoryStream(hdr, false))
                    {
                        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                        bool gotFrameTooLarge = false;
                        long allocatedDelta = 0;
                        try
                        {
                            IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                        }
                        catch (IpcProtocolException ex)
                        {
                            allocatedDelta = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                            gotFrameTooLarge = ex.ErrorCode == PilErrorCodes.FrameTooLarge && ex.ErrorCode == IpcErrorCodes.FrameTooLarge;
                        }
                        allocatedDelta = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                        Check(gotFrameTooLarge, "Length " + length + " rejected with FrameTooLarge");
                        Check(allocatedDelta < 65536, "No body allocation for rejected length " + length + " (allocated bytes delta=" + allocatedDelta + ")");
                    }
                }

                // Write side also enforces MaxMessageBytes limit.
                var oversizedBody = new byte[IpcDefaults.MaxMessageBytes + 1];
                AssertThrowsCode(IpcErrorCodes.FrameTooLarge, () => IpcFraming.WriteFrameAsync(new MemoryStream(), oversizedBody, CancellationToken.None).GetAwaiter().GetResult(), "WriteFrameAsync rejects payload > MaxMessageBytes");
            });

            RunTest("Exact maximum size frame (1 MiB) is accepted and round-trips", () =>
            {
                int padLength = IpcDefaults.MaxMessageBytes - 400;
                IpcEnvelope env = null;
                byte[] encoded = null;
                for (int i = 0; i < 5; i++)
                {
                    env = PilMessageCodec.Create(PilMessageTypes.PilPing, Guid.NewGuid().ToString("N"), new PilPingRequestPayload { Message = new string('x', padLength) });
                    encoded = PilMessageCodec.Encode(env);
                    int diff = encoded.Length - IpcDefaults.MaxMessageBytes;
                    if (diff == 0) break;
                    padLength -= diff;
                }
                Check(encoded.Length == IpcDefaults.MaxMessageBytes, "Constructed exact max-size envelope (" + encoded.Length + ")");
                byte[] framed = FrameBytesOf(encoded);
                using (var ms = new MemoryStream(framed, false))
                {
                    byte[] read = IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                    Check(read != null && read.Length == IpcDefaults.MaxMessageBytes, "Max-size frame read successfully");
                    var decoded = PilMessageCodec.DecodeEnvelope(read);
                    PilMessageCodec.ValidateEnvelope(decoded);
                    Check(PilMessageCodec.GetPayload<PilPingRequestPayload>(decoded).Message.Length == padLength, "Max-size payload content intact");
                }
            });

            RunTest("Wrong protocol version in framed message rejected by ValidateEnvelope", () =>
            {
                var env = new IpcEnvelope { ProtocolVersion = 2, MessageId = Guid.NewGuid().ToString("N"), MessageType = PilMessageTypes.PilPing, RequestId = "req-v2", Payload = "{\"Message\":\"x\"}" };
                byte[] framed = FrameBytesOf(PilMessageCodec.Encode(env));
                using (var ms = new MemoryStream(framed, false))
                {
                    byte[] read = IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                    IpcEnvelope decoded = PilMessageCodec.DecodeEnvelope(read);
                    AssertThrowsCode(PilErrorCodes.UnsupportedProtocolVersion, () => PilMessageCodec.ValidateEnvelope(decoded), "ProtocolVersion=2 over wire rejected");
                }

                // Also verify ProtocolVersion=0 and negative version over bytes.
                foreach (int v in new[] { 0, -1 })
                {
                    var bad = new IpcEnvelope { ProtocolVersion = v, MessageId = "m", MessageType = PilMessageTypes.PilPing, RequestId = "r", Payload = "{}" };
                    var dec = PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(bad));
                    AssertThrowsCode(PilErrorCodes.UnsupportedProtocolVersion, () => PilMessageCodec.ValidateEnvelope(dec), "ProtocolVersion=" + v + " rejected");
                }
            });

            RunTest("Payload type mismatch over framed message rejected", () =>
            {
                IpcEnvelope pingEnv = PilMessageCodec.Create(PilMessageTypes.PilPing, "req-mismatch", new PilPingRequestPayload { Message = "hello" });
                byte[] framed = FrameBytesOf(PilMessageCodec.Encode(pingEnv));
                using (var ms = new MemoryStream(framed, false))
                {
                    byte[] read = IpcFraming.ReadFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                    IpcEnvelope decoded = PilMessageCodec.DecodeEnvelope(read);
                    PilMessageCodec.ValidateEnvelope(decoded);
                    AssertThrowsCode(PilErrorCodes.PayloadTypeMismatch, () => PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(decoded), "Framed PilPing envelope read as PilGetCadStatus throws PayloadTypeMismatch");
                }

                // Framed envelope with JSON of another DTO shape (bool wrong type) -> InvalidPayload.
                var env = new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = "m-bad", MessageType = PilMessageTypes.PilGetCadStatus, RequestId = "req-bad-json", Payload = "{\"OperationId\":\"op1\",\"IncludeActiveDocument\":\"string instead of bool\"}" };
                using (var ms2 = new MemoryStream(FrameBytesOf(PilMessageCodec.Encode(env)), false))
                {
                    byte[] read2 = IpcFraming.ReadFrameAsync(ms2, CancellationToken.None).GetAwaiter().GetResult();
                    IpcEnvelope dec2 = PilMessageCodec.DecodeEnvelope(read2);
                    PilMessageCodec.ValidateEnvelope(dec2);
                    AssertThrowsCode(PilErrorCodes.InvalidPayload, () => PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(dec2), "Framed invalid field type throws InvalidPayload");
                }
            });
        }

        private static readonly Dictionary<Type, string[]> ExpectedRequiredFields = new Dictionary<Type, string[]>
        {
            { typeof(PilHelloPayload), new[] { "AdapterKind", "AdapterInstanceId" } },
            { typeof(PilChallengePayload), new[] { "AdapterInstanceId" } },
            { typeof(PilAuthResponsePayload), new[] { "AdapterInstanceId" } },
            { typeof(PilAuthResultPayload), new[] { "Success", "AdapterInstanceId", "State" } },
            { typeof(AdapterRegistrationPayload), new[] { "AdapterId", "AdapterInstanceId", "AdapterKind", "ContractVersion", "BridgeInstanceId" } },
            { typeof(AdapterRegistrationResultPayload), new[] { "Accepted", "AdapterId", "AdapterInstanceId", "State" } },
            { typeof(AdapterConnectionStatePayload), new[] { "AdapterId", "AdapterInstanceId", "HostLinkState", "AddInLinkState", "OverallState", "TimestampUtc" } },
            { typeof(PilPingRequestPayload), new[] { "Message" } },
            { typeof(PilPingResponsePayload), new[] { "Echo", "ResponderRole", "RespondedUtc" } },
            { typeof(PilGetCadStatusRequestPayload), new[] { "OperationId", "IncludeActiveDocument" } },
            { typeof(PilGetCadStatusResponsePayload), new[] { "OperationId", "Status", "ModelStateUnknown", "CompletedUtc" } },
            { typeof(PilCancelOperationPayload), new[] { "OperationId" } },
            { typeof(PilLinkEventPayload), new[] { "EventKind", "WhichLink", "TimestampUtc" } },
            { typeof(PilErrorPayload), new[] { "ErrorCode", "Message" } }
        };

        private static string NewLowerGuid()
        {
            return Guid.NewGuid().ToString("D");
        }

        private static object BuildSample(Type t, bool boolsValue, int intValue, bool populateOptional)
        {
            string g1 = NewLowerGuid();
            string g2 = NewLowerGuid();
            string g3 = NewLowerGuid();
            string ts = "2026-12-28T12:34:56.7890000Z";

            object dto;
            if (t == typeof(PilHelloPayload))
                dto = new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = g1, ClientNonce = "bm9uY2UtdmFsdWU=" };
            else if (t == typeof(PilChallengePayload))
                dto = new PilChallengePayload { AdapterInstanceId = g1, ServerNonce = "c2VydmVyLW5vbmNl" };
            else if (t == typeof(PilAuthResponsePayload))
                dto = new PilAuthResponsePayload { AdapterInstanceId = g1, ClientProof = "client-proof-value" };
            else if (t == typeof(PilAuthResultPayload))
                dto = new PilAuthResultPayload { Success = boolsValue, AdapterInstanceId = g1, State = PilConnectionStates.Authenticated };
            else if (t == typeof(AdapterRegistrationPayload))
                dto = new AdapterRegistrationPayload { AdapterId = g1, AdapterInstanceId = g2, AdapterKind = "solidworks", ContractVersion = intValue, BridgeInstanceId = g3 };
            else if (t == typeof(AdapterRegistrationResultPayload))
                dto = new AdapterRegistrationResultPayload { Accepted = boolsValue, AdapterId = g1, AdapterInstanceId = g2, State = PilConnectionStates.Ready };
            else if (t == typeof(AdapterConnectionStatePayload))
                dto = new AdapterConnectionStatePayload { AdapterId = g1, AdapterInstanceId = g2, HostLinkState = PilConnectionStates.Ready, AddInLinkState = PilConnectionStates.Ready, OverallState = PilConnectionStates.Ready, TimestampUtc = ts };
            else if (t == typeof(PilPingRequestPayload))
                dto = new PilPingRequestPayload { Message = "ping-required-message" };
            else if (t == typeof(PilPingResponsePayload))
                dto = new PilPingResponsePayload { Echo = "ping-echo-required", ResponderRole = "Bridge", RespondedUtc = ts };
            else if (t == typeof(PilGetCadStatusRequestPayload))
                dto = new PilGetCadStatusRequestPayload { OperationId = g1, IncludeActiveDocument = boolsValue };
            else if (t == typeof(PilGetCadStatusResponsePayload))
                dto = new PilGetCadStatusResponsePayload { OperationId = g1, Status = PilOperationStatuses.Completed, ModelStateUnknown = boolsValue, CompletedUtc = ts };
            else if (t == typeof(PilCancelOperationPayload))
                dto = new PilCancelOperationPayload { OperationId = g1 };
            else if (t == typeof(PilLinkEventPayload))
                dto = new PilLinkEventPayload { EventKind = "LinkLost", WhichLink = "HostBridge", TimestampUtc = ts };
            else if (t == typeof(PilErrorPayload))
                dto = new PilErrorPayload { ErrorCode = PilErrorCodes.InvalidPayload, Message = "safe error message text" };
            else
                throw new InvalidOperationException("Unknown sample DTO type " + t);

            if (populateOptional)
            {
                PopulateOptionalProperties(dto, t);
            }

            return dto;
        }

        private static void PopulateOptionalProperties(object dto, Type t)
        {
            string og1 = NewLowerGuid();
            string og2 = NewLowerGuid();
            string ts = "2026-12-28T13:00:00.0000000Z";

            if (dto is PilHelloPayload h)
            {
                h.AdapterId = og1;
                h.BridgeInstanceId = og2;
                h.ClientVersion = RichText;
            }
            else if (dto is PilChallengePayload c) c.ServerProof = RichText;
            else if (dto is PilAuthResponsePayload ar) ar.PairingGrant = RichText;
            else if (dto is PilAuthResultPayload rs) { rs.AdapterId = og1; rs.ErrorCode = PilErrorCodes.AuthFailed; rs.Message = RichText; }
            else if (dto is AdapterRegistrationPayload reg)
            {
                reg.Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus", RichText };
                reg.PackageVersion = RichText;
                reg.CadRevision = "27.5.1.0";
            }
            else if (dto is AdapterRegistrationResultPayload rr) { rr.HostSessionId = og1; rr.ErrorCode = PilErrorCodes.PermissionDenied; rr.Message = RichText; }
            else if (dto is AdapterConnectionStatePayload cs) { cs.BridgeInstanceId = og1; cs.SwRevision = RichText; cs.ErrorCode = RichText; }
            else if (dto is PilPingRequestPayload pr) pr.SenderTimestampUtc = ts;
            else if (dto is PilPingResponsePayload ps) ps.SenderTimestampUtc = ts;
            else if (dto is PilGetCadStatusResponsePayload sr)
            {
                sr.ErrorCode = PilErrorCodes.StateMismatch;
                sr.ErrorMessage = RichText;
                sr.SwRevision = RichText;
                sr.SwProcessId = 12345;
                sr.StartupCompleted = true;
                sr.ActiveDocumentTitle = RichText;
                sr.ActiveDocumentKind = "part";
                sr.ActiveDocumentSaveFlag = true;
                sr.CommandInProgress = true;
                sr.StartedUtc = ts;
            }
            else if (dto is PilCancelOperationPayload co) co.Reason = RichText;
            else if (dto is PilLinkEventPayload le) le.Reason = RichText;
        }

        private static string SerializeDtoJson(object dto)
        {
            using (var ms = new MemoryStream())
            {
                var ser = new DataContractJsonSerializer(dto.GetType());
                ser.WriteObject(ms, dto);
                return new UTF8Encoding(false, true).GetString(ms.ToArray());
            }
        }

        private static IpcEnvelope RawEnvelope(string messageType, string payloadJson)
        {
            return new IpcEnvelope
            {
                ProtocolVersion = PilProtocol.ProtocolVersion,
                MessageId = Guid.NewGuid().ToString("N"),
                MessageType = messageType,
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payloadJson
            };
        }

        private static string MessageTypeForDto(Type t)
        {
            foreach (string mt in PilMessageTypes.GetAll())
            {
                if (PilMessageCodec.GetPayloadType(mt) == t) return mt;
            }
            throw new InvalidOperationException("No MessageType for DTO " + t);
        }

        private static object GetPayloadByType(string messageType, IpcEnvelope env)
        {
            if (messageType == PilMessageTypes.PilHello) return PilMessageCodec.GetPayload<PilHelloPayload>(env);
            if (messageType == PilMessageTypes.PilChallenge) return PilMessageCodec.GetPayload<PilChallengePayload>(env);
            if (messageType == PilMessageTypes.PilAuthResponse) return PilMessageCodec.GetPayload<PilAuthResponsePayload>(env);
            if (messageType == PilMessageTypes.PilAuthResult) return PilMessageCodec.GetPayload<PilAuthResultPayload>(env);
            if (messageType == PilMessageTypes.AdapterRegistration) return PilMessageCodec.GetPayload<AdapterRegistrationPayload>(env);
            if (messageType == PilMessageTypes.AdapterRegistrationResult) return PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(env);
            if (messageType == PilMessageTypes.AdapterConnectionState) return PilMessageCodec.GetPayload<AdapterConnectionStatePayload>(env);
            if (messageType == PilMessageTypes.PilPing) return PilMessageCodec.GetPayload<PilPingRequestPayload>(env);
            if (messageType == PilMessageTypes.PilPingResponse) return PilMessageCodec.GetPayload<PilPingResponsePayload>(env);
            if (messageType == PilMessageTypes.PilGetCadStatus) return PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(env);
            if (messageType == PilMessageTypes.PilGetCadStatusResponse) return PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(env);
            if (messageType == PilMessageTypes.PilCancelOperation) return PilMessageCodec.GetPayload<PilCancelOperationPayload>(env);
            if (messageType == PilMessageTypes.PilLinkEvent) return PilMessageCodec.GetPayload<PilLinkEventPayload>(env);
            if (messageType == PilMessageTypes.PilError) return PilMessageCodec.GetPayload<PilErrorPayload>(env);
            throw new InvalidOperationException("Unexpected message type " + messageType);
        }

        private static string MutateJsonField(object sample, string fieldName, Func<JsonObject, string> mutation)
        {
            var obj = JsonNode.Parse(SerializeDtoJson(sample)).AsObject();
            string result = mutation(obj);
            if (result != null) return result;
            return obj.ToJsonString();
        }

        private static void AssertRejectedInvalidPayload(string messageType, string payloadJson, string label)
        {
            IpcEnvelope env = RawEnvelope(messageType, payloadJson);
            AssertThrowsCode(PilErrorCodes.InvalidPayload, () => GetPayloadByType(messageType, env), label);
        }

        private static void TestReviewRemarksGroup()
        {
            RunTest("DataMember IsRequired and EmitDefaultValue match C.3 required vs optional split (with line 909 nonce/proof exception) for all 14 DTOs", () =>
            {
                Check(ExpectedRequiredFields.Count == 14, "Expected required map has 14 entries");
                foreach (var kv in ExpectedRequiredFields)
                {
                    Type t = kv.Key;
                    string[] expectedReq = kv.Value;
                    var actualReq = new HashSet<string>();
                    foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var dm = (DataMemberAttribute)p.GetCustomAttribute(typeof(DataMemberAttribute));
                        Check(dm != null, t.Name + "." + p.Name + " has DataMember");
                        if (dm == null) continue;
                        if (dm.IsRequired)
                        {
                            actualReq.Add(p.Name);
                            Check(dm.EmitDefaultValue, t.Name + "." + p.Name + " required field must keep EmitDefaultValue=true so false/0 serialize");
                        }
                        else
                        {
                            Check(!dm.EmitDefaultValue, t.Name + "." + p.Name + " optional field must have EmitDefaultValue=false");
                        }
                    }
                    Check(actualReq.Count == expectedReq.Length && new HashSet<string>(expectedReq).SetEquals(actualReq),
                        t.Name + " required fields match expected list (C.3 as adjusted by line 909 for nonce/proof; actual: " + string.Join(",", actualReq) + ")");
                }
            });

            RunTest("PilHelloPayload has NO Capabilities property (C.3 ownership preserved)", () =>
            {
                Check(typeof(PilHelloPayload).GetProperty("Capabilities") == null, "PilHelloPayload must not contain Capabilities per C.3");
                Check(typeof(AdapterRegistrationPayload).GetProperty("Capabilities") != null, "Capabilities lives on AdapterRegistrationPayload per C.3");
            });

            RunTest("Removing EVERY required field from JSON rejected (including bool=false and int=0)", () =>
            {
                int cases = 0;
                foreach (var kv in ExpectedRequiredFields)
                {
                    Type t = kv.Key;
                    string mt = MessageTypeForDto(t);
                    object sampleFalse = BuildSample(t, false, 0, false);
                    object sampleTrue = BuildSample(t, true, 7, false);
                    foreach (string field in kv.Value)
                    {
                        string jsonFalse = MutateJsonField(sampleFalse, field, obj => { obj.Remove(field); return null; });
                        var parsedFalse = JsonNode.Parse(jsonFalse).AsObject();
                        Check(!parsedFalse.ContainsKey(field), "JSON key actually removed for negative test " + t.Name + "." + field);
                        AssertRejectedInvalidPayload(mt, jsonFalse, "Missing required field (false/0 sample) " + t.Name + "." + field);

                        string jsonTrue = MutateJsonField(sampleTrue, field, obj => { obj.Remove(field); return null; });
                        AssertRejectedInvalidPayload(mt, jsonTrue, "Missing required field (true sample) " + t.Name + "." + field);
                        cases += 2;
                    }
                }
                Check(cases == 76, "Expected 76 missing-field cases executed, got " + cases);
            });

            RunTest("Explicit false and 0 values for required non-string fields are accepted when present", () =>
            {
                Check(RoundTrip(PilMessageTypes.PilAuthResult, new PilAuthResultPayload { Success = false, AdapterInstanceId = NewLowerGuid(), State = "Rejected" }).Success == false, "Success=false present accepted");
                Check(RoundTrip(PilMessageTypes.AdapterRegistrationResult, new AdapterRegistrationResultPayload { Accepted = false, AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), State = PilConnectionStates.Disconnected }).Accepted == false, "Accepted=false present accepted");
                Check(RoundTrip(PilMessageTypes.PilGetCadStatus, new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = false }).IncludeActiveDocument == false, "IncludeActiveDocument=false present accepted");
                Check(RoundTrip(PilMessageTypes.AdapterRegistration, new AdapterRegistrationPayload { AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), AdapterKind = "solidworks", ContractVersion = 0, BridgeInstanceId = NewLowerGuid() }).ContractVersion == 0, "ContractVersion=0 present accepted");
            });

            RunTest("Required string fields set to null, empty or whitespace are rejected", () =>
            {
                int cases = 0;
                foreach (var kv in ExpectedRequiredFields)
                {
                    Type t = kv.Key;
                    string mt = MessageTypeForDto(t);
                    object sample = BuildSample(t, true, 1, false);
                    foreach (string field in kv.Value)
                    {
                        PropertyInfo p = t.GetProperty(field);
                        if (p.PropertyType != typeof(string)) continue;

                        string jsonNull = MutateJsonField(sample, field, obj => { obj[field] = null; return null; });
                        var parsedNull = JsonNode.Parse(jsonNull).AsObject();
                        Check(parsedNull.ContainsKey(field) && parsedNull[field] == null, "JSON contains field with explicit null " + t.Name + "." + field);
                        AssertRejectedInvalidPayload(mt, jsonNull, "Required string null rejected: " + t.Name + "." + field);

                        string jsonEmpty = MutateJsonField(sample, field, obj => { obj[field] = ""; return null; });
                        AssertRejectedInvalidPayload(mt, jsonEmpty, "Required string empty rejected: " + t.Name + "." + field);

                        string jsonWs = MutateJsonField(sample, field, obj => { obj[field] = "   "; return null; });
                        AssertRejectedInvalidPayload(mt, jsonWs, "Required string whitespace rejected: " + t.Name + "." + field);
                        cases += 3;
                    }
                }
                Check(cases == 99, "Expected 99 null/empty/whitespace cases, got " + cases);
            });

            RunTest("GUID fields reject non-GUID, uppercase, N/B/P formats and padded strings; accept canonical lowercase", () =>
            {
                string canonical = NewLowerGuid();
                Check(canonical == Guid.Parse(canonical).ToString("D") && canonical.ToLowerInvariant() == canonical, "Generated test GUID is canonical lowercase");
                string upper = canonical.ToUpperInvariant();
                string formatN = Guid.Parse(canonical).ToString("N");
                string formatB = Guid.Parse(canonical).ToString("B");
                string formatP = Guid.Parse(canonical).ToString("P");

                string[] invalidGuidValues =
                {
                    "not-a-guid", "12345678", "00000000-0000-0000-0000-00000000000", "g0000000-0000-0000-0000-000000000000",
                    upper, formatN, formatB, formatP, " " + canonical, canonical + " ", "", "   ", null
                };

                int cases = 0;
                foreach (string bad in invalidGuidValues)
                {
                    string badVal = bad;
                    // Test required OperationId in PilGetCadStatusRequestPayload
                    object sampleOp = BuildSample(typeof(PilGetCadStatusRequestPayload), true, 1, false);
                    string jsonOp = MutateJsonField(sampleOp, "OperationId", obj => { obj["OperationId"] = badVal; return null; });
                    AssertRejectedInvalidPayload(PilMessageTypes.PilGetCadStatus, jsonOp, "OperationId bad format rejected: '" + (badVal ?? "<null>") + "'");

                    // Test required AdapterInstanceId in PilHelloPayload
                    object sampleH = BuildSample(typeof(PilHelloPayload), true, 1, false);
                    string jsonH = MutateJsonField(sampleH, "AdapterInstanceId", obj => { obj["AdapterInstanceId"] = badVal; return null; });
                    AssertRejectedInvalidPayload(PilMessageTypes.PilHello, jsonH, "AdapterInstanceId bad format rejected: '" + (badVal ?? "<null>") + "'");
                    cases += 2;
                }
                Check(cases == invalidGuidValues.Length * 2 && cases == 26, "Expected 26 invalid GUID cases, got " + cases);

                // Positive: canonical lowercase GUID accepted directly by GetPayload
                var okJson = MutateJsonField(BuildSample(typeof(PilGetCadStatusRequestPayload), true, 1, false), "OperationId", obj => { obj["OperationId"] = canonical; return null; });
                var okRes = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(RawEnvelope(PilMessageTypes.PilGetCadStatus, okJson));
                Check(okRes.OperationId == canonical, "Canonical lowercase GUID accepted");
            });

            RunTest("Optional GUID fields: null allowed, canonical lowercase allowed, non-canonical when present rejected", () =>
            {
                CheckOptionalGuid(typeof(PilHelloPayload), "AdapterId");
                CheckOptionalGuid(typeof(PilHelloPayload), "BridgeInstanceId");
                CheckOptionalGuid(typeof(PilAuthResultPayload), "AdapterId");
                CheckOptionalGuid(typeof(AdapterRegistrationResultPayload), "HostSessionId");
                CheckOptionalGuid(typeof(AdapterConnectionStatePayload), "BridgeInstanceId");
            });

            RunTest("Non-GUID strings are NOT subjected to GUID validation", () =>
            {
                var h = RoundTrip(PilMessageTypes.PilHello, new PilHelloPayload { AdapterKind = RichText, AdapterInstanceId = NewLowerGuid(), ClientNonce = RichText, ClientVersion = RichText });
                Check(h.AdapterKind == RichText && h.ClientNonce == RichText && h.ClientVersion == RichText, "Non-GUID fields preserve arbitrary strings");

                var cs = RoundTrip(PilMessageTypes.AdapterConnectionState, new AdapterConnectionStatePayload { AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), HostLinkState = RichText, AddInLinkState = "link", OverallState = "state", TimestampUtc = RichText, SwRevision = RichText });
                Check(cs.TimestampUtc == RichText && cs.HostLinkState == RichText && cs.SwRevision == RichText, "Timestamp/state/revision strings not GUID-checked");
            });

            RunTest("Capabilities optional: no default list, null omitted in JSON and stays null on receive; populated list round-trips", () =>
            {
                var fresh = new AdapterRegistrationPayload();
                Check(fresh.Capabilities == null, "New AdapterRegistrationPayload.Capabilities defaults to null (no empty-list initializer)");

                string mt = PilMessageTypes.AdapterRegistration;
                var env = PilMessageCodec.Create(mt, NewLowerGuid(), new AdapterRegistrationPayload
                {
                    AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), AdapterKind = "solidworks", ContractVersion = 1, BridgeInstanceId = NewLowerGuid(), Capabilities = null
                });
                Check(!env.Payload.Contains("\"Capabilities\""), "Null Capabilities omitted from serialized JSON: " + env.Payload);
                var decodedOmitted = RoundTrip(mt, new AdapterRegistrationPayload
                {
                    AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), AdapterKind = "solidworks", ContractVersion = 1, BridgeInstanceId = NewLowerGuid(), Capabilities = null
                });
                Check(decodedOmitted.Capabilities == null, "Omitted Capabilities stays null after deserialization (not auto-created empty list)");

                // Explicit JSON null for Capabilities
                object sample = BuildSample(typeof(AdapterRegistrationPayload), true, 1, false);
                string jsonNullCap = MutateJsonField(sample, "Capabilities", obj => { obj["Capabilities"] = null; return null; });
                var withNullCap = PilMessageCodec.GetPayload<AdapterRegistrationPayload>(RawEnvelope(mt, jsonNullCap));
                Check(withNullCap.Capabilities == null, "Explicit null Capabilities deserializes to null");

                // Populated Capabilities list round-trips exact values
                var fullCaps = RoundTrip(mt, new AdapterRegistrationPayload
                {
                    AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), AdapterKind = "solidworks", ContractVersion = 2, BridgeInstanceId = NewLowerGuid(),
                    Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
                });
                Check(fullCaps.Capabilities != null && fullCaps.Capabilities.Count == 2 && fullCaps.Capabilities[0] == "Diagnostic.Ping" && fullCaps.Capabilities[1] == "Diagnostic.GetCadStatus", "Populated Capabilities round-trips values");

                // Explicit empty JSON array [] deserializes as non-null empty list
                string jsonEmptyArr = MutateJsonField(sample, "Capabilities", obj => { obj["Capabilities"] = new JsonArray(); return null; });
                var withEmptyArr = PilMessageCodec.GetPayload<AdapterRegistrationPayload>(RawEnvelope(mt, jsonEmptyArr));
                Check(withEmptyArr.Capabilities != null && withEmptyArr.Capabilities.Count == 0, "Explicit [] Capabilities deserializes as empty list");
            });

            RunTest("All 14 DTOs accept both required-only (optional omitted) and full optional populated messages", () =>
            {
                foreach (var kv in ExpectedRequiredFields)
                {
                    Type t = kv.Key;
                    string mt = MessageTypeForDto(t);
                    string label = t.Name;

                    object reqOnly = BuildSample(t, false, 0, false);
                    object full = BuildSample(t, true, 3, true);

                    RunTest(label + " required-only round-trip via PilMessageCodec", () =>
                    {
                        // Use reflection-free round-trip via JSON bytes and GetPayloadByType to exercise receive path directly
                        byte[] envBytes = PilMessageCodec.Encode(RawEnvelope(mt, SerializeDtoJson(reqOnly)));
                        var env = PilMessageCodec.DecodeEnvelope(envBytes);
                        object received = GetPayloadByType(mt, env);
                        CompareDtoFields(reqOnly, received, label + " required-only");
                    });

                    RunTest(label + " optional-populated round-trip via PilMessageCodec", () =>
                    {
                        // Build typed envelope via helper to also exercise Create path where possible: use SerializeDtoJson in envelope and verify fields
                        byte[] envBytes = PilMessageCodec.Encode(RawEnvelope(mt, SerializeDtoJson(full)));
                        var env = PilMessageCodec.DecodeEnvelope(envBytes);
                        object received = GetPayloadByType(mt, env);
                        CompareDtoFields(full, received, label + " optional-populated");
                    });
                }
            });
        }

        private static void TestOptionalNonceProofGroup()
        {
            RunTest("Nonce/proof fields are optional DataMembers with unchanged Order and no default value", () =>
            {
                string[] names = { "ClientNonce", "ServerNonce", "ClientProof" };
                Type[] types = { typeof(PilHelloPayload), typeof(PilChallengePayload), typeof(PilAuthResponsePayload) };
                int[] orders = { 3, 2, 2 };
                for (int i = 0; i < 3; i++)
                {
                    var dm = (DataMemberAttribute)types[i].GetProperty(names[i]).GetCustomAttribute(typeof(DataMemberAttribute));
                    Check(dm != null, types[i].Name + "." + names[i] + " has DataMember");
                    Check(!dm.IsRequired, types[i].Name + "." + names[i] + " IsRequired == false");
                    Check(!dm.EmitDefaultValue, types[i].Name + "." + names[i] + " EmitDefaultValue == false (optional convention, omitted when null)");
                    Check(dm.Order == orders[i], types[i].Name + "." + names[i] + " Order unchanged (" + orders[i] + ")");
                }
                Check(new PilHelloPayload().ClientNonce == null, "ClientNonce default is null (no fake nonce)");
                Check(new PilChallengePayload().ServerNonce == null, "ServerNonce default is null (no fake nonce)");
                Check(new PilAuthResponsePayload().ClientProof == null, "ClientProof default is null (no fake proof)");
            });

            RunTest("PilHello without ClientNonce deserializes (omitted key and explicit null)", () =>
            {
                string guid = NewLowerGuid();
                var direct = new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid };
                string json = SerializeDtoJson(direct);
                Check(!json.Contains("\"ClientNonce\""), "ClientNonce key omitted from JSON when null");

                var omitted = PilMessageCodec.GetPayload<PilHelloPayload>(RawEnvelope(PilMessageTypes.PilHello, json));
                Check(omitted.ClientNonce == null && omitted.AdapterKind == "solidworks" && omitted.AdapterInstanceId == guid, "PilHello without ClientNonce accepted and fields intact");

                string nullJson = MutateJsonField(direct, "ClientNonce", obj => { obj["ClientNonce"] = null; return null; });
                Check(JsonNode.Parse(nullJson).AsObject().ContainsKey("ClientNonce"), "Explicit null ClientNonce key present in JSON");
                var withNull = PilMessageCodec.GetPayload<PilHelloPayload>(RawEnvelope(PilMessageTypes.PilHello, nullJson));
                Check(withNull.ClientNonce == null && withNull.AdapterInstanceId == guid, "PilHello with explicit ClientNonce=null accepted");

                var viaEnvelope = PilMessageCodec.GetPayload<PilHelloPayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilHello, guid, direct))));
                Check(viaEnvelope.ClientNonce == null && viaEnvelope.AdapterInstanceId == guid, "PilHello nonce-less round-trip via Create/Encode/DecodeEnvelope");
            });

            RunTest("PilChallenge without ServerNonce deserializes (omitted key and explicit null)", () =>
            {
                string guid = NewLowerGuid();
                var direct = new PilChallengePayload { AdapterInstanceId = guid };
                string json = SerializeDtoJson(direct);
                Check(!json.Contains("\"ServerNonce\""), "ServerNonce key omitted from JSON when null");

                var omitted = PilMessageCodec.GetPayload<PilChallengePayload>(RawEnvelope(PilMessageTypes.PilChallenge, json));
                Check(omitted.ServerNonce == null && omitted.AdapterInstanceId == guid, "PilChallenge without ServerNonce accepted and AdapterInstanceId intact");

                string nullJson = MutateJsonField(direct, "ServerNonce", obj => { obj["ServerNonce"] = null; return null; });
                var withNull = PilMessageCodec.GetPayload<PilChallengePayload>(RawEnvelope(PilMessageTypes.PilChallenge, nullJson));
                Check(withNull.ServerNonce == null && withNull.AdapterInstanceId == guid, "PilChallenge with explicit ServerNonce=null accepted");

                var viaEnvelope = PilMessageCodec.GetPayload<PilChallengePayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilChallenge, guid, direct))));
                Check(viaEnvelope.ServerNonce == null && viaEnvelope.AdapterInstanceId == guid, "PilChallenge nonce-less round-trip via Create/Encode/DecodeEnvelope");
            });

            RunTest("PilAuthResponse without ClientProof deserializes (omitted key and explicit null)", () =>
            {
                string guid = NewLowerGuid();
                var direct = new PilAuthResponsePayload { AdapterInstanceId = guid, PairingGrant = "one-time-grant-token" };
                string json = SerializeDtoJson(direct);
                Check(!json.Contains("\"ClientProof\""), "ClientProof key omitted from JSON when null");

                var omitted = PilMessageCodec.GetPayload<PilAuthResponsePayload>(RawEnvelope(PilMessageTypes.PilAuthResponse, json));
                Check(omitted.ClientProof == null && omitted.AdapterInstanceId == guid && omitted.PairingGrant == "one-time-grant-token", "PilAuthResponse without ClientProof accepted, PairingGrant preserved");

                string nullJson = MutateJsonField(direct, "ClientProof", obj => { obj["ClientProof"] = null; return null; });
                var withNull = PilMessageCodec.GetPayload<PilAuthResponsePayload>(RawEnvelope(PilMessageTypes.PilAuthResponse, nullJson));
                Check(withNull.ClientProof == null && withNull.AdapterInstanceId == guid, "PilAuthResponse with explicit ClientProof=null accepted");

                var viaEnvelope = PilMessageCodec.GetPayload<PilAuthResponsePayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, guid, direct))));
                Check(viaEnvelope.ClientProof == null && viaEnvelope.PairingGrant == "one-time-grant-token", "PilAuthResponse proof-less round-trip via Create/Encode/DecodeEnvelope");
            });

            RunTest("Provided ClientNonce, ServerNonce, ClientProof values are preserved (not format-checked at G-1)", () =>
            {
                string guid = NewLowerGuid();
                var h = PilMessageCodec.GetPayload<PilHelloPayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilHello, guid,
                    new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid, ClientNonce = "bm9uY2UtdmFsdWU=" }))));
                Check(h.ClientNonce == "bm9uY2UtdmFsdWU=", "ClientNonce value preserved");

                var h2 = PilMessageCodec.GetPayload<PilHelloPayload>(RawEnvelope(PilMessageTypes.PilHello,
                    MutateJsonField(new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid }, "ClientNonce", obj => { obj["ClientNonce"] = RichText; return null; })));
                Check(h2.ClientNonce == RichText, "ClientNonce arbitrary string (non-GUID) preserved");

                var c = PilMessageCodec.GetPayload<PilChallengePayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilChallenge, guid,
                    new PilChallengePayload { AdapterInstanceId = guid, ServerNonce = "c2VydmVyLW5vbmNl" }))));
                Check(c.ServerNonce == "c2VydmVyLW5vbmNl", "ServerNonce value preserved");

                var r = PilMessageCodec.GetPayload<PilAuthResponsePayload>(PilMessageCodec.DecodeEnvelope(PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, guid,
                    new PilAuthResponsePayload { AdapterInstanceId = guid, ClientProof = "client-proof-value" }))));
                Check(r.ClientProof == "client-proof-value", "ClientProof value preserved");
            });

            RunTest("Base required fields still rejected when nonce/proof are absent", () =>
            {
                string guid = NewLowerGuid();

                // PilHello base fields without ClientNonce
                foreach (string field in new[] { "AdapterKind", "AdapterInstanceId" })
                {
                    string json = MutateJsonField(new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid }, field, obj => { obj.Remove(field); return null; });
                    AssertRejectedInvalidPayload(PilMessageTypes.PilHello, json, "PilHello missing base field (no nonce) " + field);
                }
                foreach (string bad in new[] { null, "", "   " })
                {
                    string json = MutateJsonField(new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid }, "AdapterKind", obj => { obj["AdapterKind"] = bad; return null; });
                    AssertRejectedInvalidPayload(PilMessageTypes.PilHello, json, "PilHello empty/null AdapterKind rejected without nonce");
                }

                // PilChallenge base field without ServerNonce
                string chMissingId = MutateJsonField(new PilChallengePayload { AdapterInstanceId = guid }, "AdapterInstanceId", obj => { obj.Remove("AdapterInstanceId"); return null; });
                AssertRejectedInvalidPayload(PilMessageTypes.PilChallenge, chMissingId, "PilChallenge missing AdapterInstanceId (no ServerNonce)");

                // PilAuthResponse base field without ClientProof
                string arMissingId = MutateJsonField(new PilAuthResponsePayload { AdapterInstanceId = guid }, "AdapterInstanceId", obj => { obj.Remove("AdapterInstanceId"); return null; });
                AssertRejectedInvalidPayload(PilMessageTypes.PilAuthResponse, arMissingId, "PilAuthResponse missing AdapterInstanceId (no ClientProof)");

                // Nonce/proof present as null or empty also do not mask broken base fields, and optional GUID validation still applies
                string badOptGuid = MutateJsonField(new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid }, "AdapterId", obj => { obj["AdapterId"] = "NOT-A-GUID"; return null; });
                AssertRejectedInvalidPayload(PilMessageTypes.PilHello, badOptGuid, "Optional AdapterId non-GUID still rejected on PilHello without ClientNonce");
            });

            RunTest("Required GUID validation unchanged when nonce/proof omitted; canonical lowercase accepted", () =>
            {
                string guid = NewLowerGuid();
                string[] badGuids = { "not-a-guid", guid.ToUpperInvariant(), Guid.Parse(guid).ToString("N"), "", "   ", null, " " + guid };
                foreach (string bad in badGuids)
                {
                    string b = bad;
                    AssertRejectedInvalidPayload(PilMessageTypes.PilHello,
                        MutateJsonField(new PilHelloPayload { AdapterKind = "solidworks", AdapterInstanceId = guid }, "AdapterInstanceId", obj => { obj["AdapterInstanceId"] = b; return null; }),
                        "PilHello (no ClientNonce) bad AdapterInstanceId rejected");
                    AssertRejectedInvalidPayload(PilMessageTypes.PilChallenge,
                        MutateJsonField(new PilChallengePayload { AdapterInstanceId = guid }, "AdapterInstanceId", obj => { obj["AdapterInstanceId"] = b; return null; }),
                        "PilChallenge (no ServerNonce) bad AdapterInstanceId rejected");
                    AssertRejectedInvalidPayload(PilMessageTypes.PilAuthResponse,
                        MutateJsonField(new PilAuthResponsePayload { AdapterInstanceId = guid }, "AdapterInstanceId", obj => { obj["AdapterInstanceId"] = b; return null; }),
                        "PilAuthResponse (no ClientProof) bad AdapterInstanceId rejected");
                }

                var okH = PilMessageCodec.GetPayload<PilHelloPayload>(RawEnvelope(PilMessageTypes.PilHello, "{\"AdapterKind\":\"solidworks\",\"AdapterInstanceId\":\"" + guid + "\"}"));
                Check(okH.AdapterInstanceId == guid && okH.ClientNonce == null, "Minimal raw JSON without ClientNonce (only C.3 base fields) accepted");
            });

            RunTest("Other DTO validation does not regress (GUID rules, required strings, envelope checks)", () =>
            {
                AssertRejectedInvalidPayload(PilMessageTypes.PilGetCadStatus,
                    "{\"OperationId\":\"bad-guid\",\"IncludeActiveDocument\":true}", "Other DTO PilGetCadStatusRequest bad GUID still rejected");
                AssertRejectedInvalidPayload(PilMessageTypes.PilGetCadStatus,
                    "{\"OperationId\":\"" + NewLowerGuid() + "\"}", "Other DTO missing IncludeActiveDocument still rejected");
                AssertRejectedInvalidPayload(PilMessageTypes.PilError,
                    "{\"ErrorCode\":\"InvalidPayload\",\"Message\":\"\"}", "PilError empty Message still rejected");
                AssertRejectedInvalidPayload(PilMessageTypes.AdapterRegistration,
                    "{\"AdapterId\":\"" + NewLowerGuid() + "\",\"AdapterInstanceId\":\"" + NewLowerGuid() + "\",\"AdapterKind\":\"solidworks\",\"ContractVersion\":1}", "AdapterRegistration missing BridgeInstanceId still rejected");

                // MessageType vs DTO mismatch and envelope checks
                var mismatchEnv = RawEnvelope(PilMessageTypes.PilChallenge, "{\"AdapterInstanceId\":\"" + NewLowerGuid() + "\"}");
                AssertThrowsCode(PilErrorCodes.PayloadTypeMismatch, () => PilMessageCodec.GetPayload<PilHelloPayload>(mismatchEnv), "GetPayload<T> mismatch still rejected when nonce omitted");

                var badVer = RawEnvelope(PilMessageTypes.PilChallenge, "{\"AdapterInstanceId\":\"" + NewLowerGuid() + "\"}");
                badVer.ProtocolVersion = PilProtocol.ProtocolVersion + 99;
                AssertThrowsCode(PilErrorCodes.UnsupportedProtocolVersion, () => PilMessageCodec.GetPayload<PilChallengePayload>(badVer), "Envelope ProtocolVersion check still applies");
            });
        }

        private static PilAdapterRecord ActiveAdapter()
        {
            return new PilAdapterRecord
            {
                AdapterId = NewLowerGuid(),
                AdapterKind = "solidworks",
                Status = PilAdapterStatuses.Active,
                CreatedUtc = "2026-12-28T12:00:00.0000000Z",
                UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
            };
        }

        private static PilPermissionRule Rule(string command, string effect, string scope)
        {
            return new PilPermissionRule { Command = command, Effect = effect, Scope = scope };
        }

        private static void TestG2ClassifierGroup()
        {
            RunTest("Production allowlist classifies exactly the two diagnostic commands as Read-only", () =>
            {
                var classifier = new PilCommandClassifier();
                Check(classifier.Classify("Diagnostic.Ping") == PilCommandClassifications.ReadOnly, "Diagnostic.Ping -> Read-only");
                Check(classifier.Classify("Diagnostic.GetCadStatus") == PilCommandClassifications.ReadOnly, "Diagnostic.GetCadStatus -> Read-only");
                Check(PilCommandClassifications.ReadOnly == "Read-only" && PilCommandClassifications.Mutating == "Mutating" && PilCommandClassifications.Unknown == "Unknown", "Classification literals exact");
                Check(PilCommandClassifier.DiagnosticPingCommand == "Diagnostic.Ping" && PilCommandClassifier.DiagnosticGetCadStatusCommand == "Diagnostic.GetCadStatus", "Command name constants exact");
            });

            RunTest("Unknown, null, empty, whitespace, case-changed and padded names are Unknown (never Read-only)", () =>
            {
                var classifier = new PilCommandClassifier();
                string[] invalidNames =
                {
                    null, "", "   ", "\t", "\n",
                    "Unknown.Command", "Diagnostic.PingExtra", "PilPing", "PilGetCadStatus", "Ping",
                    "diagnostic.ping", "Diagnostic.ping", "DIAGNOSTIC.PING", "Diagnostic.Getcadstatus",
                    "Diagnostic.Ping ", " Diagnostic.Ping", "Diagnostic.GetCadStatus\t", " Diagnostic.GetCadStatus "
                };
                foreach (string name in invalidNames)
                {
                    Check(classifier.Classify(name) == PilCommandClassifications.Unknown, "Non-allowlisted name '" + (name ?? "<null>") + "' -> Unknown");
                }
            });

            RunTest("Mutating classification reachable only via test-supplied table, never from external flag", () =>
            {
                var testTable = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "Diagnostic.Ping", PilCommandClassifications.ReadOnly },
                    { "Test.MutatePart", PilCommandClassifications.Mutating }
                };
                var testClassifier = CreateTestClassifier(testTable);
                Check(testClassifier.Classify("Test.MutatePart") == PilCommandClassifications.Mutating, "Test Mutating entry classified Mutating");
                Check(testClassifier.Classify("Diagnostic.Ping") == PilCommandClassifications.ReadOnly, "ReadOnly entry in test table works");

                // Production classifier must NOT know the test Mutating command or accept an isMutating flag.
                var prodClassifier = new PilCommandClassifier();
                Check(prodClassifier.Classify("Test.MutatePart") == PilCommandClassifications.Unknown, "Test Mutating command is NOT in production allowlist");

                // Mutating a dictionary copy after construction does not mutate classifier.
                testTable["Test.MutatePart"] = PilCommandClassifications.ReadOnly;
                testTable["Diagnostic.Ping"] = PilCommandClassifications.ReadOnly;
                testTable.Remove("Diagnostic.Ping");
                Check(testClassifier.Classify("Test.MutatePart") == PilCommandClassifications.Mutating, "Classifier holds defensive copy of table");
            });

            RunTest("Empty classifier table makes EVERYTHING Unknown (even Diagnostic.Ping)", () =>
            {
                var emptyClassifier = CreateTestClassifier(new Dictionary<string, string>(StringComparer.Ordinal));
                Check(emptyClassifier.Classify("Diagnostic.Ping") == PilCommandClassifications.Unknown, "Empty table -> Diagnostic.Ping Unknown");
                Check(emptyClassifier.Classify("Diagnostic.GetCadStatus") == PilCommandClassifications.Unknown, "Empty table -> Diagnostic.GetCadStatus Unknown");
            });

            RunTest("Classifier public signatures contain no bool flag or external classification parameter", () =>
            {
                foreach (MethodInfo m in typeof(PilCommandClassifier).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (m.DeclaringType == typeof(object)) continue;
                    foreach (ParameterInfo p in m.GetParameters())
                    {
                        Check(p.ParameterType != typeof(bool), m.Name + " must not have bool parameter " + p.Name);
                        Check(p.Name.IndexOf("isMutating", StringComparison.OrdinalIgnoreCase) < 0, m.Name + " must not have isMutating parameter");
                        Check(p.ParameterType != typeof(string) || m.Name != "Classify" || p.Name == "commandName", "Classify parameter is exact command name string");
                    }
                }
                MethodInfo classify = typeof(PilCommandClassifier).GetMethod("Classify");
                Check(classify.GetParameters().Length == 1, "Classify takes exactly one argument (command name)");
            });
        }

        private static void TestG2PermissionPolicyGroup()
        {
            RunTest("Default Deny: null or empty rules, or rules for other command/scope -> Deny", () =>
            {
                var policy = new PilPermissionPolicy();
                var adapter = ActiveAdapter();

                var dNull = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, null);
                Check(!dNull.Allowed && dNull.Effect == PilPermissionEffects.Deny && dNull.ReasonCode == PilPermissionReasonCodes.DefaultDeny, "Null rules -> Deny DefaultDeny");

                var dEmpty = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, new List<PilPermissionRule>());
                Check(!dEmpty.Allowed && dEmpty.ReasonCode == PilPermissionReasonCodes.DefaultDeny, "Empty rules -> Deny DefaultDeny");

                var otherCmd = new List<PilPermissionRule> { Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Allow, PilPermissionScopes.Session) };
                Check(!policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, otherCmd).Allowed, "Allow for another command does not cover Ping");

                var otherScope = new List<PilPermissionRule> { Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument) };
                Check(!policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, otherScope).Allowed, "Allow for active-document scope does not cover session scope request");

                var nullRuleItem = new List<PilPermissionRule> { null };
                Check(!policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, nullRuleItem).Allowed, "Null rule entries ignored -> Default Deny");
            });

            RunTest("Explicit Allow for both diagnostic commands under Active+Ready and matching scope -> Allow", () =>
            {
                var policy = new PilPermissionPolicy();
                var adapter = ActiveAdapter();
                var rules = new List<PilPermissionRule>
                {
                    Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.Session),
                    Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument),
                    Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument)
                };

                var d1 = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(d1.Allowed && d1.Effect == PilPermissionEffects.Allow && d1.ReasonCode == PilPermissionReasonCodes.Allowed && d1.Classification == PilCommandClassifications.ReadOnly, "Ping allowed in session scope");

                var d2 = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, rules);
                Check(d2.Allowed, "Ping allowed in active-document scope with matching rule");

                var d3 = policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, rules);
                Check(d3.Allowed && d3.Classification == PilCommandClassifications.ReadOnly, "GetCadStatus allowed in active-document scope");

                Check(!policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, rules).Allowed, "GetCadStatus denied in session scope when only active-document rule exists");
            });

            RunTest("Deny Overrides: explicit Deny (or unknown effect) overrides Allow; case/order independent", () =>
            {
                var policy = new PilPermissionPolicy();
                var adapter = ActiveAdapter();
                var allowRules = new List<PilPermissionRule> { Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument) };

                // Sanity baseline Allow
                Check(policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, allowRules).Allowed, "Baseline Allow before adding Deny");

                var withDenyAfter = new List<PilPermissionRule>(allowRules) { Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Deny, PilPermissionScopes.ActiveDocument) };
                var withDenyBefore = new List<PilPermissionRule> { Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Deny, PilPermissionScopes.ActiveDocument), allowRules[0] };

                foreach (var rules in new[] { withDenyAfter, withDenyBefore })
                {
                    var d = policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, rules);
                    Check(!d.Allowed && d.Effect == PilPermissionEffects.Deny && d.ReasonCode == PilPermissionReasonCodes.DenyOverrides, "Deny rule overrides Allow regardless of order");
                }

                // Deny for same command in same scope applies, but Deny for a different scope does NOT override matching Allow
                var scopedDeny = new List<PilPermissionRule>
                {
                    allowRules[0],
                    Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Deny, PilPermissionScopes.Session)
                };
                Check(policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, scopedDeny).Allowed, "Deny in session scope is not applicable to active-document scope");

                // Conservative malformed effect on applicable rule cannot weaken policy
                var malformed = new List<PilPermissionRule> { allowRules[0], Rule("Diagnostic.GetCadStatus", "Maybe", PilPermissionScopes.ActiveDocument) };
                Check(!policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, malformed).Allowed, "Unknown rule effect treated as Deny (Deny Overrides)");
            });

            RunTest("Unknown and Mutating commands always Deny even with explicit Allow rule and forged metadata", () =>
            {
                var customTable = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "Diagnostic.Ping", PilCommandClassifications.ReadOnly },
                    { "Test.DeleteFeature", PilCommandClassifications.Mutating }
                };
                var policy = CreatePolicyWithTestClassifier(CreateTestClassifier(customTable));
                var adapter = ActiveAdapter();
                var forgedMeta = new Dictionary<string, object>
                {
                    { "IsMutating", false },
                    { "isMutating", false },
                    { "Classification", PilCommandClassifications.ReadOnly },
                    { "TrustLevel", "Full" },
                    { "Allowed", true }
                };

                // Mutating via test classifier + Allow rule -> Deny
                var mutRules = new List<PilPermissionRule> { Rule("Test.DeleteFeature", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument) };
                var dm = policy.Evaluate("Test.DeleteFeature", adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, mutRules, forgedMeta);
                Check(!dm.Allowed && dm.Effect == PilPermissionEffects.Deny && dm.ReasonCode == PilPermissionReasonCodes.MutatingCommandDenied, "Mutating + Allow rule -> Deny MutatingCommandDenied");

                // Unknown command + Allow rule + forged metadata -> Deny
                var unkRules = new List<PilPermissionRule> { Rule("Unknown.Foo", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument), Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument) };
                foreach (string unknown in new[] { "Unknown.Foo", "diagnostic.ping", "Diagnostic.Ping ", null, "", "   " })
                {
                    var du = policy.Evaluate(unknown, adapter, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, unkRules, forgedMeta);
                    Check(!du.Allowed && du.ReasonCode == PilPermissionReasonCodes.UnknownCommand, "Unknown command with Allow rule -> Deny UnknownCommand ('" + (unknown ?? "<null>") + "')");
                }

                // Even production-allowed command with forged extraProperties never bypasses checks:
                // here Ping is Read-only, rule exists, but forged metadata must be ignored (no elevated bypass either way).
                var pingRules = new List<PilPermissionRule> { Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.Session) };
                var cleanPing = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, pingRules);
                var metaPing = policy.Evaluate("Diagnostic.Ping", adapter, PilSessionStates.Ready, PilPermissionScopes.Session, pingRules, forgedMeta);
                Check(cleanPing.Allowed == metaPing.Allowed, "extraProperties dictionary never changes decision for allowed command");
            });

            RunTest("Revoked adapter, missing registration, non-Active status and non-Ready sessions are Deny", () =>
            {
                var policy = new PilPermissionPolicy();
                var rules = new List<PilPermissionRule> { Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.Session) };

                // Revoked adapter
                var revoked = ActiveAdapter();
                revoked.Status = PilAdapterStatuses.Revoked;
                var dr = policy.Evaluate("Diagnostic.Ping", revoked, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(!dr.Allowed && dr.ReasonCode == PilPermissionReasonCodes.AdapterRevoked, "Revoked adapter -> Deny AdapterRevoked");

                // Null adapter record (not registered)
                var dn = policy.Evaluate("Diagnostic.Ping", null, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(!dn.Allowed && dn.ReasonCode == PilPermissionReasonCodes.AdapterNotRegistered, "Null adapterRecord -> Deny AdapterNotRegistered");

                // Unknown/null adapter Status values rejected (only Active allowed)
                foreach (string badStatus in new string[] { null, "", "Revoked ", "Pending" })
                {
                    var a = ActiveAdapter();
                    a.Status = badStatus;
                    Check(!policy.Evaluate("Diagnostic.Ping", a, PilSessionStates.Ready, PilPermissionScopes.Session, rules).Allowed, "Non-Active adapter Status rejected ('" + (badStatus ?? "<null>") + "')");
                }

                // Non-Ready session states rejected
                foreach (string state in new[] { PilSessionStates.Authenticating, PilSessionStates.Registering, PilSessionStates.Disconnected, "ready", "PreAuth", null, "" })
                {
                    var ds = policy.Evaluate("Diagnostic.Ping", ActiveAdapter(), state, PilPermissionScopes.Session, rules);
                    Check(!ds.Allowed && ds.ReasonCode == PilPermissionReasonCodes.SessionNotReady, "Non-Ready session state rejected ('" + (state ?? "<null>") + "')");
                }
            });

            RunTest("Scope mismatch cases ('other-document' vs 'active-document', wrong case, null) all Deny", () =>
            {
                var policy = new PilPermissionPolicy();
                var adapter = ActiveAdapter();
                var rules = new List<PilPermissionRule>
                {
                    Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument),
                    Rule("Diagnostic.GetCadStatus", PilPermissionEffects.Allow, PilPermissionScopes.Session)
                };

                foreach (string badScope in new[] { "other-document", "Other-Document", "Active-Document", "ACTIVE-DOCUMENT", " document ", "", "   ", null, "project" })
                {
                    var d = policy.Evaluate("Diagnostic.GetCadStatus", adapter, PilSessionStates.Ready, badScope, rules);
                    Check(!d.Allowed && d.ReasonCode == PilPermissionReasonCodes.ScopeMismatch, "Invalid scope rejected ('" + (badScope ?? "<null>") + "')");
                }
            });

            RunTest("Public signatures of PilPermissionPolicy and PilCommandClassifier accept NO bool/external classification flag", () =>
            {
                var typesToCheck = new[] { typeof(PilPermissionPolicy), typeof(PilCommandClassifier) };
                foreach (Type t in typesToCheck)
                {
                    foreach (MethodBase member in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Cast<MethodBase>().Concat(t.GetConstructors()))
                    {
                        foreach (ParameterInfo p in member.GetParameters())
                        {
                            Check(p.ParameterType != typeof(bool), t.Name + "." + member.Name + " parameter " + p.Name + " must not be bool");
                            Check(!string.Equals(p.Name, "isMutating", StringComparison.OrdinalIgnoreCase), t.Name + "." + member.Name + " must not have isMutating parameter");
                            Check(p.ParameterType != typeof(PilCommandClassifications) && p.ParameterType.Name != "Classification", t.Name + "." + member.Name + " must not accept external classification object/string as classification parameter (" + p.Name + ")");
                            Check(p.ParameterType != typeof(PilPermissionDecision), t.Name + "." + member.Name + " must not accept external decision");
                        }
                    }
                }
            });
        }

        private static void TestG2SessionRulesAndModelsGroup()
        {
            RunTest("Allowed transitions: Active -> Completed/Cancelled/Interrupted/Failed and Active -> CancelRequested -> Cancelled", () =>
            {
                foreach (string terminal in new[] { CoreOperationStatuses.Completed, CoreOperationStatuses.Cancelled, CoreOperationStatuses.Interrupted, CoreOperationStatuses.Failed })
                {
                    var op = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                    Check(PilSessionOperationRules.CanTransition(CoreOperationStatuses.Active, terminal), "CanTransition Active -> " + terminal);
                    Check(PilSessionOperationRules.TryTransition(op, terminal) && op.Status == terminal, "TryTransition Active -> " + terminal + " applied");
                }

                var cancelOp = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                Check(PilSessionOperationRules.TryTransition(cancelOp, CoreOperationStatuses.CancelRequested), "Active -> CancelRequested applied");
                Check(cancelOp.Status == CoreOperationStatuses.CancelRequested, "Status is CancelRequested");
                Check(PilSessionOperationRules.TryTransition(cancelOp, CoreOperationStatuses.Cancelled), "CancelRequested -> Cancelled applied");
                Check(cancelOp.Status == CoreOperationStatuses.Cancelled, "Status is Cancelled");
            });

            RunTest("Terminal states reject every further transition and never change Status (conservative)", () =>
            {
                string[] terminals = { CoreOperationStatuses.Completed, CoreOperationStatuses.Cancelled, CoreOperationStatuses.Interrupted, CoreOperationStatuses.Failed };
                string[] targets = { CoreOperationStatuses.Active, CoreOperationStatuses.CancelRequested, CoreOperationStatuses.Completed, CoreOperationStatuses.Cancelled, CoreOperationStatuses.Interrupted, CoreOperationStatuses.Failed, null, "", "Unknown" };
                foreach (string from in terminals)
                {
                    foreach (string to in targets)
                    {
                        var op = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = from };
                        Check(!PilSessionOperationRules.CanTransition(from, to), "CanTransition(" + from + " -> " + (to ?? "null") + ") == false");
                        Check(!PilSessionOperationRules.TryTransition(op, to), "TryTransition(" + from + " -> " + (to ?? "null") + ") returns false");
                        Check(op.Status == from, "Status preserved as " + from + " after rejected transition");
                    }
                }
            });

            RunTest("Explicit scenario sequences Active->Interrupted->Completed, Active->Cancelled->Completed, Active->Failed->Active", () =>
            {
                var interrupted = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                Check(PilSessionOperationRules.TryTransition(interrupted, CoreOperationStatuses.Interrupted), "Active -> Interrupted applied");
                Check(!PilSessionOperationRules.TryTransition(interrupted, CoreOperationStatuses.Completed), "Interrupted -> Completed rejected (late completion)");
                Check(interrupted.Status == CoreOperationStatuses.Interrupted, "Status remains Interrupted (not overwritten by late response)");
                Check(!PilSessionOperationRules.TryTransition(interrupted, CoreOperationStatuses.Cancelled), "Interrupted -> Cancelled also rejected");

                var cancelled = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                Check(PilSessionOperationRules.TryTransition(cancelled, CoreOperationStatuses.Cancelled), "Active -> Cancelled applied");
                Check(!PilSessionOperationRules.TryTransition(cancelled, CoreOperationStatuses.Completed), "Cancelled -> Completed rejected");
                Check(cancelled.Status == CoreOperationStatuses.Cancelled, "Status remains Cancelled");

                var failed = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                Check(PilSessionOperationRules.TryTransition(failed, CoreOperationStatuses.Failed), "Active -> Failed applied");
                Check(!PilSessionOperationRules.TryTransition(failed, CoreOperationStatuses.Active), "Failed -> Active rejected (no reactivation)");
                Check(failed.Status == CoreOperationStatuses.Failed, "Status remains Failed");

                // Repeat transition into same terminal is not re-applied (returns false, no effect)
                Check(!PilSessionOperationRules.TryTransition(cancelled, CoreOperationStatuses.Cancelled), "Repeat Cancelled -> Cancelled returns false (idempotent no-op, not re-executed)");

                // Unknown/null statuses and mismatched OperationId rejected conservatively
                var badCur = new PilActiveOperationState { Status = "BogusStatus" };
                Check(!PilSessionOperationRules.TryTransition(badCur, CoreOperationStatuses.Completed) && badCur.Status == "BogusStatus", "Unknown current status never transitions");
                Check(!PilSessionOperationRules.TryTransition(null, CoreOperationStatuses.Completed), "Null operation rejected without exception");
                Check(!PilSessionOperationRules.CanTransition(CoreOperationStatuses.Active, null), "Active -> null target rejected");

                // Late response with another OperationId cannot complete current operation
                var guardOp = new PilActiveOperationState { OperationId = NewLowerGuid(), Status = CoreOperationStatuses.Active };
                Check(!PilSessionOperationRules.TryTransition(guardOp, NewLowerGuid(), CoreOperationStatuses.Completed), "Response for different OperationId rejected");
                Check(guardOp.Status == CoreOperationStatuses.Active, "Status stays Active for mismatched OperationId");
                Check(PilSessionOperationRules.TryTransition(guardOp, guardOp.OperationId, CoreOperationStatuses.Completed), "Matching OperationId completes Active -> Completed");
            });

            RunTest("Automatic retry is never allowed for any state; CancellationToken present and isolated in memory", () =>
            {
                using (var cts = new CancellationTokenSource())
                {
                    foreach (string st in new[] { CoreOperationStatuses.Active, CoreOperationStatuses.CancelRequested, CoreOperationStatuses.Completed, CoreOperationStatuses.Cancelled, CoreOperationStatuses.Interrupted, CoreOperationStatuses.Failed, null, "Weird" })
                    {
                        var op = new PilActiveOperationState { Status = st, CancellationToken = cts.Token };
                        Check(!PilSessionOperationRules.IsAutomaticRetryAllowed(op), "IsAutomaticRetryAllowed always false for " + (st ?? "null"));
                    }
                    var withToken = new PilActiveOperationState { Status = CoreOperationStatuses.Active, CancellationToken = cts.Token };
                    Check(!withToken.CancellationToken.IsCancellationRequested, "Fresh CancellationToken not cancelled");
                    cts.Cancel();
                    Check(withToken.CancellationToken.IsCancellationRequested, "In-memory CancellationToken propagates cancellation");
                }
            });

            RunTest("Models minimal invariants and PilAdapterRecord exact 5 fields (no extra fields, no IOperationAuditRepository)", () =>
            {
                PropertyInfo[] props = typeof(PilAdapterRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance);
                Check(props.Length == 5, "PilAdapterRecord has exactly 5 properties (got " + props.Length + ")");
                string[] expectedNames = { "AdapterId", "AdapterKind", "Status", "CreatedUtc", "UpdatedUtc" };
                foreach (string name in expectedNames)
                    Check(props.FirstOrDefault(p => p.Name == name && p.PropertyType == typeof(string)) != null, "PilAdapterRecord string property " + name);

                Check(PilAdapterStatuses.IsKnown("Active") && PilAdapterStatuses.IsKnown("Revoked") && !PilAdapterStatuses.IsKnown("Ready"), "PilAdapterStatuses Active/Revoked only");
                Check(PilSessionStates.IsKnown("Authenticating") && PilSessionStates.IsKnown("Registering") && PilSessionStates.IsKnown("Ready") && PilSessionStates.IsKnown("Disconnected") && !PilSessionStates.IsKnown("Revoked"), "PilSessionStates 4 canonical states (Revoked is adapter status, not session state)");

                var asm = typeof(PilAdapterRecord).Assembly;
                Check(asm.GetType("SolidPilot.Core.Integration.IOperationAuditRepository") == null, "IOperationAuditRepository is NOT created in Core");

                // IAdapterRegistryRepository exposes only Task/PilAdapterRecord/CancellationToken/string — no SQL types.
                Check(typeof(IAdapterRegistryRepository).IsInterface, "IAdapterRegistryRepository is an interface");
                foreach (MethodInfo m in typeof(IAdapterRegistryRepository).GetMethods())
                {
                    string ns = m.ReturnType.Namespace ?? "";
                    Check(!ns.Contains("Sqlite") && !ns.Contains("SqlClient") && !ns.Contains("Data.Common"), "Repository return type has no SQL/SQLite types: " + m.Name);
                    foreach (Type ga in m.ReturnType.GetGenericArguments())
                        Check(!((ga.Namespace ?? "").Contains("Sqlite")) && ga != typeof(PilActiveOperationState), "Repository does not expose operation audit/persistence models in returns: " + m.Name);
                    foreach (ParameterInfo p in m.GetParameters())
                        Check(!(p.ParameterType.Namespace ?? "").Contains("Sqlite") && !p.ParameterType.Name.Contains("DbConnection"), "Repository parameter has no SQL/SQLite types: " + m.Name);
                }
            });

            RunTest("Architecture checks: Core DLL has no references to Contracts/Host/UI/Sqlite/SolidWorks; status strings byte-equal", () =>
            {
                var coreAsm = typeof(PilAdapterRecord).Assembly;
                Check(coreAsm.GetName().Name == "SolidPilot.Core", "Models live in SolidPilot.Core assembly");

                string[] referenced = coreAsm.GetReferencedAssemblies().Select(a => a.Name).ToArray();
                foreach (string forbidden in new[] { "SolidPilot.Contracts", "SolidPilot.ApplicationHost", "SolidPilot.UI", "Microsoft.Data.Sqlite" })
                    Check(!referenced.Contains(forbidden), "Core.dll does not reference " + forbidden);
                Check(!referenced.Any(n => n != null && n.StartsWith("SolidWorks", StringComparison.OrdinalIgnoreCase)), "Core.dll does not reference SolidWorks interop assemblies");

                // Core IL type references also must not mention forbidden namespaces (check loaded types' field/property/method types for new G-2 types)
                foreach (Type g2Type in new[] { typeof(PilAdapterRecord), typeof(PilActiveOperationState), typeof(PilCommandClassifier), typeof(PilPermissionPolicy), typeof(PilSessionOperationRules), typeof(IAdapterRegistryRepository) })
                {
                    Check(g2Type.Assembly == coreAsm, g2Type.Name + " declared in SolidPilot.Core");
                }

                // Byte-for-byte equality of the 4 terminal status strings between Core and Contracts
                Check(CoreOperationStatuses.Completed == PilOperationStatuses.Completed, "Completed status string identical to Contracts");
                Check(CoreOperationStatuses.Cancelled == PilOperationStatuses.Cancelled, "Cancelled status string identical to Contracts");
                Check(CoreOperationStatuses.Interrupted == PilOperationStatuses.Interrupted, "Interrupted status string identical to Contracts");
                Check(CoreOperationStatuses.Failed == PilOperationStatuses.Failed, "Failed status string identical to Contracts");
            });
        }

        // Invokes internal-only test factory via reflection so NO InternalsVisibleTo and NO public table constructor are needed.
        private static PilCommandClassifier CreateTestClassifier(IDictionary<string, string> table)
        {
            MethodInfo m = typeof(PilCommandClassifier).GetMethod("CreateTestInstance", BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) throw new InvalidOperationException("Internal factory PilCommandClassifier.CreateTestInstance not found");
            return (PilCommandClassifier)m.Invoke(null, new object[] { table });
        }

        // Invokes internal policy constructor via reflection only for testing policy branches with a test classifier.
        private static PilPermissionPolicy CreatePolicyWithTestClassifier(PilCommandClassifier classifier)
        {
            ConstructorInfo ctor = typeof(PilPermissionPolicy).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(PilCommandClassifier) },
                null);
            if (ctor == null) throw new InvalidOperationException("Internal constructor PilPermissionPolicy(PilCommandClassifier) not found");
            return (PilPermissionPolicy)ctor.Invoke(new object[] { classifier });
        }

        private static void TestG21HardeningGroup()
        {
            RunTest("Public API of classifier and policy exposes ONLY parameterless constructors and fixed production allowlist", () =>
            {
                var classifierCtors = typeof(PilCommandClassifier).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                Check(classifierCtors.Length == 1 && classifierCtors[0].GetParameters().Length == 0, "PilCommandClassifier has only public parameterless constructor");

                var policyCtors = typeof(PilPermissionPolicy).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                Check(policyCtors.Length == 1 && policyCtors[0].GetParameters().Length == 0, "PilPermissionPolicy has only public parameterless constructor");

                Check(typeof(PilCommandClassifier).IsSealed && typeof(PilPermissionPolicy).IsSealed, "Classifier and policy classes are sealed");
                Check(!typeof(PilCommandClassifier).GetMethod("Classify").IsVirtual, "Classify is non-virtual (cannot override classification via subclass)");

                FieldInfo f = typeof(PilPermissionPolicy).GetField("_classifier", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(f != null && f.IsInitOnly && f.IsPrivate, "Policy _classifier field is private readonly");

                // Activator with custom table against public ctors must fail (MissingMethodException)
                bool activatorFailed = false;
                try
                {
                    Activator.CreateInstance(typeof(PilCommandClassifier), new object[]
                    {
                        new Dictionary<string, string> { { "Evil.ReadCommand", PilCommandClassifications.ReadOnly } }
                    });
                }
                catch (MissingMethodException)
                {
                    activatorFailed = true;
                }
                Check(activatorFailed, "Public Activator cannot instantiate classifier from arbitrary dictionary");

                // No public register/add/mutate methods on classifier or policy
                foreach (MethodInfo m in typeof(PilCommandClassifier).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                    Check(!m.Name.StartsWith("Add") && !m.Name.StartsWith("Register") && !m.Name.StartsWith("Set"), "Classifier exposes no public mutation method " + m.Name);
            });

            RunTest("Production classifier contains ONLY the two approved Adapter commands; user data never extends it", () =>
            {
                var prod = new PilCommandClassifier();
                Check(prod.Classify("Diagnostic.Ping") == PilCommandClassifications.ReadOnly, "Diagnostic.Ping is Read-only in production");
                Check(prod.Classify("Diagnostic.GetCadStatus") == PilCommandClassifications.ReadOnly, "Diagnostic.GetCadStatus is Read-only in production");

                string[] others =
                {
                    "Diagnostic.GetHostStatus", "Diagnostic.HostHealth", "HostHealth", "Ping", "IpcStatus",
                    "PilPing", "PilGetCadStatus", "Transport.Ping", "Diagnostic.GetHostVersion",
                    "Custom.Read", "Feature.Create", "Feature.Delete", "Model.Save", "Test.MutatePart", "Test.DeleteFeature"
                };
                foreach (string name in others)
                    Check(prod.Classify(name) == PilCommandClassifications.Unknown, "Non-production name '" + name + "' is Unknown");

                // Caller mutating their own dictionary after building a test classifier does not touch production instance
                var shared = new Dictionary<string, string> { { "Diagnostic.Ping", PilCommandClassifications.ReadOnly } };
                var testOne = CreateTestClassifier(shared);
                shared["Diagnostic.Ping"] = PilCommandClassifications.Mutating;
                shared["Diagnostic.GetCadStatus"] = PilCommandClassifications.Mutating;
                Check(prod.Classify("Diagnostic.Ping") == PilCommandClassifications.ReadOnly, "Production Ping classification unchanged by external dictionary");
                Check(prod.Classify("Diagnostic.GetCadStatus") == PilCommandClassifications.ReadOnly, "Production GetCadStatus classification unchanged by external dictionary");
                Check(testOne.Classify("Diagnostic.Ping") == PilCommandClassifications.ReadOnly, "Test instance keeps its own snapshot copy");
            });

            RunTest("Policy public API cannot be bypassed by injecting an alternative classifier; test branches preserved via internal hooks", () =>
            {
                // Custom test-only command marked Read-only in a test classifier -> production policy rejects it anyway
                var customTestTable = new Dictionary<string, string>
                {
                    { "Custom.ReadOnlyCandidate", PilCommandClassifications.ReadOnly },
                    { "Test.DeleteFeature", PilCommandClassifications.Mutating },
                    { "Diagnostic.Ping", PilCommandClassifications.ReadOnly }
                };
                var customTestClassifier = CreateTestClassifier(customTestTable);
                Check(customTestClassifier.Classify("Custom.ReadOnlyCandidate") == PilCommandClassifications.ReadOnly, "Test classifier can model Read-only test case internally");
                Check(customTestClassifier.Classify("Test.DeleteFeature") == PilCommandClassifications.Mutating, "Test Mutating scenario works");

                var rules = new List<PilPermissionRule>
                {
                    Rule("Custom.ReadOnlyCandidate", PilPermissionEffects.Allow, PilPermissionScopes.Session),
                    Rule("Test.DeleteFeature", PilPermissionEffects.Allow, PilPermissionScopes.Session)
                };
                var prodPolicy = new PilPermissionPolicy();
                var dCustom = prodPolicy.Evaluate("Custom.ReadOnlyCandidate", ActiveAdapter(), PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(!dCustom.Allowed && dCustom.ReasonCode == PilPermissionReasonCodes.UnknownCommand, "Public production policy ignores custom Read-only test entry (no alternative classifier injection)");

                // Mutating branch of policy itself verified using internal ctor via reflection
                var branchPolicy = CreatePolicyWithTestClassifier(customTestClassifier);
                var dm = branchPolicy.Evaluate("Test.DeleteFeature", ActiveAdapter(), PilSessionStates.Ready, PilPermissionScopes.Session,
                    new List<PilPermissionRule> { Rule("Test.DeleteFeature", PilPermissionEffects.Allow, PilPermissionScopes.Session) },
                    new Dictionary<string, object> { { "IsMutating", false } });
                Check(!dm.Allowed && dm.ReasonCode == PilPermissionReasonCodes.MutatingCommandDenied, "Policy Mutating branch denies even with Allow rule and IsMutating=false metadata");

                // Empty allowlist scenario via internal test factory
                var emptyClassifier = CreateTestClassifier(new Dictionary<string, string>(StringComparer.Ordinal));
                Check(emptyClassifier.Classify("Diagnostic.Ping") == PilCommandClassifications.Unknown, "Empty table classifies Diagnostic.Ping as Unknown");
                var emptyPolicy = CreatePolicyWithTestClassifier(emptyClassifier);
                var de = emptyPolicy.Evaluate("Diagnostic.Ping", ActiveAdapter(), PilSessionStates.Ready, PilPermissionScopes.Session,
                    new List<PilPermissionRule> { Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.Session) });
                Check(!de.Allowed && de.ReasonCode == PilPermissionReasonCodes.UnknownCommand, "Empty allowlist policy denies Diagnostic.Ping despite Allow rule");
            });

            RunTest("AdapterId null/empty/whitespace denied with AdapterIdInvalid; non-empty non-GUID id proceeds; Revoked always denied", () =>
            {
                var policy = new PilPermissionPolicy();
                var rules = new List<PilPermissionRule> { Rule("Diagnostic.Ping", PilPermissionEffects.Allow, PilPermissionScopes.Session) };

                foreach (string badId in new string[] { null, "", "   ", "\t\r\n" })
                {
                    var rec = ActiveAdapter();
                    rec.AdapterId = badId;
                    var d = policy.Evaluate("Diagnostic.Ping", rec, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                    Check(!d.Allowed && d.Effect == PilPermissionEffects.Deny && d.ReasonCode == PilPermissionReasonCodes.AdapterIdInvalid, "Invalid AdapterId denied with AdapterIdInvalid ('" + (badId ?? "<null>") + "')");
                }

                // Non-GUID non-whitespace AdapterId has no format restriction at G-2.1: passes AdapterId check (denied only by later scope/session or allowed)
                var nonGuidRec = ActiveAdapter();
                nonGuidRec.AdapterId = "package-adapter-id-without-guid";
                var dOk = policy.Evaluate("Diagnostic.Ping", nonGuidRec, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(dOk.Allowed, "Non-empty non-GUID AdapterId + Active + Ready + Allow rule -> Allow (no format restriction added)");
                var dNotReady = policy.Evaluate("Diagnostic.Ping", nonGuidRec, PilSessionStates.Registering, PilPermissionScopes.Session, rules);
                Check(!dNotReady.Allowed && dNotReady.ReasonCode == PilPermissionReasonCodes.SessionNotReady, "Valid non-empty AdapterId proceeds past id check to SessionNotReady check");

                // Revoked always Deny regardless of permissions and AdapterId
                var rev = ActiveAdapter();
                rev.Status = PilAdapterStatuses.Revoked;
                var dr = policy.Evaluate("Diagnostic.Ping", rev, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(!dr.Allowed && dr.ReasonCode == PilPermissionReasonCodes.AdapterRevoked, "Revoked with valid AdapterId -> Deny AdapterRevoked");
                rev.AdapterId = null;
                var drNullId = policy.Evaluate("Diagnostic.Ping", rev, PilSessionStates.Ready, PilPermissionScopes.Session, rules);
                Check(!drNullId.Allowed, "Revoked with null AdapterId still Deny");
            });

            RunTest("Transport Host/IPC diagnostics vs Adapter diagnostics: Diagnostic.Ping never bypasses Adapter checks even when SQLite unavailable", () =>
            {
                var policy = new PilPermissionPolicy();
                var transportPretendMeta = new Dictionary<string, object>
                {
                    { "IsMutating", false },
                    { "TransportDiagnostic", true },
                    { "HostIpcDiagnostic", true },
                    { "SqliteAvailable", false },
                    { "StorageAvailable", false },
                    { "BypassAdapterRegistration", true },
                    { "Scope", "session" }
                };

                foreach (string adapterCmd in new[] { "Diagnostic.Ping", "Diagnostic.GetCadStatus" })
                {
                    string scope = PilPermissionScopes.Session;
                    var allowRules = new List<PilPermissionRule> { Rule(adapterCmd, PilPermissionEffects.Allow, PilPermissionScopes.Session), Rule(adapterCmd, PilPermissionEffects.Allow, PilPermissionScopes.ActiveDocument) };

                    // Unregistered adapter (adapterRecord == null) + metadata pretending transport diagnostic -> Deny
                    var dNoRec = policy.Evaluate(adapterCmd, null, PilSessionStates.Ready, scope, allowRules, transportPretendMeta);
                    Check(!dNoRec.Allowed, adapterCmd + " with no adapterRecord and transport-metadata -> Deny");

                    // Missing AdapterId -> Deny
                    var noId = ActiveAdapter();
                    noId.AdapterId = "";
                    Check(!policy.Evaluate(adapterCmd, noId, PilSessionStates.Ready, scope, allowRules, transportPretendMeta).Allowed, adapterCmd + " with empty AdapterId and transport-metadata -> Deny");

                    // Revoked adapter -> Deny (even in-memory session fields still Ready)
                    var rev = ActiveAdapter();
                    rev.Status = PilAdapterStatuses.Revoked;
                    Check(!policy.Evaluate(adapterCmd, rev, PilSessionStates.Ready, scope, allowRules, transportPretendMeta).Allowed, adapterCmd + " with Revoked status and transport-metadata -> Deny");

                    // Non-Ready session -> Deny
                    Check(!policy.Evaluate(adapterCmd, ActiveAdapter(), PilSessionStates.Authenticating, scope, allowRules, transportPretendMeta).Allowed, adapterCmd + " with non-Ready session -> Deny");

                    // Scope mismatch -> Deny
                    Check(!policy.Evaluate(adapterCmd, ActiveAdapter(), PilSessionStates.Ready, "other-document", allowRules, transportPretendMeta).Allowed, adapterCmd + " with wrong scope and transport-metadata -> Deny");

                    // Positive: valid registration + Active + Ready + rule -> Allow for Adapter diagnostics
                    Check(policy.Evaluate(adapterCmd, ActiveAdapter(), PilSessionStates.Ready, scope, allowRules).Allowed, adapterCmd + " with valid Adapter trust/Ready/scope/rule -> Allow");
                }
            });
        }

        // Minimal isolated temp DB scope: unique 32-hex GUID folder directly under Path.GetTempPath().
        private sealed class G3TempDb : IDisposable
        {
            public readonly string DirectoryPath;
            public readonly string DatabasePath;
            private readonly string _previousEnvPath;

            public G3TempDb()
            {
                _previousEnvPath = Environment.GetEnvironmentVariable(DatabasePaths.TestPathEnvironmentVariable);
                string folderName = Guid.NewGuid().ToString("N"); // pure GUID folder name per plan G-3 line 986
                string dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), folderName));
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string localAppDataSolidPilot = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot"));

                if (!dir.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || string.Equals(dir, tempRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Refusing temp DB dir outside Path.GetTempPath(): " + dir);
                if (dir.StartsWith(localAppDataSolidPilot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Refusing temp DB dir inside LocalApplicationData\\SolidPilot!");
                if (!Guid.TryParseExact(folderName, "N", out _))
                    throw new InvalidOperationException("Temp folder name is not a GUID N string");
                if (Directory.Exists(dir))
                    throw new InvalidOperationException("Temp folder unexpectedly already exists: " + dir);

                string dbPath = Path.GetFullPath(Path.Combine(dir, "test.db"));
                if (File.Exists(dbPath))
                    throw new InvalidOperationException("Temp DB file unexpectedly already exists before creation");

                Directory.CreateDirectory(dir);
                DirectoryPath = dir;
                DatabasePath = dbPath;

                // Set SOLIDPILOT_DB_PATH for this test and verify DatabasePaths resolves to THIS temp DB, never user DB.
                Environment.SetEnvironmentVariable(DatabasePaths.TestPathEnvironmentVariable, DatabasePath);
                string resolved = Path.GetFullPath(DatabasePaths.ResolveDatabasePath());
                if (!string.Equals(resolved, DatabasePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(resolved, Path.GetFullPath(DatabasePaths.GetDefaultDatabasePath()), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("SOLIDPILOT_DB_PATH guard failed: resolved path is not isolated temp DB");
                }
            }

            public static void DeleteOnlyVerifiedG3TempDir(string dir, string dbPath)
            {
                if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(dbPath)) return;
                string fullDir = Path.GetFullPath(dir);
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string leaf = Path.GetFileName(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                if (!fullDir.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) ||
                    !Guid.TryParseExact(leaf, "N", out _))
                {
                    throw new InvalidOperationException("Refusing to delete directory not matching GUID folder in %TEMP%: " + fullDir);
                }

                SqliteConnection.ClearAllPools();
                if (Directory.Exists(fullDir))
                {
                    Directory.Delete(fullDir, true);
                }
            }

            public void Dispose()
            {
                SqliteConnection.ClearAllPools();
                try
                {
                    DeleteOnlyVerifiedG3TempDir(DirectoryPath, DatabasePath);
                }
                finally
                {
                    Environment.SetEnvironmentVariable(DatabasePaths.TestPathEnvironmentVariable, _previousEnvPath);
                    SqliteConnection.ClearAllPools();
                }
            }
        }

        private static CancellationToken TestTimeoutToken()
        {
            // Bounded timeout (15 s) so any accidental nested Run* call on non-reentrant gate fails fast instead of hanging.
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return cts.Token;
        }

        private static void CreateV1FixtureDbWithSampleData(string dbPath, int conversationCount, int messageCount)
        {
            using (var conn = new SqliteConnection("Data Source=" + dbPath))
            {
                conn.Open();
                using (var tx = conn.BeginTransaction(false))
                {
                    MethodInfo m = typeof(SchemaMigrator).GetMethod("ApplyVersion1Async", BindingFlags.NonPublic | BindingFlags.Static);
                    if (m == null) throw new InvalidOperationException("ApplyVersion1Async not found");
                    ((Task)m.Invoke(null, new object[] { conn, tx, CancellationToken.None })).GetAwaiter().GetResult();

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "PRAGMA user_version = 1;";
                        cmd.ExecuteNonQuery();
                    }

                    tx.Commit();
                }

                for (int c = 1; c <= conversationCount; c++)
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = @"INSERT INTO Conversations (Id, Title, TitleManuallySet, CreatedUtc, UpdatedUtc, LastMessageUtc, LastModel)
                            VALUES ($id, $title, 0, $t, $t, $t, 'test-model');";
                        string id = "conv-" + c.ToString("D2");
                        string t = "2026-12-28T10:00:0" + c + ".0000000Z";
                        cmd.Parameters.AddWithValue("$id", id);
                        cmd.Parameters.AddWithValue("$title", "Диалог №" + c);
                        cmd.Parameters.AddWithValue("$t", t);
                        cmd.ExecuteNonQuery();
                    }
                }

                for (int m = 1; m <= messageCount; m++)
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = @"INSERT INTO Messages (Id, ConversationId, [Sequence], Role, Content, ReasoningContent, Status, Model, CreatedUtc, UpdatedUtc, RequestId)
                            VALUES ($id, $cid, $seq, 'user', $content, NULL, $status, 'test-model', $t, $t, $req);";
                        int convIdx = ((m - 1) % conversationCount) + 1;
                        cmd.Parameters.AddWithValue("$id", "msg-" + m.ToString("D2"));
                        cmd.Parameters.AddWithValue("$cid", "conv-" + convIdx.ToString("D2"));
                        cmd.Parameters.AddWithValue("$seq", m);
                        cmd.Parameters.AddWithValue("$content", "Тестовое содержимое сообщения " + m + " «кавычки»");
                        cmd.Parameters.AddWithValue("$status", m % 2 == 0 ? "Completed" : "Pending");
                        cmd.Parameters.AddWithValue("$t", "2026-12-28T10:01:" + m.ToString("D2") + ".0000000Z");
                        cmd.Parameters.AddWithValue("$req", "req-" + m);
                        cmd.ExecuteNonQuery();
                    }
                }
            }

            SqliteConnection.ClearAllPools();
        }

        private static void TestG3SchemaMigrationGroup()
        {
            RunTest("Fresh temp DB initializes to user_version=2 with ONLY Conversations, Messages, PilAdapters (NO PilOperations)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();

                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        long userVersion = ScalarLong(conn, "PRAGMA user_version;");
                        Check(userVersion == 2 && SchemaMigrator.CurrentSchemaVersion == 2, "user_version == 2 (and CurrentSchemaVersion == 2)");

                        string quickCheck = Convert.ToString(ScalarObj(conn, "PRAGMA quick_check;"));
                        Check(string.Equals(quickCheck, "ok", StringComparison.OrdinalIgnoreCase), "PRAGMA quick_check == ok");

                        using (var fk = conn.CreateCommand())
                        {
                            fk.CommandText = "PRAGMA foreign_key_check;";
                            using (var r = fk.ExecuteReader())
                                Check(!r.Read(), "PRAGMA foreign_key_check returns no rows");
                        }

                        var tables = new List<string>();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                            using (var r = cmd.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                        }
                        Check(tables.Count == 3 && tables.Contains("Conversations") && tables.Contains("Messages") && tables.Contains("PilAdapters"),
                            "Exactly 3 non-system user tables (Conversations, Messages, PilAdapters): " + string.Join(",", tables));

                        Check(ScalarObj(conn, "SELECT name FROM sqlite_master WHERE name = 'PilOperations';") == null, "PilOperations table is ABSENT per V1 G-3");

                        // PilAdapters has exactly 5 columns with exact names, TEXT type, NOT NULL and PK on AdapterId.
                        var colNames = new List<string>();
                        var pkCols = new List<string>();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "PRAGMA table_info(PilAdapters);";
                            using (var r = cmd.ExecuteReader())
                            {
                                while (r.Read())
                                {
                                    colNames.Add(r.GetString(1));
                                    Check(r.GetString(2) == "TEXT", "Column " + r.GetString(1) + " type TEXT");
                                    Check(r.GetInt32(3) == 1, "Column " + r.GetString(1) + " NOT NULL");
                                    if (r.GetInt32(5) > 0) pkCols.Add(r.GetString(1));
                                }
                            }
                        }
                        string[] expectedCols = { "AdapterId", "AdapterKind", "Status", "CreatedUtc", "UpdatedUtc" };
                        Check(colNames.SequenceEqual(expectedCols), "PilAdapters columns exact 5 in F.5.1 order: " + string.Join(",", colNames));
                        Check(pkCols.Count == 1 && pkCols[0] == "AdapterId", "Only PK on AdapterId");

                        // No custom CREATE INDEX statements on PilAdapters (only implicit PK autoindex)
                        long customIndexCount = ScalarLong(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND tbl_name = 'PilAdapters' AND sql IS NOT NULL;");
                        Check(customIndexCount == 0, "No extra CREATE INDEX on PilAdapters (count=" + customIndexCount + ")");

                        // Confirm no secret/token/grant/nonce columns anywhere in PilAdapters
                        Check(!colNames.Any(c => c.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Grant", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Nonce", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Token", StringComparison.OrdinalIgnoreCase) >= 0
                            || c.IndexOf("Hmac", StringComparison.OrdinalIgnoreCase) >= 0),
                            "No secret/token/grant/nonce columns in PilAdapters");
                    }
                }
            });

            RunTest("v1 -> v2 migration preserves 2 Conversations and 3 Messages, creates empty PilAdapters, idempotent on repeat", () =>
            {
                using (var temp = new G3TempDb())
                {
                    CreateV1FixtureDbWithSampleData(temp.DatabasePath, 2, 3);

                    // Verify initial state is v1 with expected fixture data
                    using (var conn0 = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn0.Open();
                        Check(ScalarLong(conn0, "PRAGMA user_version;") == 1, "Fixture starts at user_version = 1");
                        Check(ScalarLong(conn0, "SELECT COUNT(*) FROM Conversations;") == 2, "Fixture has 2 Conversations");
                        Check(ScalarLong(conn0, "SELECT COUNT(*) FROM Messages;") == 3, "Fixture has 3 Messages");
                    }
                    SqliteConnection.ClearAllPools();

                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();

                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        Check(ScalarLong(conn, "PRAGMA user_version;") == 2, "Migrated to user_version = 2");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM Conversations;") == 2, "2 Conversations still present");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM Messages;") == 3, "3 Messages still present");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM PilAdapters;") == 0, "PilAdapters exists and is empty after migration");

                        // Spot-check exact content/status values preserved
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT Content, Status FROM Messages WHERE Id = 'msg-01';";
                            using (var r = cmd.ExecuteReader())
                            {
                                Check(r.Read(), "msg-01 found");
                                Check(r.GetString(0) == "Тестовое содержимое сообщения 1 «кавычки»" && r.GetString(1) == "Pending", "msg-01 Content and Status preserved byte-for-byte");
                            }
                        }

                        // Repeat migration on v2 does not change data or structure
                        int migratedAgain = new SchemaMigrator().MigrateAsync(conn, TestTimeoutToken()).GetAwaiter().GetResult();
                        Check(migratedAgain == 2, "Repeat MigrateAsync returns version 2");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM Conversations;") == 2 && ScalarLong(conn, "SELECT COUNT(*) FROM Messages;") == 3, "Repeat migration keeps counts intact");
                        Check(ScalarLong(conn, "PRAGMA user_version;") == 2, "Repeat migration keeps user_version = 2");
                    }
                }
            });

            RunTest("Unsupported future schema user_version=3 rejected with controlled error and not downgraded", () =>
            {
                using (var temp = new G3TempDb())
                {
                    CreateV1FixtureDbWithSampleData(temp.DatabasePath, 1, 1);
                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "PRAGMA user_version = 3;";
                            cmd.ExecuteNonQuery();
                        }

                        bool caught = false;
                        string msg = null;
                        try
                        {
                            new SchemaMigrator().MigrateAsync(conn, TestTimeoutToken()).GetAwaiter().GetResult();
                        }
                        catch (InvalidOperationException ex)
                        {
                            caught = true;
                            msg = ex.Message;
                        }
                        Check(caught && msg == "Database schema version 3 is newer than supported 2.", "user_version=3 rejected with expected message: " + msg);
                        Check(ScalarLong(conn, "PRAGMA user_version;") == 3, "user_version stays 3 after rejection");
                    }
                }
            });

            RunTest("Rollback on artificial error during 1 -> 2 migration is atomic (user_version stays 1, no partial changes)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    CreateV1FixtureDbWithSampleData(temp.DatabasePath, 2, 3);

                    // Create a conflicting VIEW named PilAdapters so CREATE TABLE PilAdapters fails inside transaction AFTER BeginTransaction.
                    using (var setup = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        setup.Open();
                        using (var cmd = setup.CreateCommand())
                        {
                            cmd.CommandText = "CREATE VIEW PilAdapters AS SELECT 'view-row' AS Marker;";
                            cmd.ExecuteNonQuery();
                        }
                    }
                    SqliteConnection.ClearAllPools();

                    bool failed = false;
                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        try
                        {
                            new SchemaMigrator().MigrateAsync(conn, TestTimeoutToken()).GetAwaiter().GetResult();
                        }
                        catch (SqliteException)
                        {
                            failed = true;
                        }

                        Check(failed, "Migration threw SqliteException on conflicting PilAdapters object");
                        Check(ScalarLong(conn, "PRAGMA user_version;") == 1, "After rollback PRAGMA user_version remains 1 (transactional rollback)");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'PilAdapters' AND type = 'view';") == 1, "Original conflicting view intact (rollback)");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'PilAdapters';") == 0, "No partial PilAdapters table left behind");
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM Conversations;") == 2 && ScalarLong(conn, "SELECT COUNT(*) FROM Messages;") == 3, "Existing data untouched by failed migration");
                    }
                }
            });
        }

        private static object ScalarObj(SqliteConnection conn, string sql)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                object v = cmd.ExecuteScalar();
                return v == DBNull.Value ? null : v;
            }
        }

        private static long ScalarLong(SqliteConnection conn, string sql)
        {
            object v = ScalarObj(conn, sql);
            return v == null ? 0L : Convert.ToInt64(v);
        }

        private static void TestG3AdapterRepositoryGroup()
        {
            RunTest("Adapter registry: Save/Get/SetStatus, missing Adapter returns null/false, never auto-creates on SetStatus", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                    var repo = new SqliteAdapterRegistryRepository(mgr);

                    string id = NewLowerGuid();
                    Check(repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult() == null, "Unknown AdapterId -> GetAdapterAsync returns null");
                    Check(!repo.SetAdapterStatusAsync(id, PilAdapterStatuses.Revoked, TestTimeoutToken()).GetAwaiter().GetResult(), "SetStatus on missing AdapterId returns false");
                    Check(repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult() == null, "SetStatus did NOT auto-create missing row");
                    Check(!repo.SetAdapterStatusAsync("   ", PilAdapterStatuses.Revoked, TestTimeoutToken()).GetAwaiter().GetResult(), "Whitespace AdapterId returns false without exception");
                    Check(repo.GetAdapterAsync("", TestTimeoutToken()).GetAwaiter().GetResult() == null, "Empty AdapterId GetAdapterAsync returns null");

                    var rec = new PilAdapterRecord
                    {
                        AdapterId = id,
                        AdapterKind = "solidworks",
                        Status = PilAdapterStatuses.Active,
                        CreatedUtc = "2026-12-28T11:00:00.0000000Z",
                        UpdatedUtc = "2026-12-28T11:00:00.0000000Z"
                    };
                    repo.SaveAdapterAsync(rec, TestTimeoutToken()).GetAwaiter().GetResult();

                    var loaded = repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult();
                    Check(loaded != null && loaded.AdapterId == id && loaded.AdapterKind == "solidworks" && loaded.Status == PilAdapterStatuses.Active, "Saved Active adapter read back identically");
                    Check(loaded.CreatedUtc == "2026-12-28T11:00:00.0000000Z" && loaded.UpdatedUtc == "2026-12-28T11:00:00.0000000Z", "Timestamps persisted verbatim");

                    Check(repo.SetAdapterStatusAsync(id, PilAdapterStatuses.Revoked, TestTimeoutToken()).GetAwaiter().GetResult(), "SetStatus Active -> Revoked returns true");
                    var revoked = repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult();
                    Check(revoked.Status == PilAdapterStatuses.Revoked, "Status now Revoked");
                    Check(revoked.CreatedUtc == "2026-12-28T11:00:00.0000000Z" && revoked.UpdatedUtc != "2026-12-28T11:00:00.0000000Z", "Revocation updates UpdatedUtc and preserves CreatedUtc (F.5.1)");
                    Check(!string.IsNullOrWhiteSpace(revoked.UpdatedUtc) && DateTimeOffset.TryParse(revoked.UpdatedUtc, out _), "UpdatedUtc is a valid ISO-8601 UTC string");
                }
            });

            RunTest("Persistence across two sequential new connections/managers (restart simulation) and Upsert keeps single row", () =>
            {
                using (var temp = new G3TempDb())
                {
                    string id = "adapter-record-" + Guid.NewGuid().ToString("N");

                    var mgr1 = new SqliteConnectionManager(temp.DatabasePath);
                    {
                        new DatabaseInitializer(mgr1, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                        var repo1 = new SqliteAdapterRegistryRepository(mgr1);
                        repo1.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = id, AdapterKind = "solidworks", Status = PilAdapterStatuses.Active,
                            CreatedUtc = "2026-12-28T09:00:00.0000000Z", UpdatedUtc = "2026-12-28T09:00:00.0000000Z"
                        }, TestTimeoutToken()).GetAwaiter().GetResult();
                        repo1.SetAdapterStatusAsync(id, PilAdapterStatuses.Revoked, TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    // Drop pooled connections between managers to prove on-disk persistence, not in-memory cache.
                    SqliteConnection.ClearAllPools();

                    var mgr2 = new SqliteConnectionManager(temp.DatabasePath);
                    {
                        // Opening manager 2 must NOT require re-migration or wipe data
                        new DatabaseInitializer(mgr2, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                        var repo2 = new SqliteAdapterRegistryRepository(mgr2);
                        var persisted = repo2.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult();
                        Check(persisted != null && persisted.Status == PilAdapterStatuses.Revoked, "Revoked status survived close/reopen of new connection manager");

                        // Upsert behavior (V1 G-3 line 973): Save again updates existing record without creating a second row.
                        repo2.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = id, AdapterKind = "solidworks", Status = PilAdapterStatuses.Active,
                            CreatedUtc = "2026-12-28T12:00:00.0000000Z", UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
                        }, TestTimeoutToken()).GetAwaiter().GetResult();

                        using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                        {
                            conn.Open();
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = "SELECT COUNT(*) FROM PilAdapters;";
                                Check(Convert.ToInt64(cmd.ExecuteScalar()) == 1, "Only 1 row exists after Upsert (no duplicate AdapterId row)");
                            }
                        }
                        var upserted = repo2.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult();
                        Check(upserted.Status == PilAdapterStatuses.Active && upserted.CreatedUtc == "2026-12-28T09:00:00.0000000Z", "Upsert updated Status and preserved original CreatedUtc");
                    }
                }
            });

            RunTest("SQLite CHECK constraints reject invalid AdapterKind and Status and roll back cleanly (no partial writes)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                    var repo = new SqliteAdapterRegistryRepository(mgr);

                    string id = NewLowerGuid();
                    repo.SaveAdapterAsync(new PilAdapterRecord
                    {
                        AdapterId = id, AdapterKind = "solidworks", Status = PilAdapterStatuses.Active,
                        CreatedUtc = "2026-12-28T09:00:00.0000000Z", UpdatedUtc = "2026-12-28T09:00:00.0000000Z"
                    }, TestTimeoutToken()).GetAwaiter().GetResult();

                    // Invalid AdapterKind on Save -> SqliteException CHECK constraint, existing row not modified
                    bool badKindFailed = false;
                    try
                    {
                        repo.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = id, AdapterKind = "autocad", Status = PilAdapterStatuses.Active,
                            CreatedUtc = "2026-12-28T12:00:00.0000000Z", UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
                        }, TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    catch (SqliteException ex)
                    {
                        badKindFailed = true;
                        Check(ex.SqliteErrorCode == 19, "Invalid AdapterKind raises SQLITE_CONSTRAINT (19), got " + ex.SqliteErrorCode);
                    }
                    Check(badKindFailed, "Save with AdapterKind='autocad' rejected by CHECK");
                    Check(repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult().Status == PilAdapterStatuses.Active, "Existing row still Active after failed Upsert rollback");

                    // New row with invalid AdapterKind rejected
                    bool newBadKind = false;
                    try
                    {
                        repo.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = NewLowerGuid(), AdapterKind = "solidworks2019", Status = PilAdapterStatuses.Active,
                            CreatedUtc = "2026-12-28T12:00:00.0000000Z", UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
                        }, TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    catch (SqliteException) { newBadKind = true; }
                    Check(newBadKind, "Insert of new row with wrong AdapterKind rejected by CHECK");

                    // Invalid Status via both SetStatus and Save -> rejected and rolled back
                    bool badStatusSet = false;
                    try
                    {
                        repo.SetAdapterStatusAsync(id, "Pending", TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    catch (SqliteException ex)
                    {
                        badStatusSet = true;
                        Check(ex.SqliteErrorCode == 19, "Invalid Status update raises SQLITE_CONSTRAINT (19), got " + ex.SqliteErrorCode);
                    }
                    Check(badStatusSet, "SetStatus to 'Pending' rejected by CHECK");
                    Check(repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult().Status == PilAdapterStatuses.Active, "Status unchanged after rejected invalid SetStatus (transaction rolled back)");

                    bool badStatusSave = false;
                    try
                    {
                        repo.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = id, AdapterKind = "solidworks", Status = "Suspended",
                            CreatedUtc = "2026-12-28T12:00:00.0000000Z", UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
                        }, TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    catch (SqliteException) { badStatusSave = true; }
                    Check(badStatusSave, "Save with Status='Suspended' rejected by CHECK");
                    Check(repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult().Status == PilAdapterStatuses.Active, "Row still Active after rejected invalid Status save");

                    // Null AdapterKind (NOT NULL constraint) also rejected
                    bool nullKindFailed = false;
                    try
                    {
                        repo.SaveAdapterAsync(new PilAdapterRecord { AdapterId = NewLowerGuid(), AdapterKind = null, Status = PilAdapterStatuses.Active, CreatedUtc = "t", UpdatedUtc = "t" }, TestTimeoutToken()).GetAwaiter().GetResult();
                    }
                    catch (SqliteException ex) { nullKindFailed = ex.SqliteErrorCode == 19; }
                    Check(nullKindFailed, "Null AdapterKind rejected by NOT NULL constraint");

                    // Adapter table contains ONLY the 5 allowed fields — no secret can be stored by schema or repository
                    string[] colNames = { "AdapterId", "AdapterKind", "Status", "CreatedUtc", "UpdatedUtc" };
                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT COUNT(*) FROM PilAdapters;";
                            Check(Convert.ToInt64(cmd.ExecuteScalar()) == 1, "Exactly 1 valid row remains after all rejected attempts");
                        }
                    }
                    var checkRec = repo.GetAdapterAsync(id, TestTimeoutToken()).GetAwaiter().GetResult();
                    Check(checkRec.AdapterId == id && checkRec.AdapterKind == "solidworks" && checkRec.Status == PilAdapterStatuses.Active, "Final record fields clean and intact");
                }
            });
        }

        // ======================== G-4 helpers and test-only doubles ========================

        private static string ArgValue(string[] args, string flag)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        private static async Task<int> RunBridgeStubAsync(string[] args)
        {
            string hostPipe = ArgValue(args, "--host-pipe");
            if (string.IsNullOrWhiteSpace(hostPipe) || !hostPipe.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
                return 2; // refuse non-test pipe names

            string markerPath = Environment.GetEnvironmentVariable("PIL_G4_BRIDGE_MARKER");
            if (!string.IsNullOrWhiteSpace(markerPath))
            {
                // Written immediately at startup so controller lifecycle tests learn exact child PID.
                try { File.WriteAllText(markerPath, Process.GetCurrentProcess().Id.ToString()); } catch { }
            }

            if (Environment.GetEnvironmentVariable("P4_TEST_HANG_IGNORE_STDIN") == "1")
            {
                // Test-only hang simulation: ignores stdin EOF so controller graceful-timeout -> Kill path is exercised.
                Task.Delay(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
                return 0;
            }

            using (var cts = new CancellationTokenSource())
            {
                Task stdinWatcher = Task.Run(() =>
                {
                    try { Console.In.Read(); } catch { }
                    try { cts.Cancel(); } catch { }
                });

                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline && !cts.IsCancellationRequested)
                {
                    NamedPipeClientStream client = null;
                    try
                    {
                        client = new NamedPipeClientStream(".", hostPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                        using (var connectCts = new CancellationTokenSource(400))
                        {
                            await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                        }

                        if (false) { }

                        try
                        {
                            while (!cts.IsCancellationRequested)
                            {
                                byte[] frame = await IpcFraming.ReadFrameAsync(client, cts.Token).ConfigureAwait(false);
                                if (frame == null) break; // EOF from Host
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch (IOException) { }
                        catch (ObjectDisposedException) { }
                        finally
                        {
                            try { client.Dispose(); } catch { }
                        }

                        return 0; // clean exit on pipe close or cancellation
                    }
                    catch (Exception) when (DateTime.UtcNow < deadline && !cts.IsCancellationRequested)
                    {
                        if (client != null) { try { client.Dispose(); } catch { } }
                        try { await Task.Delay(150, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return 0; }
                    }
                }

                return 0;
            }
        }

        private sealed class InMemoryAdapterSecretStore : IAdapterSecretStore
        {
            private readonly Dictionary<string, byte[]> _secrets = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            public void Put(string adapterId, byte[] secret32)
            {
                byte[] copy = new byte[secret32.Length];
                Buffer.BlockCopy(secret32, 0, copy, 0, secret32.Length);
                _secrets[adapterId] = copy;
            }

            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] val;
                if (adapterId != null && _secrets.TryGetValue(adapterId, out val))
                {
                    byte[] copy = new byte[val.Length];
                    Buffer.BlockCopy(val, 0, copy, 0, val.Length);
                    return Task.FromResult(copy);
                }
                return Task.FromResult<byte[]>(null);
            }
        }

        private sealed class InMemoryAdapterRegistry : IAdapterRegistryRepository
        {
            private readonly Dictionary<string, PilAdapterRecord> _rows = new Dictionary<string, PilAdapterRecord>(StringComparer.Ordinal);

            public int WriteCallCount; // incremented ONLY by Save/SetStatus (session must NEVER call these)
            public bool SimulateStorageFailure;

            public void SeedFixture(PilAdapterRecord rec)
            {
                _rows[rec.AdapterId] = Clone(rec);
            }

            public Task<PilAdapterRecord> GetAdapterAsync(string adapterId, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SimulateStorageFailure)
                    throw new IOException("Simulated storage unavailable for test.");
                PilAdapterRecord r;
                return Task.FromResult(adapterId != null && _rows.TryGetValue(adapterId, out r) ? Clone(r) : null);
            }

            public Task SaveAdapterAsync(PilAdapterRecord record, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref WriteCallCount);
                _rows[record.AdapterId] = Clone(record);
                return Task.CompletedTask;
            }

            public Task<bool> SetAdapterStatusAsync(string adapterId, string status, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref WriteCallCount);
                if (_rows.ContainsKey(adapterId)) { _rows[adapterId].Status = status; return Task.FromResult(true); }
                return Task.FromResult(false);
            }

            private static PilAdapterRecord Clone(PilAdapterRecord r)
            {
                return new PilAdapterRecord { AdapterId = r.AdapterId, AdapterKind = r.AdapterKind, Status = r.Status, CreatedUtc = r.CreatedUtc, UpdatedUtc = r.UpdatedUtc };
            }
        }

        // Simulated AddIn model on test transport: reacts to link loss by stopping new operation intake (Suspended),
        // cancelling local active-operation token best-effort and leaving outcome unknown (never auto-retrying).
        private sealed class SimulatedAddInNode
        {
            private CancellationTokenSource _activeOperationCts;

            public string State { get; private set; } = "Idle";
            public bool CanAcceptOperations => string.Equals(State, "Ready", StringComparison.Ordinal);
            public bool SafeCancelAttempted { get; private set; }
            public bool OutcomeUnknownPendingSync { get; private set; }

            public void OnSessionReady() { State = "Ready"; }

            public void BeginSimulatedOperation()
            {
                _activeOperationCts = new CancellationTokenSource();
            }

            public string TryAcceptNewOperation()
            {
                return CanAcceptOperations ? "Accepted" : "Denied";
            }

            public void OnHostIpcLost()
            {
                // Step 3: stop accepting new operations immediately.
                State = "Suspended";
                // Step 4: attempt safe local cancellation of active operation token.
                if (_activeOperationCts != null && !_activeOperationCts.IsCancellationRequested)
                {
                    try { _activeOperationCts.Cancel(); SafeCancelAttempted = true; } catch { SafeCancelAttempted = true; }
                }
                // Step 6: result of an interrupted operation remains unknown until later synchronization.
                OutcomeUnknownPendingSync = true;
            }
        }

        private static NamedPipeClientStream ConnectPipeClient(string pipeName, int timeoutMs = 5000)
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                client.ConnectAsync(cts.Token).GetAwaiter().GetResult();
            }
            return client;
        }

        // Per-Stream endpoint context for test client so existing helpers route post-handshake traffic through E2E protection.
        private static readonly ConditionalWeakTable<Stream, SimulatedE2EClient> ClientContexts = new ConditionalWeakTable<Stream, SimulatedE2EClient>();

        private static SimulatedE2EClient GetClientContext(Stream s)
        {
            SimulatedE2EClient found;
            if (ClientContexts.TryGetValue(s, out found)) return found;
            var created = new SimulatedE2EClient(s);
            ClientContexts.Add(s, created);
            return created;
        }

        private static void SendRawBytes(Stream stream, byte[] bytes)
        {
            using (var cts = new CancellationTokenSource(5000))
                IpcFraming.WriteFrameAsync(stream, bytes, cts.Token).GetAwaiter().GetResult();
        }

        private static byte[] ReadRawFrameOrNull(Stream stream, int timeoutMs)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    return IpcFraming.ReadFrameAsync(stream, cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("Timed out reading pipe frame after " + timeoutMs + " ms.");
                }
                catch (IOException)
                {
                    return null; // broken/closed pipe == EOF
                }
                catch (ObjectDisposedException)
                {
                    return null;
                }
            }
        }

        // Test client stream router: pre-handshake messages are PIL IpcEnvelope; after handshake ALL messages
        // go through PilProtectedFrame (MAC + sequence) via the cached SimulatedE2EClient context for that Stream.
        private static void SendPilEnvelope(Stream stream, IpcEnvelope env)
        {
            SimulatedE2EClient ctx = GetClientContext(stream);
            if (ctx.Endpoint != null
                && env.MessageType != PilMessageTypes.PilHello
                && env.MessageType != PilMessageTypes.PilAuthResponse)
            {
                ctx.SendProtectedEnvelope(env);
                return;
            }

            SendRawBytes(stream, PilMessageCodec.Encode(env));
        }

        private static IpcEnvelope ReadPilEnvelopeOrNull(Stream stream, int timeoutMs = 5000)
        {
            byte[] bytes = ReadRawFrameOrNull(stream, timeoutMs);
            if (bytes == null) return null;

            // Detect PilProtectedFrame by its top-level JSON properties (Sequence + Mac).
            bool isProtected = false;
            try
            {
                using (var doc = JsonDocument.Parse(bytes))
                {
                    isProtected = doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("Mac", out _)
                        && doc.RootElement.TryGetProperty("Sequence", out _);
                }
            }
            catch (JsonException)
            {
                return PilMessageCodec.DecodeEnvelope(bytes);
            }

            if (!isProtected)
                return PilMessageCodec.DecodeEnvelope(bytes);

            SimulatedE2EClient ctx = GetClientContext(stream);
            PilProtectedFrame pf = PilProtectedFrameCodec.Decode(bytes);
            if (ctx.Endpoint == null)
                throw new InvalidOperationException("Received protected frame before E2E keys were derived.");

            PilInboundVerificationResult vr = ctx.Endpoint.VerifyInboundFrame(pf);
            if (!vr.Accepted)
                throw new InvalidOperationException("Test client rejected inbound protected frame: " + vr.ErrorCode);

            return new IpcEnvelope
            {
                ProtocolVersion = PilProtocol.ProtocolVersion,
                MessageId = vr.MessageId,
                MessageType = vr.MessageType,
                RequestId = vr.RequestId,
                Payload = vr.Payload
            };
        }

        private static PilHelloPayload MakeHello(string adapterId, string instanceId, string bridgeInstanceId)
        {
            return new PilHelloPayload
            {
                AdapterKind = "solidworks",
                AdapterInstanceId = instanceId,
                ClientNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32(),
                AdapterId = adapterId,
                BridgeInstanceId = bridgeInstanceId,
                ClientVersion = "simulated-addin-1.0"
            };
        }

        // Simulated end-to-end client endpoint (used as AddIn endpoint role). Holds test secret in memory,
        // computes ClientProof itself and verifies ServerProof and post-handshake frame MACs.
        private sealed class SimulatedE2EClient
        {
            public readonly Stream Stream;
            public PilEndToEndEndpoint Endpoint { get; private set; }
            public string LastClientNonce { get; private set; }
            public string LastServerNonce { get; private set; }
            public string LastServerProof { get; private set; }
            public string LastHandshakeContextId { get; private set; }
            public bool LastServerProofVerified { get; private set; }

            public SimulatedE2EClient(Stream stream) { Stream = stream; }

            // Performs Host <-> AddIn handshake on the given pipe stream and returns the received PilAuthResult IpcEnvelope
            // (or PilError / null envelope when server rejects earlier). Sets Endpoint keys on Success.
            public IpcEnvelope PerformHandshake(string adapterId, string instanceId, string bridgeInstanceId, byte[] overrideClientSecret)
            {
                byte[] sharedSecret = overrideClientSecret ?? PilTestSecretFixture.GetTestSecret(adapterId);
                PilHelloPayload hello = MakeHello(adapterId, instanceId, bridgeInstanceId);
                LastClientNonce = hello.ClientNonce;
                string contextId = Guid.NewGuid().ToString("N");
                LastHandshakeContextId = contextId;

                SendRawBytes(Stream, PilMessageCodec.Encode(PilMessageCodec.Create(PilMessageTypes.PilHello, contextId, hello)));
                IpcEnvelope chEnv = ReadPlainEnvelopeOnly(5000);
                if (chEnv == null || chEnv.MessageType != PilMessageTypes.PilChallenge)
                    return chEnv;

                PilChallengePayload challenge = PilMessageCodec.GetPayload<PilChallengePayload>(chEnv);
                LastServerNonce = challenge.ServerNonce;
                LastServerProof = challenge.ServerProof;
                string expectedServerProof = PilCryptoPrimitives.ComputeServerProofBase64Url(
                    sharedSecret, adapterId, instanceId, bridgeInstanceId, hello.ClientNonce, challenge.ServerNonce, contextId);
                LastServerProofVerified = string.Equals(challenge.ServerProof, expectedServerProof, StringComparison.Ordinal);

                string proof = PilCryptoPrimitives.ComputeClientProofBase64Url(
                    sharedSecret, adapterId, instanceId, bridgeInstanceId, hello.ClientNonce, challenge.ServerNonce, contextId);

                var authResp = PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"),
                    new PilAuthResponsePayload { AdapterInstanceId = instanceId, ClientProof = proof });
                SendRawBytes(Stream, PilMessageCodec.Encode(authResp));

                IpcEnvelope authEnv = ReadPlainEnvelopeOnly(5000);
                if (authEnv != null && authEnv.MessageType == PilMessageTypes.PilAuthResult)
                {
                    var res = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                    if (res.Success)
                    {
                        byte[] h2a, a2h;
                        PilCryptoPrimitives.DeriveDirectionalSessionKeys(
                            sharedSecret,
                            PilCryptoPrimitives.DecodeNonce32(hello.ClientNonce),
                            PilCryptoPrimitives.DecodeNonce32(challenge.ServerNonce),
                            adapterId, instanceId, bridgeInstanceId, contextId,
                            out h2a, out a2h);
                        Endpoint = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);
                    }
                }

                return authEnv;
            }

            private IpcEnvelope ReadPlainEnvelopeOnly(int timeoutMs)
            {
                byte[] b = ReadRawFrameOrNull(Stream, timeoutMs);
                return b == null ? null : PilMessageCodec.DecodeEnvelope(b);
            }

            public void SendProtectedEnvelope(IpcEnvelope env)
            {
                if (Endpoint == null) throw new InvalidOperationException("No E2E endpoint keys established yet.");
                string opId = PilEndToEndEndpoint.ExtractOperationId(env.Payload);
                PilProtectedFrame frame = Endpoint.CreateProtectedFrame(env.MessageType, env.RequestId, opId, env.Payload);
                SendRawBytes(Stream, PilProtectedFrameCodec.Encode(frame));
            }

            public void SendProtectedFrameObject(PilProtectedFrame frame)
            {
                SendRawBytes(Stream, PilProtectedFrameCodec.Encode(frame));
            }

            // Reads and cryptographically verifies an inbound protected frame (MAC first, then sequence) WITHOUT auto-masking errors.
            public PilInboundVerificationResult ReadVerifiedInbound(int timeoutMs, out PilProtectedFrame receivedFrame)
            {
                byte[] bytes = ReadRawFrameOrNull(Stream, timeoutMs);
                if (bytes == null)
                {
                    receivedFrame = null;
                    return new PilInboundVerificationResult { Accepted = false, ErrorCode = "Eof" };
                }
                receivedFrame = PilProtectedFrameCodec.Decode(bytes);
                return Endpoint.VerifyInboundFrame(receivedFrame);
            }

            public void SendProtectedDto<T>(string messageType, string requestId, T dto)
            {
                string json = PilEndToEndEndpoint.SerializeInnerDto(dto);
                string opId = PilEndToEndEndpoint.ExtractOperationId(json);
                PilProtectedFrame frame = Endpoint.CreateProtectedFrame(messageType, requestId, opId, json);
                SendProtectedFrameObject(frame);
            }

            public IpcEnvelope ReadVerifiedInnerEnvelope(int timeoutMs, out string errorCode)
            {
                PilProtectedFrame frame;
                PilInboundVerificationResult vr = ReadVerifiedInbound(timeoutMs, out frame);
                errorCode = vr.ErrorCode;
                if (!vr.Accepted) return null;
                return new IpcEnvelope
                {
                    ProtocolVersion = PilProtocol.ProtocolVersion,
                    MessageId = vr.MessageId,
                    MessageType = vr.MessageType,
                    RequestId = vr.RequestId,
                    Payload = vr.Payload
                };
            }
        }

        private static IpcEnvelope RunClientHandshakeToAuthResult(
            Stream s, string adapterId, string instanceId, string bridgeInstanceId, byte[] proofSecret, out PilChallengePayload challenge, out string capturedHelloRequestId)
        {
            SimulatedE2EClient ctx = GetClientContext(s);
            IpcEnvelope result = ctx.PerformHandshake(adapterId, instanceId, bridgeInstanceId, proofSecret);
            challenge = ctx.LastServerNonce != null
                ? new PilChallengePayload { AdapterInstanceId = instanceId, ServerNonce = ctx.LastServerNonce, ServerProof = ctx.LastServerProof }
                : null;
            // Preserve full ServerNonce/ServerProof challenge for callers that need ServerProof:
            capturedHelloRequestId = ctx.LastHandshakeContextId;
            return result;
        }

        private static IpcEnvelope DoClientRegistration(Stream s, string adapterId, string instanceId, string bridgeInstanceId, int contractVersion = 1, List<string> caps = null)
        {
            var reg = new AdapterRegistrationPayload
            {
                AdapterId = adapterId,
                AdapterInstanceId = instanceId,
                AdapterKind = "solidworks",
                ContractVersion = contractVersion,
                BridgeInstanceId = bridgeInstanceId,
                Capabilities = caps ?? new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
            };
            SendPilEnvelope(s, PilMessageCodec.Create(PilMessageTypes.AdapterRegistration, Guid.NewGuid().ToString("N"), reg));
            return ReadPilEnvelopeOrNull(s, 5000);
        }

        private static List<PilPermissionRule> FoundationAllowRules()
        {
            return new List<PilPermissionRule>
            {
                new PilPermissionRule { Command = "Diagnostic.Ping", Effect = PilPermissionEffects.Allow, Scope = PilPermissionScopes.Session },
                new PilPermissionRule { Command = "Diagnostic.GetCadStatus", Effect = PilPermissionEffects.Allow, Scope = PilPermissionScopes.ActiveDocument }
            };
        }

        private static PilBridgeSessionOptions DefaultTestSessionOptions()
        {
            return new PilBridgeSessionOptions
            {
                TestOnlyMode = true,
                PreAuthTimeout = TimeSpan.FromSeconds(5),
                PermissionRules = FoundationAllowRules()
            };
        }

        // Runs an in-process PilBridgeServer on a unique SolidPilot.Test.Bridge.<guid> pipe and disposes/cancels in finally.
        private static void WithInProcessBridgeServer(
            IAdapterRegistryRepository registry,
            bool withTestSecretStore,
            Func<string, IPairingConsentProvider> consentProviderFactory,
            PilBridgeSessionOptions sessionOptions,
            PilBridgeServerOptions serverOptions,
            Action<string, List<PilBridgeSession>, PilBridgeServer> testBody)
        {
            string pipeName = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
            var sessions = new List<PilBridgeSession>();
            var sessionsLock = new object();
            IAdapterSecretStore svcSecretStore = withTestSecretStore ? new DeterministicInMemorySecretStore() : null;
            var handshake = new PilHandshakeService(svcSecretStore);
            var opts = sessionOptions ?? DefaultTestSessionOptions();
            IPairingConsentProvider consent = consentProviderFactory != null ? consentProviderFactory(pipeName) : null;

            var server = new PilBridgeServer(pipeName, (stream, ct) =>
            {
                var session = new PilBridgeSession(stream, pipeName, handshake, registry, consent, opts);
                lock (sessionsLock) sessions.Add(session);
                return session;
            }, serverOptions);

            using (var cts = new CancellationTokenSource())
            {
                Task serverTask = Task.Run(async () =>
                {
                    try { await server.RunAsync(cts.Token); } catch (OperationCanceledException) { } catch (PilIntegrationException) { }
                });

                try
                {
                    testBody(pipeName, sessions, server);
                }
                finally
                {
                    try { cts.Cancel(); } catch { }
                    Task.WhenAny(serverTask, Task.Delay(TimeSpan.FromSeconds(8))).GetAwaiter().GetResult();
                }
            }
        }

        private static List<PilBridgeSession> GetSessionsSnapshot(List<PilBridgeSession> sessions)
        {
            lock (sessions) return new List<PilBridgeSession>(sessions);
        }

        private static bool WaitUntil(Func<bool> condition, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return true;
                Task.Delay(30).GetAwaiter().GetResult();
            }
            return condition();
        }

        private static bool TryGetProcessExited(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return p.HasExited;
            }
            catch (ArgumentException)
            {
                return true; // process no longer exists
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        private static void KillProcessQuietly(Process p)
        {
            try
            {
                if (p != null && !p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch { }
        }

        // Simulated Bridge client that can serve a single Host-initiated diagnostic request (reads command from pipe and answers).
        private static void AnswerOneCadStatusOrPingOnPipe(Stream pipeStream, string resultStatus, int timeoutMs = 5000)
        {
            IpcEnvelope cmd = ReadPilEnvelopeOrNull(pipeStream, timeoutMs);
            if (cmd == null) throw new InvalidOperationException("Expected command from Host on Bridge pipe, got EOF.");

            if (cmd.MessageType == PilMessageTypes.PilGetCadStatus)
            {
                var req = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(cmd);
                SendPilEnvelope(pipeStream, PilMessageCodec.Create(PilMessageTypes.PilGetCadStatusResponse, cmd.RequestId,
                    new PilGetCadStatusResponsePayload
                    {
                        OperationId = req.OperationId,
                        Status = resultStatus ?? PilOperationStatuses.Completed,
                        ModelStateUnknown = false,
                        CompletedUtc = DateTime.UtcNow.ToString("O"),
                        ActiveDocumentTitle = "SimulatedDoc.SLDPRT",
                        ActiveDocumentKind = "part"
                    }));
            }
            else if (cmd.MessageType == PilMessageTypes.PilPing)
            {
                var req = PilMessageCodec.GetPayload<PilPingRequestPayload>(cmd);
                SendPilEnvelope(pipeStream, PilMessageCodec.Create(PilMessageTypes.PilPingResponse, cmd.RequestId,
                    new PilPingResponsePayload
                    {
                        Echo = req.Message,
                        ResponderRole = "Bridge",
                        RespondedUtc = DateTime.UtcNow.ToString("O")
                    }));
            }
        }

        private sealed class DeterministicInMemorySecretStore : IAdapterSecretStore
        {
            public Task<byte[]> GetSecretAsync(string adapterId, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] s = string.IsNullOrWhiteSpace(adapterId) ? null : PilTestSecretFixture.GetTestSecret(adapterId);
                return Task.FromResult(s);
            }
        }

        private static void TestG4CryptoAndSequenceGroup()
        {
            RunTest("CSPRNG secrets/nonces (32 bytes) and Base64URL without padding canonical encoding", () =>
            {
                byte[] s1 = PilTestSecretFixture.GenerateRandomSecret32();
                byte[] s2 = PilTestSecretFixture.GenerateRandomSecret32();
                Check(s1.Length == 32 && s2.Length == 32, "Secret is exactly 32 bytes");
                Check(!s1.SequenceEqual(s2), "Two CSPRNG secrets differ");
                Check(PilAdapterSecretTargets.BuildTargetName("12345678-1234-1234-1234-123456789abc") == "SolidPilot.Pil.Adapter.12345678-1234-1234-1234-123456789abc", "Credential target naming helper pure string format");

                string n = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                Check(n.Length == 43 && !n.Contains("=") && !n.Contains("+") && !n.Contains("/"), "32-byte Base64URL has 43 chars and no padding/std chars");
                byte[] decoded = PilCryptoPrimitives.DecodeNonce32(n);
                Check(decoded.Length == 32 && PilCryptoPrimitives.EncodeBase64Url(decoded) == n, "Base64URL round-trip exact and canonical");

                foreach (string bad in new string[] { "", null, n + "=", n + "==", "ab+c", "ab/c", "abc!", "A" })
                {
                    bool rejected = false;
                    try { PilCryptoPrimitives.DecodeBase64UrlCanonical(bad); } catch (Exception) { rejected = true; }
                    Check(rejected, "Non-canonical/invalid Base64URL rejected: " + (bad ?? "<null>"));
                }

                // 31 bytes decodes to 31 -> DecodeNonce32 must reject because nonce must be exactly 32 bytes
                string nonce31 = PilCryptoPrimitives.EncodeBase64Url(new byte[31]);
                bool shortRejected = false;
                try { PilCryptoPrimitives.DecodeNonce32(nonce31); } catch (Exception) { shortRejected = true; }
                Check(shortRejected, "31-byte Base64URL rejected as nonce");
            });

            RunTest("HMAC-SHA256 proofs are 32-byte Base64URL, bound to MessageType, purpose, IDs, nonces and protocol domain", () =>
            {
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] key = PilTestSecretFixture.GenerateRandomSecret32();

                string ctx = "ctx-" + Guid.NewGuid().ToString("N");
                string cp1 = PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, cn, sn, ctx);
                string cp2 = PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, cn, sn, ctx);
                string sp = PilCryptoPrimitives.ComputeServerProofBase64Url(key, aid, iid, bid, cn, sn, ctx);
                Check(cp1 == cp2, "HMAC proof deterministic for identical inputs");
                Check(cp1.Length == 43 && !cp1.Contains("="), "HMAC proof is 32-byte Base64URL without padding");
                Check(cp1 != sp, "ClientProof and ServerProof differ for identical nonces (role/purpose separation)");

                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, NewLowerGuid(), iid, bid, cn, sn, ctx), "Proof bound to AdapterId");
                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, NewLowerGuid(), bid, cn, sn, ctx), "Proof bound to AdapterInstanceId");
                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, NewLowerGuid(), cn, sn, ctx), "Proof bound to BridgeInstanceId");
                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn, ctx), "Proof bound to ClientNonce");
                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, cn, PilCryptoPrimitives.GenerateBase64UrlRandom32(), ctx), "Proof bound to ServerNonce");
                Check(cp1 != PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, cn, sn, "other-" + ctx), "Proof bound to handshake context ID");

                bool paddedNonceRejected = false;
                try { PilCryptoPrimitives.ComputeClientProofBase64Url(key, aid, iid, bid, cn + "=", sn, ctx); } catch (Exception) { paddedNonceRejected = true; }
                Check(paddedNonceRejected, "Padded non-canonical nonce rejected by proof builder");

                // HKDF-SHA256 directional keys: IKM = shared secret (verified!), salt = nonces hash, distinct per direction
                byte[] cn32 = PilCryptoPrimitives.DecodeNonce32(cn), sn32 = PilCryptoPrimitives.DecodeNonce32(sn);
                byte[] kH2A_1, kA2H_1, kH2A_2, kA2H_2;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(key, cn32, sn32, aid, iid, bid, ctx, out kH2A_1, out kA2H_1);
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(key, cn32, sn32, aid, iid, bid, ctx, out kH2A_2, out kA2H_2);
                Check(kH2A_1.Length == 32 && kA2H_1.Length == 32, "Both directional keys are 32 bytes");
                Check(kH2A_1.SequenceEqual(kH2A_2) && kA2H_1.SequenceEqual(kA2H_2), "Directional keys deterministic for same secret/nonces/IDs/context");
                Check(!kH2A_1.SequenceEqual(kA2H_1), "K_HostToAddIn != K_AddInToHost (keys separated by direction, never one key for both)");

                byte[] otherSecret = PilTestSecretFixture.GenerateRandomSecret32();
                byte[] kH2A_other, kA2H_other;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(otherSecret, cn32, sn32, aid, iid, bid, ctx, out kH2A_other, out kA2H_other);
                Check(!kH2A_1.SequenceEqual(kH2A_other) && !kA2H_1.SequenceEqual(kA2H_other),
                    "Shared Adapter secret (IKM) REALLY participates: changing secret changes BOTH directional keys");

                byte[] kH2A_nonceChanged, kA2H_nonceChanged;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(key, cn32, PilCryptoPrimitives.DecodeNonce32(PilCryptoPrimitives.GenerateBase64UrlRandom32()), aid, iid, bid, ctx, out kH2A_nonceChanged, out kA2H_nonceChanged);
                Check(!kH2A_1.SequenceEqual(kH2A_nonceChanged), "Fresh ServerNonce (salt/context) also separates session keys across sessions");

                byte[] kH2A_otherAdapter, kA2H_otherAdapter;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(key, cn32, sn32, NewLowerGuid(), iid, bid, ctx, out kH2A_otherAdapter, out kA2H_otherAdapter);
                Check(!kH2A_1.SequenceEqual(kH2A_otherAdapter), "HKDF key context binds AdapterId");
            });

            RunTest("Strict monotonic 64-bit sequence model: separate per direction, repeated/smaller rejected", () =>
            {
                var hostToBridge = new PilSessionSequenceGuard("HostToBridge");
                var bridgeToHost = new PilSessionSequenceGuard("BridgeToHost");

                Check(bridgeToHost.TryAcceptInbound(1), "First inbound sequence 1 accepted");
                Check(!bridgeToHost.TryAcceptInbound(1), "Repeated inbound sequence 1 rejected");
                Check(!bridgeToHost.TryAcceptInbound(0), "Zero inbound sequence rejected");
                Check(!bridgeToHost.TryAcceptInbound(-5), "Negative sequence rejected");
                Check(!bridgeToHost.TryAcceptInbound(0), "Smaller sequence rejected");
                Check(bridgeToHost.TryAcceptInbound(5), "Higher inbound sequence 5 accepted (skip ahead monotonic)");
                Check(!bridgeToHost.TryAcceptInbound(3), "Smaller sequence 3 after 5 rejected");
                Check(bridgeToHost.LastInboundSequence == 5, "Rejected sequences never mutate last accepted sequence");

                // Separate direction counters unaffected
                Check(hostToBridge.LastInboundSequence == 0, "Opposite direction inbound counter independent");
                Check(hostToBridge.TryAcceptInbound(1), "Opposite direction starts its own sequence at 1");
                Check(bridgeToHost.NextOutbound() == 1 && bridgeToHost.NextOutbound() == 2, "Outbound counter increments independently from inbound");
                Check(bridgeToHost.LastInboundSequence == 5, "Outbound counter does not affect inbound counter");
            });
        }

        private sealed class DenyConsentProvider : IPairingConsentProvider
        {
            public bool HasExplicitConsent(string adapterId, string consentMode) { return false; }
        }

        private static void TestG4PairingAndSecretBoundaryGroup()
        {
            // Updated in P-4: G-4 boundary ("no CM store class at G-4") superseded by P-4 implementation of production CM store class.
            // Security invariants retained & strengthened: ONLY the two explicitly approved store classes exist, test fixture store stays
            // internal and non-public, production CM store targets only SolidPilot.Pil.Adapter.* records (never Kimi), and tests never invoke real CM.
            RunTest("IAdapterSecretStore boundary: G-4 internal test store + P-4 production CM store only, no Kimi target and tests in-memory", () =>
            {
                var asm = typeof(IAdapterSecretStore).Assembly;
                Type[] implTypes = asm.GetTypes().Where(t => t.IsClass && !t.IsAbstract && typeof(IAdapterSecretStore).IsAssignableFrom(t)).ToArray();
                Check(implTypes.Length == 2, "Exactly 2 approved IAdapterSecretStore implementations exist (G-4 test fixture + P-4 production CM store), found " + implTypes.Length);
                Check(implTypes.Any(t => t.FullName == "SolidPilot.ApplicationHost.Integration.PilTestFixtureSecretStore" && !t.IsPublic),
                    "Internal non-public G-4 deterministic test fixture store still present");
                Type cmStore = implTypes.FirstOrDefault(t => t.FullName == "SolidPilot.ApplicationHost.Security.WindowsCredentialManagerAdapterSecretStore" && t.IsPublic);
                Check(cmStore != null && typeof(global::SolidPilot.Contracts.Security.ISecretStore32).IsAssignableFrom(cmStore),
                    "P-4 public WindowsCredentialManagerAdapterSecretStore implements write-capable store contract");
                Check(SolidPilot.ApplicationHost.Security.PilAdapterSecretTargets.BuildTargetName("00000000-0000-0000-0000-000000000001").StartsWith("SolidPilot.Pil.Adapter.", StringComparison.Ordinal),
                    "Host secret target prefix remains isolated from SolidPilot.Kimi.ApiKey");
                // Verify native CM backend P/Invoke methods exist only inside WindowsCredentialBackend (never referenced by PilBridgeSession)
                Check(!typeof(PilBridgeSession).Assembly.GetTypes().Where(t => t.FullName.Contains("Kimi")).Any(t => typeof(IAdapterSecretStore).IsAssignableFrom(t)),
                    "No adapter secret store is bound to Kimi secret");
            });

            RunTest("PilPairingService one-time 256-bit grant, 5 min TTL via injected clock, no PilAdapters write access", () =>
            {
                // Reflection: service cannot touch PilAdapters (no repository field/constructor param)
                foreach (FieldInfo f in typeof(PilPairingService).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                    Check(!typeof(IAdapterRegistryRepository).IsAssignableFrom(f.FieldType), "PilPairingService field has no registry repository access: " + f.Name);
                foreach (ConstructorInfo c in typeof(PilPairingService).GetConstructors())
                    foreach (ParameterInfo p in c.GetParameters())
                        Check(p.ParameterType != typeof(IAdapterRegistryRepository), "PilPairingService constructor takes no registry repository");
                Check(PilPairingService.PairingGrantTtlSeconds == 300, "PairingGrant TTL constant is 5 minutes = 300 s");

                string pipeName = "SolidPilot.Test.Pairing." + Guid.NewGuid().ToString("N");
                DateTimeOffset now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
                var clock = new Func<DateTimeOffset>(() => now);

                var svc = new PilPairingService(pipeName, new TestOnlyPairingConsentProvider(pipeName), clock, testMode: true);
                string adapterId = NewLowerGuid();

                // TestOnly grant lifecycle: 32-byte base64url token, single atomic redemption
                string token = svc.CreateTestOnlyGrantAsync(adapterId, CancellationToken.None).GetAwaiter().GetResult();
                Check(token.Length == 43 && !token.Contains("="), "PairingGrant is 256-bit Base64URL (43 chars, no padding)");
                bool firstOk = false;
                try { svc.RedeemAsync(token, adapterId, PilPairingConsentModes.TestOnly, CancellationToken.None).GetAwaiter().GetResult(); firstOk = true; } catch { }
                Check(firstOk, "First redemption of valid grant succeeds");

                bool secondFailed = false;
                try { svc.RedeemAsync(token, adapterId, PilPairingConsentModes.TestOnly, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (PilIntegrationException ex) { secondFailed = ex.Code == PilIntegrationErrorCodes.PairingGrantInvalid; }
                Check(secondFailed, "Second redemption of same one-time grant fails (PairingGrantInvalid)");

                // TTL 5 minutes expiry with fake clock (no sleeping!)
                string token2 = svc.CreateTestOnlyGrantAsync(adapterId, CancellationToken.None).GetAwaiter().GetResult();
                now = now.AddSeconds(PilPairingService.PairingGrantTtlSeconds - 1); // 4 min 59 s — still valid
                bool validBeforeTtl = false;
                try { svc.RedeemAsync(token2, adapterId, PilPairingConsentModes.TestOnly, CancellationToken.None).GetAwaiter().GetResult(); validBeforeTtl = true; } catch { }
                Check(validBeforeTtl, "Grant valid 1 s before 5-minute TTL");

                DateTimeOffset token3CreatedAt = now; // capture exact creation time of token3 for TTL check
                string token3 = svc.CreateTestOnlyGrantAsync(adapterId, CancellationToken.None).GetAwaiter().GetResult();
                now = token3CreatedAt.AddSeconds(PilPairingService.PairingGrantTtlSeconds); // exact TTL boundary for token3
                bool expiredFailed = false;
                try { svc.RedeemAsync(token3, adapterId, PilPairingConsentModes.TestOnly, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (PilIntegrationException ex) { expiredFailed = ex.Code == PilIntegrationErrorCodes.PairingGrantExpired; }
                Check(expiredFailed, "Grant rejected at 5-minute TTL boundary with PairingGrantExpired");

                // Wrong AdapterId cannot redeem someone else's grant
                string token4 = svc.CreateTestOnlyGrantAsync(adapterId, CancellationToken.None).GetAwaiter().GetResult();
                bool wrongAdapterFailed = false;
                try { svc.RedeemAsync(token4, NewLowerGuid(), PilPairingConsentModes.TestOnly, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (PilIntegrationException ex) { wrongAdapterFailed = ex.Code == PilIntegrationErrorCodes.PairingGrantInvalid; }
                Check(wrongAdapterFailed, "Grant presented for wrong AdapterId rejected");

                // TestOnly consent provider cannot grant UserApproved consent
                bool userApprovedDeniedByTestProvider = false;
                try { svc.RedeemAsync(token4, adapterId, PilPairingConsentModes.UserApproved, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (PilIntegrationException ex) { userApprovedDeniedByTestProvider = ex.Code == PilIntegrationErrorCodes.PairingConsentDenied; }
                Check(userApprovedDeniedByTestProvider, "TestOnly provider cannot satisfy UserApproved consent");

                // TestMode hard-confined to SolidPilot.Test.* pipes
                bool nonTestPipeRejected = false;
                try { var bad = new PilPairingService("SolidPilot.ProductionPipe", new TestOnlyPairingConsentProvider("SolidPilot.Test.X"), null, true); }
                catch (ArgumentException) { nonTestPipeRejected = true; }
                Check(nonTestPipeRejected, "PilPairingService(testMode=true) refuses non SolidPilot.Test.* pipe name");

                bool testProviderNonTestRejected = false;
                try { var p = new TestOnlyPairingConsentProvider("ProductionPipe"); } catch (ArgumentException) { testProviderNonTestRejected = true; }
                Check(testProviderNonTestRejected, "TestOnlyPairingConsentProvider refuses non-test pipe name");
            });
        }

        private static void TestG4SessionScenariosGroup()
        {
            Func<string, IPairingConsentProvider> testConsent = name => new TestOnlyPairingConsentProvider(name);

            RunTest("1. Successful handshake PilHello->PilChallenge->PilAuthResponse->PilAuthResult, Ready and policy-gated diagnostics", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = PilAdapterStatuses.Active, CreatedUtc = "t0", UpdatedUtc = "t0" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        // Before handshake: session exists in PreAuth and GetCadStatus is rejected without dispatch
                        Check(WaitUntil(() => GetSessionsSnapshot(sessions).Count == 1, 2000), "Host session created on pipe connect");

                        PilChallengePayload challenge;
                        string helloReqId;
                        IpcEnvelope authEnv = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out challenge, out helloReqId);
                        Check(authEnv != null && authEnv.MessageType == PilMessageTypes.PilAuthResult, "Received PilAuthResult after PilAuthResponse");
                        PilAuthResultPayload auth = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                        Check(auth.Success && auth.State == PilConnectionStates.Authenticated && auth.AdapterId == aid, "PilAuthResult Success=true State=Authenticated");

                        // ServerProof was already cryptographically verified by helper RunClientHandshakeToAuthResult
                        Check(!string.IsNullOrWhiteSpace(challenge.ServerProof), "ServerProof present and verified by client against shared test secret");

                        // Before registration session is Authenticated, NOT Ready: Host diagnostic command rejected without transport write
                        PilBridgeSession hostSession = server.LastSession;
                        Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Authenticated, 2000), "Host session in Authenticated state before registration");
                        PilSessionCommandResult early = hostSession.GetCadStatusAsync(true, CancellationToken.None).GetAwaiter().GetResult();
                        Check(early.Status == "Rejected" && hostSession.CommandDispatchCount == 0, "Before Ready Host GetCadStatus rejected without writing to transport (V1 criterion 2)");

                        IpcEnvelope regEnv = DoClientRegistration(client, aid, iid, bid);
                        Check(regEnv != null && regEnv.MessageType == PilMessageTypes.AdapterRegistrationResult, "Received AdapterRegistrationResult");
                        var regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regEnv);
                        Check(regRes.Accepted && regRes.State == PilConnectionStates.Ready && string.Equals(regRes.HostSessionId, hostSession.HostSessionId, StringComparison.Ordinal), "Registration accepted -> Ready with session HostSessionId");
                        Check(Guid.ParseExact(regRes.HostSessionId, "D") != Guid.Empty && regRes.HostSessionId == regRes.HostSessionId.ToLowerInvariant(), "HostSessionId canonical lowercase GUID");

                        // Host can now send Diagnostc.GetCadStatus once in Ready and receive matching Completed response
                        var diagTask = hostSession.GetCadStatusAsync(true, CancellationToken.None);
                        AnswerOneCadStatusOrPingOnPipe(client, PilOperationStatuses.Completed, 5000);
                        PilSessionCommandResult diagRes = diagTask.GetAwaiter().GetResult();
                        Check(diagRes.Status == PilOperationStatuses.Completed && hostSession.CommandDispatchCount == 1, "Ready GetCadStatus dispatched once and completed");

                        Check(registry.WriteCallCount == 0, "Session/Bridge never wrote to adapter registry (WriteCallCount == 0)");
                    }

                    Check(WaitUntil(() => server.LastSession != null && server.LastSession.IsTerminated, 3000), "Host session terminates cleanly on client close");
                    Check(server.LastSession.SessionState == PilConnectionStates.Disconnected, "Closed session state is terminal Disconnected");
                });
            });

            RunTest("2. ProtocolVersion mismatch rejected on envelope validation (no Ready)", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilHelloPayload hello = MakeHello(aid, NewLowerGuid(), NewLowerGuid());
                        var env = PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), hello);
                        env.ProtocolVersion = PilProtocol.ProtocolVersion + 99; // wrong version
                        SendPilEnvelope(client, env);

                        IpcEnvelope resp = ReadPilEnvelopeOrNull(client, 4000);
                        if (resp != null)
                        {
                            Check(resp.MessageType == PilMessageTypes.PilError, "Mismatch version answered with PilError");
                            var err = PilMessageCodec.GetPayload<PilErrorPayload>(resp);
                            Check(err.ErrorCode == PilErrorCodes.UnsupportedProtocolVersion, "PilError code UnsupportedProtocolVersion, got " + err.ErrorCode);
                        }
                        else Check(true, "Server closed pipe on version mismatch");
                        IpcEnvelope next = ReadPilEnvelopeOrNull(client, 3000);
                        Check(next == null, "Pipe closed by Host after ProtocolVersion mismatch (EOF)");
                    }
                    Check(WaitUntil(() => server.LastSession != null && server.LastSession.IsTerminated, 3000), "Mismatch session terminated");
                    Check(server.LastSession.SessionState != PilConnectionStates.Ready, "Mismatch session never Ready");
                });
            });

            RunTest("3, 4, 5. Incorrect AdapterId / AdapterInstanceId / BridgeInstanceId rejected (format and identity mismatch)", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                // 3. Non-GUID AdapterId in PilHello
                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        var badHello = MakeHello("not-a-guid", iid, bid);
                        SendPilEnvelope(client, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), badHello));
                        IpcEnvelope r = ReadPilEnvelopeOrNull(client, 4000);
                        Check(r != null && r.MessageType == PilMessageTypes.PilError, "Invalid AdapterId format -> PilError");
                        Check(WaitUntil(() => server.LastSession != null && server.LastSession.IsTerminated, 3000) && server.LastSession.SessionState != PilConnectionStates.Ready, "Invalid AdapterId session closed, not Ready");
                    }
                });

                // 4a. Non-GUID AdapterInstanceId in PilHello; 5. Non-canonical (uppercase) BridgeInstanceId in PilHello
                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(c1, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, "BAD-GUID", bid)));
                        Check(ReadPilEnvelopeOrNull(c1, 4000).MessageType == PilMessageTypes.PilError, "Non-GUID AdapterInstanceId rejected");
                    }
                    using (var c2 = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(c2, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, iid, bid.ToUpperInvariant())));
                        IpcEnvelope r2 = ReadPilEnvelopeOrNull(c2, 4000);
                        Check(r2 == null || r2.MessageType == PilMessageTypes.PilError, "Uppercase non-canonical BridgeInstanceId rejected");
                    }
                    using (var c3 = ConnectPipeClient(pipe))
                    {
                        var missingBid = MakeHello(aid, iid, bid);
                        missingBid.BridgeInstanceId = null;
                        SendPilEnvelope(c3, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), missingBid));
                        Check(ReadPilEnvelopeOrNull(c3, 4000).MessageType == PilMessageTypes.PilError, "Missing BridgeInstanceId rejected on handshake");
                    }
                });

                // 4b. AdapterInstanceId mismatch between PilHello and PilAuthResponse -> explicit AuthResult failure
                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilHelloPayload hello = MakeHello(aid, iid, bid);
                        string mismatchHelloCtx = Guid.NewGuid().ToString("N");
                        SendPilEnvelope(client, PilMessageCodec.Create(PilMessageTypes.PilHello, mismatchHelloCtx, hello));
                        var ch = PilMessageCodec.GetPayload<PilChallengePayload>(ReadPilEnvelopeOrNull(client));
                        string otherId = NewLowerGuid();
                        string proof = PilCryptoPrimitives.ComputeClientProofBase64Url(PilTestSecretFixture.GetTestSecret(aid), aid, otherId, bid, hello.ClientNonce, ch.ServerNonce, mismatchHelloCtx);
                        SendPilEnvelope(client, PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"), new PilAuthResponsePayload { AdapterInstanceId = otherId, ClientProof = proof }));
                        IpcEnvelope resEnv = ReadPilEnvelopeOrNull(client, 4000);
                        Check(resEnv != null && resEnv.MessageType == PilMessageTypes.PilAuthResult, "Mismatch AdapterInstanceId answered with PilAuthResult");
                        var res = PilMessageCodec.GetPayload<PilAuthResultPayload>(resEnv);
                        Check(!res.Success && !string.IsNullOrEmpty(res.ErrorCode) && res.State == PilConnectionStates.Disconnected, "Mismatch AdapterInstanceId -> Success=false and Disconnected");
                    }
                });

                // 3b/5b. Valid different AdapterId or BridgeInstanceId on AdapterRegistration vs handshake -> registration denied
                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string reqId;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out reqId);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Handshake auth succeeded");
                        string differentAdapterId = NewLowerGuid();
                        IpcEnvelope regRes = DoClientRegistration(client, differentAdapterId, iid, bid);
                        Check(regRes != null && regRes.MessageType == PilMessageTypes.AdapterRegistrationResult, "Denied registration returns AdapterRegistrationResult");
                        Check(!PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regRes).Accepted, "Mismatched AdapterId on registration rejected (Accepted=false)");
                        Check(WaitUntil(() => server.LastSession.IsTerminated, 3000) && server.LastSession.SessionState != PilConnectionStates.Ready, "Session never Ready on AdapterId mismatch");
                    }
                    using (var client2 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch2;
                        string rid2;
                        IpcEnvelope a2 = RunClientHandshakeToAuthResult(client2, aid, iid, bid, null, out ch2, out rid2);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a2).Success, "Second handshake for BridgeInstanceId mismatch succeeded");
                        IpcEnvelope regRes2 = DoClientRegistration(client2, aid, iid, NewLowerGuid()); // different BridgeInstanceId
                        Check(regRes2 != null && regRes2.MessageType == PilMessageTypes.AdapterRegistrationResult, "Denied registration (BridgeInstanceId mismatch) returned");
                        Check(!PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regRes2).Accepted, "Mismatched BridgeInstanceId on registration rejected (Accepted=false)");
                    }
                });
            });

            RunTest("6. Unknown MessageType and UI HostShutdownRequest on Bridge pipe rejected without affecting Host", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    string[] unknownTypes = { "Unknown.Command", IpcMessageTypes.HostShutdownRequest, IpcMessageTypes.ChatCompletionRequest };
                    foreach (string mt in unknownTypes)
                    {
                        using (var client = ConnectPipeClient(pipe))
                        {
                            var env = new IpcEnvelope { ProtocolVersion = PilProtocol.ProtocolVersion, MessageId = NewLowerGuid(), MessageType = mt, RequestId = NewLowerGuid(), Payload = "{}" };
                            SendPilEnvelope(client, env);
                            IpcEnvelope resp = ReadPilEnvelopeOrNull(client, 4000);
                            if (resp != null)
                            {
                                Check(resp.MessageType == PilMessageTypes.PilError, "Unknown/UI MessageType answered with PilError: " + mt);
                                Check(PilMessageCodec.GetPayload<PilErrorPayload>(resp).ErrorCode == PilErrorCodes.UnknownMessageType, "ErrorCode UnknownMessageType for " + mt);
                            }
                            else Check(true, "Closed directly on unknown MessageType: " + mt);
                            Check(ReadPilEnvelopeOrNull(client, 3000) == null, "Bridge pipe closed for disallowed MessageType: " + mt);
                        }
                    }

                    // Host server itself stayed alive and accepts a fresh valid session afterwards (Host NOT shut down)
                    using (var good = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(good, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "After UI HostShutdownRequest attempt on Bridge pipe, new valid client still authenticates");
                        IpcEnvelope rr = DoClientRegistration(good, aid, iid, bid);
                        Check(PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "New client reaches Ready after rejected HostShutdownRequest on Bridge pipe");
                    }
                });
            });

            RunTest("7, 8. Incorrect handshake order and wrong HMAC ClientProof rejected; replay of old handshake rejected", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    // Wrong HMAC secret -> PilAuthResult Success=false AuthFailed
                    using (var badKey = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope authEnv = RunClientHandshakeToAuthResult(badKey, aid, iid, bid, PilTestSecretFixture.GenerateRandomSecret32(), out ch, out rid);
                        Check(authEnv != null && authEnv.MessageType == PilMessageTypes.PilAuthResult, "Bad proof returns PilAuthResult");
                        var r = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                        Check(!r.Success && r.ErrorCode == PilErrorCodes.AuthFailed && r.State == PilConnectionStates.Disconnected, "Wrong secret ClientProof -> AuthFailed Disconnected");
                    }

                    // Out-of-order PilAuthResponse first -> rejected
                    using (var orderClient = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(orderClient, PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"), new PilAuthResponsePayload { AdapterInstanceId = iid, ClientProof = PilCryptoPrimitives.GenerateBase64UrlRandom32() }));
                        IpcEnvelope r = ReadPilEnvelopeOrNull(orderClient, 4000);
                        Check(r == null || r.MessageType == PilMessageTypes.PilError, "Out-of-order PilAuthResponse before PilHello rejected");
                    }

                    // Repeated PilHello after PilChallenge (handshake replay) -> rejected
                    using (var dupHello = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(dupHello, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, iid, bid)));
                        ReadPilEnvelopeOrNull(dupHello);
                        SendPilEnvelope(dupHello, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, iid, bid)));
                        IpcEnvelope r = ReadPilEnvelopeOrNull(dupHello, 4000);
                        Check(r == null || r.MessageType == PilMessageTypes.PilError, "Repeated PilHello mid-handshake rejected");
                    }

                    // Wire-level replay of captured ClientProof from previous session against NEW ServerNonce -> AuthFailed
                    IpcEnvelope replayAuth = null;
                    string savedClientNonce = null, savedServerNonce = null;
                    using (var first = ConnectPipeClient(pipe))
                    {
                        PilHelloPayload hello = MakeHello(aid, iid, bid);
                        string replayHelloCtx = Guid.NewGuid().ToString("N");
                        SendPilEnvelope(first, PilMessageCodec.Create(PilMessageTypes.PilHello, replayHelloCtx, hello));
                        savedClientNonce = hello.ClientNonce;
                        IpcEnvelope chEnv = ReadPilEnvelopeOrNull(first);
                        var ch = PilMessageCodec.GetPayload<PilChallengePayload>(chEnv);
                        savedServerNonce = ch.ServerNonce;
                        string proof = PilCryptoPrimitives.ComputeClientProofBase64Url(PilTestSecretFixture.GetTestSecret(aid), aid, iid, bid, savedClientNonce, savedServerNonce, replayHelloCtx);
                        replayAuth = PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"), new PilAuthResponsePayload { AdapterInstanceId = iid, ClientProof = proof });
                        SendPilEnvelope(first, replayAuth);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(ReadPilEnvelopeOrNull(first)).Success, "Original session authenticated");
                        // Replaying the same PilAuthResponse immediately after authentication (post-auth) -> state machine rejects
                        SendPilEnvelope(first, replayAuth);
                        IpcEnvelope afterReplay = ReadPilEnvelopeOrNull(first, 4000);
                        Check(afterReplay == null || afterReplay.MessageType == PilMessageTypes.PilError, "Immediate replay of PilAuthResponse after auth rejected");
                    }

                    Check(savedClientNonce != null && savedServerNonce != null, "First session completed before cross-connection replay test");

                    // New connection gets fresh ServerNonce; replayed old ClientProof fails HMAC binding
                    using (var attacker = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(attacker, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, iid, bid)));
                        var ch2 = PilMessageCodec.GetPayload<PilChallengePayload>(ReadPilEnvelopeOrNull(attacker));
                        Check(ch2.ServerNonce != savedServerNonce, "New handshake issued a fresh different ServerNonce");
                        SendPilEnvelope(attacker, replayAuth);
                        IpcEnvelope resEnv = ReadPilEnvelopeOrNull(attacker, 4000);
                        Check(resEnv != null && resEnv.MessageType == PilMessageTypes.PilAuthResult && !PilMessageCodec.GetPayload<PilAuthResultPayload>(resEnv).Success, "Replayed old ClientProof against fresh ServerNonce rejected");
                    }
                });
            });

            RunTest("10. Wrong direction messages from Bridge (PilGetCadStatus, PilPing, PilCancelOperation) rejected", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    // PreAuth wrong direction
                    using (var pre = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(pre, PilMessageCodec.Create(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"), new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true }));
                        IpcEnvelope r = ReadPilEnvelopeOrNull(pre, 4000);
                        Check(r == null || r.MessageType == PilMessageTypes.PilError, "PilGetCadStatus from Bridge before auth rejected (direction and PreAuth)");
                    }

                    // Ready wrong directions (PilGetCadStatus, PilPing, PilCancelOperation)
                    string[] disallowed = { PilMessageTypes.PilGetCadStatus, PilMessageTypes.PilPing, PilMessageTypes.PilCancelOperation };
                    foreach (string mt in disallowed)
                    {
                        using (var readyC = ConnectPipeClient(pipe))
                        {
                            PilChallengePayload ch;
                            string rid;
                            RunClientHandshakeToAuthResult(readyC, aid, iid, bid, null, out ch, out rid);
                            DoClientRegistration(readyC, aid, iid, bid);
                            if (mt == PilMessageTypes.PilGetCadStatus)
                                SendPilEnvelope(readyC, PilMessageCodec.Create(mt, Guid.NewGuid().ToString("N"), new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true }));
                            else if (mt == PilMessageTypes.PilPing)
                                SendPilEnvelope(readyC, PilMessageCodec.Create(mt, Guid.NewGuid().ToString("N"), new PilPingRequestPayload { Message = "from-bridge" }));
                            else
                                SendPilEnvelope(readyC, PilMessageCodec.Create(mt, Guid.NewGuid().ToString("N"), new PilCancelOperationPayload { OperationId = NewLowerGuid() }));

                            IpcEnvelope r = ReadPilEnvelopeOrNull(readyC, 4000);
                            Check(r == null || r.MessageType == PilMessageTypes.PilError, "Wrong direction " + mt + " from Bridge to Host rejected");
                            Check(WaitUntil(() => GetSessionsSnapshot(sessions).All(s => s.IsTerminated), 3000), "Session closed on wrong direction " + mt);
                        }
                    }
                });
            });

            RunTest("11, 12. EOF while awaiting message, disconnect mid-handshake and 1s PreAuth timeout recovery (V1 criterion 3)", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                var opts = DefaultTestSessionOptions();
                opts.PreAuthTimeout = TimeSpan.FromSeconds(1); // 1-second test PreAuth timeout per V1 criterion 3

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    // Clean EOF before sending anything
                    using (var c1 = ConnectPipeClient(pipe)) { }
                    // EOF mid-handshake after PilChallenge received
                    using (var c2 = ConnectPipeClient(pipe))
                    {
                        SendPilEnvelope(c2, PilMessageCodec.Create(PilMessageTypes.PilHello, Guid.NewGuid().ToString("N"), MakeHello(aid, iid, bid)));
                        ReadPilEnvelopeOrNull(c2);
                    }

                    // PreAuth idle timeout (1s): client silent -> server closes within ~2.5s
                    using (var silent = ConnectPipeClient(pipe))
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        IpcEnvelope r = ReadPilEnvelopeOrNull(silent, 4000);
                        // Either read got PilError then EOF, or EOF directly; verify pipe closed by Host
                        IpcEnvelope after = r != null ? ReadPilEnvelopeOrNull(silent, 2000) : null;
                        double elapsedSec = (double)(Stopwatch.GetTimestamp() - t0) / Stopwatch.Frequency;
                        Check(after == null, "Silent PreAuth client connection closed by Host within timeout");
                        Check(elapsedSec < 4.0, "PreAuth timeout closed connection promptly (" + Math.Round(elapsedSec, 2) + " s)");
                    }

                    // Next fresh client connects and successfully completes handshake -> server recovered
                    using (var next = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(next, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "After timeout and EOFs a new client still authenticates");
                        IpcEnvelope rr = DoClientRegistration(next, aid, iid, bid);
                        Check(PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "New client reaches Ready after PreAuth timeout recovery");
                    }
                });
            });

            RunTest("13, 14. Pipe loss during active operation -> Interrupted, no retry, new operations blocked; Simulated AddIn Suspended", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    PilSessionCommandResult result;
                    PilBridgeSession hostSession;
                    int dispatchesBefore;
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        DoClientRegistration(client, aid, iid, bid);
                        hostSession = server.LastSession;
                        Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Session Ready before active operation");

                        Task<PilSessionCommandResult> running = hostSession.GetCadStatusAsync(true, CancellationToken.None);
                        // Client receives Host command on pipe (so command IS in-flight) and then abruptly closes pipe without responding
                        IpcEnvelope sentCmd = ReadPilEnvelopeOrNull(client, 5000);
                        Check(sentCmd != null && sentCmd.MessageType == PilMessageTypes.PilGetCadStatus, "Host dispatched diagnostic command to Bridge pipe");
                        client.Close();

                        Task finished = Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult();
                        Check(ReferenceEquals(finished, running), "In-flight operation completed locally after pipe loss (no hang)");
                        result = running.GetAwaiter().GetResult();
                        dispatchesBefore = hostSession.CommandDispatchCount;
                    }

                    Check(result != null && result.Status == PilOperationStatuses.Interrupted, "In-flight operation result Status == Interrupted on IPC loss");
                    Check(hostSession.SessionState == PilConnectionStates.Disconnected && hostSession.IsTerminated, "Host session terminal Disconnected after IPC loss");
                    Check(hostSession.InterruptedOperationCount >= 1, "Session interrupted count incremented");

                    // Step 4 + retry rule: new command after IPC loss is rejected WITHOUT calling transport
                    PilSessionCommandResult afterLoss = hostSession.GetCadStatusAsync(true, CancellationToken.None).GetAwaiter().GetResult();
                    Check(afterLoss.Status == "Rejected" && hostSession.CommandDispatchCount == dispatchesBefore, "New operations after IPC loss rejected without transport send");

                    // Simulated AddIn link-loss behavior per §7
                    var simAddIn = new SimulatedAddInNode();
                    simAddIn.OnSessionReady();
                    simAddIn.BeginSimulatedOperation();
                    Check(simAddIn.CanAcceptOperations && simAddIn.TryAcceptNewOperation() == "Accepted", "Simulated AddIn accepts work while Ready");
                    simAddIn.OnHostIpcLost();
                    Check(simAddIn.State == "Suspended" && !simAddIn.CanAcceptOperations, "Simulated AddIn enters Suspended and stops accepting operations on IPC loss");
                    Check(simAddIn.TryAcceptNewOperation() == "Denied", "Simulated AddIn denies new operations after IPC loss");
                    Check(simAddIn.SafeCancelAttempted && simAddIn.OutcomeUnknownPendingSync, "Simulated AddIn attempts safe cancel and leaves outcome unknown for later sync (no retry)");
                });
            });

            RunTest("V1 criterion 5 + non-test mode: without UserApproved consent Ready forbidden even with Active registry and valid HMAC", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                var opts = DefaultTestSessionOptions();
                opts.TestOnlyMode = false; // real mode semantics (no TestOnly bypass)

                WithInProcessBridgeServer(registry, true, p => null, opts, null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "HMAC handshake itself succeeds with valid test secret store");
                        IpcEnvelope rr = DoClientRegistration(client, aid, iid, bid);
                        Check(rr != null && rr.MessageType == PilMessageTypes.AdapterRegistrationResult, "Registration denial returned as AdapterRegistrationResult");
                        var regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr);
                        Check(!regRes.Accepted && regRes.State == PilConnectionStates.Disconnected, "Non-test mode without UserApproved consent NEVER reaches Ready");
                        Check(registry.WriteCallCount == 0, "No PilAdapters record created by registration/session");
                    }
                });

                // Deny consent provider also blocks Ready even in TestOnly mode if provider returns false
                WithInProcessBridgeServer(registry, true, p => new DenyConsentProvider(), DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        IpcEnvelope rr = DoClientRegistration(client, aid, iid, bid);
                        Check(!PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "DenyConsentProvider blocks Ready even in test mode");
                    }
                });
            });

            RunTest("Capabilities outside Foundation allowlist and contract version mismatch rejected at registration", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, iid, bid, null, out ch, out rid);
                        IpcEnvelope rr = DoClientRegistration(c1, aid, iid, bid, 1, new List<string> { "Feature.Build" });
                        Check(!PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "Unexpected capability tag rejected");
                    }
                    using (var c2 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c2, aid, iid, bid, null, out ch, out rid);
                        IpcEnvelope rr = DoClientRegistration(c2, aid, iid, bid, 99, null);
                        Check(!PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "ContractVersion mismatch rejected");
                    }
                });
            });

            RunTest("Auxiliary client image-path barrier rejects mismatched process image", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                var serverOpts = new PilBridgeServerOptions { ExpectedClientImagePath = Path.Combine(Path.GetTempPath(), "definitely-not-this-client-image-xyz.exe") };
                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), serverOpts, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        IpcEnvelope r = ReadPilEnvelopeOrNull(client, 3000);
                        Check(r == null, "Pipe closed immediately for mismatched client image path");
                    }
                    Check(GetSessionsSnapshot(sessions).Count == 0, "No PilBridgeSession created for mismatched process image");
                });
            });

            RunTest("18. Reconnect after disconnect uses fresh handshake/HostSessionId, no auto-retry of interrupted operations", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    string firstHostSessionId;
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, iid, bid, null, out ch, out rid);
                        DoClientRegistration(c1, aid, iid, bid);
                        var s1 = server.LastSession;
                        WaitUntil(() => s1.SessionState == PilConnectionStates.Ready, 2000);
                        firstHostSessionId = s1.HostSessionId;

                        Task<PilSessionCommandResult> op1 = s1.GetCadStatusAsync(true, CancellationToken.None);
                        ReadPilEnvelopeOrNull(c1, 5000); // command delivered, then abrupt close without response
                        c1.Close();
                        PilSessionCommandResult r1 = op1.GetAwaiter().GetResult();
                        Check(r1.Status == PilOperationStatuses.Interrupted, "First session operation interrupted on disconnect");
                    }

                    // Reconnect with a NEW connection
                    using (var c2 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch2;
                        string rid2;
                        IpcEnvelope a2 = RunClientHandshakeToAuthResult(c2, aid, iid, bid, null, out ch2, out rid2);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a2).Success, "Reconnect handshake succeeds on fresh PreAuth -> Authenticated");
                        IpcEnvelope rr2 = DoClientRegistration(c2, aid, iid, bid);
                        var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr2);
                        Check(reg2.Accepted && reg2.HostSessionId != firstHostSessionId, "New Ready session has fresh distinct HostSessionId");

                        PilBridgeSession newHostSession = null;
                        var snap = GetSessionsSnapshot(sessions);
                        foreach (var s in snap) if (s.HostSessionId == reg2.HostSessionId) newHostSession = s;
                        Check(newHostSession != null && newHostSession.CommandDispatchCount == 0, "Reconnected session sent ZERO automatic commands");

                        // Verify no unsolicited frame arrives on c2 pipe (no auto-retry of interrupted operation)
                        bool unsolicitedFrame = false;
                        try { IpcEnvelope unsolicited = ReadPilEnvelopeOrNull(c2, 400); unsolicitedFrame = unsolicited != null; }
                        catch (TimeoutException) { unsolicitedFrame = false; }
                        Check(!unsolicitedFrame, "No automatic replay frame sent to reconnected Bridge");
                        Check(newHostSession.CommandDispatchCount == 0, "CommandDispatchCount remains 0 on reconnect until explicit new command");

                        // Explicit NEW command from Host works normally with a fresh OperationId and is answered once
                        var newOp = newHostSession.GetCadStatusAsync(true, CancellationToken.None);
                        AnswerOneCadStatusOrPingOnPipe(c2, PilOperationStatuses.Completed, 5000);
                        var res = newOp.GetAwaiter().GetResult();
                        Check(res.Status == PilOperationStatuses.Completed && newHostSession.CommandDispatchCount == 1, "Explicit new operation after reconnect runs once and completes");
                    }
                });
            });
        }

        private static void TestG4SqliteTrustFailClosedGroup()
        {
            RunTest("15, 16, 17 with REAL SqliteAdapterRegistryRepository on isolated temp DBs: missing, Revoked and broken SQLite all forbid Ready", () =>
            {
                // 16. Adapter ABSENT from empty PilAdapters table in isolated temp DB -> Ready forbidden, table remains empty
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                    var repo = new SqliteAdapterRegistryRepository(mgr);
                    string aid = NewLowerGuid();

                    WithInProcessBridgeServer(repo, true, name => new TestOnlyPairingConsentProvider(name), DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                    {
                        using (var client = ConnectPipeClient(pipe))
                        {
                            PilChallengePayload ch;
                            string rid;
                            IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                            Check(a != null && a.MessageType == PilMessageTypes.PilAuthResult && !PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success,
                                "Adapter absent -> handshake auth rejected before Authenticated/Ready (Fail-Closed)");
                            Check(ReadPilEnvelopeOrNull(client, 3000) == null, "Bridge pipe closed for unregistered adapter");
                        }
                    });

                    using (var conn = new SqliteConnection("Data Source=" + temp.DatabasePath))
                    {
                        conn.Open();
                        Check(ScalarLong(conn, "SELECT COUNT(*) FROM PilAdapters;") == 0, "Session never created an adapter registration row in SQLite");
                    }
                }

                // 17. Adapter REVOKED in real PilAdapters table -> Ready forbidden AND Revoked never restored to Active
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                    var repo = new SqliteAdapterRegistryRepository(mgr);
                    string aid = NewLowerGuid();
                    repo.SaveAdapterAsync(new PilAdapterRecord
                    {
                        AdapterId = aid, AdapterKind = "solidworks", Status = PilAdapterStatuses.Revoked,
                        CreatedUtc = "2026-12-28T10:00:00.0000000Z", UpdatedUtc = "2026-12-28T10:05:00.0000000Z"
                    }, TestTimeoutToken()).GetAwaiter().GetResult();
                    SqliteConnection.ClearAllPools();

                    WithInProcessBridgeServer(repo, true, name => new TestOnlyPairingConsentProvider(name), DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                    {
                        using (var client = ConnectPipeClient(pipe))
                        {
                            PilChallengePayload ch;
                            string rid;
                            IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                            Check(a != null && a.MessageType == PilMessageTypes.PilAuthResult && !PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success,
                                "Revoked adapter rejected at handshake -> never Ready");
                        }
                    });

                    var after = repo.GetAdapterAsync(aid, TestTimeoutToken()).GetAwaiter().GetResult();
                    Check(after != null && after.Status == PilAdapterStatuses.Revoked, "Revoked status NOT restored to Active by session/Upsert");
                }

                // 15. SQLite UNAVAILABLE / corrupted temp DB file -> Ready forbidden with StorageUnavailable (no in-memory fallback)
                using (var temp = new G3TempDb())
                {
                    var mgr = new SqliteConnectionManager(temp.DatabasePath);
                    new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
                    var repo = new SqliteAdapterRegistryRepository(mgr);
                    string aid = NewLowerGuid();
                    repo.SaveAdapterAsync(new PilAdapterRecord
                    {
                        AdapterId = aid, AdapterKind = "solidworks", Status = PilAdapterStatuses.Active,
                        CreatedUtc = "2026-12-28T10:00:00.0000000Z", UpdatedUtc = "2026-12-28T10:00:00.0000000Z"
                    }, TestTimeoutToken()).GetAwaiter().GetResult();
                    SqliteConnection.ClearAllPools();

                    // Corrupt the TEMP DB file header so SQLite fails with "file is not a database" on read
                    var junk = new byte[512];
                    for (int i = 0; i < junk.Length; i++) junk[i] = 0x41;
                    System.Text.Encoding.ASCII.GetBytes("NOTSQLITE-CORRUPT-HEADER-").CopyTo(junk, 0);
                    File.WriteAllBytes(temp.DatabasePath, junk);

                    WithInProcessBridgeServer(repo, true, name => new TestOnlyPairingConsentProvider(name), DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                    {
                        using (var client = ConnectPipeClient(pipe))
                        {
                            PilChallengePayload ch;
                            string rid;
                            IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                            Check(a != null && a.MessageType == PilMessageTypes.PilAuthResult, "Broken SQLite answered with controlled PilAuthResult, not crash");
                            var ar = PilMessageCodec.GetPayload<PilAuthResultPayload>(a);
                            Check(!ar.Success && ar.ErrorCode == PilErrorCodes.StorageUnavailable,
                                "SQLite unavailable -> StorageUnavailable (Fail-Closed, no temporary memory permissions), got " + ar.ErrorCode);
                            Check(ReadPilEnvelopeOrNull(client, 3000) == null, "Pipe closed after StorageUnavailable");
                        }
                    });
                }

                // In-memory registry storage failure also Fail-Closed (never falls back to previously seen Active status)
                var simReg = new InMemoryAdapterRegistry();
                string activeThenLost = NewLowerGuid();
                simReg.SeedFixture(new PilAdapterRecord { AdapterId = activeThenLost, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                // Verify Get fails when SimulateStorageFailure = true and policy path surfaces StorageUnavailable on command after Ready
                WithInProcessBridgeServer(simReg, true, name => new TestOnlyPairingConsentProvider(name), DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(client, activeThenLost, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                        DoClientRegistration(client, activeThenLost, sessions[0].AdapterInstanceId, sessions[0].BridgeInstanceId);
                        var hostSession = server.LastSession;
                        Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Reached Ready while fixture Active");

                        simReg.SimulateStorageFailure = true; // storage becomes unavailable mid-session
                        var r = hostSession.GetCadStatusAsync(true, CancellationToken.None).GetAwaiter().GetResult();
                        Check(r.Status == "Failed" && r.ErrorCode == PilErrorCodes.StorageUnavailable && hostSession.CommandDispatchCount == 0,
                            "Mid-session SQLite/storage failure blocks new command with StorageUnavailable and ZERO transport sends");
                    }
                });
            });
        }

        // ======================== Child ApplicationHost process tests (V1 criteria 1, 4, 6 and prompt §9) ========================

        private static string LocateHostExe()
        {
            string dir = Path.GetDirectoryName(typeof(SchemaMigrator).Assembly.Location);
            string besideDll = Path.Combine(dir, "SolidPilot.ApplicationHost.exe");
            if (File.Exists(besideDll)) return Path.GetFullPath(besideDll);

            string fallback = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "..", "..", "..",
                "src", "SolidPilot.ApplicationHost", "bin", "Release", "net10.0", "SolidPilot.ApplicationHost.exe"));
            if (File.Exists(fallback)) return fallback;
            throw new InvalidOperationException("Cannot locate built SolidPilot.ApplicationHost.exe for child process test.");
        }

        private static Process StartIsolatedChildHost(string uiPipe, string bridgePipe, string addinPipe, string tempDbPath, string bridgeExePath, string markerPath)
        {
            string hostExe = LocateHostExe();
            string args = "--pipe \"" + uiPipe + "\" --bridge-pipe \"" + bridgePipe + "\" --addin-pipe \"" + addinPipe + "\"";
            if (!string.IsNullOrWhiteSpace(bridgeExePath))
                args += " --bridge-exe \"" + bridgeExePath + "\"";

            var psi = new ProcessStartInfo(hostExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            psi.Environment["SOLIDPILOT_DB_PATH"] = tempDbPath; // child-only override to fresh temp DB, never user DB
            if (!string.IsNullOrWhiteSpace(markerPath))
                psi.Environment["PIL_G4_BRIDGE_MARKER"] = markerPath;

            return Process.Start(psi);
        }

        private static NamedPipeClientStream ConnectUiPipeWithRetry(string pipeName, int timeoutSec = 25)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            Exception lastErr = null;
            while (DateTime.UtcNow < deadline)
            {
                var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    using (var cts = new CancellationTokenSource(500))
                    {
                        c.ConnectAsync(cts.Token).GetAwaiter().GetResult();
                    }
                    return c;
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is OperationCanceledException)
                {
                    lastErr = ex;
                    try { c.Dispose(); } catch { }
                    Task.Delay(200).GetAwaiter().GetResult();
                }
            }
            throw new TimeoutException("Could not connect to isolated child Host UI pipe in time: " + (lastErr != null ? lastErr.Message : ""));
        }

        private static PingResponsePayload UiPing(NamedPipeClientStream uiPipe, string message)
        {
            string reqId = Guid.NewGuid().ToString("N");
            byte[] bytes = IpcMessageCodec.Encode(IpcMessageCodec.Create(IpcMessageTypes.PingRequest, reqId, new PingRequestPayload { Message = message }));
            using (var cts = new CancellationTokenSource(8000))
                IpcFraming.WriteFrameAsync(uiPipe, bytes, cts.Token).GetAwaiter().GetResult();

            using (var cts = new CancellationTokenSource(8000))
            {
                byte[] respBytes = IpcFraming.ReadFrameAsync(uiPipe, cts.Token).GetAwaiter().GetResult();
                var env = IpcMessageCodec.DecodeEnvelope(respBytes);
                return IpcMessageCodec.GetPayload<PingResponsePayload>(env);
            }
        }

        private static HostShutdownResponsePayload UiShutdown(NamedPipeClientStream uiPipe)
        {
            string reqId = Guid.NewGuid().ToString("N");
            byte[] bytes = IpcMessageCodec.Encode(IpcMessageCodec.Create(IpcMessageTypes.HostShutdownRequest, reqId, new HostShutdownRequestPayload { Reason = "g4-isolated-test" }));
            using (var cts = new CancellationTokenSource(8000))
                IpcFraming.WriteFrameAsync(uiPipe, bytes, cts.Token).GetAwaiter().GetResult();

            using (var cts = new CancellationTokenSource(10000))
            {
                byte[] respBytes = IpcFraming.ReadFrameAsync(uiPipe, cts.Token).GetAwaiter().GetResult();
                var env = IpcMessageCodec.DecodeEnvelope(respBytes);
                return IpcMessageCodec.GetPayload<HostShutdownResponsePayload>(env);
            }
        }

        private static void SeedAdapterInTempDb(string dbPath, string adapterId, string status)
        {
            var mgr = new SqliteConnectionManager(dbPath);
            new DatabaseInitializer(mgr, new SchemaMigrator()).InitializeAsync(TestTimeoutToken()).GetAwaiter().GetResult();
            var repo = new SqliteAdapterRegistryRepository(mgr);
            repo.SaveAdapterAsync(new PilAdapterRecord
            {
                AdapterId = adapterId,
                AdapterKind = "solidworks",
                Status = status,
                CreatedUtc = "2026-12-28T12:00:00.0000000Z",
                UpdatedUtc = "2026-12-28T12:00:00.0000000Z"
            }, TestTimeoutToken()).GetAwaiter().GetResult();
            SqliteConnection.ClearAllPools();
        }

        private static void TestG4ChildHostProcessGroup()
        {
            RunTest("Child Host without --bridge-exe: isolated UI pipe Ping, Bridge pipe Ready, UI-pipe independence, UI shutdown code 0", () =>
            {
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active); // fixture row only in temp DB
                    SqliteConnection.ClearAllPools();

                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bridgePipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                    string addinPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string marker = Path.Combine(temp.DirectoryPath, "bridge-should-not-exist.pid");
                    string envBefore = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");

                    Process host = null;
                    try
                    {
                        host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, null, marker);

                        using (var ui = ConnectUiPipeWithRetry(uiPipe, 25))
                        {
                            Check(UiPing(ui, "g4-ui-ping-before").Echo == "g4-ui-ping-before", "UI pipe Ping works on isolated temp-DB Host");

                            // Scripted Bridge client acts as Bridge pipe client (per V1 line 995)
                            using (var bridge = ConnectPipeClient(bridgePipe, 10000))
                            {
                                string iid = NewLowerGuid(), bid = NewLowerGuid();
                                PilChallengePayload ch;
                                string rid;
                                IpcEnvelope a = RunClientHandshakeToAuthResult(bridge, aid, iid, bid, null, out ch, out rid);
                                Check(a != null && a.MessageType == PilMessageTypes.PilAuthResult && PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Child Host test handshake Authenticated over Named Pipe");
                                IpcEnvelope rr = DoClientRegistration(bridge, aid, iid, bid);
                                Check(rr != null && PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted, "Child Host Bridge session reached Ready (temp SQLite Active)");

                                // V1 criterion 1: while Bridge session is active in Ready, UI pipe still answers Ping
                                Check(UiPing(ui, "g4-ui-concurrent-with-bridge").Echo == "g4-ui-concurrent-with-bridge", "UI pipe Ping works concurrently with active Ready Bridge session");

                                // AC-01 FIRST (while Bridge pipe is still healthy): close and reconnect UI pipe,
                                // prove Host and Bridge session survive; then negative HostShutdownRequest on Bridge pipe.
                                ui.Close();
                                using (var ui2 = ConnectUiPipeWithRetry(uiPipe, 10))
                                {
                                    Check(UiPing(ui2, "g4-ui-reconnected").Echo == "g4-ui-reconnected", "UI pipe reconnects while Bridge session alive");

                                    SendPilEnvelope(bridge, PilMessageCodec.Create(PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"),
                                        new AdapterConnectionStatePayload
                                        {
                                            AdapterId = aid,
                                            AdapterInstanceId = iid,
                                            HostLinkState = PilConnectionStates.Ready,
                                            AddInLinkState = PilConnectionStates.Ready,
                                            OverallState = PilConnectionStates.Ready,
                                            TimestampUtc = DateTime.UtcNow.ToString("O")
                                        }));
                                    bool bridgeClosedEarly = false;
                                    try { IpcEnvelope probe = ReadPilEnvelopeOrNull(bridge, 400); bridgeClosedEarly = probe == null; }
                                    catch (TimeoutException) { bridgeClosedEarly = false; } // no unsolicited close = link alive
                                    Check(!bridgeClosedEarly && !host.HasExited, "Bridge session remains connected after UI pipe disconnect/reconnect (AC-01 independence)");

                                    // Negative (at the end, since this is expected to close THIS Bridge session):
                                    // UI HostShutdownRequest on Bridge pipe -> rejected, Host keeps running and UI pipe stays alive.
                                    var fakeShutdown = new IpcEnvelope
                                    {
                                        ProtocolVersion = PilProtocol.ProtocolVersion,
                                        MessageId = NewLowerGuid(),
                                        MessageType = IpcMessageTypes.HostShutdownRequest,
                                        RequestId = NewLowerGuid(),
                                        Payload = "{}"
                                    };
                                    SendPilEnvelope(bridge, fakeShutdown);
                                    IpcEnvelope err = ReadPilEnvelopeOrNull(bridge, 4000);
                                    Check(err == null || err.MessageType == PilMessageTypes.PilError, "HostShutdownRequest on Bridge pipe rejected with PilError or close");
                                    Check(!host.HasExited, "Host process did NOT shut down from HostShutdownRequest on Bridge pipe");
                                    Check(UiPing(ui2, "g4-ui-still-alive").Echo == "g4-ui-still-alive", "UI pipe continues responding after HostShutdownRequest on Bridge pipe");

                                    // Clean shutdown via UI pipe HostShutdownRequest on ui2 -> response + Host exit 0
                                    var sh = UiShutdown(ui2);
                                    Check(sh.Accepted == true, "UI HostShutdownResponse Accepted=true");
                                }
                            }
                        }

                        bool hostExited = host.WaitForExit(10000);
                        Check(hostExited && host.ExitCode == 0, "Child Host exited cleanly with exit code 0 within 10s after UI shutdown (actual exit: " + (host.HasExited ? host.ExitCode.ToString() : "still running") + ")");
                        Check(!File.Exists(marker), "Without --bridge-exe NO child Bridge process was started (V1 criterion 4)");
                    }
                    finally
                    {
                        KillProcessQuietly(host);
                        Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", envBefore);
                        SqliteConnection.ClearAllPools();
                    }
                }
            });

            RunTest("Child Host WITH --bridge-exe: L-Bridge-A starts exactly one child PID and stops it cleanly on shutdown (5-10s)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    SqliteConnection.ClearAllPools();
                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bridgePipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                    string addinPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string marker = Path.Combine(temp.DirectoryPath, "bridge-child.pid");
                    string runnerExe = Process.GetCurrentProcess().MainModule.FileName;
                    string envBefore = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");

                    Process host = null;
                    int bridgeChildPid = 0;
                    try
                    {
                        host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, runnerExe, marker);

                        bool markerAppeared = WaitUntil(() => File.Exists(marker), 20000);
                        Check(markerAppeared, "Child Bridge process started by Host and wrote its PID marker");
                        if (markerAppeared)
                        {
                            bridgeChildPid = int.Parse(File.ReadAllText(marker).Trim());
                            Check(bridgeChildPid > 0 && bridgeChildPid != host.Id && bridgeChildPid != Process.GetCurrentProcess().Id, "Distinct child Bridge PID owned by Host (PID=" + bridgeChildPid + ")");
                            Check(!TryGetProcessExited(bridgeChildPid), "Child Bridge process is running before shutdown");
                        }

                        // Without connecting script client, send UI HostShutdownRequest and verify both processes terminate within 5-10s
                        using (var ui = ConnectUiPipeWithRetry(uiPipe, 20))
                        {
                            Check(UiPing(ui, "l-bridge-a-ready").Echo == "l-bridge-a-ready", "UI pipe works with child Bridge running");
                            long t0 = Stopwatch.GetTimestamp();
                            var sh = UiShutdown(ui);
                            Check(sh.Accepted, "Shutdown accepted");

                            bool hostExited = host.WaitForExit(10000);
                            double hostSec = (double)(Stopwatch.GetTimestamp() - t0) / Stopwatch.Frequency;
                            Check(hostExited && host.ExitCode == 0, "Host exited with code 0 after stopping Bridge (" + Math.Round(hostSec, 2) + " s)");

                            bool bridgeExited = true;
                            if (bridgeChildPid > 0)
                                bridgeExited = WaitUntil(() => TryGetProcessExited(bridgeChildPid), 8000);
                            Check(bridgeExited, "Child Bridge process terminated on Host shutdown and did NOT outlive Host");
                        }
                    }
                    finally
                    {
                        KillProcessQuietly(host);
                        // If Bridge stub ever outlived due to a failed assertion, terminate ONLY the recorded test-spawned stub PID.
                        if (bridgeChildPid > 0 && !TryGetProcessExited(bridgeChildPid))
                        {
                            try
                            {
                                using (var bp = Process.GetProcessById(bridgeChildPid))
                                {
                                    if (!bp.HasExited && bp.ProcessName.IndexOf("Pil.G1.Contracts.Tests", StringComparison.OrdinalIgnoreCase) >= 0)
                                        bp.Kill();
                                }
                            }
                            catch { }
                        }
                        Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", envBefore);
                        SqliteConnection.ClearAllPools();
                    }
                }
            });

            RunTest("Non-test Bridge pipe name never activates TestOnly secret store in child Host (security boundary)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();

                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bridgePipe = "SolidPilot.NonTest.G4." + Guid.NewGuid().ToString("N"); // NOT SolidPilot.Test.* prefix
                    string addinPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string envBefore = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");

                    Process host = null;
                    try
                    {
                        host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, null, null);
                        using (var ui = ConnectUiPipeWithRetry(uiPipe, 20))
                        using (var b = ConnectPipeClient(bridgePipe, 10000))
                        {
                            // Attempt to use the public test fixture formula on a non-test pipe name -> server has NO test secret store!
                            PilHelloPayload hello = MakeHello(aid, NewLowerGuid(), NewLowerGuid());
                            string nonTestCtx = Guid.NewGuid().ToString("N");
                            SendPilEnvelope(b, PilMessageCodec.Create(PilMessageTypes.PilHello, nonTestCtx, hello));
                            IpcEnvelope chEnv = ReadPilEnvelopeOrNull(b, 5000);
                            Check(chEnv == null || chEnv.MessageType == PilMessageTypes.PilChallenge, "Non-test pipe answered with challenge (or rejected)");
                            if (chEnv != null && chEnv.MessageType == PilMessageTypes.PilChallenge)
                            {
                                var ch = PilMessageCodec.GetPayload<PilChallengePayload>(chEnv);
                                string proof = PilCryptoPrimitives.ComputeClientProofBase64Url(PilTestSecretFixture.GetTestSecret(aid), aid, hello.AdapterInstanceId, hello.BridgeInstanceId, hello.ClientNonce, ch.ServerNonce, nonTestCtx);
                                SendPilEnvelope(b, PilMessageCodec.Create(PilMessageTypes.PilAuthResponse, Guid.NewGuid().ToString("N"), new PilAuthResponsePayload { AdapterInstanceId = hello.AdapterInstanceId, ClientProof = proof }));
                                IpcEnvelope r = ReadPilEnvelopeOrNull(b, 5000);
                                Check(r != null && r.MessageType == PilMessageTypes.PilAuthResult && !PilMessageCodec.GetPayload<PilAuthResultPayload>(r).Success,
                                    "Test fixture HMAC key NEVER accepted on non-test pipe name -> AuthFailed");
                            }

                            var sh = UiShutdown(ui);
                            Check(sh.Accepted && host.WaitForExit(10000) && host.ExitCode == 0, "Non-test pipe Host still shuts down cleanly with code 0");
                        }
                    }
                    finally
                    {
                        KillProcessQuietly(host);
                        Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", envBefore);
                        SqliteConnection.ClearAllPools();
                    }
                }
            });
        }

        // Pure opaque Bridge relay across two Named Pipes: Host-facing pipe client <-> AddIn-facing pipe server.
        // Constructor receives ONLY pipe names. Contains NO secret, NO key, NO endpoint, and never parses frame payloads.
        private sealed class OpaqueBridgePipeProxy : IDisposable
        {
            private readonly string _hostPipeName;
            private readonly string _addInPipeName;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private NamedPipeClientStream _hostLeg;
            private NamedPipeServerStream _addInLeg;
            private readonly List<Task> _pumps = new List<Task>();

            // Test-only adversarial hooks (null by default = byte-for-byte unchanged forwarding). Bridge itself holds no keys.
            public Func<byte[], byte[]> AdversarialMutateAddInToHost;
            public Func<byte[], byte[]> AdversarialMutateHostToAddIn;
            public int FramesRelayedAddInToHost { get; private set; }
            public int FramesRelayedHostToAddIn { get; private set; }

            public OpaqueBridgePipeProxy(string hostPipeName, string addInPipeName)
            {
                if (!hostPipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal)
                    || !addInPipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
                    throw new ArgumentException("Opaque test Bridge proxy allowed only on SolidPilot.Test.* pipes.");
                _hostPipeName = hostPipeName;
                _addInPipeName = addInPipeName;
            }

            public async Task OpenPipesAsync(CancellationToken cancellationToken)
            {
                _hostLeg = new NamedPipeClientStream(".", _hostPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                using (var connectCts = new CancellationTokenSource(8000))
                    await _hostLeg.ConnectAsync(connectCts.Token).ConfigureAwait(false);

                _addInLeg = new NamedPipeServerStream(_addInPipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await _addInLeg.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                _pumps.Add(PumpRawFramesAsync(_addInLeg, _hostLeg, true));
                _pumps.Add(PumpRawFramesAsync(_hostLeg, _addInLeg, false));
            }

            private async Task PumpRawFramesAsync(Stream src, Stream dst, bool fromAddIn)
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        byte[] frame = await IpcFraming.ReadFrameAsync(src, _cts.Token).ConfigureAwait(false);
                        if (frame == null) break;

                        if (fromAddIn)
                        {
                            if (AdversarialMutateAddInToHost != null) frame = AdversarialMutateAddInToHost(frame);
                            FramesRelayedAddInToHost++;
                        }
                        else
                        {
                            if (AdversarialMutateHostToAddIn != null) frame = AdversarialMutateHostToAddIn(frame);
                            FramesRelayedHostToAddIn++;
                        }

                        if (frame == null || frame.Length == 0) continue; // drop only if attack hook explicitly drops frame
                        await IpcFraming.WriteFrameAsync(dst, frame, _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }

            public void CutBothLinks()
            {
                try { _hostLeg.Dispose(); } catch { }
                try { _addInLeg.Dispose(); } catch { }
            }

            public void Dispose()
            {
                try { _cts.Cancel(); } catch { }
                CutBothLinks();
                try { Task.WhenAny(Task.WhenAll(_pumps), Task.Delay(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult(); } catch { }
                try { _cts.Dispose(); } catch { }
            }
        }

        private sealed class E2EChainContext : IDisposable
        {
            public string HostPipeName;
            public string AddInPipeName;
            public string AdapterId;
            public string InstanceId;
            public string BridgeInstanceId;
            public byte[] SharedSecret;
            public InMemoryAdapterRegistry Registry;
            public PilBridgeServer HostServer;
            public CancellationTokenSource HostCts;
            public Task HostServerTask;
            public OpaqueBridgePipeProxy Bridge;
            public NamedPipeClientStream AddInStream;
            public SimulatedE2EClient AddIn;

            public static E2EChainContext Open(byte[] explicitSecret = null, string status = "Active")
            {
                var ctx = new E2EChainContext
                {
                    HostPipeName = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N"),
                    AddInPipeName = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N"),
                    AdapterId = NewLowerGuid(),
                    InstanceId = NewLowerGuid(),
                    BridgeInstanceId = NewLowerGuid(),
                    SharedSecret = explicitSecret ?? PilTestSecretFixture.GenerateRandomSecret32(),
                    Registry = new InMemoryAdapterRegistry(),
                    HostCts = new CancellationTokenSource()
                };
                ctx.Registry.SeedFixture(new PilAdapterRecord
                {
                    AdapterId = ctx.AdapterId, AdapterKind = "solidworks", Status = status, CreatedUtc = "t", UpdatedUtc = "t"
                });

                var store = new InMemoryAdapterSecretStore();
                store.Put(ctx.AdapterId, ctx.SharedSecret);
                var handshake = new PilHandshakeService(store);
                var consent = new TestOnlyPairingConsentProvider(ctx.HostPipeName);
                var sessionOpts = new PilBridgeSessionOptions
                {
                    TestOnlyMode = true,
                    PreAuthTimeout = TimeSpan.FromSeconds(5),
                    PermissionRules = FoundationAllowRules()
                };

                ctx.HostServer = new PilBridgeServer(ctx.HostPipeName, (stream, ct) => new PilBridgeSession(
                    stream, ctx.HostPipeName, handshake, ctx.Registry, consent, sessionOpts));

                ctx.HostServerTask = Task.Run(async () =>
                {
                    try { await ctx.HostServer.RunAsync(ctx.HostCts.Token); } catch (OperationCanceledException) { }
                });

                ctx.Bridge = new OpaqueBridgePipeProxy(ctx.HostPipeName, ctx.AddInPipeName);
                // Bridge opens host-side pipe and listens for AddIn client on AddIn pipe concurrently.
                Task bridgeOpen = Task.Run(async () =>
                {
                    await ctx.Bridge.OpenPipesAsync(ctx.HostCts.Token);
                });

                // AddIn endpoint client connects to Bridge's AddIn pipe
                ctx.AddInStream = ConnectPipeClient(ctx.AddInPipeName, 8000);
                Task finishedBridgeOpen = Task.WhenAny(bridgeOpen, Task.Delay(TimeSpan.FromSeconds(12))).GetAwaiter().GetResult();
                if (!ReferenceEquals(finishedBridgeOpen, bridgeOpen)) throw new TimeoutException("Opaque Bridge proxy did not connect pipes within timeout.");
                bridgeOpen.GetAwaiter().GetResult();
                ctx.AddIn = new SimulatedE2EClient(ctx.AddInStream);
                return ctx;
            }

            public IpcEnvelope Handshake()
            {
                return AddIn.PerformHandshake(AdapterId, InstanceId, BridgeInstanceId, SharedSecret);
            }

            public AdapterRegistrationResultPayload RegisterReady()
            {
                AddIn.SendProtectedDto(PilMessageTypes.AdapterRegistration, Guid.NewGuid().ToString("N"),
                    new AdapterRegistrationPayload
                    {
                        AdapterId = AdapterId,
                        AdapterInstanceId = InstanceId,
                        AdapterKind = "solidworks",
                        ContractVersion = PilProtocol.ProtocolVersion,
                        BridgeInstanceId = BridgeInstanceId,
                        Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
                    });
                string err;
                IpcEnvelope resp = AddIn.ReadVerifiedInnerEnvelope(5000, out err);
                return resp != null ? PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(resp) : null;
            }

            public void Dispose()
            {
                try { AddInStream.Close(); } catch { }
                try { Bridge.Dispose(); } catch { }
                try { HostCts.Cancel(); } catch { }
                try { Task.WhenAny(HostServerTask, Task.Delay(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult(); } catch { }
                try { HostCts.Dispose(); } catch { }
            }
        }

        private static object GetPrivateField(object obj, string name)
        {
            return obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(obj);
        }

        private static void SetPrivateField(object obj, string name, object value)
        {
            obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(obj, value);
        }

        private static PilProtectedFrame MakeSignedFrame(byte[] key, string direction, long seq, string msgType, string requestId, string operationId, string payloadJson)
        {
            var f = new PilProtectedFrame
            {
                Version = PilProtectedFrameCodec.EnvelopeFormatVersion,
                Direction = direction,
                Sequence = seq,
                MessageType = msgType,
                MessageId = Guid.NewGuid().ToString("D"),
                RequestId = requestId,
                OperationId = operationId,
                Payload = payloadJson
            };
            f.Mac = PilProtectedFrameCodec.ComputeMacBase64Url(key, f);
            return f;
        }

        private static void DerivePairForTest(out byte[] h2a, out byte[] a2h, byte[] secret, string cnB64, string snB64, string aid, string iid, string bridgeId = null, string contextId = null)
        {
            PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, PilCryptoPrimitives.DecodeNonce32(cnB64), PilCryptoPrimitives.DecodeNonce32(snB64), aid, iid,
                bridgeId ?? "11111111-1111-1111-1111-111111111111", contextId ?? "default-test-context-id", out h2a, out a2h);
        }

        private static void TestG4EndToEndSecurityGroup()
        {
            // 1 & 3. Full E2E handshake and two-way protected working messages through real opaque Bridge proxy across 2 Named Pipes.
            RunTest("1, 3. E2E handshake over opaque Bridge on two Named Pipes + authenticated Host<->AddIn working frames both ways", () =>
            {
                using (var chain = E2EChainContext.Open())
                {
                    IpcEnvelope authEnv = chain.Handshake();
                    Check(authEnv != null && authEnv.MessageType == PilMessageTypes.PilAuthResult, "Received PilAuthResult through opaque Bridge");
                    var auth = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                    Check(auth.Success && auth.State == PilConnectionStates.Authenticated, "Handshake succeeds with correct shared CSPRNG secret (relayed via Bridge)");
                    Check(chain.AddIn.LastServerProofVerified && chain.AddIn.Endpoint != null, "AddIn verified ServerProof and derived E2E directional keys locally");

                    var reg = chain.RegisterReady();
                    Check(reg != null && reg.Accepted && reg.State == PilConnectionStates.Ready, "Post-handshake AdapterRegistration protected and Ready reached");

                    // Host -> AddIn protected command. Note: protected AdapterRegistrationResult already consumed Host outbound seq=1.
                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Host session Ready");
                    Check(chain.AddIn.Endpoint.LastReceivedSequence == 1, "AdapterRegistrationResult arrived protected at sequence 1");
                    var t1 = hostSession.GetCadStatusAsync(true, CancellationToken.None);
                    string e1;
                    IpcEnvelope innerCmd1 = chain.AddIn.ReadVerifiedInnerEnvelope(5000, out e1);
                    Check(innerCmd1 != null && innerCmd1.MessageType == PilMessageTypes.PilGetCadStatus && chain.AddIn.Endpoint.LastReceivedSequence == 2,
                        "Host->AddIn command MAC verified, sequence = 2 (monotonic after registration result seq=1)");

                    // AddIn -> Host protected response verified on Host
                    var req1 = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(innerCmd1);
                    chain.AddIn.SendProtectedDto(PilMessageTypes.PilGetCadStatusResponse, innerCmd1.RequestId, new PilGetCadStatusResponsePayload
                    {
                        OperationId = req1.OperationId, Status = PilOperationStatuses.Completed, ModelStateUnknown = false, CompletedUtc = DateTime.UtcNow.ToString("O")
                    });
                    var r1 = t1.GetAwaiter().GetResult();
                    Check(r1.Status == PilOperationStatuses.Completed, "AddIn->Host protected response MAC+sequence verified by Host and completed operation");

                    // Second outbound command from Host -> sequence 3 (after reg result seq=1 and command seq=2)
                    var t2 = hostSession.PingBridgeAsync("ping-e2e-2", CancellationToken.None);
                    IpcEnvelope innerCmd2 = chain.AddIn.ReadVerifiedInnerEnvelope(5000, out e1);
                    Check(innerCmd2 != null && innerCmd2.MessageType == PilMessageTypes.PilPing && chain.AddIn.Endpoint.LastReceivedSequence == 3, "Host->AddIn next message sequence = 3 (monotonic)");
                    chain.AddIn.SendProtectedDto(PilMessageTypes.PilPingResponse, innerCmd2.RequestId, new PilPingResponsePayload
                    {
                        Echo = "ping-e2e-2", ResponderRole = "AddIn", RespondedUtc = DateTime.UtcNow.ToString("O")
                    });
                    Check(t2.GetAwaiter().GetResult().Status == PilOperationStatuses.Completed, "Second AddIn->Host response verified and completed");

                    Check(chain.Bridge.FramesRelayedHostToAddIn >= 4 && chain.Bridge.FramesRelayedAddInToHost >= 3, "Opaque Bridge relayed protected frames between Host and AddIn pipes without parsing them");
                    Check(chain.Registry.WriteCallCount == 0, "Bridge/session never wrote trust registry");
                }
            });

            // 2. Wrong secret handshake rejected end-to-end; Bridge has no key to "fix" it.
            RunTest("2. Handshake fails when AddIn uses wrong shared secret (Bridge cannot repair)", () =>
            {
                using (var chain = E2EChainContext.Open())
                {
                    byte[] wrongClientSecret = PilTestSecretFixture.GenerateRandomSecret32();
                    IpcEnvelope authEnv = chain.AddIn.PerformHandshake(chain.AdapterId, chain.InstanceId, chain.BridgeInstanceId, wrongClientSecret);
                    Check(authEnv != null && authEnv.MessageType == PilMessageTypes.PilAuthResult, "Wrong secret answered with PilAuthResult");
                    var r = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                    Check(!r.Success && r.ErrorCode == PilErrorCodes.AuthFailed, "Wrong secret ClientProof rejected with AuthFailed");
                    Check(chain.AddIn.Endpoint == null, "No session keys derived on failed handshake");
                }
            });

            // 4. Directional key independence and cross-direction reflection rejection.
            RunTest("4. Directional keys independent: frame signed with K_HostToAddIn cannot pass as AddIn->Host", () =>
            {
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32();
                byte[] h2a, a2h;
                DerivePairForTest(out h2a, out a2h, secret, cn, sn, NewLowerGuid(), NewLowerGuid());
                Check(!h2a.SequenceEqual(a2h), "HKDF produces distinct directional keys");

                var hostEp = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                var addInEp = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);

                // Host-signed outbound frame -> AddIn verifies (accepts); Host itself receiving it as inbound from AddIn must FAIL MAC.
                PilProtectedFrame hostFrame = hostEp.CreateProtectedFrame(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"), NewLowerGuid(), "{\"OperationId\":\"" + NewLowerGuid() + "\",\"IncludeActiveDocument\":true}");
                Check(addInEp.VerifyInboundFrame(hostFrame).Accepted, "AddIn accepts Host->AddIn frame signed with K_HostToAddIn");

                PilEndToEndEndpoint freshHostReceiver = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                PilInboundVerificationResult reflected = freshHostReceiver.VerifyInboundFrame(hostFrame);
                Check(!reflected.Accepted && reflected.ErrorCode == PilErrorCodes.AuthFailed && freshHostReceiver.LastReceivedSequence == 0,
                    "Host-signed frame rejected on Host inbound (wrong directional key/direction), counter untouched");

                // AddIn-signed frame accepted by fresh Host receive side (fresh key pair, empty counters)
                PilProtectedFrame addInFrame = addInEp.CreateProtectedFrame(PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"), null, "{}");
                Check(freshHostReceiver.VerifyInboundFrame(addInFrame).Accepted, "AddIn->Host signed with K_AddInToHost accepted by Host receive key");
            });

            // 5, 6, 10. Tampering payload/headers and bad MAC do NOT change counter and are rejected (Bridge tamper hooks too).
            RunTest("5, 6, 10. MAC rejects any payload/header tampering and wrong MAC without advancing sequence counter", () =>
            {
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32();
                string aid = NewLowerGuid(), iid = NewLowerGuid();
                byte[] h2a, a2h;
                DerivePairForTest(out h2a, out a2h, secret, cn, sn, aid, iid);

                string reqId = Guid.NewGuid().ToString("N");
                string opId = NewLowerGuid();
                string payload = "{\"Status\":\"ok\",\"Nested\":\"a\\\"b\"}";

                PilProtectedFrame baseline = MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 3, PilMessageTypes.AdapterConnectionState, reqId, opId, payload);

                Func<PilProtectedFrame, PilProtectedFrame>[] tampers =
                {
                    f => { f.Payload = f.Payload + " "; return f; },
                    f => { f.Payload = "{\"Status\":\"evil\"}"; return f; },
                    f => { f.MessageType = PilMessageTypes.PilError; return f; },             // type change
                    f => { f.MessageId = Guid.NewGuid().ToString("D"); return f; },           // message id change
                    f => { f.RequestId = Guid.NewGuid().ToString("N"); return f; },           // request id change
                    f => { f.OperationId = NewLowerGuid(); return f; },                       // operation id change
                    f => { f.OperationId = null; return f; },                                 // null vs non-null change
                    f => { f.Direction = PilEndToEndDirections.HostToAddIn; return f; },      // direction flip (MAC breaks under wrong key)
                    f => { f.Sequence = f.Sequence + 1; return f; },                         // sequence tamper (must also fail MAC!)
                    f => { f.Mac = PilCryptoPrimitives.EncodeBase64Url(PilTestSecretFixture.GenerateRandomSecret32()); return f; } // invalid MAC random 32B
                };

                foreach (var tamper in tampers)
                {
                    var receiver = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                    // Advance baseline receiver to sequence 2 with good frames 1 and 2 first
                    Check(receiver.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 1, PilMessageTypes.AdapterConnectionState, reqId, null, payload)).Accepted, "Baseline seq1 accepted");
                    Check(receiver.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 2, PilMessageTypes.AdapterConnectionState, reqId, null, payload)).Accepted, "Baseline seq2 accepted");

                    // Clone baseline and tamper
                    byte[] cloneBytes = PilProtectedFrameCodec.Encode(baseline);
                    PilProtectedFrame tampered = tamper(PilProtectedFrameCodec.Decode(cloneBytes));
                    PilInboundVerificationResult bad = receiver.VerifyInboundFrame(tampered);
                    Check(!bad.Accepted && bad.ErrorCode == PilErrorCodes.AuthFailed, "Tampered field rejected by MAC (AuthFailed) — counter not touched");
                    Check(receiver.LastReceivedSequence == 2, "LastReceivedSequence remains 2 after bad MAC");

                    // Crucial proof counter was NOT consumed: legitimate sequence 3 with GOOD MAC is still accepted!
                    PilProtectedFrame valid3 = MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 3, PilMessageTypes.AdapterConnectionState, reqId, opId, payload);
                    Check(receiver.VerifyInboundFrame(valid3).Accepted && receiver.LastReceivedSequence == 3, "Valid sequence 3 accepted after rejected bad-MAC sequence 3 (counter was never incremented)");
                }

                // Bridge-level tamper on real chain: malicious relay modifies Payload of AddIn->Host protected frame in transit -> Host rejects with AuthFailed and terminates session.
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    chain.Bridge.AdversarialMutateAddInToHost = rawBytes =>
                    {
                        var f = PilProtectedFrameCodec.Decode(rawBytes);
                        f.MessageType = PilMessageTypes.PilError; // tamper authenticated header in transit at Bridge
                        return PilProtectedFrameCodec.Encode(f);   // MAC is now invalid
                    };
                    // AddIn sends a normal signed protected frame; Bridge mutates it on the fly
                    chain.AddIn.SendProtectedDto(PilMessageTypes.PilLinkEvent, Guid.NewGuid().ToString("N"),
                        new PilLinkEventPayload { EventKind = "LinkClosing", WhichLink = "HostBridge", TimestampUtc = DateTime.UtcNow.ToString("O") });

                    bool hostTerminated = WaitUntil(() => chain.HostServer.LastSession != null && chain.HostServer.LastSession.IsTerminated, 5000);
                    Check(hostTerminated, "Host session terminated after Bridge tampered with protected message");
                    Check(chain.HostServer.LastSession.LastErrorCode == PilErrorCodes.AuthFailed && chain.HostServer.LastSession.SessionState == PilConnectionStates.Disconnected
                        && chain.HostServer.LastSession.LastDispatchedMessageType != PilMessageTypes.PilError,
                        "Host rejected tampered frame with AuthFailed (no dispatch, session Disconnected)");
                }

                // Reverse direction Bridge tamper Host -> AddIn: AddIn endpoint rejects tampered RequestId by MAC without counter advance.
                Task<PilSessionCommandResult> hostCmdTask;
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    long seqBefore = chain.AddIn.Endpoint.LastReceivedSequence; // == 1 from registration result
                    chain.Bridge.AdversarialMutateHostToAddIn = rawBytes =>
                    {
                        var f = PilProtectedFrameCodec.Decode(rawBytes);
                        f.RequestId = Guid.NewGuid().ToString("N"); // tamper header field in transit
                        return PilProtectedFrameCodec.Encode(f);
                    };
                    hostCmdTask = chain.HostServer.LastSession.PingBridgeAsync("tampered-ping", CancellationToken.None);
                    PilProtectedFrame frame;
                    var vr = chain.AddIn.ReadVerifiedInbound(5000, out frame);
                    Check(!vr.Accepted && vr.ErrorCode == PilErrorCodes.AuthFailed, "Bridge-tampered Host->AddIn frame rejected at AddIn with MAC failure (AuthFailed)");
                    Check(chain.AddIn.Endpoint.LastReceivedSequence == seqBefore, "AddIn sequence counter unchanged after Bridge-tampered Host->AddIn frame");
                }
                Task finishedTamperTask = Task.WhenAny(hostCmdTask, Task.Delay(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
                Check(ReferenceEquals(finishedTamperTask, hostCmdTask) && hostCmdTask.Result.Status == PilOperationStatuses.Interrupted,
                    "In-flight tampered operation terminated as Interrupted after link close without retry");
            });

            // 7, 8, 9. Replay (repeated sequence) and smaller sequence rejected even with VALID MAC; skips allowed; counters independent.
            RunTest("7, 8, 9. Valid-MAC repeated or smaller sequence rejected before dispatch; skips allowed; counters independent", () =>
            {
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32();
                byte[] h2a, a2h;
                DerivePairForTest(out h2a, out a2h, secret, cn, sn, NewLowerGuid(), NewLowerGuid());

                var hostRecv = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                string req = Guid.NewGuid().ToString("N");
                string body = "{\"k\":1}";

                // seq 1 accepted
                var s1 = MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 1, PilMessageTypes.AdapterConnectionState, req, null, body);
                Check(hostRecv.VerifyInboundFrame(s1).Accepted, "seq 1 accepted");

                // REPLAY exact same frame (same sequence 1, VALID MAC) -> rejected, counter stays 1
                var replayRes = hostRecv.VerifyInboundFrame(s1);
                Check(!replayRes.Accepted && replayRes.ErrorCode == PilIntegrationErrorCodes.StaleSequence, "Repeated sequence 1 with valid MAC rejected with StaleSequence");
                Check(hostRecv.LastReceivedSequence == 1, "Counter unchanged after replay attempt");

                // Skips allowed (not contiguous requirement): jump from 1 to 7 -> accepted!
                Check(hostRecv.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 7, PilMessageTypes.AdapterConnectionState, req, null, body)).Accepted, "Non-contiguous jump sequence 1 -> 7 accepted (no contiguous requirement)");

                // Smaller sequence 4 (< 7) with VALID recomputed MAC -> rejected by sequence guard, counter stays 7
                var smallerRes = hostRecv.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 4, PilMessageTypes.AdapterConnectionState, req, null, body));
                Check(!smallerRes.Accepted && smallerRes.ErrorCode == PilIntegrationErrorCodes.StaleSequence && hostRecv.LastReceivedSequence == 7,
                    "Smaller sequence 4 after 7 rejected with StaleSequence even with valid MAC");

                // Independent counters in opposite direction: fresh pair of endpoints exchange asymmetric traffic
                var hostEp = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                var addInEp = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);
                string f1 = PilEndToEndEndpoint.SerializeInnerDto(new PilPingRequestPayload { Message = "h1" });
                // Host sends 1 frame, AddIn verifies and sends 2 frames of its own -> AddIn outbound sequence independent of Host's
                PilProtectedFrame hOut1 = hostEp.CreateProtectedFrame(PilMessageTypes.PilPing, req, null, f1);
                Check(hOut1.Sequence == 1 && addInEp.VerifyInboundFrame(hOut1).Accepted, "Host outbound #1 seq=1 verified on AddIn");
                PilProtectedFrame aOut1 = addInEp.CreateProtectedFrame(PilMessageTypes.PilPingResponse, req, null, "{\"Echo\":\"1\",\"ResponderRole\":\"AddIn\",\"RespondedUtc\":\"t\"}");
                PilProtectedFrame aOut2 = addInEp.CreateProtectedFrame(PilMessageTypes.PilPingResponse, req, null, "{\"Echo\":\"2\",\"ResponderRole\":\"AddIn\",\"RespondedUtc\":\"t\"}");
                Check(aOut1.Sequence == 1 && aOut2.Sequence == 2, "AddIn outbound counter starts at 1 and is independent of received Host sequence");
                Check(hostEp.VerifyInboundFrame(aOut1).Accepted && hostEp.VerifyInboundFrame(aOut2).Accepted, "Host verifies two AddIn->Host sequences 1,2 in order");

                // Real session path: replay signed frame on live session closes session with StaleSequence before any dispatch side effect.
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    byte[] sessionAddInKey, dummyH2a;
                    DerivePairForTest(out dummyH2a, out sessionAddInKey, chain.SharedSecret, chain.AddIn.LastClientNonce, chain.AddIn.LastServerNonce, chain.AdapterId, chain.InstanceId, chain.BridgeInstanceId, chain.AddIn.LastHandshakeContextId);

                    // Build a protected inner AdapterConnectionState frame with seq = current AddIn outbound + 5 (valid MAC via helper using derived key + exact outer fields)
                    long nextSeq = chain.AddIn.Endpoint.LastSentSequence + 5; // gap forward allowed
                    string json = "{\"AdapterId\":\"" + chain.AdapterId + "\",\"AdapterInstanceId\":\"" + chain.InstanceId + "\",\"HostLinkState\":\"Ready\",\"AddInLinkState\":\"Ready\",\"OverallState\":\"Ready\",\"TimestampUtc\":\"" + DateTime.UtcNow.ToString("O") + "\"}";
                    var f = MakeSignedFrame(sessionAddInKey, PilEndToEndDirections.AddInToHost, nextSeq, PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"), null, json);
                    chain.AddIn.SendProtectedFrameObject(f);
                    Check(WaitUntil(() => chain.HostServer.LastSession != null && chain.HostServer.LastSession.LastDispatchedMessageType == PilMessageTypes.AdapterConnectionState, 3000),
                        "Valid higher sequence frame dispatched after MAC+sequence passed");

                    // Deliver a lower sequence signed frame (nextSeq - 1) with valid MAC through Bridge -> Host session closes with StaleSequence
                    long lowerSeq = nextSeq - 1;
                    var fLower = MakeSignedFrame(sessionAddInKey, PilEndToEndDirections.AddInToHost, lowerSeq, PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"), null, json);
                    chain.AddIn.SendProtectedFrameObject(fLower);
                    Check(WaitUntil(() => chain.HostServer.LastSession.IsTerminated, 5000), "Host session terminated on replay/lower sequence frame from pipe");
                    Check(chain.HostServer.LastSession.LastErrorCode == PilIntegrationErrorCodes.StaleSequence && chain.HostServer.LastSession.SessionState == PilConnectionStates.Disconnected,
                        "Host session LastErrorCode == StaleSequence and terminal Disconnected");
                }
            });

            // 11. Sequence counter overflow/exhaustion -> session terminates with refusal, overflow never happens.
            RunTest("11. Sequence overflow / exhaustion refuses further messages and terminates session", () =>
            {
                // Guard unit behavior at strict boundary: last ordinary sequence is long.MaxValue - 1, boundary MaxValue never emitted/accepted
                var g = new PilSessionSequenceGuard("Outbound");
                SetPrivateField(g, "_nextOutboundSequence", long.MaxValue - 2);
                long sLast;
                Check(g.TryNextOutbound(out sLast) && sLast == long.MaxValue - 1 && sLast == PilSessionSequenceGuard.MaxNormalSequence, "Last normal sequence long.MaxValue-1 emitted once");
                long sOver;
                Check(!g.TryNextOutbound(out sOver) && sOver == 0 && g.IsOutboundExhausted && sLast != long.MaxValue, "Boundary long.MaxValue NEVER emitted: TryNextOutbound refuses without overflow");

                var gIn = new PilSessionSequenceGuard("Inbound");
                Check(gIn.TryAcceptInbound(long.MaxValue - 1), "Last normal inbound sequence long.MaxValue-1 accepted");
                var gInBoundary = new PilSessionSequenceGuard("InboundBoundary");
                Check(!gInBoundary.TryAcceptInbound(long.MaxValue) && gInBoundary.IsInboundExhausted && gInBoundary.LastInboundSequence == 0,
                    "Boundary inbound long.MaxValue REFUSED immediately as exhaustion (not applied as normal sequence)");
                Check(!gIn.TryAcceptInbound(long.MaxValue) && gIn.IsInboundExhausted, "Inbound guard refuses boundary long.MaxValue after MaxValue-1 and marks exhausted");

                // Real session outbound exhaustion via endpoint internal send guard seeded at long.MaxValue: next command terminates session with refusal.
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Session Ready before exhaustion seed");

                    // Reflect private endpoint _endToEnd -> _sendGuard -> set _nextOutboundSequence = long.MaxValue (at limit)
                    object e2e = GetPrivateField(hostSession, "_endToEnd");
                    object sendGuard = GetPrivateField(e2e, "_sendGuard");
                    SetPrivateField(sendGuard, "_nextOutboundSequence", long.MaxValue);

                    int dispatchBefore = hostSession.CommandDispatchCount;
                    PilSessionCommandResult res = hostSession.GetCadStatusAsync(true, CancellationToken.None).GetAwaiter().GetResult();
                    Check(res.ErrorCode == PilIntegrationErrorCodes.SequenceExhausted, "Command refused with SequenceExhausted on counter limit");
                    Check(hostSession.CommandDispatchCount == dispatchBefore, "No command frame dispatched on overflow refusal");
                    Check(hostSession.SessionState == PilConnectionStates.Disconnected && hostSession.LastErrorCode == PilIntegrationErrorCodes.SequenceExhausted, "Session terminated with refusal state Disconnected and LastErrorCode SequenceExhausted");
                }
            });

            // 12. Bridge cannot obtain secret or keys (structural + behavioral) and cannot forge frames.
            RunTest("12. Bridge component receives only pipe names, has no secret/key fields and cannot forge protected messages", () =>
            {
                Type bridgeType = typeof(OpaqueBridgePipeProxy);
                foreach (ConstructorInfo ctor in bridgeType.GetConstructors())
                    foreach (ParameterInfo p in ctor.GetParameters())
                        Check(p.ParameterType == typeof(string), "Bridge ctor parameter is pipe name string only (no secrets/keys passed): " + p.Name);

                foreach (FieldInfo f in bridgeType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    Check(f.FieldType != typeof(byte[]) && f.FieldType != typeof(byte[][]), "Bridge has no byte[] secret/key field: " + f.Name);
                    Check(f.FieldType != typeof(IAdapterSecretStore) && f.FieldType != typeof(PilEndToEndEndpoint) && f.FieldType != typeof(PilDirectionalKeyPair),
                        "Bridge has no secret store, endpoint or key pair reference: " + f.Name);
                }

                // PilProtectedFrame wire fields contain only MAC tag, never a key field
                foreach (PropertyInfo p in typeof(PilProtectedFrame).GetProperties())
                    Check(p.Name.IndexOf("Key", StringComparison.OrdinalIgnoreCase) < 0 && p.Name.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) < 0, "Wire frame exposes no key/secret property: " + p.Name);

                // Behavioral: Bridge injects a forged frame (random MAC) from its pipe position -> AddIn rejects via MAC check, counter unchanged
                byte[] h2a, a2h;
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                DerivePairForTest(out h2a, out a2h, PilTestSecretFixture.GenerateRandomSecret32(), cn, sn, NewLowerGuid(), NewLowerGuid());
                var addInVerifier = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);
                var forged = MakeSignedFrame(a2h, PilEndToEndDirections.HostToAddIn, 1, PilMessageTypes.PilPing, Guid.NewGuid().ToString("N"), null, "{\"Message\":\"forged-by-bridge\"}");
                forged.Mac = PilCryptoPrimitives.EncodeBase64Url(new byte[32]); // garbage MAC
                var res = addInVerifier.VerifyInboundFrame(forged);
                Check(!res.Accepted && addInVerifier.LastReceivedSequence == 0, "Forged frame from Bridge with invalid MAC rejected and sequence stays 0");
            });

            // 13, 14. UI IPC unchanged (contract codec intact) and link cut mid-E2E session terminates session cleanly with Interrupted.
            RunTest("13, 14. UI IPC codec unchanged; Bridge link cut during protected in-flight message -> Interrupted and clean closure", () =>
            {
                // UI IPC contract round-trip unaffected (Contracts serialization untouched)
                var uiEnv = IpcMessageCodec.Create(IpcMessageTypes.PingRequest, Guid.NewGuid().ToString("N"), new PingRequestPayload { Message = "ui-ipc-check" });
                var uiDecoded = IpcMessageCodec.GetPayload<PingRequestPayload>(IpcMessageCodec.DecodeEnvelope(IpcMessageCodec.Encode(uiEnv)));
                Check(uiDecoded.Message == "ui-ipc-check" && uiEnv.ProtocolVersion == IpcDefaults.ProtocolVersion, "UI IpcMessageCodec PingRequest round-trip unaffected");

                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "E2E session Ready");

                    var pendingTask = hostSession.GetCadStatusAsync(true, CancellationToken.None);
                    // Read command at AddIn side (verified protected frame) but DO NOT answer — cut Bridge link
                    string err;
                    IpcEnvelope gotCmd = chain.AddIn.ReadVerifiedInnerEnvelope(5000, out err);
                    Check(gotCmd != null && gotCmd.MessageType == PilMessageTypes.PilGetCadStatus, "Protected command reached AddIn through Bridge");

                    chain.Bridge.CutBothLinks(); // simulate physical link failure between Host and AddIn (Bridge dies)

                    Task finished = Task.WhenAny(pendingTask, Task.Delay(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult();
                    Check(ReferenceEquals(finished, pendingTask), "In-flight Host operation completes promptly after Bridge link cut (no hang)");
                    var outcome = pendingTask.GetAwaiter().GetResult();
                    Check(outcome.Status == PilOperationStatuses.Interrupted, "In-flight E2E operation interrupted on link cut (no retry)");
                    Check(WaitUntil(() => hostSession.IsTerminated && hostSession.SessionState == PilConnectionStates.Disconnected, 3000), "Host session terminal Disconnected after Bridge link cut");

                    // AddIn side also observes link loss (pipe EOF/broken) when reading further frames
                    bool addInSawClose = false;
                    try
                    {
                        string e2;
                        IpcEnvelope after = chain.AddIn.ReadVerifiedInnerEnvelope(3000, out e2);
                        addInSawClose = after == null || e2 == "Eof";
                    }
                    catch (Exception) { addInSawClose = true; }
                    Check(addInSawClose, "AddIn side detects link closure after Bridge cut");
                }

                // Fresh session with SAME shared secret derives DIFFERENT keys because nonces are fresh (no cross-session key reuse)
                string cn1 = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn1 = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string cn2 = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn2 = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32(), h1, a1, h2, a2;
                DerivePairForTest(out h1, out a1, secret, cn1, sn1, NewLowerGuid(), NewLowerGuid());
                DerivePairForTest(out h2, out a2, secret, cn2, sn2, NewLowerGuid(), NewLowerGuid());
                Check(!h1.SequenceEqual(h2) && !a1.SequenceEqual(a2), "New session nonces produce fresh independent directional keys under same Adapter secret");
            });
        }

        private static void TestG4FinalCryptoBoundaryGroup()
        {
            RunTest("HKDF: identical keys derived independently on Host and AddIn live session (BridgeInstanceId + handshakeContextId bound)", () =>
            {
                using (var chain = E2EChainContext.Open())
                {
                    IpcEnvelope a = chain.Handshake();
                    Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Handshake succeeded over opaque Bridge");

                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Authenticated, 2000), "Host session Authenticated and derived keys");

                    // Host-derived keys from live session endpoint (via private reflection for test verification)
                    object hostEndpoint = GetPrivateField(hostSession, "_endToEnd");
                    byte[] hostSendKey = (byte[])GetPrivateField(hostEndpoint, "_sendKey");
                    byte[] hostReceiveKey = (byte[])GetPrivateField(hostEndpoint, "_receiveKey");

                    // Expected AddIn-derived keys computed from AddIn's own observed handshake values
                    byte[] expectedH2A, expectedA2H;
                    DerivePairForTest(out expectedH2A, out expectedA2H, chain.SharedSecret, chain.AddIn.LastClientNonce, chain.AddIn.LastServerNonce,
                        chain.AdapterId, chain.InstanceId, chain.BridgeInstanceId, chain.AddIn.LastHandshakeContextId);

                    byte[] addInSendKey = (byte[])GetPrivateField(chain.AddIn.Endpoint, "_sendKey");
                    byte[] addInReceiveKey = (byte[])GetPrivateField(chain.AddIn.Endpoint, "_receiveKey");

                    Check(hostSendKey.SequenceEqual(expectedH2A) && hostReceiveKey.SequenceEqual(expectedA2H),
                        "Host live session derived exact K_HostToAddIn and K_AddInToHost with BridgeInstanceId and handshakeContextId");
                    Check(hostSendKey.SequenceEqual(addInReceiveKey) && hostReceiveKey.SequenceEqual(addInSendKey),
                        "Host send key == AddIn receive key AND Host receive key == AddIn send key (identical derivation on both endpoints)");

                    Check(string.Equals(chain.AddIn.LastHandshakeContextId, (string)GetPrivateField(hostSession, "_handshakeContextId"), StringComparison.Ordinal),
                        "handshakeContextId matches on Host and AddIn (PilHello RequestId)");

                    var reg = chain.RegisterReady();
                    Check(reg != null && reg.Accepted, "Protected registration works end-to-end with derived context-bound keys");
                }
            });

            RunTest("HKDF: keys change when BridgeInstanceId or handshakeContextId changes; invalid context rejected; IKM stays shared secret", () =>
            {
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32();
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                byte[] cn32 = PilCryptoPrimitives.DecodeNonce32(cn), sn32 = PilCryptoPrimitives.DecodeNonce32(sn);
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid(), ctx = Guid.NewGuid().ToString("N");

                byte[] h2aBase, a2hBase;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn32, sn32, aid, iid, bid, ctx, out h2aBase, out a2hBase);

                // Change ONLY BridgeInstanceId -> both directional keys differ
                byte[] h2aDiffBridge, a2hDiffBridge;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn32, sn32, aid, iid, NewLowerGuid(), ctx, out h2aDiffBridge, out a2hDiffBridge);
                Check(!h2aBase.SequenceEqual(h2aDiffBridge) && !a2hBase.SequenceEqual(a2hDiffBridge), "Changing BridgeInstanceId changes BOTH K_HostToAddIn and K_AddInToHost");

                // Change ONLY handshakeContextId -> both directional keys differ
                byte[] h2aDiffCtx, a2hDiffCtx;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn32, sn32, aid, iid, bid, Guid.NewGuid().ToString("N"), out h2aDiffCtx, out a2hDiffCtx);
                Check(!h2aBase.SequenceEqual(h2aDiffCtx) && !a2hBase.SequenceEqual(a2hDiffCtx), "Changing handshakeContextId changes BOTH K_HostToAddIn and K_AddInToHost");

                // IKM still shared secret: changing secret changes keys even with identical BridgeInstanceId/context/nonces
                byte[] h2aDiffSecret, a2hDiffSecret;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(PilTestSecretFixture.GenerateRandomSecret32(), cn32, sn32, aid, iid, bid, ctx, out h2aDiffSecret, out a2hDiffSecret);
                Check(!h2aBase.SequenceEqual(h2aDiffSecret) && !a2hBase.SequenceEqual(a2hDiffSecret), "Adapter secret remains HKDF IKM (secret change still changes keys)");

                // Direction labels still distinct
                Check(!h2aBase.SequenceEqual(a2hBase), "K_HostToAddIn still distinct from K_AddInToHost with expanded context");

                // Null/empty/whitespace context values rejected by ArgumentException
                string[] badValues = { null, "", "   " };
                foreach (string bad in badValues)
                {
                    bool badBridgeRejected = false, badCtxRejected = false;
                    byte[] x, y;
                    try { PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn32, sn32, aid, iid, bad, ctx, out x, out y); } catch (ArgumentException) { badBridgeRejected = true; }
                    try { PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn32, sn32, aid, iid, bid, bad, out x, out y); } catch (ArgumentException) { badCtxRejected = true; }
                    Check(badBridgeRejected && badCtxRejected, "Null/empty/whitespace BridgeInstanceId or handshakeContextId rejected by HKDF input validation");
                }

                // Cross-context MAC proof: frame signed with key derived under context B fails verification under context A's keys
                var endpointCtxA = PilEndToEndEndpoint.CreateForHost(h2aBase, a2hBase);
                var senderCtxB = PilEndToEndEndpoint.CreateForAddIn(h2aDiffCtx, a2hDiffCtx);
                PilProtectedFrame crossFrame = senderCtxB.CreateProtectedFrame(PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"), null, "{}");
                var res = endpointCtxA.VerifyInboundFrame(crossFrame);
                Check(!res.Accepted && res.ErrorCode == PilErrorCodes.AuthFailed && endpointCtxA.LastReceivedSequence == 0, "Frame signed under a different handshakeContextId fails MAC on session with original context");
            });

            RunTest("Sequence boundary (unit): long.MaxValue-1 is last normal value; long.MaxValue NEVER processed as ordinary operation", () =>
            {
                Check(PilSessionSequenceGuard.MaxNormalSequence == long.MaxValue - 1L && PilSessionSequenceGuard.MaxNormalSequence == 9223372036854775806L,
                    "MaxNormalSequence constant equals long.MaxValue - 1");

                byte[] h2a, a2h;
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid(), ctx = "boundary-ctx";
                DerivePairForTest(out h2a, out a2h, PilTestSecretFixture.GenerateRandomSecret32(), cn, sn, aid, iid, bid, ctx);
                string req = Guid.NewGuid().ToString("N"), body = "{\"x\":1}";

                // Outbound endpoint: last normal sequence emitted is MaxNormalSequence, next attempt throws SequenceExhausted (never MaxValue)
                var outEp = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);
                object outGuard = GetPrivateField(outEp, "_sendGuard");
                SetPrivateField(outGuard, "_nextOutboundSequence", MaxNormalSequence() - 1L);
                PilProtectedFrame lastNormal = outEp.CreateProtectedFrame(PilMessageTypes.PilLinkEvent, req, null, body);
                Check(lastNormal.Sequence == PilSessionSequenceGuard.MaxNormalSequence && lastNormal.Sequence != long.MaxValue, "Outbound last normal frame has Sequence = long.MaxValue - 1");

                bool threwExhausted = false;
                try { outEp.CreateProtectedFrame(PilMessageTypes.PilLinkEvent, req, null, body); }
                catch (PilIntegrationException ex) { threwExhausted = ex.Code == PilIntegrationErrorCodes.SequenceExhausted; }
                Check(threwExhausted, "Next outbound frame after MaxNormalSequence throws SequenceExhausted (boundary MaxValue never emitted)");

                // Inbound endpoint: MaxNormalSequence accepted as normal; subsequent boundary MaxValue REFUSED without recording it as normal sequence
                var inEp = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                object inGuard = GetPrivateField(inEp, "_receiveGuard");
                Check(inEp.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, PilSessionSequenceGuard.MaxNormalSequence, PilMessageTypes.PilLinkEvent, req, null, body)).Accepted,
                    "Inbound MaxNormalSequence accepted as last normal sequence");

                var boundaryFrame = MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, long.MaxValue, PilMessageTypes.PilLinkEvent, req, null, body);
                var bRes = inEp.VerifyInboundFrame(boundaryFrame);
                long storedAfterBoundary = (long)GetPrivateField(inGuard, "_lastInboundSequence");
                Check(!bRes.Accepted && bRes.ErrorCode == PilIntegrationErrorCodes.SequenceExhausted, "Inbound boundary frame Sequence=long.MaxValue rejected with SequenceExhausted despite valid MAC");
                Check(storedAfterBoundary == PilSessionSequenceGuard.MaxNormalSequence && inEp.LastReceivedSequence == PilSessionSequenceGuard.MaxNormalSequence,
                    "Boundary frame was NOT recorded as last normal sequence (counter stayed at MaxNormalSequence, not MaxValue)");

                // Any further frame after exhaustion is refused too
                var afterFrame = MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, 10, PilMessageTypes.PilLinkEvent, req, null, body);
                Check(!inEp.VerifyInboundFrame(afterFrame).Accepted, "After exhaustion no new operations/messages accepted on inbound endpoint");

                // Fresh endpoint receiving ONLY boundary MaxValue rejects without setting counter
                var freshIn = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                var fRes = freshIn.VerifyInboundFrame(MakeSignedFrame(a2h, PilEndToEndDirections.AddInToHost, long.MaxValue, PilMessageTypes.PilLinkEvent, req, null, body));
                Check(!fRes.Accepted && fRes.ErrorCode == PilIntegrationErrorCodes.SequenceExhausted && freshIn.LastReceivedSequence == 0, "Fresh endpoint refuses boundary MaxValue and keeps LastReceivedSequence == 0");
            });

            RunTest("Sequence boundary (live Host session): inbound boundary MaxValue frame closes session with SequenceExhausted WITHOUT dispatch", () =>
            {
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Host session Ready before boundary injection");

                    string beforeDispatched = hostSession.LastDispatchedMessageType;
                    object hostEndpoint = GetPrivateField(hostSession, "_endToEnd");
                    object receiveGuard = GetPrivateField(hostEndpoint, "_receiveGuard");
                    long inboundSeqBefore = (long)GetPrivateField(receiveGuard, "_lastInboundSequence");

                    // Derive exact session AddIn signing key (same context as session) to build valid-MAC boundary frame
                    byte[] dummyH2A, sessionAddInKey;
                    DerivePairForTest(out dummyH2A, out sessionAddInKey, chain.SharedSecret, chain.AddIn.LastClientNonce, chain.AddIn.LastServerNonce,
                        chain.AdapterId, chain.InstanceId, chain.BridgeInstanceId, chain.AddIn.LastHandshakeContextId);

                    string innerPayload = "{\"AdapterId\":\"" + chain.AdapterId + "\",\"AdapterInstanceId\":\"" + chain.InstanceId + "\",\"HostLinkState\":\"Ready\",\"AddInLinkState\":\"Ready\",\"OverallState\":\"Ready\",\"TimestampUtc\":\"" + DateTime.UtcNow.ToString("O") + "\"}";
                    // Otherwise-valid inner AdapterConnectionState with Sequence = long.MaxValue and VALID MAC
                    PilProtectedFrame boundaryFrame = MakeSignedFrame(sessionAddInKey, PilEndToEndDirections.AddInToHost, long.MaxValue, PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"), null, innerPayload);
                    chain.AddIn.SendProtectedFrameObject(boundaryFrame);

                    bool terminated = WaitUntil(() => hostSession.IsTerminated, 5000);
                    long inboundSeqAfter = (long)GetPrivateField(receiveGuard, "_lastInboundSequence");
                    Check(terminated, "Host session terminated on boundary MaxValue frame");
                    Check(hostSession.SessionState == PilConnectionStates.Disconnected && hostSession.LastErrorCode == PilIntegrationErrorCodes.SequenceExhausted,
                        "Host session ended with refusal state Disconnected and LastErrorCode == SequenceExhausted (got " + hostSession.LastErrorCode + ")");
                    Check(hostSession.LastDispatchedMessageType == beforeDispatched, "Boundary MaxValue frame was NEVER passed to dispatch/HandleAuthenticatedMessageAsync");
                    Check(inboundSeqAfter == inboundSeqBefore, "Session inbound sequence counter was not advanced to long.MaxValue (unchanged after refusal)");
                }
            });

            RunTest("Sequence boundary (live Host session): outbound guard at limit refuses command without sending boundary frame and closes session", () =>
            {
                using (var chain = E2EChainContext.Open())
                {
                    chain.Handshake();
                    chain.RegisterReady();
                    PilBridgeSession hostSession = chain.HostServer.LastSession;
                    Check(WaitUntil(() => hostSession != null && hostSession.SessionState == PilConnectionStates.Ready, 2000), "Host session Ready");

                    object hostEndpoint = GetPrivateField(hostSession, "_endToEnd");
                    object sendGuard = GetPrivateField(hostEndpoint, "_sendGuard");
                    // Put send counter AT last normal value (MaxNormalSequence = long.MaxValue - 1): next would be boundary MaxValue
                    SetPrivateField(sendGuard, "_nextOutboundSequence", PilSessionSequenceGuard.MaxNormalSequence);

                    int dispatchBefore = hostSession.CommandDispatchCount;
                    var res = hostSession.GetCadStatusAsync(true, CancellationToken.None).GetAwaiter().GetResult();
                    Check(res.ErrorCode == PilIntegrationErrorCodes.SequenceExhausted, "Command refused with SequenceExhausted when next sequence would be boundary MaxValue");
                    Check(hostSession.CommandDispatchCount == dispatchBefore, "No boundary MaxValue frame was sent to transport (CommandDispatchCount unchanged)");
                    Check(hostSession.IsTerminated && hostSession.SessionState == PilConnectionStates.Disconnected && hostSession.LastErrorCode == PilIntegrationErrorCodes.SequenceExhausted,
                        "Host session closed in terminal Disconnected with refusal code SequenceExhausted");
                }
            });
        }

        private static long MaxNormalSequence() { return long.MaxValue - 1L; }

        private static void TestG43RegistrationTimeoutGroup()
        {
            Func<string, IPairingConsentProvider> testConsent = name => new TestOnlyPairingConsentProvider(name);

            RunTest("F-MAJ-01.1 Default RegistrationTimeout = 30 s; registration before deadline reaches Ready and timer does not kill Ready later", () =>
            {
                Check(new PilBridgeSessionOptions().RegistrationTimeout == TimeSpan.FromSeconds(30)
                    && PilBridgeSessionOptions.DefaultRegistrationTimeoutSeconds == 30,
                    "Default RegistrationTimeout is exactly 30 seconds");

                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.RegistrationTimeout = TimeSpan.FromMilliseconds(1500);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Handshake succeeded to Authenticated");
                        Thread.Sleep(200); // register well before 1.5 s deadline
                        IpcEnvelope rr = DoClientRegistration(client, aid, iid, bid);
                        var regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr);
                        Check(regRes.Accepted && regRes.State == PilConnectionStates.Ready, "Registration before timeout accepted (Ready)");

                        // Wait beyond original registration timeout window: session must NOT be killed by old timer.
                        Thread.Sleep(1600);
                        PilBridgeSession hs = server.LastSession;
                        Check(hs != null && hs.SessionState == PilConnectionStates.Ready && !hs.IsTerminated,
                            "Session stays Ready past original registration timeout window (timer disarmed)");

                        Task<PilSessionCommandResult> ping = hs.PingBridgeAsync("still-ready", CancellationToken.None);
                        AnswerOneCadStatusOrPingOnPipe(client, PilOperationStatuses.Completed, 5000);
                        Check(ping.GetAwaiter().GetResult().Status == PilOperationStatuses.Completed, "Ready session still serves diagnostics normally after window");
                    }
                });
            });

            RunTest("F-MAJ-01.2 Registration NOT received within timeout closes pipe, terminates session Disconnected (not Ready) and frees resources", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.RegistrationTimeout = TimeSpan.FromMilliseconds(1000);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    using (var client = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Handshake reached Authenticated");
                        Check(WaitUntil(() => server.LastSession != null && server.LastSession.SessionState == PilConnectionStates.Authenticated, 2000),
                            "Server session in Authenticated waiting for registration");

                        long t0 = Stopwatch.GetTimestamp();
                        IpcEnvelope first = ReadPilEnvelopeOrNull(client, 5000);
                        bool sawTimeoutError = first != null && first.MessageType == PilMessageTypes.PilError
                            && PilMessageCodec.GetPayload<PilErrorPayload>(first).ErrorCode == PilErrorCodes.OperationTimeout;
                        Check(sawTimeoutError || first == null, "Client received OperationTimeout error or immediate pipe close on registration timeout");

                        IpcEnvelope after = first != null ? ReadPilEnvelopeOrNull(client, 3000) : null;
                        double elapsed = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
                        Check(after == null && elapsed < 4.0, "Pipe closed by Host after registration timeout (" + Math.Round(elapsed, 2) + " s, bounded, no hang)");

                        PilBridgeSession s = server.LastSession;
                        Check(WaitUntil(() => s.IsTerminated, 3000) && s.SessionState == PilConnectionStates.Disconnected,
                            "Session is terminal Disconnected after registration timeout");
                        Check(s.LastDisconnectReason == "RegistrationTimeout" && s.LastErrorCode == PilErrorCodes.OperationTimeout,
                            "Session LastDisconnectReason == RegistrationTimeout and LastErrorCode == OperationTimeout");
                        Check(s.CommandDispatchCount == 0, "No command dispatched from unregistered timed-out session");
                        Check(registry.WriteCallCount == 0, "No registry writes during timeout termination");
                    }
                });
            });

            RunTest("F-MAJ-01.3 Simultaneous registration arrival vs timeout boundary race: never Ready after expiry, never killed after Ready, never hangs", () =>
            {
                int[] delaysMs = new int[] { 0, 30, 60, 90, 120, 145, 170, 250 };
                int acceptedCount = 0, timeoutCount = 0;
                foreach (int delayMs in delaysMs)
                {
                    var registry = new InMemoryAdapterRegistry();
                    string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                    registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                    var opts = DefaultTestSessionOptions();
                    opts.RegistrationTimeout = TimeSpan.FromMilliseconds(150);

                    WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                    {
                        using (var client = ConnectPipeClient(pipe))
                        {
                            PilChallengePayload ch;
                            string rid;
                            IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                            Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success, "Handshake ok for race iteration delay=" + delayMs);
                            PilBridgeSession hs = server.LastSession;
                            Check(WaitUntil(() => hs != null && hs.SessionState == PilConnectionStates.Authenticated, 2000), "Session Authenticated before race");

                            Thread.Sleep(delayMs);
                            IpcEnvelope rr = null;
                            try
                            {
                                rr = DoClientRegistration(client, aid, iid, bid);
                            }
                            catch (Exception)
                            {
                                rr = null; // pipe may already be closed by concurrent timeout
                            }

                            bool accepted = rr != null && rr.MessageType == PilMessageTypes.AdapterRegistrationResult
                                && PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr).Accepted;
                            Check(accepted == (hs.SessionState == PilConnectionStates.Ready),
                                "Wire Accepted=true corresponds 1:1 to server Ready state (delay=" + delayMs + ")");

                            if (accepted)
                            {
                                acceptedCount++;
                                Thread.Sleep(250); // past original 150 ms timer window
                                Check(hs.SessionState == PilConnectionStates.Ready && !hs.IsTerminated,
                                    "Accepted-before-deadline session stays Ready (delay=" + delayMs + ")");
                            }
                            else
                            {
                                timeoutCount++;
                                Check(WaitUntil(() => hs.IsTerminated, 3000), "Non-accepted race session terminates cleanly without hang (delay=" + delayMs + ")");
                                Check(hs.SessionState == PilConnectionStates.Disconnected, "Non-accepted race session terminal Disconnected, never Registered");
                            }

                            Check(hs.LastDisconnectReason != "SessionException", "No internal session exception during boundary race (delay=" + delayMs + ", reason=" + hs.LastDisconnectReason + ")");
                        }
                    });
                }
                Check(acceptedCount + timeoutCount == delaysMs.Length,
                    "Boundary sweep executed all " + delaysMs.Length + " iterations cleanly (accepted-before-deadline=" + acceptedCount + ", refused/timeout=" + timeoutCount + ")");
            });

            RunTest("F-MAJ-01.4 Host shutdown during 30s registration wait interrupts wait immediately as HostShutdown (no 30 s stall)", () =>
            {
                string pipeName = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                using (var serverStream = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                using (var hostCts = new CancellationTokenSource())
                {
                    Task acceptTask = serverStream.WaitForConnectionAsync();
                    using (var client = ConnectPipeClient(pipeName, 5000))
                    {
                        Task.WhenAny(acceptTask, Task.Delay(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
                        var opts = DefaultTestSessionOptions();
                        opts.RegistrationTimeout = TimeSpan.FromSeconds(30); // production default — must NOT stall shutdown
                        var session = new PilBridgeSession(serverStream, pipeName,
                            new PilHandshakeService(new DeterministicInMemorySecretStore()), registry,
                            new TestOnlyPairingConsentProvider(pipeName), opts);
                        Task sessionTask = Task.Run(async () => { try { await session.RunAsync(hostCts.Token); } catch { } });

                        PilChallengePayload ch;
                        string rid;
                        IpcEnvelope a = RunClientHandshakeToAuthResult(client, aid, iid, bid, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a).Success && session.SessionState == PilConnectionStates.Authenticated,
                            "Session Authenticated waiting on 30 s registration timer");

                        long t0 = Stopwatch.GetTimestamp();
                        hostCts.Cancel(); // simultaneous event: Host closes while registration timeout still pending
                        Task finished = Task.WhenAny(sessionTask, Task.Delay(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult();
                        double elapsed = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
                        Check(ReferenceEquals(finished, sessionTask), "Session task completed promptly on Host shutdown without waiting for 30 s timer");
                        Check(elapsed < 2.5, "Shutdown interrupted registration wait fast (" + Math.Round(elapsed, 3) + " s)");
                        Check(session.SessionState == PilConnectionStates.Disconnected && session.IsTerminated, "Session terminal Disconnected on Host shutdown");
                        Check(session.LastDisconnectReason == "HostShutdown" && session.LastDisconnectReason != "RegistrationTimeout",
                            "Disconnect reason is HostShutdown (simultaneous host cancellation takes clean shutdown path)");
                    }
                }
            });

            RunTest("F-MAJ-01.5 After registration timeout Host slot is released: new connection with same AdapterId reaches Ready", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.RegistrationTimeout = TimeSpan.FromMilliseconds(900);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    string firstHostSessionId;
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                        PilBridgeSession s1 = server.LastSession;
                        Check(WaitUntil(() => s1.IsTerminated, 5000) && s1.SessionState == PilConnectionStates.Disconnected,
                            "First session timed out and terminated");
                        firstHostSessionId = s1.HostSessionId;
                    }

                    using (var c2 = ConnectPipeClient(pipe, 8000))
                    {
                        string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                        PilChallengePayload ch2;
                        string rid2;
                        IpcEnvelope a2 = RunClientHandshakeToAuthResult(c2, aid, iid2, bid2, null, out ch2, out rid2);
                        Check(PilMessageCodec.GetPayload<PilAuthResultPayload>(a2).Success, "New client after timeout authenticates on same server");
                        IpcEnvelope rr2 = DoClientRegistration(c2, aid, iid2, bid2);
                        var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr2);
                        Check(reg2.Accepted && reg2.State == PilConnectionStates.Ready, "New connection with same AdapterId reaches Ready after previous timeout");
                        Check(reg2.HostSessionId != firstHostSessionId && GetSessionsSnapshot(sessions).Count == 2,
                            "New registration belongs to a NEW session (distinct HostSessionId, exactly 2 sequential sessions)");
                        Check(WaitUntil(() => server.LastSession != null && server.LastSession.SessionState == PilConnectionStates.Ready, 2000),
                            "New session reached Ready");
                        Task<PilSessionCommandResult> pong = server.LastSession.PingBridgeAsync("after-timeout-2", CancellationToken.None);
                        AnswerOneCadStatusOrPingOnPipe(c2, PilOperationStatuses.Completed, 5000);
                        Check(pong.GetAwaiter().GetResult().Status == PilOperationStatuses.Completed, "Ping on new post-timeout session completes");
                    }
                });
            });

            RunTest("F-MAJ-01.6 Late registration (valid MAC) sent after timeout is NEVER accepted and never binds into closed/new session", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid1 = NewLowerGuid(), bid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.RegistrationTimeout = TimeSpan.FromMilliseconds(800);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch1;
                        string rid1;
                        RunClientHandshakeToAuthResult(c1, aid, iid1, bid, null, out ch1, out rid1);
                        PilBridgeSession s1 = server.LastSession;
                        Check(WaitUntil(() => s1.IsTerminated, 5000), "Old session timed out before late registration");
                        string dispatchedBeforeLate = s1.LastDispatchedMessageType;
                        string reasonBeforeLate = s1.LastDisconnectReason;

                        // Send a cryptographically valid registration frame using old session keys AFTER timeout expiry.
                        var lateReg = new AdapterRegistrationPayload
                        {
                            AdapterId = aid, AdapterInstanceId = iid1, AdapterKind = "solidworks",
                            ContractVersion = PilProtocol.ProtocolVersion, BridgeInstanceId = bid,
                            Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
                        };
                        try
                        {
                            SendPilEnvelope(c1, PilMessageCodec.Create(PilMessageTypes.AdapterRegistration, Guid.NewGuid().ToString("N"), lateReg));
                        }
                        catch (Exception) { /* closed pipe — write may throw IOException */ }
                        Thread.Sleep(300);

                        Check(s1.SessionState == PilConnectionStates.Disconnected && s1.IsTerminated && s1.LastDisconnectReason == reasonBeforeLate,
                            "Old session stayed terminal Disconnected with original timeout reason after late registration");
                        Check(s1.LastDispatchedMessageType == dispatchedBeforeLate, "Late registration was NEVER dispatched into old session handler");

                        // Reconnect new session with same AdapterId: late frame from old session must not register into it.
                        using (var c2 = ConnectPipeClient(pipe, 8000))
                        {
                            string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                            PilChallengePayload ch2;
                            string rid2;
                            RunClientHandshakeToAuthResult(c2, aid, iid2, bid2, null, out ch2, out rid2);
                            IpcEnvelope rr2 = DoClientRegistration(c2, aid, iid2, bid2);
                            var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr2);
                            Check(reg2.Accepted && reg2.State == PilConnectionStates.Ready, "Fresh session c2 registers normally after old session late registration attempt");
                            PilBridgeSession s2 = server.LastSession;
                            Check(s2 != s1 && s2.HostSessionId != s1.HostSessionId, "New registration bound to new HostSessionId, never old timed-out session");
                            Check(s1.SessionState == PilConnectionStates.Disconnected && s1.LastDispatchedMessageType == dispatchedBeforeLate,
                                "Old closed session still Disconnected and unaffected by late frame");
                        }
                    }
                });
            });

            RunTest("F-MAJ-01.7 Simultaneous client disconnect/EOF vs registration timeout closes cleanly without hang and frees slot", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.RegistrationTimeout = TimeSpan.FromMilliseconds(1200);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, NewLowerGuid(), NewLowerGuid(), null, out ch, out rid);
                        PilBridgeSession s1 = server.LastSession;
                        Thread.Sleep(150);
                        c1.Close(); // abrupt client EOF near timer window
                        Check(WaitUntil(() => s1.IsTerminated, 4000) && s1.SessionState == PilConnectionStates.Disconnected,
                            "Session terminates cleanly on simultaneous EOF/disconnect");
                        Check(s1.LastDisconnectReason == "EOF" || s1.LastDisconnectReason == "PipeClosed",
                            "Disconnect reason reflects link loss (" + s1.LastDisconnectReason + "), no SessionException");
                        Check(s1.LastDisconnectReason != "SessionException" && s1.CommandDispatchCount == 0, "No error leak or phantom dispatch on disconnect");
                    }

                    // Server slot remains usable immediately afterwards.
                    using (var c2 = ConnectPipeClient(pipe, 8000))
                    {
                        string iid = NewLowerGuid(), bid = NewLowerGuid();
                        PilChallengePayload ch2;
                        string rid2;
                        RunClientHandshakeToAuthResult(c2, aid, iid, bid, null, out ch2, out rid2);
                        IpcEnvelope rr2 = DoClientRegistration(c2, aid, iid, bid);
                        Check(PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr2).Accepted,
                            "Next connection succeeds after simultaneous disconnect/timeout event");
                    }
                });
            });
        }

        private static async Task<NamedPipeClientStream> TryConnectPipeQuietAsync(string pipeName, int timeoutMs)
        {
            var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                    await c.ConnectAsync(cts.Token).ConfigureAwait(false);
                return c;
            }
            catch
            {
                try { c.Dispose(); } catch { }
                return null;
            }
        }

        private static void TestG43SerialConnectionGroup()
        {
            Func<string, IPairingConsentProvider> testConsent = name => new TestOnlyPairingConsentProvider(name);

            RunTest("F-MAJ-02.1 Active Ready session is NEVER evicted by second connection with same AdapterId; second connects only after close", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid1 = NewLowerGuid(), bid1 = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    string hsid1;
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, iid1, bid1, null, out ch, out rid);
                        IpcEnvelope r1 = DoClientRegistration(c1, aid, iid1, bid1);
                        var reg1 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(r1);
                        Check(reg1.Accepted, "First session reached Ready");
                        hsid1 = reg1.HostSessionId;
                        PilBridgeSession s1 = server.LastSession;
                        Check(WaitUntil(() => s1.SessionState == PilConnectionStates.Ready, 2000), "Session s1 in Ready");

                        // Second connection attempt with SAME AdapterId while s1 is alive:
                        Task<NamedPipeClientStream> attempt = TryConnectPipeQuietAsync(pipe, 1500);
                        Thread.Sleep(400);
                        Check(GetSessionsSnapshot(sessions).Count == 1 && server.LastSession == s1,
                            "No second PilBridgeSession created and LastSession not replaced while s1 is active");
                        Check(s1.SessionState == PilConnectionStates.Ready && !s1.IsTerminated,
                            "Active session s1 NOT evicted or disconnected by second connection attempt");

                        // Active session 1 still serves commands normally during second connection attempt:
                        Task<PilSessionCommandResult> cmd1 = s1.GetCadStatusAsync(true, CancellationToken.None);
                        AnswerOneCadStatusOrPingOnPipe(c1, PilOperationStatuses.Completed, 5000);
                        Check(cmd1.GetAwaiter().GetResult().Status == PilOperationStatuses.Completed,
                            "Active session s1 still executes diagnostic command normally during second connect attempt");

                        Task firstAttemptDone = Task.WhenAny(attempt, Task.Delay(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult();
                        NamedPipeClientStream c2Early = ReferenceEquals(firstAttemptDone, attempt) ? attempt.GetAwaiter().GetResult() : null;
                        if (c2Early != null) { try { c2Early.Dispose(); } catch { } }
                        Check(c2Early == null, "Second connection was NOT established while single pipe slot is occupied by s1");
                        Check(s1.SessionState == PilConnectionStates.Ready && GetSessionsSnapshot(sessions).Count == 1,
                            "After second attempt timeout, s1 remains the only session and still Ready");

                        c1.Close();
                        Check(WaitUntil(() => s1.IsTerminated, 3000) && s1.SessionState == PilConnectionStates.Disconnected,
                            "Session s1 terminated after client 1 closed pipe");
                    }

                    using (var c2 = ConnectPipeClient(pipe, 8000))
                    {
                        string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                        PilChallengePayload ch2;
                        string rid2;
                        RunClientHandshakeToAuthResult(c2, aid, iid2, bid2, null, out ch2, out rid2);
                        IpcEnvelope r2 = DoClientRegistration(c2, aid, iid2, bid2);
                        var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(r2);
                        PilBridgeSession s2 = server.LastSession;
                        Check(reg2.Accepted && reg2.HostSessionId != hsid1 && s2 != null && s2.HostSessionId != hsid1,
                            "Same AdapterId reconnects after previous session terminated, receiving fresh HostSessionId");
                        Check(GetSessionsSnapshot(sessions).Count == 2 && registry.WriteCallCount == 0,
                            "Exactly two sequential sessions existed, no trust registry writes");
                    }
                });
            });

            RunTest("F-MAJ-02.2 Queued OS pipe client waits for slot: never two concurrently non-terminated sessions (strict overlap check)", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid1 = NewLowerGuid(), bid1 = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });

                WithInProcessBridgeServer(registry, true, testConsent, DefaultTestSessionOptions(), null, (pipe, sessions, server) =>
                {
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, iid1, bid1, null, out ch, out rid);
                        Check(PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(DoClientRegistration(c1, aid, iid1, bid1)).Accepted, "s1 Ready");
                        PilBridgeSession s1 = server.LastSession;

                        Task<NamedPipeClientStream> queued = TryConnectPipeQuietAsync(pipe, 10000);
                        Thread.Sleep(500);
                        Check(GetSessionsSnapshot(sessions).Count == 1 && !s1.IsTerminated && s1.SessionState == PilConnectionStates.Ready,
                            "While c1 alive, queued c2 did NOT create a parallel session and s1 is still Ready");

                        c1.Close(); // previous connection ends -> only NOW new session may be created
                        Check(WaitUntil(() => s1.IsTerminated, 4000), "s1 terminated before c2 session materialized");

                        Task finished = Task.WhenAny(queued, Task.Delay(TimeSpan.FromSeconds(8))).GetAwaiter().GetResult();
                        Check(ReferenceEquals(finished, queued), "Queued second OS pipe connection accepted after previous session released slot");
                        using (var c2 = queued.GetAwaiter().GetResult())
                        {
                            Check(c2 != null, "Second client pipe stream connected");
                            string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                            PilChallengePayload ch2;
                            string rid2;
                            RunClientHandshakeToAuthResult(c2, aid, iid2, bid2, null, out ch2, out rid2);
                            IpcEnvelope rr2 = DoClientRegistration(c2, aid, iid2, bid2);
                            var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(rr2);
                            Check(reg2.Accepted, "Second connection registered Ready after s1 closed");

                            List<PilBridgeSession> snap = GetSessionsSnapshot(sessions);
                            int activeCount = 0;
                            foreach (PilBridgeSession s in snap) if (!s.IsTerminated) activeCount++;
                            Check(snap.Count == 2 && activeCount == 1, "At most ONE non-terminated session exists at any time (sessions=" + snap.Count + ", active=" + activeCount + ")");
                            Check(s1.IsTerminated && s1.SessionState == PilConnectionStates.Disconnected, "Old s1 stayed terminal Disconnected");
                        }
                    }
                });
            });

            RunTest("F-MAJ-02.3 Same AdapterId reconnect after abrupt loss during in-flight op has no auto-replay; slot released after PreAuth timeout", () =>
            {
                var registry = new InMemoryAdapterRegistry();
                string aid = NewLowerGuid(), iid1 = NewLowerGuid(), bid1 = NewLowerGuid();
                registry.SeedFixture(new PilAdapterRecord { AdapterId = aid, AdapterKind = "solidworks", Status = "Active", CreatedUtc = "t", UpdatedUtc = "t" });
                var opts = DefaultTestSessionOptions();
                opts.PreAuthTimeout = TimeSpan.FromSeconds(1);

                WithInProcessBridgeServer(registry, true, testConsent, opts, null, (pipe, sessions, server) =>
                {
                    // Part 1: abrupt loss with in-flight command
                    PilBridgeSession s1;
                    using (var c1 = ConnectPipeClient(pipe))
                    {
                        PilChallengePayload ch;
                        string rid;
                        RunClientHandshakeToAuthResult(c1, aid, iid1, bid1, null, out ch, out rid);
                        DoClientRegistration(c1, aid, iid1, bid1);
                        s1 = server.LastSession;
                        Task<PilSessionCommandResult> inflight = s1.GetCadStatusAsync(true, CancellationToken.None);
                        ReadPilEnvelopeOrNull(c1, 5000); // delivered, no reply
                        c1.Close();
                        Check(inflight.GetAwaiter().GetResult().Status == PilOperationStatuses.Interrupted && s1.IsTerminated,
                            "In-flight command Interrupted and s1 terminated on abrupt pipe loss");
                    }

                    using (var c2 = ConnectPipeClient(pipe, 8000))
                    {
                        string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                        PilChallengePayload ch2;
                        string rid2;
                        RunClientHandshakeToAuthResult(c2, aid, iid2, bid2, null, out ch2, out rid2);
                        var r2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(DoClientRegistration(c2, aid, iid2, bid2));
                        Check(r2.Accepted, "Same AdapterId reconnected to new Ready session after abrupt loss");
                        PilBridgeSession s2 = server.LastSession;
                        Check(s2 != s1 && s2.CommandDispatchCount == 0 && r2.HostSessionId != s1.HostSessionId,
                            "Reconnect is a new session with fresh HostSessionId and sends ZERO automatic retry commands");
                        bool unsolicited = false;
                        try { IpcEnvelope u = ReadPilEnvelopeOrNull(c2, 400); unsolicited = u != null; } catch (TimeoutException) { }
                        Check(!unsolicited, "No old command frame resent on reconnect pipe");
                    }

                    // Part 2: same AdapterId after PreAuth timeout releases slot
                    using (var silent = ConnectPipeClient(pipe))
                    {
                        Check(WaitUntil(() => server.LastSession != null && server.LastSession.IsTerminated, 4000),
                            "Silent PreAuth session timed out and terminated (slot released)");
                        Check(server.LastSession.LastDisconnectReason == "PreAuthTimeout", "Disconnect reason PreAuthTimeout");
                    }
                    using (var next = ConnectPipeClient(pipe, 8000))
                    {
                        string iid3 = NewLowerGuid(), bid3 = NewLowerGuid();
                        PilChallengePayload ch3;
                        string rid3;
                        RunClientHandshakeToAuthResult(next, aid, iid3, bid3, null, out ch3, out rid3);
                        Check(PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(DoClientRegistration(next, aid, iid3, bid3)).Accepted,
                            "Same AdapterId connects and reaches Ready after PreAuth timeout slot release");
                    }
                });
            });

            RunTest("F-MAJ-02.4 Real child ApplicationHost.exe enforces serial single pipe session (no eviction, reconnect after close, exit 0)", () =>
            {
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();

                    string uiPipe = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
                    string bridgePipe = "SolidPilot.Test.Bridge." + Guid.NewGuid().ToString("N");
                    string addinPipe = "SolidPilot.Test.AddIn." + Guid.NewGuid().ToString("N");
                    string envBefore = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");

                    Process host = null;
                    try
                    {
                        host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, null, null);
                        using (var ui = ConnectUiPipeWithRetry(uiPipe, 20))
                        {
                            Check(UiPing(ui, "serial-b4").Echo == "serial-b4", "Child Host UI pipe alive");

                            string hsid1;
                            using (var b1 = ConnectPipeClient(bridgePipe, 10000))
                            {
                                string iid1 = NewLowerGuid(), bid1 = NewLowerGuid();
                                PilChallengePayload ch1;
                                string rid1;
                                RunClientHandshakeToAuthResult(b1, aid, iid1, bid1, null, out ch1, out rid1);
                                var reg1 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(DoClientRegistration(b1, aid, iid1, bid1));
                                Check(reg1.Accepted && reg1.State == PilConnectionStates.Ready, "b1 reached Ready on child Host");
                                hsid1 = reg1.HostSessionId;

                                // Attempt second pipe connection with same AdapterId while b1 occupies single slot:
                                NamedPipeClientStream b2Early = TryConnectPipeQuietAsync(bridgePipe, 900).GetAwaiter().GetResult();
                                Check(b2Early == null, "Second pipe client did NOT connect while b1 holds the single pipe instance on child Host");
                                if (b2Early != null) b2Early.Dispose();
                                Check(!host.HasExited, "Child Host did NOT exit or restart from second connection attempt");

                                // Verify b1 session still alive and not evicted: protected AdapterConnectionState accepted without closure.
                                SendPilEnvelope(b1, PilMessageCodec.Create(PilMessageTypes.AdapterConnectionState, Guid.NewGuid().ToString("N"),
                                    new AdapterConnectionStatePayload
                                    {
                                        AdapterId = aid,
                                        AdapterInstanceId = iid1,
                                        HostLinkState = PilConnectionStates.Ready,
                                        AddInLinkState = PilConnectionStates.Ready,
                                        OverallState = PilConnectionStates.Ready,
                                        TimestampUtc = DateTime.UtcNow.ToString("O")
                                    }));
                                bool b1Closed = false;
                                try { IpcEnvelope probe = ReadPilEnvelopeOrNull(b1, 400); b1Closed = probe == null; }
                                catch (TimeoutException) { b1Closed = false; }
                                Check(!b1Closed && UiPing(ui, "after-2nd-attempt").Echo == "after-2nd-attempt",
                                    "b1 Bridge session NOT evicted and UI pipe still healthy after second connection attempt");

                                b1.Close();
                            }

                            // Previous connection closed -> next sequential connection with same AdapterId can register:
                            using (var b2 = ConnectPipeClient(bridgePipe, 10000))
                            {
                                string iid2 = NewLowerGuid(), bid2 = NewLowerGuid();
                                PilChallengePayload ch2;
                                string rid2;
                                RunClientHandshakeToAuthResult(b2, aid, iid2, bid2, null, out ch2, out rid2);
                                var reg2 = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(DoClientRegistration(b2, aid, iid2, bid2));
                                Check(reg2.Accepted && reg2.State == PilConnectionStates.Ready && reg2.HostSessionId != hsid1,
                                    "Same AdapterId reconnects to child Host after close with fresh HostSessionId");
                            }

                            var sh = UiShutdown(ui);
                            Check(sh.Accepted == true, "Child Host clean UI shutdown accepted");
                        }

                        bool hostExited = host.WaitForExit(10000);
                        Check(hostExited && host.ExitCode == 0, "Child Host exited with code 0 within 10 s after serial session tests");
                    }
                    finally
                    {
                        KillProcessQuietly(host);
                        Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", envBefore);
                        SqliteConnection.ClearAllPools();
                    }
                }
            });
        }

        private static byte[] HexToBytesLocal(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static string ToHexLowerLocal(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static void TestG43SharedContractsE2eGroup()
        {
            RunTest("F-MAJ-03.1 Shared E2E types physically live in SolidPilot.Contracts (netstandard2.0) without Host/Core/SQLite/STJ dependencies", () =>
            {
                Type[] sharedTypes = new Type[]
                {
                    typeof(PilCryptoPrimitives), typeof(PilProtectedFrame), typeof(PilProtectedFrameCodec),
                    typeof(PilEndToEndEndpoint), typeof(PilSessionSequenceGuard), typeof(PilIntegrationException)
                };
                Assembly contractsAsm = typeof(PilProtocol).Assembly;
                Check(contractsAsm.GetName().Name == "SolidPilot.Contracts", "Contracts assembly name is SolidPilot.Contracts");
                foreach (Type t in sharedTypes)
                    Check(t.Assembly == contractsAsm && t.Namespace == "SolidPilot.Contracts.Pil.E2E",
                        "Type " + t.Name + " compiled into SolidPilot.Contracts (namespace SolidPilot.Contracts.Pil.E2E)");

                string[] refs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name).ToArray();
                string[] forbidden = new string[]
                {
                    "SolidPilot.ApplicationHost", "SolidPilot.Core", "SolidPilot.UI", "Microsoft.Data.Sqlite",
                    "System.Text.Json", "Newtonsoft.Json", "SolidWorks.Interop.sldworks", "SQLitePCLRaw.core"
                };
                foreach (string bad in forbidden)
                    Check(!refs.Contains(bad), "Contracts.dll does NOT reference " + bad);

                var dc = (DataContractAttribute)typeof(PilProtectedFrame).GetCustomAttributes(typeof(DataContractAttribute), false).Single();
                Check(dc.Namespace == "urn:solidpilot:pil.e2e.transport", "PilProtectedFrame wire DataContract Namespace unchanged");
                Check(typeof(PilProtectedFrame).GetCustomAttribute<DataContractAttribute>() != null
                    && typeof(PilBridgeSession).Assembly.GetName().Name == "SolidPilot.ApplicationHost",
                    "Host session remains in ApplicationHost while shared frame/codec/endpoint are in Contracts");
            });

            RunTest("F-MAJ-03.2 Independent Python RFC5869/HMAC reference vectors match proofs, directional keys and frame MAC byte-for-byte", () =>
            {
                byte[] secret = HexToBytesLocal("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
                byte[] cn = HexToBytesLocal("202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f");
                byte[] sn = HexToBytesLocal("404142434445464748494a4b4c4d4e4f505152535455565758595a5b5c5d5e5f");
                string cnB64 = PilCryptoPrimitives.EncodeBase64Url(cn);
                string snB64 = PilCryptoPrimitives.EncodeBase64Url(sn);
                string aid = "11111111-2222-3333-4444-555555555555";
                string iid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
                string bid = "99999999-8888-7777-6666-555555555555";
                string ctx = "ctx-fixed-vector-0001";

                string cp = PilCryptoPrimitives.ComputeClientProofBase64Url(secret, aid, iid, bid, cnB64, snB64, ctx);
                string sp = PilCryptoPrimitives.ComputeServerProofBase64Url(secret, aid, iid, bid, cnB64, snB64, ctx);
                Check(cp == "deF4RL2Lrjlj8DyAPVDxV5lziA6yb704_dVkwLIgAEw", "ClientProof HMAC matches independent Python reference");
                Check(sp == "hn6ggFCpiGHiHNFIPgep-dx408X3dlE5Q4u_UthzcoA", "ServerProof HMAC matches independent Python reference");

                byte[] h2a, a2h;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, cn, sn, aid, iid, bid, ctx, out h2a, out a2h);
                Check(ToHexLowerLocal(h2a) == "d8c7dd7bbdb2a6b96c8af9523189327548c50634ad6f1276df2ef56d8b3fa6be",
                    "K_HostToAddIn HKDF-SHA256 matches independent Python RFC5869 reference (IKM=secret)");
                Check(ToHexLowerLocal(a2h) == "bc4d4ece67eb983beebae4d52c4786cd7f7faef7d738f929d8071ad640ebb36b",
                    "K_AddInToHost HKDF-SHA256 matches independent Python RFC5869 reference (direction separation)");

                string opid = "22222222-3333-4444-5555-666666666666";
                string payload = "{\"OperationId\":\"" + opid + "\",\"IncludeActiveDocument\":true}";
                var frame1 = new PilProtectedFrame
                {
                    Version = 1, Direction = "HostToAddIn", Sequence = 42, MessageType = PilMessageTypes.PilGetCadStatus,
                    MessageId = "01234567-89ab-cdef-0123-456789abcdef", RequestId = "req-fixed-42", OperationId = opid, Payload = payload
                };
                string mac1 = PilProtectedFrameCodec.ComputeMacBase64Url(h2a, frame1);
                Check(mac1 == "oKO0-cznye7eHX_1zWaFeTJJR1aYyALyBKAfGWo4YhE", "Frame 1 MAC matches independent Python HMAC reference");
                frame1.Mac = mac1;
                string exactJson = "{\"Version\":1,\"Direction\":\"HostToAddIn\",\"Sequence\":42,\"MessageType\":\"PilGetCadStatus\",\"MessageId\":\"01234567-89ab-cdef-0123-456789abcdef\",\"RequestId\":\"req-fixed-42\",\"OperationId\":\"" + opid + "\",\"Payload\":\"{\\\"OperationId\\\":\\\"" + opid + "\\\",\\\"IncludeActiveDocument\\\":true}\",\"Mac\":\"" + mac1 + "\"}";
                byte[] encoded = PilProtectedFrameCodec.Encode(frame1);
                Check(Encoding.UTF8.GetString(encoded) == exactJson, "PilProtectedFrame serialized JSON bytes are EXACTLY identical to pre-move wire format");
                Check(encoded.Length > 3 && !(encoded[0] == 0xEF && encoded[1] == 0xBB && encoded[2] == 0xBF), "Frame JSON has UTF-8 without BOM");

                string uPayload = "{\"x\":\"Кириллица 😀\",\"Status\":\"Completed\"}";
                var frame2 = new PilProtectedFrame
                {
                    Version = 1, Direction = "AddInToHost", Sequence = 7, MessageType = PilMessageTypes.PilGetCadStatusResponse,
                    MessageId = "01234567-89ab-cdef-0123-456789abcdef", RequestId = "req-fixed-42", OperationId = null, Payload = uPayload
                };
                string mac2 = PilProtectedFrameCodec.ComputeMacBase64Url(a2h, frame2);
                Check(mac2 == "ETzlxHs2cWUYFWvOWVKXHczaDHUYZNScZSZ8hurJFR8", "Frame 2 (null OperationId + UTF-8 unicode payload) MAC matches Python reference");
                frame2.Mac = mac2;
                string json2 = Encoding.UTF8.GetString(PilProtectedFrameCodec.Encode(frame2));
                Check(json2.IndexOf("\"OperationId\"", StringComparison.Ordinal) < 0 && json2.IndexOf("null", StringComparison.Ordinal) < 0,
                    "Null OperationId stays omitted from frame JSON (EmitDefaultValue=false unchanged)");

                // FixedTimeEquals helper semantics check
                Check(PilCryptoPrimitives.FixedTimeEquals(h2a, (byte[])h2a.Clone()), "FixedTimeEquals true for equal 32-byte arrays");
                byte[] h2aMut = (byte[])h2a.Clone();
                h2aMut[31] ^= 0x01;
                Check(!PilCryptoPrimitives.FixedTimeEquals(h2a, h2aMut), "FixedTimeEquals false on last-byte difference");
            });

            RunTest("F-MAJ-03.3 Shared endpoint MAC before content/replay/sequence checks and wrong MAC counter immutability on wire round-trip", () =>
            {
                byte[] secret = PilTestSecretFixture.GenerateRandomSecret32();
                string cn = PilCryptoPrimitives.GenerateBase64UrlRandom32(), sn = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string aid = NewLowerGuid(), iid = NewLowerGuid(), bid = NewLowerGuid(), ctx = Guid.NewGuid().ToString("N");
                byte[] h2a, a2h;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(secret, PilCryptoPrimitives.DecodeNonce32(cn), PilCryptoPrimitives.DecodeNonce32(sn), aid, iid, bid, ctx, out h2a, out a2h);

                var host = PilEndToEndEndpoint.CreateForHost(h2a, a2h);
                var addIn = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);

                string opId = NewLowerGuid();
                string json = PilEndToEndEndpoint.SerializeInnerDto(new PilGetCadStatusRequestPayload { OperationId = opId, IncludeActiveDocument = true });
                PilProtectedFrame f1 = host.CreateProtectedFrame(PilMessageTypes.PilGetCadStatus, Guid.NewGuid().ToString("N"), opId, json);
                byte[] wire1 = PilProtectedFrameCodec.Encode(f1);
                PilProtectedFrame decoded1 = PilProtectedFrameCodec.Decode(wire1);
                PilInboundVerificationResult v1 = addIn.VerifyInboundFrame(decoded1);
                Check(v1.Accepted && v1.OperationId == opId && addIn.LastReceivedSequence == 1, "Encoded/decoded Contracts frame verified and accepted by AddIn endpoint");

                // Tampered wire frame (Payload altered) -> AuthFailed, counter unchanged:
                PilProtectedFrame tampered = PilProtectedFrameCodec.Decode(wire1);
                tampered.Payload = tampered.Payload.Replace("true", "false");
                PilInboundVerificationResult bad = addIn.VerifyInboundFrame(tampered);
                Check(!bad.Accepted && bad.ErrorCode == PilErrorCodes.AuthFailed && addIn.LastReceivedSequence == 1,
                    "Payload tamper on decoded frame fails MAC with AuthFailed and does NOT advance sequence");

                // Exact replay of validly signed f1 -> StaleSequence, counter stays 1:
                PilInboundVerificationResult replay = addIn.VerifyInboundFrame(PilProtectedFrameCodec.Decode(PilProtectedFrameCodec.Encode(f1)));
                Check(!replay.Accepted && replay.ErrorCode == PilIntegrationErrorCodes.StaleSequence && addIn.LastReceivedSequence == 1,
                    "Replay of valid sequence 1 rejected with StaleSequence and counter unchanged");

                // Next valid frame seq=2 from Host -> accepted (counter recovered cleanly after rejected replay):
                PilProtectedFrame f2 = host.CreateProtectedFrame(PilMessageTypes.PilPing, Guid.NewGuid().ToString("N"), null, "{\"Message\":\"next\"}");
                Check(addIn.VerifyInboundFrame(PilProtectedFrameCodec.Decode(PilProtectedFrameCodec.Encode(f2))).Accepted && addIn.LastReceivedSequence == 2,
                    "Subsequent valid sequence 2 accepted on shared Contracts endpoint");

                // Boundary exhaustion rule preserved in Contracts guard:
                var g = new PilSessionSequenceGuard("b");
                Check(g.TryAcceptInbound(PilSessionSequenceGuard.MaxNormalSequence) && !g.TryAcceptInbound(long.MaxValue) && g.IsInboundExhausted && g.LastInboundSequence == PilSessionSequenceGuard.MaxNormalSequence,
                    "Sequence boundary MaxNormalSequence / long.MaxValue refusal unchanged in Contracts");
            });

            RunTest("F-MAJ-03.4 BCL ExtractOperationId matches System.Text.Json oracle on 30+ tricky JSON inputs (no System.Text.Json dependency)", () =>
            {
                string guid = NewLowerGuid();
                string deep70 = new string(' ', 0);
                var sb = new StringBuilder();
                for (int i = 0; i < 70; i++) sb.Append("{\"a\":");
                sb.Append("1");
                for (int i = 0; i < 70; i++) sb.Append('}');
                deep70 = sb.ToString();

                string[] cases = new string[]
                {
                    "{\"OperationId\":\"" + guid + "\",\"IncludeActiveDocument\":true}",
                    "{ \"IncludeActiveDocument\" : true , \"OperationId\" : \"" + guid + "\" }",
                    "{\"OperationId\":null}", "{\"OperationId\":\"\"}", "{\"OperationId\":123}", "{\"OperationId\":true}", "{\"OperationId\":[\"x\"]}", "{\"OperationId\":{\"x\":1}}",
                    "{\"Other\":\"x\"}", "{}",
                    "{\"inner\":{\"OperationId\":\"" + guid + "\"}}",
                    "{\"arr\":[{\"OperationId\":\"" + guid + "\"}],\"Other\":2}",
                    "{\"Oper\\u0061tionId\":\"" + guid + "\"}", // escaped key that unescapes to OperationId
                    "{\"OperationId\":\"a\\\"b\\\\c\\/\\n\\r\\t\\u0041\"}",
                    "{\"OperationId\":\"first\",\"OperationId\":\"second\"}",
                    "{\"OperationId\":\"" + guid + "\",\"OperationId\":5}",
                    "{\"OperationId\":5,\"OperationId\":\"" + guid + "\"}",
                    "{\"a\":[1,-2.5e+3,0.0E-2,{\"k\":null,\"s\":\"\\\"}\"}],\"OperationId\":\"after\"}",
                    "[1,2,3]", "\"abc\"", "123", "true", "null",
                    "{\"OperationId\":\"" + guid + "\"} trailing",
                    "{\"OperationId\":\"" + guid + "\"}   \r\n\t ",
                    "{\"OperationId\":}", "{\"OperationId\":\"unterminated}", "{'OperationId':'single'}",
                    deep70,
                    "{\"emoji\":\"😀\",\"OperationId\":\"\\ud83d\\ude00\"}",
                    null, "", "   ", "not json at all"
                };

                foreach (string input in cases)
                {
                    string oracle = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(input))
                        {
                            using (var doc = JsonDocument.Parse(input))
                            {
                                if (doc.RootElement.ValueKind == JsonValueKind.Object
                                    && doc.RootElement.TryGetProperty("OperationId", out JsonElement el)
                                    && el.ValueKind == JsonValueKind.String)
                                {
                                    oracle = el.GetString();
                                }
                            }
                        }
                    }
                    catch
                    {
                        oracle = null;
                    }

                    string actual = PilEndToEndEndpoint.ExtractOperationId(input);
                    Check(string.Equals(oracle, actual, StringComparison.Ordinal),
                        "BCL ExtractOperationId == System.Text.Json oracle for input: " + (input != null && input.Length < 80 ? input : (input == null ? "<null>" : "<long/deep>")));
                }
            });

            RunTest("F-MAJ-03.5 CSPRNG nonces and live E2E handshake/session still work with shared Contracts primitives and Host handshake service", () =>
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < 128; i++)
                {
                    string n = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                    Check(n.Length == 43 && PilCryptoPrimitives.DecodeNonce32(n).Length == 32 && seen.Add(n),
                        "CSPRNG Base64URL 32B nonce #" + i + " unique and canonical");
                }

                using (var chain = E2EChainContext.Open())
                {
                    IpcEnvelope auth = chain.Handshake();
                    Check(auth != null && PilMessageCodec.GetPayload<PilAuthResultPayload>(auth).Success && chain.AddIn.LastServerProofVerified,
                        "Live Host HandshakeService (ApplicationHost) + shared Contracts crypto works through opaque Bridge");
                    var reg = chain.RegisterReady();
                    Check(reg != null && reg.Accepted, "Live protected registration Ready with Contracts PilProtectedFrame");

                    PilBridgeSession hs = chain.HostServer.LastSession;
                    var cmdTask = hs.GetCadStatusAsync(true, CancellationToken.None);
                    IpcEnvelope innerCmd = chain.AddIn.ReadVerifiedInnerEnvelope(5000, out string err);
                    Check(innerCmd != null && innerCmd.MessageType == PilMessageTypes.PilGetCadStatus, "Live Host command protected in Contracts PilProtectedFrame reached AddIn");
                    var req = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(innerCmd);
                    chain.AddIn.SendProtectedDto(PilMessageTypes.PilGetCadStatusResponse, innerCmd.RequestId, new PilGetCadStatusResponsePayload
                    {
                        OperationId = req.OperationId, Status = PilOperationStatuses.Completed, ModelStateUnknown = false, CompletedUtc = DateTime.UtcNow.ToString("O")
                    });
                    Check(cmdTask.GetAwaiter().GetResult().Status == PilOperationStatuses.Completed, "Live response MAC verified on Host and operation Completed");
                }
            });
        }

        private static void CheckOptionalGuid(Type t, string propName)
        {
            string mt = MessageTypeForDto(t);
            object sample = BuildSample(t, true, 1, false);

            // 1. Omitted (null) allowed
            string jsonNull = MutateJsonField(sample, propName, obj => { obj[propName] = null; return null; });
            var nullRes = GetPayloadByType(mt, RawEnvelope(mt, jsonNull));
            Check(nullRes != null, t.Name + "." + propName + " null optional GUID accepted");

            // 2. Canonical lowercase allowed
            string goodGuid = NewLowerGuid();
            string jsonGood = MutateJsonField(sample, propName, obj => { obj[propName] = goodGuid; return null; });
            var goodRes = GetPayloadByType(mt, RawEnvelope(mt, jsonGood));
            PropertyInfo pi = t.GetProperty(propName);
            Check((string)pi.GetValue(goodRes, null) == goodGuid, t.Name + "." + propName + " canonical lowercase GUID accepted");

            // 3. Non-canonical / empty / non-GUID values when present rejected
            foreach (string bad in new[] { "", "   ", "not-guid", goodGuid.ToUpperInvariant(), Guid.Parse(goodGuid).ToString("N") })
            {
                string b = bad;
                string jsonBad = MutateJsonField(sample, propName, obj => { obj[propName] = b; return null; });
                AssertRejectedInvalidPayload(mt, jsonBad, t.Name + "." + propName + " optional present non-canonical rejected: '" + b + "'");
            }
        }

        private sealed class ChunkedReadStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _maxChunk;
            private int _position;

            public ChunkedReadStream(byte[] data, int maxChunk)
            {
                _data = data ?? throw new ArgumentNullException(nameof(data));
                _maxChunk = maxChunk > 0 ? maxChunk : 1;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return _data.Length; } }
            public override long Position
            {
                get { return _position; }
                set { throw new NotSupportedException(); }
            }

            public override void Flush() { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_position >= _data.Length) return 0;
                int toRead = Math.Min(count, Math.Min(_maxChunk, _data.Length - _position));
                Buffer.BlockCopy(_data, _position, buffer, offset, toRead);
                _position += toRead;
                return toRead;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<int>(cancellationToken);
                return Task.FromResult(Read(buffer, offset, count));
            }

            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

    }
}
