using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>What to look up in Keyword Planner: some words, a page of the website, or a department's topics.</summary>
    public class PlannerAsk
    {
        /// <summary>words | page | department</summary>
        public string? Mode { get; set; }
        public string? Words { get; set; }
        public string? Url { get; set; }
        public string? Department { get; set; }
        /// <summary>"Bihar" for the whole state, or district names.</summary>
        public List<string>? Places { get; set; }
        /// <summary>both | hi | en</summary>
        public string? Lang { get; set; }
        public bool Refresh { get; set; }
    }

    public class ForecastKeyword
    {
        public string? Text { get; set; }
        /// <summary>exact | phrase | broad</summary>
        public string? Match { get; set; }
        /// <summary>Highest price per click, in the account's currency.</summary>
        public decimal? MaxCpc { get; set; }
    }

    public class ForecastAsk
    {
        public List<ForecastKeyword>? Keywords { get; set; }
        public List<string>? Places { get; set; }
        public string? Lang { get; set; }
        /// <summary>Daily budget in the account's currency.</summary>
        public decimal DailyBudget { get; set; }
    }

    /// <summary>
    /// Keyword Planner on demand, for Google → Keyword Planner and the analyst: ideas for some words, a page or a department
    /// in chosen districts and languages; one idea's searches per district; and what a daily budget would buy over the next
    /// 30 days. Google's answers are kept 30 days (kw_lookups). What the hospital already has for each idea (its Google
    /// position, ads, listing, topic) is added fresh from Keywords every time.
    /// </summary>
    public class KeywordPlannerService
    {
        public const int KeepDays = 30;
        public const int MaxIdeas = 400;
        public static readonly string[] DefaultDistricts = { "Purnia", "Katihar", "Araria", "Kishanganj", "Supaul", "Uttar Dinajpur" };
        private static readonly Dictionary<string, string> LangConst = new() { ["en"] = "languageConstants/1000", ["hi"] = "languageConstants/1023" };

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly GoogleApi _api;
        private readonly KeywordService _kw;

        public KeywordPlannerService(IMarketingDbContext db, IAppSettings settings, GoogleApi api, KeywordService kw) { _db = db; _settings = settings; _api = api; _kw = kw; }

        // ─── Rules (pure, tested) ────────────────────────────────────────────────────────────────────────────────

        public static string LangOf(string? lang) => lang is "hi" or "en" ? lang : "both";

        /// <summary>The seed words typed in: split on commas and new lines, tidied, 1–20 of them.</summary>
        public static List<string> SeedsOf(string? words) =>
            (words ?? "").Split(new[] { ',', '\n', ';', '،' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(KeywordService.Normalize).Where(w => w.Length is >= 2 and <= 80).Distinct().Take(20).ToList();

        /// <summary>The places asked for, tidied: "Bihar" alone when it is picked or nothing is, else known district names.</summary>
        public static List<string> PlacesOf(IEnumerable<string>? places, IEnumerable<string> known)
        {
            var k = known.ToDictionary(x => x, x => x, StringComparer.OrdinalIgnoreCase);
            var list = (places ?? Enumerable.Empty<string>()).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0).ToList();
            if (list.Count == 0 || list.Any(p => string.Equals(p, "Bihar", StringComparison.OrdinalIgnoreCase))) return new() { "Bihar" };
            var picked = list.Select(p => k.GetValueOrDefault(p)).Where(p => p != null).Select(p => p!).Distinct().OrderBy(p => p).ToList();
            return picked.Count == 0 ? new() { "Bihar" } : picked;
        }

        public static string KeyOf(string kind, object query) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "|" + JsonSerializer.Serialize(query))))[..32];

        public static string CompetitionOf(string? c) => c switch { "LOW" => "low", "MEDIUM" => "medium", "HIGH" => "high", _ => "" };

        /// <summary>One idea from generateKeywordIdeas.</summary>
        public sealed record Idea(string Text, long Searches, string Competition, int? CompetitionIndex, decimal? BidLow, decimal? BidHigh, List<long> Months, List<string> MonthKeys);

        public static List<Idea> IdeasOf(JsonElement root, int max = MaxIdeas)
        {
            var list = new List<Idea>();
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return list;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var x in results.EnumerateArray())
            {
                var text = KeywordService.Normalize(GoogleApi.Str(x, "text"));
                if (text.Length < 2 || !seen.Add(text)) continue;
                x.TryGetProperty("keywordIdeaMetrics", out var m);
                list.Add(IdeaOf(text, m));
                if (list.Count >= max) break;
            }
            return list.OrderByDescending(i => i.Searches).ThenBy(i => i.Text, StringComparer.Ordinal).ToList();
        }

        public static Idea IdeaOf(string text, JsonElement m)
        {
            var months = KeywordService.MonthlyOf(m).TakeLast(12).ToList();
            var low = GoogleApi.Num(m, "lowTopOfPageBidMicros");
            var high = GoogleApi.Num(m, "highTopOfPageBidMicros");
            return new Idea(text, (long)GoogleApi.Num(m, "avgMonthlySearches"), CompetitionOf(GoogleApi.Str(m, "competition")),
                int.TryParse(GoogleApi.Str(m, "competitionIndex"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ci) ? ci : null,
                low > 0 ? Math.Round(low / 1_000_000m, 2) : null, high > 0 ? Math.Round(high / 1_000_000m, 2) : null,
                months.Select(x => x.Searches).ToList(), months.Select(x => x.Month).ToList());
        }

        /// <summary>Calendar months (1–12) busier than 1.2× the year's average, from "2026-01"-style keys.</summary>
        public static int[] PeaksOf(IReadOnlyList<string> keys, IReadOnlyList<long> values) =>
            KeywordService.PeakMonths(keys.Zip(values, (k, v) => (int.Parse(k[5..], CultureInfo.InvariantCulture), v)));

        /// <summary>
        /// A department's busy and quiet months, from its keywords' monthly searches: 1 (much quieter than its own average)
        /// to 5 (busiest), so every department is read against itself and a small one still shows its season.
        /// </summary>
        public static int[] LevelsOf(long[] byMonth)
        {
            var nonZero = byMonth.Where(v => v > 0).ToList();
            if (nonZero.Count < 6) return new int[12];
            var avg = byMonth.Average();
            return byMonth.Select(v =>
            {
                var r = v / avg;
                return r < 0.75 ? 1 : r < 0.92 ? 2 : r < 1.08 ? 3 : r < 1.25 ? 4 : 5;
            }).ToArray();
        }

        /// <summary>Peak months that start 1–3 months after <paramref name="month"/>: pages take 6–10 weeks to show.</summary>
        public static bool DueSoon(int[] peaks, int month)
        {
            if (peaks.Length == 0) return false;
            var set = peaks.ToHashSet();
            if (set.Contains(month)) return false;                              // already in season: too late to start
            for (var ahead = 1; ahead <= 3; ahead++)
            {
                var m = (month - 1 + ahead) % 12 + 1;
                if (set.Contains(m)) return true;
            }
            return false;
        }

        // ─── Setup ───────────────────────────────────────────────────────────────────────────────────────────────

        public (bool Ready, string? Why, GoogleConfig Cfg) Readiness()
        {
            var cfg = GoogleConfig.Load(_settings);
            if (!cfg.Connected) return (false, "Connect Google in Google → Setup first.", cfg);
            if (string.IsNullOrWhiteSpace(cfg.AdsCustomer)) return (false, "Keyword Planner works through a Google Ads account. Pick the ad account in Google → Setup (it can stay paused, with no spend).", cfg);
            if (string.IsNullOrWhiteSpace(cfg.AdsDeveloperToken)) return (false, "Add the Google Ads developer token in Google → Setup (Google Ads → Tools → API Center).", cfg);
            return (true, null, cfg);
        }

        public async Task<List<string>> DistrictsAsync(CancellationToken ct)
        {
            var places = await _kw.PlacesAsync(ct);
            return DefaultDistricts.Concat(places.Values).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => Array.IndexOf(DefaultDistricts, d) is var i && i >= 0 ? i : 99).ThenBy(d => d).ToList();
        }

        private async Task<(List<string> Geo, string? Error)> GeoOf(GoogleConfig cfg, List<string> places, CancellationToken ct)
        {
            var (geo, err) = await _kw.GeoAsync(cfg, places.Where(p => p != "Bihar"), ct);
            var codes = places.Select(p => geo.GetValueOrDefault(p)).Where(g => g != null).Select(g => g!).Distinct().ToList();
            if (codes.Count == 0) return (codes, err ?? $"Google didn't find {string.Join(", ", places)} for Keyword Planner.");
            return (codes, null);
        }

        private async Task<KwLookup?> CachedAsync(string key, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-KeepDays);
            return await _db.KwLookups.AsNoTracking().Where(l => l.Key == key && l.CreatedAt >= since).OrderByDescending(l => l.CreatedAt).FirstOrDefaultAsync(ct);
        }

        private async Task SaveAsync(string kind, string key, object query, object result, int count, string? by, CancellationToken ct)
        {
            // Old answers to the same question, and anything past 30 days, go.
            var old = await _db.KwLookups.Where(l => l.Key == key || l.CreatedAt < DateTime.UtcNow.AddDays(-KeepDays)).ToListAsync(ct);
            _db.KwLookups.RemoveRange(old);
            _db.KwLookups.Add(new KwLookup { Kind = kind, Key = key, Query = JsonSerializer.Serialize(query), Result = JsonSerializer.Serialize(result), Count = count, CreatedBy = by });
            await _db.SaveChangesAsync(ct);
        }

        // ─── Ideas ───────────────────────────────────────────────────────────────────────────────────────────────

        public sealed record IdeasResult(string? Error, object? Body);

        public async Task<IdeasResult> IdeasAsync(PlannerAsk ask, string? by, CancellationToken ct)
        {
            var mode = ask.Mode is "page" or "department" ? ask.Mode : "words";
            var lang = LangOf(ask.Lang);
            var places = PlacesOf(ask.Places, await DistrictsAsync(ct));
            var seeds = SeedsOf(ask.Words);
            string? url = null;
            string? dept = null;
            if (mode == "page")
            {
                url = ask.Url?.Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return new("Paste the full address of a page, starting with https://", null);
                url = u.GetLeftPart(UriPartial.Path);
            }
            else if (mode == "department")
            {
                dept = ask.Department?.Trim();
                if (string.IsNullOrEmpty(dept)) return new("Pick a department.", null);
                var terms = await _db.KwTopics.AsNoTracking().Where(t => t.Department == dept && t.Status != "dismissed").Select(t => t.MatchTerms).ToListAsync(ct);
                seeds = terms.SelectMany(KeywordService.TermsOf).Select(KeywordService.Normalize).Where(t => t.Length >= 3).Distinct().Take(20).ToList();
                if (seeds.Count == 0) return new($"{dept} has no topic words yet. Add some in Keywords → Topics.", null);
            }
            else if (seeds.Count == 0) return new("Write a few words people might search, separated by commas.", null);

            var query = new { mode, seeds, url, dept, places, lang };
            var key = KeyOf("ideas", query);
            var hit = ask.Refresh ? null : await CachedAsync(key, ct);
            List<Idea> ideas;
            DateTime at;
            if (hit != null)
            {
                ideas = JsonSerializer.Deserialize<List<Idea>>(hit.Result) ?? new();
                at = hit.CreatedAt;
            }
            else
            {
                var (ready, why, cfg) = Readiness();
                if (!ready) return new(why, null);
                var (geo, geoErr) = await GeoOf(cfg, places, ct);
                if (geoErr != null) return new(geoErr, null);
                var body = new JsonObject
                {
                    ["geoTargetConstants"] = new JsonArray(geo.Select(g => (JsonNode)g).ToArray()),
                    ["keywordPlanNetwork"] = "GOOGLE_SEARCH",
                    ["includeAdultKeywords"] = false,
                    ["pageSize"] = 1000,
                };
                if (LangConst.TryGetValue(lang, out var lc)) body["language"] = lc;
                if (url != null && seeds.Count > 0) body["keywordAndUrlSeed"] = new JsonObject { ["url"] = url, ["keywords"] = new JsonArray(seeds.Select(s => (JsonNode)s).ToArray()) };
                else if (url != null) body["urlSeed"] = new JsonObject { ["url"] = url };
                else body["keywordSeed"] = new JsonObject { ["keywords"] = new JsonArray(seeds.Select(s => (JsonNode)s).ToArray()) };
                var r = await _api.PostAsync(cfg, $"https://googleads.googleapis.com/{cfg.AdsVersion}/customers/{cfg.AdsCustomer}:generateKeywordIdeas", body, ct, GoogleSyncService.AdsHeaders(cfg));
                if (!r.Ok || r.Doc == null) return new(r.Error ?? "Keyword Planner didn't answer.", null);
                using (r.Doc) ideas = IdeasOf(r.Doc.RootElement);
                at = DateTime.UtcNow;
                await SaveAsync("ideas", key, query, ideas, ideas.Count, by, ct);
            }
            return new(null, await DecorateAsync(ideas, query, places, lang, at, hit != null, ct));
        }

        /// <summary>Each idea with what the hospital already has for it: its Google position, ads, listing views and topic.</summary>
        private async Task<object> DecorateAsync(List<Idea> ideas, object query, List<string> places, string lang, DateTime at, bool cached, CancellationToken ct)
        {
            var texts = ideas.Select(i => i.Text).ToList();
            var have = await _db.KwKeywords.AsNoTracking().Where(k => texts.Contains(k.Text))
                .Select(k => new { k.Id, k.Text, k.TopicId, k.Position, k.Impressions, k.Clicks, k.GbpViews, k.AdClicks, k.AdCostMicros, k.Hidden, k.Lang }).ToListAsync(ct);
            var byText = have.GroupBy(k => k.Text).ToDictionary(g => g.Key, g => g.First());
            var topicIds = have.Where(k => k.TopicId != null).Select(k => k.TopicId!.Value).Distinct().ToList();
            var topics = await _db.KwTopics.AsNoTracking().Where(t => topicIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var cfg = GoogleConfig.Load(_settings);
            var monthKeys = ideas.FirstOrDefault(i => i.MonthKeys.Count == 12)?.MonthKeys ?? new List<string>();
            return new
            {
                at, cached, keepDays = KeepDays, query, places, lang, currency = cfg.AdsCurrency ?? "INR", months = monthKeys,
                total = ideas.Count,
                ideas = ideas.Select(i =>
                {
                    var k = byText.GetValueOrDefault(i.Text);
                    return new
                    {
                        text = i.Text, searches = i.Searches, competition = i.Competition, competitionIndex = i.CompetitionIndex,
                        bidLow = i.BidLow, bidHigh = i.BidHigh, months = i.Months,
                        peaks = i.MonthKeys.Count >= 6 ? PeaksOf(i.MonthKeys, i.Months) : Array.Empty<int>(),
                        lang = KeywordService.LangOf(i.Text),
                        keywordId = k?.Id, hidden = k?.Hidden ?? false,
                        position = k?.Position is double p ? Math.Round(p, 1) : (double?)null,
                        impressions = k?.Impressions ?? 0, clicks = k?.Clicks ?? 0,
                        adClicks = k?.AdClicks ?? 0, adCost = k == null ? 0 : Math.Round(k.AdCostMicros / 1_000_000m),
                        gbpViews = k?.GbpViews ?? 0,
                        topic = k?.TopicId is Guid tid && topics.TryGetValue(tid, out var tn) ? new { id = tid, name = tn } : null,
                    };
                }),
            };
        }

        // ─── One idea, per district ──────────────────────────────────────────────────────────────────────────────

        public async Task<IdeasResult> IdeaAsync(string? text, string? lang, string? by, CancellationToken ct)
        {
            var t = KeywordService.Normalize(text);
            if (t.Length < 2) return new("Which search term?", null);
            lang = LangOf(lang);
            var districts = await DistrictsAsync(ct);
            var query = new { text = t, districts, lang };
            var key = KeyOf("idea", query);
            var hit = await CachedAsync(key, ct);
            List<(string District, Idea Idea)> rows;
            DateTime at;
            if (hit != null)
            {
                rows = (JsonSerializer.Deserialize<List<AreaRow>>(hit.Result) ?? new()).Select(x => (x.District, x.Idea)).ToList();
                at = hit.CreatedAt;
            }
            else
            {
                var (ready, why, cfg) = Readiness();
                if (!ready) return new(why, null);
                var (geo, geoErr) = await _kw.GeoAsync(cfg, districts, ct);
                rows = new();
                string? lastErr = geoErr;
                foreach (var d in districts.Prepend("Bihar"))
                {
                    if (!geo.TryGetValue(d, out var g)) continue;
                    var body = new JsonObject
                    {
                        ["keywords"] = new JsonArray(t), ["geoTargetConstants"] = new JsonArray(g), ["keywordPlanNetwork"] = "GOOGLE_SEARCH",
                    };
                    if (LangConst.TryGetValue(lang, out var lc)) body["language"] = lc;
                    var r = await _api.PostAsync(cfg, $"https://googleads.googleapis.com/{cfg.AdsVersion}/customers/{cfg.AdsCustomer}:generateKeywordHistoricalMetrics", body, ct, GoogleSyncService.AdsHeaders(cfg));
                    if (!r.Ok || r.Doc == null) { lastErr = r.Error; if (r.Status is 401 or 403) break; continue; }
                    using (r.Doc)
                        if (r.Doc.RootElement.TryGetProperty("results", out var res))
                            foreach (var x in res.EnumerateArray())
                                if (x.TryGetProperty("keywordMetrics", out var m)) { rows.Add((d, IdeaOf(t, m))); break; }
                }
                if (rows.Count == 0) return new(lastErr ?? "Keyword Planner had no numbers for it.", null);
                at = DateTime.UtcNow;
                await SaveAsync("idea", key, query, rows.Select(x => new AreaRow(x.District, x.Idea)).ToList(), rows.Count, by, ct);
            }
            var state = rows.FirstOrDefault(x => x.District == "Bihar").Idea;
            var k = await _db.KwKeywords.AsNoTracking().FirstOrDefaultAsync(x => x.Text == t, ct);
            string? topicName = k?.TopicId is Guid tid ? await _db.KwTopics.AsNoTracking().Where(x => x.Id == tid).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
            return new(null, new
            {
                at, cached = hit != null, text = t, lang,
                bihar = state == null ? null : new { searches = state.Searches, competition = state.Competition, bidLow = state.BidLow, bidHigh = state.BidHigh, months = state.Months, monthKeys = state.MonthKeys, peaks = state.MonthKeys.Count >= 6 ? PeaksOf(state.MonthKeys, state.Months) : Array.Empty<int>() },
                districts = rows.Where(x => x.District != "Bihar").OrderByDescending(x => x.Idea.Searches).Select(x => new { district = x.District, searches = x.Idea.Searches, months = x.Idea.Months }),
                standing = new
                {
                    position = k?.Position is double p ? Math.Round(p, 1) : (double?)null, impressions = k?.Impressions ?? 0, clicks = k?.Clicks ?? 0,
                    adClicks = k?.AdClicks ?? 0, adCost = k == null ? 0 : Math.Round(k.AdCostMicros / 1_000_000m), gbpViews = k?.GbpViews ?? 0,
                    chats = k?.ChatCount ?? 0, topic = k?.TopicId is Guid id2 ? new { id = id2, name = topicName } : null,
                },
            });
        }

        public sealed record AreaRow(string District, Idea Idea);

        // ─── Forecast ────────────────────────────────────────────────────────────────────────────────────────────

        public static string MatchOf(string? m) => m switch { "exact" => "EXACT", "broad" => "BROAD", _ => "PHRASE" };

        public async Task<IdeasResult> ForecastAsync(ForecastAsk ask, string? by, CancellationToken ct)
        {
            var kws = (ask.Keywords ?? new()).Select(k => new { text = KeywordService.Normalize(k.Text), match = MatchOf(k.Match), maxCpc = k.MaxCpc is > 0 ? Math.Round(k.MaxCpc.Value, 2) : (decimal?)null })
                .Where(k => k.text.Length >= 2).GroupBy(k => (k.text, k.match)).Select(g => g.First()).Take(50).ToList();
            if (kws.Count == 0) return new("Pick at least one search term.", null);
            if (ask.DailyBudget is < 50 or > 1_000_000) return new("Set a daily budget between 50 and 10,00,000.", null);
            var budget = Math.Round(ask.DailyBudget);
            var places = PlacesOf(ask.Places, await DistrictsAsync(ct));
            var lang = LangOf(ask.Lang);
            var start = DateOnly.FromDateTime(IstClock.NowIst).AddDays(1);
            var end = start.AddDays(29);
            var query = new { kws, places, lang, budget, start };
            var key = KeyOf("forecast", query);
            var hit = await CachedAsync(key, ct);
            JsonObject metrics;
            DateTime at;
            var cfgNow = GoogleConfig.Load(_settings);
            if (hit != null)
            {
                metrics = JsonNode.Parse(hit.Result)!.AsObject();
                at = hit.CreatedAt;
            }
            else
            {
                var (ready, why, cfg) = Readiness();
                if (!ready) return new(why, null);
                var (geo, geoErr) = await GeoOf(cfg, places, ct);
                if (geoErr != null) return new(geoErr, null);
                var defaultCpc = kws.Max(k => k.maxCpc) ?? 50m;
                var campaign = new JsonObject
                {
                    ["keywordPlanNetwork"] = "GOOGLE_SEARCH",
                    ["geoModifiers"] = new JsonArray(geo.Select(g => (JsonNode)new JsonObject { ["geoTargetConstant"] = g }).ToArray()),
                    ["biddingStrategy"] = new JsonObject
                    {
                        ["manualCpcBiddingStrategy"] = new JsonObject
                        {
                            ["dailyBudgetMicros"] = ((long)(budget * 1_000_000)).ToString(CultureInfo.InvariantCulture),
                            ["maxCpcBidMicros"] = ((long)(defaultCpc * 1_000_000)).ToString(CultureInfo.InvariantCulture),
                        },
                    },
                    ["adGroups"] = new JsonArray(new JsonObject
                    {
                        ["biddableKeywords"] = new JsonArray(kws.Select(k => (JsonNode)new JsonObject
                        {
                            ["maxCpcBidMicros"] = ((long)((k.maxCpc ?? defaultCpc) * 1_000_000)).ToString(CultureInfo.InvariantCulture),
                            ["keyword"] = new JsonObject { ["text"] = k.text, ["matchType"] = k.match },
                        }).ToArray()),
                    }),
                };
                if (LangConst.TryGetValue(lang, out var lc)) campaign["languageConstants"] = new JsonArray(lc);
                var body = new JsonObject
                {
                    ["currencyCode"] = cfg.AdsCurrency ?? "INR",
                    ["forecastPeriod"] = new JsonObject { ["startDate"] = start.ToString("yyyy-MM-dd"), ["endDate"] = end.ToString("yyyy-MM-dd") },
                    ["campaign"] = campaign,
                };
                var r = await _api.PostAsync(cfg, $"https://googleads.googleapis.com/{cfg.AdsVersion}/customers/{cfg.AdsCustomer}:generateKeywordForecastMetrics", body, ct, GoogleSyncService.AdsHeaders(cfg));
                if (!r.Ok || r.Doc == null) return new(r.Error ?? "Keyword Planner didn't answer.", null);
                using (r.Doc) metrics = ForecastOf(r.Doc.RootElement);
                at = DateTime.UtcNow;
                await SaveAsync("forecast", key, query, metrics, 1, by, ct);
            }
            var own = await OwnRatesAsync(ct);
            var compare = await CostPerPatientAsync(ct);
            return new(null, new { at, cached = hit != null, currency = cfgNow.AdsCurrency ?? "INR", days = 30, start, end, budget, keywords = kws, places, lang, forecast = metrics, rates = own, compare });
        }

        /// <summary>The 30-day forecast in plain numbers (money in the account's currency).</summary>
        public static JsonObject ForecastOf(JsonElement root)
        {
            var o = new JsonObject();
            if (!root.TryGetProperty("campaignForecastMetrics", out var m)) return o;
            decimal Get(params string[] names) { foreach (var n in names) { var s = GoogleApi.Str(m, n); if (s != null) return GoogleApi.Num(s); } return 0; }
            o["impressions"] = Math.Round(Get("impressions"));
            o["clicks"] = Math.Round(Get("clicks"));
            o["ctr"] = Math.Round(Get("clickThroughRate") * 100, 2);
            o["cost"] = Math.Round(Get("costMicros") / 1_000_000m);
            var cpcMicros = Get("averageCpcMicros", "averageCpc");
            o["cpc"] = cpcMicros > 0 ? Math.Round(cpcMicros / 1_000_000m, 2) : (Get("clicks") > 0 ? Math.Round(Get("costMicros") / 1_000_000m / Get("clicks"), 2) : 0);
            o["conversions"] = Math.Round(Get("conversions"), 1);
            return o;
        }

        /// <summary>
        /// How the hospital's own website turns visits into enquiries and enquiries into patients, over 90 days, so a forecast
        /// of clicks becomes leads and patients. Too little data → typical starting values, said as such.
        /// </summary>
        public async Task<object> OwnRatesAsync(CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-90);
            var fromDay = DateOnly.FromDateTime(IstClock.NowIst).AddDays(-90);
            var sessions = (await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "ga4" && m.Dimension == "" && m.Metric == "sessions" && m.Date >= fromDay).Select(m => m.Value).ToListAsync(ct)).Sum();
            var web = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= since && (l.LandingPage != null || l.Source == "google_ads" || l.Source == "web")).Select(l => l.Status).ToListAsync(ct);
            var came = web.Count(s => s is "arrived" or "admitted");
            var leadOwn = sessions >= 200 && web.Count >= 5;
            var patientOwn = web.Count >= 10;
            return new
            {
                leadRate = leadOwn ? Math.Round(100m * web.Count / sessions, 1) : 4m,
                leadRateOwn = leadOwn,
                patientRate = patientOwn ? Math.Round(100m * came / web.Count, 1) : 30m,
                patientRateOwn = patientOwn,
                visits = Math.Round(sessions), leads = web.Count, came,
            };
        }

        /// <summary>What a patient really cost over 90 days through each paid route NexMarket can see.</summary>
        public async Task<List<object>> CostPerPatientAsync(CancellationToken ct)
        {
            var list = new List<object>();
            var since = DateTime.UtcNow.AddDays(-90);
            var fromDay = DateOnly.FromDateTime(IstClock.NowIst).AddDays(-90);
            var cfg = GoogleConfig.Load(_settings);

            // Google Ads: spend fetched each morning against the leads its clicks brought.
            decimal adsSpend = 0; int adsCame = 0;
            if (!string.IsNullOrWhiteSpace(cfg.AdsCustomer))
            {
                adsSpend = (await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "google_ads" && m.Account == cfg.AdsCustomer && m.Dimension == "" && m.Metric == "cost" && m.Date >= fromDay).Select(m => m.Value).ToListAsync(ct)).Sum();
                adsCame = await _db.Leads.AsNoTracking().CountAsync(l => l.CreatedAt >= since && l.Source == "google_ads" && (l.Status == "arrived" || l.Status == "admitted"), ct);
            }
            list.Add(Row("google_ads", "Google Ads", adsSpend, adsCame));

            // Paid content (Meta ads, posters, hoardings): its cost against the patients it brought.
            var links = (await _db.TrackedLinks.AsNoTracking().Where(l => l.Cost > 0)
                    .Select(l => new PaidLink(l.Id, l.Cost ?? 0, l.Kind, l.AdId, l.Channel, l.HoardingId, l.PublishedOn, l.CreatedAt)).ToListAsync(ct))
                .Where(l => (l.PublishedOn?.ToDateTime(TimeOnly.MinValue) ?? l.CreatedAt) >= since.AddDays(-30)).ToList();
            var ids = links.Select(l => l.Id).ToList();
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => t.LinkId != null && ids.Contains(t.LinkId.Value)).Select(t => new { LinkId = t.LinkId!.Value, t.LeadId }).ToListAsync(ct);
            var leadIds = touches.Select(t => t.LeadId).Distinct().ToList();
            var cameIds = (await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id) && (l.Status == "arrived" || l.Status == "admitted")).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            void Group(string key, string label, Func<PaidLink, bool> pick)
            {
                var g = links.Where(pick).ToList();
                if (g.Count == 0) return;
                var gid = g.Select(l => l.Id).ToHashSet();
                var came = touches.Where(t => gid.Contains(t.LinkId) && cameIds.Contains(t.LeadId)).Select(t => t.LeadId).Distinct().Count();
                list.Add(Row(key, label, g.Sum(l => (decimal)l.Cost), came));
            }
            Group("meta_ads", "Facebook and Instagram ads", l => l.AdId != null || (l.Kind == "ad" && (l.Channel == "facebook" || l.Channel == "instagram")));
            Group("print", "Posters and hoardings", l => l.HoardingId != null || l.Kind == "poster");

            // Health camps: what was spent against referred people who came.
            try
            {
                var pack = JsonSerializer.SerializeToNode(await CampAnalytics.PackAsync(_db, 90, null, null, ct, small: true));
                var t = pack?["totals"];
                var spent = t?["spent"] is JsonValue sv && sv.TryGetValue<decimal>(out var sp) ? sp : 0;
                var came = t?["came"] is JsonValue cv && cv.TryGetValue<int>(out var cn) ? cn : 0;
                if (spent > 0) list.Add(Row("camps", "Health camps", spent, came));
            }
            catch (Exception) { /* camps not readable: left out */ }
            return list;

            static object Row(string key, string label, decimal spend, int came) =>
                new { key, label, spend = Math.Round(spend), came, perPatient = came > 0 && spend > 0 ? Math.Round(spend / came) : (decimal?)null };
        }

        private sealed record PaidLink(Guid Id, int Cost, string Kind, string? AdId, string Channel, Guid? HoardingId, DateOnly? PublishedOn, DateTime CreatedAt);

        // ─── Seasonality ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Per department, searches in each calendar month (Jan…Dec) and a 1–5 level against its own average; for all of Bihar or one district.</summary>
        public async Task<object> SeasonalityAsync(string? district, CancellationToken ct)
        {
            var topics = await _db.KwTopics.AsNoTracking().Where(t => t.Status != "dismissed").Select(t => new { t.Id, t.Name, t.Department, t.Demand }).ToListAsync(ct);
            var dept = topics.ToDictionary(t => t.Id, t => string.IsNullOrWhiteSpace(t.Department) ? "General" : t.Department!);
            var kws = await _db.KwKeywords.AsNoTracking().Where(k => k.TopicId != null && !k.Hidden).Select(k => new { k.Id, k.Text, k.TopicId, k.Volume, k.VolumeJson }).ToListAsync(ct);
            var areaDistricts = await _db.KwAreaVolumes.AsNoTracking().Where(a => a.VolumeJson != null).Select(a => a.District).Distinct().ToListAsync(ct);
            var byDept = new Dictionary<string, long[]>();
            var sizes = new Dictionary<string, long>();
            var topWords = new Dictionary<string, List<(string Text, long V)>>();
            void Add(string d, string json, string text, long vol)
            {
                var arr = byDept.TryGetValue(d, out var a) ? a : byDept[d] = new long[12];
                foreach (var (m, v) in KeywordService.MonthsOf(json)) arr[int.Parse(m[5..], CultureInfo.InvariantCulture) - 1] += v;
                sizes[d] = sizes.GetValueOrDefault(d) + vol;
                (topWords.TryGetValue(d, out var l) ? l : topWords[d] = new()).Add((text, vol));
            }
            var pickedDistrict = string.IsNullOrWhiteSpace(district) ? null : areaDistricts.FirstOrDefault(x => string.Equals(x, district, StringComparison.OrdinalIgnoreCase));
            if (pickedDistrict != null)
            {
                var ids = kws.Select(k => k.Id).ToList();
                var rows = await _db.KwAreaVolumes.AsNoTracking().Where(a => a.District == pickedDistrict && a.VolumeJson != null && ids.Contains(a.KeywordId)).Select(a => new { a.KeywordId, a.VolumeJson, a.Volume }).ToListAsync(ct);
                var kwById = kws.ToDictionary(k => k.Id);
                foreach (var r in rows) if (kwById.TryGetValue(r.KeywordId, out var k)) Add(dept[k.TopicId!.Value], r.VolumeJson!, k.Text, r.Volume);
            }
            else
                foreach (var k in kws.Where(k => k.VolumeJson != null && dept.ContainsKey(k.TopicId!.Value))) Add(dept[k.TopicId!.Value], k.VolumeJson!, k.Text, k.Volume ?? 0);

            var month = IstClock.NowIst.Month;
            var depts = byDept.Where(kv => kv.Value.Count(v => v > 0) >= 6).OrderByDescending(kv => sizes.GetValueOrDefault(kv.Key)).Take(12).Select(kv =>
            {
                var peaks = KeywordService.PeakMonths(kv.Value.Select((v, i) => (i + 1, v)));
                var bigTopic = topics.Where(t => dept[t.Id] == kv.Key).OrderByDescending(t => t.Demand).FirstOrDefault();
                return new
                {
                    department = kv.Key, searches = sizes.GetValueOrDefault(kv.Key), months = kv.Value, levels = LevelsOf(kv.Value), peaks,
                    dueSoon = DueSoon(peaks, month),
                    topWords = topWords.GetValueOrDefault(kv.Key, new()).OrderByDescending(x => x.V).Take(3).Select(x => x.Text),
                    topic = bigTopic == null ? null : new { id = bigTopic.Id, name = bigTopic.Name },
                };
            }).ToList();
            return new
            {
                district = pickedDistrict, districts = areaDistricts.OrderBy(d => d), month,
                departments = depts,
                hasData = depts.Count > 0,
            };
        }
    }
}
