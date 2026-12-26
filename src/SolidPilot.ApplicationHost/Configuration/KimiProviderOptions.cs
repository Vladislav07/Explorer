using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using SolidPilot.ApplicationHost.Diagnostics;

namespace SolidPilot.ApplicationHost.Configuration
{
    /// <summary>
    /// Non-secret diagnostics of settings loading (path, JSON read result, mode source and normalization).
    /// Never stores file content or values of other settings.
    /// </summary>
    public sealed class SettingsLoadDiagnostics
    {
        public string SettingsFilePath { get; set; }
        public string JsonReadStatus { get; set; } // "Ok" | "FileNotFound" | "ReadError"
        public string JsonReadReason { get; set; } // safe reason text without JSON values (only for ReadError)
        public string TokenEstimationModeSource { get; set; } // "Default" | "JSON" | "Environment"
        public string TokenEstimationModeRawValue { get; set; } // non-empty applied value before normalization
        public bool TokenEstimationModeNormalized { get; set; } // true if unrecognized value was normalized to Auto
        public string TokenEstimationModeFinal { get; set; } // "Local" | "Remote" | "Auto"

        public string ToLogSummary()
        {
            string jsonPart = JsonReadStatus;
            if (JsonReadStatus == "ReadError")
            {
                jsonPart += "(reason=" + (JsonReadReason ?? "Error") + ";defaultsApplied=True)";
            }

            // Source and final mode form an untruncated tail; only an excessively long path is shortened to fit limits.
            string tail = ";modeSource=" + TokenEstimationModeSource + ";mode=" + TokenEstimationModeFinal +
                (TokenEstimationModeNormalized ? ";normalized=True" : string.Empty);
            string jsonMiddle = ";json=" + jsonPart;
            string pathValue = SettingsFilePath ?? string.Empty;
            int maxPathChars = 290 - tail.Length - jsonMiddle.Length - 5;
            if (maxPathChars < pathValue.Length && maxPathChars > 10)
            {
                pathValue = pathValue.Substring(0, maxPathChars - 3) + "...";
            }

            return "path=" + pathValue + jsonMiddle + tail;
        }
    }

    /// <summary>
    /// Non-secret Kimi provider configuration. Loaded from %LOCALAPPDATA%\SolidPilot\kimi-settings.json
    /// with non-secret environment overrides for testing. Secrets are never stored here.
    /// </summary>
    public sealed class KimiProviderOptions
    {
        public const string DefaultBaseUrl = "https://api.moonshot.ai/v1";
        public const string DefaultModel = "kimi-k3.1-pro";

        public string BaseUrl { get; set; } = DefaultBaseUrl;

        public string DefaultModelId { get; set; } = DefaultModel;

        public int RequestTimeoutSeconds { get; set; } = 180;

        public int MaxCompletionTokens { get; set; } = 8192;

        // Legacy message-count cap (parsed for settings-file compatibility; context selection now uses token budget).
        public int MaxContextMessages { get; set; } = 24;

        // Token-based context budget settings (non-secret):
        // Mode: Auto (official API when supported model + key present, else local conservative), Local, Remote.
        public string TokenEstimationMode { get; set; } = "Auto";

        // Configurable safety reserve subtracted once from ModelContextLimit alongside MaxCompletionTokens.
        public int TokenSafetyReserveTokens { get; set; } = 1024;

        // Explicit per-model context limits in tokens (never global shared limit). Exact model IDs as keys.
        public Dictionary<string, long> ModelContextLimits { get; set; } = new Dictionary<string, long>();

        // Optional explicit reasoning_effort (low/high/max). Null omits field and uses API default.
        public string ReasoningEffort { get; set; }

        public SettingsLoadDiagnostics LoadDiagnostics { get; private set; }

        public TimeSpan RequestTimeout => TimeSpan.FromSeconds(Math.Max(1, RequestTimeoutSeconds));

        public static KimiProviderOptions Load()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidPilot");
            string path = Path.Combine(dir, "kimi-settings.json");
            var options = LoadFromFile(path);
            LogLoadDiagnostics(options.LoadDiagnostics);
            return options;
        }

