using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Core.AI;
using SolidPilot.Core.Context;

namespace SolidPilot.ApplicationHost.Context
{
    /// <summary>
    /// Official KIMI token-count adapter: POST {BaseUrl}/tokenizers/estimate-token-count
    /// (https://platform.kimi.ai/docs/api/estimate.md). Authorization Bearer from Credential Manager per request.
    /// Caches by SHA-256 of request payload + model (only hash and token count stored — never prompt text).
    /// Official docs describe endpoint result as an estimate ("Estimates..."), so IsEstimated = true.
    /// </summary>
    public sealed class KimiTokenEstimator : ITokenEstimator
    {
        private const int MaxCacheEntries = 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        // Models explicitly listed in official EstimateTokenRequest enum (https://platform.kimi.ai/docs/api/estimate.md).
        private static readonly HashSet<string> OfficialEstimateModels = new HashSet<string>(StringComparer.Ordinal)
        {
            "kimi-k3.1-pro",
            "kimi-k3.1-pro-highspeed",
            "kimi-k3",
            "kimi-k2.7-code",
            "kimi-k2.7-code-highspeed",
            "kimi-k2.6"
        };

        private readonly HttpClient _httpClient;
        private readonly KimiProviderOptions _options;
        private readonly Func<string> _apiKeyReader;
        private readonly ConcurrentDictionary<string, long> _cache = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _keyOrder = new ConcurrentQueue<string>();

        public KimiTokenEstimator(HttpClient httpClient, KimiProviderOptions options, Func<string> apiKeyReader = null)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _apiKeyReader = apiKeyReader ?? WindowsCredentialStore.ReadApiKey;
        }

        public string MethodName => "KimiOfficialEstimateTokenCountApi";

        public bool IsEstimated => true;

        public bool IncludesMessageFormatOverhead => true;

        public static bool IsSupportedByOfficialEndpoint(string model)
        {
            return model != null && OfficialEstimateModels.Contains(model.Trim());
        }

        public async Task<long> EstimateTokensAsync(string model, IReadOnlyList<LlmMessage> messages, CancellationToken cancellationToken)
        {
            string key = _apiKeyReader();
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new LlmProviderException(LlmErrorCategory.MissingApiKey, "API-ключ не настроен в Credential Manager для вызова token-count API.");
            }

            var wireMessages = new List<KimiMessageDto>();
            if (messages != null)
            {
                foreach (var m in messages)
                {
                    if (m == null) continue;
                    wireMessages.Add(new KimiMessageDto
                    {
                        Role = m.Role,
                        Content = m.Content ?? string.Empty,
                        ReasoningContent = m.Role == LlmRoles.Assistant ? m.ReasoningContent : null
                    });
                }
            }

            var reqDto = new EstimateTokenRequestDto { Model = model, Messages = wireMessages };
            byte[] bodyBytes = Serialize(reqDto);
            string cacheKey = (model ?? string.Empty) + ":" + Sha256Hex(bodyBytes);

            long cached;
            if (_cache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }

