using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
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
    // ───────────────────────────── Crawl ─────────────────────────────

    /// <summary>What one page of the website looked like when NexMarket fetched it.</summary>
    public sealed class SeoPage
    {
        public string Path { get; set; } = "/";
        public int Status { get; set; }
        public string? RedirectTo { get; set; }
        public string? Title { get; set; }
        public string? Description { get; set; }
        public int H1 { get; set; }
        public string? Canonical { get; set; }
        public bool NoIndex { get; set; }
        public string? Lang { get; set; }
        public List<string> Schema { get; set; } = new();
        public int Images { get; set; }
        public int ImagesNoAlt { get; set; }
        public int Words { get; set; }
        public List<string> LinksOut { get; set; } = new();
        public int LinksIn { get; set; }
        public List<string> BrokenLinks { get; set; } = new();
        public List<string> Towns { get; set; } = new();
        /// <summary>The page's h2 and h3 headings and its FAQ questions (FAQPage structured data): the questions it answers.</summary>
        public List<string> Headings { get; set; } = new();
        public bool InSitemap { get; set; }
        public bool Hidden { get; set; }
        public List<string> Issues { get; set; } = new();
    }

    public sealed class SeoCrawl
    {
        public DateTime? At { get; set; }
        public string? Site { get; set; }
        public string? Error { get; set; }
        public bool RobotsOk { get; set; } = true;
        public string? RobotsNote { get; set; }
        public int SitemapCount { get; set; }
        public List<string> SitemapBroken { get; set; } = new();
        public List<SeoPage> Pages { get; set; } = new();
    }

    /// <summary>One search family followed week by week (every search containing all its words).</summary>
    public sealed class SeoTarget
    {
        public string Label { get; set; } = "";
        public string Match { get; set; } = "";
        public string Town { get; set; } = "";
    }

    public sealed record SeoWeek(string Week, double Impressions, double Clicks, double? Position);
    public sealed record SeoTargetRanks(SeoTarget Target, List<SeoWeek> Weeks, List<string> TopSearches);
    public sealed record SeoScorePart(string Key, string Label, double Score, int Max, bool Measured, string Note);
    public sealed record SeoTodo(string Key, string Area, string Title, string Why, string Who, int Priority, string? Path, Guid? ItemId, string? Card);
    public sealed record SeoAlert(string Kind, string Text, string Tone);

    /// <summary>
    /// The SEO engine for Dr Noori: crawls the website daily (status, titles, descriptions, headings, canonical, noindex,
    /// structured data, images, internal links, sitemap and robots.txt), follows target searches week by week from
    /// Search Console data already stored, and turns everything into a score, one to-do list and alerts.
    /// </summary>
    public class SeoEngine
    {
        public const string CrawlKey = "seo.crawl";
        public const string TargetsKey = "seo.targets";
        public const string DoneKey = "seo.done";
        private const int MaxPages = 150;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        /// <summary>Towns worth naming on pages, with the spellings people use.</summary>
        public static readonly (string Town, string[] Words)[] Towns =
        {
            ("Purnia", new[] { "purnia", "purnea", "पूर्णिया", "पूर्णियाँ" }), ("Kishanganj", new[] { "kishanganj", "किशनगंज" }),
            ("Araria", new[] { "araria", "अररिया" }), ("Katihar", new[] { "katihar", "कटिहार" }), ("Madhepura", new[] { "madhepura", "मधेपुरा" }),
            ("Forbesganj", new[] { "forbesganj", "फारबिसगंज" }), ("Raiganj", new[] { "raiganj", "रायगंज", "রায়গঞ্জ" }),
            ("Islampur", new[] { "islampur", "इस्लामपुर" }), ("Uttar Dinajpur", new[] { "uttar dinajpur", "उत्तर दिनाजपुर", "উত্তর দিনাজপুর" }),
            ("Malda", new[] { "malda", "english bazar", "मालदा", "মালদা" }), ("Saharsa", new[] { "saharsa", "सहरसा" }),
        };

        public static readonly List<SeoTarget> DefaultTargets = new()
        {
            new() { Label = "Dr Taquedis Noori (name)", Match = "noori", Town = "Name" },
            new() { Label = "urologist in Purnia", Match = "urolog purnia", Town = "Purnia" },
            new() { Label = "urologist near me, Purnia", Match = "urolog near purnia", Town = "Purnia" },
            new() { Label = "urology doctor, Purnia", Match = "urolog doctor purnia", Town = "Purnia" },
            new() { Label = "kidney stone, Purnia", Match = "stone purnia", Town = "Purnia" },
            new() { Label = "kidney specialist, Purnia", Match = "kidney purnia", Town = "Purnia" },
            new() { Label = "nephrologist, Purnia", Match = "nephrolog purnia", Town = "Purnia" },
            new() { Label = "pathri (Hindi), Purnia", Match = "pathri", Town = "Purnia" },
            new() { Label = "prostate", Match = "prostat", Town = "Any" },
            new() { Label = "urine infection / burning", Match = "urine", Town = "Any" },
            new() { Label = "andrologist", Match = "androlog", Town = "Any" },
            new() { Label = "circumcision", Match = "circumcis", Town = "Any" },
            new() { Label = "hydrocele", Match = "hydrocele", Town = "Any" },
            new() { Label = "urologist near me", Match = "urolog near", Town = "Any" },
            new() { Label = "urologist (any)", Match = "urolog", Town = "Any" },
            new() { Label = "urologist Kishanganj", Match = "urolog kishanganj", Town = "Kishanganj" },
            new() { Label = "urologist Araria", Match = "urolog araria", Town = "Araria" },
            new() { Label = "urologist Forbesganj", Match = "urolog forbesganj", Town = "Araria" },
            new() { Label = "urologist Katihar", Match = "urolog katihar", Town = "Katihar" },
            new() { Label = "urologist Madhepura", Match = "urolog madhepura", Town = "Madhepura" },
            new() { Label = "urologist Saharsa", Match = "urolog saharsa", Town = "Saharsa" },
            new() { Label = "urologist Raiganj", Match = "urolog raiganj", Town = "Uttar Dinajpur" },
            new() { Label = "urologist Islampur", Match = "urolog islampur", Town = "Uttar Dinajpur" },
            new() { Label = "urologist Malda", Match = "urolog malda", Town = "Malda" },
            new() { Label = "urologist Siliguri / Darjeeling", Match = "urolog siliguri", Town = "Darjeeling" },
            new() { Label = "यूरोलॉजिस्ट (Hindi)", Match = "यूरोलॉजिस्ट", Town = "Any" },
            new() { Label = "मूत्र रोग (Hindi)", Match = "मूत्र", Town = "Any" },
            new() { Label = "Ayushman card", Match = "ayushman", Town = "Any" },
            new() { Label = "RIRS / TURP / cystoscopy", Match = "rirs|turp|cystoscop|टर्प", Town = "Any" },
        };

        private static readonly Dictionary<string, string> Alias = new()
        {
            ["purnea"] = "purnia", ["purniya"] = "purnia", ["purnia"] = "purnia", ["पूर्णिया"] = "purnia", ["पूर्णियाँ"] = "purnia",
            ["patthar"] = "pathri", ["pathar"] = "pathri", ["pathari"] = "pathri", ["पथरी"] = "pathri", ["पथ्थर"] = "pathri",
            ["urine"] = "urine", ["peshab"] = "urine", ["pesab"] = "urine", ["पेशाब"] = "urine", ["mutra"] = "मूत्र",
        };

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly IHttpClientFactory _http;
        private readonly SiteIndexing _indexing;
        private readonly SiteInsights _insights;
        private readonly SeoListing _listing;
        private readonly SeoAuthority _authority;
        private readonly SeoQuestions _questions;
        private readonly ILogger<SeoEngine> _log;

        public SeoEngine(IMarketingDbContext db, IAppSettings app, IHttpClientFactory http, SiteIndexing indexing, SiteInsights insights, SeoListing listing, SeoAuthority authority, SeoQuestions questions, ILogger<SeoEngine> log)
        {
            _questions = questions;
            _db = db; _app = app; _http = http; _indexing = indexing; _insights = insights; _listing = listing; _authority = authority; _log = log;
        }

        private T Load<T>(string key, Func<T> empty)
        {
            var raw = _app.Get(key);
            if (string.IsNullOrWhiteSpace(raw)) return empty();
            try { return JsonSerializer.Deserialize<T>(raw, Json) ?? empty(); } catch (JsonException) { return empty(); }
        }
        private Task Save(string key, object value, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [key] = JsonSerializer.Serialize(value, Json) }, Array.Empty<string>(), by, ct);

        public SeoCrawl ReadCrawl() => Load(CrawlKey, () => new SeoCrawl());
        public static SeoCrawl ReadCrawlFrom(IAppSettings app)
        {
            var raw = app.Get(CrawlKey);
            if (string.IsNullOrWhiteSpace(raw)) return new SeoCrawl();
            try { return JsonSerializer.Deserialize<SeoCrawl>(raw, Json) ?? new SeoCrawl(); } catch (JsonException) { return new SeoCrawl(); }
        }
        public List<SeoTarget> Targets()
        {
            var t = Load<List<SeoTarget>>(TargetsKey, () => new());
            if (t.Count > 0) return t;
            if (OrgText.IsFirst) return DefaultTargets;
            // Another organisation starts with its doctor's name only; the team adds the searches it wants to win.
            var names = PracticeProfile.Current;
            return names.NameMark == null ? new() : new() { new() { Label = $"{names.Doctor} (name)", Match = names.NameMark.ToLowerInvariant(), Town = "Name" } };
        }
        public Task SaveTargetsAsync(List<SeoTarget> t, string by, CancellationToken ct) => Save(TargetsKey, t, by, ct);
        public Dictionary<string, DateTime> Done() => Load(DoneKey, () => new Dictionary<string, DateTime>());
        public async Task MarkDoneAsync(string key, string by, CancellationToken ct)
        {
            var d = Done().Where(x => x.Value > DateTime.UtcNow.AddDays(-30)).ToDictionary(x => x.Key, x => x.Value);
            d[key] = DateTime.UtcNow;
            await Save(DoneKey, d, by, ct);
        }

        // ── Page parsing (pure, tested) ──

        private static readonly RegexOptions RX = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled;
        private static readonly Regex TitleRx = new(@"<title[^>]*>(.*?)</title>", RX);
        private static readonly Regex MetaRx = new(@"<meta\s[^>]*>", RX);
        private static readonly Regex LinkTagRx = new(@"<link\s[^>]*>", RX);
        private static readonly Regex AttrRx = new(@"([a-zA-Z:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RX);
        private static readonly Regex H1Rx = new(@"<h1[\s>]", RX);
        private static readonly Regex ImgRx = new(@"<img\s[^>]*>", RX);
        private static readonly Regex HrefRx = new(@"<a\s[^>]*href\s*=\s*(?:""([^""]*)""|'([^']*)')", RX);
        private static readonly Regex LdRx = new(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>", RX);
        private static readonly Regex HtmlLangRx = new(@"<html[^>]*\blang\s*=\s*[""']([^""']+)[""']", RX);
        private static readonly Regex StripRx = new(@"<script.*?</script>|<style.*?</style>|<[^>]+>", RX);
        private static readonly Regex WordRx = new(@"[\p{L}\p{M}]+", RegexOptions.Compiled);
        private static readonly Regex HeadingRx = new(@"<h[23][^>]*>(.*?)</h[23]>", RX);

        private static Dictionary<string, string> Attrs(string tag) =>
            AttrRx.Matches(tag).GroupBy(m => m.Groups[1].Value.ToLowerInvariant()).ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Success ? g.First().Groups[2].Value : g.First().Groups[3].Value));

        /// <summary>Reads the parts of a page that matter for search. Links are returned as site paths.</summary>
        public static SeoPage Parse(string path, string html, string siteHost)
        {
            var p = new SeoPage { Path = path };
            var t = TitleRx.Match(html);
            if (t.Success) p.Title = WebUtility.HtmlDecode(Regex.Replace(t.Groups[1].Value, @"\s+", " ")).Trim();
            foreach (Match m in MetaRx.Matches(html))
            {
                var a = Attrs(m.Value);
                var name = (a.GetValueOrDefault("name") ?? a.GetValueOrDefault("property") ?? "").ToLowerInvariant();
                var content = a.GetValueOrDefault("content");
                if (name == "description") p.Description = content?.Trim();
                if (name is "robots" or "googlebot" && content != null && content.Contains("noindex", StringComparison.OrdinalIgnoreCase)) p.NoIndex = true;
            }
            foreach (Match m in LinkTagRx.Matches(html))
            {
                var a = Attrs(m.Value);
                if ((a.GetValueOrDefault("rel") ?? "").Equals("canonical", StringComparison.OrdinalIgnoreCase)) p.Canonical = a.GetValueOrDefault("href");
            }
            var lang = HtmlLangRx.Match(html);
            if (lang.Success) p.Lang = lang.Groups[1].Value;
            p.H1 = H1Rx.Matches(html).Count;
            foreach (Match m in ImgRx.Matches(html))
            {
                p.Images++;
                var a = Attrs(m.Value);
                // alt="" is the correct way to mark a decorative picture (screen readers skip it), so only a missing alt counts.
                if (!a.ContainsKey("alt")) p.ImagesNoAlt++;
            }
            foreach (Match m in LdRx.Matches(html))
            {
                try
                {
                    using var doc = JsonDocument.Parse(m.Groups[1].Value.Trim());
                    CollectTypes(doc.RootElement, p.Schema);
                    CollectQuestions(doc.RootElement, p.Headings);
                }
                catch (JsonException) { p.Schema.Add("(broken JSON-LD)"); }
            }
            p.Schema = p.Schema.Distinct().ToList();
            foreach (Match m in HeadingRx.Matches(html))
            {
                var h = WebUtility.HtmlDecode(Regex.Replace(StripRx.Replace(m.Groups[1].Value, " "), @"\s+", " ")).Trim();
                if (h.Length >= 3 && h.Length <= 200) p.Headings.Add(h);
            }
            p.Headings = p.Headings.Distinct().Take(80).ToList();
            var links = new HashSet<string>();
            foreach (Match m in HrefRx.Matches(html))
            {
                var href = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
                if (href.Length == 0 || href.StartsWith('#') || href.StartsWith("mailto:") || href.StartsWith("tel:") || href.StartsWith("javascript:") || href.StartsWith("whatsapp:")) continue;
                if (href.StartsWith("//")) href = "https:" + href;
                if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(href, UriKind.Absolute, out var u))
                {
                    if (!u.Host.Equals(siteHost, StringComparison.OrdinalIgnoreCase) && !u.Host.Equals("www." + siteHost, StringComparison.OrdinalIgnoreCase)
                        && !("www." + u.Host).Equals(siteHost, StringComparison.OrdinalIgnoreCase)) continue;
                    href = u.AbsolutePath;
                }
                else if (!href.StartsWith('/')) continue;
                var clean = SiteInsights.PathOf(href);
                if (clean.StartsWith("/_next") || clean.StartsWith("/api/") || Regex.IsMatch(clean, @"\.(png|jpe?g|webp|gif|svg|pdf|ico|xml|txt|js|css)$")) continue;
                links.Add(clean);
            }
            links.Remove(path);
            p.LinksOut = links.OrderBy(x => x).ToList();
            var text = WebUtility.HtmlDecode(StripRx.Replace(html, " "));
            p.Words = WordRx.Matches(text).Count;
            var low = text.ToLowerInvariant();
            p.Towns = Towns.Where(t2 => t2.Words.Any(w => low.Contains(w))).Select(t2 => t2.Town).ToList();
            return p;
        }

        /// <summary>The "name" of every Question in the page's structured data (an FAQPage's questions).</summary>
        private static void CollectQuestions(JsonElement e, List<string> into)
        {
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) CollectQuestions(x, into); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            if (e.TryGetProperty("@type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "Question"
                && e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString()))
                into.Add(n.GetString()!.Trim());
            foreach (var prop in e.EnumerateObject()) if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) CollectQuestions(prop.Value, into);
        }

        private static void CollectTypes(JsonElement e, List<string> into)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var prop in e.EnumerateObject())
                    {
                        if (prop.Name == "@type")
                        {
                            if (prop.Value.ValueKind == JsonValueKind.String) into.Add(prop.Value.GetString()!);
                            else if (prop.Value.ValueKind == JsonValueKind.Array) into.AddRange(prop.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                        }
                        else CollectTypes(prop.Value, into);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var x in e.EnumerateArray()) CollectTypes(x, into);
                    break;
            }
        }

        /// <summary>The structured data a page of this kind should carry; null when nothing particular is expected.</summary>
        public static (string Label, string[] Any)? ExpectedSchema(string path) => path switch
        {
            "/" => ("Hospital or MedicalClinic", new[] { "Hospital", "MedicalClinic", "MedicalOrganization", "MedicalBusiness" }),
            "/faqs" => ("FAQPage", new[] { "FAQPage" }),
            _ when path.StartsWith("/doctors/") => ("Physician", new[] { "Physician" }),
            _ when path.StartsWith("/blogs/") => ("MedicalWebPage or Article", new[] { "MedicalWebPage", "Article", "BlogPosting", "MedicalScholarlyArticle" }),
            _ when path.StartsWith("/services/") => ("MedicalWebPage or MedicalProcedure", new[] { "MedicalWebPage", "MedicalProcedure", "MedicalTherapy", "Service", "MedicalSpecialty" }),
            _ when path.StartsWith("/areas/") => ("MedicalWebPage with the doctor and the town", new[] { "MedicalWebPage", "Physician", "MedicalClinic", "Hospital" }),
            _ => null,
        };

        /// <summary>Pages the website keeps out of Google on purpose (noindex, not in the sitemap).</summary>
        public static readonly HashSet<string> KeptOut = new(StringComparer.OrdinalIgnoreCase) { "/privacy-policy", "/terms", "/sitemap", "/404" };

        /// <summary>The issues on one page, in plain words.</summary>
        public static List<string> IssuesOf(SeoPage p, string site)
        {
            var i = new List<string>();
            if (p.Hidden) { if (!p.NoIndex && p.Status == 200) i.Add("Must stay out of Google but has no noindex tag"); return i; }
            if (p.Status == 404) { i.Add("Page not found (404)"); return i; }
            if (p.Status >= 500) { i.Add($"Server error ({p.Status})"); return i; }
            if (p.Status == 0) { i.Add("Couldn't load the page"); return i; }
            if (p.RedirectTo != null) { i.Add($"Redirects to {p.RedirectTo}; link to that address instead"); return i; }
            // Legal and utility pages the website keeps out of Google on purpose: nothing to fix.
            if (p.NoIndex && KeptOut.Contains(p.Path)) return i;
            if (p.NoIndex) i.Add("Has a noindex tag, so Google leaves it out");
            if (string.IsNullOrWhiteSpace(p.Title)) i.Add("No title");
            else if (p.Title.Length > 65) i.Add($"Title is {p.Title.Length} characters; Google shows about 60");
            if (string.IsNullOrWhiteSpace(p.Description)) i.Add("No description for Google");
            else if (p.Description.Length < 70) i.Add($"Description is short ({p.Description.Length} characters)");
            else if (p.Description.Length > 165) i.Add($"Description is {p.Description.Length} characters; Google shows about 155");
            if (p.H1 == 0) i.Add("No main heading (H1)");
            else if (p.H1 > 1) i.Add($"{p.H1} main headings (H1); keep one");
            if (string.IsNullOrWhiteSpace(p.Canonical)) i.Add("No canonical address");
            else if (!SiteInsights.PathOf(p.Canonical).Equals(p.Path, StringComparison.OrdinalIgnoreCase)) i.Add($"Canonical points to {SiteInsights.PathOf(p.Canonical)}");
            var want = ExpectedSchema(p.Path);
            if (p.Schema.Contains("(broken JSON-LD)")) i.Add("Structured data has a JSON error");
            if (want is { } w && !p.Schema.Any(s => w.Any.Contains(s))) i.Add($"Missing structured data: {w.Label}");
            else if (want == null && p.Schema.Count == 0) i.Add("No structured data");
            if (p.ImagesNoAlt > 0) i.Add($"{p.ImagesNoAlt} of {p.Images} images have no alt text");
            if (p.Words < 250 && (p.Path.StartsWith("/blogs/") || p.Path.StartsWith("/services/") || p.Path.StartsWith("/areas/"))) i.Add($"Thin page ({p.Words} words)");
            if (p.LinksIn == 0 && p.Path != "/") i.Add("No other page links to it");
            if (p.BrokenLinks.Count > 0) i.Add($"Links to {p.BrokenLinks.Count} broken page(s): {string.Join(", ", p.BrokenLinks.Take(3))}");
            if (!p.InSitemap) i.Add("Not in the sitemap");
            if ((p.Path.StartsWith("/services/") || p.Path == "/" || p.Path.StartsWith("/doctors/")) && p.Towns.Count < 2) i.Add("Names fewer than two of the towns served");
            return i;
        }

        // ── Crawl ──

        public async Task<SeoCrawl> CrawlAsync(string by, CancellationToken ct)
        {
            var g = GoogleConfig.Load(_app);
            var site = SiteIndexing.SiteOf(SiteConfig.Load(_app), g);
            var crawl = new SeoCrawl { At = DateTime.UtcNow, Site = site };
            if (site == null) { crawl.Error = "The website's address isn't set (Manage website → Setup)."; return crawl; }
            var host = new Uri(site).Host;
            var client = _http.CreateClient("seo-crawl");

            async Task<(int Status, string? Body, string? FinalPath)> Fetch(string path)
            {
                try
                {
                    using var res = await client.GetAsync(site + path, ct);
                    var final = res.RequestMessage?.RequestUri is Uri u && u.Host.EndsWith(host.Replace("www.", ""), StringComparison.OrdinalIgnoreCase) ? SiteInsights.PathOf(u.AbsolutePath) : null;
                    var type = res.Content.Headers.ContentType?.MediaType ?? "";
                    var body = type.Contains("html") || type.Contains("xml") || type.Contains("text") ? await res.Content.ReadAsStringAsync(ct) : null;
                    return ((int)res.StatusCode, body, final);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException) { return (0, null, null); }
            }

            // robots.txt
            var (rs, robots, _) = await Fetch("/robots.txt");
            if (rs == 200 && robots != null)
            {
                var blocksAll = Regex.IsMatch(robots, @"user-agent:\s*\*[^u]*?disallow:\s*/\s*($|\n)", RegexOptions.IgnoreCase);
                crawl.RobotsOk = !blocksAll;
                crawl.RobotsNote = blocksAll ? "robots.txt blocks Google from the whole site." : !robots.Contains("sitemap", StringComparison.OrdinalIgnoreCase) ? "robots.txt doesn't point to the sitemap." : null;
            }
            else crawl.RobotsNote = "No robots.txt found.";

            // Sitemap
            var sitemap = new HashSet<string>();
            var (ss, smXml, _) = await Fetch("/sitemap.xml");
            if (ss == 200 && smXml != null)
                foreach (Match m in Regex.Matches(smXml, @"<loc>\s*([^<\s]+)\s*</loc>", RegexOptions.IgnoreCase))
                    if (Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u)) sitemap.Add(SiteInsights.PathOf(u.AbsolutePath));
            crawl.SitemapCount = sitemap.Count;
            if (ss != 200) crawl.RobotsNote = (crawl.RobotsNote == null ? "" : crawl.RobotsNote + " ") + "No sitemap.xml found.";

            // Pages: the sitemap, every published page, then links found, up to the limit.
            var items = await _db.SiteContents.AsNoTracking().Where(c => !c.Archived && c.Published != null).ToListAsync(ct);
            var live = items.Select(c => WebsiteController.PathOf(c, SiteRules.Parse(c.Data))).Where(x => x != null).Select(x => x!);
            var queue = new Queue<string>(new[] { "/" }.Concat(sitemap).Concat(live).Concat(SiteIndexing.Hidden).Distinct());
            var seen = new HashSet<string>(queue);
            var pages = new Dictionary<string, SeoPage>();
            while (queue.Count > 0 && pages.Count < MaxPages)
            {
                var path = queue.Dequeue();
                var (status, body, final) = await Fetch(path);
                // A video, picture or PDF the pages link to is not a page.
                if (status == 200 && body == null) continue;
                var hidden = SiteIndexing.Hidden.Contains(path);
                var page = body != null && status == 200 ? Parse(path, body, host) : new SeoPage { Path = path };
                page.Status = status; page.Hidden = hidden; page.InSitemap = sitemap.Contains(path);
                if (status == 200 && final != null && final != path) page.RedirectTo = final;
                pages[path] = page;
                if (!hidden && status == 200 && page.RedirectTo == null)
                    foreach (var l in page.LinksOut.Where(l => seen.Add(l))) queue.Enqueue(l);
                await Task.Delay(100, ct);
            }

            foreach (var p in pages.Values)
            {
                p.LinksIn = pages.Values.Count(o => o != p && !o.Hidden && o.LinksOut.Contains(p.Path));
                p.BrokenLinks = p.LinksOut.Where(l => pages.TryGetValue(l, out var t) && (t.Status == 404 || t.Status >= 500)).ToList();
            }
            crawl.SitemapBroken = sitemap.Where(s => pages.TryGetValue(s, out var t) && t.Status != 200).ToList();
            foreach (var p in pages.Values) p.Issues = IssuesOf(p, site);
            crawl.Pages = pages.Values.OrderByDescending(p => p.Issues.Count).ThenBy(p => p.Path).ToList();
            await Save(CrawlKey, crawl, by, ct);
            return crawl;
        }

        // ── Ranks ──

        private static string Norm(string w) => Alias.TryGetValue(w, out var a) ? a : w;
        /// <summary>One spelling for words people write several ways (purnea → purnia, pathar → pathri, peshab → urine).</summary>
        public static string Canonical(string w) => Norm(w);

        /// <summary>Whether a search belongs to a target: every word of one of the target's alternatives (split by |) starts a word of the search.</summary>
        public static bool Matches(SeoTarget t, string query)
        {
            var words = Regex.Split(query.ToLowerInvariant(), @"[^\p{L}\p{M}\p{N}]+").Where(w => w.Length > 0).Select(Norm).ToList();
            foreach (var alt in t.Match.ToLowerInvariant().Split('|'))
            {
                var need = alt.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Norm).ToList();
                if (need.Count > 0 && need.All(n => words.Any(w => w.StartsWith(n, StringComparison.Ordinal)))) return true;
            }
            return false;
        }

        /// <summary>Monday of the week a date falls in.</summary>
        public static DateOnly WeekOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

        public async Task<List<SeoTargetRanks>> RanksAsync(int weeks, CancellationToken ct)
        {
            var last = AttendanceService.TodayIst.AddDays(-3);
            var firstWeek = WeekOf(last).AddDays(-7 * (weeks - 1));
            var start = firstWeek.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var rows = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Source == "gsc" && m.Dimension.StartsWith("query:") && m.Date >= firstWeek && m.Date <= last)
                .Select(m => new { m.Date, m.Dimension, m.Metric, m.Value }).ToListAsync(ct);
            var byQuery = rows.GroupBy(r => r.Dimension[6..]).ToList();
            var targets = Targets();
            var list = new List<SeoTargetRanks>();
            foreach (var t in targets)
            {
                var mine = byQuery.Where(q => Matches(t, q.Key)).ToList();
                var series = new List<SeoWeek>();
                for (var w = firstWeek; w <= WeekOf(last); w = w.AddDays(7))
                {
                    var end = w.AddDays(6);
                    double impr = 0, clicks = 0, posx = 0;
                    foreach (var q in mine)
                        foreach (var r in q.Where(r => r.Date >= w && r.Date <= end))
                        {
                            if (r.Metric == "impressions") impr += (double)r.Value;
                            else if (r.Metric == "clicks") clicks += (double)r.Value;
                            else if (r.Metric == "position_x_impr") posx += (double)r.Value;
                        }
                    series.Add(new SeoWeek(w.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), impr, clicks, impr > 0 ? Math.Round(posx / impr, 1) : null));
                }
                var top = mine.Select(q => (Q: q.Key, I: q.Where(r => r.Metric == "impressions" && r.Date >= last.AddDays(-27)).Sum(r => (double)r.Value)))
                    .Where(x => x.I > 0).OrderByDescending(x => x.I).Take(5).Select(x => x.Q).ToList();
                list.Add(new SeoTargetRanks(t, series, top));
            }
            return list;
        }

        // ── Score, to-dos and alerts ──

        public sealed record TodayResult(int Score, List<SeoScorePart> Parts, List<SeoTodo> Todos, List<SeoAlert> Alerts, object Trend, DateTime? CrawledAt, DateTime? IndexedAt);

        public async Task<TodayResult> TodayAsync(CancellationToken ct)
        {
            var crawl = ReadCrawl();
            var idx = _indexing.Read();
            var parts = new List<SeoScorePart>();
            var todos = new List<SeoTodo>();
            var alerts = new List<SeoAlert>();
            var items = await _db.SiteContents.AsNoTracking().Where(c => !c.Archived && c.Published != null).ToListAsync(ct);
            var itemByPath = items.Select(c => (c, Path: WebsiteController.PathOf(c, SiteRules.Parse(c.Data)))).Where(x => x.Path != null)
                .GroupBy(x => x.Path!).ToDictionary(g => g.Key, g => g.First().c.Id);
            Guid? ItemOf(string path) => itemByPath.TryGetValue(path, out var id) ? id : null;

            // Indexing (15)
            var idxPages = idx.Items.Where(i => i.State is "indexed" or "not_indexed").ToList();
            if (idxPages.Count > 0)
            {
                var share = (double)idxPages.Count(i => i.State == "indexed") / idxPages.Count;
                parts.Add(new("indexing", "Pages in Google", Math.Round(15 * share, 1), 15, true, $"{idxPages.Count(i => i.State == "indexed")} of {idxPages.Count} pages are in Google."));
                foreach (var i in idx.Items.Where(i => i.State == "not_indexed"))
                    todos.Add(new($"index:{i.Path}", "Indexing", $"Get {i.Path} into Google", SiteIndexing.Explain(i), "The team: Request indexing in Search Console; Claude: links to it", Weight(i.Path, 90), i.Path, ItemOf(i.Path), "#77"));
                foreach (var i in idx.Items.Where(i => i.State == "should_hide"))
                    todos.Add(new($"hide:{i.Path}", "Indexing", $"Take {i.Path} out of Google", SiteIndexing.Explain(i), "Developer", 85, i.Path, null, "#81"));
            }
            else parts.Add(new("indexing", "Pages in Google", 0, 15, false, "Not checked yet. Press Check all now in Search & results."));

            // Technical (15) and content (15), from the crawl
            var pages = crawl.Pages.Where(p => !p.Hidden).ToList();
            if (pages.Count > 0)
            {
                string[] techWords = { "404", "Server error", "Couldn't load", "Redirects", "noindex", "canonical", "Canonical", "broken", "sitemap" };
                var techOk = pages.Count(p => !p.Issues.Any(x => techWords.Any(w => x.Contains(w))));
                var tech = 15.0 * techOk / pages.Count;
                if (!crawl.RobotsOk) tech = 0;
                else if (crawl.RobotsNote != null) tech = Math.Max(0, tech - 3);
                parts.Add(new("technical", "Technical health", Math.Round(tech, 1), 15, true, $"{techOk} of {pages.Count} pages have no technical problem." + (crawl.RobotsNote != null ? " " + crawl.RobotsNote : "")));
                var contentScore = pages.Average(p => Math.Max(0, 6 - p.Issues.Count(x => !techWords.Any(w => x.Contains(w)))) / 6.0);
                parts.Add(new("content", "Page content", Math.Round(15 * contentScore, 1), 15, true, "Titles, descriptions, headings, structured data, images, links in and towns named."));
                if (!crawl.RobotsOk) todos.Add(new("robots", "Technical", "robots.txt blocks Google from the whole site", "Nothing on the site can be found until this is fixed.", "Developer", 100, "/robots.txt", null, "#81"));
                else if (crawl.RobotsNote != null) todos.Add(new("robots-note", "Technical", "Fix robots.txt and the sitemap", crawl.RobotsNote, "Developer", 50, "/robots.txt", null, "#81"));
                foreach (var b in crawl.SitemapBroken) todos.Add(new($"sitemap-broken:{b}", "Technical", $"Remove or fix {b} in the sitemap", "The sitemap lists a page that doesn't load.", "Developer", 55, b, null, "#81"));
                foreach (var p in crawl.Pages.Where(p => p.Hidden && p.Issues.Count > 0))
                    todos.Add(new($"noindex:{p.Path}", "Technical", $"Add noindex to {p.Path}", "This page must stay out of Google.", "Developer", 70, p.Path, null, "#81"));
                foreach (var p in pages)
                    foreach (var issue in p.Issues)
                    {
                        var (who, pri, card) = issue switch
                        {
                            _ when issue.Contains("404") || issue.Contains("Server error") || issue.Contains("Couldn't load") => ("Developer", 80, "#81"),
                            _ when issue.Contains("broken") => ("Claude (edit the page's links)", 65, "#79"),
                            _ when issue.StartsWith("No other page links") => ("Claude (add links from related pages)", 60, "#79"),
                            _ when issue.Contains("noindex") || issue.Contains("anonical") || issue.Contains("Redirects") => ("Developer", 60, "#81"),
                            _ when issue.Contains("structured data") || issue.Contains("Structured data") => ("Developer", 45, "#81"),
                            _ when issue.Contains("Title") || issue.Contains("title") || issue.Contains("escription") => ("Claude (website page edit)", 55, "#79"),
                            _ when issue.Contains("Thin page") || issue.Contains("towns") => ("Claude (website page edit)", 40, "#79"),
                            _ when issue.Contains("H1") => ("Developer", 35, "#81"),
                            _ when issue.Contains("alt text") => ("Developer", 25, "#81"),
                            _ when issue.Contains("sitemap") => ("Developer", 45, "#81"),
                            _ => ("Claude", 30, "#79"),
                        };
                        todos.Add(new($"page:{p.Path}:{Regex.Replace(issue, @"\d+", "n")}", "Pages", $"{p.Path}: {issue}", PageWhy(issue), who, Weight(p.Path, pri), p.Path, ItemOf(p.Path), card));
                    }
            }
            else
            {
                parts.Add(new("technical", "Technical health", 0, 15, false, "The site hasn't been checked yet. Press Check the website now."));
                parts.Add(new("content", "Page content", 0, 15, false, "Shows after the first check of the website."));
            }

            // Search Console: competing pages and almost-page-one
            try
            {
                var (gpages, err) = await _insights.PagesAsync(ct);
                if (err == null)
                {
                    var fixes = SiteFixes.Find(gpages, await _insights.QueryPagesAsync(ct));
                    foreach (var f in fixes.Where(f => f.Kind == "competing").Take(5))
                        todos.Add(new($"compete:{f.Query}", "Pages", $"One main page for “{f.Query}”", f.Detail, "Claude (#62)", 75, f.Path, ItemOf(f.Path), "#62"));
                    foreach (var f in fixes.Where(f => f.Kind is "almost" or "losing").Take(5))
                        todos.Add(new($"{f.Kind}:{f.Path}", "Pages", $"{f.Path}: {f.Title}", f.Detail, "Claude (website page edit)", f.Kind == "losing" ? 70 : 65, f.Path, ItemOf(f.Path), "#79"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "SEO: Search Console fixes failed"); }

            // Reviews (15)
            var reviews = await _db.GoogleReviews.AsNoTracking().Select(r => new { r.Stars, r.PostedAt, r.ReplyText }).ToListAsync(ct);
            if (reviews.Count > 0)
            {
                var rating = reviews.Average(r => r.Stars);
                var replied = (double)reviews.Count(r => r.ReplyText != null) / reviews.Count;
                var recent = reviews.Count(r => r.PostedAt >= DateTime.UtcNow.AddDays(-30));
                var score = 5 * Math.Clamp((rating - 3) / 2, 0, 1) + 5 * replied + 5 * Math.Min(recent / 10.0, 1);
                parts.Add(new("reviews", "Google reviews", Math.Round(score, 1), 15, true, $"{rating:0.0} stars from {reviews.Count}; {reviews.Count(r => r.ReplyText == null)} without a reply; {recent} new in 30 days."));
                var unanswered = reviews.Count(r => r.ReplyText == null);
                if (unanswered > 0) todos.Add(new("reviews-reply", "Google listing", $"Reply to {unanswered} reviews", "Replies show people the doctor is reachable; the 9 am job replies to 20 a day.", "Claude (daily job)", 50, null, null, "#42"));
                if (recent < 10) todos.Add(new("reviews-ask", "Google listing", "Ask more patients for a review", $"{recent} new reviews in 30 days. Fresh reviews help the map position; send a review request from the Google listing tab to people who came for a visit.", "The team", 45, null, null, "#80"));
                foreach (var r in reviews.Where(r => r.Stars <= 3 && r.ReplyText == null && r.PostedAt >= DateTime.UtcNow.AddDays(-30)).Take(3))
                    alerts.Add(new("review", $"A {r.Stars}-star review on {r.PostedAt:d MMM} has no reply yet.", "bad"));
            }
            else parts.Add(new("reviews", "Google reviews", 0, 15, false, "No reviews fetched yet."));

            // Google listing (15): the checklist from the Business Profile; activity drops become alerts
            var snap = _listing.Read();
            var checks = SeoListing.Checks(snap, await _listing.ReplyRateAsync(ct));
            var (lscore, lmeasured) = SeoListing.Score(checks);
            if (lmeasured)
            {
                parts.Add(new("listing", "Google listing", lscore, 15, true, $"{checks.Count(c => c.Ok)} of {checks.Count} listing items are in order (checked {snap.At:d MMM})."));
                foreach (var c in checks.Where(c => !c.Ok && c.Key is not "replies"))
                    todos.Add(new($"listing:{c.Key}", "Google listing", $"Listing: {c.Label}", $"{c.Detail}. {c.Fix}", c.Who, (int)Math.Round(40 + c.Weight * 15), null, null, "#80"));
            }
            else parts.Add(new("listing", "Google listing", 0, 15, false, snap.Error ?? "The listing hasn't been read yet. Press Read the listing now on the Google listing tab."));
            var to = AttendanceService.TodayIst.AddDays(-3);
            var gbp = await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "gbp" && m.Dimension == "" && m.Date > to.AddDays(-56) && m.Date <= to
                && (m.Metric == "calls" || m.Metric == "directions")).Select(m => new { m.Date, m.Metric, m.Value }).ToListAsync(ct);
            if (gbp.Count > 0)
            {
                double Sum(DateOnly a, DateOnly b, string metric) => gbp.Where(m => m.Date > a && m.Date <= b && m.Metric == metric).Sum(m => (double)m.Value);
                var calls7 = Sum(to.AddDays(-7), to, "calls"); var callsPrev = Sum(to.AddDays(-14), to.AddDays(-7), "calls");
                if (callsPrev >= 5 && calls7 <= callsPrev * 0.6) alerts.Add(new("calls", $"Calls from the Google listing fell to {calls7:0} last week from {callsPrev:0} the week before.", "bad"));
                var dir7 = Sum(to.AddDays(-7), to, "directions"); var dirPrev = Sum(to.AddDays(-14), to.AddDays(-7), "directions");
                if (dirPrev >= 5 && dir7 <= dirPrev * 0.6) alerts.Add(new("directions", $"Direction requests fell to {dir7:0} last week from {dirPrev:0}.", "bad"));
            }
            if (snap.HasGoogleUpdated) alerts.Add(new("listing", "Google changed something on the listing. Check its suggested edits in the Business Profile.", "warn"));

            // Map position by town (paid, phase 4b): drops since the run before
            foreach (var d in SeoMaps.Drops(Load(SeoMaps.RunsKey, () => new List<MapRun>())).Take(4)) alerts.Add(new("map", d, "bad"));

            // Speed on phones (part of technical health; checked on Mondays)
            var speed = Load(SeoSpeed.Key, () => new SpeedReport());
            foreach (var sp in SeoSpeed.Slow(speed).Take(5))
                todos.Add(new($"speed:{sp.Path}", "Technical", $"{sp.Path} loads slowly on phones",
                    $"Speed score {sp.Score?.ToString() ?? "–"} of 100" + (sp.Lcp != null ? $", main content after {sp.Lcp / 1000:0.0} s" : "") + (sp.Field == "SLOW" ? "; real visitors find it slow" : "")
                    + (sp.Fixes.Count > 0 ? ". Biggest fixes: " + string.Join("; ", sp.Fixes) : "") + ".", "Developer", 60, sp.Path, ItemOf(sp.Path), "#81"));

            // Ranks (15)
            var ranks = await RanksAsync(8, ct);
            var tracked = ranks.Where(r => r.Weeks.TakeLast(4).Sum(w => w.Impressions) > 0).ToList();
            if (tracked.Count > 0)
            {
                double? Pos(SeoTargetRanks r, int skip)
                {
                    var ws = r.Weeks.Take(r.Weeks.Count - skip).TakeLast(4).Where(w => w.Position != null).ToList();
                    var impr = ws.Sum(w => w.Impressions);
                    return impr > 0 ? ws.Sum(w => w.Position!.Value * w.Impressions) / impr : null;
                }
                var top10 = tracked.Count(r => Pos(r, 0) is double p && p <= 10);
                parts.Add(new("ranks", "Ranks for target searches", Math.Round(15.0 * top10 / tracked.Count, 1), 15, true, $"{top10} of {tracked.Count} target searches are on Google's first page (last 4 weeks)."));
                foreach (var r in tracked)
                {
                    var w = r.Weeks; if (w.Count < 2) continue;
                    var a = w[^1]; var b = w[^2];
                    if (a.Position is double pa && b.Position is double pb && a.Impressions >= 20 && pa - pb >= 5)
                        alerts.Add(new("rank", $"“{r.Target.Label}” dropped from place {pb:0.#} to {pa:0.#} last week.", "warn"));
                    if (Pos(r, 0) is double p && p > 10 && p <= 20 && r.Weeks.TakeLast(4).Sum(x => x.Impressions) >= 50)
                        todos.Add(new($"rank:{r.Target.Label}", "Ranks", $"Lift “{r.Target.Label}” to page one", $"At place {p:0.#} over 4 weeks with {r.Weeks.TakeLast(4).Sum(x => x.Impressions):0} showings. Searches: {string.Join(", ", r.TopSearches.Take(3))}.", "Claude (website page edit)", 68, null, null, "#62"));
                }
            }
            else parts.Add(new("ranks", "Ranks for target searches", 0, 15, false, "No Search Console search data yet."));

            // Long and question-style searches: the most-shown ones whose page doesn't answer them well (no score part; to-dos only).
            try
            {
                var qs = await _questions.ListAsync(ct);
                foreach (var q in qs.Items.Where(x => x.Shown >= 10 && x.Status is "not-answered" or "answered-low" or "competing").Take(3))
                {
                    var editable = q.Page != null && ItemOf(q.Page) != null;
                    todos.Add(new($"question:{q.Query}", "Questions", $"Answer “{q.Query}”" + (q.Page != null ? $" on {q.Page}" : ""),
                        $"{q.Language}, {q.Topic.ToLowerInvariant()}: shown {q.Shown:0} times in 28 days" + (q.Place is double qp ? $" at place {qp:0.#}" : "") + $". {q.Advice}",
                        editable || q.Page == null ? "Claude (website page edit)" : "Developer (the page is in the website's code)", 62, q.Page, q.Page != null ? ItemOf(q.Page) : null, "#62"));
                }
            }
            catch (Exception ex) { _log.LogWarning(ex, "Question searches couldn't be read for the to-do list."); }

            // Authority (10): directories and pages linking to the website, from the monthly check
            var (ascore, ameasured, anote) = _authority.Score();
            parts.Add(new("authority", "Authority", ascore, 10, ameasured, anote));
            foreach (var d in _authority.Dirs().Where(d => d.Status is "wrong" or "missing"))
                todos.Add(new($"dir:{d.Site}", "Authority", d.Status == "missing" ? $"Add {PracticeProfile.Current.DoctorShort} on {d.Site}" : $"Correct {PracticeProfile.Current.DoctorShort}'s entry on {d.Site}",
                    (d.Note ?? (d.Status == "missing" ? "No entry found." : "Details differ from the Google listing.")) + " Name, address, phone and hours must match the Google listing word for word.", "The team", d.Status == "wrong" ? 58 : 52, null, null, "#66"));
            var lastMonth = _authority.Answers().Select(x => x.Month).DefaultIfEmpty("").Max();
            if (!string.IsNullOrEmpty(lastMonth))
            {
                var wrong = _authority.Answers().Where(x => x.Month == lastMonth && !string.IsNullOrWhiteSpace(x.Wrong)).ToList();
                foreach (var w in wrong.Take(3))
                    todos.Add(new($"ai-wrong:{w.QuestionId}:{w.Month}", "AI answers", $"An AI answer has a wrong fact about {PracticeProfile.Current.DoctorShort}", $"{w.Engine}: {w.Wrong}. Correct it at the source it cites ({string.Join(", ", w.Sources.Take(2))}).", "The team", 55, null, null, "#82"));
            }



            // Weekly trend from stored Google figures
            var weeksFrom = WeekOf(to).AddDays(-7 * 11);
            var tm = await _db.ChannelMetrics.AsNoTracking().Where(m => m.Dimension == "" && m.Date >= weeksFrom && m.Date <= to
                && ((m.Source == "gsc" && (m.Metric == "clicks" || m.Metric == "impressions")) || (m.Source == "gbp" && (m.Metric == "calls" || m.Metric == "directions"))))
                .Select(m => new { m.Date, m.Source, m.Metric, m.Value }).ToListAsync(ct);
            // Analytics visits that came from Google search, to check Search Console's clicks against (since 31 Oct 2026 some bot
            // visits can be counted as clicks). Organic Search in GA4 also holds Bing and others, so it is the generous side.
            var organic = await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "ga4" && m.Dimension == "channel:Organic Search"
                && m.Metric == "sessions" && m.Date >= weeksFrom && m.Date <= to).Select(m => new { m.Date, m.Value }).ToListAsync(ct);
            var hasOrganic = organic.Count > 0;
            var trend = Enumerable.Range(0, 12).Select(i => weeksFrom.AddDays(7 * i)).Select(w =>
            {
                var e = w.AddDays(6);
                double S(string src, string met) => tm.Where(m => m.Date >= w && m.Date <= e && m.Source == src && m.Metric == met).Sum(m => (double)m.Value);
                double? org = hasOrganic ? organic.Where(m => m.Date >= w && m.Date <= e).Sum(m => (double)m.Value) : null;
                return new { week = w.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), searchClicks = S("gsc", "clicks"), searchShown = S("gsc", "impressions"), calls = S("gbp", "calls"), directions = S("gbp", "directions"), organicVisits = org };
            }).ToList();
            if (trend.Count >= 3)
            {
                var a = trend[^2]; var b = trend[^3];   // the last full week against the one before (the latest is partial)
                if (b.searchClicks >= 5 && a.searchClicks <= b.searchClicks * 0.6) alerts.Add(new("search", $"Visits from Google search fell to {a.searchClicks:0} in the week of {a.week} from {b.searchClicks:0}.", "bad"));
                // Search Console clicks well above the visits Analytics saw from search, two full weeks running: some clicks may be bots.
                static bool Over(double clicks, double? org) => org is double o && clicks >= 5 && clicks > o * 1.3;
                if (Over(a.searchClicks, a.organicVisits) && Over(b.searchClicks, b.organicVisits))
                    alerts.Add(new("bots", $"Search Console counted {a.searchClicks:0} clicks in the week of {a.week} but Analytics saw only {a.organicVisits:0} visits from search ({b.searchClicks:0} against {b.organicVisits:0} the week before). Some clicks may be bots; read search figures with care.", "warn"));
            }

            // Pages that left Google since the last check
            foreach (var i in idx.Items.Where(i => i.State == "should_hide")) alerts.Add(new("hide", $"{i.Path} is in Google but should be hidden.", "bad"));

            var measured = parts.Where(p => p.Measured).ToList();
            var total = measured.Count == 0 ? 0 : (int)Math.Round(100 * measured.Sum(p => p.Score) / measured.Sum(p => p.Max));
            var done = Done();
            var list = todos.Where(t => !(done.TryGetValue(t.Key, out var at) && at > DateTime.UtcNow.AddDays(-7)))
                .GroupBy(t => t.Key).Select(g => g.First()).OrderByDescending(t => t.Priority).Take(60).ToList();
            return new TodayResult(total, parts, list, alerts, trend, crawl.At, idx.At);
        }

        /// <summary>Main pages first: the doctor page, the urologist page, area and service pages.</summary>
        private static int Weight(string path, int pri) =>
            pri + (path == "/" || path.StartsWith("/doctors/") || path == "/services/urologist-in-purnia" ? 10 : path.StartsWith("/areas/") || path.StartsWith("/services/") ? 5 : 0);

        private static string PageWhy(string issue) => issue switch
        {
            _ when issue.Contains("404") => "Visitors and Google hit a dead end here.",
            _ when issue.Contains("broken") => "Links to missing pages waste Google's visits and annoy readers.",
            _ when issue.StartsWith("No other page links") => "Google finds and trusts pages that other pages link to.",
            _ when issue.Contains("noindex") => "A noindex tag keeps the page out of Google.",
            _ when issue.Contains("anonical") => "Google may index a different address than the one you want.",
            _ when issue.Contains("structured data") || issue.Contains("Structured data") => "Structured data tells Google this is a doctor, a clinic or a medical page, which helps rich results and AI answers.",
            _ when issue.Contains("itle") => "The title is the blue line in Google; it should say what the page answers in about 60 characters.",
            _ when issue.Contains("escription") => "The description is the grey text under the title in Google; a clear one gets more clicks.",
            _ when issue.Contains("H1") => "One main heading tells Google and readers what the page is about.",
            _ when issue.Contains("alt text") => "Alt text describes pictures for Google Images and for people using screen readers.",
            _ when issue.Contains("Thin page") => "Short pages rarely rank; answer the questions people ask on WhatsApp and in Search Console.",
            _ when issue.Contains("towns") => "Naming the towns people search from helps the page show for local searches.",
            _ when issue.Contains("sitemap") => "The sitemap is how Google learns about every page.",
            _ => "Fixing it helps the page show in Google.",
        };
    }
}