        // Internal testable entry point: explicit file path and environment reader; writes nothing to disk/logs.
        internal static KimiProviderOptions LoadFromFile(string settingsFilePath, Func<string, string> environmentReader = null)
        {
            var options = new KimiProviderOptions();
            var diag = new SettingsLoadDiagnostics
            {
                SettingsFilePath = settingsFilePath,
                TokenEstimationModeSource = "Default"
            };
            options.LoadDiagnostics = diag;

            if (File.Exists(settingsFilePath))
            {
                try
                {
                    string jsonText;
                    using (var fs = new FileStream(settingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var reader = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        // StreamReader consumes UTF-8 BOM if present; re-encoding with UTF8Encoding(false) guarantees BOM-free bytes.
                        jsonText = reader.ReadToEnd();
                    }

                    SettingsFile sf = null;
                    if (!string.IsNullOrWhiteSpace(jsonText))
                    {
                        var settings = new DataContractJsonSerializer(typeof(SettingsFile), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                        byte[] cleanUtf8 = new UTF8Encoding(false).GetBytes(jsonText);
                        using (var ms = new MemoryStream(cleanUtf8, false))
                        {
                            sf = settings.ReadObject(ms) as SettingsFile;
                        }
                    }

                    if (sf == null)
                    {
                        diag.JsonReadStatus = "ReadError";
                        diag.JsonReadReason = "JSON file empty";
                    }
                    else
                    {
                        diag.JsonReadStatus = "Ok";
                        if (!string.IsNullOrWhiteSpace(sf.BaseUrl)) options.BaseUrl = sf.BaseUrl.Trim();
                        if (!string.IsNullOrWhiteSpace(sf.Model)) options.DefaultModelId = sf.Model.Trim();
                        if (sf.RequestTimeoutSeconds.HasValue) options.RequestTimeoutSeconds = sf.RequestTimeoutSeconds.Value;
                        if (sf.MaxCompletionTokens.HasValue) options.MaxCompletionTokens = sf.MaxCompletionTokens.Value;
                        if (sf.MaxContextMessages.HasValue) options.MaxContextMessages = sf.MaxContextMessages.Value;
                        options.ReasoningEffort = sf.ReasoningEffort;
                        if (!string.IsNullOrWhiteSpace(sf.TokenEstimationMode))
                        {
                            options.TokenEstimationMode = sf.TokenEstimationMode.Trim();
                            diag.TokenEstimationModeSource = "JSON";
                            diag.TokenEstimationModeRawValue = options.TokenEstimationMode;
                        }
                        if (sf.TokenSafetyReserveTokens.HasValue) options.TokenSafetyReserveTokens = sf.TokenSafetyReserveTokens.Value;
                        if (sf.ModelContextLimits != null) options.ModelContextLimits = sf.ModelContextLimits;
                    }
                }
                catch (Exception ex)
                {
                    // Non-fatal: JSON values stay at defaults; environment overrides below still apply.
                    // Log only exception types (never ex.Message, which can contain offending JSON values).
                    diag.JsonReadStatus = "ReadError";
                    string innerName = ex.InnerException != null ? "/" + ex.InnerException.GetType().Name : string.Empty;
                    diag.JsonReadReason = "Deserialize failed (" + ex.GetType().Name + innerName + ")";
                }
            }
            else
            {
                diag.JsonReadStatus = "FileNotFound";
            }

            // Non-secret environment overrides (never read API keys from environment).
            Func<string, string> getEnv = environmentReader ?? (Func<string, string>)Environment.GetEnvironmentVariable;
            string envUrl = getEnv("SOLIDPILOT_KIMI_BASE_URL");
            if (!string.IsNullOrWhiteSpace(envUrl)) options.BaseUrl = envUrl.Trim();

            string envModel = getEnv("SOLIDPILOT_KIMI_MODEL");
            if (!string.IsNullOrWhiteSpace(envModel)) options.DefaultModelId = envModel.Trim();

            string envEstMode = getEnv("SOLIDPILOT_TOKEN_ESTIMATOR_MODE");
            if (!string.IsNullOrWhiteSpace(envEstMode))
            {
                options.TokenEstimationMode = envEstMode.Trim();
                diag.TokenEstimationModeSource = "Environment";
                diag.TokenEstimationModeRawValue = options.TokenEstimationMode;
            }
            string envSafety = getEnv("SOLIDPILOT_TOKEN_SAFETY_RESERVE");
            int safetyVal;
            if (!string.IsNullOrWhiteSpace(envSafety) && int.TryParse(envSafety, out safetyVal) && safetyVal >= 0) options.TokenSafetyReserveTokens = safetyVal;

            string envTimeout = getEnv("SOLIDPILOT_KIMI_TIMEOUT_SECONDS");
            int timeoutSeconds;
            if (!string.IsNullOrWhiteSpace(envTimeout) && int.TryParse(envTimeout, out timeoutSeconds) && timeoutSeconds > 0)
            {
                options.RequestTimeoutSeconds = timeoutSeconds;
            }

            if (string.IsNullOrWhiteSpace(options.BaseUrl)) options.BaseUrl = DefaultBaseUrl;
            options.BaseUrl = options.BaseUrl.TrimEnd('/');

            if (options.RequestTimeoutSeconds <= 0) options.RequestTimeoutSeconds = 180;
            if (options.MaxCompletionTokens <= 0) options.MaxCompletionTokens = 8192;
            if (options.TokenSafetyReserveTokens < 0) options.TokenSafetyReserveTokens = 1024;
            string rawMode = options.TokenEstimationMode ?? "Auto";
            string mode = rawMode.ToLowerInvariant();
            if (mode != "local" && mode != "remote" && mode != "auto")
            {
                diag.TokenEstimationModeNormalized = true;
                mode = "auto";
            }
            options.TokenEstimationMode = mode == "local" ? "Local" : (mode == "remote" ? "Remote" : "Auto");
            diag.TokenEstimationModeFinal = options.TokenEstimationMode;
            if (options.ModelContextLimits == null) options.ModelContextLimits = new Dictionary<string, long>();

            return options;
        }

        private static void LogLoadDiagnostics(SettingsLoadDiagnostics diag)
        {
            string summary = diag.ToLogSummary();
            Console.WriteLine("[Host] Settings configuration: " + summary);
            string eventName = diag.JsonReadStatus == "ReadError" ? "settings_load_json_error" : "settings_loaded";
            DiagnosticLogger.Write(eventName, diag.TokenEstimationModeFinal, null, summary);
        }

        public static bool IsValidBaseUrl(string baseUrl, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri uri))
            {
                error = "BaseUrl должен быть абсолютным URL.";
                return false;
            }

            if (uri.Scheme == Uri.UriSchemeHttps)
            {
                return true;
            }

            // Plain HTTP allowed only for loopback mock/local tests — never send Bearer secrets over network HTTP.
            if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            {
                return true;
            }

            error = "BaseUrl должен использовать HTTPS (HTTP разрешён только для localhost при тестировании).";
            return false;
        }

        [DataContract]
        private sealed class SettingsFile
        {
            [DataMember(Name = "BaseUrl")]
            public string BaseUrl { get; set; }

            [DataMember(Name = "Model")]
            public string Model { get; set; }

            [DataMember(Name = "RequestTimeoutSeconds")]
            public int? RequestTimeoutSeconds { get; set; }

            [DataMember(Name = "MaxCompletionTokens")]
            public int? MaxCompletionTokens { get; set; }

            [DataMember(Name = "MaxContextMessages")]
            public int? MaxContextMessages { get; set; }

            [DataMember(Name = "ReasoningEffort")]
            public string ReasoningEffort { get; set; }

            [DataMember(Name = "TokenEstimationMode")]
            public string TokenEstimationMode { get; set; }

            [DataMember(Name = "TokenSafetyReserveTokens")]
            public int? TokenSafetyReserveTokens { get; set; }

            [DataMember(Name = "ModelContextLimits")]
            public Dictionary<string, long> ModelContextLimits { get; set; }
        }
    }
}
