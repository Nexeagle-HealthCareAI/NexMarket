using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class IndexCheckDto { public List<string>? Paths { get; set; } }

    public partial class WebsiteController
    {
        /// <summary>Whether Google has indexed each live page, why not, and what to do.</summary>
        [HttpGet("indexing")]
        public async Task<IActionResult> Indexing([FromServices] SiteIndexing indexing, CancellationToken ct)
        {
            var r = indexing.Read();
            var items = await _db.SiteContents.AsNoTracking().Where(c => !c.Archived && c.Published != null).ToListAsync(ct);
            var byPath = items.Select(c => (c, Path: PathOf(c, SiteRules.Parse(c.Data)))).Where(x => x.Path != null)
                .GroupBy(x => x.Path!).ToDictionary(g => g.Key, g => g.First().c);
            return Ok(new
            {
                checkedAt = r.At, note = r.Error, running = SiteIndexing.Running,
                summary = new
                {
                    pages = r.Items.Count(i => i.State is "indexed" or "not_indexed" or "error"),
                    indexed = r.Items.Count(i => i.State == "indexed"),
                    notIndexed = r.Items.Count(i => i.State == "not_indexed"),
                    shouldHide = r.Items.Count(i => i.State == "should_hide"),
                    errors = r.Items.Count(i => i.State == "error"),
                    notInSitemap = r.Items.Count(i => i.State is "indexed" or "not_indexed" && !i.InSitemap),
                },
                items = r.Items.Select(i =>
                {
                    byPath.TryGetValue(i.Path, out var item);
                    return new
                    {
                        i.Path, i.Url, i.State, reason = SiteIndexing.Explain(i), coverage = i.Coverage, lastCrawl = i.LastCrawl,
                        googleCanonical = i.GoogleCanonical, userCanonical = i.UserCanonical, inSitemap = i.InSitemap, checkedAt = i.CheckedAt,
                        itemId = item?.Id, title = item?.Title, type = item?.Type,
                    };
                }),
            });
        }

        /// <summary>Checks the pages again now: all of them, or up to 50 given paths (for example a page just published).</summary>
        [HttpPost("indexing/check")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> CheckIndexing([FromBody] IndexCheckDto? dto, [FromServices] SiteIndexing indexing,
            [FromServices] Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes, [FromServices] Microsoft.Extensions.Logging.ILogger<SiteIndexing> log, CancellationToken ct)
        {
            var only = dto?.Paths?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (only is { Count: 0 }) only = null;
            if (only == null)
            {
                // Every page takes a few minutes, longer than a request may last, so it runs in the background and saves as it goes.
                if (indexing.Read().At is DateTime at && at > DateTime.UtcNow.AddMinutes(-30))
                    return BadRequest(new { message = "Every page was checked less than 30 minutes ago. Check single pages instead, or try later." });
                var started = SiteIndexing.StartAll(scopes, User.AgentIdOf() ?? "admin", log);
                return Accepted(new { running = true, message = started ? "Checking every page with Google in the background; it takes a few minutes. Results appear as they come." : "A check of every page is already running." });
            }
            var r = await indexing.RunAsync(User.AgentIdOf() ?? "admin", ct, only);
            if (r.At == null && r.Error != null) return BadRequest(new { message = r.Error });
            return await Indexing(indexing, ct);
        }
    }
}
