using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>Towns an ad can be shown around, with their centres.</summary>
    public static class AdPlaces
    {
        public static readonly (string Name, double Lat, double Lng)[] All =
        {
            ("Purnia", 25.7771, 87.4753), ("Kishanganj", 26.0982, 87.9450), ("Katihar", 25.5385, 87.5711), ("Araria", 26.1478, 87.4556),
            ("Forbesganj", 26.3020, 87.2650), ("Saharsa", 25.8835, 86.6006), ("Madhepura", 25.9210, 86.7920), ("Supaul", 26.1260, 86.6050),
            ("Banmankhi", 25.8870, 87.1940), ("Dalkhola", 25.8770, 87.8380), ("Bahadurganj", 26.2600, 87.8240), ("Thakurganj", 26.4290, 88.1350),
            ("Barsoi", 25.6300, 87.9200), ("Manihari", 25.3390, 87.6260), ("Kasba", 25.8560, 87.5380), ("Siliguri", 26.7271, 88.3953),
        };
    }

    /// <summary>One place an ad is shown around.</summary>
    public sealed class AdPlace
    {
        public string Name { get; set; } = string.Empty;
        public double Lat { get; set; }
        public double Lng { get; set; }
        public int Km { get; set; } = 20;
    }

    /// <summary>A campaign in the ad account, with what it spent and the leads and patients it brought into the CRM.</summary>
    public sealed class AdCampaignRow
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Objective { get; set; }
        /// <summary>ACTIVE | PAUSED (what the switch sets).</summary>
        public string Status { get; set; } = "PAUSED";
        /// <summary>What Meta says it is doing: ACTIVE, PAUSED, IN_PROCESS, WITH_ISSUES, PENDING_REVIEW, DISAPPROVED…</summary>
        public string? Effective { get; set; }
        /// <summary>whatsapp | form | calls | web | messenger | other</summary>
        public string Goal { get; set; } = "other";
        public decimal? DailyBudget { get; set; }
        /// <summary>campaign | adset | null when NexMarket can't change it (a total budget, or several ad sets).</summary>
        public string? BudgetLevel { get; set; }
        public string? BudgetAdSetId { get; set; }
        public bool Lifetime { get; set; }
        public DateTime? StartTime { get; set; }
        public DateTime? StopTime { get; set; }
        /// <summary>Its end date has passed. Meta still calls such a campaign ACTIVE, but it no longer spends.</summary>
        public bool Ended { get; set; }
        public decimal Spend { get; set; }
        public long Impressions { get; set; }
        public long Clicks { get; set; }
        public long MetaLeads { get; set; }
        public long Chats { get; set; }
        public int CrmLeads { get; set; }
        public int Arrived { get; set; }
        public int Admitted { get; set; }
        public decimal? CostPerLead { get; set; }
        public decimal? CostPerPatient { get; set; }
        /// <summary>The ad made in NexMarket, when it was.</summary>
        public Guid? MetaAdId { get; set; }
        public string? Code { get; set; }
    }

    /// <summary>
    /// Social → Ads: the ad account's campaigns with patients from the CRM, switching them on and off, changing budgets,
    /// making new ads (campaign, ad set, creative and ad through Meta's Marketing API) and automatic rules.
    /// </summary>
    public class MetaAdsService
    {
        private static readonly HashSet<string> ZeroDecimal = new(StringComparer.OrdinalIgnoreCase) { "JPY", "KRW", "VND", "CLP", "ISK", "PYG", "TWD", "HUF", "UGX", "IDR" };
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly MetaGraph _graph;
        private readonly MetaService _meta;
        private readonly IHttpClientFactory _http;
        private readonly IFileStore _files;
        private readonly INotifier _notifier;
        private readonly ILogger<MetaAdsService> _log;

        public MetaAdsService(IMarketingDbContext db, IAppSettings settings, IConfiguration config, MetaGraph graph, MetaService meta, IHttpClientFactory http,
            IFileStore files, INotifier notifier, ILogger<MetaAdsService> log)
        {
            _db = db; _settings = settings; _config = config; _graph = graph; _meta = meta; _http = http; _files = files; _notifier = notifier; _log = log;
        }

        public MetaConfig Cfg => MetaConfig.Load(_settings);
        private static string Act(MetaConfig c) => c.AdAccountId!.StartsWith("act_") ? c.AdAccountId : "act_" + c.AdAccountId;
        public static int Offset(string? currency) => currency != null && ZeroDecimal.Contains(currency) ? 1 : 100;
        public string? NotReady()
        {
            var c = Cfg;
            if (string.IsNullOrWhiteSpace(c.AccessToken)) return "Facebook isn't connected. Connect it in Setup.";
            if (string.IsNullOrWhiteSpace(c.AdAccountId)) return "Pick the ad account in Setup.";
            return null;
        }

        // ───────────────────────────── Reading ─────────────────────────────

        private static string? S(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;
        private static decimal D(string? s) => decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0;
        private static DateTime? T(string? s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.UtcDateTime : null;

        /// <summary>Every page of a Graph list (up to <paramref name="pages"/> pages), each item cloned so the documents can go.</summary>
        private async Task<(List<JsonElement> Items, string? Error)> ListAsync(string path, int pages, CancellationToken ct)
        {
            var c = Cfg;
            var items = new List<JsonElement>();
            string? next = path;
            for (var i = 0; i < pages && next != null; i++)
            {
                var r = await _graph.GetAsync(c.ApiVersion, next, c.AccessToken, ct);
                if (!r.Ok || r.Doc == null) return (items, r.Error);
                using (r.Doc)
                {
                    var root = r.Doc.RootElement;
                    if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                        foreach (var x in data.EnumerateArray()) items.Add(x.Clone());
                    next = root.TryGetProperty("paging", out var pg) && S(pg, "next") != null && pg.TryGetProperty("cursors", out var cur) && S(cur, "after") is { } after
                        ? path + (path.Contains('?') ? "&" : "?") + "after=" + Uri.EscapeDataString(after) : null;
                }
            }
            return (items, null);
        }

        public static string GoalOf(string? objective, IEnumerable<string?> destinations)
        {
            var d = destinations.Where(x => x != null).ToList();
            if (d.Contains("WHATSAPP")) return "whatsapp";
            if (d.Contains("ON_AD")) return "form";
            if (d.Contains("PHONE_CALL")) return "calls";
            if (d.Contains("MESSENGER") || d.Contains("INSTAGRAM_DIRECT")) return "messenger";
            if (objective is "OUTCOME_LEADS" or "LEAD_GENERATION") return "form";
            if (d.Contains("WEBSITE") || objective is "OUTCOME_TRAFFIC" or "LINK_CLICKS") return "web";
            return objective switch { "OUTCOME_AWARENESS" or "REACH" or "BRAND_AWARENESS" => "reach", "OUTCOME_ENGAGEMENT" or "POST_ENGAGEMENT" or "VIDEO_VIEWS" => "engagement", _ => "other" };
        }

        /// <summary>Which campaign each ad belongs to, so WhatsApp chats (which carry the ad's ID) count for their campaign.</summary>
        private async Task<Dictionary<string, string>> AdCampaignsAsync(CancellationToken ct)
        {
            var (ads, _) = await ListAsync($"{Act(Cfg)}/ads?fields=id,campaign_id&limit=500", 6, ct);
            return ads.Where(a => S(a, "id") != null && S(a, "campaign_id") != null).GroupBy(a => S(a, "id")!).ToDictionary(g => g.Key, g => S(g.First(), "campaign_id")!);
        }

        private sealed record CrmHit(string CampaignId, string? AdId, Guid? LeadId, DateTime At);

        /// <summary>Leads that came from the ad account's ads in the dates: Lead Ads forms (by campaign) and Click-to-WhatsApp chats (by ad).</summary>
        private async Task<List<CrmHit>> CrmHitsAsync(DateTime fromUtc, DateTime toUtc, Dictionary<string, string> adToCampaign, CancellationToken ct)
        {
            var forms = await _db.AdLeads.AsNoTracking().Where(a => a.CampaignId != null && a.CreatedAt >= fromUtc && a.CreatedAt < toUtc)
                .Select(a => new { a.CampaignId, a.AdId, a.LeadId, a.CreatedAt }).ToListAsync(ct);
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => t.Kind == "ad" && t.AdId != null && t.At >= fromUtc && t.At < toUtc)
                .Select(t => new { t.AdId, t.LeadId, t.At }).ToListAsync(ct);
            var hits = forms.Select(f => new CrmHit(f.CampaignId!, f.AdId, f.LeadId, f.CreatedAt)).ToList();
            foreach (var t in touches)
                if (adToCampaign.TryGetValue(t.AdId!, out var c)) hits.Add(new CrmHit(c, t.AdId, t.LeadId, t.At));
            // One lead counts once per campaign, at its first touch.
            return hits.GroupBy(h => (h.CampaignId, Key: h.LeadId?.ToString() ?? Guid.NewGuid().ToString())).Select(g => g.OrderBy(h => h.At).First()).ToList();
        }

        private async Task<Dictionary<Guid, string>> StatusesAsync(IEnumerable<CrmHit> hits, CancellationToken ct)
        {
            var ids = hits.Where(h => h.LeadId != null).Select(h => h.LeadId!.Value).Distinct().ToList();
            return ids.Count == 0 ? new() : await _db.Leads.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Status, ct);
        }

        private static bool Came(string? s) => s is "arrived" or "admitted";

        public async Task<(List<AdCampaignRow> Rows, string? Error)> CampaignsAsync(DateOnly from, DateOnly to, CancellationToken ct)
        {
            if (NotReady() is { } nr) return (new(), nr);
            var c = Cfg;
            var off = Offset(c.Currency);
            var (camps, err) = await ListAsync($"{Act(c)}/campaigns?fields=id,name,objective,status,effective_status,daily_budget,lifetime_budget,start_time,stop_time&limit=200", 5, ct);
            if (err != null && camps.Count == 0) return (new(), err);
            var (sets, _) = await ListAsync($"{Act(c)}/adsets?fields=id,campaign_id,daily_budget,lifetime_budget,destination_type,end_time,status&limit=500", 5, ct);
            var setsBy = sets.GroupBy(x => S(x, "campaign_id") ?? "").ToDictionary(g => g.Key, g => g.Where(x => S(x, "status") != "DELETED" && S(x, "status") != "ARCHIVED").ToList());
            var (insights, _, insightErr) = await _meta.AdsAsync(from, to, ct);
            var ins = insights.ToDictionary(x => x.Id);
            var adMap = await AdCampaignsAsync(ct);
            var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var toUtc = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var hits = await CrmHitsAsync(fromUtc, toUtc, adMap, ct);
            var status = await StatusesAsync(hits, ct);
            var ours = await _db.MetaAds.AsNoTracking().Where(a => a.CampaignId != null).Select(a => new { a.Id, a.CampaignId, a.LinkId }).ToListAsync(ct);
            var linkIds = ours.Where(o => o.LinkId != null).Select(o => o.LinkId!.Value).ToList();
            var codes = linkIds.Count == 0 ? new() : await _db.TrackedLinks.AsNoTracking().Where(l => linkIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Code, ct);

            var rows = new List<AdCampaignRow>();
            foreach (var x in camps)
            {
                var id = S(x, "id") ?? "";
                var st = S(x, "status");
                if (st is "DELETED" or "ARCHIVED") continue;
                var my = setsBy.GetValueOrDefault(id) ?? new();
                var row = new AdCampaignRow
                {
                    Id = id, Name = S(x, "name") ?? id, Objective = S(x, "objective"), Status = st == "ACTIVE" ? "ACTIVE" : "PAUSED", Effective = S(x, "effective_status"),
                    Goal = GoalOf(S(x, "objective"), my.Select(s => S(s, "destination_type"))), StartTime = T(S(x, "start_time")), StopTime = T(S(x, "stop_time")),
                };
                if (S(x, "daily_budget") is { } db && D(db) > 0) { row.DailyBudget = D(db) / off; row.BudgetLevel = "campaign"; }
                else if (S(x, "lifetime_budget") is { } lb && D(lb) > 0) row.Lifetime = true;
                else if (my.Count == 1 && S(my[0], "daily_budget") is { } sb && D(sb) > 0) { row.DailyBudget = D(sb) / off; row.BudgetLevel = "adset"; row.BudgetAdSetId = S(my[0], "id"); }
                else if (my.Any(s => D(S(s, "lifetime_budget")) > 0)) row.Lifetime = true;
                else if (my.Count > 1) row.DailyBudget = my.Sum(s => D(S(s, "daily_budget"))) / off;
                if (row.StopTime == null) row.StopTime = my.Select(s => T(S(s, "end_time"))).Where(t => t != null).DefaultIfEmpty(null).Max();
                row.Ended = row.StopTime != null && row.StopTime < DateTime.UtcNow;
                if (ins.TryGetValue(id, out var i))
                {
                    row.Spend = i.Spend; row.Impressions = i.Impressions; row.Clicks = i.Clicks; row.MetaLeads = i.MetaLeads; row.Chats = i.Chats;
                }
                Fill(row, hits.Where(h => h.CampaignId == id), status);
                var o = ours.FirstOrDefault(a => a.CampaignId == id);
                if (o != null) { row.MetaAdId = o.Id; row.Code = o.LinkId != null ? codes.GetValueOrDefault(o.LinkId.Value) : null; }
                rows.Add(row);
            }
            return (rows, insightErr ?? err);
        }

        private static void Fill(AdCampaignRow row, IEnumerable<CrmHit> hits, Dictionary<Guid, string> status)
        {
            var list = hits.ToList();
            row.CrmLeads = list.Count;
            row.Arrived = list.Count(h => h.LeadId != null && Came(status.GetValueOrDefault(h.LeadId.Value)));
            row.Admitted = list.Count(h => h.LeadId != null && status.GetValueOrDefault(h.LeadId.Value) == "admitted");
            var leads = Math.Max(row.MetaLeads + row.Chats, row.CrmLeads);
            row.CostPerLead = leads > 0 && row.Spend > 0 ? Math.Round(row.Spend / leads, 0) : null;
            row.CostPerPatient = row.Arrived > 0 && row.Spend > 0 ? Math.Round(row.Spend / row.Arrived, 0) : null;
        }

        /// <summary>One campaign: daily spend against patients, each ad's results, its changes and the rules on it.</summary>
        public async Task<object?> CampaignAsync(string id, int days, CancellationToken ct)
        {
            var c = Cfg;
            var off = Offset(c.Currency);
            var head = await _graph.GetAsync(c.ApiVersion, $"{id}?fields=id,name,objective,status,effective_status,daily_budget,lifetime_budget,start_time,stop_time,account_id", c.AccessToken, ct);
            if (!head.Ok || head.Doc == null) return null;
            JsonElement h;
            using (head.Doc) h = head.Doc.RootElement.Clone();
            if (!SameAccount(S(h, "account_id"), c)) return null;
            var to = DateOnly.FromDateTime(IstClock.NowIst);
            var from = to.AddDays(-(days - 1));
            var range = Uri.EscapeDataString($"{{\"since\":\"{from:yyyy-MM-dd}\",\"until\":\"{to:yyyy-MM-dd}\"}}");
            var (daily, _) = await ListAsync($"{id}/insights?fields=spend,impressions,clicks,actions&time_increment=1&time_range={range}&limit=100", 2, ct);
            var (perAd, _) = await ListAsync($"{id}/insights?level=ad&fields=ad_id,ad_name,spend,actions&time_range={range}&limit=100", 2, ct);
            var (ads, _) = await ListAsync($"{id}/ads?fields=id,name,effective_status,creative{{thumbnail_url}}&limit=100", 2, ct);
            var (sets, _) = await ListAsync($"{id}/adsets?fields=id,daily_budget,lifetime_budget,destination_type,end_time&limit=50", 1, ct);
            var adMap = ads.Where(a => S(a, "id") != null).ToDictionary(a => S(a, "id")!, _ => id);
            var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var hits = (await CrmHitsAsync(fromUtc, DateTime.UtcNow.AddMinutes(1), adMap, ct)).Where(x => x.CampaignId == id).ToList();
            var status = await StatusesAsync(hits, ct);

            var spendByDay = daily.ToDictionary(d => S(d, "date_start") ?? "", d => D(S(d, "spend")));
            var dayRows = Enumerable.Range(0, days).Select(i =>
            {
                var d = from.AddDays(i);
                var key = d.ToString("yyyy-MM-dd");
                var dayHits = hits.Where(x => DateOnly.FromDateTime(x.At + IstClock.Offset) == d).ToList();
                return new
                {
                    date = key, spend = spendByDay.GetValueOrDefault(key), leads = dayHits.Count,
                    came = dayHits.Count(x => x.LeadId != null && Came(status.GetValueOrDefault(x.LeadId.Value))),
                };
            }).ToList();
            var adRows = ads.Select(a =>
            {
                var aid = S(a, "id")!;
                var i = perAd.FirstOrDefault(p => S(p, "ad_id") == aid);
                var aHits = hits.Where(x => x.AdId == aid).ToList();
                long Count(string type) => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("actions", out var acts)
                    ? acts.EnumerateArray().Where(x => S(x, "action_type") == type).Select(x => (long)D(S(x, "value"))).FirstOrDefault() : 0;
                return new
                {
                    id = aid, name = S(a, "name"), status = S(a, "effective_status"),
                    thumb = a.TryGetProperty("creative", out var cr) ? S(cr, "thumbnail_url") : null,
                    spend = i.ValueKind == JsonValueKind.Object ? D(S(i, "spend")) : 0,
                    chats = Count("onsite_conversion.messaging_conversation_started_7d"), metaLeads = Math.Max(Count("lead"), Count("onsite_conversion.lead_grouped")),
                    crmLeads = aHits.Count, came = aHits.Count(x => x.LeadId != null && Came(status.GetValueOrDefault(x.LeadId.Value))),
                };
            }).ToList();
            var changes = await _db.MetaAdChanges.AsNoTracking().Where(x => x.CampaignId == id).OrderByDescending(x => x.At).Take(30).ToListAsync(ct);
            var names = await NamesAsync(changes.Select(x => x.By), ct);
            var rules = await _db.MetaAdRules.AsNoTracking().Where(r => r.CampaignId == null || r.CampaignId == id).OrderBy(r => r.CreatedAt).ToListAsync(ct);
            var ours = await _db.MetaAds.AsNoTracking().FirstOrDefaultAsync(a => a.CampaignId == id, ct);
            var code = ours?.LinkId == null ? null : await _db.TrackedLinks.AsNoTracking().Where(l => l.Id == ours.LinkId).Select(l => l.Code).FirstOrDefaultAsync(ct);

            decimal? budget = null; string? level = null;
            if (D(S(h, "daily_budget")) > 0) { budget = D(S(h, "daily_budget")) / off; level = "campaign"; }
            else if (sets.Count == 1 && D(S(sets[0], "daily_budget")) > 0) { budget = D(S(sets[0], "daily_budget")) / off; level = "adset"; }
            var spend = dayRows.Sum(d => d.spend);
            var came = hits.Count(x => x.LeadId != null && Came(status.GetValueOrDefault(x.LeadId.Value)));
            var stop = T(S(h, "stop_time")) ?? sets.Select(s => T(S(s, "end_time"))).Where(t => t != null).DefaultIfEmpty(null).Max();
            return new
            {
                id, name = S(h, "name"), status = S(h, "status") == "ACTIVE" ? "ACTIVE" : "PAUSED", effective = S(h, "effective_status"),
                goal = GoalOf(S(h, "objective"), sets.Select(s => S(s, "destination_type"))), dailyBudget = budget, budgetLevel = level,
                lifetime = budget == null && (D(S(h, "lifetime_budget")) > 0 || sets.Any(s => D(S(s, "lifetime_budget")) > 0)),
                startTime = T(S(h, "start_time")), stopTime = stop, ended = stop != null && stop < DateTime.UtcNow,
                currency = c.Currency, days = dayRows, ads = adRows,
                totals = new { spend, leads = hits.Count, came, costPerPatient = came > 0 && spend > 0 ? Math.Round(spend / came, 0) : (decimal?)null },
                changes = changes.Select(x => new { x.Kind, x.Text, x.At, by = x.By == "rule" ? "Automatic rule" : names.GetValueOrDefault(x.By) ?? x.By }),
                rules = rules.Select(RuleView), metaAdId = ours?.Id, code,
            };
        }

        private bool SameAccount(string? accountId, MetaConfig c) => accountId != null && Act(c) == "act_" + accountId.Replace("act_", "");

        public async Task<Dictionary<string, string>> NamesAsync(IEnumerable<string?> ids, CancellationToken ct)
        {
            var list = ids.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            return list.Count == 0 ? new() : await _db.Agents.AsNoTracking().Where(a => list.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
        }

        // ───────────────────────────── Changing a campaign ─────────────────────────────

        private async Task<(JsonElement Head, string? Error)> OwnedAsync(string id, string fields, CancellationToken ct)
        {
            var c = Cfg;
            if (!Regex.IsMatch(id, @"^\d{5,25}$")) return (default, "That isn't a campaign ID.");
            var r = await _graph.GetAsync(c.ApiVersion, $"{id}?fields=account_id,name,{fields}", c.AccessToken, ct);
            if (!r.Ok || r.Doc == null) return (default, r.Error ?? "Meta didn't find that campaign.");
            JsonElement h;
            using (r.Doc) h = r.Doc.RootElement.Clone();
            return SameAccount(S(h, "account_id"), c) ? (h, null) : (default, "That campaign isn't in the connected ad account.");
        }

        private void Log(string campaignId, string? name, string kind, string text, string by, Guid? rule = null) =>
            _db.MetaAdChanges.Add(new MetaAdChange { CampaignId = campaignId, CampaignName = name, Kind = kind, Text = text, By = by, RuleId = rule });

        public async Task<string?> SetStatusAsync(string id, bool on, string by, CancellationToken ct, Guid? rule = null, string? why = null)
        {
            var (h, err) = await OwnedAsync(id, "status", ct);
            if (err != null) return err;
            var c = Cfg;
            var r = await _graph.PostAsync(c.ApiVersion, id, c.AccessToken, new { status = on ? "ACTIVE" : "PAUSED" }, ct);
            if (!r.Ok) return "Meta said: " + r.Error;
            r.Doc?.Dispose();
            Log(id, S(h, "name"), rule != null ? "rule" : "status", (on ? "Switched on" : "Paused") + (why != null ? $": {why}" : ""), by, rule);
            await _db.SaveChangesAsync(ct);
            return null;
        }

        /// <summary>Sets the daily budget (whole rupees) where it lives: on the campaign, or on its one ad set.</summary>
        public async Task<(string? Error, decimal? Old)> SetBudgetAsync(string id, decimal daily, string by, CancellationToken ct, Guid? rule = null, string? why = null)
        {
            var (h, err) = await OwnedAsync(id, "daily_budget,lifetime_budget", ct);
            if (err != null) return (err, null);
            var c = Cfg;
            var off = Offset(c.Currency);
            string target;
            decimal old;
            if (D(S(h, "daily_budget")) > 0) { target = id; old = D(S(h, "daily_budget")) / off; }
            else
            {
                var (sets, _) = await ListAsync($"{id}/adsets?fields=id,daily_budget,lifetime_budget,status&limit=50", 1, ct);
                var live = sets.Where(s => S(s, "status") is not ("DELETED" or "ARCHIVED")).ToList();
                if (live.Count != 1 || D(S(live[0], "daily_budget")) <= 0)
                    return ("This campaign's budget is a total, or split over several ad sets. Change it in Ads Manager.", null);
                target = S(live[0], "id")!; old = D(S(live[0], "daily_budget")) / off;
            }
            var minor = (long)Math.Round(daily * off);
            var r = await _graph.PostAsync(c.ApiVersion, target, c.AccessToken, new { daily_budget = minor.ToString(CultureInfo.InvariantCulture) }, ct);
            if (!r.Ok) return ("Meta said: " + r.Error, old);
            r.Doc?.Dispose();
            Log(id, S(h, "name"), rule != null ? "rule" : "budget", $"Daily budget {Money(old)} → {Money(daily)}" + (why != null ? $": {why}" : ""), by, rule);
            await _db.SaveChangesAsync(ct);
            return (null, old);
        }

        public string Money(decimal v) => (Cfg.Currency ?? "INR") == "INR" ? "₹" + v.ToString("#,##0", new CultureInfo("en-IN")) : $"{v:#,##0} {Cfg.Currency}";

        // ───────────────────────────── Making an ad ─────────────────────────────

        public static List<AdPlace> Places(MetaAd a)
        {
            try { return JsonSerializer.Deserialize<List<AdPlace>>(a.PlacesJson, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new(); }
            catch (JsonException) { return new(); }
        }

        private static readonly (Regex Rx, string Why)[] Wording =
        {
            (new(@"\b(do\s+you|you|are\s+you)\s+(have|suffer(ing)?|diagnosed)\b", RegexOptions.IgnoreCase), "Asks or says what the reader has (\"Do you have…\"). Meta rejects ads that suggest it knows someone's health. Say what the hospital treats instead."),
            (new(@"\b(guarantee(d)?|100\s*%|permanent(ly)?\s+cure|cure(d)?\s+forever)\b", RegexOptions.IgnoreCase), "Promises a result (\"guaranteed\", \"100%\", \"permanent cure\"). Health ads can't promise outcomes."),
            (new(@"(गारंटी|पक्का इलाज|जड़ से खत्म|100\s*%)"), "Promises a result in Hindi (गारंटी, पक्का इलाज, जड़ से खत्म). Health ads can't promise outcomes."),
            (new(@"\bbefore\s+(and|&)\s+after\b", RegexOptions.IgnoreCase), "Before-and-after is not allowed in health ads."),
            (new(@"(क्या आप(को)?\s.*(से|की)?\s*(पीड़ित|परेशान))"), "Asks the reader if they suffer from something. Meta rejects that; say what the hospital treats instead."),
        };

        public sealed record AdCheck(List<string> Problems, List<string> Warnings, List<string> Passed, decimal? MaxSpend, int? Days);

        public async Task<AdCheck> CheckAsync(MetaAd a, CancellationToken ct)
        {
            var c = Cfg;
            var problems = new List<string>();
            var warnings = new List<string>();
            var passed = new List<string>();
            if (NotReady() is { } nr) problems.Add(nr); else passed.Add($"Ad account connected{(c.AdAccountName != null ? ", " + c.AdAccountName : "")}{(c.Currency != null ? $" ({c.Currency})" : "")}");
            if (!c.PageConnected) problems.Add("The Facebook Page isn't connected. Connect it in Setup."); else passed.Add($"Runs as the Page {c.PageName}");
            if (string.IsNullOrWhiteSpace(a.Text)) problems.Add("Write the ad's text.");
            else if (a.Text.Length > 2000) problems.Add("The text is over 2,000 characters.");
            if (a.MediaKey == null) problems.Add("Add a picture.");
            var places = Places(a);
            if (places.Count == 0) problems.Add("Pick at least one place.");
            else if (places.Any(p => p.Km is < 1 or > 80)) problems.Add("Each place's distance must be 1 to 80 km.");
            if (a.AgeMin < 18) problems.Add("Health ads must be for people 18 and over.");
            if (a.AgeMax < a.AgeMin) problems.Add("The oldest age is below the youngest.");
            if (a.DailyBudget < 100) problems.Add("Meta needs a daily budget of at least about ₹100.");
            if (a.DailyBudget > 50000) problems.Add("That daily budget is over ₹50,000. Set it in Ads Manager if it's right.");
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var start = a.StartOn == null || a.StartOn < today ? today : a.StartOn.Value;
            if (a.EndOn != null && a.EndOn < start) problems.Add("The end date is before the start.");
            switch (a.Goal)
            {
                case "whatsapp":
                    if (LeadInbox.DisplayPhone(LeadInbox.Wa(_settings, _config)) == null) warnings.Add("No WhatsApp number is set in WhatsApp → Setup. The Page must have WhatsApp linked in Meta for this ad to work.");
                    else passed.Add("Opens a WhatsApp chat with the hospital");
                    break;
                case "form":
                    if (string.IsNullOrWhiteSpace(a.FormId)) problems.Add("Pick the lead form."); else passed.Add($"Uses the lead form {a.FormName}");
                    break;
                case "calls":
                    if (a.Phone == null || !Regex.IsMatch(a.Phone, @"^\+\d{10,15}$")) problems.Add("Add the number to call, with +91.");
                    else passed.Add($"Calls {a.Phone}");
                    break;
                case "web":
                    if (SiteConfig.Load(_settings).SiteUrl == null) problems.Add("No website is set in Website → Setup.");
                    else passed.Add("Opens the website with its tracked code");
                    break;
            }
            var wordingHits = Wording.Where(w => w.Rx.IsMatch(a.Text + " " + a.Headline)).Select(w => w.Why).ToList();
            warnings.AddRange(wordingHits);
            if (wordingHits.Count == 0 && !string.IsNullOrWhiteSpace(a.Text)) passed.Add("Wording: no claims about the reader's health, no promised results");
            passed.Add("Shown by place, age and language only, not by health condition");
            if ((a.Headline ?? "").Length > 40) warnings.Add("The headline is over 40 characters and may be cut short on phones.");
            int? days = a.EndOn == null ? null : a.EndOn.Value.DayNumber - start.DayNumber + 1;
            await Task.CompletedTask;
            return new AdCheck(problems, warnings, passed, days == null ? null : a.DailyBudget * (decimal)days.Value, days);
        }

        private async Task<string?> LocaleAsync(string q, string? want, CancellationToken ct)
        {
            var c = Cfg;
            var r = await _graph.GetAsync(c.ApiVersion, $"search?type=adlocale&q={Uri.EscapeDataString(q)}&limit=20", c.AccessToken, ct);
            if (!r.Ok || r.Doc == null) return null;
            using (r.Doc)
            {
                if (!r.Doc.RootElement.TryGetProperty("data", out var data)) return null;
                var list = data.EnumerateArray().ToList();
                var hit = list.FirstOrDefault(x => want != null && S(x, "name") == want);
                if (hit.ValueKind != JsonValueKind.Object) hit = list.FirstOrDefault(x => (S(x, "name") ?? "").StartsWith(q, StringComparison.OrdinalIgnoreCase));
                return hit.ValueKind == JsonValueKind.Object ? S(hit, "key") : null;
            }
        }

        private async Task<(string? Hash, string? Error)> UploadImageAsync(MetaAd a, CancellationToken ct)
        {
            var c = Cfg;
            var f = await _files.OpenAsync(a.MediaKey!, ct);
            if (f == null) return (null, "The picture is missing. Add it again.");
            byte[] bytes;
            await using (var s = f.Value.Content) { using var ms = new MemoryStream(); await s.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
            var name = a.MediaType == "image/png" ? "ad.png" : "ad.jpg";
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(a.MediaType ?? "image/jpeg");
            form.Add(file, "filename", name);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/{c.ApiVersion}/{Act(c)}/adimages") { Content = form };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.AccessToken);
            try
            {
                using var res = await _http.CreateClient("meta").SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
                if (res.IsSuccessStatusCode && doc.RootElement.TryGetProperty("images", out var imgs))
                    foreach (var p in imgs.EnumerateObject()) if (S(p.Value, "hash") is { } hash) return (hash, null);
                return (null, doc.RootElement.TryGetProperty("error", out var e) ? S(e, "message") : $"Meta said {(int)res.StatusCode}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _log.LogWarning(ex, "Ad image upload failed");
                return (null, "Could not reach Facebook.");
            }
        }

        private async Task DeleteAsync(string id, CancellationToken ct)
        {
            var c = Cfg;
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"https://graph.facebook.com/{c.ApiVersion}/{id}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.AccessToken);
            try { using var _ = await _http.CreateClient("meta").SendAsync(req, ct); } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { /* left paused */ }
        }

        private async Task<(string? Id, string? Error)> CreateAsync(string path, object body, CancellationToken ct)
        {
            var c = Cfg;
            var r = await _graph.PostAsync(c.ApiVersion, path, c.AccessToken, body, ct);
            if (!r.Ok || r.Doc == null) return (null, r.Error);
            using (r.Doc) return (S(r.Doc.RootElement, "id"), null);
        }

        private static string Iso(DateOnly d, bool end) => new DateTimeOffset(d.ToDateTime(end ? new TimeOnly(23, 59) : TimeOnly.MinValue), TimeSpan.FromHours(5.5)).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

        /// <summary>
        /// Sends a draft to Meta as one campaign (with the daily budget), one ad set (places, ages, languages, dates), one
        /// creative and one ad. Everything is made paused; the campaign is switched on at the end only if asked. If a step
        /// fails, the paused campaign made so far is deleted, so nothing half-made is left in the ad account.
        /// </summary>
        public async Task<string?> PublishAsync(MetaAd a, bool start, string by, CancellationToken ct)
        {
            var check = await CheckAsync(a, ct);
            if (check.Problems.Count > 0) return string.Join(" ", check.Problems);
            var claimed = await _db.MetaAds.Where(x => x.Id == a.Id && (x.Status == "draft" || x.Status == "failed"))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "publishing").SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
            if (claimed == 0) return "This ad is already being published.";
            var c = Cfg;
            var act = Act(c);
            string? campaignId = null;
            async Task<string> Fail(string step, string? why)
            {
                if (campaignId != null) await DeleteAsync(campaignId, ct);
                var msg = $"{step}: Meta said {why ?? "no"}";
                await _db.MetaAds.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "failed").SetProperty(x => x.Error, msg).SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
                return msg;
            }

            // The tracked code, so leads and patients from this ad are counted against it.
            TrackedLink? link = null;
            if (a.LinkId != null) link = await _db.TrackedLinks.FirstOrDefaultAsync(l => l.Id == a.LinkId, ct);
            if (link == null)
            {
                var taken = (await _db.TrackedLinks.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet();
                var code = SocialPlatforms.Code(SocialPlatforms.Find("facebook")!, a.Name, a.Text, taken.Contains);
                link = new TrackedLink
                {
                    Code = code, Name = "Ad: " + a.Name, Channel = "facebook", Kind = "ad", CreatedBy = by, OwnerId = a.CreatedBy, Cost = null,
                    PagePath = a.Goal == "web" ? a.PagePath ?? "/" : null, Note = "Made by Social → Ads.",
                };
                _db.TrackedLinks.Add(link);
                a.LinkId = link.Id;
                await _db.SaveChangesAsync(ct);
                // Kept on the ad straight away, so a retry after a failed step uses the same code.
                var linkId = link.Id;
                await _db.MetaAds.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LinkId, linkId), ct);
            }
            var site = SiteConfig.Load(_settings).SiteUrl?.TrimEnd('/');
            var webUrl = site == null ? null : $"{site}{(string.IsNullOrWhiteSpace(a.PagePath) ? "/" : a.PagePath)}?utm_source=facebook&utm_medium=paid&utm_campaign={Uri.EscapeDataString(link.Code)}";

            var (hash, imgErr) = await UploadImageAsync(a, ct);
            if (hash == null) return await Fail("Picture", imgErr);

            var off = Offset(c.Currency);
            var objective = a.Goal switch { "whatsapp" => "OUTCOME_ENGAGEMENT", "form" => "OUTCOME_LEADS", _ => "OUTCOME_TRAFFIC" };
            var (cid, cErr) = await CreateAsync($"{act}/campaigns", new
            {
                name = a.Name, objective, status = "PAUSED", special_ad_categories = Array.Empty<string>(),
                daily_budget = ((long)a.DailyBudget * off).ToString(CultureInfo.InvariantCulture), bid_strategy = "LOWEST_COST_WITHOUT_CAP",
            }, ct);
            if (cid == null) return await Fail("Campaign", cErr);
            campaignId = cid;

            var locales = new List<int>();
            foreach (var l in a.Languages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var key = l switch { "hi" => await LocaleAsync("Hindi", "Hindi", ct), "en" => await LocaleAsync("English", "English (All)", ct), "bn" => await LocaleAsync("Bengali", "Bengali", ct), "ur" => await LocaleAsync("Urdu", "Urdu", ct), _ => null };
                if (int.TryParse(key, out var k)) locales.Add(k);
            }
            var targeting = new Dictionary<string, object>
            {
                ["geo_locations"] = new
                {
                    custom_locations = Places(a).Select(p => new { latitude = p.Lat, longitude = p.Lng, radius = p.Km, distance_unit = "kilometer" }).ToArray(),
                    location_types = new[] { "home", "recent" },
                },
                ["age_min"] = a.AgeMin, ["age_max"] = Math.Min(65, a.AgeMax),
                ["publisher_platforms"] = new[] { "facebook", "instagram" },
                ["targeting_automation"] = new { advantage_audience = 0 },
            };
            if (locales.Count > 0) targeting["locales"] = locales;
            if (a.Goal == "calls") targeting["device_platforms"] = new[] { "mobile" };
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var startOn = a.StartOn == null || a.StartOn <= today ? (DateOnly?)null : a.StartOn;
            var set = new Dictionary<string, object>
            {
                ["name"] = a.Name, ["campaign_id"] = cid, ["billing_event"] = "IMPRESSIONS", ["status"] = "ACTIVE", ["targeting"] = targeting,
                ["promoted_object"] = new { page_id = c.PageId },
                ["optimization_goal"] = a.Goal switch { "whatsapp" => "CONVERSATIONS", "form" => "LEAD_GENERATION", "calls" => "QUALITY_CALL", _ => "LINK_CLICKS" },
                ["destination_type"] = a.Goal switch { "whatsapp" => "WHATSAPP", "form" => "ON_AD", "calls" => "PHONE_CALL", _ => "WEBSITE" },
            };
            if (a.Goal == "web") set.Remove("promoted_object");
            if (startOn != null) set["start_time"] = Iso(startOn.Value, false);
            if (a.EndOn != null) set["end_time"] = Iso(a.EndOn.Value, true);
            var (sid, sErr) = await CreateAsync($"{act}/adsets", set, ct);
            if (sid == null) return await Fail("Who sees it", sErr);

            object cta = a.Goal switch
            {
                "whatsapp" => new { type = "WHATSAPP_MESSAGE", value = new { app_destination = "WHATSAPP" } },
                "form" => new { type = "SIGN_UP", value = new { lead_gen_form_id = a.FormId } },
                "calls" => new { type = "CALL_NOW", value = new { link = "tel:" + a.Phone } },
                _ => new { type = "LEARN_MORE", value = new { link = webUrl } },
            };
            var linkData = new Dictionary<string, object>
            {
                ["image_hash"] = hash, ["message"] = a.Text, ["call_to_action"] = cta,
                ["link"] = a.Goal switch { "whatsapp" => "https://api.whatsapp.com/send", "form" => webUrl ?? "http://fb.me/", "calls" => webUrl ?? "http://fb.me/", _ => webUrl! },
            };
            if (!string.IsNullOrWhiteSpace(a.Headline)) linkData["name"] = a.Headline;
            var story = new Dictionary<string, object> { ["page_id"] = c.PageId!, ["link_data"] = linkData };
            if (!string.IsNullOrWhiteSpace(c.IgId))
            {
                var v = int.TryParse(c.ApiVersion.TrimStart('v').Split('.')[0], out var n) ? n : 21;
                story[v >= 22 ? "instagram_user_id" : "instagram_actor_id"] = c.IgId;
            }
            var (crId, crErr) = await CreateAsync($"{act}/adcreatives", new { name = a.Name, object_story_spec = story }, ct);
            if (crId == null) return await Fail("The ad", crErr);
            var (adId, adErr) = await CreateAsync($"{act}/ads", new { name = a.Name, adset_id = sid, creative = new { creative_id = crId }, status = "ACTIVE" }, ct);
            if (adId == null) return await Fail("The ad", adErr);
            if (start)
            {
                var on = await _graph.PostAsync(c.ApiVersion, cid, c.AccessToken, new { status = "ACTIVE" }, ct);
                on.Doc?.Dispose();
                if (!on.Ok) start = false;
            }

            var fresh = await _db.MetaAds.FirstAsync(x => x.Id == a.Id, ct);
            fresh.Status = "published"; fresh.Error = null; fresh.CampaignId = cid; fresh.AdSetId = sid; fresh.CreativeId = crId; fresh.AdId = adId;
            fresh.PublishedAt = DateTime.UtcNow; fresh.PublishedBy = by; fresh.UpdatedAt = DateTime.UtcNow; fresh.LinkId = link.Id;
            link.MediaId = adId; link.PublishedOn = DateOnly.FromDateTime(IstClock.NowIst); link.UpdatedAt = DateTime.UtcNow;
            Log(cid, a.Name, "publish", start ? "Published from NexMarket and switched on (Meta reviews it first)" : "Published from NexMarket, paused", by);
            await _db.SaveChangesAsync(ct);
            return null;
        }

        // ───────────────────────────── Automatic rules ─────────────────────────────

        public static object RuleView(MetaAdRule r) => new
        {
            r.Id, r.Kind, r.IsOn, r.CampaignId, r.CampaignName, r.MinSpend, r.CostPerPatient, r.WindowDays, r.RaisePercent, r.RaiseCap,
            r.LastRunAt, r.LastAction, r.LastActionAt, text = RuleText(r),
        };

        public static string RuleText(MetaAdRule r)
        {
            static string M(int v) => "₹" + v.ToString("#,##0", new CultureInfo("en-IN"));
            var scope = r.CampaignName != null ? $"\"{r.CampaignName}\"" : "a campaign";
            var win = r.WindowDays == 1 ? "yesterday" : $"the last {r.WindowDays} days";
            return r.Kind switch
            {
                "pause" => $"Pause {scope} when in {win} it has spent over {M(r.MinSpend)} and costs more than {M(r.CostPerPatient)} per patient.",
                "raise" => $"Raise the daily budget of {scope} by {r.RaisePercent}% (up to {M(r.RaiseCap)} a day) when {win} cost under {M(r.CostPerPatient)} per patient, with at least 2 patients.",
                _ => $"Tell me when {scope} has spent {M(r.MinSpend)} in {win} with no leads in the CRM.",
            };
        }

        /// <summary>Runs every rule that is on against running campaigns. Returns what it did.</summary>
        public async Task<List<string>> RunRulesAsync(CancellationToken ct)
        {
            var done = new List<string>();
            if (NotReady() != null) return done;
            var rules = await _db.MetaAdRules.Where(r => r.IsOn).ToListAsync(ct);
            if (rules.Count == 0) return done;
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var byWindow = new Dictionary<int, List<AdCampaignRow>>();
            foreach (var rule in rules)
            {
                if (!byWindow.TryGetValue(rule.WindowDays, out var rows))
                {
                    // Whole days only: the window ends yesterday, so today's half-day doesn't skew it.
                    (rows, _) = await CampaignsAsync(today.AddDays(-rule.WindowDays), today.AddDays(-1), ct);
                    byWindow[rule.WindowDays] = rows;
                }
                var acted = new List<string>();
                foreach (var row in rows.Where(r => r.Status == "ACTIVE" && !r.Ended && (rule.CampaignId == null || r.Id == rule.CampaignId)))
                {
                    var perPatient = row.Arrived > 0 ? row.Spend / row.Arrived : (decimal?)null;
                    switch (rule.Kind)
                    {
                        case "pause" when row.Spend >= rule.MinSpend && (perPatient == null || perPatient > rule.CostPerPatient):
                        {
                            var why = $"{Money(row.Spend)} spent for {row.Arrived} patient{(row.Arrived == 1 ? "" : "s")}";
                            if (await SetStatusAsync(row.Id, false, "rule", ct, rule.Id, why) == null) { acted.Add($"Paused \"{row.Name}\" ({why})"); row.Status = "PAUSED"; }
                            break;
                        }
                        case "raise" when row.Arrived >= 2 && perPatient < rule.CostPerPatient && row.BudgetLevel != null && row.DailyBudget < rule.RaiseCap:
                        {
                            var since = DateTime.UtcNow.AddDays(-3);
                            if (await _db.MetaAdChanges.AnyAsync(x => x.CampaignId == row.Id && x.RuleId == rule.Id && x.At >= since, ct)) break;
                            var next = Math.Min(rule.RaiseCap, Math.Ceiling(row.DailyBudget!.Value * (100 + rule.RaisePercent) / 100m));
                            var why = $"{Money(perPatient!.Value)} per patient";
                            if ((await SetBudgetAsync(row.Id, next, "rule", ct, rule.Id, why)).Error == null) acted.Add($"Raised \"{row.Name}\" to {Money(next)} a day ({why})");
                            break;
                        }
                        case "alert" when row.Spend >= rule.MinSpend && row.CrmLeads == 0:
                        {
                            var since = DateTime.UtcNow.AddDays(-7);
                            if (await _db.MetaAdChanges.AnyAsync(x => x.CampaignId == row.Id && x.RuleId == rule.Id && x.At >= since, ct)) break;
                            Log(row.Id, row.Name, "alert", $"{Money(row.Spend)} spent with no leads in the CRM", "rule", rule.Id);
                            acted.Add($"\"{row.Name}\" spent {Money(row.Spend)} with no leads in the CRM");
                            break;
                        }
                    }
                }
                rule.LastRunAt = DateTime.UtcNow;
                if (acted.Count > 0)
                {
                    rule.LastAction = string.Join("; ", acted);
                    rule.LastActionAt = DateTime.UtcNow;
                    _notifier.Notify(new NotifyJob
                    {
                        To = new List<string> { rule.CreatedBy }, Kind = "ads", Title = rule.Kind == "alert" ? "Ad spending with no leads" : "An ad rule changed a campaign",
                        Body = string.Join("\n", acted), Link = "/admin/social?tab=ads", RefId = "adrule-" + rule.Id,
                    });
                    done.AddRange(acted);
                }
                await _db.SaveChangesAsync(ct);
            }
            return done;
        }
    }

    /// <summary>Runs the automatic ad rules once each morning after 7:00 India time.</summary>
    public class MetaAdsWorker : BackgroundService
    {
        public const string RanKey = "metaads.rulesRunOn";
        private readonly IServiceScopeFactory _scopes;
        private readonly OrgDirectory _orgs;
        private readonly ILogger<MetaAdsWorker> _log;
        public MetaAdsWorker(IServiceScopeFactory scopes, OrgDirectory orgs, ILogger<MetaAdsWorker> log) { _scopes = scopes; _orgs = orgs; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(75), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var now = IstClock.NowIst;
                    if (now.Hour >= 7)
                    {
                        var today = now.ToString("yyyy-MM-dd");
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var settings = sp.GetRequiredService<IAppSettings>();
                            if (settings.Get(RanKey) == today) return;
                            var db = sp.GetRequiredService<IMarketingDbContext>();
                            if (!await db.MetaAdRules.AnyAsync(r => r.IsOn, stoppingToken)) return;
                            await settings.SetAsync(new Dictionary<string, string?> { [RanKey] = today }, Array.Empty<string>(), "rules", stoppingToken);
                            await sp.GetRequiredService<MetaAdsService>().RunRulesAsync(stoppingToken);
                        });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Ad rules run failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
