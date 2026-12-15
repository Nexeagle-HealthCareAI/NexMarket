using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The Google Ads account as NexMarket sees it through the Google Ads API: whether payment is set up, whether ads carry
    /// click codes and campaign tags, the conversion goals for patients who came and were admitted, and the campaigns with
    /// what Google says stops them. Also the few changes worth making from here: tracking on, and the two conversion goals.
    /// </summary>
    public class GoogleAdsAccount
    {
        /// <summary>Added to every ad's link, so the website and Leads inbox know which campaign a visitor came from.</summary>
        public const string FinalUrlSuffix = "utm_source=google&utm_medium=cpc&utm_campaign={campaignid}&utm_term={keyword}";
        public const string ArrivedName = "NexMarket: Came to hospital";
        public const string AdmittedName = "NexMarket: Admitted";

        private readonly IAppSettings _settings;
        private readonly GoogleApi _api;

        public GoogleAdsAccount(IAppSettings settings, GoogleApi api) { _settings = settings; _api = api; }

        private static string Base(GoogleConfig cfg) => $"https://googleads.googleapis.com/{cfg.AdsVersion}/customers/{GoogleConversions.AccountId(cfg.AdsCustomer)}";

        private async Task<(List<JsonElement> Rows, string? Error)> SearchAsync(GoogleConfig cfg, string query, CancellationToken ct)
        {
            var r = await _api.PostAsync(cfg, $"{Base(cfg)}/googleAds:search", new { query }, ct, GoogleSyncService.AdsHeaders(cfg));
            if (!r.Ok || r.Doc == null) return (new(), r.Error ?? $"Google Ads answered {r.Status}.");
            using (r.Doc)
            {
                var rows = r.Doc.RootElement.TryGetProperty("results", out var res) ? res.EnumerateArray().Select(x => x.Clone()).ToList() : new List<JsonElement>();
                return (rows, null);
            }
        }

        private static JsonElement? Get(JsonElement e, params string[] path)
        {
            foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
            return e;
        }
        private static string? S(JsonElement e, params string[] path) => Get(e, path) is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;
        private static bool B(JsonElement e, params string[] path) => Get(e, path) is { ValueKind: JsonValueKind.True };

        public async Task<object> StatusAsync(CancellationToken ct)
        {
            var cfg = GoogleConfig.Load(_settings);
            if (!cfg.Connected || string.IsNullOrWhiteSpace(cfg.AdsCustomer))
                return new { ready = false, error = "Connect Google and pick the Google Ads account first (steps 2 and 3)." };

            var (acct, acctErr) = await SearchAsync(cfg, "SELECT customer.id, customer.descriptive_name, customer.currency_code, customer.time_zone, customer.auto_tagging_enabled, customer.final_url_suffix, customer.status, customer.test_account FROM customer LIMIT 1", ct);
            if (acctErr != null) return new { ready = false, error = acctErr };
            var c = acct.FirstOrDefault();
            var suffix = S(c, "customer", "finalUrlSuffix");

            // Billing: an approved billing setup means payment is in place; pending means Google is still checking it.
            var (bills, billErr) = await SearchAsync(cfg, "SELECT billing_setup.id, billing_setup.status FROM billing_setup", ct);
            var billStatuses = bills.Select(b => S(b, "billingSetup", "status")).Where(x => x != null).ToList();
            var billing = billErr != null ? "unknown" : billStatuses.Contains("APPROVED") ? "approved" : billStatuses.Contains("PENDING") || billStatuses.Contains("APPROVED_HELD") ? "pending" : "missing";

            var (camps, campErr) = await SearchAsync(cfg,
                "SELECT campaign.id, campaign.name, campaign.status, campaign.serving_status, campaign.primary_status, campaign.primary_status_reasons, " +
                "campaign.advertising_channel_type, campaign.start_date_time, campaign_budget.amount_micros FROM campaign WHERE campaign.status != 'REMOVED' ORDER BY campaign.id DESC LIMIT 50", ct);
            var (convs, convErr) = await SearchAsync(cfg,
                "SELECT conversion_action.id, conversion_action.name, conversion_action.type, conversion_action.status, conversion_action.category, conversion_action.primary_for_goal " +
                "FROM conversion_action WHERE conversion_action.status != 'REMOVED'", ct);

            return new
            {
                ready = true,
                account = new
                {
                    id = S(c, "customer", "id"), name = S(c, "customer", "descriptiveName"), currency = S(c, "customer", "currencyCode"),
                    timeZone = S(c, "customer", "timeZone"), status = S(c, "customer", "status"), test = B(c, "customer", "testAccount"),
                    autoTagging = B(c, "customer", "autoTaggingEnabled"), finalUrlSuffix = suffix,
                    suffixOk = !string.IsNullOrWhiteSpace(suffix) && suffix.Contains("utm_campaign", StringComparison.OrdinalIgnoreCase),
                },
                billing, billingError = billErr,
                campaigns = camps.Select(x => new
                {
                    id = S(x, "campaign", "id"), name = S(x, "campaign", "name"), status = S(x, "campaign", "status"),
                    serving = S(x, "campaign", "servingStatus"), primary = S(x, "campaign", "primaryStatus"),
                    reasons = Get(x, "campaign", "primaryStatusReasons") is { ValueKind: JsonValueKind.Array } rs ? rs.EnumerateArray().Select(r => r.GetString()).ToList() : new List<string?>(),
                    channel = S(x, "campaign", "advertisingChannelType"), start = S(x, "campaign", "startDateTime"),
                    dailyBudget = long.TryParse(S(x, "campaignBudget", "amountMicros"), out var m) ? Math.Round(m / 1_000_000.0, 2) : (double?)null,
                }),
                campaignsError = campErr,
                conversionActions = convs.Select(x => new
                {
                    id = S(x, "conversionAction", "id"), name = S(x, "conversionAction", "name"), type = S(x, "conversionAction", "type"),
                    status = S(x, "conversionAction", "status"), category = S(x, "conversionAction", "category"), primary = B(x, "conversionAction", "primaryForGoal"),
                }),
                conversionsError = convErr,
                convArrived = cfg.ConvArrived, convAdmitted = cfg.ConvAdmitted,
                billingUrl = $"https://ads.google.com/aw/billing/summary?__c={GoogleConversions.AccountId(cfg.AdsCustomer)}",
            };
        }

        /// <summary>Auto-tagging on (ads carry a click code) and the campaign tags added to every ad's link.</summary>
        public async Task<(bool Ok, string? Error)> TrackingOnAsync(CancellationToken ct)
        {
            var cfg = GoogleConfig.Load(_settings);
            var id = GoogleConversions.AccountId(cfg.AdsCustomer);
            var r = await _api.PostAsync(cfg, $"{Base(cfg)}:mutate", new
            {
                operation = new
                {
                    update = new { resourceName = $"customers/{id}", autoTaggingEnabled = true, finalUrlSuffix = FinalUrlSuffix },
                    updateMask = "autoTaggingEnabled,finalUrlSuffix",
                },
            }, ct, GoogleSyncService.AdsHeaders(cfg));
            r.Doc?.Dispose();
            return r.Ok ? (true, null) : (false, r.Error ?? $"Google Ads answered {r.Status}.");
        }

        /// <summary>
        /// The two conversion goals NexMarket sends patients to: "Came to hospital" (a qualified lead) and "Admitted" (a converted
        /// lead), imported from clicks, counted once per click, looking back 90 days. Existing ones with these names are reused,
        /// and whichever IDs are not set yet in NexMarket are saved.
        /// </summary>
        public async Task<(bool Ok, string? Arrived, string? Admitted, int Created, string? Error)> CreateConversionsAsync(string by, CancellationToken ct)
        {
            var cfg = GoogleConfig.Load(_settings);
            var (existing, err) = await SearchAsync(cfg, "SELECT conversion_action.id, conversion_action.name, conversion_action.status FROM conversion_action WHERE conversion_action.status != 'REMOVED'", ct);
            if (err != null) return (false, null, null, 0, err);
            string? Find(string name) => existing.Where(x => string.Equals(S(x, "conversionAction", "name"), name, StringComparison.OrdinalIgnoreCase)).Select(x => S(x, "conversionAction", "id")).FirstOrDefault();
            var arrived = cfg.ConvArrived ?? Find(ArrivedName);
            var admitted = cfg.ConvAdmitted ?? Find(AdmittedName);

            var ops = new List<object>();
            var want = new List<string>();
            object Op(string name, string category) => new
            {
                create = new
                {
                    name, type = "UPLOAD_CLICKS", category, status = "ENABLED", countingType = "ONE_PER_CLICK",
                    clickThroughLookbackWindowDays = "90", primaryForGoal = true,
                    valueSettings = new { defaultValue = 1, alwaysUseDefaultValue = true },
                },
            };
            if (arrived == null) { ops.Add(Op(ArrivedName, "QUALIFIED_LEAD")); want.Add("arrived"); }
            if (admitted == null) { ops.Add(Op(AdmittedName, "CONVERTED_LEAD")); want.Add("admitted"); }
            var created = 0;
            if (ops.Count > 0)
            {
                var r = await _api.PostAsync(cfg, $"{Base(cfg)}/conversionActions:mutate", new { operations = ops }, ct, GoogleSyncService.AdsHeaders(cfg));
                if (!r.Ok || r.Doc == null) return (false, arrived, admitted, 0, r.Error ?? $"Google Ads answered {r.Status}.");
                using (r.Doc)
                {
                    var res = r.Doc.RootElement.TryGetProperty("results", out var rr) ? rr.EnumerateArray().Select(x => S(x, "resourceName")).ToList() : new List<string?>();
                    for (int i = 0; i < want.Count && i < res.Count; i++)
                    {
                        var newId = res[i]?.Split('/').LastOrDefault();
                        if (string.IsNullOrEmpty(newId)) continue;
                        if (want[i] == "arrived") arrived = newId; else admitted = newId;
                        created++;
                    }
                }
            }
            await GoogleConfig.SaveAsync(_settings, new Dictionary<string, string?> { ["convArrived"] = arrived, ["convAdmitted"] = admitted }, by, ct);
            return (true, arrived, admitted, created, null);
        }
    }
}
