using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class CallbackCreateDto
    {
        public string Phone { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string Reason { get; set; } = string.Empty;
        /// <summary>When to call by; empty = two hours from now in calling hours, else 10 am next morning.</summary>
        public DateTime? DueAt { get; set; }
        public string? AssignedTo { get; set; }
    }

    public class CallbackCloseDto { public string? Outcome { get; set; } }

    public class CallbackUpdateDto
    {
        public DateTime? DueAt { get; set; }
        /// <summary>"" = nobody.</summary>
        public string? AssignedTo { get; set; }
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Call backs: people the team promised to phone. Made from a WhatsApp chat (by the desk or Claude), worked from
    /// the WhatsApp page and the Today page, and marked done with what happened on the call.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/callbacks")]
    [PageAccess(Pages.WhatsApp, Pages.Desk)]
    public class CallbacksController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly CallbackService _svc;

        public CallbacksController(IMarketingDbContext db, CallbackService svc) { _db = db; _svc = svc; }

        private async Task<Dictionary<string, string>> NamesAsync(IEnumerable<string?> ids, CancellationToken ct)
        {
            var list = ids.Where(i => !string.IsNullOrEmpty(i) && !i!.StartsWith("ai:")).Select(i => i!).Distinct().ToList();
            if (list.Count == 0) return new();
            return await _db.Agents.AsNoTracking().Where(a => list.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
        }

        private static string? Who(string? id, Dictionary<string, string> names) =>
            id == null ? null : id.StartsWith("ai:") ? "Claude" : names.GetValueOrDefault(id) ?? id;

        /// <summary>open (late first, then by time), late, today (done today), done, or all; optionally one number.</summary>
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? phone, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var now = DateTime.UtcNow;
            var dayStart = IstClock.TodayStartUtc;
            var all = _db.Callbacks.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(phone)) { var p = LeadInbox.NormalizePhone(phone) ?? phone; all = all.Where(x => x.Phone == p); }
            var counts = new
            {
                open = await all.CountAsync(x => x.Status == "open", ct),
                late = await all.CountAsync(x => x.Status == "open" && x.DueAt < now, ct),
                today = await all.CountAsync(x => x.Status == "done" && x.DoneAt >= dayStart, ct),
            };
            var q = (status ?? "open") switch
            {
                "late" => all.Where(x => x.Status == "open" && x.DueAt < now).OrderBy(x => x.DueAt),
                "today" => all.Where(x => x.Status == "done" && x.DoneAt >= dayStart).OrderByDescending(x => x.DoneAt),
                "done" => all.Where(x => x.Status != "open").OrderByDescending(x => x.DoneAt),
                "all" => all.OrderByDescending(x => x.CreatedAt),
                _ => all.Where(x => x.Status == "open").OrderBy(x => x.DueAt),
            };
            var total = await q.CountAsync(ct);
            var rows = await q.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            var names = await NamesAsync(rows.SelectMany(r => new[] { r.AssignedTo, r.CreatedBy, r.DoneBy }), ct);
            var phones = rows.Select(r => r.Phone).Distinct().ToList();
            var chats = await _db.WaConversations.AsNoTracking().Where(c => phones.Contains(c.Phone))
                .Select(c => new { c.Phone, c.LastMessage, c.LastDirection, c.LastInboundAt }).ToDictionaryAsync(c => c.Phone, ct);
            return Ok(new
            {
                items = rows.Select(r => new
                {
                    id = r.Id, phone = r.Phone, name = r.Name, leadId = r.LeadId, reason = r.Reason, dueAt = r.DueAt, status = r.Status,
                    late = r.Status == "open" && r.DueAt < now, outcome = r.Outcome, createdAt = r.CreatedAt, doneAt = r.DoneAt,
                    assignedTo = r.AssignedTo, assignedName = Who(r.AssignedTo, names), createdBy = Who(r.CreatedBy, names), doneBy = Who(r.DoneBy, names),
                    lastMessage = chats.TryGetValue(r.Phone, out var ch) ? ch.LastMessage : null,
                    windowOpen = chats.TryGetValue(r.Phone, out var ch2) && ch2.LastInboundAt > now.AddHours(-24),
                }),
                total, page, pageSize, counts,
            });
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CallbackCreateDto dto, CancellationToken ct)
        {
            if (dto.AssignedTo is { Length: > 0 } to && !await _db.Agents.AnyAsync(a => a.AgentId == to && a.IsActive, ct))
                return BadRequest(new { message = "That person isn't active." });
            try
            {
                var r = await _svc.CreateAsync(dto.Phone, dto.Name, dto.Reason, dto.DueAt?.ToUniversalTime(), dto.AssignedTo, User.AgentIdOf(), ct);
                return Ok(new { id = r.Callback.Id, dueAt = r.Callback.DueAt, merged = r.Merged, reason = r.Callback.Reason });
            }
            catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        }

        [HttpPatch("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] CallbackUpdateDto dto, CancellationToken ct)
        {
            var cb = await _db.Callbacks.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (cb == null) return NotFound();
            if (cb.Status != "open") return BadRequest(new { message = "This call back is already closed." });
            if (dto.DueAt != null) { cb.DueAt = dto.DueAt.Value.ToUniversalTime(); cb.LateAlertAt = null; }
            if (dto.AssignedTo != null)
            {
                var to = dto.AssignedTo.Length == 0 ? null : dto.AssignedTo;
                if (to != null && !await _db.Agents.AnyAsync(a => a.AgentId == to && a.IsActive, ct)) return BadRequest(new { message = "That person isn't active." });
                cb.AssignedTo = to;
            }
            if (!string.IsNullOrWhiteSpace(dto.Reason)) { var r = dto.Reason.Trim(); cb.Reason = r.Length > 1000 ? r[..1000] : r; }
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>Called them: what happened, in a line.</summary>
        [HttpPost("{id:guid}/done")]
        public async Task<IActionResult> Done(Guid id, [FromBody] CallbackCloseDto? dto, CancellationToken ct)
        {
            var cb = await _svc.CloseAsync(id, "done", dto?.Outcome, User.AgentIdOf(), ct);
            return cb == null ? NotFound() : Ok(new { ok = true, status = cb.Status });
        }

        /// <summary>Not needed any more (they came, or asked not to be called).</summary>
        [HttpPost("{id:guid}/cancel")]
        public async Task<IActionResult> Cancel(Guid id, [FromBody] CallbackCloseDto? dto, CancellationToken ct)
        {
            var cb = await _svc.CloseAsync(id, "cancelled", dto?.Outcome, User.AgentIdOf(), ct);
            return cb == null ? NotFound() : Ok(new { ok = true, status = cb.Status });
        }
    }
}
