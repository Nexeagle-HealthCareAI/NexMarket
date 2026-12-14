using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class SeoMapSettingsDto
    {
        public string? Provider { get; set; }
        /// <summary>null = keep the saved key; "" = remove it.</summary>
        public string? PlacesKey { get; set; }
        public string? DfsLogin { get; set; }
        public string? DfsPassword { get; set; }
        public List<string>? Words { get; set; }
        public bool? LinksOn { get; set; }
    }

    /// <summary>SEO → Ranks (map position by town, competitors) and Authority (links): paid data, off until an admin turns it on.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Website, Pages.WebsiteReview, Pages.WebsitePublish, Pages.WebsiteDevelop)]
    [Route("api/v1/seo/maps")]
    public class SeoMapsController : ControllerBase
    {
        private readonly SeoMaps _maps;
        public SeoMapsController(SeoMaps maps) { _maps = maps; }

        [HttpGet]
        public IActionResult Get()
        {
            var runs = _maps.Runs();
            var links = _maps.Links();
            return Ok(new
            {
                provider = _maps.Provider, ready = _maps.Ready, hasPlacesKey = _maps.HasPlacesKey, hasDfs = _maps.HasDfs, linksOn = _maps.LinksOn,
                callsPerRun = _maps.CallsPerRun, towns = _maps.Towns().Select(t => t.Name), words = _maps.Words(),
                latest = runs.FirstOrDefault(), previous = runs.Skip(1).FirstOrDefault(),
                history = runs.Take(12).Select(r => new { r.At, r.Provider, found = r.Points.Count(p => p.Rank != null), top3 = r.Points.Count(p => p.Rank is <= 3), total = r.Points.Count }),
                drops = SeoMaps.Drops(runs), links = links.FirstOrDefault(),
                linksHistory = links.Take(12).Select(l => new { l.At, l.Backlinks, l.ReferringDomains }),
            });
        }

        [HttpPut("settings")]
        [Authorize(Roles = "Admin,admin")]
        public async Task<IActionResult> Settings([FromBody] SeoMapSettingsDto dto, CancellationToken ct)
        {
            var provider = dto.Provider ?? "none";
            if (!SeoMaps.Providers.Contains(provider)) return BadRequest(new { message = "Provider must be none, places or dataforseo." });
            if (new[] { dto.PlacesKey, dto.DfsLogin, dto.DfsPassword }.Any(k => k != null && k.Length > 200)) return BadRequest(new { message = "That key is too long." });
            await _maps.SaveSettingsAsync(provider, dto.PlacesKey, dto.DfsLogin, dto.DfsPassword, dto.Words, dto.LinksOn, User.AgentIdOf() ?? "admin", ct);
            return Ok(new { provider = _maps.Provider, ready = _maps.Ready });
        }

        /// <summary>Runs the map check now (paid: one call per town and search), at most every 6 hours.</summary>
        [HttpPost("check")]
        [PageAccess(Pages.Website)]
        public IActionResult Check()
        {
            if (_maps.Runs().FirstOrDefault() is { } last && last.At > DateTime.UtcNow.AddHours(-6))
                return BadRequest(new { message = "The map was checked less than 6 hours ago." });
            var err = _maps.Start(User.AgentIdOf() ?? "admin");
            return err == null ? Accepted(new { started = true, calls = _maps.CallsPerRun }) : BadRequest(new { message = err });
        }
    }
}
