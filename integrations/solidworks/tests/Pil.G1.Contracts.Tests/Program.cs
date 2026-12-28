using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Core.Integration;
using CoreOperationStatuses = SolidPilot.Core.Integration.PilOperationStatuses;
using PilOperationStatuses = SolidPilot.Contracts.Pil.PilOperationStatuses;

namespace Pil.G1.Contracts.Tests
{
    internal static class Program
    {
        private static readonly UTF8Encoding StrictUtf8NoBom = new UTF8Encoding(false, true);
        private static readonly List<string> Failures = new List<string>();
        private static int _passedCount;
        private static int _failedCount;
        private static string _currentGroup = "";

        private const string RichText =
            "Кириллица \"кавычки\" и 'апостроф'\nСтрока LF\r\nСтрока CRLF\tТабуляция\\Путь\\Файл <> & % @ # $ ^ { } [ ] / ; += | ~ ! ?" +
            "\r\nЮникод: 😀漢字🚀 Конец";

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            // G-3 DB safety guard: set SOLIDPILOT_DB_PATH to a brand-new temp file BEFORE any DB code runs,
            // never to the user's real DB. Every G-3 test uses its own verified %TEMP% GUID folder as well.
            string userDbDefaultPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidPilot", "solidpilot.db");
            long? userDbLengthBefore = File.Exists(userDbDefaultPath) ? (long?)new FileInfo(userDbDefaultPath).Length : null;
            DateTime? userDbLastWriteBefore = File.Exists(userDbDefaultPath) ? (DateTime?)File.GetLastWriteTimeUtc(userDbDefaultPath) : null;

            string guardDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string guardDbPath = Path.Combine(guardDir, "guard.db");
            string previousEnvDbPath = Environment.GetEnvironmentVariable("SOLIDPILOT_DB_PATH");
            Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", guardDbPath);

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

            // Restore environment and verify the user's real DB (if any) was never modified.
            Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", previousEnvDbPath);
            SqliteConnection.ClearAllPools();
            RunTest("User default DB (%LOCALAPPDATA%\\SolidPilot\\solidpilot.db) was never modified during runner", () =>
            {
                bool stillSame = userDbLengthBefore == null
                    ? !File.Exists(userDbDefaultPath)
                    : (File.Exists(userDbDefaultPath)
                        && new FileInfo(userDbDefaultPath).Length == userDbLengthBefore.Value
                        && File.GetLastWriteTimeUtc(userDbDefaultPath) == userDbLastWriteBefore.Value);
                Check(stillSame, "Default user SQLite DB untouched (length and last-write UTC unchanged / still absent)");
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
