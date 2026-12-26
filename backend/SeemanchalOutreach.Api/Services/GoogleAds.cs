using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One Google Ads campaign in the list: Google's spend and clicks beside the CRM's leads and patients.</summary>
    public sealed class GAdsRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Status { get; set; } = "PAUSED";          // ENABLED | PAUSED
        public string? Primary { get; set; }                     // Google's primary status: ELIGIBLE, PAUSED, PENDING, LIMITED, NOT_ELIGIBLE, ENDED…
        public List<string> Reasons { get; set; } = new();
        public string State { get; set; } = "off";               // on | off | ended
        public string Channel { get; set; } = "SEARCH";
        public string? Start { get; set; }
        public string? End { get; set; }
        public decimal? DailyBudget { get; set; }
        public bool SharedBudget { get; set; }
        public decimal Spend { get; set; }
        public long Clicks { get; set; }
        public long Impressions { get; set; }
        public long Calls { get; set; }
        public int Leads { get; set; }
        public int ByWhatsApp { get; set; }
        public int ByForm { get; set; }
        public int ByLeadForm { get; set; }
        public int Came { get; set; }
        public int Admitted { get; set; }
        public decimal? CostPerLead { get; set; }
        public decimal? CostPerPatient { get; set; }
        public Guid? DraftId { get; set; }
    }

    /// <summary>What the checks found in a campaign draft before it can go to Dr Noori or to Google.</summary>
    public sealed record GAdsCheck(List<string> Problems, List<string> Warnings, List<string> Passed, int MaxSpend, int Days);

    /// <summary>
    /// Google Ads run from NexMarket: the campaigns with what each brought (leads, patients, cost per patient), switching them on
    /// or off, daily budgets, blocking wasted searches, and Search campaigns made here, checked, approved by the doctor and only
    /// then sent to Google. Every change is logged under the person's name. Payment stays in Google Ads' own billing.
    /// </summary>
    public class GoogleAdsService
    {
        public const int MaxDaily = 100_000;
        public const int MinDaily = 100;
        private static readonly CultureInfo In = new("en-IN");
        private readonly IAppSettings _settings;
        private readonly GoogleApi _api;
        private readonly IMarketingDbContext _db;

        public GoogleAdsService(IAppSettings settings, GoogleApi api, IMarketingDbContext db) { _settings = settings; _api = api; _db = db; }

        public GoogleConfig Cfg => GoogleConfig.Load(_settings);
        public string Currency => Cfg.AdsCurrency ?? "INR";
        public static string Money(decimal v) => "₹" + Math.Round(v, 0).ToString("N0", In);

        public string? NotReady()
        {
            var c = Cfg;
            if (!c.Connected) return "Connect Google in Google → Setup first.";
            if (string.IsNullOrWhiteSpace(c.AdsCustomer)) return "Pick the Google Ads account in Google → Setup.";
            return null;
        }

        private static string Acct(GoogleConfig c) => GoogleConversions.AccountId(c.AdsCustomer) ?? "";
        private static string Base(GoogleConfig c) => $"https://googleads.googleapis.com/{c.AdsVersion}/customers/{Acct(c)}";
        private static string Gaql(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");
        private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public static bool IsId(string? s) => s != null && Regex.IsMatch(s, @"^\d{5,20}$");

        // ─────────────────────────── Google Ads API ───────────────────────────

        public async Task<(List<JsonElement> Rows, string? Error)> SearchAsync(string query, CancellationToken ct, int maxPages = 10)
        {
            var c = Cfg;
            var rows = new List<JsonElement>();
            string? token = null;
            for (int p = 0; p < maxPages; p++)
            {
                var r = await _api.PostAsync(c, $"{Base(c)}/googleAds:search", token == null ? new { query } : new { query, pageToken = token }, ct, GoogleSyncService.AdsHeaders(c));
                if (!r.Ok || r.Doc == null) return (rows, Friendly(r.Error, r.Status));
                using (r.Doc)
                {
                    var root = r.Doc.RootElement;
                    if (root.TryGetProperty("results", out var res)) rows.AddRange(res.EnumerateArray().Select(x => x.Clone()));
                    token = GoogleApi.Str(root, "nextPageToken");
                }
                if (string.IsNullOrEmpty(token)) break;
            }
            return (rows, null);
        }

        /// <summary>POSTs to a Google Ads endpoint under the customer (e.g. "campaigns:mutate"). Returns the reply or Google's reason.</summary>
        private async Task<(JsonElement? Reply, string? Error)> PostAsync(string path, object body, CancellationToken ct)
        {
            var c = Cfg;
            var r = await _api.PostAsync(c, $"{Base(c)}/{path}", body, ct, GoogleSyncService.AdsHeaders(c));
            if (!r.Ok || r.Doc == null) { r.Doc?.Dispose(); return (null, Friendly(r.Error, r.Status)); }
            using (r.Doc) return (r.Doc.RootElement.Clone(), null);
        }

        /// <summary>Google's error in words the desk understands, for the common cases.</summary>
        public static string Friendly(string? error, int status)
        {
            var e = error ?? $"Google Ads answered {status}.";
            if (e.Contains("not yet enabled", StringComparison.OrdinalIgnoreCase) || e.Contains("CUSTOMER_NOT_ENABLED", StringComparison.Ordinal))
                return "The Google Ads account isn't switched on yet: add a payment method in Google Ads → Billing.";
            if (e.Contains("PERMISSION_DENIED", StringComparison.Ordinal) && e.Contains("developer", StringComparison.OrdinalIgnoreCase))
                return "The Google Cloud project hasn't got Google Ads API access yet (Google Cloud → Google Ads API → request access).";
            return e;
        }

        private static JsonElement? Get(JsonElement e, params string[] path)
        {
            foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
            return e;
        }
        private static string? S(JsonElement e, params string[] path) => Get(e, path) is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;
        private static long L(JsonElement e, params string[] path) => long.TryParse(S(e, path), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : (long)GoogleApi.Num(S(e, path));
        private static decimal Micros(JsonElement e, params string[] path) => L(e, path) / 1_000_000m;
        private static bool B(JsonElement e, params string[] path) => Get(e, path) is { ValueKind: JsonValueKind.True };

        // ─────────────────────────── Leads from Google ads ───────────────────────────

        public sealed record CrmHit(Guid LeadId, string CampaignId, string Channel, string? Keyword, DateTime At);

        /// <summary>
        /// Leads tied to a Google Ads campaign: website forms (utm_campaign = the campaign ID), WhatsApp chats that carried a click
        /// code (GA-…) and Google lead forms. Each lead counts once per campaign, at its first touch.
        /// </summary>
        public async Task<List<CrmHit>> HitsAsync(DateTime fromUtc, DateTime toUtc, string? campaignId, CancellationToken ct)
        {
            var q = _db.LeadTouches.AsNoTracking().Where(t => t.Kind == "ad" && t.AdId == null && t.Ref != null && t.At >= fromUtc && t.At < toUtc);
            if (campaignId != null) q = q.Where(t => t.Ref == campaignId);
            var touches = await q.Select(t => new { t.LeadId, t.Ref, t.Channel, t.Detail, t.At }).ToListAsync(ct);
            return touches.Where(t => IsId(t.Ref))
                .Select(t => new CrmHit(t.LeadId, t.Ref!, t.Channel, t.Detail is null or "gclid" ? null : t.Detail, t.At))
                .GroupBy(h => (h.CampaignId, h.LeadId)).Select(g => g.OrderBy(h => h.At).First()).ToList();
        }

        private static bool Came(string? s) => s is "arrived" or "admitted";

        // ─────────────────────────── Campaign list ───────────────────────────

        private static string StateOf(string? status, string? primary, string? end)
        {
            if (primary == "ENDED") return "ended";
            if (end != null && DateTime.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.None, out var e) && e < IstClock.NowIst) return "ended";
            return status == "ENABLED" ? "on" : "off";
        }

        public async Task<(List<GAdsRow> Rows, string? Error)> CampaignsAsync(DateOnly from, DateOnly to, CancellationToken ct)
        {
            if (NotReady() is { } nr) return (new(), nr);
            var (camps, err) = await SearchAsync(
                "SELECT campaign.id, campaign.name, campaign.status, campaign.primary_status, campaign.primary_status_reasons, campaign.advertising_channel_type, " +
                "campaign.start_date_time, campaign.end_date_time, campaign_budget.amount_micros, campaign_budget.explicitly_shared " +
                "FROM campaign WHERE campaign.status != 'REMOVED' ORDER BY campaign.id DESC LIMIT 200", ct);
            if (err != null) return (new(), err);
            var (stats, statErr) = await SearchAsync(
                "SELECT campaign.id, metrics.cost_micros, metrics.clicks, metrics.impressions, metrics.phone_calls FROM campaign " +
                $"WHERE segments.date BETWEEN '{D(from)}' AND '{D(to)}' AND campaign.status != 'REMOVED'", ct);
            var st = stats.GroupBy(x => S(x, "campaign", "id") ?? "").ToDictionary(g => g.Key, g => g.ToList());

            var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var toUtc = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var hits = await HitsAsync(fromUtc, toUtc, null, ct);
            var ids = hits.Select(h => h.LeadId).Distinct().ToList();
            var status = ids.Count == 0 ? new() : await _db.Leads.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Status, ct);
            var drafts = await _db.GoogleAdDrafts.AsNoTracking().Where(d => d.CampaignId != null).Select(d => new { d.Id, d.CampaignId }).ToListAsync(ct);

            var rows = new List<GAdsRow>();
            foreach (var x in camps)
            {
                var id = S(x, "campaign", "id") ?? "";
                var row = new GAdsRow
                {
                    Id = id, Name = S(x, "campaign", "name") ?? id, Status = S(x, "campaign", "status") == "ENABLED" ? "ENABLED" : "PAUSED",
                    Primary = S(x, "campaign", "primaryStatus"), Channel = S(x, "campaign", "advertisingChannelType") ?? "SEARCH",
                    Reasons = Get(x, "campaign", "primaryStatusReasons") is { ValueKind: JsonValueKind.Array } rs ? rs.EnumerateArray().Select(r => r.GetString() ?? "").Where(r => r.Length > 0).ToList() : new(),
                    Start = S(x, "campaign", "startDateTime"), End = S(x, "campaign", "endDateTime"),
                    DailyBudget = Get(x, "campaignBudget", "amountMicros") != null ? Micros(x, "campaignBudget", "amountMicros") : null,
                    SharedBudget = B(x, "campaignBudget", "explicitlyShared"),
                    DraftId = drafts.FirstOrDefault(d => d.CampaignId == id)?.Id,
                };
                row.State = StateOf(S(x, "campaign", "status"), row.Primary, row.End);
                if (st.TryGetValue(id, out var ms))
                    foreach (var m in ms)
                    {
                        row.Spend += Micros(m, "metrics", "costMicros"); row.Clicks += L(m, "metrics", "clicks");
                        row.Impressions += L(m, "metrics", "impressions"); row.Calls += L(m, "metrics", "phoneCalls");
                    }
                Fill(row, hits.Where(h => h.CampaignId == id).ToList(), status);
                rows.Add(row);
            }
            return (rows, statErr);
        }

        private static void Fill(GAdsRow row, List<CrmHit> hits, Dictionary<Guid, string> status)
        {
            row.Leads = hits.Count;
            row.ByWhatsApp = hits.Count(h => h.Channel == "whatsapp");
            row.ByForm = hits.Count(h => h.Channel == "web");
            row.ByLeadForm = hits.Count(h => h.Channel == "form");
            row.Came = hits.Count(h => Came(status.GetValueOrDefault(h.LeadId)));
            row.Admitted = hits.Count(h => status.GetValueOrDefault(h.LeadId) == "admitted");
            row.CostPerLead = row.Leads > 0 && row.Spend > 0 ? Math.Round(row.Spend / row.Leads, 0) : null;
            row.CostPerPatient = row.Came > 0 && row.Spend > 0 ? Math.Round(row.Spend / row.Came, 0) : null;
        }

        // ─────────────────────────── One campaign ───────────────────────────

        public async Task<object?> CampaignAsync(string id, int days, CancellationToken ct)
        {
            if (!IsId(id) || NotReady() != null) return null;
            var (head, err) = await SearchAsync(
                "SELECT campaign.id, campaign.name, campaign.status, campaign.primary_status, campaign.primary_status_reasons, campaign.advertising_channel_type, " +
                "campaign.start_date_time, campaign.end_date_time, campaign_budget.amount_micros, campaign_budget.explicitly_shared, campaign.final_url_suffix " +
                $"FROM campaign WHERE campaign.id = {id}", ct);
            if (err != null || head.Count == 0) return null;
            var h = head[0];
            var to = DateOnly.FromDateTime(IstClock.NowIst);
            var from = to.AddDays(-(days - 1));
            var range = $"segments.date BETWEEN '{D(from)}' AND '{D(to)}'";

            var (daily, _) = await SearchAsync($"SELECT segments.date, metrics.cost_micros, metrics.clicks, metrics.impressions, metrics.phone_calls FROM campaign WHERE campaign.id = {id} AND {range}", ct);
            var (kws, _) = await SearchAsync(
                "SELECT ad_group.id, ad_group_criterion.criterion_id, ad_group_criterion.keyword.text, ad_group_criterion.keyword.match_type, ad_group_criterion.status, " +
                $"metrics.clicks, metrics.cost_micros, metrics.impressions FROM keyword_view WHERE campaign.id = {id} AND {range}", ct);
            var (allKw, _) = await SearchAsync(
                "SELECT ad_group.id, ad_group_criterion.criterion_id, ad_group_criterion.keyword.text, ad_group_criterion.keyword.match_type, ad_group_criterion.status " +
                $"FROM ad_group_criterion WHERE campaign.id = {id} AND ad_group_criterion.type = 'KEYWORD' AND ad_group_criterion.negative = FALSE AND ad_group_criterion.status != 'REMOVED'", ct);
            var (terms, _) = await SearchAsync(
                "SELECT search_term_view.search_term, search_term_view.status, metrics.clicks, metrics.cost_micros, metrics.impressions " +
                $"FROM search_term_view WHERE campaign.id = {id} AND {range} ORDER BY metrics.cost_micros DESC LIMIT 60", ct);
            var (negs, _) = await SearchAsync(
                $"SELECT campaign_criterion.keyword.text FROM campaign_criterion WHERE campaign.id = {id} AND campaign_criterion.negative = TRUE AND campaign_criterion.type = 'KEYWORD'", ct);

            var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc) - IstClock.Offset;
            var hits = await HitsAsync(fromUtc, DateTime.UtcNow.AddMinutes(1), id, ct);
            var leadIds = hits.Select(x => x.LeadId).ToList();
            var leads = leadIds.Count == 0 ? new() : await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id))
                .Select(l => new { l.Id, l.Name, l.Status, l.CreatedAt, l.Gclid, l.AdsArrivedSentAt, l.AdsAdmittedSentAt, l.AdsUploadError }).ToListAsync(ct);
            var status = leads.ToDictionary(l => l.Id, l => l.Status);

            var row = new GAdsRow
            {
                Id = id, Name = S(h, "campaign", "name") ?? id, Status = S(h, "campaign", "status") == "ENABLED" ? "ENABLED" : "PAUSED",
                Primary = S(h, "campaign", "primaryStatus"), Channel = S(h, "campaign", "advertisingChannelType") ?? "SEARCH",
                Reasons = Get(h, "campaign", "primaryStatusReasons") is { ValueKind: JsonValueKind.Array } rs ? rs.EnumerateArray().Select(r => r.GetString() ?? "").Where(r => r.Length > 0).ToList() : new(),
                Start = S(h, "campaign", "startDateTime"), End = S(h, "campaign", "endDateTime"),
                DailyBudget = Get(h, "campaignBudget", "amountMicros") != null ? Micros(h, "campaignBudget", "amountMicros") : null,
                SharedBudget = B(h, "campaignBudget", "explicitlyShared"),
            };
            row.State = StateOf(S(h, "campaign", "status"), row.Primary, row.End);
            foreach (var d in daily) { row.Spend += Micros(d, "metrics", "costMicros"); row.Clicks += L(d, "metrics", "clicks"); row.Impressions += L(d, "metrics", "impressions"); row.Calls += L(d, "metrics", "phoneCalls"); }
            Fill(row, hits, status);
            var draft = await _db.GoogleAdDrafts.AsNoTracking().Where(d => d.CampaignId == id).Select(d => new { d.Id, d.PagePath, d.Languages, d.PlacesJson, d.ApprovedByName, d.ApprovedAt }).FirstOrDefaultAsync(ct);
            row.DraftId = draft?.Id;

            var dayRows = Enumerable.Range(0, days).Select(i =>
            {
                var d = from.AddDays(i);
                var key = D(d);
                var m = daily.Where(x => S(x, "segments", "date") == key).ToList();
                var dayHits = hits.Where(x => DateOnly.FromDateTime(x.At + IstClock.Offset) == d).ToList();
                return new
                {
                    date = key, spend = m.Sum(x => Micros(x, "metrics", "costMicros")), clicks = m.Sum(x => L(x, "metrics", "clicks")), calls = m.Sum(x => L(x, "metrics", "phoneCalls")),
                    leads = dayHits.Count, came = dayHits.Count(x => Came(status.GetValueOrDefault(x.LeadId))),
                };
            }).ToList();

            var kwStats = kws.GroupBy(k => S(k, "adGroupCriterion", "criterionId") ?? "").ToDictionary(g => g.Key, g => g.ToList());
            var keywords = allKw.Select(k =>
            {
                var cid = S(k, "adGroupCriterion", "criterionId") ?? "";
                var text = S(k, "adGroupCriterion", "keyword", "text") ?? "";
                var m = kwStats.GetValueOrDefault(cid) ?? new();
                var kh = hits.Where(x => x.Keyword != null && string.Equals(x.Keyword, text, StringComparison.OrdinalIgnoreCase)).ToList();
                return new
                {
                    id = cid, adGroup = S(k, "adGroup", "id"), text, match = S(k, "adGroupCriterion", "keyword", "matchType"), status = S(k, "adGroupCriterion", "status"),
                    clicks = m.Sum(x => L(x, "metrics", "clicks")), spend = m.Sum(x => Micros(x, "metrics", "costMicros")),
                    leads = kh.Count, came = kh.Count(x => Came(status.GetValueOrDefault(x.LeadId))),
                };
            }).OrderByDescending(k => k.spend).ThenBy(k => k.text).ToList();
            var keywordSet = keywords.Select(k => k.text.ToLowerInvariant()).ToHashSet();
            var negSet = negs.Select(n => (S(n, "campaignCriterion", "keyword", "text") ?? "").ToLowerInvariant()).Where(n => n.Length > 0).ToHashSet();
            var searches = terms.GroupBy(t => (S(t, "searchTermView", "searchTerm") ?? "").Trim().ToLowerInvariant()).Where(g => g.Key.Length > 0).Select(g => new
            {
                text = g.Key, clicks = g.Sum(x => L(x, "metrics", "clicks")), spend = g.Sum(x => Micros(x, "metrics", "costMicros")),
                isKeyword = keywordSet.Contains(g.Key), blocked = negSet.Contains(g.Key),
            }).OrderByDescending(t => t.spend).Take(40).ToList();

            var changes = await _db.GoogleAdChanges.AsNoTracking().Where(c => c.CampaignId == id).OrderByDescending(c => c.At).Take(30).ToListAsync(ct);
            var leadRows = hits.OrderByDescending(x => x.At).Select(x =>
            {
                var l = leads.FirstOrDefault(y => y.Id == x.LeadId);
                return new
                {
                    id = x.LeadId, name = l?.Name, at = x.At, channel = x.Channel, keyword = x.Keyword, status = l?.Status,
                    toldGoogle = l == null ? null : l.AdsAdmittedSentAt != null ? "admitted" : l.AdsArrivedSentAt != null ? "arrived" : l.AdsUploadError != null ? "error" : l.Gclid == null ? "noclick" : null,
                    googleError = l?.AdsUploadError,
                };
            }).ToList();
            return new
            {
                campaign = row, currency = Currency, days = dayRows, keywords, searches, blocked = negSet.OrderBy(x => x).ToList(),
                leads = leadRows, changes = changes.Select(c => new { c.Kind, c.Text, c.By, c.ByName, c.At }),
                page = draft?.PagePath, approvedBy = draft?.ApprovedByName, approvedAt = draft?.ApprovedAt,
                adsUrl = $"https://ads.google.com/aw/campaigns?campaignId={id}&__c={Acct(Cfg)}",
            };
        }

        // ─────────────────────────── Changes on Google ───────────────────────────

        private async Task LogAsync(string campaignId, string? name, string kind, string text, string by, string? byName, CancellationToken ct)
        {
            _db.GoogleAdChanges.Add(new GoogleAdChange { CampaignId = campaignId, CampaignName = name, Kind = kind, Text = text, By = by, ByName = byName, At = DateTime.UtcNow });
            await _db.SaveChangesAsync(ct);
        }

        private async Task<(string? Name, string? BudgetResource, decimal? Daily, bool Shared, string? Error)> HeadAsync(string id, CancellationToken ct)
        {
            if (!IsId(id)) return (null, null, null, false, "That isn't a Google Ads campaign.");
            var (rows, err) = await SearchAsync($"SELECT campaign.name, campaign.campaign_budget, campaign_budget.amount_micros, campaign_budget.explicitly_shared FROM campaign WHERE campaign.id = {id}", ct);
            if (err != null) return (null, null, null, false, err);
            if (rows.Count == 0) return (null, null, null, false, "Google didn't find that campaign in the connected Ads account.");
            var r = rows[0];
            return (S(r, "campaign", "name"), S(r, "campaign", "campaignBudget"), Get(r, "campaignBudget", "amountMicros") != null ? Micros(r, "campaignBudget", "amountMicros") : null, B(r, "campaignBudget", "explicitlyShared"), null);
        }

        public async Task<string?> SetStatusAsync(string id, bool on, string by, string? byName, CancellationToken ct)
        {
            if (NotReady() is { } nr) return nr;
            var (name, _, daily, _, err) = await HeadAsync(id, ct);
            if (err != null) return err;
            var (_, e) = await PostAsync("campaigns:mutate", new
            {
                operations = new[] { new { update = new { resourceName = $"customers/{Acct(Cfg)}/campaigns/{id}", status = on ? "ENABLED" : "PAUSED" }, updateMask = "status" } },
            }, ct);
            if (e != null) return e;
            await LogAsync(id, name, "status", on ? $"Switched on{(daily != null ? $" (up to {Money(daily.Value)} a day)" : "")}" : "Paused", by, byName, ct);
            return null;
        }

        public async Task<(string? Error, decimal? Old, bool NeedsConfirm, string? Name)> SetBudgetAsync(string id, decimal daily, bool confirmed, string by, string? byName, CancellationToken ct)
        {
            if (NotReady() is { } nr) return (nr, null, false, null);
            if (daily < MinDaily) return ($"Use a daily budget of at least {Money(MinDaily)}.", null, false, null);
            if (daily > MaxDaily) return ($"That's over {Money(MaxDaily)} a day. Set it in Google Ads if it's right.", null, false, null);
            var (name, budget, old, shared, err) = await HeadAsync(id, ct);
            if (err != null) return (err, null, false, null);
            if (budget == null) return ("This campaign has no budget NexMarket can change.", old, false, name);
            if (shared) return ("This budget is shared with other campaigns, so change it in Google Ads.", old, false, name);
            if (!confirmed && old != null && daily > old.Value * 1.5m) return ($"That raises the budget from {Money(old.Value)} to {Money(daily)} a day. Save it anyway?", old, true, name);
            var (_, e) = await PostAsync("campaignBudgets:mutate", new
            {
                operations = new[] { new { update = new { resourceName = budget, amountMicros = ((long)Math.Round(daily, 0) * 1_000_000).ToString(CultureInfo.InvariantCulture) }, updateMask = "amount_micros" } },
            }, ct);
            if (e != null) return (e, old, false, name);
            await LogAsync(id, name, "budget", $"Daily budget {(old != null ? Money(old.Value) + " → " : "")}{Money(daily)}", by, byName, ct);
            return (null, old, false, name);
        }

        public static string? CleanTerm(string? s)
        {
            var t = Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"\s+", " ");
            t = Regex.Replace(t, @"[^\p{L}\p{M}\p{N} ]", "");
            return t.Length is < 2 or > 80 ? null : t;
        }

        /// <summary>Stops the campaign showing for a search (a phrase-match negative keyword on the campaign).</summary>
        public async Task<string?> BlockAsync(string id, string text, string by, string? byName, CancellationToken ct)
        {
            if (NotReady() is { } nr) return nr;
            var term = CleanTerm(text);
            if (term == null) return "Type the words to block (2 to 80 letters).";
            var (name, _, _, _, err) = await HeadAsync(id, ct);
            if (err != null) return err;
            var (_, e) = await PostAsync("campaignCriteria:mutate", new
            {
                operations = new[] { new { create = new { campaign = $"customers/{Acct(Cfg)}/campaigns/{id}", negative = true, keyword = new { text = term, matchType = "PHRASE" } } } },
            }, ct);
            if (e != null) return e;
            await LogAsync(id, name, "negative", $"Blocked \"{term}\"", by, byName, ct);
            return null;
        }

        /// <summary>Adds a search as a keyword (phrase match) to the campaign's first running ad group.</summary>
        public async Task<string?> AddKeywordAsync(string id, string text, string by, string? byName, CancellationToken ct)
        {
            if (NotReady() is { } nr) return nr;
            var term = CleanTerm(text);
            if (term == null) return "Type the keyword (2 to 80 letters).";
            var (name, _, _, _, err) = await HeadAsync(id, ct);
            if (err != null) return err;
            var (groups, gErr) = await SearchAsync($"SELECT ad_group.resource_name, ad_group.status FROM ad_group WHERE campaign.id = {id} AND ad_group.status != 'REMOVED' ORDER BY ad_group.status, ad_group.id LIMIT 5", ct);
            if (gErr != null) return gErr;
            var group = groups.Select(g => S(g, "adGroup", "resourceName")).FirstOrDefault();
            if (group == null) return "This campaign has no ad group to add a keyword to.";
            var (_, e) = await PostAsync("adGroupCriteria:mutate", new
            {
                operations = new[] { new { create = new { adGroup = group, status = "ENABLED", keyword = new { text = term, matchType = "PHRASE" } } } },
            }, ct);
            if (e != null) return e;
            await LogAsync(id, name, "keyword", $"Added keyword \"{term}\"", by, byName, ct);
            return null;
        }

        // ─────────────────────────── Drafts: checks and publishing ───────────────────────────

        public sealed class Place { public string Name { get; set; } = ""; public double Lat { get; set; } public double Lng { get; set; } public int Km { get; set; } = 20; }
        public sealed class Keyword { public string Text { get; set; } = ""; public long? Searches { get; set; } public decimal? Low { get; set; } public decimal? High { get; set; } }

        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        public static List<Place> Places(GoogleAdDraft d) { try { return JsonSerializer.Deserialize<List<Place>>(d.PlacesJson, Web) ?? new(); } catch (JsonException) { return new(); } }
        public static List<Keyword> Keywords(GoogleAdDraft d) { try { return JsonSerializer.Deserialize<List<Keyword>>(d.KeywordsJson, Web) ?? new(); } catch (JsonException) { return new(); } }
        public static List<string> Lines(string json) { try { return JsonSerializer.Deserialize<List<string>>(json, Web)?.Select(x => x ?? "").ToList() ?? new(); } catch (JsonException) { return new(); } }
        public static List<string> NegativesOf(GoogleAdDraft d) => d.Negatives.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(CleanTerm).Where(x => x != null).Select(x => x!).Distinct().ToList();

        /// <summary>Google's language IDs for the languages ads can target here.</summary>
        public static readonly Dictionary<string, (string Id, string Label)> LanguageIds = new()
        {
            ["hi"] = ("1023", "Hindi"), ["en"] = ("1000", "English"), ["bn"] = ("1056", "Bengali"), ["ur"] = ("1041", "Urdu"),
        };

        /// <summary>
        /// Words a doctor's advertising may not use in India (NMC): calling oneself the best or number one, promising a cure or a
        /// result, fees and discounts, and patients' stories. Each with what to write instead.
        /// </summary>
        private static readonly (Regex Rx, string Why)[] Banned =
        {
            (new(@"\b(best|top|no\.?\s*1|number\s*one|#\s*1|leading|famous|expert(s)?|renowned|finest|most\s+trusted)\b", RegexOptions.IgnoreCase), "doctors may not call themselves the best, top or leading (NMC). Say what they are: \"MCh Urologist\"."),
            (new(@"(सबसे\s*अच्छ|बेस्ट|नंबर\s*1|नंबर\s*वन|सर्वश्रेष्ठ)", RegexOptions.IgnoreCase), "doctors may not call themselves the best (NMC)."),
            (new(@"\b(guarantee(d)?|100\s*%|cure(d|s)?|permanent(ly)?|painless|no\s+side\s+effects?|safe(st)?|success\s+rate|without\s+(operation|surgery))\b", RegexOptions.IgnoreCase), "ads may not promise a cure or a result (NMC and Google's healthcare policy)."),
            (new(@"(गारंटी|पक्का\s*इलाज|जड़\s*से|बिना\s*ऑपरेशन)", RegexOptions.IgnoreCase), "ads may not promise a cure or a result."),
            (new(@"(₹|\brs\.?\s*\d|\brupees?\b|\bfees?\b|\bfree\b|\bdiscount\b|\boffer\b|\bcheap(est)?\b|\blow\s+cost\b|मुफ्त|फ्री|छूट|फीस)", RegexOptions.IgnoreCase), "no fees, prices, discounts or \"free\" in the ad (NMC)."),
            (new(@"\b(testimonial|patient\s+review|happy\s+patients?|cured\s+patients?)\b", RegexOptions.IgnoreCase), "no patient stories or reviews in ads (NMC)."),
        };

        public static string? BannedWhy(string text)
        {
            foreach (var (rx, why) in Banned) { var m = rx.Match(text); if (m.Success) return $"\"{m.Value.Trim()}\" can't be used: {why}"; }
            return null;
        }

        /// <summary>Google counts these scripts' letters as two each toward the 30/90 limits; others count once.</summary>
        public static int GLen(string s) => s.EnumerateRunes().Sum(r => r.Value >= 0x1100 && (r.Value <= 0x115F || (r.Value >= 0x2E80 && r.Value <= 0xA4CF) || (r.Value >= 0xAC00 && r.Value <= 0xD7A3) || (r.Value >= 0xF900 && r.Value <= 0xFAFF) || (r.Value >= 0xFF00 && r.Value <= 0xFF60)) ? 2 : 1);

        public GAdsCheck Check(GoogleAdDraft d)
        {
            var problems = new List<string>(); var warnings = new List<string>(); var passed = new List<string>();
            if (d.Name.Trim().Length < 3) problems.Add("Give the campaign a name.");
            var places = Places(d);
            if (places.Count == 0) problems.Add("Pick at least one place to show the ads around.");
            var langs = d.Languages.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(LanguageIds.ContainsKey).ToList();
            if (langs.Count == 0) problems.Add("Pick at least one language.");
            var kws = Keywords(d);
            if (kws.Count == 0) problems.Add("Add at least one keyword.");
            else if (kws.Count > 50) problems.Add("Use up to 50 keywords in one campaign.");
            else passed.Add($"{kws.Count} keyword{(kws.Count == 1 ? "" : "s")}");

            var heads = Lines(d.HeadlinesJson).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var descs = Lines(d.DescriptionsJson).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (heads.Count < 3) problems.Add($"Write at least 3 headlines (now {heads.Count}).");
            if (heads.Count > 15) problems.Add("Up to 15 headlines.");
            if (descs.Count < 2) problems.Add($"Write at least 2 descriptions (now {descs.Count}).");
            if (descs.Count > 4) problems.Add("Up to 4 descriptions.");
            var tooLong = heads.Where(x => GLen(x) > 30).Select(x => $"Headline \"{x}\" is {GLen(x)} letters; Google allows 30.")
                .Concat(descs.Where(x => GLen(x) > 90).Select(x => $"Description \"{(x.Length > 40 ? x[..40] + "…" : x)}\" is {GLen(x)} letters; Google allows 90.")).ToList();
            problems.AddRange(tooLong);
            if (tooLong.Count == 0 && heads.Count >= 3 && descs.Count >= 2) passed.Add("All headlines and descriptions fit");
            var bad = heads.Concat(descs).Concat(new[] { d.Name }).Select(BannedWhy).Where(x => x != null).Select(x => x!).Distinct().ToList();
            problems.AddRange(bad);
            if (bad.Count == 0) passed.Add("No \"best\", superlatives, fees or promises");
            if (heads.GroupBy(x => x.ToLowerInvariant()).Any(g => g.Count() > 1)) problems.Add("Two headlines are the same.");
            if (heads.Any(x => x.Count(char.IsUpper) > 3 && x == x.ToUpperInvariant() && x.Any(char.IsLetter))) problems.Add("Google refuses headlines in capitals: write them in normal case.");
            if (heads.Any(x => x.Contains('!'))) problems.Add("Google doesn't allow \"!\" in headlines.");

            if (d.Goal != "calls")
            {
                if (string.IsNullOrWhiteSpace(d.PagePath)) problems.Add("Pick the website page the ad opens.");
                else passed.Add("The ad opens " + d.PagePath);
            }
            if ((d.CallButton || d.Goal == "calls") && Regex.Replace(d.Phone ?? "", @"\D", "").Length < 10) problems.Add("Add the phone number for the call button.");
            if (d.DailyBudget < MinDaily) problems.Add($"The daily budget must be at least {Money(MinDaily)}.");
            if (d.DailyBudget > MaxDaily) problems.Add($"The daily budget is over {Money(MaxDaily)}.");
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            if (d.StartOn < today) problems.Add("The start date has passed: pick today or later.");
            var days = 0;
            if (d.EndOn == null) problems.Add("Set an end date, so there's a limit to what it can spend.");
            else if (d.EndOn < d.StartOn) problems.Add("The end date is before the start date.");
            else if (d.EndOn.Value.DayNumber - d.StartOn.DayNumber > 92) problems.Add("Run it for up to 3 months, then make a new one.");
            else { days = d.EndOn.Value.DayNumber - d.StartOn.DayNumber + 1; passed.Add($"Ends {d.EndOn:d MMM}, at most {Money(days * (decimal)d.DailyBudget)}"); }
            if (d.MaxCpc is < 1 or > 1000) problems.Add("The most per click should be between ₹1 and ₹1,000.");
            if (d.MaxCpc != null && d.MaxCpc > d.DailyBudget) warnings.Add("The most per click is more than a day's budget, so a day may end after one click.");
            if (d.MaxCpc == null) warnings.Add("No most-per-click set: NexMarket uses ₹30.");
            if (kws.Count > 0 && kws.Count < 3) warnings.Add("Fewer than 3 keywords: the ad may show rarely.");
            var cfg = Cfg;
            if (!cfg.Connected || string.IsNullOrWhiteSpace(cfg.AdsCustomer)) warnings.Add("No Google Ads account is connected yet (Google → Setup).");
            return new GAdsCheck(problems, warnings, passed, days * d.DailyBudget, days);
        }

        /// <summary>A Google lead form needs a 30-letter headline, a 200-letter description and the privacy page.</summary>
        private static object LeadForm(GoogleAdDraft d, string siteUrl, string webhookUrl, string key, string businessName)
        {
            var heads = Lines(d.HeadlinesJson).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var descs = Lines(d.DescriptionsJson).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            return new
            {
                businessName = businessName.Length > 25 ? businessName[..25] : businessName,
                callToActionType = "BOOK_NOW",
                callToActionDescription = "Leave your number for a call",
                headline = heads.FirstOrDefault() ?? d.Name,
                description = (descs.FirstOrDefault() ?? "") + " The hospital team will call you back.",
                privacyPolicyUrl = siteUrl.TrimEnd('/') + "/privacy-policy",
                postSubmitHeadline = "Thank you",
                postSubmitDescription = "The hospital team will call you soon.",
                fields = new object[] { new { inputType = "FULL_NAME" }, new { inputType = "PHONE_NUMBER" } },
                deliveryMethods = new object[] { new { webhook = new { advertiserWebhookUrl = webhookUrl, googleSecret = key, payloadSchemaVersion = "3" } } },
            };
        }

        /// <summary>
        /// Sends an approved draft to Google Ads as one change: a budget, a Search campaign (Google Search only, people in the
        /// places), its places and languages, the blocked words, an ad group with the keywords and the responsive search ad, a
        /// call button and (for the form goal) a lead form. validateOnly asks Google to check it without making anything.
        /// </summary>
        public async Task<(string? CampaignId, string? Error)> PublishAsync(GoogleAdDraft d, bool paused, bool validateOnly, string webhookUrl, CancellationToken ct)
        {
            if (NotReady() is { } nr) return (null, nr);
            var c = Cfg;
            var acct = Acct(c);
            var site = SiteConfig.Load(_settings).SiteUrl?.TrimEnd('/');
            if (d.Goal != "calls" && string.IsNullOrWhiteSpace(site)) return (null, "Set the website address in Manage website → Setup first.");
            var finalUrl = (site ?? "") + (string.IsNullOrWhiteSpace(d.PagePath) ? "/" : d.PagePath);
            var stamp = IstClock.NowIst.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
            string R(string kind, int n) => $"customers/{acct}/{kind}/-{n}";
            var budget = R("campaignBudgets", 1); var campaign = R("campaigns", 2); var group = R("adGroups", 3);
            var cpc = ((long)(d.MaxCpc ?? 30) * 1_000_000).ToString(CultureInfo.InvariantCulture);
            var ops = new List<object>
            {
                new { campaignBudgetOperation = new { create = new { resourceName = budget, name = $"{d.Name} · NexMarket {stamp}", amountMicros = ((long)d.DailyBudget * 1_000_000).ToString(CultureInfo.InvariantCulture), deliveryMethod = "STANDARD", explicitlyShared = false } } },
                new { campaignOperation = new { create = new
                {
                    resourceName = campaign, name = d.Name, status = paused ? "PAUSED" : "ENABLED", advertisingChannelType = "SEARCH", campaignBudget = budget,
                    manualCpc = new { enhancedCpcEnabled = false },
                    networkSettings = new { targetGoogleSearch = true, targetSearchNetwork = false, targetContentNetwork = false, targetPartnerSearchNetwork = false },
                    geoTargetTypeSetting = new { positiveGeoTargetType = d.PresenceOnly ? "PRESENCE" : "PRESENCE_OR_INTEREST", negativeGeoTargetType = "PRESENCE" },
                    startDateTime = D(d.StartOn) + " 00:00:00", endDateTime = d.EndOn != null ? D(d.EndOn.Value) + " 23:59:59" : null,
                    finalUrlSuffix = GoogleAdsAccount.FinalUrlSuffix,
                    containsEuPoliticalAdvertising = "DOES_NOT_CONTAIN_EU_POLITICAL_ADVERTISING",
                } } },
            };
            foreach (var p in Places(d))
                ops.Add(new { campaignCriterionOperation = new { create = new { campaign, proximity = new { geoPoint = new { latitudeInMicroDegrees = (long)Math.Round(p.Lat * 1_000_000), longitudeInMicroDegrees = (long)Math.Round(p.Lng * 1_000_000) }, radius = Math.Clamp(p.Km, 1, 80), radiusUnits = "KILOMETERS" } } } });
            foreach (var l in d.Languages.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(LanguageIds.ContainsKey).Distinct())
                ops.Add(new { campaignCriterionOperation = new { create = new { campaign, language = new { languageConstant = "languageConstants/" + LanguageIds[l].Id } } } });
            foreach (var n in NegativesOf(d))
                ops.Add(new { campaignCriterionOperation = new { create = new { campaign, negative = true, keyword = new { text = n, matchType = "PHRASE" } } } });
            ops.Add(new { adGroupOperation = new { create = new { resourceName = group, name = d.Name, campaign, status = "ENABLED", type = "SEARCH_STANDARD", cpcBidMicros = cpc } } });
            foreach (var k in Keywords(d).Select(k => CleanTerm(k.Text)).Where(k => k != null).Distinct())
                ops.Add(new { adGroupCriterionOperation = new { create = new { adGroup = group, status = "ENABLED", keyword = new { text = k, matchType = "PHRASE" } } } });
            var heads = Lines(d.HeadlinesJson).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().Take(15).Select(t => new { text = t }).ToList();
            var descs = Lines(d.DescriptionsJson).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().Take(4).Select(t => new { text = t }).ToList();
            ops.Add(new { adGroupAdOperation = new { create = new { adGroup = group, status = "ENABLED", ad = new { finalUrls = new[] { finalUrl }, responsiveSearchAd = new { headlines = heads, descriptions = descs } } } } });
            var n0 = 10;
            if (d.CallButton || d.Goal == "calls")
            {
                var digits = Regex.Replace(d.Phone ?? "", @"\D", "");
                if (digits.Length > 10) digits = digits[^10..];
                var asset = R("assets", n0++);
                ops.Add(new { assetOperation = new { create = new { resourceName = asset, callAsset = new { countryCode = "IN", phoneNumber = digits } } } });
                ops.Add(new { campaignAssetOperation = new { create = new { campaign, asset, fieldType = "CALL" } } });
            }
            if (d.Goal == "form")
            {
                var key = await EnsureLeadKeyAsync("system", ct);
                var business = _settings.Get("site.siteName") ?? PracticeProfile.Current.HospitalShort;
                var asset = R("assets", n0++);
                ops.Add(new { assetOperation = new { create = new { resourceName = asset, finalUrls = new[] { finalUrl }, leadFormAsset = LeadForm(d, site ?? "", webhookUrl, key, business) } } });
                ops.Add(new { campaignAssetOperation = new { create = new { campaign, asset, fieldType = "LEAD_FORM" } } });
            }

            var (reply, err) = await PostAsync("googleAds:mutate", new { mutateOperations = ops, validateOnly, partialFailure = false }, ct);
            if (err != null) return (null, err);
            if (validateOnly || reply == null) return (null, null);
            string? id = null;
            if (reply.Value.TryGetProperty("mutateOperationResponses", out var resps))
                foreach (var x in resps.EnumerateArray())
                    if (S(x, "campaignResult", "resourceName") is { } rn) { id = rn.Split('/').Last(); break; }
            return (id, id == null ? "Google made the campaign but didn't say its ID; check Google Ads." : null);
        }

        // ─────────────────────────── Lead forms and click codes ───────────────────────────

        public const string LeadKeySetting = "google.leadFormKey";

        /// <summary>The key Google's lead-form webhook sends with each lead (made the first time it's needed).</summary>
        public string? LeadKey() { var k = _settings.Get(LeadKeySetting); return string.IsNullOrWhiteSpace(k) ? null : k; }

        public async Task<string> EnsureLeadKeyAsync(string by, CancellationToken ct) => LeadKey() ?? await NewLeadKeyAsync(by, ct);

        public async Task<string> NewLeadKeyAsync(string by, CancellationToken ct)
        {
            var k = Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();
            await _settings.SetAsync(new Dictionary<string, string?> { [LeadKeySetting] = k }, new[] { LeadKeySetting }, by, ct);
            return k;
        }

        private const string CodeChars = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        public static bool IsClickCode(string? code) => code != null && Regex.IsMatch(code, @"^GA-[A-Z0-9]{4,6}$");

        /// <summary>The short code for an ad click (the same code for the same click), kept 90 days.</summary>
        public async Task<string> ClickCodeAsync(string? gclid, string? gbraid, string? wbraid, string? campaignId, string? keyword, string? page, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-90);
            var same = gclid ?? gbraid ?? wbraid;
            if (same != null)
            {
                var existing = await _db.GoogleAdClicks.AsNoTracking().Where(x => x.CreatedAt >= since && (x.Gclid == same || x.Gbraid == same || x.Wbraid == same)).Select(x => x.Code).FirstOrDefaultAsync(ct);
                if (existing != null) return existing;
            }
            for (int i = 0; i < 8; i++)
            {
                var code = "GA-" + new string(Enumerable.Range(0, 4).Select(_ => CodeChars[RandomNumberGenerator.GetInt32(CodeChars.Length)]).ToArray());
                if (await _db.GoogleAdClicks.AnyAsync(x => x.Code == code, ct)) continue;
                _db.GoogleAdClicks.Add(new GoogleAdClick { Code = code, Gclid = gclid, Gbraid = gbraid, Wbraid = wbraid, CampaignId = IsId(campaignId) ? campaignId : null, Keyword = keyword, Page = page });
                await _db.SaveChangesAsync(ct);
                return code;
            }
            throw new InvalidOperationException("Couldn't make a free click code.");
        }
    }
}
