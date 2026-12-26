using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>Where Dr Noori's listing showed for one search from one town.</summary>
    public sealed class MapPoint
    {
        public string Town { get; set; } = "";
        public string Keyword { get; set; } = "";
        /// <summary>1 = first on the map; null = not in the results fetched.</summary>
        public int? Rank { get; set; }
        public int Results { get; set; }
        public List<string> Top3 { get; set; } = new();
        public string? Error { get; set; }
    }

    public sealed class Competitor
    {
        public string Name { get; set; } = "";
        public string? PlaceId { get; set; }
        public string? Category { get; set; }
        public double? Rating { get; set; }
        public int? Reviews { get; set; }
        /// <summary>How many town and search pairs it showed in, and its best and average place.</summary>
        public int Seen { get; set; }
        public int Best { get; set; }
        public double Average { get; set; }
        public bool IsDoctor { get; set; }
    }

    public sealed class MapRun
    {
        public DateTime At { get; set; }
        public string Provider { get; set; } = "";
        public int Calls { get; set; }
        public List<MapPoint> Points { get; set; } = new();
        public List<Competitor> Competitors { get; set; } = new();
    }

    public sealed class LinkDomain { public string Domain { get; set; } = ""; public long Backlinks { get; set; } }

    public sealed class BacklinkSnapshot
    {
        public DateTime At { get; set; }
        public long? Backlinks { get; set; }
        public long? ReferringDomains { get; set; }
        public int? Rank { get; set; }
        public List<LinkDomain> TopDomains { get; set; } = new();
        public string? Error { get; set; }
    }

    /// <summary>
    /// Phase 4b of the SEO engine: where Dr Noori's listing shows on the map when "urologist" and similar are searched from
    /// each town, the listings that show above him, and links to the website. Paid data: off until an admin chooses a
    /// provider and saves its key. Google Places API gives an approximate map position (results near the town);
    /// DataForSEO gives the Google Maps results as seen from the town, and links data.
    /// </summary>
    public class SeoMaps
    {
        public const string RunsKey = "seo.mapRuns", LinksKey = "seo.backlinks", ProviderKey = "seo.mapProvider", TownsKey = "seo.mapTowns", WordsKey = "seo.mapWords",
            PlacesKey = "seo.placesKey", DfsLoginKey = "seo.dfsLogin", DfsPasswordKey = "seo.dfsPassword", LinksOnKey = "seo.linksOn";
        public static readonly string[] Providers = { "none", "places", "dataforseo" };

        public sealed record Town(string Name, double Lat, double Lng);
        /// <summary>Town centres (approximate) for the map check.</summary>
        public static readonly List<Town> DefaultTowns = new()
        {
            new("Purnia", 25.7771, 87.4753), new("Kasba", 25.8558, 87.5376), new("Kishanganj", 26.0982, 87.9450), new("Araria", 26.1478, 87.4569),
            new("Forbesganj", 26.3025, 87.2648), new("Katihar", 25.5385, 87.5684), new("Madhepura", 25.9239, 86.7928), new("Saharsa", 25.8835, 86.6006),
            new("Raiganj", 25.6185, 88.1256), new("Islampur", 26.2669, 88.1997), new("Malda", 25.0108, 88.1411),
        };
        public static readonly List<string> DefaultWords = new() { "urologist", "kidney stone doctor" };

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly IAppSettings _app;
        private readonly IHttpClientFactory _http;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SeoMaps> _log;
        public SeoMaps(IAppSettings app, IHttpClientFactory http, IServiceScopeFactory scopes, ILogger<SeoMaps> log) { _app = app; _http = http; _scopes = scopes; _log = log; }

        private T Load<T>(string key, Func<T> empty)
        {
            var raw = _app.Get(key);
            if (string.IsNullOrWhiteSpace(raw)) return empty();
            try { return JsonSerializer.Deserialize<T>(raw, Json) ?? empty(); } catch (JsonException) { return empty(); }
        }
        private Task Save(string key, object v, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [key] = JsonSerializer.Serialize(v, Json) }, Array.Empty<string>(), by, ct);

        public string Provider => Providers.Contains(_app.Get(ProviderKey)) ? _app.Get(ProviderKey)! : "none";
        public bool HasPlacesKey => !string.IsNullOrWhiteSpace(_app.Get(PlacesKey));
        public bool HasDfs => !string.IsNullOrWhiteSpace(_app.Get(DfsLoginKey)) && !string.IsNullOrWhiteSpace(_app.Get(DfsPasswordKey));
        /// <summary>Links data is a separate DataForSEO plan (a monthly minimum), so it has its own switch.</summary>
        public bool LinksOn => Provider == "dataforseo" && HasDfs && _app.Get(LinksOnKey) == "true";
        public bool Ready => Provider switch { "places" => HasPlacesKey, "dataforseo" => HasDfs, _ => false };
        public List<Town> Towns() { var t = Load<List<Town>>(TownsKey, () => new()); return t.Count > 0 ? t : DefaultTowns; }
        public List<string> Words() { var w = Load<List<string>>(WordsKey, () => new()); return w.Count > 0 ? w : DefaultWords; }
        public List<MapRun> Runs() => Load(RunsKey, () => new List<MapRun>());
        public List<BacklinkSnapshot> Links() => Load(LinksKey, () => new List<BacklinkSnapshot>());
        public int CallsPerRun => Towns().Count * Words().Count;

        /// <summary>Saves the provider and its keys (keys encrypted). A key left null is kept; "" removes it.</summary>
        public async Task SaveSettingsAsync(string provider, string? placesKey, string? dfsLogin, string? dfsPassword, List<string>? words, bool? linksOn, string by, CancellationToken ct)
        {
            var v = new Dictionary<string, string?> { [ProviderKey] = provider };
            if (linksOn != null) v[LinksOnKey] = linksOn.Value ? "true" : "false";
            if (placesKey != null) v[PlacesKey] = placesKey.Trim();
            if (dfsLogin != null) v[DfsLoginKey] = dfsLogin.Trim();
            if (dfsPassword != null) v[DfsPasswordKey] = dfsPassword.Trim();
            if (words != null) v[WordsKey] = JsonSerializer.Serialize(words.Select(w => w.Trim()).Where(w => w.Length > 0).Distinct().Take(5).ToList(), Json);
            await _app.SetAsync(v, new[] { PlacesKey, DfsLoginKey, DfsPasswordKey }, by, ct);
        }

        /// <summary>Starts a map check in the background. Null when it started; otherwise why not.</summary>
        public string? Start(string by)
        {
            if (!Ready) return "Choose a provider and save its key first (paid data; nothing runs until then).";
            _ = Task.Run(async () =>
            {
                using var scope = _scopes.CreateScope();
                var me = scope.ServiceProvider.GetRequiredService<SeoMaps>();
                try { await me.RunAsync(by, CancellationToken.None); } catch (Exception ex) { _log.LogWarning(ex, "Map position check failed"); }
                try { if (me.LinksOn) await me.BacklinksAsync(by, CancellationToken.None); } catch (Exception ex) { _log.LogWarning(ex, "Backlink check failed"); }
            });
            return null;
        }

        private sealed record Hit(int Rank, string Name, string? PlaceId, string? Category, double? Rating, int? Reviews);

        public async Task<MapRun> RunAsync(string by, CancellationToken ct)
        {
            var snap = SeoListing.ReadFrom(_app);
            var run = new MapRun { At = DateTime.UtcNow, Provider = Provider };
            var all = new List<(MapPoint P, List<Hit> Hits)>();
            foreach (var town in Towns())
                foreach (var word in Words())
                {
                    var p = new MapPoint { Town = town.Name, Keyword = word };
                    var (hits, err) = Provider == "places" ? await PlacesAsync(town, word, ct) : await DataForSeoAsync(town, word, ct);
                    run.Calls++;
                    if (err != null) { p.Error = err; all.Add((p, new())); continue; }
                    p.Results = hits.Count;
                    p.Rank = hits.FirstOrDefault(h => IsDoctor(h, snap))?.Rank;
                    p.Top3 = hits.OrderBy(h => h.Rank).Take(3).Select(h => h.Name).ToList();
                    all.Add((p, hits));
                }
            run.Points = all.Select(a => a.P).ToList();
            run.Competitors = all.SelectMany(a => a.Hits).GroupBy(h => h.PlaceId ?? h.Name.ToLowerInvariant())
                .Select(g => new Competitor
                {
                    Name = g.First().Name, PlaceId = g.First().PlaceId, Category = g.Select(h => h.Category).FirstOrDefault(c => c != null),
                    Rating = g.Select(h => h.Rating).FirstOrDefault(r => r != null), Reviews = g.Select(h => h.Reviews).FirstOrDefault(r => r != null),
                    Seen = g.Count(), Best = g.Min(h => h.Rank), Average = Math.Round(g.Average(h => h.Rank), 1), IsDoctor = IsDoctor(g.First(), snap),
                })
                .Where(c => c.IsDoctor || c.Best <= 10).OrderBy(c => c.Average).ThenByDescending(c => c.Seen).Take(25).ToList();
            var runs = Runs();
            runs.Insert(0, run);
            await Save(RunsKey, runs.Take(26).ToList(), by, ct);
            return run;
        }

        private static bool IsDoctor(Hit h, ListingSnapshot snap) =>
            (!string.IsNullOrEmpty(snap.PlaceId) && h.PlaceId == snap.PlaceId) || ((OrgText.IsFirst ? "Taquedis" : PracticeProfile.Current.NameMark) is { } mark && h.Name.Contains(mark, StringComparison.OrdinalIgnoreCase));

        /// <summary>Google Places API (New) Text Search near the town: an approximation of the map, not the map itself.</summary>
        private async Task<(List<Hit>, string?)> PlacesAsync(Town town, string word, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://places.googleapis.com/v1/places:searchText");
            req.Headers.Add("X-Goog-Api-Key", _app.Get(PlacesKey));
            req.Headers.Add("X-Goog-FieldMask", "places.id,places.displayName,places.primaryTypeDisplayName,places.rating,places.userRatingCount");
            req.Content = new StringContent(JsonSerializer.Serialize(new
            {
                textQuery = word, pageSize = 20, languageCode = "en", regionCode = "IN",
                locationBias = new { circle = new { center = new { latitude = town.Lat, longitude = town.Lng }, radius = 8000.0 } },
            }), Encoding.UTF8, "application/json");
            try
            {
                using var res = await _http.CreateClient("seo-data").SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode) return (new(), $"Google Places said {(int)res.StatusCode}{(res.StatusCode == System.Net.HttpStatusCode.Forbidden ? " (is the Places API turned on for this key?)" : "")}.");
                using var doc = JsonDocument.Parse(text);
                if (!doc.RootElement.TryGetProperty("places", out var places)) return (new(), null);
                var hits = new List<Hit>(); var i = 0;
                foreach (var p in places.EnumerateArray())
                {
                    i++;
                    hits.Add(new Hit(i, p.TryGetProperty("displayName", out var dn) && dn.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "",
                        p.TryGetProperty("id", out var id) ? id.GetString() : null,
                        p.TryGetProperty("primaryTypeDisplayName", out var pt) && pt.TryGetProperty("text", out var ptt) ? ptt.GetString() : null,
                        p.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetDouble() : null,
                        p.TryGetProperty("userRatingCount", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null));
                }
                return (hits, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return (new(), "Could not reach Google Places."); }
        }

        private HttpRequestMessage Dfs(string path, object body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "https://api.dataforseo.com/v3/" + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_app.Get(DfsLoginKey)}:{_app.Get(DfsPasswordKey)}")));
            req.Content = new StringContent(JsonSerializer.Serialize(new[] { body }), Encoding.UTF8, "application/json");
            return req;
        }

        /// <summary>DataForSEO: the Google Maps results as seen from the town's centre.</summary>
        private async Task<(List<Hit>, string?)> DataForSeoAsync(Town town, string word, CancellationToken ct)
        {
            var coord = string.Create(CultureInfo.InvariantCulture, $"{town.Lat:0.######},{town.Lng:0.######},14z");
            using var req = Dfs("serp/google/maps/live/advanced", new { keyword = word, location_coordinate = coord, language_code = "en", depth = 20 });
            try
            {
                using var res = await _http.CreateClient("seo-data").SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode) return (new(), $"DataForSEO said {(int)res.StatusCode}.");
                using var doc = JsonDocument.Parse(text);
                var task = doc.RootElement.GetProperty("tasks")[0];
                if (task.TryGetProperty("status_code", out var sc) && sc.GetInt32() != 20000)
                    return (new(), "DataForSEO: " + (task.TryGetProperty("status_message", out var sm) ? sm.GetString() : "error"));
                var hits = new List<Hit>();
                if (task.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array && result.GetArrayLength() > 0
                    && result[0].TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var it in items.EnumerateArray())
                    {
                        var rank = it.TryGetProperty("rank_group", out var rg) && rg.ValueKind == JsonValueKind.Number ? rg.GetInt32() : hits.Count + 1;
                        var rating = it.TryGetProperty("rating", out var ra) && ra.ValueKind == JsonValueKind.Object ? ra : default;
                        hits.Add(new Hit(rank, it.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                            it.TryGetProperty("place_id", out var pid) ? pid.GetString() : null,
                            it.TryGetProperty("category", out var cat) ? cat.GetString() : null,
                            rating.ValueKind == JsonValueKind.Object && rating.TryGetProperty("value", out var rv) && rv.ValueKind == JsonValueKind.Number ? rv.GetDouble() : null,
                            rating.ValueKind == JsonValueKind.Object && rating.TryGetProperty("votes_count", out var vc) && vc.ValueKind == JsonValueKind.Number ? vc.GetInt32() : null));
                    }
                return (hits, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
            { return (new(), "Could not read DataForSEO's answer."); }
        }

        /// <summary>Links to the website from DataForSEO's Backlinks API (a separate DataForSEO subscription).</summary>
        public async Task<BacklinkSnapshot> BacklinksAsync(string by, CancellationToken ct)
        {
            var s = new BacklinkSnapshot { At = DateTime.UtcNow };
            var host = new Uri(SiteConfig.Load(_app).SiteUrl ?? "https://example.invalid").Host.Replace("www.", "");
            try
            {
                var client = _http.CreateClient("seo-data");
                using (var req = Dfs("backlinks/summary/live", new { target = host, include_subdomains = true }))
                using (var res = await client.SendAsync(req, ct))
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    var task = doc.RootElement.GetProperty("tasks")[0];
                    if (task.GetProperty("status_code").GetInt32() != 20000) s.Error = "DataForSEO: " + task.GetProperty("status_message").GetString();
                    else
                    {
                        var r = task.GetProperty("result")[0];
                        s.Backlinks = r.TryGetProperty("backlinks", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : null;
                        s.ReferringDomains = r.TryGetProperty("referring_domains", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : null;
                        s.Rank = r.TryGetProperty("rank", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt32() : null;
                    }
                }
                if (s.Error == null)
                    using (var req = Dfs("backlinks/referring_domains/live", new { target = host, limit = 50, order_by = new[] { "backlinks,desc" } }))
                    using (var res = await client.SendAsync(req, ct))
                    {
                        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                        var task = doc.RootElement.GetProperty("tasks")[0];
                        if (task.GetProperty("status_code").GetInt32() == 20000 && task.GetProperty("result")[0].TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                            s.TopDomains = items.EnumerateArray().Select(i => new LinkDomain { Domain = i.GetProperty("domain").GetString() ?? "", Backlinks = i.TryGetProperty("backlinks", out var bl) && bl.ValueKind == JsonValueKind.Number ? bl.GetInt64() : 0 }).ToList();
                    }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
            { s.Error = "Could not read DataForSEO's links answer."; }
            var list = Links();
            list.Insert(0, s);
            await Save(LinksKey, list.Take(24).ToList(), by, ct);
            return s;
        }

        /// <summary>Towns where Dr Noori's map position fell by 3 or more places, or dropped out, since the run before.</summary>
        public static IEnumerable<string> Drops(List<MapRun> runs)
        {
            if (runs.Count < 2) yield break;
            foreach (var p in runs[0].Points.Where(p => p.Error == null))
            {
                var before = runs[1].Points.FirstOrDefault(x => x.Town == p.Town && x.Keyword == p.Keyword && x.Error == null);
                if (before?.Rank is not int b) continue;
                if (p.Rank == null) yield return $"{PracticeProfile.Current.DoctorShort} dropped out of the map results for “{p.Keyword}” from {p.Town} (was {b}).";
                else if (p.Rank - b >= 3) yield return $"Map position for “{p.Keyword}” from {p.Town} fell to {p.Rank} from {b}.";
            }
        }
    }
}
