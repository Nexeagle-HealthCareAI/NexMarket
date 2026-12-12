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
    public class AnalystSettings
    {
        /// <summary>Groq API key. Set it as the environment variable Groq__ApiKey, never in the repo.</summary>
        public string? ApiKey { get; set; }
        public string Model { get; set; } = "openai/gpt-oss-120b";
        public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";
        /// <summary>Hour of the day (IST) for the automatic briefing; -1 turns it off.</summary>
        public int DailyHourIst { get; set; } = 8;
        public int PeriodDays { get; set; } = 30;
        /// <summary>
        /// Largest prompt (in characters) sent in one request. Groq's free plan allows 8,000 tokens a minute
        /// for gpt-oss-120b, so keep this well under that (~4 characters a token). Raise it on a paid plan.
        /// </summary>
        public int MaxPromptChars { get; set; } = 18000;
        /// <summary>Groq's speech-to-text model for the app's microphone (whisper-large-v3: best for Hindi and Bangla; whisper-large-v3-turbo: cheaper).</summary>
        public string SpeechModel { get; set; } = "whisper-large-v3";
        /// <summary>Minutes of speech each person can have written out per day (keeps the Groq bill predictable).</summary>
        public int SpeechDailyMinutes { get; set; } = 20;
        /// <summary>Groq's quick model for chat helpers (translation, suggested replies, spotting tasks): fast and cheap.</summary>
        public string FastModel { get; set; } = "openai/gpt-oss-20b";
        /// <summary>Smart-chat requests each person can make per day (translations, suggested replies, summaries…).</summary>
        public int ChatAiDailyCalls { get; set; } = 300;
    }

    public class AnalystUnavailableException : Exception
    {
        public AnalystUnavailableException(string message, string? code = null) : base(message) { Code = code; }
        /// <summary>Groq's error code when it gave one, such as json_validate_failed (its answer didn't fit the JSON asked for).</summary>
        public string? Code { get; }
    }

    /// <summary>Thin client for Groq's OpenAI-compatible chat completions endpoint.</summary>
    public class GroqClient
    {
        private readonly IHttpClientFactory _http;
        private readonly AnalystSettings _settings;
        private readonly ILogger<GroqClient> _logger;

        public GroqClient(IHttpClientFactory http, IOptions<AnalystSettings> settings, ILogger<GroqClient> logger)
        {
            _http = http;
            _settings = settings.Value;
            _logger = logger;
        }

        public bool Configured => !string.IsNullOrWhiteSpace(_settings.ApiKey);
        public string Model => _settings.Model;

        public async Task<(JsonObject Message, int Tokens)> ChatAsync(JsonArray messages, JsonArray? tools, JsonObject? responseFormat, CancellationToken ct, bool patient = false,
            string? model = null, double? temperature = null, string? reasoningEffort = null, int? maxPromptChars = null)
        {
            if (!Configured) throw new AnalystUnavailableException("The AI analyst isn't switched on yet. Add the Groq API key on the server (Groq__ApiKey).");
            var sendMessages = Fit(messages.DeepClone().AsArray(), maxPromptChars ?? _settings.MaxPromptChars);
            var useModel = string.IsNullOrWhiteSpace(model) ? _settings.Model : model;
            var body = new JsonObject
            {
                ["model"] = useModel,
                ["messages"] = sendMessages,
                ["temperature"] = temperature ?? 0.2,
            };
            // gpt-oss models think before answering; "low" keeps quick helpers quick.
            if (reasoningEffort != null && useModel.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase)) body["reasoning_effort"] = reasoningEffort;
            if (tools != null) { body["tools"] = tools.DeepClone(); body["tool_choice"] = "auto"; }
            if (responseFormat != null) body["response_format"] = responseFormat.DeepClone();

            var client = _http.CreateClient("groq");
            var payload = body.ToJsonString();
            HttpResponseMessage res = null!;
            string text = "";
            // Groq's free tier limits tokens per minute. When it says "slow down", wait as long as it asks
            // (capped) and try again a couple of times before giving up.
            for (int attempt = 0; ; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, _settings.BaseUrl.TrimEnd('/') + "/chat/completions")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
                res?.Dispose();
                res = await client.SendAsync(req, ct);
                text = await res.Content.ReadAsStringAsync(ct);
                // Background briefings can wait out the per-minute limit; someone waiting on a question can't.
                if ((int)res.StatusCode != 429 || attempt >= (patient ? 3 : 1) || TooLarge(text)) break;
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(15 * (attempt + 1));
                if (wait < TimeSpan.FromSeconds(3)) wait = TimeSpan.FromSeconds(3);
                if (wait > TimeSpan.FromSeconds(patient ? 60 : 15)) wait = TimeSpan.FromSeconds(patient ? 60 : 15);
                _logger.LogInformation("Groq rate limit; retrying in {Seconds}s", (int)wait.TotalSeconds);
                await Task.Delay(wait, ct);
            }
            using var _res = res;
            if (!res.IsSuccessStatusCode)
            {
                _logger.LogWarning("Groq returned {Status}: {Body}", (int)res.StatusCode, text.Length > 600 ? text[..600] : text);
                var msg = (int)res.StatusCode switch
                {
                    401 => "The Groq API key was refused. Check Groq__ApiKey on the server.",
                    413 => "This question needs more data than the free Groq plan allows in one go. Ask something narrower, or move to Groq's paid plan.",
                    429 when TooLarge(text) => "This needs more data than the free Groq plan allows in one go. Ask something narrower, or move to Groq's paid plan.",
                    429 when text.Contains("per day", StringComparison.OrdinalIgnoreCase) || text.Contains("TPD", StringComparison.Ordinal) =>
                        "Today's free Groq allowance is used up. The AI is back tomorrow, or move to Groq's paid plan.",
                    429 => "Groq is busy for us right now (the free plan allows little per minute). Try again in a minute.",
                    _ => "The AI analyst couldn't answer just now. Try again in a minute.",
                };
                string? code = null;
                try
                {
                    var err = JsonNode.Parse(text)?["error"];
                    code = err?["code"]?.ToString();
                    var detail = err?["message"]?.ToString();
                    // A plain 400 or 5xx says nothing on its own; Groq's own short reason helps whoever reads it (it never holds the key).
                    if ((int)res.StatusCode is 400 or >= 500 && !string.IsNullOrWhiteSpace(detail))
                        msg = code == "json_validate_failed" ? "The AI's answer didn't come back in the right shape. Try again."
                            : $"The AI couldn't answer just now (Groq: {(detail.Length > 140 ? detail[..140] + "…" : detail)}). Try again in a minute.";
                }
                catch (System.Text.Json.JsonException) { }
                throw new AnalystUnavailableException(msg, code);
            }
            var json = JsonNode.Parse(text)!.AsObject();
            var message = json["choices"]![0]!["message"]!.AsObject();
            int tokens = json["usage"]?["total_tokens"]?.GetValue<int>() ?? 0;
            return (message, tokens);
        }

        private static bool TooLarge(string body) =>
            body.Contains("Request too large", StringComparison.OrdinalIgnoreCase) || body.Contains("reduce your message size", StringComparison.OrdinalIgnoreCase);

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

    /// <summary>
    /// The analyst's areas. Each has its own briefing, tracked items and questions, so the team can look at
    /// partners, the field team, referrals or money on their own. "business" is the overall view.
    /// </summary>
    public static class AnalystAreas
    {
        public sealed record Area(string Key, string Label, string Prefix, string Focus, string Look, int AutoEveryDays);

        public static readonly Area[] All =
        {
            new("business", "Overview", "", "",
                "agents, departments, partners gone quiet, survey needs in weak blocks", 1),
            new("partners", "Partners", "p-",
                " This briefing is only about the partner network: who is sending patients and who has stopped, which partner types and blocks convert best, " +
                "champions, new partners who have never referred, the follow-up backlog and open escalations. Actions are mostly for the call desk and field agents: " +
                "whom to ring, whom to visit, whom to make a champion, which partner types to recruit more of.",
                "top partners, partners gone quiet, partner types, follow-ups and escalations", 7),
            new("field", "Field team", "f-",
                " This briefing is only about the field team: visits per agent, coverage of each agent's block, panchayats never visited, new partners per agent, " +
                "follow-up discipline, survey skipping, attendance and leave. Be fair: compare agents with similar blocks, and say what support an agent needs, not only who is behind.",
                "per-agent work, least-covered blocks, survey coverage per agent", 7),
            new("referrals", "Referrals", "r-",
                " This briefing is only about referrals and hospital departments: where the funnel leaks (referred → arrived → admitted), which departments get " +
                "the most and fewest patients, which blocks and partner types send patients who actually arrive, lost patients, and urgent cases. Actions are for the " +
                "referral desk, the call desk and department heads.",
                "departments, blocks and partner types, the funnel", 7),
            new("money", "Money", "m-",
                " This briefing is only about money paid to partners: what was paid against the admissions it brought, cost per admission, payouts waiting for " +
                "approval or overdue, partners paid with no admissions, and which partner types and purposes give the best return. Be careful and factual about money; " +
                "never accuse anyone, point to what should be checked.",
                "the money summary, top partners, partner types", 7),
            new("surveys", "Surveys", "s-", SurveyFocusText,
                "needs in other blocks, survey coverage, admissions that match the needs", 7),
            new("health", "Disease patterns", "h-", HealthFocusText,
                "disease patterns by block, age group and month, camp numbers and follow-up gaps, survey needs, admissions by department", 7),
            new("social", "Facebook & Instagram", "fb-", SocialFocusText,
                "posts, topics and formats, lead forms, ad spend per patient, Messenger and Instagram replies, leads by source", 7),
            new("whatsapp", "WhatsApp", "wa-", WhatsAppFocusText,
                "conversations, first-reply time, busy hours, broadcasts, WhatsApp and QR leads", 7),
            new("google", "Google & website", "g-", GoogleFocusText,
                "Google numbers, search terms, reviews, leads and arrivals by source, admissions by department", 7),
        };

        internal const string SocialFocusText =
            " This briefing is about the hospital's Facebook Page and Instagram account: which posts reach and engage people (by topic, format, channel " +
            "and weekday), how often the hospital posts, Lead Ads forms and how many of those people actually came to the hospital, ad spend per campaign " +
            "with cost per lead and per patient, and Messenger and Instagram messages (reply speed, unanswered, how many became leads). Say what to post " +
            "more and less of, which campaigns to stop, keep or grow, and how fast replies must be. Engagement is not the goal by itself: always tie it back to " +
            "leads and patients who came in. Actions are for the marketing manager, whoever makes the posts, and the desk.";

        internal const string WhatsAppFocusText =
            " This briefing is about WhatsApp: people writing in, how fast staff reply (first reply time, never answered, busiest hours to staff), " +
            "WhatsApp and partner-QR leads and how many came in, opt-outs, and broadcasts (delivered, read and reply rates by kind and language). " +
            "Say which broadcasts work and which to stop, when to send them, which language, whether the desk needs more people at certain hours, and " +
            "where leads stall. Never suggest messaging people more often than is respectful; opt-outs are a warning sign. Actions are for the desk lead " +
            "and the marketing manager.";

        internal const string GoogleFocusText =
            " This briefing is about how patients find the hospital on Google: the Google listing on Search and Maps (calls, direction requests, " +
            "website clicks, times shown), what people search before they find the hospital (search terms to the website and terms that showed the listing), " +
            "website visits and where they came from, YouTube, Google Ads (spend, clicks, calls) and Google reviews (rating, new reviews, unanswered and low ratings). " +
            "Set them against the leads that came from Google and how many arrived, and against admissions by department. Find what to do: searches with demand " +
            "the hospital doesn't win yet (shown a lot, clicked little, or far down the page) and which department page or doctor profile would win them; " +
            "listing calls and directions rising or falling; unanswered and low-rated reviews (you get counts only, never review text or names); " +
            "Google Ads campaigns that cost the most per patient and where to move the budget; and leads not tagged with a Google source. " +
            "Remember Google sends listing, Search Console and YouTube numbers 2-5 days late, so the last few days look low; don't call that a drop. " +
            "Actions are for the marketing manager, the website person and the desk.";

        internal const string HealthFocusText =
            " This briefing is about the disease register and health camps: people seen at camps and in the field, by date, age group, gender " +
            "and place (no names), with their readings (BP, sugar, oxygen, pulse, weight), and what the camps led to. Camp sheets mostly record " +
            "complaints rather than diagnoses; the figures already group them by the department that would see them. Work through every angle " +
            "and quote the numbers: (1) burden by department and complaint group, and where it is (block and panchayat); (2) who: age group and " +
            "gender for each (for example women 45+ with joint pain, men 60+ with urine problems); (3) the readings: share with high BP, very high " +
            "BP, low oxygen, fast pulse, high sugar, by age, sex and block, and what was not measured (say so and recommend measuring it next " +
            "time); (4) the camp funnel: booked, attended, referred, came, admitted, cost per patient, and people flagged or referred who have " +
            "not come (a follow-up list for the call desk); (5) season: what rises in which months; (6) demand against supply: compare with " +
            "hospitalDepartments, admissions by department and block, the survey and Google searches, and name departments the demand calls " +
            "for that the hospital lacks or under-uses (a business opportunity). Turn this into opportunities with a rough number of likely " +
            "patients (for example: 63 of 160 had high BP; if a third come for a check-up that is about 20 OPD visits) and a camp calendar for " +
            "the next 4-8 weeks: which camp type, in which block or panchayat, which specialist, which tests to bring (BP machine, glucometer, " +
            "pulse oximeter, weighing scale), and the follow-up. Also name services or packages to promote where (BP and sugar check-up " +
            "package, urology OPD, minor-surgery day for lipomas and hernias). Say plainly when numbers are too small to trust (one camp, one block).";

        internal const string SurveyFocusText =
            " This briefing is about the community survey. Read the answers to find what each area needs and how the hospital can serve it: " +
            "which specialist services or health camps to promote where (match them to departments the hospital has), where patients go today " +
            "(competition and outflow to Siliguri, Purnea, Patna, Kolkata, or untreated), how families pay (Ayushman Bharat, Swasthya Sathi, cash, loans) " +
            "and what that means for packages and help desks, emergency transport gaps (ambulance tie-ups), and who decides the hospital (which partner types to court). " +
            "Also judge the survey itself: thin samples, blocks with few answers, agents skipping it or adding contacts without a survey. " +
            "Tie needs to the business numbers where you can (admissions by department and block).";

        public static string Normalize(string? key) => All.Any(a => a.Key == key) ? key! : "business";
        public static Area Get(string? key) => All.First(a => a.Key == Normalize(key));
    }

    /// <summary>
    /// The AI analyst. It reads the business numbers (through read-only, aggregated tools),
    /// writes a briefing, and keeps a list of issues and planned actions that it re-checks
    /// on every run. People decide what happens to each item; the analyst only reports.
    /// </summary>
    public class AnalystAgent
    {
        private bool _patient;
        private readonly IMarketingDbContext _db;
        private readonly BusinessData _data;
        private readonly GroqClient _groq;
        private readonly AnalystSettings _settings;
        private readonly ILogger<AnalystAgent> _logger;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private static double? Median(List<double> xs)
        {
            if (xs.Count == 0) return null;
            xs.Sort();
            return Math.Round(xs.Count % 2 == 1 ? xs[xs.Count / 2] : (xs[xs.Count / 2 - 1] + xs[xs.Count / 2]) / 2, 0);
        }

        private static readonly string[] WeekDays = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

        /// <summary>Facebook and Instagram added up for the analyst: posts, forms, ads and messages. The hospital's own post text is included; no names or numbers of people.</summary>
        private async Task<object> SocialPackAsync(int days, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = IstClock.TodayStartUtc.AddDays(-days + 1);
            var prevFrom = from.AddDays(-days);
            var posts = await _db.SocialPosts.AsNoTracking().Where(p => p.Status == "active" && p.PostedAt >= prevFrom)
                .Select(p => new PostRow(p.Channel, p.PostedAt, p.Topic, p.MediaType, p.Text, p.Reach ?? p.Views ?? 0, (p.Likes ?? 0) + (p.Comments ?? 0) + (p.Shares ?? 0) + (p.Saves ?? 0)))
                .ToListAsync(ct);
            var cur = posts.Where(p => p.PostedAt >= from).ToList();
            var prev = posts.Where(p => p.PostedAt < from).ToList();
            object Sum<T>(IEnumerable<T> xs, Func<T, int> aud, Func<T, int> eng)
            {
                var l = xs.ToList();
                return new { posts = l.Count, audience = l.Sum(aud), engagement = l.Sum(eng), avgEngagementPerPost = l.Count == 0 ? 0 : Math.Round(l.Average(x => (double)eng(x)), 1) };
            }
            static object Groups(IEnumerable<IGrouping<string, PostRow>> g) => g.Select(x => new { key = x.Key, posts = x.Count(), avgEngagement = Math.Round(x.Average(y => (double)y.Eng), 1), avgAudience = Math.Round(x.Average(y => (double)y.Audience), 0) })
                .OrderByDescending(x => x.avgEngagement).ToList();
            string Short(string? t) => t == null ? "" : (t.Length > 140 ? t[..140] + "…" : t).Replace('\n', ' ');

            // Lead Ads forms, and how many of those people came in.
            var forms = await _db.AdLeads.AsNoTracking().Where(a => a.ReceivedAt >= from)
                .Select(a => new { a.Platform, Campaign = a.CampaignName ?? (a.IsOrganic ? "(organic form)" : "(unknown campaign)"), a.LeadId }).ToListAsync(ct);
            var leadIds = forms.Where(f => f.LeadId != null).Select(f => f.LeadId!.Value).ToList();
            var status = await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Status, ct);
            bool CameIn(Guid? id) => id != null && status.TryGetValue(id.Value, out var st) && (st == "arrived" || st == "admitted");

            // Ad spend from Meta (live), joined to leads.
            object ads;
            try
            {
                var (rows, currency, error) = await _meta.AdsAsync(DateOnly.FromDateTime(from + IstClock.Offset), DateOnly.FromDateTime(IstClock.NowIst), ct);
                ads = new
                {
                    currency, error,
                    campaigns = rows.Take(12).Select(r => new { r.Name, r.Status, r.Spend, r.Impressions, r.Clicks, r.MetaLeads, chatsStarted = r.Chats, leadsInCrm = r.CrmLeads, cameIn = r.Arrived, r.CostPerLead, r.CostPerArrival }),
                    totalSpend = rows.Sum(r => r.Spend),
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { ads = new { error = "Couldn't read the ad account." }; }

            // Messenger and Instagram conversations.
            var convs = await _db.SocialConversations.AsNoTracking().Where(c => c.CreatedAt >= from)
                .Select(c => new { c.Id, c.Channel, c.LeadId, HasPhone = c.Phone != null }).ToListAsync(ct);
            var ids = convs.Select(c => c.Id).ToList();
            var msgs = await _db.SocialMessages.AsNoTracking().Where(m => ids.Contains(m.ConversationId))
                .Select(m => new { m.ConversationId, m.Direction, m.CreatedAt }).ToListAsync(ct);
            var firstReply = msgs.GroupBy(m => m.ConversationId).Select(g =>
            {
                var firstIn = g.Where(m => m.Direction == "in").Select(m => (DateTime?)m.CreatedAt).Min();
                var reply = firstIn == null ? null : g.Where(m => m.Direction == "out" && m.CreatedAt > firstIn).Select(m => (DateTime?)m.CreatedAt).Min();
                return firstIn != null && reply != null ? (reply.Value - firstIn.Value).TotalMinutes : (double?)null;
            }).Where(x => x != null).Select(x => x!.Value).ToList();
            var convLeads = convs.Where(c => c.LeadId != null).Select(c => c.LeadId!.Value).ToList();
            var convStatus = await _db.Leads.AsNoTracking().Where(l => convLeads.Contains(l.Id)).Select(l => l.Status).ToListAsync(ct);

            return new
            {
                days,
                posts = new
                {
                    thisPeriod = Sum(cur, x => x.Audience, x => x.Eng),
                    previousPeriod = Sum(prev, x => x.Audience, x => x.Eng),
                    byChannel = Groups(cur.GroupBy(p => p.Channel)),
                    byTopic = Groups(cur.GroupBy(p => p.Topic ?? "(no topic)")),
                    byFormat = Groups(cur.GroupBy(p => p.MediaType ?? "other")),
                    byWeekday = Groups(cur.GroupBy(p => WeekDays[(int)(p.PostedAt + IstClock.Offset).DayOfWeek])),
                    top = cur.OrderByDescending(p => p.Eng).Take(5).Select(p => new { p.Channel, date = (p.PostedAt + IstClock.Offset).ToString("d MMM"), p.Topic, p.MediaType, p.Audience, engagement = p.Eng, text = Short(p.Text) }),
                    weakest = cur.Where(p => p.Audience > 0).OrderBy(p => p.Eng).Take(3).Select(p => new { p.Channel, date = (p.PostedAt + IstClock.Offset).ToString("d MMM"), p.Topic, p.MediaType, p.Audience, engagement = p.Eng, text = Short(p.Text) }),
                    note = "WhatsApp Status, Channel and group posts are logged by hand, so they may be missing. Engagement = likes + comments + shares + saves.",
                },
                leadForms = new
                {
                    total = forms.Count,
                    byPlatform = forms.GroupBy(f => f.Platform == "ig" ? "Instagram" : "Facebook").Select(g => new { platform = g.Key, forms = g.Count(), cameIn = g.Count(x => CameIn(x.LeadId)) }),
                    byCampaign = forms.GroupBy(f => f.Campaign).Select(g => new { campaign = g.Key, forms = g.Count(), cameIn = g.Count(x => CameIn(x.LeadId)) }).OrderByDescending(x => x.forms).Take(10),
                },
                ads,
                messages = new
                {
                    newConversations = convs.Count,
                    byChannel = convs.GroupBy(c => c.Channel).Select(g => new { channel = g.Key, conversations = g.Count(), sharedPhone = g.Count(x => x.HasPhone), becameLeads = g.Count(x => x.LeadId != null) }),
                    medianFirstReplyMinutes = Median(firstReply),
                    repliedWithin15Min = firstReply.Count(x => x <= 15),
                    neverReplied = ids.Count - firstReply.Count,
                    leadsThatCameIn = convStatus.Count(st => st == "arrived" || st == "admitted"),
                    unansweredNow = await _db.SocialConversations.CountAsync(c => c.Status == "open" && c.LastDirection == "in" && c.LastInboundAt > now.AddDays(-1), ct),
                },
            };
        }

        private sealed record PostRow(string Channel, DateTime PostedAt, string? Topic, string? MediaType, string? Text, int Audience, int Eng);

        /// <summary>WhatsApp added up for the analyst: conversations, reply speed, busy hours, broadcasts and leads. Counts only; no phone numbers or names.</summary>
        private async Task<object> WhatsAppPackAsync(int days, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = IstClock.TodayStartUtc.AddDays(-days + 1);
            var prevFrom = from.AddDays(-days);
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.CreatedAt >= prevFrom)
                .Select(m => new { m.Phone, m.Direction, m.CreatedAt, m.Status, m.SentBy }).ToListAsync(ct);
            var cur = msgs.Where(m => m.CreatedAt >= from).ToList();
            var prev = msgs.Where(m => m.CreatedAt < from).ToList();
            object Volume<T>(List<T> xs, Func<T, string> dir, Func<T, string> phone) => new
            {
                messagesIn = xs.Count(x => dir(x) == "in"),
                messagesOut = xs.Count(x => dir(x) == "out"),
                peopleWhoWrote = xs.Where(x => dir(x) == "in").Select(phone).Distinct().Count(),
            };
            // First reply to each person's first message in the period.
            var replies = cur.GroupBy(m => m.Phone).Select(g =>
            {
                var firstIn = g.Where(m => m.Direction == "in").Select(m => (DateTime?)m.CreatedAt).Min();
                var reply = firstIn == null ? null : g.Where(m => m.Direction == "out" && m.SentBy != null && m.CreatedAt > firstIn).Select(m => (DateTime?)m.CreatedAt).Min();
                return (HasIn: firstIn != null, Minutes: firstIn != null && reply != null ? (reply.Value - firstIn.Value).TotalMinutes : (double?)null);
            }).Where(x => x.HasIn).ToList();
            var answered = replies.Where(r => r.Minutes != null).Select(r => r.Minutes!.Value).ToList();
            var busyHours = cur.Where(m => m.Direction == "in").GroupBy(m => (m.CreatedAt + IstClock.Offset).Hour)
                .Select(g => new { hourIst = g.Key, messages = g.Count() }).OrderByDescending(x => x.messages).Take(6).OrderBy(x => x.hourIst);

            var newConvs = await _db.WaConversations.CountAsync(c => c.CreatedAt >= from, ct);
            var optOuts = await _db.WaConversations.CountAsync(c => c.OptOut, ct);
            var leads = await _db.Leads.AsNoTracking().Where(l => (l.Source == "whatsapp" || l.Source == "partner_qr") && l.CreatedAt >= from)
                .GroupBy(l => l.Source).Select(g => new { source = g.Key, leads = g.Count(), cameIn = g.Count(x => x.Status == "arrived" || x.Status == "admitted"), stillNew = g.Count(x => x.Status == "new") })
                .ToListAsync(ct);

            var bc = await _db.Broadcasts.AsNoTracking().Where(b => b.SentAt >= from && (b.Status == "sent" || b.Status == "failed"))
                .Select(b => new { b.Kind, b.Title, b.Language, b.SentAt, b.RecipientCount, b.SentCount, b.DeliveredCount, b.ReadCount, b.ReplyCount, b.FailedCount }).ToListAsync(ct);
            static double Pct(int a, int b) => b == 0 ? 0 : Math.Round(100.0 * a / b, 1);

            return new
            {
                days,
                thisPeriod = Volume(cur, x => x.Direction, x => x.Phone),
                previousPeriod = Volume(prev, x => x.Direction, x => x.Phone),
                newConversations = newConvs,
                firstReply = new
                {
                    peopleWhoWrote = replies.Count,
                    answeredByStaff = answered.Count,
                    medianMinutes = Median(answered),
                    within15Min = answered.Count(x => x <= 15),
                    over2Hours = answered.Count(x => x > 120),
                    neverAnswered = replies.Count - answered.Count,
                    note = "Counts only replies typed by staff, not automatic replies.",
                },
                unansweredNow = await _db.WaConversations.CountAsync(c => c.Status == "open" && c.LastDirection == "in" && c.LastInboundAt > now.AddDays(-1), ct),
                busiestHoursIst = busyHours,
                optedOutTotal = optOuts,
                leads,
                broadcasts = new
                {
                    count = bc.Count,
                    byKind = bc.GroupBy(b => b.Kind).Select(g => new
                    {
                        kind = g.Key, broadcasts = g.Count(), sent = g.Sum(x => x.SentCount),
                        deliveredPct = Pct(g.Sum(x => x.DeliveredCount), g.Sum(x => x.SentCount)), readPct = Pct(g.Sum(x => x.ReadCount), g.Sum(x => x.SentCount)),
                        replyPct = Pct(g.Sum(x => x.ReplyCount), g.Sum(x => x.SentCount)), failed = g.Sum(x => x.FailedCount),
                    }),
                    byLanguage = bc.GroupBy(b => b.Language).Select(g => new { language = g.Key, broadcasts = g.Count(), readPct = Pct(g.Sum(x => x.ReadCount), g.Sum(x => x.SentCount)), replyPct = Pct(g.Sum(x => x.ReplyCount), g.Sum(x => x.SentCount)) }),
                    list = bc.OrderByDescending(b => b.SentAt).Take(10).Select(b => new
                    {
                        b.Title, b.Kind, b.Language, date = (b.SentAt!.Value + IstClock.Offset).ToString("d MMM"), sent = b.SentCount,
                        readPct = Pct(b.ReadCount, b.SentCount), replies = b.ReplyCount, failed = b.FailedCount,
                    }),
                },
            };
        }

        /// <summary>The Google numbers added up for the analyst: totals per source, top search terms, review counts. No names, no review text.</summary>
        private async Task<object> GooglePackAsync(int days, CancellationToken ct)
        {
            var to = DateOnly.FromDateTime(IstClock.NowIst);
            var from = to.AddDays(-days + 1);
            var prevFrom = from.AddDays(-days);
            var rows = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Dimension == "" && m.Date >= prevFrom && m.Date <= to && m.Metric != "rating" && m.Metric != "review_count")
                .GroupBy(m => new { m.Source, m.Metric, Cur = m.Date >= from })
                .Select(g => new { g.Key.Source, g.Key.Metric, g.Key.Cur, Value = g.Sum(x => x.Value) }).ToListAsync(ct);
            if (rows.Count == 0) return new { days, note = "No Google numbers yet: Google isn't connected in Google → Setup, or nothing has been fetched." };
            var totals = rows.GroupBy(r => r.Source).ToDictionary(g => GoogleSyncService.SourceLabels.GetValueOrDefault(g.Key, g.Key),
                g => g.GroupBy(x => x.Metric).Where(m => m.Key != "position_x_impr").ToDictionary(m => m.Key,
                    m => new { thisPeriod = Math.Round(m.Where(x => x.Cur).Sum(x => x.Value), 2), previousPeriod = Math.Round(m.Where(x => !x.Cur).Sum(x => x.Value), 2) }));
            var queries = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Source == "gsc" && m.Dimension.StartsWith("query:") && m.Metric == "clicks" && m.Date >= from)
                .GroupBy(m => m.Dimension).Select(g => new { term = g.Key.Substring(6), clicks = g.Sum(x => x.Value) })
                .OrderByDescending(x => x.clicks).Take(15).ToListAsync(ct);
            var keywords = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Source == "gbp" && m.Metric == "keyword_views" && m.Date >= new DateOnly(from.Year, from.Month, 1))
                .GroupBy(m => m.Dimension).Select(g => new { term = g.Key.Substring(8), views = g.Sum(x => x.Value) })
                .OrderByDescending(x => x.views).Take(15).ToListAsync(ct);
            var reviews = await _db.GoogleReviews.AsNoTracking().Select(x => new { x.Stars, x.PostedAt, Answered = x.ReplyText != null }).ToListAsync(ct);
            var fromUtc = IstClock.StartOfIstDayUtc(from);
            var leads = await _db.Leads.AsNoTracking()
                .Where(l => (l.Source == "google_listing" || l.Source == "google_ads" || l.Source == "web") && l.CreatedAt >= fromUtc)
                .GroupBy(l => l.Source).Select(g => new { source = g.Key, leads = g.Count(), arrived = g.Count(x => x.Status == "arrived" || x.Status == "admitted") })
                .ToListAsync(ct);
            return new
            {
                days, totals,
                note = "Business Profile, Search Console and YouTube numbers arrive 2-5 days late, so the last few days look low. views_search and views_maps = times the listing was shown.",
                topSearchTermsToWebsite = queries,
                topSearchTermsShowingListing = keywords,
                reviews = new
                {
                    total = reviews.Count,
                    newThisPeriod = reviews.Count(x => x.PostedAt >= fromUtc),
                    averageStars = reviews.Any(x => x.Stars > 0) ? Math.Round(reviews.Where(x => x.Stars > 0).Average(x => x.Stars), 1) : (double?)null,
                    unanswered = reviews.Count(x => !x.Answered),
                    lowRatedUnanswered = reviews.Count(x => !x.Answered && x.Stars is > 0 and <= 3),
                },
                leadsFromGoogle = leads,
            };
        }

        /// <summary>
        /// The disease register added up for the analyst, most useful parts first (the briefing pack is cut to a budget):
        /// totals, people by department (from known conditions and the complaint words typed on camp sheets), the readings
        /// (high BP, sugar, oxygen, pulse by age, sex, block and place), then diseases, age, sex, blocks, panchayats and months.
        /// Counts only; the register holds no names.
        /// </summary>
        private async Task<object> DiseasePackAsync(int days, string? district, string? block, CancellationToken ct, bool small = false)
        {
            var from = DateOnly.FromDateTime(IstClock.NowIst).AddDays(-days + 1);
            var rows = await DiseaseRegister.Filter(_db.DiseaseRecords.AsNoTracking(), from, null, district, block, null, null, null, null, null).ToListAsync(ct);
            if (rows.Count == 0) return new { days, district, block, cases = 0, note = "No disease data recorded for this period and place yet." };
            var places = await DiseaseRegister.PlacesAsync(_db, ct);
            int topN = small ? 8 : 12;
            var full = JsonSerializer.SerializeToNode(DiseaseRegister.Patterns(rows, places, topN), Json)!.AsObject();
            JsonNode? Take(string key, int n) => full[key] is JsonArray a ? new JsonArray(a.Take(n).Select(x => x?.DeepClone()).ToArray()) : full[key]?.DeepClone();

            var o = new JsonObject
            {
                ["days"] = days, ["district"] = district, ["block"] = block,
                ["glossary"] = "Camp-sheet words: SOB = shortness of breath; HTN/HTM = high BP; Lypoma = lipoma, a harmless fatty lump removed by a general surgeon (not cancer, not lymphoma); " +
                    "G.B = gall bladder; PP = after meals; Urine = a urine complaint (burning, frequency, retention, incontinence) for Urology.",
                ["note"] = "Camp sheets mostly record complaints (\"Urine\", \"SOB\", \"Lypoma\") rather than diagnoses; departments are worked out from those words. " +
                    "Disease keys starting with txt: are the words as typed. Readings count each person once.",
                ["totals"] = full["totals"]?.DeepClone(),
                ["planFacts"] = JsonSerializer.SerializeToNode(DiseaseRegister.PlanFacts(rows, places.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Name), take: small ? 10 : 16), Json),
                // The briefing has planFacts for this; the full lookup also gets the department summary.
                ["departments"] = small ? null : Take("departments", 14),
                ["readings"] = full["readings"]?.DeepClone(),
            };
            if (full["diseases"] is JsonArray ds)
                o["diseases"] = new JsonArray(ds.Take(topN).OfType<JsonObject>().Select(d => (JsonNode)new JsonObject { ["key"] = d["key"]?.DeepClone(), ["label"] = d["label"]?.DeepClone(), ["dept"] = d["dept"]?.DeepClone(), ["n"] = d["n"]?.DeepClone() }).ToArray());
            o["byAge"] = full["byAge"]?.DeepClone();
            o["bySex"] = full["bySex"]?.DeepClone();
            if (!small) o["diseaseByAge"] = full["diseaseByAge"]?.DeepClone();
            o["blocks"] = Take("blocks", small ? 5 : 20);
            if (!small && full["panchayats"] is JsonArray pans)
                o["panchayats"] = new JsonArray(pans.Take(small ? 10 : 20).OfType<JsonObject>()
                    .Select(p => (JsonNode)new JsonObject { ["name"] = p["name"]?.DeepClone(), ["block"] = p["block"]?.DeepClone(), ["cases"] = p["n"]?.DeepClone(), ["diseases"] = TopOf(p["diseases"] as JsonObject, small ? 3 : 6) }).ToArray());
            if (small && o["blocks"] is JsonArray bls)
                foreach (var b in bls.OfType<JsonObject>()) b["diseases"] = TopOf(b["diseases"] as JsonObject, 5);
            if (!small) o["months"] = full["months"]?.DeepClone();
            return o;
        }

        /// <summary>The <paramref name="n"/> biggest entries of a disease → count map.</summary>
        private static JsonObject? TopOf(JsonObject? counts, int n)
        {
            if (counts == null) return null;
            var o = new JsonObject();
            foreach (var kv in counts.OrderByDescending(kv => kv.Value?.GetValue<int>() ?? 0).Take(n)) o[kv.Key] = kv.Value?.DeepClone();
            return o;
        }

        /// <summary>Health camps held (funnel, screening, cost, follow-up gaps) and search demand, for the analyst.</summary>
        private async Task<object> CampPackAsync(int days, string? district, string? block, CancellationToken ct, bool small = false)
        {
            try { return await CampAnalytics.PackAsync(_db, days, district, block, ct, small); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Camp numbers for the analyst failed");
                return new { days, note = "Camp numbers could not be read this time." };
            }
        }

        private string _scope = "business";
        private readonly MetaService _meta;

        private readonly KeywordPlannerService? _planner;

        public AnalystAgent(IMarketingDbContext db, BusinessData data, GroqClient groq, IOptions<AnalystSettings> settings, ILogger<AnalystAgent> logger, MetaService meta, KeywordPlannerService? planner = null)
        {
            _meta = meta;
            _planner = planner;
            _db = db;
            _data = data;
            _groq = groq;
            _settings = settings.Value;
            _logger = logger;
        }

        public bool Configured => _groq.Configured;
        public string Model => _groq.Model;

        private static string Context =>
            $"You are the business analyst for {OrgText.Name}'s outreach programme{OrgText.OnlyFirst(" in Seemanchal, Bihar (Kishanganj, Purnia, Araria and Katihar districts)")}.{OrgText.KindNote} " +
            "Field agents visit panchayats and sign up partners: ASHA workers, " +
            "RMPs (rural medical practitioners), independent doctors, chemists, nursing homes, mukhiyas and ward members. " +
            "Partners refer patients to the hospital. A referral moves: referred → arrived → seen in OPD → admitted → procedure → discharged, " +
            "or 'lost' if the patient never came. The hospital pays some partners (payouts). Agents also ask every new partner six survey " +
            "questions about local illnesses, missing specialists, where patients go today, who decides, how families pay and transport. " +
            "People also contact the hospital directly as leads (WhatsApp, Facebook and Instagram forms and messages, partner QR codes, missed calls, health camps); " +
            "the get_leads tool covers them. The hospital's Google listing, website, YouTube and Google Ads are covered by get_google_numbers. " +
            "How many people search for something on Google, in which months, how much an ad click costs, and whether the hospital already shows for it: get_keyword_ideas (Google Keyword Planner). " +
            "Admissions are what the business cares about most, then arrival rate, then active partners, then field coverage. " +
            "Rules: use only numbers you were given or looked up with the tools; never invent figures; quote the numbers behind every point; " +
            "say plainly when the data is too thin to judge; write short, plain sentences a hospital marketing manager in India can act on; " +
            "name the block, partner type, department or agent concerned; every planned action needs an owner (a role such as Marketing manager, " +
            "Call desk, Camp coordinator, Admin, or a field agent by a name from the fieldAgents list you were given; never make up a person's name) " +
            "and a realistic number of days.";

        // ─── Tools the analyst may call (all read-only and aggregated) ─────────────

        private static JsonArray Tools() => JsonNode.Parse("""
        [
          {"type":"function","function":{"name":"get_overview","description":"Referral funnel, partners, payouts and 6-month trend for the last N days, with the previous N days for comparison.","parameters":{"type":"object","properties":{"days":{"type":"integer","description":"Length of the period in days, e.g. 7, 30, 90"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_breakdown","description":"Referred, arrived, admitted, lost and paid, split by block, partner type, field agent or hospital department, for the last N days (with admissions in the previous N days).","parameters":{"type":"object","properties":{"by":{"type":"string","enum":["block","type","agent","department"]},"days":{"type":"integer"}},"required":["by","days"]}}},
          {"type":"function","function":{"name":"get_top_partners","description":"Partners who sent the most patients in the last N days.","parameters":{"type":"object","properties":{"days":{"type":"integer"},"limit":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_gone_quiet_partners","description":"Partners who referred patients before the last N days but none during them.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_field_work","description":"Visits, panchayats visited vs in scope, least-covered blocks, per-agent visits and new partners, overdue follow-ups, open escalations and pending leave for the last N days.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_survey_needs","description":"Top answers to the survey questions the app asks, for the whole region or one block.","parameters":{"type":"object","properties":{"block":{"type":"string","description":"Block name, or empty for all"}},"required":[]}}},
          {"type":"function","function":{"name":"get_survey_coverage","description":"How well the survey is being done: answers and panchayats surveyed per block, and per agent how many were answered, skipped, or new contacts left without a survey (last 30 days).","parameters":{"type":"object","properties":{},"required":[]}}},
          {"type":"function","function":{"name":"get_camp_numbers","description":"Health camps held in the last N days (counts only): booked, attended, referred, came to the hospital and admitted, by camp, camp type, block and department; screening findings (high BP, sugar, oxygen, fever) and how many flagged people were not referred; cost per attendee and per patient; referred people who have not come yet; and what people search for on Google in those districts.","parameters":{"type":"object","properties":{"days":{"type":"integer"},"district":{"type":"string","description":"District name, or empty for all"},"block":{"type":"string","description":"Block name, or empty for all"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_disease_patterns","description":"The disease register (health camps and field, counts only, no names): cases by disease, age group, gender, block and month for the last N days, optionally for one district or block.","parameters":{"type":"object","properties":{"days":{"type":"integer"},"district":{"type":"string","description":"District name, or empty for all"},"block":{"type":"string","description":"Block name, or empty for all"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_money_summary","description":"Money paid to partners in the last N days against the admissions it brought: total, cost per admission, waiting approval, approved but unpaid, overdue, by purpose and partner type, top paid partners, partners paid with no admissions.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_leads","description":"People who contacted the hospital directly (WhatsApp, Facebook/Instagram forms and messages, partner QR codes, missed calls, health camps, walk-ins) in the last N days: count, appointment and arrival rate and first-reply time by source and by department, plus unanswered WhatsApp and Facebook/Instagram conversations right now.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_google_numbers","description":"The hospital's Google presence for the last N days against the previous N days, read from Google by NexMarket: Google listing (calls, direction requests, website clicks, times shown), Google Search clicks to the website and top search terms, website visits, YouTube views, Google Ads spend and calls, Google reviews (rating, unanswered, low ratings; no reviewer names), and leads from Google with how many arrived.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_social_numbers","description":"Facebook and Instagram for the last N days against the previous N days: posts by channel with reach and engagement, which topics, formats and weekdays work best, top and weakest posts, Lead Ads forms by campaign with how many leads came to the hospital, ad spend and cost per patient per campaign, and Messenger/Instagram conversations with reply speed and how many became leads.","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_whatsapp_numbers","description":"WhatsApp for the last N days against the previous N days: new conversations, messages in and out, first-reply time, conversations left unanswered, busiest hours, opt-outs, WhatsApp and partner-QR leads with arrivals, and broadcasts by kind with delivered, read and reply rates (no phone numbers or names).","parameters":{"type":"object","properties":{"days":{"type":"integer"}},"required":["days"]}}},
          {"type":"function","function":{"name":"get_keyword_ideas","description":"Google Keyword Planner for search terms around some words: average monthly searches, busiest months, ad competition and the top-of-page bid range, in all of Bihar or chosen districts, with whether the hospital already ranks on Google, runs ads or shows its listing for each. Use it to judge demand for a service, time content or camps, or size an ad budget. Answers are kept 30 days.","parameters":{"type":"object","properties":{"words":{"type":"string","description":"A few search words separated by commas, e.g. 'kidney stone, pathri'"},"districts":{"type":"string","description":"District names separated by commas, or empty for all of Bihar"},"lang":{"type":"string","enum":["both","hi","en"]}},"required":["words"]}}},
          {"type":"function","function":{"name":"get_tracked_items","description":"Issues, opportunities and planned actions already being tracked, with owner, due date and status.","parameters":{"type":"object","properties":{"status":{"type":"string","enum":["open","in_progress","done","dismissed","all"]}},"required":[]}}}
        ]
        """)!.AsArray();

        /// <summary>Models sometimes send numbers as strings and strings as numbers; read either.</summary>
        private static int? Int(JsonNode? n)
        {
            if (n is not JsonValue v) return null;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
            if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var p)) return p;
            return null;
        }
        private static string? Str(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToString()) : null;

        private async Task<string> RunToolAsync(string name, JsonObject args, CancellationToken ct)
        {
            int days = Math.Clamp(Int(args["days"]) ?? _settings.PeriodDays, 1, 365);
            var (from, to) = BusinessData.Days(days);
            object result;
            switch (name)
            {
                case "get_overview":
                    result = _data.Overview(await _data.LoadAsync(from, to, ct));
                    break;
                case "get_money_summary":
                    result = await _data.MoneyAsync(await _data.LoadAsync(from, to, ct), ct);
                    break;
                case "get_breakdown":
                    var by = Str(args["by"]) ?? "block";
                    result = _data.Breakdown(await _data.LoadAsync(from, to, ct), by, 40);
                    break;
                case "get_top_partners":
                    result = _data.TopPartners(await _data.LoadAsync(from, to, ct), Math.Clamp(Int(args["limit"]) ?? 10, 1, 30));
                    break;
                case "get_gone_quiet_partners":
                    result = _data.GoneQuiet(await _data.LoadAsync(from, to, ct));
                    break;
                case "get_field_work":
                    result = await _data.FieldAsync(await _data.LoadAsync(from, to, ct), ct);
                    break;
                case "get_survey_needs":
                    result = await _data.SurveyNeedsAsync(Str(args["block"]), ct);
                    break;
                case "get_survey_coverage":
                    result = await _data.SurveyCoverageAsync(ct);
                    break;
                case "get_camp_numbers":
                    result = await CampPackAsync(Math.Clamp((int?)Int(args["days"]) ?? 365, 7, 1095), Str(args["district"]), Str(args["block"]), ct);
                    break;
                case "get_disease_patterns":
                    result = await DiseasePackAsync(Math.Clamp((int?)Int(args["days"]) ?? 365, 7, 1095), Str(args["district"]), Str(args["block"]), ct);
                    break;
                case "get_leads":
                    result = await LeadsSummaryAsync(from, to, ct);
                    break;
                case "get_google_numbers":
                    result = await GooglePackAsync(Math.Clamp((int?)Int(args["days"]) ?? 30, 7, 365), ct);
                    break;
                case "get_social_numbers":
                    result = await SocialPackAsync(Math.Clamp((int?)Int(args["days"]) ?? 30, 7, 365), ct);
                    break;
                case "get_whatsapp_numbers":
                    result = await WhatsAppPackAsync(Math.Clamp((int?)Int(args["days"]) ?? 30, 7, 365), ct);
                    break;
                case "get_keyword_ideas":
                    result = await KeywordIdeasAsync(Str(args["words"]), Str(args["districts"]), Str(args["lang"]), ct);
                    break;
                case "get_tracked_items":
                    var st = Str(args["status"]) ?? "open";
                    var q = _db.AiItems.AsNoTracking();
                    q = q.Where(i => i.Scope == _scope);
                    if (st == "open") q = q.Where(i => i.Status == "open" || i.Status == "in_progress");
                    else if (st != "all") q = q.Where(i => i.Status == st);
                    result = await q.OrderByDescending(i => i.UpdatedAt).Take(40)
                        .Select(i => new { id = i.Id, i.Kind, i.Title, i.Area, i.Metric, i.Severity, i.Status, i.Owner, i.DueDate, i.Trend, i.TrendNote, i.Note, i.TimesRaised, firstRaised = i.CreatedAt })
                        .ToListAsync(ct);
                    break;
                default:
                    result = new { error = $"Unknown tool {name}" };
                    break;
            }
            var text = JsonSerializer.Serialize(result, Json);
            return text.Length > 6000 ? text[..6000] + "…(cut)" : text;
        }

        private static readonly string[] MonthShort = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

        /// <summary>Keyword Planner ideas for the analyst, cut to the 25 most searched, in plain fields.</summary>
        private async Task<object> KeywordIdeasAsync(string? words, string? districts, string? lang, CancellationToken ct)
        {
            if (_planner == null) return new { note = "Keyword Planner is not available here." };
            try
            {
                var ask = new PlannerAsk { Mode = "words", Words = words, Lang = lang, Places = (districts ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() };
                var r = await _planner.IdeasAsync(ask, "analyst", ct);
                if (r.Error != null) return new { note = r.Error };
                var node = JsonSerializer.SerializeToNode(r.Body)!.AsObject();
                var ideas = node["ideas"]!.AsArray().Take(25).Select(i => new
                {
                    term = (string?)i!["text"], monthlySearches = (long?)i["searches"], competition = (string?)i["competition"],
                    bid = i["bidLow"] == null ? null : $"{i["bidLow"]}–{i["bidHigh"]}",
                    busiestMonths = string.Join(", ", (i["peaks"]?.AsArray() ?? new JsonArray()).Select(p => MonthShort[Math.Clamp((int)p! - 1, 0, 11)])),
                    googlePosition = (double?)i["position"], adClicks90d = (int?)i["adClicks"], listingViews = (int?)i["gbpViews"], topic = (string?)i["topic"]?["name"],
                }).ToList();
                return new { places = node["places"], lang = (string?)node["lang"], currency = (string?)node["currency"], totalIdeas = (int?)node["total"], ideas, note = "Monthly searches are Google's 12-month average; bids are the top-of-page range in the currency given. googlePosition null means the hospital doesn't show for it." };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Keyword ideas for the analyst failed");
                return new { note = "Keyword Planner could not be read this time." };
            }
        }

        private sealed record LeadRow(string Source, string Status, string? Department, string? LostReason, DateTime CreatedAt, DateTime? FirstResponseAt);

        private static int? MedianMinutes(IEnumerable<LeadRow> rows)
        {
            var a = rows.Where(l => l.FirstResponseAt != null).Select(l => (l.FirstResponseAt!.Value - l.CreatedAt).TotalMinutes).OrderBy(x => x).ToList();
            return a.Count == 0 ? null : (int)Math.Round(a[a.Count / 2]);
        }
        private static bool GotAppointment(string s) => s is "appointment" or "arrived" or "admitted";
        private static bool Came(string s) => s is "arrived" or "admitted";

        private static object LeadGroups(IEnumerable<IGrouping<string, LeadRow>> groups) => groups.Select(g => new
        {
            key = g.Key,
            leads = g.Count(),
            appointment = g.Count(l => GotAppointment(l.Status)),
            arrived = g.Count(l => Came(l.Status)),
            admitted = g.Count(l => l.Status == "admitted"),
            lost = g.Count(l => l.Status == "lost"),
            medianFirstReplyMinutes = MedianMinutes(g),
        }).OrderByDescending(x => x.leads).Take(15).ToList();

        /// <summary>Leads by source and department for a period: counts and rates only, no names or numbers.</summary>
        private async Task<object> LeadsSummaryAsync(DateTime from, DateTime to, CancellationToken ct)
        {
            var rows = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= from && l.CreatedAt < to)
                .Select(l => new LeadRow(l.Source, l.Status, l.Department, l.LostReason, l.CreatedAt, l.FirstResponseAt)).ToListAsync(ct);
            var now = DateTime.UtcNow;
            return new
            {
                from, to,
                total = rows.Count,
                appointment = rows.Count(l => GotAppointment(l.Status)),
                arrived = rows.Count(l => Came(l.Status)),
                admitted = rows.Count(l => l.Status == "admitted"),
                lost = rows.Count(l => l.Status == "lost"),
                stillNew = rows.Count(l => l.Status == "new"),
                neverReplied = rows.Count(l => l.FirstResponseAt == null && l.Status == "new"),
                medianFirstReplyMinutes = MedianMinutes(rows),
                bySource = LeadGroups(rows.GroupBy(l => LeadInbox.SourceLabel(l.Source))),
                byDepartment = LeadGroups(rows.Where(l => !string.IsNullOrWhiteSpace(l.Department)).GroupBy(l => l.Department!.Trim())),
                lostReasons = rows.Where(l => l.Status == "lost" && !string.IsNullOrWhiteSpace(l.LostReason)).GroupBy(l => l.LostReason!)
                    .Select(g => new { reason = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(8).ToList(),
                unansweredNow = new
                {
                    whatsapp = await _db.WaConversations.CountAsync(c => c.Status == "open" && c.LastDirection == "in" && c.LastInboundAt > now.AddDays(-1), ct),
                    facebookInstagram = await _db.SocialConversations.CountAsync(c => c.Status == "open" && c.LastDirection == "in" && c.LastInboundAt > now.AddDays(-1), ct),
                },
            };
        }

        /// <summary>Lets the model look things up until it is ready. Returns tool calls made.</summary>
        private async Task<(int Calls, int Tokens)> InvestigateAsync(JsonArray messages, int maxRounds, List<string> used, CancellationToken ct)
        {
            int calls = 0, tokens = 0;
            var tools = Tools();
            for (int round = 0; round < maxRounds; round++)
            {
                var (msg, t) = await _groq.ChatAsync(messages, tools, null, ct, _patient);
                tokens += t;
                var toolCalls = msg["tool_calls"] as JsonArray;
                // Keep only what the API accepts back in history.
                var keep = new JsonObject { ["role"] = "assistant", ["content"] = msg["content"]?.GetValue<string>() ?? "" };
                if (toolCalls != null && toolCalls.Count > 0) keep["tool_calls"] = toolCalls.DeepClone();
                messages.Add(keep);
                if (toolCalls == null || toolCalls.Count == 0) break;
                foreach (var call in toolCalls)
                {
                    var fn = call!["function"]!;
                    var name = fn["name"]!.GetValue<string>();
                    JsonObject args;
                    try { args = JsonNode.Parse(fn["arguments"]?.GetValue<string>() ?? "{}") as JsonObject ?? new JsonObject(); }
                    catch (JsonException) { args = new JsonObject(); }
                    string output;
                    try { output = await RunToolAsync(name, args, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Analyst tool {Tool} failed", name);
                        output = JsonSerializer.Serialize(new { error = "That lookup failed." });
                    }
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call["id"]!.GetValue<string>(), ["content"] = output });
                    used.Add(name);
                    calls++;
                }
            }
            return (calls, tokens);
        }

        // ─── Briefing ──────────────────────────────────────────────────────────

        private static JsonObject BriefingFormat()
        {
            var item = """{"type":"object","additionalProperties":false,"required":["key","title","detail","area","metric","severity"],"properties":{"key":{"type":"string","description":"short stable slug, e.g. thakurganj-low-arrival"},"title":{"type":"string"},"detail":{"type":"string"},"area":{"type":"string"},"metric":{"type":"string","description":"the number being watched, e.g. 'arrival 41% (was 58%)'"},"severity":{"type":"string","enum":["high","medium","low"]}}}""";
            var schema = """
            {"type":"object","additionalProperties":false,
             "required":["summary","health","wins","issues","opportunities","plan","item_updates","watch_next"],
             "properties":{
               "summary":{"type":"string","description":"3-5 sentences: the state of the business this period"},
               "health":{"type":"string","enum":["good","watch","bad"]},
               "wins":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["title","detail"],"properties":{"title":{"type":"string"},"detail":{"type":"string"}}}},
               "issues":{"type":"array","items":ITEM},
               "opportunities":{"type":"array","items":ITEM},
               "plan":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["key","title","detail","owner","due_in_days","expected_impact"],"properties":{"key":{"type":"string"},"title":{"type":"string"},"detail":{"type":"string"},"owner":{"type":"string"},"due_in_days":{"type":"integer"},"expected_impact":{"type":"string"}}}},
               "item_updates":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["id","trend","note"],"properties":{"id":{"type":"string"},"trend":{"type":"string","enum":["better","same","worse","resolved"]},"note":{"type":"string"}}}},
               "watch_next":{"type":"array","items":{"type":"string"}}
             }}
            """.Replace("ITEM", item);
            return new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "briefing", ["schema"] = JsonNode.Parse(schema) },
            };
        }

        public async Task<AiBriefing> RunBriefingAsync(string createdBy, CancellationToken ct, string scope = "business")
        {
            _patient = true;
            if (!Configured) throw new AnalystUnavailableException("The AI analyst isn't switched on yet. Add the Groq API key on the server (Groq__ApiKey).");
            _scope = AnalystAreas.Normalize(scope);
            var area = AnalystAreas.Get(_scope);
            var (from, to) = BusinessData.Days(_settings.PeriodDays);
            var briefing = new AiBriefing { CreatedBy = createdBy, Scope = _scope, PeriodFrom = from, PeriodTo = to, Model = Model };
            _db.AiBriefings.Add(briefing);
            await _db.SaveChangesAsync(ct);

            try
            {
                var snap = await _data.LoadAsync(from, to, ct);
                var open = await _db.AiItems.AsNoTracking().Where(i => i.Scope == _scope && (i.Status == "open" || i.Status == "in_progress"))
                    .OrderByDescending(i => i.UpdatedAt).Take(30)
                    .Select(i => new { id = i.Id, i.Kind, i.Title, i.Area, i.Metric, i.Status, i.Owner, i.DueDate, i.Trend, i.Note, raisedOn = i.CreatedAt })
                    .ToListAsync(ct);
                object pack;
                if (_scope == "surveys")
                {
                    var coverage = await _data.SurveyCoverageAsync(ct);
                    var topBlocks = (await _db.SurveyResponses.AsNoTracking().Where(r => !r.IsSkipped && r.PanchayatId != null)
                            .Join(_db.Panchayats, r => r.PanchayatId, p => p.PanchayatId, (r, p) => p.Block)
                            .GroupBy(b => b).Select(g => new { g.Key, n = g.Count() }).OrderByDescending(x => x.n).Take(3).ToListAsync(ct))
                        .Select(x => x.Key).ToList();
                    var needsByBlock = new List<object>();
                    foreach (var blk in topBlocks) needsByBlock.Add(await _data.SurveyNeedsAsync(blk, ct));
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        hospitalDepartments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).Select(d => d.Name).ToListAsync(ct),
                        surveyCoverage = coverage,
                        needsWholeRegion = await _data.SurveyNeedsAsync(null, ct),
                        needsInBusiestBlocks = needsByBlock,
                        admissionsByDepartment = _data.Breakdown(snap, "department", 10),
                        admissionsByBlock = _data.Breakdown(snap, "block", 12),
                        trackedItems = open,
                    };
                }
                else if (_scope == "social")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        hospitalDepartments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).Select(d => d.Name).ToListAsync(ct),
                        facebookInstagramLast30Days = await SocialPackAsync(30, ct),
                        leads = await LeadsSummaryAsync(from, to, ct),
                        admissionsByDepartment = _data.Breakdown(snap, "department", 12),
                        trackedItems = open,
                    };
                }
                else if (_scope == "whatsapp")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        whatsappLast30Days = await WhatsAppPackAsync(30, ct),
                        leads = await LeadsSummaryAsync(from, to, ct),
                        trackedItems = open,
                    };
                }
                else if (_scope == "google")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        hospitalDepartments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).Select(d => d.Name).ToListAsync(ct),
                        googleLast30Days = await GooglePackAsync(30, ct),
                        googleLast90Days = await GooglePackAsync(90, ct),
                        leads = await LeadsSummaryAsync(from, to, ct),
                        admissionsByDepartment = _data.Breakdown(snap, "department", 12),
                        trackedItems = open,
                    };
                }
                else if (_scope == "health")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        hospitalDepartments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).Select(d => d.Name).ToListAsync(ct),
                        fieldAgents = snap.Agents.Values.Distinct().OrderBy(x => x).Take(40).ToList(),
                        diseaseRegisterLastYear = await DiseasePackAsync(365, null, null, ct, small: true),
                        healthCampsLastYear = await CampPackAsync(365, null, null, ct, small: true),
                        surveyNeedsWholeRegion = await _data.SurveyNeedsAsync(null, ct),
                        admissionsByDepartment = _data.Breakdown(snap, "department", 12),
                        admissionsByBlock = _data.Breakdown(snap, "block", 12),
                        trackedItems = open,
                    };
                }
                else if (_scope == "partners")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        periodDays = _settings.PeriodDays,
                        overview = _data.Overview(snap),
                        byPartnerType = _data.Breakdown(snap, "type", 12),
                        topPartners = _data.TopPartners(snap, 10),
                        goneQuiet = _data.GoneQuiet(snap, 10),
                        trackedItems = open,
                    };
                }
                else if (_scope == "field")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        periodDays = _settings.PeriodDays,
                        field = await _data.FieldAsync(snap, ct),
                        byAgent = _data.Breakdown(snap, "agent", 15),
                        trackedItems = open,
                    };
                }
                else if (_scope == "referrals")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        periodDays = _settings.PeriodDays,
                        overview = _data.Overview(snap),
                        byDepartment = _data.Breakdown(snap, "department", 15),
                        byBlock = _data.Breakdown(snap, "block", 15),
                        byPartnerType = _data.Breakdown(snap, "type", 10),
                        trackedItems = open,
                    };
                }
                else if (_scope == "money")
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        periodDays = _settings.PeriodDays,
                        money = await _data.MoneyAsync(snap, ct),
                        overview = _data.Overview(snap),
                        trackedItems = open,
                    };
                }
                else
                {
                    pack = new
                    {
                        today = IstClock.NowIst.ToString("dddd d MMMM yyyy"),
                        periodDays = _settings.PeriodDays,
                        overview = _data.Overview(snap),
                        byBlock = _data.Breakdown(snap, "block", 25),
                        byPartnerType = _data.Breakdown(snap, "type", 15),
                        field = await _data.FieldAsync(snap, ct),
                        trackedItems = open,
                    };
                }
                var packJson = JsonSerializer.Serialize(pack, Json);
                briefing.DataJson = packJson;
                // The opening figures must leave room for lookups within the per-request budget.
                // The health pack carries the register, the readings and the camps, so it gets a little more room.
                var packBudget = Math.Max(4000, area.Key == "health" ? _settings.MaxPromptChars * 3 / 5 : _settings.MaxPromptChars / 2);
                if (packJson.Length > packBudget) packJson = packJson[..packBudget] + "…(cut to fit)";
                var context = Context + area.Focus;

                var messages = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = context },
                    new JsonObject { ["role"] = "user", ["content"] =
                        $"Prepare the {(area.Key == "business" ? "overall" : area.Label.ToLowerInvariant())} briefing for the last {_settings.PeriodDays} days. Starting figures:\n{packJson}\n\n" +
                        $"Look deeper with the tools where something stands out ({area.Look}). " +
                        "Use at most 6 lookups. When you have enough, reply with the single word DONE." },
                };
                var used = new List<string>();
                var (calls, tokens) = await InvestigateAsync(messages, 4, used, ct);

                // Structured output can't be combined with tool messages, so the findings are folded into one plain prompt.
                var findings = new StringBuilder();
                foreach (var m in messages.Skip(2).OfType<JsonObject>())
                {
                    var role = m["role"]?.GetValue<string>();
                    var c = m["content"]?.GetValue<string>() ?? "";
                    if (role == "tool") findings.Append("Lookup result: ").AppendLine(c);
                    else if (role == "assistant" && c.Trim().Length > 0 && c.Trim() != "DONE") findings.Append("Your notes: ").AppendLine(c);
                }
                var ask = "Write the briefing. 2-4 wins, the most important issues (at most 6), opportunities (at most 4) and a plan of at most 6 concrete actions. " +
                    "Reuse the key of a tracked item when you are talking about the same thing. In item_updates, give every tracked item listed in the figures " +
                    "(use its id exactly) a trend and one sentence saying what the numbers show now. If there are no tracked items, item_updates is an empty list.";
                if (area.Key == "health") ask += " " + HealthAsk;
                var final = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = context },
                    new JsonObject { ["role"] = "user", ["content"] = $"Figures:\n{packJson}\n\n{findings}\n{ask}" },
                };
                JsonObject result;
                try
                {
                    var (msg, t2) = await _groq.ChatAsync(final, null, BriefingFormat(), ct, _patient);
                    tokens += t2;
                    result = JsonNode.Parse(msg["content"]?.GetValue<string>() ?? "{}")!.AsObject();
                }
                catch (AnalystUnavailableException)
                {
                    // Some models reject strict schemas; fall back to plain JSON mode with the shape spelled out.
                    final[1]!["content"] = final[1]!["content"]!.GetValue<string>() +
                        "\nReply with one JSON object with exactly these fields: summary (string), health (good|watch|bad), wins [{title,detail}], " +
                        "issues [{key,title,detail,area,metric,severity}], opportunities [same as issues], plan [{key,title,detail,owner,due_in_days,expected_impact}], " +
                        "item_updates [{id,trend (better|same|worse|resolved),note}], watch_next [string].";
                    var (msg, t3) = await _groq.ChatAsync(final, null, new JsonObject { ["type"] = "json_object" }, ct, _patient);
                    tokens += t3;
                    result = JsonNode.Parse(msg["content"]?.GetValue<string>() ?? "{}")!.AsObject();
                }

                // JSON mode doesn't enforce the shape: make sure every list is there so the page can always show it.
                foreach (var list in new[] { "wins", "issues", "opportunities", "plan", "item_updates", "watch_next" })
                    if (result[list] is not JsonArray) result[list] = new JsonArray();
                if (result["summary"] is not JsonValue) result["summary"] = "";
                if (Str(result["health"]) is not ("good" or "watch" or "bad")) result["health"] = "watch";
                KeepOwnersReal(result, snap.Agents.Values);
                briefing.ResultJson = result.ToJsonString();
                briefing.Summary = Str(result["summary"]);
                briefing.Health = Str(result["health"]);
                briefing.ToolCalls = calls;
                briefing.TokensUsed = tokens;
                await ApplyItemsAsync(briefing, result, ct);
                briefing.Status = "ok";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "AI briefing failed");
                briefing.Status = "failed";
                briefing.Error = ex is AnalystUnavailableException ? ex.Message : "The analyst couldn't finish this briefing. Try again in a few minutes.";
            }
            briefing.FinishedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return briefing;
        }

        /// <summary>
        /// How specific a health briefing must be. The figures already hold planFacts (block × department, and the readings
        /// to follow up), so every point can name the place, the people and the number.
        /// </summary>
        internal const string HealthAsk =
            "Be specific; a point without a place, a group of people and a number is not useful. Build from planFacts. " +
            "Every opportunity names the department, the block and its top panchayats, how many people, who they are (age group, women or men) " +
            "and, where it applies, how many had high BP or another reading out of range; its metric is that count (e.g. 'Urology · Kadwa · 6 people, 5 aged 60+'). " +
            "Every plan item is a concrete step: which camp or follow-up, in which panchayat(s) of which block, in which week (counted from today), " +
            "which specialist, which tests to bring (BP machine, glucometer, pulse oximeter, weighing scale, ECG), how people will be invited " +
            "(ASHA, mukhiya, WhatsApp to those already seen) and how they get to the hospital. expected_impact gives a number worked out in the open " +
            "from the figures (e.g. '63 with high BP × 30% who come = about 19 OPD visits'), never a bare percentage. " +
            "Use the readings: the share with high BP, very high BP, low SpO2 and fast pulse is a finding in its own right and the basis of a follow-up " +
            "list for the call desk. Say what was not measured (sugar, weight) and add measuring it to the next camp. " +
            "At most one issue may be about data quality. Do not call a department missing unless it is absent from hospitalDepartments, " +
            "and read camp-sheet words with the glossary (a lipoma is not cancer).";

        /// <summary>A planned action may name a field agent only if the agent exists; otherwise the owner becomes the role, to be assigned.</summary>
        public static void KeepOwnersReal(JsonObject result, IEnumerable<string> agents)
        {
            var known = agents.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim().ToLowerInvariant()).ToList();
            if (result["plan"] is not JsonArray plan) return;
            foreach (var item in plan.OfType<JsonObject>())
            {
                var owner = Str(item["owner"]);
                var m = Regex.Match(owner, @"^\s*(?:field\s*agent|agent)\s+(.+)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var name = m.Groups[1].Value.Trim().ToLowerInvariant();
                if (name.StartsWith('(') || name.StartsWith('<')) continue;
                if (!known.Any(k => k == name || k.StartsWith(name + " ") || name.StartsWith(k))) item["owner"] = "Field agent (to assign)";
            }
        }

        private static string Slug(string s)
        {
            var k = Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            return k.Length > 80 ? k[..80] : k;
        }

        private async Task ApplyItemsAsync(AiBriefing b, JsonObject r, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var today = AttendanceService.TodayIst;
            var incoming = new List<(string Kind, JsonObject Node)>();
            foreach (var kind in new[] { ("issues", "issue"), ("opportunities", "opportunity"), ("plan", "plan") })
                foreach (var n in (r[kind.Item1] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                    incoming.Add((kind.Item2, n));

            string Key(JsonObject node)
            {
                var k = Slug(Str(node["key"]) ?? Str(node["title"]) ?? "");
                return k == "" ? "" : AnalystAreas.Get(_scope).Prefix + k;
            }
            var keys = incoming.Select(x => Key(x.Node)).Where(k => k != "").ToList();
            var existing = await _db.AiItems.Where(i => keys.Contains(i.Key)).ToDictionaryAsync(i => i.Key, ct);

            foreach (var (kind, n) in incoming)
            {
                var key = Key(n);
                if (key == "") continue;
                string F(string f) => Str(n[f])?.Trim() ?? "";
                if (existing.TryGetValue(key, out var item))
                {
                    item.Title = F("title");
                    item.Detail = F("detail");
                    if (F("area") != "") item.Area = F("area");
                    if (F("metric") != "") item.Metric = F("metric");
                    if (F("severity") != "") item.Severity = F("severity");
                    item.LastBriefingId = b.Id;
                    item.TimesRaised++;
                    item.UpdatedAt = now;
                    if (item.Status == "done")
                    {
                        // Closed, but the numbers say it's back.
                        item.Status = "open";
                        item.ClosedAt = null;
                        item.Trend = "worse";
                        item.TrendNote = "Raised again after it was marked done.";
                    }
                    continue;
                }
                int due = Int(n["due_in_days"]) ?? 0;
                var created = new AiItem
                {
                    Key = key,
                    Kind = kind,
                    Scope = _scope,
                    Title = F("title"),
                    Detail = kind == "plan" && F("expected_impact") != "" ? $"{F("detail")} Expected: {F("expected_impact")}" : F("detail"),
                    Area = F("area") == "" ? null : F("area"),
                    Metric = F("metric") == "" ? null : F("metric"),
                    Severity = F("severity") is "high" or "medium" or "low" ? F("severity") : "medium",
                    Owner = kind == "plan" && F("owner") != "" ? F("owner") : null,
                    DueDate = kind == "plan" && due > 0 ? today.AddDays(Math.Min(due, 120)) : null,
                    FirstBriefingId = b.Id,
                    LastBriefingId = b.Id,
                    UpdatedBy = "analyst",
                };
                _db.AiItems.Add(created);
                existing[key] = created;
            }

            foreach (var u in (r["item_updates"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                if (!Guid.TryParse(Str(u["id"]), out var id)) continue;
                var item = await _db.AiItems.FirstOrDefaultAsync(i => i.Id == id, ct);
                if (item == null || item.Status is "done" or "dismissed") continue;
                item.Trend = Str(u["trend"]);
                item.TrendNote = Str(u["note"]);
                item.LastBriefingId = b.Id;
                item.UpdatedAt = now;
            }
        }

        // ─── Questions ─────────────────────────────────────────────────────────

        public record ChatTurn(string Role, string Content);

        public async Task<(string Answer, List<string> Tools)> AskAsync(string question, List<ChatTurn> history, CancellationToken ct, string scope = "business")
        {
            _scope = AnalystAreas.Normalize(scope);
            var (from, to) = BusinessData.Days(_settings.PeriodDays);
            var overview = _data.Overview(await _data.LoadAsync(from, to, ct));
            var messages = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = Context + AnalystAreas.Get(_scope).Focus +
                    " You are speaking as Vita, NexEagle's market analyst, in the CRM chat. Answer the user's question about the business. Look numbers up with the tools before answering; don't guess. " +
                    "Keep answers short: a direct answer first, then the numbers behind it, then at most three suggested actions. Plain text, short lists allowed." },
                new JsonObject { ["role"] = "system", ["content"] = $"Today is {IstClock.NowIst:dddd d MMMM yyyy}. Last {_settings.PeriodDays} days at a glance: {JsonSerializer.Serialize(overview, Json)}" },
            };
            foreach (var h in history.TakeLast(10))
            {
                if (h.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(h.Content)) continue;
                messages.Add(new JsonObject { ["role"] = h.Role, ["content"] = h.Content.Length > 4000 ? h.Content[..4000] : h.Content });
            }
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = question.Length > 2000 ? question[..2000] : question });

            var used = new List<string>();
            await InvestigateAsync(messages, 5, used, ct);
            var last = messages.Last() as JsonObject;
            var answer = last?["role"]?.GetValue<string>() == "assistant" && last["tool_calls"] == null ? last["content"]?.GetValue<string>() ?? "" : "";
            if (string.IsNullOrWhiteSpace(answer))
            {
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Answer now with what you have." });
                var (msg, _) = await _groq.ChatAsync(messages, null, null, ct, _patient);
                answer = msg["content"]?.GetValue<string>() ?? "";
            }
            return (answer.Trim(), used.Distinct().ToList());
        }
    }

    /// <summary>Runs the briefing once a day at the configured IST hour.</summary>
    public class AnalystScheduler : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly AnalystSettings _settings;
        private readonly ILogger<AnalystScheduler> _logger;

        private readonly OrgDirectory _orgs;

        public AnalystScheduler(IServiceScopeFactory scopes, IOptions<AnalystSettings> settings, ILogger<AnalystScheduler> logger, OrgDirectory orgs)
        {
            _orgs = orgs;
            _scopes = scopes;
            _settings = settings.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_settings.DailyHourIst < 0 || string.IsNullOrWhiteSpace(_settings.ApiKey)) return;
            while (!stoppingToken.IsCancellationRequested)
            {
                await _orgs.ForEachAsync(async _ =>
                {
                    if (IstClock.NowIst.Hour >= _settings.DailyHourIst)
                    {
                        using var scope = _scopes.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
                        var today = IstClock.TodayStartUtc;
                        bool done = await db.AiBriefings.AnyAsync(b => b.CreatedBy == "auto" && b.Scope == "business" && b.CreatedAt >= today, stoppingToken);
                        if (!done)
                        {
                            var agent = scope.ServiceProvider.GetRequiredService<AnalystAgent>();
                            await agent.RunBriefingAsync("auto", stoppingToken);
                        }
                        // The other areas change slowly: each about once a week, and at most one of them a day,
                        // so the free Groq plan's daily allowance is left for questions and the agents' helper.
                        bool otherToday = await db.AiBriefings.AnyAsync(b => b.CreatedBy == "auto" && b.Scope != "business" && b.CreatedAt >= today, stoppingToken);
                        if (!otherToday)
                        {
                            foreach (var area in AnalystAreas.All.Where(a => a.Key != "business"))
                            {
                                var since = today.AddDays(-(area.AutoEveryDays - 1));
                                if (await db.AiBriefings.AnyAsync(b => b.Scope == area.Key && b.Status == "ok" && b.CreatedAt >= since, stoppingToken)) continue;
                                // Give Groq's per-minute allowance time to refill after the overview run.
                                if (!done) await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
                                using var scope2 = _scopes.CreateScope();
                                var agent2 = scope2.ServiceProvider.GetRequiredService<AnalystAgent>();
                                await agent2.RunBriefingAsync("auto", stoppingToken, area.Key);
                                break;
                            }
                        }
                    }
                });
                try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
