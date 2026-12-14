using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One page's speed on a phone, from Google PageSpeed Insights (lab test, and real visitors' figures when Google has them).</summary>
    public sealed class SpeedResult
    {
        public string Path { get; set; } = "/";
        public int? Score { get; set; }
        /// <summary>Lab figures: largest content shown (ms), layout shift, total blocking time (ms).</summary>
        public double? Lcp { get; set; }
        public double? Cls { get; set; }
        public double? Tbt { get; set; }
        /// <summary>Real visitors over 28 days (Chrome UX Report), when there are enough of them: FAST | AVERAGE | SLOW.</summary>
        public string? Field { get; set; }
        public double? FieldLcp { get; set; }
        public double? FieldInp { get; set; }
        public double? FieldCls { get; set; }
        public List<string> Fixes { get; set; } = new();
        public string? Error { get; set; }
    }

    public sealed class SpeedReport
    {
        public DateTime? At { get; set; }
        public bool Running { get; set; }
        public DateTime? StartedAt { get; set; }
        public string? Error { get; set; }
        public List<SpeedResult> Items { get; set; } = new();
    }

    /// <summary>
    /// Phase 3 of the SEO engine: how fast Dr Noori's main pages load on a phone, checked every Monday (or on demand) with
    /// Google's PageSpeed Insights. Works without a key at a low daily limit; a key raises the limit.
    /// </summary>
    public class SeoSpeed
    {
        public const string Key = "seo.speed", ApiKey = "seo.pagespeedKey";
        private const int MaxPages = 15;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private static readonly string[] Always = { "/", "/services/urologist-in-purnia", "/doctors/dr-md-taquedis-noori", "/services/kidney-stone-treatment-in-purnia", "/contact" };

        private readonly IAppSettings _app;
        private readonly IHttpClientFactory _http;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SeoSpeed> _log;

        public SeoSpeed(IAppSettings app, IHttpClientFactory http, IServiceScopeFactory scopes, ILogger<SeoSpeed> log) { _app = app; _http = http; _scopes = scopes; _log = log; }

        public SpeedReport Read()
        {
            var raw = _app.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new SpeedReport();
            try { return JsonSerializer.Deserialize<SpeedReport>(raw, Json) ?? new SpeedReport(); } catch (JsonException) { return new SpeedReport(); }
        }
        public bool HasKey => !string.IsNullOrWhiteSpace(_app.Get(ApiKey));

        private Task SaveAsync(SpeedReport r, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(r, Json) }, Array.Empty<string>(), by, ct);

        public Task SaveKeyAsync(string? key, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [ApiKey] = string.IsNullOrWhiteSpace(key) ? "" : key.Trim() }, new[] { ApiKey }, by, ct);

        /// <summary>Starts a check in the background (it takes a few minutes). False when one is already running.</summary>
        public async Task<bool> StartAsync(string by, CancellationToken ct)
        {
            var r = Read();
            if (r.Running && r.StartedAt > DateTime.UtcNow.AddMinutes(-20)) return false;
            r.Running = true; r.StartedAt = DateTime.UtcNow;
            await SaveAsync(r, by, ct);
            _ = Task.Run(async () =>
            {
                using var scope = _scopes.CreateScope();
                try { await scope.ServiceProvider.GetRequiredService<SeoSpeed>().RunAsync(by, CancellationToken.None); }
                catch (Exception ex) { _log.LogWarning(ex, "Page speed check failed"); }
            });
            return true;
        }

        /// <summary>The pages to test: Dr Noori's main pages, then the pages Google shows most.</summary>
        private async Task<List<string>> PagesAsync(CancellationToken ct)
        {
            var list = new List<string>(Always);
            try
            {
                using var scope = _scopes.CreateScope();
                var (gsc, err) = await scope.ServiceProvider.GetRequiredService<SiteInsights>().PagesAsync(ct);
                if (err == null) list.AddRange(gsc.OrderByDescending(p => p.Impressions).Select(p => p.Path));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogInformation(ex, "Page speed: no Search Console pages"); }
            var raw = _app.Get(SeoEngine.CrawlKey);
            SeoCrawl crawl;
            try { crawl = string.IsNullOrWhiteSpace(raw) ? new SeoCrawl() : JsonSerializer.Deserialize<SeoCrawl>(raw, Json) ?? new SeoCrawl(); } catch (JsonException) { crawl = new SeoCrawl(); }
            var live = crawl.Pages.Where(p => p.Status == 200 && !p.NoIndex && !p.Hidden).Select(p => p.Path).ToHashSet();
            return list.Where(p => live.Count == 0 || live.Contains(p)).Distinct().Take(MaxPages).ToList();
        }

        public async Task RunAsync(string by, CancellationToken ct)
        {
            var site = SiteConfig.Load(_app).SiteUrl?.TrimEnd('/');
            var report = new SpeedReport { StartedAt = DateTime.UtcNow };
            if (string.IsNullOrEmpty(site)) { report.Error = "The website address isn't set (Manage website → Setup)."; report.At = DateTime.UtcNow; await SaveAsync(report, by, ct); return; }
            var key = _app.Get(ApiKey);
            var client = _http.CreateClient("pagespeed");
            var pages = await PagesAsync(ct);
            using var gate = new SemaphoreSlim(3);
            var results = await Task.WhenAll(pages.Select(async path =>
            {
                await gate.WaitAsync(ct);
                try { return await TestAsync(client, site + path, path, key, ct); }
                finally { gate.Release(); }
            }));
            report.Items = results.ToList();
            if (report.Items.Count > 0 && report.Items.All(i => i.Error != null)) report.Error = report.Items[0].Error;
            report.At = DateTime.UtcNow;
            await SaveAsync(report, by, ct);
        }

        private static async Task<SpeedResult> TestAsync(HttpClient client, string url, string path, string? key, CancellationToken ct)
        {
            var r = new SpeedResult { Path = path };
            var api = $"https://www.googleapis.com/pagespeedonline/v5/runPagespeed?url={Uri.EscapeDataString(url)}&strategy=mobile&category=performance"
                + (string.IsNullOrWhiteSpace(key) ? "" : "&key=" + Uri.EscapeDataString(key));
            try
            {
                using var res = await client.GetAsync(api, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode)
                {
                    r.Error = (int)res.StatusCode == 429 ? "Google's free daily limit for speed tests was reached. A PageSpeed key raises it." : $"Google said {(int)res.StatusCode}.";
                    return r;
                }
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.TryGetProperty("lighthouseResult", out var lh))
                {
                    if (lh.TryGetProperty("categories", out var cats) && cats.TryGetProperty("performance", out var perf) && perf.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number)
                        r.Score = (int)Math.Round(sc.GetDouble() * 100);
                    if (lh.TryGetProperty("audits", out var audits))
                    {
                        double? Num(string id) => audits.TryGetProperty(id, out var a) && a.TryGetProperty("numericValue", out var v) && v.ValueKind == JsonValueKind.Number ? Math.Round(v.GetDouble(), 3) : null;
                        r.Lcp = Num("largest-contentful-paint"); r.Cls = Num("cumulative-layout-shift"); r.Tbt = Num("total-blocking-time");
                        // The biggest savings Lighthouse found, in its own short titles.
                        r.Fixes = audits.EnumerateObject()
                            .Where(a => a.Value.TryGetProperty("details", out var d) && d.TryGetProperty("type", out var t) && t.GetString() == "opportunity"
                                && d.TryGetProperty("overallSavingsMs", out var s) && s.ValueKind == JsonValueKind.Number && s.GetDouble() >= 300)
                            .OrderByDescending(a => a.Value.GetProperty("details").GetProperty("overallSavingsMs").GetDouble())
                            .Take(3).Select(a => a.Value.TryGetProperty("title", out var t) ? t.GetString() ?? a.Name : a.Name).ToList();
                    }
                }
                if (root.TryGetProperty("loadingExperience", out var le) && le.TryGetProperty("metrics", out var m))
                {
                    r.Field = le.TryGetProperty("overall_category", out var oc) ? oc.GetString() : null;
                    double? P(string id) => m.TryGetProperty(id, out var x) && x.TryGetProperty("percentile", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
                    r.FieldLcp = P("LARGEST_CONTENTFUL_PAINT_MS"); r.FieldInp = P("INTERACTION_TO_NEXT_PAINT");
                    var cls = P("CUMULATIVE_LAYOUT_SHIFT_SCORE"); r.FieldCls = cls == null ? null : cls / 100.0;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                r.Error = ex is TaskCanceledException ? "Google took too long to test this page." : "Could not reach Google's speed test.";
            }
            return r;
        }

        /// <summary>Pages that are slow on phones, for the to-do list.</summary>
        public static IEnumerable<SpeedResult> Slow(SpeedReport r) =>
            r.Items.Where(i => i.Error == null && (i.Field == "SLOW" || i.Score is < 50 || i.Lcp > 4000));
    }
}
