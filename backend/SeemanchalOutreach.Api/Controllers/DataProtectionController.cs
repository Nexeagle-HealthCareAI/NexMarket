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
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class BreachDto
    {
        public string? Title { get; set; }
        public DateTime? FoundAt { get; set; }
        public string? What { get; set; }
        public string? DataInvolved { get; set; }
        public int? PeopleAffected { get; set; }
        public string? LikelyHarm { get; set; }
        public string? Where { get; set; }
        public string? Cause { get; set; }
        public string? Measures { get; set; }
        public string? Responsible { get; set; }
        public string? Prevention { get; set; }
        public string? PeopleToldHow { get; set; }
        public string? Lessons { get; set; }
    }
    public class BreachStepDto { public string? Step { get; set; } public bool Done { get; set; } = true; }
    public class DpdpContactDto { public string? Contact { get; set; } }

    /// <summary>Settings › Data protection: the grievance contact and the register of personal-data breaches. Admins only.</summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/data-protection")]
    public class DataProtectionController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        public DataProtectionController(IMarketingDbContext db, IAppSettings settings) { _db = db; _settings = settings; }

        private IActionResult? NotAdmin() => User.IsAdmin() ? null : StatusCode(403, new { message = "Only an admin can open data protection." });
        private string? Contact => _settings.Get(Breaches.ContactKey);

        private static string? Clean(string? s, int max) { var t = (s ?? "").Trim(); return t.Length == 0 ? null : t.Length > max ? t[..max] : t; }

        private object Row(BreachCase c, bool drafts)
        {
            var p = PracticeProfile.Load(_settings);
            var due = Breaches.FullReportDue(c);
            return new
            {
                c.Id, c.Title, c.FoundAt, c.FoundBy, c.What, c.DataInvolved, c.PeopleAffected, c.LikelyHarm, c.Where, c.Cause, c.Measures,
                c.Responsible, c.Prevention, c.PeopleToldHow, c.Lessons, c.ContainedAt, c.BoardFirstAt, c.PeopleToldAt, c.BoardFullAt, c.ClosedAt,
                c.CreatedAt, c.OpenedBy,
                due,
                hoursLeft = c.BoardFullAt == null ? Math.Round((due - DateTime.UtcNow).TotalHours, 1) : (double?)null,
                next = Breaches.Next(c),
                drafts = drafts ? new { boardFirst = Breaches.BoardFirst(c, p, Contact), people = Breaches.People(c, p, Contact), boardFull = Breaches.BoardFull(c, p, Contact) } : null,
            };
        }

        private void Log(BreachCase c, string summary) =>
            _db.AuditLogs.Add(new AuditLog { ActorId = User.AgentIdOf(), Source = "crm", Action = "update", Entity = "Breach", EntityId = c.Id.ToString(), Summary = $"{c.Title}: {summary}" });

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            var cases = await _db.BreachCases.AsNoTracking().OrderByDescending(c => c.FoundAt).Take(100).ToListAsync(ct);
            return Ok(new { contact = Contact, cases = cases.Select(c => Row(c, false)) });
        }

        /// <summary>Who answers people's questions about their data (the grievance officer's name, phone or email).</summary>
        [HttpPut("contact")]
        public async Task<IActionResult> SetContact([FromBody] DpdpContactDto dto, CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            await _settings.SetAsync(new Dictionary<string, string?> { [Breaches.ContactKey] = Clean(dto.Contact, 200) }, Array.Empty<string>(), User.AgentIdOf(), ct);
            return Ok(new { contact = Contact });
        }

        [HttpGet("cases/{id:guid}")]
        public async Task<IActionResult> One(Guid id, CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            var c = await _db.BreachCases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return c == null ? NotFound() : Ok(Row(c, true));
        }

        /// <summary>Opens a case. The 72 hours run from when the hospital became aware (FoundAt), not from now.</summary>
        [HttpPost("cases")]
        public async Task<IActionResult> Open([FromBody] BreachDto dto, CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            var title = Clean(dto.Title, 160);
            if (title == null) return BadRequest(new { message = "Give the case a short name, like \"Lost phone with the field app\"." });
            var found = dto.FoundAt?.ToUniversalTime() ?? DateTime.UtcNow;
            if (found > DateTime.UtcNow.AddMinutes(5)) return BadRequest(new { message = "When you found out can't be in the future." });
            var c = new BreachCase { Title = title, FoundAt = found, OpenedBy = User.AgentIdOf() };
            Apply(c, dto);
            _db.BreachCases.Add(c);
            Log(c, "case opened");
            await _db.SaveChangesAsync(ct);
            return Ok(Row(c, true));
        }

        private static void Apply(BreachCase c, BreachDto d)
        {
            if (d.Title != null) c.Title = Clean(d.Title, 160) ?? c.Title;
            if (d.What != null) c.What = Clean(d.What, 2000);
            if (d.DataInvolved != null) c.DataInvolved = Clean(d.DataInvolved, 1000);
            if (d.PeopleAffected != null) c.PeopleAffected = Math.Clamp(d.PeopleAffected.Value, 0, 10_000_000);
            if (d.LikelyHarm != null) c.LikelyHarm = Clean(d.LikelyHarm, 1000);
            if (d.Where != null) c.Where = Clean(d.Where, 300);
            if (d.Cause != null) c.Cause = Clean(d.Cause, 2000);
            if (d.Measures != null) c.Measures = Clean(d.Measures, 2000);
            if (d.Responsible != null) c.Responsible = Clean(d.Responsible, 500);
            if (d.Prevention != null) c.Prevention = Clean(d.Prevention, 2000);
            if (d.PeopleToldHow != null) c.PeopleToldHow = Clean(d.PeopleToldHow, 300);
            if (d.Lessons != null) c.Lessons = Clean(d.Lessons, 2000);
            c.UpdatedAt = DateTime.UtcNow;
        }

        [HttpPut("cases/{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] BreachDto dto, CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            var c = await _db.BreachCases.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound();
            Apply(c, dto);
            if (dto.FoundAt is DateTime f && f.ToUniversalTime() <= DateTime.UtcNow.AddMinutes(5)) c.FoundAt = f.ToUniversalTime();
            Log(c, "details changed");
            await _db.SaveChangesAsync(ct);
            return Ok(Row(c, true));
        }

        /// <summary>Marks a step done (contain, board_first, people, board_full, close), or undoes it.</summary>
        [HttpPost("cases/{id:guid}/step")]
        public async Task<IActionResult> Step(Guid id, [FromBody] BreachStepDto dto, CancellationToken ct)
        {
            if (NotAdmin() is { } no) return no;
            var c = await _db.BreachCases.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound();
            var step = (dto.Step ?? "").Trim();
            if (Breaches.Mark(c, step, dto.Done, DateTime.UtcNow) is string err) return BadRequest(new { message = err });
            Log(c, $"{step} {(dto.Done ? "done" : "undone")}");
            await _db.SaveChangesAsync(ct);
            return Ok(Row(c, true));
        }
    }
}
