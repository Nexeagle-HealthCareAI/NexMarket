using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class SeoMentionDto { public string? Url { get; set; } public string? Title { get; set; } public string? Kind { get; set; } public bool Links { get; set; } public bool NamesDoctor { get; set; } public string? Note { get; set; } }
    public class SeoQuestionsDto { public List<AiQuestion>? Questions { get; set; } }
    public class BingAiDto { public string? Month { get; set; } public int Citations { get; set; } public int CitedPages { get; set; } public List<string>? Queries { get; set; } public List<string>? Pages { get; set; } public string? Note { get; set; } }

    /// <summary>SEO → Authority, AI answers and Reports for Dr Noori (phase 4a). Claude saves the monthly checks here; the team can correct them.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Website, Pages.WebsiteReview, Pages.WebsitePublish, Pages.WebsiteDevelop)]
    [Route("api/v1/seo")]
    public class SeoAuthorityController : ControllerBase
    {
        private static readonly Regex Month = new(@"^\d{4}-(0[1-9]|1[0-2])$");
        private readonly SeoAuthority _auth;
        public SeoAuthorityController(SeoAuthority auth) { _auth = auth; }
        private string Me => User.AgentIdOf() ?? "admin";
        private static string? Clip(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > n ? s.Trim()[..n] : s.Trim();
        private static bool Http(string? u) => Uri.TryCreate(u, UriKind.Absolute, out var x) && (x.Scheme == "https" || x.Scheme == "http");

        /// <summary>Directories and mentions, with the facts each directory must match (from the Google listing).</summary>
        [HttpGet("authority")]
        public IActionResult Authority([FromServices] SeoListing listing)
        {
            var l = listing.Read();
            var (score, measured, note) = _auth.Score();
            return Ok(new
            {
                reference = new { name = l.Title, address = l.Address, phone = l.Phone, hours = l.Hours, category = l.PrimaryCategory, website = l.Website, readAt = l.At },
                directories = _auth.Dirs().Select(d => new { d.Site, d.Status, d.Url, d.Name, d.Address, d.Phone, d.Hours, d.Specialty, d.Note, d.CheckedAt, d.CheckedBy,
                    home = SeoAuthority.Directories.FirstOrDefault(x => x.Site == d.Site).Home }),
                mentions = _auth.Mentions(),
                score, measured, note,
            });
        }

        [HttpPut("authority/directory")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> SaveDirectory([FromBody] DirectoryCheck dto, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(dto.Site) || dto.Site.Length > 60) return BadRequest(new { message = "Which directory?" });
            if (!SeoAuthority.Statuses.Contains(dto.Status)) return BadRequest(new { message = "Status must be correct, wrong, missing, unchecked or unavailable." });
            if (dto.Url != null && dto.Url.Length > 0 && !Http(dto.Url)) return BadRequest(new { message = "The address must start with https://." });
            if (dto.Status == "wrong" && string.IsNullOrWhiteSpace(dto.Note)) return BadRequest(new { message = "Say what is wrong on the entry." });
            var c = new DirectoryCheck
            {
                Site = dto.Site.Trim(), Status = dto.Status, Url = Clip(dto.Url, 500), Name = Clip(dto.Name, 200), Address = Clip(dto.Address, 300),
                Phone = Clip(dto.Phone, 60), Hours = Clip(dto.Hours, 200), Specialty = Clip(dto.Specialty, 120), Note = Clip(dto.Note, 600),
            };
            return Ok(await _auth.SaveDirAsync(c, Me, ct));
        }

        [HttpPost("authority/mention")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> AddMention([FromBody] SeoMentionDto dto, CancellationToken ct)
        {
            if (!Http(dto.Url) || dto.Url!.Length > 500) return BadRequest(new { message = "Give the page's full address (https://…)." });
            if (string.IsNullOrWhiteSpace(dto.Title)) return BadRequest(new { message = "Give the page's title." });
            var kind = SeoAuthority.Kinds.Contains(dto.Kind) ? dto.Kind! : "other";
            var added = await _auth.AddMentionAsync(new Mention { Url = dto.Url.Trim(), Title = Clip(dto.Title, 200)!, Kind = kind, Links = dto.Links, NamesDoctor = dto.NamesDoctor, Note = Clip(dto.Note, 600) }, Me, ct);
            return Ok(new { added });
        }

        [HttpDelete("authority/mention/{id:guid}")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> RemoveMention(Guid id, CancellationToken ct) => await _auth.RemoveMentionAsync(id, Me, ct) ? Ok(new { ok = true }) : NotFound();

        /// <summary>The set questions and the answers of the last 6 months, newest first.</summary>
        [HttpGet("ai")]
        public async Task<IActionResult> Ai([FromServices] IMarketingDbContext db, CancellationToken ct)
        {
            var cutoff = SeoAuthority.MonthOf(DateTime.UtcNow.AddMonths(-5));
            var answers = _auth.Answers().Where(a => string.CompareOrdinal(a.Month, cutoff) >= 0).OrderByDescending(a => a.Month).ThenBy(a => a.QuestionId).ToList();
            return Ok(new
            {
                questions = _auth.Questions(), months = answers.Select(a => a.Month).Distinct(), answers, thisMonth = SeoAuthority.MonthOf(DateTime.UtcNow),
                engines = SeoAuthority.Engines, google = await GoogleAiAsync(db, ct), bing = _auth.Bing().Take(12),
            });
        }

        /// <summary>
        /// Google's AI Overviews and AI Mode together, from Search Console: the last 28 days against the 28 before, the share of
        /// all Google impressions, month by month since Google started keeping them, and the pages shown most.
        /// </summary>
        private static async Task<object?> GoogleAiAsync(IMarketingDbContext db, CancellationToken ct)
        {
            var since = GoogleSyncService.GscAiFrom;
            var rows = await db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Source == "gsc" && m.Date >= since && (m.Metric == "ai_clicks" || m.Metric == "ai_impressions" || (m.Dimension == "" && m.Metric == "impressions")))
                .Select(m => new { m.Date, m.Dimension, m.Metric, m.Value }).ToListAsync(ct);
            if (!rows.Any(r => r.Metric == "ai_impressions")) return null;
            var last = rows.Where(r => r.Metric == "ai_impressions").Max(r => r.Date);
            var from28 = last.AddDays(-27);
            var prev28 = from28.AddDays(-28);
            decimal Sum(string metric, DateOnly a, DateOnly b, bool total = true) =>
                rows.Where(r => r.Metric == metric && r.Date >= a && r.Date <= b && (r.Dimension == "") == total).Sum(r => r.Value);
            var aiImpr = Sum("ai_impressions", from28, last);
            var allImpr = Sum("impressions", from28, last);
            return new
            {
                from = from28, to = last,
                clicks = Sum("ai_clicks", from28, last), impressions = aiImpr,
                prevClicks = Sum("ai_clicks", prev28, from28.AddDays(-1)), prevImpressions = Sum("ai_impressions", prev28, from28.AddDays(-1)),
                share = allImpr > 0 ? Math.Round(100 * aiImpr / allImpr, 1) : (decimal?)null,
                months = rows.Where(r => r.Dimension == "" && r.Metric != "impressions").GroupBy(r => r.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture))
                    .OrderBy(g => g.Key).Select(g => new { month = g.Key, clicks = g.Where(x => x.Metric == "ai_clicks").Sum(x => x.Value), impressions = g.Where(x => x.Metric == "ai_impressions").Sum(x => x.Value) }),
                pages = rows.Where(r => r.Dimension.StartsWith("page:") && r.Date >= from28).GroupBy(r => r.Dimension[5..])
                    .Select(g => new { page = g.Key, clicks = g.Where(x => x.Metric == "ai_clicks").Sum(x => x.Value), impressions = g.Where(x => x.Metric == "ai_impressions").Sum(x => x.Value) })
                    .OrderByDescending(p => p.impressions).Take(10),
            };
        }

        /// <summary>One month of Bing's AI Performance report (Copilot citations); saving the same month again replaces it.</summary>
        [HttpPut("ai/bing")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> SaveBing([FromBody] BingAiDto dto, CancellationToken ct)
        {
            var month = string.IsNullOrWhiteSpace(dto.Month) ? SeoAuthority.MonthOf(DateTime.UtcNow) : dto.Month.Trim();
            if (!Month.IsMatch(month)) return BadRequest(new { message = "Month must be yyyy-MM." });
            if (dto.Citations < 0 || dto.CitedPages < 0) return BadRequest(new { message = "Figures can't be below zero." });
            static List<string> Clean(List<string>? l, int n) => (l ?? new()).Select(x => Clip(x, 200)).Where(x => x != null).Select(x => x!).Distinct().Take(n).ToList();
            await _auth.SaveBingAsync(new BingAiMonth
            {
                Month = month, Citations = dto.Citations, CitedPages = dto.CitedPages, Queries = Clean(dto.Queries, 20), Pages = Clean(dto.Pages, 20), Note = Clip(dto.Note, 600),
            }, Me, ct);
            return Ok(new { ok = true });
        }

        [HttpPut("ai/questions")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> SaveQuestions([FromBody] SeoQuestionsDto dto, CancellationToken ct)
        {
            var list = (dto.Questions ?? new()).Where(q => !string.IsNullOrWhiteSpace(q.Text)).Take(30).Select((q, i) => new AiQuestion
            {
                Id = string.IsNullOrWhiteSpace(q.Id) ? "q" + Guid.NewGuid().ToString("N")[..6] : q.Id.Trim(), Text = Clip(q.Text, 200)!,
                Lang = q.Lang is "hi" or "hinglish" or "en" or "bn" or "ur" ? q.Lang : "en",
                Where = q.Where == "maps" ? "maps" : "search",
            }).ToList();
            if (list.Count == 0) return BadRequest(new { message = "Add at least one question." });
            if (list.Select(q => q.Id).Distinct().Count() != list.Count) return BadRequest(new { message = "Two questions share an id." });
            await _auth.SaveQuestionsAsync(list, Me, ct);
            return Ok(new { count = list.Count });
        }

        [HttpPost("ai/answer")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> SaveAnswer([FromBody] AiAnswer dto, CancellationToken ct)
        {
            if (_auth.Questions().All(q => q.Id != dto.QuestionId)) return BadRequest(new { message = "Unknown question id. Read seo_ai_answers for the ids." });
            var month = string.IsNullOrWhiteSpace(dto.Month) ? SeoAuthority.MonthOf(DateTime.UtcNow) : dto.Month.Trim();
            if (!Month.IsMatch(month)) return BadRequest(new { message = "Month must be yyyy-MM." });
            if (string.IsNullOrWhiteSpace(dto.Engine)) return BadRequest(new { message = "Which AI tool answered?" });
            if (string.IsNullOrWhiteSpace(dto.Summary)) return BadRequest(new { message = "Give a short summary of the answer." });
            var a = new AiAnswer
            {
                QuestionId = dto.QuestionId, Month = month, Engine = Clip(dto.Engine, 60)!, NamesDoctor = dto.NamesDoctor, NamesHospital = dto.NamesHospital,
                FirstNamed = Clip(dto.FirstNamed, 120), Summary = Clip(dto.Summary, 1200)!, Wrong = Clip(dto.Wrong, 400),
                Sources = (dto.Sources ?? new()).Where(Http).Select(s => s.Trim()).Distinct().Take(10).ToList(),
            };
            await _auth.SaveAnswerAsync(a, Me, ct);
            return Ok(new { ok = true });
        }

        /// <summary>Rules check: sentences on the website, in posts and in WhatsApp templates (the review request above all) that
        /// break the NMC advertising rules, the hospital's own rules, Google's review rules or Google's ad rules.</summary>
        [HttpGet("compliance")]
        public async Task<IActionResult> Compliance([FromServices] ComplianceCheck check, CancellationToken ct) => Ok(await check.RunAsync(ct));

        /// <summary>The monthly SEO report (yyyy-MM; this month by default, partial until it ends).</summary>
        [HttpGet("report")]
        public async Task<IActionResult> Report([FromQuery] string? month, [FromServices] SeoReport report, CancellationToken ct)
        {
            var m = string.IsNullOrWhiteSpace(month) ? SeoAuthority.MonthOf(DateTime.UtcNow) : month.Trim();
            if (!Month.IsMatch(m)) return BadRequest(new { message = "Month must be yyyy-MM." });
            if (string.CompareOrdinal(m, SeoAuthority.MonthOf(DateTime.UtcNow)) > 0) return BadRequest(new { message = "That month hasn't started." });
            return Ok(await report.BuildAsync(m, ct));
        }
    }
}
