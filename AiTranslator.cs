using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ContextTranslateDesktop
{
    public class AiTranslator : IDisposable
    {
        private const int MaxCacheSize = 400;

        private static readonly string[] GeminiModels =
        {
            "gemini-3.1-flash-lite",
            "gemini-3.5-flash-lite",
            "gemini-3-flash-preview",
            "gemini-3.6-flash",
            "gemini-3.8-flash"
        };
        private static readonly string[] OpenAiModels = { "gpt-4o-mini", "gpt-4.1-mini" };
        private static readonly string[] OpenRouterModels =
        {
            "google/gemini-2.0-flash-exp:free",
            "meta-llama/llama-3.3-70b-instruct:free",
            "openai/gpt-4o-mini"
        };
        private static readonly string[] GroqModels = { "llama-3.3-70b-versatile", "llama-3.1-8b-instant" };
        private static readonly string[] DeepSeekModels = { "deepseek-chat" };
        private static readonly string[] ClaudeModels = { "claude-3-5-haiku-latest", "claude-3-5-sonnet-latest" };
        private static readonly string[] XaiModels = { "grok-2-latest", "grok-beta" };

        private static readonly Regex RetryDelayRegex = new("\"retryDelay\"\\s*:\\s*\"(\\d+)s\"", RegexOptions.Compiled);
        private static readonly Regex WordSplitRegex = new(@"\s+", RegexOptions.Compiled);

        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
        private readonly ContextStore _store;
        private readonly ConcurrentDictionary<string, long> _cooldownUntil = new();
        private readonly ConcurrentDictionary<string, bool> _thinkingUnsupported = new();
        private readonly object _cacheLock = new();
        private readonly LinkedList<string> _cacheOrder = new();
        private readonly Dictionary<string, TranslationResult> _cache = new();

        public string ActiveModel { get; private set; } = "";
        public event Action<string>? OnActiveModelChanged;

        public AiTranslator(ContextStore store)
        {
            _store = store;
        }

        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _cache.Clear();
                _cacheOrder.Clear();
            }
        }

        private static string? GetRetryAfterSeconds(HttpResponseMessage resp) =>
            resp.Headers.RetryAfter?.Delta is { } d ? ((int)d.TotalSeconds).ToString() : null;

        public static AiProvider ResolveProvider(AiProvider selected, string apiKey)
        {
            if (selected != AiProvider.Auto) return selected;
            string k = apiKey.Trim();
            if (k.StartsWith("sk-ant-")) return AiProvider.Claude;
            if (k.StartsWith("sk-or-")) return AiProvider.OpenRouter;
            if (k.StartsWith("gsk_")) return AiProvider.Groq;
            if (k.StartsWith("xai-")) return AiProvider.XAI;
            if (k.StartsWith("AIza") || k.StartsWith("AQ.")) return AiProvider.Gemini;
            if (k.StartsWith("sk-")) return AiProvider.OpenAI;
            return AiProvider.Gemini;
        }

        private static string[] ModelsFor(AiProvider provider, string customModel) => provider switch
        {
            AiProvider.Gemini or AiProvider.Auto => GeminiModels,
            AiProvider.OpenAI => OpenAiModels,
            AiProvider.OpenRouter => OpenRouterModels,
            AiProvider.Groq => GroqModels,
            AiProvider.DeepSeek => DeepSeekModels,
            AiProvider.Claude => ClaudeModels,
            AiProvider.XAI => XaiModels,
            AiProvider.Custom => customModel
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .DefaultIfEmpty("gpt-4o-mini")
                .ToArray(),
            _ => GeminiModels
        };

        public static bool IsShortPhraseForSynonyms(string text)
        {
            string clean = text.Trim();
            if (string.IsNullOrEmpty(clean)) return false;
            if (clean.Contains('\n')) return false;
            int wordCount = WordSplitRegex.Split(clean).Length;
            return wordCount <= 4 && clean.Length <= 48;
        }

        public async Task<TranslationResult> TranslateAsync(string text)
        {
            var s = _store.Settings;
            string apiKey = s.ApiKey.Trim();
            bool useFree = string.IsNullOrEmpty(apiKey) || s.UseFreeTranslation;

            string src = s.SourceLang;
            string dst = s.TargetLang;
            string glossaryId = useFree ? "free" : _store.Glossaries.ActiveId;
            bool wantSynonyms = s.EnableSynonyms && IsShortPhraseForSynonyms(text);

            string cacheKey = $"{(useFree ? "FREE" : "AI")}|{src}|{dst}|{glossaryId}|{(wantSynonyms ? "SYN" : "TXT")}|{text.Trim()}";
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(cacheKey, out var cached))
                {
                    _cacheOrder.Remove(cacheKey);
                    _cacheOrder.AddLast(cacheKey);
                    return new TranslationResult
                    {
                        Translation = cached.Translation,
                        Synonyms = new List<string>(cached.Synonyms),
                        ModelUsed = cached.ModelUsed,
                        FromCache = true
                    };
                }
            }

            TranslationResult parsed;
            if (useFree)
            {
                parsed = await TranslateFreeWithFallbackAsync(text, src, dst, wantSynonyms, isFallbackFromAi: false);
                ActiveModel = parsed.ModelUsed;
                OnActiveModelChanged?.Invoke(ActiveModel);
            }
            else
            {
                try
                {
                    var provider = ResolveProvider(s.Provider, apiKey);
                    string ctx = _store.BuildContextPrompt();
                    string prompt = BuildPrompt(src, dst, text, ctx, wantSynonyms);

                    var (usedModel, rawReply) = await ExecuteWithFallbackAsync(provider, apiKey, prompt, s.CustomBaseUrl, s.CustomModel);
                    parsed = ParseResponse(rawReply, wantSynonyms);
                    parsed.ModelUsed = usedModel;
                }
                catch (Exception ex) when (ShouldFallbackToFree(ex))
                {
                    parsed = await TranslateFreeWithFallbackAsync(text, src, dst, wantSynonyms, isFallbackFromAi: true);
                    ActiveModel = parsed.ModelUsed;
                    OnActiveModelChanged?.Invoke(ActiveModel);
                }
            }

            if (!string.IsNullOrWhiteSpace(parsed.Translation))
            {
                _store.AddHistory(text, parsed.Translation);
                lock (_cacheLock)
                {
                    if (!_cache.ContainsKey(cacheKey))
                    {
                        _cache[cacheKey] = parsed;
                        _cacheOrder.AddLast(cacheKey);
                        while (_cacheOrder.Count > MaxCacheSize)
                        {
                            var oldest = _cacheOrder.First!.Value;
                            _cacheOrder.RemoveFirst();
                            _cache.Remove(oldest);
                        }
                    }
                }
            }

            return parsed;
        }

        private static bool ShouldFallbackToFree(Exception ex)
        {
            string msg = ex.Message;
            return msg.Contains("429", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("503", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("404", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Không gọi được model", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<TranslationResult> TranslateFreeWithFallbackAsync(
            string text, string srcLang, string dstLang, bool wantSynonyms, bool isFallbackFromAi)
        {
            string sl = ContextStore.GetLangCode(srcLang);
            string tl = ContextStore.GetLangCode(dstLang);
            string cleanText = text.Trim();

            var providers = new List<(string Key, string Name, Func<Task<TranslationResult>> Call)>
            {
                ("free:google_gtx", "Google Free", () => CallGoogleFreeGtxAsync(cleanText, sl, tl, wantSynonyms)),
                ("free:google_c5", "Google Free (dự phòng)", () => CallGoogleFreeClients5Async(cleanText, sl, tl))
            };

            if (!sl.Equals("auto", StringComparison.OrdinalIgnoreCase) && !sl.Equals(tl, StringComparison.OrdinalIgnoreCase))
            {
                providers.Add(("free:mymemory", "MyMemory Free", () => CallMyMemoryFreeAsync(cleanText, sl, tl)));
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            bool saw429 = false;
            bool triedAny = false;
            Exception? lastErr = null;

            foreach (var (key, name, call) in providers)
            {
                if (_cooldownUntil.TryGetValue(key, out long unlockAt) && now < unlockAt)
                {
                    saw429 = true;
                    continue;
                }

                triedAny = true;
                try
                {
                    var res = await call();
                    if (!string.IsNullOrWhiteSpace(res.Translation))
                    {
                        _cooldownUntil.TryRemove(key, out _);
                        res.ModelUsed = isFallbackFromAi ? $"{name} (AI lỗi)" : name;
                        return res;
                    }
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests ||
                                                      ex.Message.Contains("429", StringComparison.OrdinalIgnoreCase))
                {
                    saw429 = true;
                    _cooldownUntil[key] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000L;
                    lastErr = ex;
                    await Task.Delay(500);
                }
                catch (Exception ex)
                {
                    _cooldownUntil[key] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 20_000L;
                    lastErr = ex;
                    await Task.Delay(300);
                }
            }

            if (saw429 || !triedAny)
                throw new Exception("Đang quá giới hạn lượt dịch miễn phí (429). Vui lòng chờ khoảng 30–60 giây rồi thử lại, hoặc nhập API Key trong mục Cài đặt.");

            throw new Exception($"Không thể dịch bằng nguồn miễn phí lúc này. Vui lòng thử lại sau. ({lastErr?.Message})");
        }

        private async Task<TranslationResult> CallGoogleFreeGtxAsync(string text, string sl, string tl, bool wantSynonyms)
        {
            string encoded = Uri.EscapeDataString(text);
            string dtParams = wantSynonyms ? "&dt=t&dt=bd" : "&dt=t";
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={sl}&tl={tl}{dtParams}&q={encoded}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            using var resp = await _http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            string raw = await resp.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            var sb = new StringBuilder();
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Array)
            {
                foreach (var segment in root[0].EnumerateArray())
                {
                    if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0 && segment[0].ValueKind == JsonValueKind.String)
                        sb.Append(segment[0].GetString());
                }
            }

            string main = sb.ToString().Trim();
            var syns = new List<string>();

            if (wantSynonyms && root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 1 && root[1].ValueKind == JsonValueKind.Array)
            {
                foreach (var group in root[1].EnumerateArray())
                {
                    if (group.ValueKind == JsonValueKind.Array && group.GetArrayLength() > 1 && group[1].ValueKind == JsonValueKind.Array)
                    {
                        foreach (var w in group[1].EnumerateArray())
                        {
                            if (w.ValueKind != JsonValueKind.String) continue;
                            string syn = w.GetString()?.Trim() ?? "";
                            if (!string.IsNullOrEmpty(syn) &&
                                !syn.Equals(main, StringComparison.OrdinalIgnoreCase) &&
                                !syns.Any(x => x.Equals(syn, StringComparison.OrdinalIgnoreCase)))
                            {
                                syns.Add(syn);
                                if (syns.Count >= 4) break;
                            }
                        }
                    }
                    if (syns.Count >= 4) break;
                }
            }

            return new TranslationResult { Translation = main, Synonyms = syns };
        }

        private async Task<TranslationResult> CallGoogleFreeClients5Async(string text, string sl, string tl)
        {
            string encoded = Uri.EscapeDataString(text);
            string url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={sl}&tl={tl}&q={encoded}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            using var resp = await _http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            string raw = await resp.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string main = "";

            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                var first = root[0];
                if (first.ValueKind == JsonValueKind.String)
                    main = first.GetString()?.Trim() ?? "";
                else if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
                    main = first[0].GetString()?.Trim() ?? "";
            }

            return new TranslationResult { Translation = main, Synonyms = new List<string>() };
        }

        private async Task<TranslationResult> CallMyMemoryFreeAsync(string text, string sl, string tl)
        {
            string encoded = Uri.EscapeDataString(text);
            string pair = Uri.EscapeDataString($"{sl}|{tl}");
            string url = $"https://api.mymemory.translated.net/get?q={encoded}&langpair={pair}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using var resp = await _http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            string raw = await resp.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (root.TryGetProperty("responseStatus", out var st) && st.ValueKind == JsonValueKind.Number && st.GetInt32() == 429)
                throw new HttpRequestException("MyMemory 429", null, System.Net.HttpStatusCode.TooManyRequests);

            string main = "";
            if (root.TryGetProperty("responseData", out var data) &&
                data.TryGetProperty("translatedText", out var tx) &&
                tx.ValueKind == JsonValueKind.String)
            {
                main = tx.GetString()?.Trim() ?? "";
            }

            return new TranslationResult { Translation = main, Synonyms = new List<string>() };
        }

        private static string BuildPrompt(string src, string dst, string text, string contextPrompt, bool wantSynonyms)
        {
            var sb = new StringBuilder();
            if (wantSynonyms)
            {
                sb.AppendLine($"Translate {src}->{dst} naturally (like DeepL).");
                sb.AppendLine("Return ONLY valid format with NO markdown/notes:");
                sb.AppendLine("MAIN: <best translation>");
                sb.AppendLine("SYN: <synonym1> | <synonym2> | <synonym3>");
                sb.AppendLine("Provide 2 to 4 concise alternative translations/synonyms in target language.");
            }
            else
            {
                sb.AppendLine($"Translate {src}->{dst} naturally. Return ONLY the translation, no notes, no quotes.");
            }

            if (!string.IsNullOrWhiteSpace(contextPrompt))
            {
                sb.AppendLine();
                sb.Append(contextPrompt.TrimEnd());
                sb.AppendLine();
            }

            sb.AppendLine();
            sb.AppendLine("Text:");
            sb.Append(text.Trim());
            return sb.ToString();
        }

        private static TranslationResult ParseResponse(string rawReply, bool expectSynonyms)
        {
            string cleaned = StripCodeFences(rawReply).Trim();
            if (!expectSynonyms)
                return new TranslationResult { Translation = cleaned };

            string main = "";
            var syns = new List<string>();

            foreach (var rawLine in cleaned.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("MAIN:", StringComparison.OrdinalIgnoreCase))
                {
                    main = line[5..].Trim().Trim('"', '\'');
                }
                else if (line.StartsWith("SYN:", StringComparison.OrdinalIgnoreCase))
                {
                    string rest = line[4..].Trim();
                    foreach (var item in rest.Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string syn = item.Trim().Trim('"', '\'');
                        if (!string.IsNullOrEmpty(syn) &&
                            !syn.Equals(main, StringComparison.OrdinalIgnoreCase) &&
                            !syns.Any(x => x.Equals(syn, StringComparison.OrdinalIgnoreCase)))
                        {
                            syns.Add(syn);
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(main))
                main = cleaned.Split('\n').FirstOrDefault()?.Trim() ?? cleaned;

            return new TranslationResult { Translation = main, Synonyms = syns.Take(5).ToList() };
        }

        private async Task<(string Model, string Text)> ExecuteWithFallbackAsync(
            AiProvider provider, string apiKey, string prompt, string customBaseUrl, string customModel)
        {
            var models = ModelsFor(provider, customModel);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Exception? lastError = null;
            bool triedAny = false;

            foreach (string model in models)
            {
                string modelKey = $"{provider}:{model}";
                if (_cooldownUntil.TryGetValue(modelKey, out long unlockTime) && now < unlockTime)
                    continue;

                triedAny = true;
                try
                {
                    (int code, string raw, string? retryAfter) resp;
                    if (provider is AiProvider.Gemini or AiProvider.Auto)
                    {
                        bool tryThinking = !_thinkingUnsupported.ContainsKey(model);
                        resp = await CallGeminiAsync(apiKey, model, prompt, tryThinking);
                        if (resp.code == 400 && tryThinking)
                        {
                            _thinkingUnsupported[model] = true;
                            resp = await CallGeminiAsync(apiKey, model, prompt, false);
                        }
                    }
                    else if (provider == AiProvider.Claude)
                    {
                        resp = await CallClaudeAsync(apiKey, model, prompt);
                    }
                    else
                    {
                        string endpoint = provider switch
                        {
                            AiProvider.OpenAI => "https://api.openai.com/v1/chat/completions",
                            AiProvider.OpenRouter => "https://openrouter.ai/api/v1/chat/completions",
                            AiProvider.Groq => "https://api.groq.com/openai/v1/chat/completions",
                            AiProvider.DeepSeek => "https://api.deepseek.com/chat/completions",
                            AiProvider.XAI => "https://api.x.ai/v1/chat/completions",
                            AiProvider.Custom => NormalizeCustomEndpoint(customBaseUrl),
                            _ => "https://api.openai.com/v1/chat/completions"
                        };
                        resp = await CallOpenAiCompatibleAsync(endpoint, apiKey, model, prompt, provider == AiProvider.OpenRouter);
                    }

                    if (resp.code >= 200 && resp.code <= 299)
                    {
                        string extracted = ExtractResponseText(provider, resp.raw);
                        _cooldownUntil.TryRemove(modelKey, out _);
                        ActiveModel = model;
                        OnActiveModelChanged?.Invoke(model);
                        return (model, extracted);
                    }

                    string errMsg = ParseApiErrorMessage(resp.raw);
                    if (resp.code == 429)
                    {
                        _cooldownUntil[modelKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ParseRetryDelayMs(resp.retryAfter, resp.raw);
                        lastError = new Exception($"HTTP 429 ({model})");
                        continue;
                    }
                    if (resp.code == 503)
                    {
                        _cooldownUntil[modelKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 30_000L;
                        lastError = new Exception($"HTTP 503 ({model})");
                        continue;
                    }
                    if (resp.code == 404)
                    {
                        _cooldownUntil[modelKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 6L * 3600_000L;
                        lastError = new Exception($"HTTP 404 ({model} không khả dụng)");
                        continue;
                    }

                    throw new Exception($"HTTP {resp.code} ({model}): {errMsg}");
                }
                catch (TaskCanceledException)
                {
                    _cooldownUntil[modelKey] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 15_000L;
                    lastError = new Exception($"Timeout ({model})");
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    if (ex.Message.StartsWith("HTTP ") &&
                        !ex.Message.StartsWith("HTTP 429") &&
                        !ex.Message.StartsWith("HTTP 503") &&
                        !ex.Message.StartsWith("HTTP 404"))
                        throw;
                }
            }

            if (!triedAny)
                throw new Exception($"Tất cả model ({provider.ToDisplayName()}) đang tạm hết quota, thử lại sau.");

            throw lastError ?? new Exception($"Không gọi được model {provider.ToDisplayName()} nào.");
        }

        private static string NormalizeCustomEndpoint(string rawBase)
        {
            string b = rawBase.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(b)) throw new Exception("Chưa nhập Base URL cho AI tùy chỉnh.");
            if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
            if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return $"{b}/chat/completions";
            return $"{b}/v1/chat/completions";
        }

        private async Task<(int code, string raw, string? retryAfter)> CallGeminiAsync(
            string apiKey, string model, string prompt, bool includeThinkingBudget)
        {
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={apiKey}";
            object genConfig = includeThinkingBudget
                ? new { temperature = 0.1, thinkingConfig = new { thinkingBudget = 0 } }
                : new { temperature = 0.1 };
            var payload = new
            {
                contents = new[] { new { parts = new[] { new { text = prompt } } } },
                generationConfig = genConfig
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(url, content);
            string raw = await resp.Content.ReadAsStringAsync();
            return ((int)resp.StatusCode, raw, GetRetryAfterSeconds(resp));
        }

        private async Task<(int code, string raw, string? retryAfter)> CallOpenAiCompatibleAsync(
            string endpoint, string apiKey, string model, string prompt, bool isOpenRouter)
        {
            var payload = new
            {
                model,
                temperature = 0.1,
                messages = new[] { new { role = "user", content = prompt } }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Add("Authorization", $"Bearer {apiKey}");
            if (isOpenRouter) req.Headers.Add("X-Title", "ContextTranslate");
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            string raw = await resp.Content.ReadAsStringAsync();
            return ((int)resp.StatusCode, raw, GetRetryAfterSeconds(resp));
        }

        private async Task<(int code, string raw, string? retryAfter)> CallClaudeAsync(
            string apiKey, string model, string prompt)
        {
            var payload = new
            {
                model,
                max_tokens = 1024,
                temperature = 0.1,
                messages = new[] { new { role = "user", content = prompt } }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            string raw = await resp.Content.ReadAsStringAsync();
            return ((int)resp.StatusCode, raw, GetRetryAfterSeconds(resp));
        }

        private static string ExtractResponseText(AiProvider provider, string raw)
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (provider is AiProvider.Gemini or AiProvider.Auto)
            {
                if (!root.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
                    throw new Exception("Gemini không trả kết quả");
                var parts = cands[0].GetProperty("content").GetProperty("parts");
                var sb = new StringBuilder();
                foreach (var p in parts.EnumerateArray())
                {
                    if (p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue;
                    if (p.TryGetProperty("text", out var tx)) sb.Append(tx.GetString());
                }
                return sb.ToString().Trim();
            }

            if (provider == AiProvider.Claude)
            {
                var arr = root.GetProperty("content");
                var sb = new StringBuilder();
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var tp) && tp.GetString() == "text")
                        sb.Append(item.GetProperty("text").GetString());
                }
                return sb.ToString().Trim();
            }

            return root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
        }

        private static string StripCodeFences(string raw)
        {
            string t = raw.Trim();
            if (t.StartsWith("```"))
            {
                int nl = t.IndexOf('\n');
                t = nl >= 0 ? t[(nl + 1)..] : t[3..];
            }
            if (t.EndsWith("```")) t = t[..^3];
            return t.Trim();
        }

        private static string ParseApiErrorMessage(string raw)
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m))
                        return Truncate(m.GetString() ?? raw, 80);
                    if (err.ValueKind == JsonValueKind.String)
                        return Truncate(err.GetString() ?? raw, 80);
                }
            }
            catch { }
            return Truncate(raw, 80);
        }

        private static long ParseRetryDelayMs(string? retryHeader, string body)
        {
            if (long.TryParse(retryHeader, out long s) && s > 0) return s * 1000L;
            var m = RetryDelayRegex.Match(body);
            if (m.Success && long.TryParse(m.Groups[1].Value, out long bs) && bs > 0) return bs * 1000L;
            if (body.Contains("PerDay", StringComparison.OrdinalIgnoreCase) || body.Contains("daily", StringComparison.OrdinalIgnoreCase))
                return 15L * 60_000L;
            return 60_000L;
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

        public void Dispose() => _http.Dispose();
    }
}
