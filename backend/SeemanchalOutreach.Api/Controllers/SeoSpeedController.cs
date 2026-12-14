using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class SeoSpeedKeyDto { public string? Key { get; set; } }

    /// <summary>SEO → Pages: how fast Dr Noori's main pages load on a phone (Google PageSpeed Insights).</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Website, Pages.WebsiteReview, Pages.WebsitePublish, Pages.WebsiteDevelop)]
    [Route("api/v1/seo/speed")]
    public class SeoSpeedController : ControllerBase
    {
        private readonly SeoSpeed _speed;
        public SeoSpeedController(SeoSpeed speed) { _speed = speed; }

        [HttpGet]
        public IActionResult Get()
        {
            var r = _speed.Read();
            return Ok(new { at = r.At, running = r.Running && r.StartedAt > DateTime.UtcNow.AddMinutes(-20), startedAt = r.StartedAt, error = r.Error, items = r.Items, hasKey = _speed.HasKey });
        }

        /// <summary>Starts a speed check of up to 15 pages; it runs in the background for a few minutes.</summary>
        [HttpPost("check")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> Check(CancellationToken ct)
        {
            var r = _speed.Read();
            if (r.At is DateTime at && at > DateTime.UtcNow.AddHours(-2) && r.Error == null)
                return BadRequest(new { message = "Page speed was checked less than 2 hours ago." });
            if (!await _speed.StartAsync(User.AgentIdOf() ?? "admin", ct)) return BadRequest(new { message = "A speed check is already running." });
            return Accepted(new { started = true });
        }

        /// <summary>Saves (encrypted) or removes the PageSpeed Insights key. Admins only; the key is never sent back.</summary>
        [HttpPut("key")]
        [Authorize(Roles = "Admin,admin")]
        public async Task<IActionResult> SaveKey([FromBody] SeoSpeedKeyDto dto, CancellationToken ct)
        {
            if (dto.Key != null && dto.Key.Length > 200) return BadRequest(new { message = "That doesn't look like a PageSpeed key." });
            await _speed.SaveKeyAsync(dto.Key, User.AgentIdOf() ?? "admin", ct);
            return Ok(new { hasKey = !string.IsNullOrWhiteSpace(dto.Key) });
        }
    }
}
