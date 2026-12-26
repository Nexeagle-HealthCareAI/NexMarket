using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class PlaybookProposeDto { public string? Key { get; set; } public string? Title { get; set; } public string? Area { get; set; } public string? Text { get; set; } public string? Why { get; set; } }
    public class PlaybookDecideDto { public int N { get; set; } public string? Action { get; set; } }
    public class LedgerResultDto { public string? After { get; set; } public string? Status { get; set; } public string? Result { get; set; } }

    /// <summary>Daily self-improvement: the scorecard, the playbooks the automated jobs follow, and the ledger of lessons and changes.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Dashboard, Pages.Analytics, Pages.WhatsApp, Pages.Website)]
    [Route("api/v1/improve")]
    public class ImproveController : ControllerBase
    {
        private readonly Improve _improve;
        private readonly IAuditActor _actor;
        public ImproveController(Improve improve, IAuditActor actor) { _improve = improve; _actor = actor; }

        private string Me => User.AgentIdOf();
        private string Via => _actor.Source;

        [HttpGet("scorecard")]
        public async Task<IActionResult> Scorecard([FromQuery] int days = 7, CancellationToken ct = default) => Ok(await _improve.ScorecardAsync(days, ct));

        [HttpGet("playbooks")]
        public IActionResult Playbooks() => Ok(_improve.Playbooks().OrderBy(b => b.Area).ThenBy(b => b.Title).Select(b => new
        {
            b.Key, b.Title, b.Area,
            active = b.Active == null ? null : new { b.Active.N, b.Active.At, b.Active.DecidedBy, b.Active.DecidedAt, chars = b.Active.Text.Length },
            proposed = b.Proposed == null ? null : new { b.Proposed.N, b.Proposed.Why, b.Proposed.By, b.Proposed.Via, b.Proposed.At },
            versions = b.Versions.Count,
            drifted = _improve.Drifted(b),
        }));

        /// <summary>Saved daily figures, oldest first, for the trend.</summary>
        [HttpGet("history")]
        public IActionResult History([FromQuery] int days = 60)
        {
            var from = AttendanceService.TodayIst.AddDays(-Math.Clamp(days, 7, 400)).ToString("yyyy-MM-dd");
            return Ok(_improve.History().Where(d => string.CompareOrdinal(d.Day, from) >= 0));
        }

        /// <summary>Fills in missing days now (the nightly job does this after 1 am).</summary>
        [HttpPost("history/refresh")]
        public async Task<IActionResult> RefreshHistory(CancellationToken ct) => Ok(new { days = await _improve.SnapshotAsync(ct) });

        /// <summary>One playbook with every version; jobs read the active text from here at the start of each run.</summary>
        [HttpGet("playbooks/{key}")]
        public IActionResult Playbook(string key)
        {
            var b = _improve.Playbooks().FirstOrDefault(x => x.Key == key);
            if (b == null) return NotFound(new { message = "No playbook with that key." });
            return Ok(new { b.Key, b.Title, b.Area, active = b.Active, proposed = b.Proposed, versions = b.Versions.OrderByDescending(v => v.N), drifted = _improve.Drifted(b) });
        }

        /// <summary>Brings in the WhatsApp desk's current rules as the version in use (a person in NexMarket only).</summary>
        [HttpPost("playbooks/{key}/import")]
        public async Task<IActionResult> Import(string key, CancellationToken ct)
        {
            if (Deny() is { } no) return no;
            var (b, err) = await _improve.ImportAsync(key, Me, ct);
            return err == null ? Ok(new { b!.Key, active = b.Active?.N }) : BadRequest(new { message = err });
        }

        private IActionResult? Deny()
        {
            if (Via == "claude") return StatusCode(403, new { message = "Claude can propose playbook changes but not approve, reject or roll them back. A person does that in NexMarket under Improve." });
            if (!User.IsAdmin() && RoleChecks.CanonicalDashboardRole(User.RoleOf()) != RoleChecks.MarketingManager) return StatusCode(403, new { message = "Only an admin or the marketing manager can decide on playbooks." });
            return null;
        }

        /// <summary>Anyone with access, Claude included, may propose. It goes live only when a person approves it.</summary>
        [HttpPost("playbooks")]
        public async Task<IActionResult> Propose([FromBody] PlaybookProposeDto dto, CancellationToken ct)
        {
            var (b, err) = await _improve.ProposeAsync(dto.Key, dto.Title, dto.Area, dto.Text, dto.Why, Me, Via, ct);
            if (err != null) return BadRequest(new { message = err });
            return Ok(new { b!.Key, proposed = b.Proposed?.N, message = "Saved as a proposal. It goes live when an admin or the marketing manager approves it in NexMarket." });
        }

        /// <summary>approve | reject | rollback. A person in NexMarket only: never through Claude, so Claude can't approve its own changes.</summary>
        [HttpPost("playbooks/{key}/decide")]
        public async Task<IActionResult> Decide(string key, [FromBody] PlaybookDecideDto dto, CancellationToken ct)
        {
            if (Deny() is { } no) return no;
            var action = (dto.Action ?? "").Trim().ToLowerInvariant();
            if (action is not ("approve" or "reject" or "rollback")) return BadRequest(new { message = "Action must be approve, reject or rollback." });
            var err = await _improve.DecideAsync(key, dto.N, action, Me, ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }

        [HttpGet("ledger")]
        public IActionResult Ledger([FromQuery] string? area = null, [FromQuery] string? status = null, [FromQuery] bool due = false)
        {
            var list = _improve.Ledger().AsEnumerable();
            if (due) list = Improve.Due(list, AttendanceService.TodayIst);
            if (!string.IsNullOrWhiteSpace(area)) list = list.Where(e => e.Area == area);
            if (!string.IsNullOrWhiteSpace(status)) list = list.Where(e => e.Status == status);
            return Ok(list.OrderByDescending(e => e.At).Take(200));
        }

        [HttpPost("ledger")]
        public async Task<IActionResult> AddLedger([FromBody] LedgerEntry e, CancellationToken ct)
        {
            var (entry, err) = await _improve.AddAsync(e, Me, Via, ct);
            return err == null ? Ok(entry) : BadRequest(new { message = err });
        }

        [HttpPost("ledger/{id:guid}/result")]
        public async Task<IActionResult> LedgerResult(Guid id, [FromBody] LedgerResultDto dto, CancellationToken ct)
        {
            var err = await _improve.ResultAsync(id, dto.After, dto.Status, dto.Result, Me, ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }
    }
}
