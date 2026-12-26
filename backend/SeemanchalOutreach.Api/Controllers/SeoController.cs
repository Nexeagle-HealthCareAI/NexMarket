using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class SeoTargetsDto { public List<SeoTarget>? Targets { get; set; } }
    public class SeoDoneDto { public string? Key { get; set; } }

    /// <summary>The SEO section for Dr Noori: score, to-do list, alerts, every page's health and ranks by town.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Website, Pages.WebsiteReview, Pages.WebsitePublish, Pages.WebsiteDevelop)]
    [Route("api/v1/seo")]
    public class SeoController : ControllerBase
    {
        private readonly SeoEngine _seo;
        private readonly SiteIndexing _indexing;
        private readonly IMarketingDbContext _db;
        public SeoController(SeoEngine seo, SiteIndexing indexing, IMarketingDbContext db) { _seo = seo; _indexing = indexing; _db = db; }

        [HttpGet("today")]
        public async Task<IActionResult> Today(CancellationToken ct)
        {
            var t = await _seo.TodayAsync(ct);
            return Ok(new
            {
                site = _seo.ReadCrawl().Site, score = t.Score, parts = t.Parts, todos = t.Todos, alerts = t.Alerts, trend = t.Trend, crawledAt = t.CrawledAt, indexedAt = t.IndexedAt,
                counts = t.Todos.GroupBy(x => x.Area).ToDictionary(g => g.Key, g => g.Count()),
            });
        }

        [HttpGet("pages")]
        public async Task<IActionResult> PagesList([FromServices] SiteInsights insights, CancellationToken ct)
        {
            var crawl = _seo.ReadCrawl();
            var idx = _indexing.Read().Items.ToDictionary(i => i.Path);
            var (gsc, err) = await insights.PagesAsync(ct);
            var g = gsc.ToDictionary(p => p.Path);
            var items = await _db.SiteContents.AsNoTracking().Where(c => !c.Archived && c.Published != null).ToListAsync(ct);
            var byPath = items.Select(c => (c, Path: WebsiteController.PathOf(c, SiteRules.Parse(c.Data)))).Where(x => x.Path != null)
                .GroupBy(x => x.Path!).ToDictionary(x => x.Key, x => x.First().c);
            return Ok(new
            {
                crawledAt = crawl.At, site = crawl.Site, error = crawl.Error, robotsOk = crawl.RobotsOk, robotsNote = crawl.RobotsNote,
                sitemapCount = crawl.SitemapCount, sitemapBroken = crawl.SitemapBroken, searchError = err,
                pages = crawl.Pages.Select(p =>
                {
                    idx.TryGetValue(p.Path, out var ix); g.TryGetValue(p.Path, out var s); byPath.TryGetValue(p.Path, out var item);
                    return new
                    {
                        p.Path, p.Status, p.RedirectTo, p.Title, p.Description, p.H1, p.Canonical, p.NoIndex, p.Lang, p.Schema, p.Images, p.ImagesNoAlt,
                        p.Words, linksOut = p.LinksOut.Count, p.LinksIn, p.BrokenLinks, p.Towns, p.InSitemap, p.Hidden, p.Issues,
                        index = ix?.State, indexReason = ix == null ? null : SiteIndexing.Explain(ix),
                        clicks = s?.Clicks ?? 0, impressions = s?.Impressions ?? 0, position = s?.Position ?? 0,
                        itemId = item?.Id, itemTitle = item?.Title, type = item?.Type,
                    };
                }),
            });
        }

        [HttpGet("ranks")]
        public async Task<IActionResult> Ranks([FromQuery] int weeks = 12, CancellationToken ct = default)
        {
            var r = await _seo.RanksAsync(Math.Clamp(weeks, 4, 52), ct);
            return Ok(new
            {
                towns = r.Select(x => x.Target.Town).Distinct(),
                targets = r.Select(x => new { label = x.Target.Label, match = x.Target.Match, town = x.Target.Town, weeks = x.Weeks, topSearches = x.TopSearches }),
            });
        }

        /// <summary>Long and question-style searches (English, Hindi, Hinglish, Bengali): which page Google shows for each and whether it answers it.</summary>
        [HttpGet("questions")]
        public async Task<IActionResult> Questions([FromServices] SeoQuestions questions, CancellationToken ct) => Ok(await questions.ListAsync(ct));

        [HttpPut("ranks/targets")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> SaveTargets([FromBody] SeoTargetsDto dto, CancellationToken ct)
        {
            var list = (dto.Targets ?? new()).Where(t => !string.IsNullOrWhiteSpace(t.Label) && !string.IsNullOrWhiteSpace(t.Match))
                .Select(t => new SeoTarget { Label = t.Label.Trim()[..Math.Min(80, t.Label.Trim().Length)], Match = t.Match.Trim().ToLowerInvariant(), Town = (t.Town ?? "Any").Trim() })
                .Take(60).ToList();
            if (list.Count == 0) return BadRequest(new { message = "Add at least one target search." });
            await _seo.SaveTargetsAsync(list, User.AgentIdOf() ?? "admin", ct);
            return Ok(new { ok = true, count = list.Count });
        }

        [HttpPost("crawl")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> Crawl(CancellationToken ct)
        {
            if (_seo.ReadCrawl().At is DateTime at && at > DateTime.UtcNow.AddMinutes(-15))
                return BadRequest(new { message = "The website was checked less than 15 minutes ago." });
            var c = await _seo.CrawlAsync(User.AgentIdOf() ?? "admin", ct);
            if (c.Error != null) return BadRequest(new { message = c.Error });
            return Ok(new { checkedAt = c.At, pages = c.Pages.Count, withIssues = c.Pages.Count(p => p.Issues.Count > 0) });
        }

        [HttpPost("todo/done")]
        public async Task<IActionResult> TodoDone([FromBody] SeoDoneDto dto, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(dto.Key) || dto.Key.Length > 300) return BadRequest(new { message = "Which item?" });
            await _seo.MarkDoneAsync(dto.Key.Trim(), User.AgentIdOf() ?? "admin", ct);
            return Ok(new { ok = true });
        }
    }
}
