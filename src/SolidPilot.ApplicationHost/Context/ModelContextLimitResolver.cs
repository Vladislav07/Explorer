using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.Core.AI;

namespace SolidPilot.ApplicationHost.Context
{
    public sealed class ModelContextLimitInfo
    {
        public string Model { get; set; }

        public bool IsModelKnown { get; set; }

        public long? ContextLimitTokens { get; set; }

        public string Source { get; set; }

        public string Status { get; set; }
    }

    /// <summary>
    /// Resolves context window limit for the EXACT model ID from separate per-model sources.
    /// Never reuses one model's limit for another model (no family-prefix inheritance).
    ///
    /// Precedence:
    ///  1. Explicit runtime per-model override SOLIDPILOT_MODEL_CONTEXT_LIMITS (non-secret JSON, mainly tests/custom deployment).
    ///  2. Explicit per-model ModelContextLimits in kimi-settings.json.
    ///  3. Per-model context_length returned by KIMI API GET /models (cached from ValidateConnectionAsync).
    ///  4. Built-in exact-ID table with official numeric values from pricing docs (1048576 K3 / 262144 K2, source URL included).
    /// </summary>
    public sealed class ModelContextLimitResolver
    {
        private const string PricingDocsUrl = "https://platform.kimi.ai/docs/pricing/chat.md";

        private static readonly Dictionary<string, KeyValuePair<long, string>> DocumentedOfficialModels =
            new Dictionary<string, KeyValuePair<long, string>>(StringComparer.Ordinal)
            {
                { "kimi-k3.1-pro", new KeyValuePair<long, string>(1048576L, PricingDocsUrl + " ('All K3 series models support a 1,048,576-token context window')") },
                { "kimi-k3.1-pro-highspeed", new KeyValuePair<long, string>(1048576L, PricingDocsUrl + " ('All K3 series models support a 1,048,576-token context window'; K3.1 Pro Highspeed same parameters)") },
                { "kimi-k3", new KeyValuePair<long, string>(1048576L, PricingDocsUrl + " ('All K3 series models support a 1,048,576-token context window')") },
                { "kimi-k2.7-code", new KeyValuePair<long, string>(262144L, PricingDocsUrl + " ('All K2 series models support a 262,144-token context window'; deprecated per docs/models.md)") },
                { "kimi-k2.7-code-highspeed", new KeyValuePair<long, string>(262144L, PricingDocsUrl + " ('All K2 series models support a 262,144-token context window'; deprecated per docs/models.md)") },
                { "kimi-k2.6", new KeyValuePair<long, string>(262144L, PricingDocsUrl + " ('All K2 series models support a 262,144-token context window'; deprecated per docs/models.md)") }
            };

        private readonly ConcurrentDictionary<string, long> _apiContextLengths =
            new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _apiKnownModelIds =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        private readonly KimiProviderOptions _options;
        private readonly object _envCacheLock = new object();
        private string _lastEnvRaw;
        private Dictionary<string, long> _lastEnvMap;

