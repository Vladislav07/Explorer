using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;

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

            RunGroup("1. Registry and separation from UI IPC types", TestRegistryAndUiSeparation);
            RunGroup("2. PreAuth whitelist (IsPreAuthAllowed)", TestPreAuthWhitelist);
            RunGroup("3. Direction tables (IsDirectionAllowed)", TestDirectionTables);
            RunGroup("4. Status and state constants", TestConstants);
            RunGroup("5. Structural DTO invariants (DataContract, no IsMutating, no forbidden types)", TestStructuralInvariants);
            RunGroup("6. DTO serialization round-trips (all 14 DTOs, nullable edge cases, UTF-8 no BOM)", TestAllDtoRoundTrips);
            RunGroup("7. PilMessageCodec independence and negative validation", TestCodecIndependenceAndValidation);
            RunGroup("8. Framing IpcFraming in-memory cases (partial, EOF, oversize, version, payload mismatch)", TestFramingCases);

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
            RunRoundTripTest("PilPingRequestPayload empty string and null optional", PilMessageTypes.PilPing,
                new PilPingRequestPayload { Message = "" });

            RunRoundTripTest("PilPingResponsePayload Bridge role", PilMessageTypes.PilPingResponse,
                new PilPingResponsePayload { Echo = RichText, ResponderRole = "Bridge", RespondedUtc = ts, SenderTimestampUtc = ts });
            RunRoundTripTest("PilPingResponsePayload AddIn role", PilMessageTypes.PilPingResponse,
                new PilPingResponsePayload { Echo = "", ResponderRole = "AddIn", RespondedUtc = ts });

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
