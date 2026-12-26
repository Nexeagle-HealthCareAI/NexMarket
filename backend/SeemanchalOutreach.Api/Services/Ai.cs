using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>The AI that thinks for NexMarket: Claude (Anthropic's Messages API). Section "Ai" (environment Ai__Model etc.).</summary>
    public class AiSettings
    {
        /// <summary>Server-wide Claude key (environment Ai__ApiKey). The key pasted in NexMarket (WhatsApp → Automation → Claude replies) wins when set; never in the repo.</summary>
        public string? ApiKey { get; set; }
        public string BaseUrl { get; set; } = "https://api.anthropic.com";
        /// <summary>Claude model for the bigger jobs (Improve, drafting pages and posts).</summary>
        public string Model { get; set; } = "claude-sonnet-5-5";
        /// <summary>Quick, cheap Claude model for chat helpers (translation, suggested replies, spotting tasks).</summary>
        public string FastModel { get; set; } = "claude-haiku-5-5";
        /// <summary>Largest prompt (in characters) sent in one request; older lookup results are shortened first.</summary>
        public int MaxPromptChars { get; set; } = 150000;
        /// <summary>Smart-chat requests each person can make per day (translations, suggested replies, summaries…).</summary>
        public int ChatAiDailyCalls { get; set; } = 300;
        /// <summary>Most tokens (in and out) NexMarket may use in a day, all AI work together, so the Claude bill stays predictable. 0 = no cap.</summary>
        public long DailyTokenCap { get; set; } = 3_000_000;
    }

    /// <summary>Speech to text (section "Speech"): Whisper, served by Groq's OpenAI-compatible audio endpoint. Claude has no speech-to-text.</summary>
    public class SpeechSettings
    {
        public string? ApiKey { get; set; }
        public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";
        /// <summary>whisper-large-v3: best for Hindi and Bangla; whisper-large-v3-turbo: cheaper.</summary>
        public string Model { get; set; } = "whisper-large-v3";
        /// <summary>Minutes of speech each person can have written out per day (keeps the bill predictable).</summary>
        public int DailyMinutes { get; set; } = 20;
    }

    public class AiUnavailableException : Exception
    {
        public AiUnavailableException(string message, string? code = null) : base(message) { Code = code; }
        /// <summary>The AI's error type when it gave one (for example rate_limit_error).</summary>
        public string? Code { get; }
    }

    /// <summary>
    /// Claude for every AI job in NexMarket. Callers speak the chat-completions shape (system/user/assistant/tool messages,
    /// function tools, JSON answers); this turns it into Claude's Messages API and the answer back, so the chat helpers,
    /// the field assistant and the drafting tools all run on the one key pasted in NexMarket.
    /// </summary>
    public class AiClient
    {
        public const string NotSetUp = "The AI isn't switched on yet. Paste the Claude API key in NexMarket (WhatsApp → Automation → Claude replies); one key runs all of NexMarket's AI.";
        private readonly IHttpClientFactory _http;
        private readonly AiSettings _settings;
        private readonly IAppSettings _app;
        private readonly ILogger<AiClient> _logger;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long[]> Usage = new();

        public AiClient(IHttpClientFactory http, IOptions<AiSettings> settings, IAppSettings app, ILogger<AiClient> logger)
        {
            _http = http;
            _settings = settings.Value;
            _app = app;
            _logger = logger;
        }

        private string? Key
        {
            get
            {
                var k = _app.Get(ClaudeDeskSettings.ApiKeyKey);
                return string.IsNullOrWhiteSpace(k) ? _settings.ApiKey : k;
            }
        }

        public bool Configured => !string.IsNullOrWhiteSpace(Key);
        public string Model => _settings.Model;
        public string FastModel => _settings.FastModel;

        private static string UsageKey => $"{OrgScope.Current?.Key ?? ""}:{IstClock.NowIst:yyyyMMdd}";

        /// <summary>Today's use (IST), all AI work together: calls, tokens in, tokens out. Kept in memory; a restart starts it again.</summary>
        public (long Calls, long In, long Out, long Cap) Today()
        {
            var u = Usage.GetValueOrDefault(UsageKey) ?? new long[3];
            return (u[0], u[1], u[2], _settings.DailyTokenCap);
        }

        private static void AddUse(long input, long output)
        {
            var u = Usage.GetOrAdd(UsageKey, _ => new long[3]);
            Interlocked.Increment(ref u[0]);
            Interlocked.Add(ref u[1], input);
            Interlocked.Add(ref u[2], output);
        }

        /// <summary>Asks Claude. Messages and tools are in the chat-completions shape; the answer comes back the same way
        /// (role, content, tool_calls), with the tokens used.</summary>
        public async Task<(JsonObject Message, int Tokens)> ChatAsync(JsonArray messages, JsonArray? tools, JsonObject? responseFormat, CancellationToken ct, bool patient = false,
            string? model = null, double? temperature = null, int? maxPromptChars = null, int? maxTokens = null)
        {
            var key = Key;
            if (string.IsNullOrWhiteSpace(key)) throw new AiUnavailableException(NotSetUp, "not_set_up");
            var (_, inT, outT, cap) = Today();
            if (cap > 0 && inT + outT >= cap)
                throw new AiUnavailableException("Today's AI allowance for NexMarket is used up (the daily cap keeps the Claude bill predictable). It's back after midnight, or an admin can raise Ai__DailyTokenCap.", "daily_cap");

            var useModel = string.IsNullOrWhiteSpace(model) ? _settings.Model : model!;
            var body = ToClaude(Fit(messages.DeepClone().AsArray(), maxPromptChars ?? _settings.MaxPromptChars), tools, responseFormat);
            body["model"] = useModel;
            body["max_tokens"] = maxTokens ?? (useModel == _settings.FastModel ? 3000 : 8000);
            if (temperature != null) body["temperature"] = Math.Clamp(temperature.Value, 0, 1);

            var client = _http.CreateClient("ai");
            HttpResponseMessage res = null!;
            string text = "";
            for (int attempt = 0; ; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, _settings.BaseUrl.TrimEnd('/') + "/v1/messages")
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                req.Headers.Add("x-api-key", key);
                req.Headers.Add("anthropic-version", "2023-06-01");
                res?.Dispose();
                res = await client.SendAsync(req, ct);
                text = await res.Content.ReadAsStringAsync(ct);
                var status = (int)res.StatusCode;
                // A model that doesn't take a temperature: ask again without it.
                if (status == 400 && body.ContainsKey("temperature") && text.Contains("temperature", StringComparison.OrdinalIgnoreCase)) { body.Remove("temperature"); continue; }
                // Busy (429) or overloaded (529): wait as asked and try again; background work waits longer than a person.
                if (status is not (429 or 529 or 503) || attempt >= (patient ? 4 : 2)) break;
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * (attempt + 1));
                if (wait > TimeSpan.FromSeconds(patient ? 60 : 15)) wait = TimeSpan.FromSeconds(patient ? 60 : 15);
                _logger.LogInformation("Claude busy ({Status}); retrying in {Seconds}s", status, (int)wait.TotalSeconds);
                await Task.Delay(wait, ct);
            }
            using var _res = res;
            if (!res.IsSuccessStatusCode)
            {
                _logger.LogWarning("Claude returned {Status}: {Body}", (int)res.StatusCode, text.Length > 600 ? text[..600] : text);
                string? type = null, detail = null;
                try { var err = JsonNode.Parse(text)?["error"]; type = err?["type"]?.ToString(); detail = err?["message"]?.ToString(); }
                catch (System.Text.Json.JsonException) { }
                var msg = (int)res.StatusCode switch
                {
                    401 => "The Claude API key was refused. Paste a new key in NexMarket (WhatsApp → Automation → Claude replies).",
                    403 => "The Claude API key isn't allowed to do this. Check the key's workspace in the Claude Console.",
                    400 when (detail ?? "").Contains("credit", StringComparison.OrdinalIgnoreCase) => "The Claude account is out of credit. Add credit in the Claude Console.",
                    413 => "This needs more data than one request can carry. Ask something narrower.",
                    429 or 529 or 503 => "Claude is busy right now. Try again in a minute.",
                    _ => string.IsNullOrWhiteSpace(detail) ? "The AI couldn't answer just now. Try again in a minute."
                        : $"The AI couldn't answer just now ({(detail.Length > 140 ? detail[..140] + "…" : detail)}). Try again in a minute.",
                };
                throw new AiUnavailableException(msg, type);
            }
            var json = JsonNode.Parse(text)!.AsObject();
            int input = json["usage"]?["input_tokens"]?.GetValue<int>() ?? 0, output = json["usage"]?["output_tokens"]?.GetValue<int>() ?? 0;
            AddUse(input, output);
            var message = FromClaude(json, responseFormat != null);
            return (message, input + output);
        }

        /// <summary>Chat-completions messages and tools to a Claude request: system text apart, tool calls as tool_use blocks,
        /// tool results as tool_result blocks in a user turn, and turns of the same role merged.</summary>
        public static JsonObject ToClaude(JsonArray messages, JsonArray? tools, JsonObject? responseFormat)
        {
            var system = new List<string>();
            var turns = new JsonArray();
            void Add(string role, JsonObject block)
            {
                if (turns.Count > 0 && turns[^1]!["role"]!.ToString() == role) { turns[^1]!["content"]!.AsArray().Add(block); return; }
                turns.Add(new JsonObject { ["role"] = role, ["content"] = new JsonArray(block) });
            }
            static string Text(JsonNode? c) => c switch
            {
                null => "",
                JsonValue v => v.ToString(),
                JsonArray a => string.Join("\n", a.Select(p => p?["text"]?.ToString() ?? "").Where(t => t.Length > 0)),
                _ => c.ToJsonString(),
            };
            foreach (var m in messages.OfType<JsonObject>())
            {
                var role = m["role"]?.ToString() ?? "user";
                var content = Text(m["content"]);
                switch (role)
                {
                    case "system": if (content.Length > 0) system.Add(content); break;
                    case "assistant":
                        if (content.Trim().Length > 0) Add("assistant", new JsonObject { ["type"] = "text", ["text"] = content });
                        foreach (var call in (m["tool_calls"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                        {
                            JsonNode input;
                            try { input = JsonNode.Parse(call["function"]?["arguments"]?.ToString() is { Length: > 0 } a ? a : "{}") ?? new JsonObject(); }
                            catch (System.Text.Json.JsonException) { input = new JsonObject(); }
                            if (input is not JsonObject) input = new JsonObject { ["value"] = input };
                            Add("assistant", new JsonObject { ["type"] = "tool_use", ["id"] = call["id"]?.ToString() ?? Guid.NewGuid().ToString("N"), ["name"] = call["function"]?["name"]?.ToString() ?? "", ["input"] = input });
                        }
                        break;
                    case "tool":
                        Add("user", new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = m["tool_call_id"]?.ToString() ?? "", ["content"] = content.Length > 0 ? content : "(empty)" });
                        break;
                    default:
                        // A user turn may carry Claude's own image or document blocks (a report photo or PDF): passed as they are.
                        if (m["content"] is JsonArray parts && parts.OfType<JsonObject>().Any(p => p["type"]?.ToString() is "image" or "document"))
                        {
                            foreach (var part in parts.OfType<JsonObject>())
                                Add("user", part["type"]?.ToString() is "image" or "document" ? part.DeepClone().AsObject()
                                    : new JsonObject { ["type"] = "text", ["text"] = part["text"]?.ToString() ?? "" });
                            break;
                        }
                        Add("user", new JsonObject { ["type"] = "text", ["text"] = content.Length > 0 ? content : "…" });
                        break;
                }
            }
            if (turns.Count == 0 || turns[0]!["role"]!.ToString() != "user") turns.Insert(0, new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Go ahead." }) });
            // Claude answers after a user turn: a conversation that ends on the assistant gets a short nudge.
            if (turns[^1]!["role"]!.ToString() == "assistant") turns.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Continue." }) });

            if (responseFormat != null)
            {
                var schema = responseFormat["json_schema"]?["schema"];
                system.Add("Answer with one JSON object only: no words before or after it, no code fences." +
                    (schema != null ? " It must follow this JSON schema: " + schema.ToJsonString() : ""));
            }
            var body = new JsonObject { ["messages"] = turns };
            if (system.Count > 0) body["system"] = string.Join("\n\n", system);
            if (tools != null && tools.Count > 0)
            {
                body["tools"] = new JsonArray(tools.OfType<JsonObject>().Select(t =>
                {
                    var f = t["function"] as JsonObject ?? t;
                    return (JsonNode)new JsonObject
                    {
                        ["name"] = f["name"]?.ToString() ?? "",
                        ["description"] = f["description"]?.ToString() ?? "",
                        ["input_schema"] = f["parameters"]?.DeepClone() ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                    };
                }).ToArray());
            }
            return body;
        }

        /// <summary>A Claude answer as a chat-completions message: text in content, tool_use blocks as tool_calls.</summary>
        public static JsonObject FromClaude(JsonObject response, bool json)
        {
            var parts = new List<string>();
            var calls = new JsonArray();
            foreach (var b in (response["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var type = b["type"]?.ToString();
                if (type == "text") parts.Add(b["text"]?.ToString() ?? "");
                else if (type == "tool_use")
                    calls.Add(new JsonObject
                    {
                        ["id"] = b["id"]?.ToString(), ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = b["name"]?.ToString(), ["arguments"] = (b["input"] ?? new JsonObject()).ToJsonString() },
                    });
            }
            var text = string.Join("\n", parts).Trim();
            if (json) text = JsonPart(text);
            var message = new JsonObject { ["role"] = "assistant", ["content"] = text };
            if (calls.Count > 0) message["tool_calls"] = calls;
            return message;
        }

        /// <summary>The JSON object in an answer, without code fences or words around it.</summary>
        public static string JsonPart(string text)
        {
            var a = text.IndexOf('{');
            var b = text.LastIndexOf('}');
            return a >= 0 && b > a ? text[a..(b + 1)] : text;
        }


        /// <summary>
        /// Shrink a conversation to fit the prompt budget: older lookup results are cut down first,
        /// then the newest, and finally any very long message. The system prompt and question stay whole.
        /// </summary>
        public static JsonArray Fit(JsonArray messages, int maxChars)
        {
            static string Content(JsonNode? m) => (m?["content"] as JsonValue)?.ToString() ?? "";
            int Total() => messages.Sum(m => Content(m).Length + ((m?["tool_calls"])?.ToJsonString().Length ?? 0));
            if (Total() <= maxChars) return messages;
            const string cut = "\n…(shortened to fit the AI's limit)";
            foreach (var limit in new[] { 2500, 1200, 500 })
            {
                foreach (var m in messages.OfType<JsonObject>().Where(m => (m["role"] as JsonValue)?.ToString() == "tool"))
                {
                    var c = Content(m);
                    if (c.Length > limit) m["content"] = c[..limit] + cut;
                    if (Total() <= maxChars) return messages;
                }
            }
            // Still too big: cut the longest non-system messages.
            foreach (var m in messages.OfType<JsonObject>().Where(m => (m["role"] as JsonValue)?.ToString() != "system").OrderByDescending(m => Content(m).Length))
            {
                var over = Total() - maxChars;
                if (over <= 0) break;
                var c = Content(m);
                var keep = Math.Max(1500, c.Length - over);
                if (c.Length > keep) m["content"] = c[..keep] + cut;
            }
            return messages;
        }
    }
}