        public ModelContextLimitResolver(KimiProviderOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public void UpdateFromApiModels(IReadOnlyList<LlmModelInfo> models)
        {
            if (models == null) return;
            foreach (var m in models)
            {
                if (m == null || string.IsNullOrWhiteSpace(m.Id)) continue;
                string id = m.Id.Trim();
                _apiContextLengths[id] = m.ContextLength;
                _apiKnownModelIds[id] = 0;
            }
        }

        public ModelContextLimitInfo Resolve(string modelId)
        {
            string model = (modelId ?? string.Empty).Trim();
            if (model.Length == 0)
            {
                return Unknown("", "Model ID is empty");
            }

            // 1. Explicit env override per exact model ID (non-secret).
            Dictionary<string, long> envMap = GetEnvOverrides();
            long envVal;
            if (envMap != null && TryGetExact(envMap, model, out envVal))
            {
                return new ModelContextLimitInfo
                {
                    Model = model,
                    IsModelKnown = true,
                    ContextLimitTokens = envVal > 0 ? (long?)envVal : null,
                    Source = "Explicit runtime override SOLIDPILOT_MODEL_CONTEXT_LIMITS",
                    Status = envVal > 0 ? "ExplicitOverride" : "MissingLimitInfo"
                };
            }

            // 2. Explicit per-model config in kimi-settings.json.
            long fileVal;
            if (_options.ModelContextLimits != null && TryGetExact(_options.ModelContextLimits, model, out fileVal))
            {
                return new ModelContextLimitInfo
                {
                    Model = model,
                    IsModelKnown = true,
                    ContextLimitTokens = fileVal > 0 ? (long?)fileVal : null,
                    Source = "Explicit ModelContextLimits in kimi-settings.json",
                    Status = fileVal > 0 ? "ConfiguredExplicit" : "MissingLimitInfo"
                };
            }

            // 3. Exact model entry from API GET /models cache.
            long apiVal;
            if (TryGetExactLong(_apiContextLengths, model, out apiVal))
            {
                if (apiVal > 0)
                {
                    return new ModelContextLimitInfo
                    {
                        Model = model,
                        IsModelKnown = true,
                        ContextLimitTokens = apiVal,
                        Source = "KIMI API GET /models (context_length)",
                        Status = "VerifiedByApi"
                    };
                }

                // API knows this model, but did not supply a positive context_length -> check documented fallback only for exact ID.
                KeyValuePair<long, string> docFallback;
                if (TryGetExactKv(DocumentedOfficialModels, model, out docFallback))
                {
                    return DocResult(model, docFallback);
                }

                return new ModelContextLimitInfo
                {
                    Model = model,
                    IsModelKnown = true,
                    ContextLimitTokens = null,
                    Source = "KIMI API GET /models returned context_length <= 0 or missing",
                    Status = "MissingLimitInfo"
                };
            }

            // 4. Built-in official documented exact-model reference.
            KeyValuePair<long, string> docPair;
            if (TryGetExactKv(DocumentedOfficialModels, model, out docPair))
            {
                return DocResult(model, docPair);
            }

            // Known by ID from /models list (if somehow dictionary lacked value) counts as known, else unknown model.
            if (TryGetExactByte(_apiKnownModelIds, model))
            {
                return new ModelContextLimitInfo
                {
                    Model = model,
                    IsModelKnown = true,
                    ContextLimitTokens = null,
                    Source = "Present in KIMI API GET /models but no context_length",
                    Status = "MissingLimitInfo"
                };
            }

            return Unknown(model, "Model ID is not in API /models cache, explicit ModelContextLimits config, or documented official KIMI model table");
        }

        private Dictionary<string, long> GetEnvOverrides()
        {
            string raw = Environment.GetEnvironmentVariable("SOLIDPILOT_MODEL_CONTEXT_LIMITS");
            if (string.IsNullOrWhiteSpace(raw)) return null;

            lock (_envCacheLock)
            {
                if (string.Equals(raw, _lastEnvRaw, StringComparison.Ordinal)) return _lastEnvMap;

                try
                {
                    var settings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
                    using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw), false))
                    {
                        var ser = new DataContractJsonSerializer(typeof(Dictionary<string, long>), settings);
                        var map = ser.ReadObject(ms) as Dictionary<string, long>;
                        _lastEnvRaw = raw;
                        _lastEnvMap = map;
                        return map;
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Write("context_limits_env_parse_failed", ex.GetType().Name, null, null);
                    _lastEnvRaw = raw;
                    _lastEnvMap = null;
                    return null;
                }
            }
        }

        private static ModelContextLimitInfo DocResult(string model, KeyValuePair<long, string> pair)
        {
            return new ModelContextLimitInfo
            {
                Model = model,
                IsModelKnown = true,
                ContextLimitTokens = pair.Key,
                Source = pair.Value,
                Status = "DocumentedOfficial"
            };
        }

        private static ModelContextLimitInfo Unknown(string model, string source)
        {
            return new ModelContextLimitInfo
            {
                Model = model,
                IsModelKnown = false,
                ContextLimitTokens = null,
                Source = source,
                Status = "UnknownModel"
            };
        }

        private static bool TryGetExact(Dictionary<string, long> map, string key, out long value)
        {
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.Ordinal)) { value = kv.Value; return true; }
            }
            value = 0;
            return false;
        }

        private static bool TryGetExactLong(ConcurrentDictionary<string, long> map, string key, out long value)
        {
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.Ordinal)) { value = kv.Value; return true; }
            }
            value = 0;
            return false;
        }

        private static bool TryGetExactByte(ConcurrentDictionary<string, byte> map, string key)
        {
            foreach (var k in map.Keys)
            {
                if (string.Equals(k, key, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool TryGetExactKv(Dictionary<string, KeyValuePair<long, string>> map, string key, out KeyValuePair<long, string> value)
        {
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.Ordinal)) { value = kv.Value; return true; }
            }
            value = default(KeyValuePair<long, string>);
            return false;
        }
    }
}
