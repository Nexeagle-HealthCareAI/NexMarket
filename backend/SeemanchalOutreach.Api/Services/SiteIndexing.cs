using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One page's index check: what Google's URL Inspection said about it.</summary>
    public sealed class IndexCheck
    {
        public string Path { get; set; } = "/";
        public string Url { get; set; } = "";
        /// <summary>indexed | not_indexed | hidden (a page that must stay out of Google and is out) | should_hide (it is in Google) | error</summary>
        public string State { get; set; } = "error";
        public string? Verdict { get; set; }
        public string? Coverage { get; set; }
        public string? Indexing { get; set; }
        public string? Fetch { get; set; }
        public string? Robots { get; set; }
        public string? LastCrawl { get; set; }
        public string? GoogleCanonical { get; set; }
        public string? UserCanonical { get; set; }
        public bool InSitemap { get; set; }
        public string? Error { get; set; }
        public DateTime CheckedAt { get; set; }
    }

    public sealed class IndexReport
    {
        public DateTime? At { get; set; }
        public string? Error { get; set; }
        public List<IndexCheck> Items { get; set; } = new();
    }

    /// <summary>
    /// Checks every live page of the website with Search Console's URL Inspection API (read-only access, 2,000 checks a day
    /// per site): whether Google has indexed it, and if not, why. Runs once a day after the Google numbers are fetched, and on
    /// request. Only a person can ask Google to index a page (Search Console → URL inspection → Request indexing).
    /// </summary>
    public class SiteIndexing
    {
        public const string Key = "website.indexing";
        /// <summary>Pages that must stay out of Google.</summary>
        public static readonly string[] Hidden = { "/preview", "/lander" };
        private const int MaxPages = 300;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private static readonly Regex Loc = new(@"<loc>\s*([^<\s]+)\s*</loc>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly GoogleApi _api;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<SiteIndexing> _log;

        public SiteIndexing(IMarketingDbContext db, IAppSettings app, GoogleApi api, IHttpClientFactory http, ILogger<SiteIndexing> log)
        {
            _db = db; _app = app; _api = api; _http = http; _log = log;
        }

        public IndexReport Read()
        {
            var raw = _app.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new IndexReport();
            try { return JsonSerializer.Deserialize<IndexReport>(raw, Json) ?? new IndexReport(); }
            catch (JsonException) { return new IndexReport(); }
        }

        private Task SaveAsync(IndexReport r, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(r, Json) }, Array.Empty<string>(), by, ct);

        /// <summary>The website's address: the one set in Manage website, else the Search Console property.</summary>
        public static string? SiteOf(SiteConfig site, GoogleConfig g)
        {
            var s = site.SiteUrl ?? (g.GscSite == null ? null : g.GscSite.StartsWith("sc-domain:") ? "https://" + g.GscSite["sc-domain:".Length..] : g.GscSite);
            return s?.TrimEnd('/');
        }

        /// <summary>Paths listed in the website's sitemap (following one level of sitemap index).</summary>
        private async Task<HashSet<string>> SitemapAsync(string site, CancellationToken ct)
        {
            var paths = new HashSet<string>();
            var client = _http.CreateClient("google");
            async Task<List<string>> Locs(string url)
            {
                try
                {
                    using var res = await client.GetAsync(url, ct);
                    if (!res.IsSuccessStatusCode) return new();
                    var xml = await res.Content.ReadAsStringAsync(ct);
                    return Loc.Matches(xml).Select(m => m.Groups[1].Value.Trim()).ToList();
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException) { return new(); }
            }
            foreach (var loc in await Locs(site + "/sitemap.xml"))
            {
                if (loc.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    foreach (var inner in await Locs(loc)) paths.Add(SiteInsights.PathOf(inner));
                else paths.Add(SiteInsights.PathOf(loc));
            }
            return paths;
        }

        /// <summary>
        /// Inspects the website's pages (all of them, or only the given paths) and saves the result. Pages not checked this
        /// time keep their last result.
        /// </summary>
        public async Task<IndexReport> RunAsync(string by, CancellationToken ct, IEnumerable<string>? only = null)
        {
            var report = Read();
            var g = GoogleConfig.Load(_app);
            if (!g.Connected || g.GscSite == null)
            {
                report.Error = "Search Console isn't connected. Connect it on the CRM's Google page.";
                return report;
            }
            var site = SiteOf(SiteConfig.Load(_app), g);
            if (site == null) { report.Error = "The website's address isn't set (Manage website → Setup)."; return report; }

            var sitemap = await SitemapAsync(site, ct);
            List<string> paths;
            if (only != null)
                paths = only.Select(SiteInsights.PathOf).Distinct().Take(50).ToList();
            else
            {
                var items = await _db.SiteContents.AsNoTracking().Where(c => !c.Archived && c.Published != null).ToListAsync(ct);
                var live = items.Select(c => WebsiteController.PathOf(c, SiteRules.Parse(c.Data))).Where(p => p != null).Select(p => p!);
                paths = sitemap.Concat(live).Concat(Hidden).Select(SiteInsights.PathOf).Distinct().Take(MaxPages).ToList();
            }

            var byPath = report.Items.ToDictionary(i => i.Path);
            string? stop = null;
            var done = 0;
            foreach (var path in paths)
            {
                if (stop != null) break;
                var check = await InspectAsync(g, site, path, sitemap.Contains(path), ct);
                if (check.Error != null && check.State == "error" && (check.Error.Contains("quota", StringComparison.OrdinalIgnoreCase) || check.Error.Contains("rate", StringComparison.OrdinalIgnoreCase)))
                    stop = "Google's daily limit for page checks was reached; the rest are checked tomorrow.";
                if (check.State == "error" && byPath.TryGetValue(path, out var old) && old.State != "error") old.Error = check.Error;
                else byPath[path] = check;
                // Save every 10 pages, so a run that is cut short (a restart, a timeout) keeps what it found.
                if (++done % 10 == 0)
                {
                    report.Items = byPath.Values.OrderBy(i => Rank(i.State)).ThenBy(i => i.Path).ToList();
                    await SaveAsync(report, by, ct);
                }
                await Task.Delay(150, ct);
            }
            if (only == null)
            {
                // A page that is no longer live drops off the list.
                var keep = new HashSet<string>(paths);
                foreach (var gone in byPath.Keys.Where(k => !keep.Contains(k)).ToList()) byPath.Remove(gone);
            }
            report.Items = byPath.Values.OrderBy(i => Rank(i.State)).ThenBy(i => i.Path).ToList();
            // At marks a finished check of every page; checking a few pages keeps their new results but not the date,
            // so the daily catch-up still runs the full check.
            if (only == null) report.At = DateTime.UtcNow;
            report.Error = stop;
            await SaveAsync(report, by, ct);
            return report;
        }

        /// <summary>Organisations whose every-page check is running in the background right now.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _running = new();
        private static string OrgKey => OrgScope.Current?.Database ?? "";
        /// <summary>True while a check of every page runs in the background for this organisation.</summary>
        public static bool Running => _running.ContainsKey(OrgKey);

        /// <summary>
        /// Starts a check of every page in the background (it takes a few minutes, longer than a web request may last) and
        /// returns false when one is already running. Results are saved every 10 pages.
        /// </summary>
        public static bool StartAll(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes, string by, ILogger log)
        {
            var org = OrgScope.Current;
            var key = OrgKey;
            if (!_running.TryAdd(key, 0)) return false;
            _ = Task.Run(async () =>
            {
                using var orgScope = OrgScope.Enter(org);
                try
                {
                    using var scope = scopes.CreateScope();
                    await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<SiteIndexing>(scope.ServiceProvider)
                        .RunAsync(by, CancellationToken.None);
                }
                catch (Exception ex) { log.LogWarning(ex, "Website index check (all pages) failed"); }
                finally { _running.TryRemove(key, out _); }
            });
            return true;
        }

        private static int Rank(string state) => state switch { "should_hide" => 0, "not_indexed" => 1, "error" => 2, "indexed" => 3, _ => 4 };

        private async Task<IndexCheck> InspectAsync(GoogleConfig g, string site, string path, bool inSitemap, CancellationToken ct)
        {
            var url = site + (path == "/" ? "/" : path);
            var c = new IndexCheck { Path = path, Url = url, InSitemap = inSitemap, CheckedAt = DateTime.UtcNow };
            var hidden = Hidden.Contains(path);
            var r = await _api.PostAsync(g, "https://searchconsole.googleapis.com/v1/urlInspection/index:inspect",
                new { inspectionUrl = url, siteUrl = g.GscSite, languageCode = "en" }, ct);
            if (!r.Ok || r.Doc == null)
            {
                c.Error = r.Status == 403
                    ? "Search Console refused the check. The Google account connected must be an owner or full user of the Search Console property."
                    : r.Error ?? "Search Console didn't answer.";
                return c;
            }
            using (r.Doc)
            {
                if (!r.Doc.RootElement.TryGetProperty("inspectionResult", out var ir) || !ir.TryGetProperty("indexStatusResult", out var s))
                {
                    c.Error = "Search Console gave no index result for this page.";
                    return c;
                }
                c.Verdict = GoogleApi.Str(s, "verdict");
                c.Coverage = GoogleApi.Str(s, "coverageState");
                c.Indexing = GoogleApi.Str(s, "indexingState");
                c.Fetch = GoogleApi.Str(s, "pageFetchState");
                c.Robots = GoogleApi.Str(s, "robotsTxtState");
                c.LastCrawl = GoogleApi.Str(s, "lastCrawlTime");
                c.GoogleCanonical = GoogleApi.Str(s, "googleCanonical");
                c.UserCanonical = GoogleApi.Str(s, "userCanonical");
                if (!inSitemap && s.TryGetProperty("sitemap", out var sm) && sm.ValueKind == JsonValueKind.Array && sm.GetArrayLength() > 0) c.InSitemap = true;
            }
            var indexed = c.Verdict == "PASS" || (c.Coverage ?? "").Contains("indexed", StringComparison.OrdinalIgnoreCase) && !(c.Coverage ?? "").Contains("not indexed", StringComparison.OrdinalIgnoreCase);
            c.State = hidden ? (indexed ? "should_hide" : "hidden") : indexed ? "indexed" : "not_indexed";
            return c;
        }

        /// <summary>What Google's answer means, and what to do, in plain words.</summary>
        public static string Explain(IndexCheck c)
        {
            if (c.State == "error") return c.Error ?? "Not checked yet.";
            if (c.State == "hidden") return "Kept out of Google, as it should be.";
            if (c.State == "should_hide") return "This page is in Google but shouldn't be. Add a noindex tag to it in the website's code, then remove it in Search Console → Removals.";
            var cov = (c.Coverage ?? "").ToLowerInvariant();
            var canonicalOff = c.GoogleCanonical != null && c.UserCanonical != null && !string.Equals(c.GoogleCanonical.TrimEnd('/'), c.UserCanonical.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            if (c.State == "indexed")
                return canonicalOff ? $"Indexed, but Google treats {c.GoogleCanonical} as the main version. Make the two pages clearly different or link them properly."
                    : c.InSitemap ? "Indexed." : "Indexed, but missing from the sitemap. Add it so Google keeps finding it.";
            if (cov.Contains("unknown")) return "Google hasn't found this page yet. Make sure it is in the sitemap, link to it from the main urologist page, then press Request indexing in Search Console.";
            if (cov.Contains("discovered")) return "Google knows about the page but hasn't visited it yet. Link to it from pages that get visits and press Request indexing.";
            if (cov.Contains("crawled")) return "Google visited the page but chose not to index it. Make it more useful and clearly different from other pages, add links to it, then request indexing again.";
            if (cov.Contains("noindex")) return "The page carries a noindex tag, so Google leaves it out. Remove the tag in the website's code if the page should be found.";
            if (cov.Contains("robots")) return "robots.txt blocks Google from this page. Allow it in robots.txt if the page should be found.";
            if (cov.Contains("redirect")) return "This address redirects elsewhere, so Google indexes the other address. Link to the final address instead.";
            if (cov.Contains("404") || cov.Contains("not found")) return "Google gets 'page not found' here. Fix the address or remove links to it.";
            if (cov.Contains("duplicate") || cov.Contains("alternate") || canonicalOff)
                return $"Google sees this as a copy of {c.GoogleCanonical ?? "another page"} and indexes that one instead. Make the content clearly different, or point its canonical to the page you want.";
            if (cov.Contains("server") || cov.Contains("5xx") || (c.Fetch ?? "").Contains("SERVER")) return "Google couldn't load the page (server error). Check the page opens and is fast.";
            return string.IsNullOrEmpty(c.Coverage) ? "Not indexed. Press Request indexing in Search Console." : $"Not indexed: {c.Coverage}.";
        }
    }
}
