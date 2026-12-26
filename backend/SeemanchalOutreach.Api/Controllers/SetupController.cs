using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class SetupSkipDto { public string? Step { get; set; } public bool Skip { get; set; } = true; }
    public class SetupSoftwareDto { public string? Choice { get; set; } }

    /// <summary>The set-up wizard's steps (Settings › Set up) and the organisation's plan and use (Settings › Plan).</summary>
    [ApiController]
    [Authorize]
    [Route("api/v1")]
    public class SetupController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IWhatsAppSender _wa;
        private readonly IServiceScopeFactory _scopes;

        public SetupController(IMarketingDbContext db, IAppSettings settings, IWhatsAppSender wa, IServiceScopeFactory scopes)
        {
            _db = db; _settings = settings; _wa = wa; _scopes = scopes;
        }

        /// <summary>The six steps, what each shows, and whether the wizard still belongs on Today.</summary>
        [HttpGet("setup")]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            var steps = await Setup.StepsAsync(_db, _settings, _wa, ct);
            var practice = PracticeProfile.Load(_settings);
            return Ok(new
            {
                steps,
                done = steps.Count(s => s.Done),
                total = steps.Count,
                finished = steps.All(s => s.Done || s.Skipped),
                canEdit = User.IsAdmin(),
                software = _settings.Get(Setup.SoftwareKey),
                practice,
            });
        }

        /// <summary>Skip a step for now, or bring it back.</summary>
        [HttpPost("setup/skip")]
        public async Task<IActionResult> Skip([FromBody] SetupSkipDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change the set-up." });
            var key = (dto.Step ?? "").Trim();
            if (!Setup.Steps.Any(s => s.Key == key)) return BadRequest(new { message = "Unknown step." });
            var set = Setup.Skipped(_settings);
            if (dto.Skip) set.Add(key); else set.Remove(key);
            await _settings.SetAsync(new Dictionary<string, string?> { [Setup.SkippedKey] = string.Join(",", set) }, Array.Empty<string>(), User.AgentIdOf(), ct);
            return await Get(ct);
        }

        /// <summary>Which hospital software the front desk uses: 1hms, mocdoc, insta or none.</summary>
        [HttpPut("setup/software")]
        public async Task<IActionResult> Software([FromBody] SetupSoftwareDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change the hospital software." });
            var c = (dto.Choice ?? "").Trim().ToLowerInvariant();
            if (!Setup.SoftwareChoices.Contains(c)) return BadRequest(new { message = "Pick 1HMS, MocDoc, Insta or none." });
            await _settings.SetAsync(new Dictionary<string, string?> { [Setup.SoftwareKey] = c }, Array.Empty<string>(), User.AgentIdOf(), ct);
            return await Get(ct);
        }

        /// <summary>This organisation's plan, what it allows, what it uses now, and every plan to compare.</summary>
        [HttpGet("plan")]
        public async Task<IActionResult> Plan(CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var current = await Plans.CurrentAsync(_scopes, ct);
            var use = await Plans.UsageAsync(_db, _scopes, ct);
            return Ok(new
            {
                plan = current.Plan?.Key,
                name = current.Plan?.Name,
                trialEndsAt = current.TrialEndsAt,
                daysLeft = current.DaysLeft(now),
                trialOver = current.TrialOver(now),
                limits = current.Plan == null ? null : new { current.Plan.People, current.Plan.Centres, current.Plan.BroadcastsPerMonth },
                use,
                plans = Plans.All,
            });
        }
    }
}
