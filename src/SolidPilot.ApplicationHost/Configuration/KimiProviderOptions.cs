using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace SolidPilot.ApplicationHost.Configuration
{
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

        // Bounded context policy: maximum number of recent non-system messages sent to the model.
        public int MaxContextMessages { get; set; } = 24;

        // Optional explicit reasoning_effort (low/high/max). Null omits field and uses API default.
        public string ReasoningEffort { get; set; }

        public TimeSpan RequestTimeout => TimeSpan.FromSeconds(Math.Max(1, RequestTimeoutSeconds));

        public static KimiProviderOptions Load()
        {
            var options = new KimiProviderOptions();
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidPilot");
            string path = Path.Combine(dir, "kimi-settings.json");

            if (File.Exists(path))
            {
                try
                {
                    var settings = new DataContractJsonSerializer(typeof(SettingsFile));
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var sf = settings.ReadObject(fs) as SettingsFile;
                        if (sf != null)
                        {
                            if (!string.IsNullOrWhiteSpace(sf.BaseUrl)) options.BaseUrl = sf.BaseUrl.Trim();
                            if (!string.IsNullOrWhiteSpace(sf.Model)) options.DefaultModelId = sf.Model.Trim();
                            if (sf.RequestTimeoutSeconds.HasValue) options.RequestTimeoutSeconds = sf.RequestTimeoutSeconds.Value;
                            if (sf.MaxCompletionTokens.HasValue) options.MaxCompletionTokens = sf.MaxCompletionTokens.Value;
                            if (sf.MaxContextMessages.HasValue) options.MaxContextMessages = sf.MaxContextMessages.Value;
                            options.ReasoningEffort = sf.ReasoningEffort;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Non-fatal: fall back to defaults and note technical error type only.
                    Console.WriteLine("[Host] Warning: could not read non-secret settings file (" + ex.GetType().Name + "); using defaults.");
                }
            }

            // Non-secret environment overrides (never read API keys from environment).
            string envUrl = Environment.GetEnvironmentVariable("SOLIDPILOT_KIMI_BASE_URL");
            if (!string.IsNullOrWhiteSpace(envUrl)) options.BaseUrl = envUrl.Trim();

            string envModel = Environment.GetEnvironmentVariable("SOLIDPILOT_KIMI_MODEL");
            if (!string.IsNullOrWhiteSpace(envModel)) options.DefaultModelId = envModel.Trim();

            string envTimeout = Environment.GetEnvironmentVariable("SOLIDPILOT_KIMI_TIMEOUT_SECONDS");
            int timeoutSeconds;
            if (!string.IsNullOrWhiteSpace(envTimeout) && int.TryParse(envTimeout, out timeoutSeconds) && timeoutSeconds > 0)
            {
                options.RequestTimeoutSeconds = timeoutSeconds;
            }

            if (string.IsNullOrWhiteSpace(options.BaseUrl)) options.BaseUrl = DefaultBaseUrl;
            options.BaseUrl = options.BaseUrl.TrimEnd('/');

            if (options.RequestTimeoutSeconds <= 0) options.RequestTimeoutSeconds = 180;
            if (options.MaxCompletionTokens <= 0) options.MaxCompletionTokens = 8192;
            if (options.MaxContextMessages <= 0) options.MaxContextMessages = 24;

            return options;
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
        }
    }
}