            using (var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_options.BaseUrl.TrimEnd('/') + "/tokenizers/estimate-token-count", UriKind.Absolute)))
            {
                req.Content = new ByteArrayContent(bodyBytes);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                TimeSpan timeout = TimeSpan.FromSeconds(Math.Min(60, Math.Max(5, _options.RequestTimeoutSeconds)));
                int statusCode = 0;
                byte[] respBytes = null;

                // Single linked CTS governs the entire HTTP lifecycle (send, headers and full body read) with the same timeout.
                using (var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    ioCts.CancelAfter(timeout);
                    try
                    {
                        using (HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ioCts.Token).ConfigureAwait(false))
                        {
                            statusCode = (int)resp.StatusCode;
                            using (Stream s = await resp.Content.ReadAsStreamAsync(ioCts.Token).ConfigureAwait(false))
                            {
                                using (var ms = new MemoryStream())
                                {
                                    byte[] buf = new byte[8192];
                                    while (true)
                                    {
                                        int n = await s.ReadAsync(buf, 0, buf.Length, ioCts.Token).ConfigureAwait(false);
                                        if (n == 0) break;
                                        ms.Write(buf, 0, n);
                                        if (ms.Length > 1024 * 1024) break; // response schema tiny; protect buffer
                                    }
                                    respBytes = ms.ToArray();
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // External/user cancellation keeps its own CancellationToken semantics and is never turned into an estimation failure.
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new OperationCanceledException(cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        // Internal estimator timeout only: mapped to existing provider Timeout error (budget layer handles it).
                        throw new LlmProviderException(LlmErrorCategory.Timeout, "Превышено время ожидания ответа token-count API (превышен таймаут операции оценки).");
                    }
                    catch (HttpRequestException ex)
                    {
                        // Network error or aborted body read; never include raw response content.
                        throw new LlmProviderException(LlmErrorCategory.Network, "Ошибка сети или чтения тела token-count API (" + ex.GetType().Name + ").");
                    }
                }

                if (statusCode < 200 || statusCode >= 300)
                {
                    string errType = TryReadErrorType(respBytes);
                    throw new LlmProviderException(
                        MapStatusToCategory(statusCode),
                        "Ошибка API подсчёта токенов (HTTP " + statusCode + (string.IsNullOrEmpty(errType) ? "" : ", " + errType) + ").",
                        statusCode);
                }

                EstimateTokenResponseDto parsed;
                try
                {
                    using (var ms = new MemoryStream(respBytes, false))
                    {
                        parsed = new DataContractJsonSerializer(typeof(EstimateTokenResponseDto)).ReadObject(ms) as EstimateTokenResponseDto;
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Некорректный JSON ответа token-count API.", statusCode);
                }

                if (parsed?.Data == null || parsed.Data.TotalTokens < 0)
                {
                    throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ token-count API не содержит корректного data.total_tokens.", statusCode);
                }

                AddToCache(cacheKey, parsed.Data.TotalTokens);
                return parsed.Data.TotalTokens;
            }
        }

        private void AddToCache(string key, long value)
        {
            if (_cache.TryAdd(key, value)) _keyOrder.Enqueue(key);
            while (_cache.Count > MaxCacheEntries && _keyOrder.TryDequeue(out string oldKey))
            {
                _cache.TryRemove(oldKey, out _);
            }
        }

        private static byte[] Serialize(object dto)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(dto.GetType()).WriteObject(ms, dto);
                return ms.ToArray();
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string TryReadErrorType(byte[] body)
        {
            try
            {
                using (var ms = new MemoryStream(body, false))
                {
                    var e = new DataContractJsonSerializer(typeof(EstimateErrorEnvelope)).ReadObject(ms) as EstimateErrorEnvelope;
                    string t = e?.Error?.Type;
                    return string.IsNullOrEmpty(t) ? null : (t.Length > 60 ? t.Substring(0, 60) : t);
                }
            }
            catch { return null; }
        }

        private static LlmErrorCategory MapStatusToCategory(int status)
        {
            switch (status)
            {
                case 401: return LlmErrorCategory.Authentication;
                case 403: return LlmErrorCategory.PermissionDenied;
                case 404: return LlmErrorCategory.ModelOrEndpointNotFound;
                case 429: return LlmErrorCategory.RateLimitOrQuota;
                case 400: return LlmErrorCategory.InvalidRequest;
                case 500:
                case 502:
                case 503:
                case 504: return LlmErrorCategory.ServerError;
                default: return LlmErrorCategory.HttpError;
            }
        }

        [DataContract]
        private sealed class EstimateTokenRequestDto
        {
            [DataMember(Name = "model", Order = 1)]
            public string Model { get; set; }

            [DataMember(Name = "messages", Order = 2)]
            public List<KimiMessageDto> Messages { get; set; }
        }

        [DataContract]
        private sealed class EstimateTokenResponseDto
        {
            [DataMember(Name = "data")]
            public EstimateTokenDataDto Data { get; set; }
        }

        [DataContract]
        private sealed class EstimateTokenDataDto
        {
            [DataMember(Name = "total_tokens")]
            public long TotalTokens { get; set; }
        }

        [DataContract]
        private sealed class EstimateErrorEnvelope
        {
            [DataMember(Name = "error")]
            public EstimateErrorInner Error { get; set; }
        }

        [DataContract]
        private sealed class EstimateErrorInner
        {
            [DataMember(Name = "type")]
            public string Type { get; set; }
        }
    }
}
