using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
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
    public class ContentMarkDto
    {
        /// <summary>post | script | task</summary>
        public string? Source { get; set; }
        public string? Id { get; set; }
        public string? Platform { get; set; }
        public string? Url { get; set; }
        public bool? Remove { get; set; }
        public string? Note { get; set; }
    }

    public class ContentTaskDto
    {
        public string? Kind { get; set; }
        public string? Title { get; set; }
        public string? Note { get; set; }
        /// <summary>India date and time, yyyy-MM-ddTHH:mm.</summary>
        public string? Due { get; set; }
        public string? Owner { get; set; }
        public List<string>? Platforms { get; set; }
        public bool? Remind { get; set; }
        public bool? RepeatWeekly { get; set; }
    }

    public class ContentDoneDto { public bool? Undo { get; set; } }

    /// <summary>
    /// The Content tracker on Today: the week's posts, videos, broadcasts, Google posts and hand tasks by platform, marking
    /// a platform posted (with its link) and the hand tasks themselves. Marks remember who made them and whether Claude did.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/content")]
    [PageAccess(Pages.Social, Pages.Work)]
    public class ContentController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly ContentTracker _tracker;
        private readonly BrandPlanService _plan;
        private readonly SocialHubService _hub;
        private readonly IPermissionService _perms;
        private readonly IAuditActor _actor;

        public ContentController(IMarketingDbContext db, ContentTracker tracker, BrandPlanService plan, SocialHubService hub, IPermissionService perms, IAuditActor actor)
        { _db = db; _tracker = tracker; _plan = plan; _hub = hub; _perms = perms; _actor = actor; }

        private string Me => User.AgentIdOf();
        private IActionResult No(string message) => BadRequest(new { message });
        private async Task<bool> CanEditAsync() => User.IsAdmin() || await _perms.GetLevelAsync(User, Pages.Social, Pages.Work) >= Pages.Edit;

        /// <summary>A week from its Monday (default this week), with the counts, what is late and who can be an owner.</summary>
        [HttpGet("week")]
        public async Task<IActionResult> Week([FromQuery] string? start, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var day = DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : today;
            var monday = ContentTracker.WeekStart(day);
            var rows = await _tracker.WeekAsync(monday, DateTime.UtcNow, ct);
            var people = (await _db.Agents.AsNoTracking().Where(a => a.IsActive).Select(a => new { id = a.AgentId, name = a.Name, a.Role }).ToListAsync(ct))
                .Where(a => RoleChecks.IsDashboardRole(a.Role)).OrderBy(a => a.name).ToList();
            return Ok(new
            {
                week = monday.ToString("yyyy-MM-dd"), to = monday.AddDays(6).ToString("yyyy-MM-dd"), thisWeek = ContentTracker.WeekStart(today).ToString("yyyy-MM-dd"),
                columns = ContentTracker.Columns.Select(c => new { key = c.Key, label = c.Label, platforms = c.Platforms.Select(p => new { key = p, label = ContentTracker.PlatformLabels[p] }) }),
                rows, counts = ContentTracker.Counts(rows), late = ContentTracker.LateLines(rows), kinds = ContentTracker.TaskKinds,
                people = people.Select(p => new { p.id, p.name }).Append(new { id = "claude", name = "Claude" }), canEdit = await CanEditAsync(),
            });
        }

        /// <summary>
        /// Marks one platform posted (with its link) or takes the mark off: a Brand Studio post, a video script or a hand
        /// task. Broadcasts and Google posts mark themselves when NexMarket sends them.
        /// </summary>
        [HttpPost("mark")]
        public async Task<IActionResult> Mark([FromBody] ContentMarkDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return StatusCode(403, new { message = "You can see the tracker but not change it." });
            var platform = dto.Platform?.Trim().ToLowerInvariant();
            if (platform == null || !ContentTracker.PlatformLabels.ContainsKey(platform)) return No("Pick the platform.");
            if (!Guid.TryParse(dto.Id, out var id)) return No("Which piece?");
            var mark = new PubMarkDto { Platform = platform, Url = dto.Url, Remove = dto.Remove, Note = dto.Note };
            switch (dto.Source)
            {
                case "post":
                {
                    var all = _plan.Posts();
                    var p = all.FirstOrDefault(x => x.Id == id);
                    if (p == null) return NotFound();
                    if (p.Status is not ("approved" or "scheduled" or "out")) return No("Only a post the doctor approved can be marked posted.");
                    if (!p.Channels.Any(c => c.Platform == platform && c.On)) return No("This post has no text for that platform.");
                    var err = await BrandPlanController.ApplyMarkAsync(_db, _hub, p.Marks, platform, mark, p.HubPostId, Me, _actor.Source, ct);
                    if (err != null) return No(err);
                    p.UpdatedAt = DateTime.UtcNow;
                    await _plan.SavePostsAsync(all, Me, ct);
                    break;
                }
                case "script":
                {
                    var all = _plan.Scripts();
                    var s = all.FirstOrDefault(x => x.Id == id);
                    if (s == null) return NotFound();
                    if (s.Status is not ("approved" or "recorded" or "out")) return No("The doctor approves the script first.");
                    if (!BrandPlanService.VideoPlatforms.Contains(platform)) return No("Videos go on Instagram, Facebook, YouTube, Snapchat, ShareChat or the WhatsApp Channel.");
                    if (s.Status == "approved" && dto.Remove != true) { s.Status = "recorded"; s.RecordedAt ??= DateTime.UtcNow; }
                    var err = await BrandPlanController.ApplyMarkAsync(_db, _hub, s.Marks, platform, mark, null, Me, _actor.Source, ct);
                    if (err != null) return No(err);
                    s.UpdatedAt = DateTime.UtcNow;
                    await _plan.SaveScriptsAsync(all, Me, ct);
                    break;
                }
                case "task":
                {
                    var t = await _db.ContentTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
                    if (t == null) return NotFound();
                    if (!ContentTracker.PlatformsOf(t).Contains(platform)) return No("This task isn't meant for that platform. Add it to the task first.");
                    var marks = ContentTracker.MarksOf(t);
                    var err = await BrandPlanController.ApplyMarkAsync(_db, _hub, marks, platform, mark, null, Me, _actor.Source, ct);
                    if (err != null) return No(err);
                    ContentTracker.SetMarks(t, marks);
                    var all = ContentTracker.PlatformsOf(t);
                    if (all.All(p => marks.Any(m => m.Platform == p))) { t.DoneAt ??= DateTime.UtcNow; t.DoneBy ??= Me; t.DoneVia ??= _actor.Source; }
                    else { t.DoneAt = null; t.DoneBy = null; t.DoneVia = null; }
                    t.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(ct);
                    break;
                }
                default: return No("Broadcasts and Google posts mark themselves when they go out.");
            }
            return await Week(null, ct);
        }

        private static string? Trim(string? s, int max) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length > max ? s[..max] : s; }

        public static DateTime? DueOf(string? s) =>
            DateTime.TryParseExact(s, new[] { "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? DateTime.SpecifyKind(d - IstClock.Offset, DateTimeKind.Utc) : null;

        private async Task<string?> ApplyAsync(ContentTask t, ContentTaskDto dto, bool isNew, CancellationToken ct)
        {
            if (dto.Kind != null || isNew)
            {
                var kind = (dto.Kind ?? "other").Trim().ToLowerInvariant();
                if (!ContentTracker.TaskKinds.Contains(kind)) return "Pick shoot, post, reel, camp, print or other.";
                t.Kind = kind;
            }
            if (dto.Title != null || isNew)
            {
                var title = Trim(dto.Title, 200);
                if (title == null) return "Write what needs doing.";
                t.Title = title;
            }
            if (dto.Due != null || isNew)
            {
                var due = DueOf(dto.Due);
                if (due == null) return "Pick the day and time.";
                t.DueAt = due.Value;
            }
            if (dto.Owner != null)
            {
                var owner = dto.Owner.Trim();
                if (owner.Length == 0) t.Owner = null;
                else if (owner == "claude" || await _db.Agents.AnyAsync(a => a.AgentId == owner, ct)) t.Owner = owner;
                else return "That person isn't in NexMarket.";
            }
            else if (isNew) t.Owner = Me;
            if (dto.Platforms != null)
            {
                var ps = dto.Platforms.Select(p => p.Trim().ToLowerInvariant()).Distinct().ToList();
                if (ps.Any(p => !ContentTracker.PlatformLabels.ContainsKey(p))) return "One of the platforms isn't known.";
                t.PlatformsJson = JsonSerializer.Serialize(ps);
            }
            if (dto.Note != null) t.Note = Trim(dto.Note, 500);
            if (dto.Remind != null) t.Remind = dto.Remind.Value;
            if (dto.RepeatWeekly != null) t.RepeatWeekly = dto.RepeatWeekly.Value;
            t.UpdatedAt = DateTime.UtcNow;
            return null;
        }

        /// <summary>Adds a hand task: a shoot, a camp post, a print, a reel made on a phone.</summary>
        [HttpPost("tasks")]
        public async Task<IActionResult> AddTask([FromBody] ContentTaskDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return StatusCode(403, new { message = "You can see the tracker but not change it." });
            var t = new ContentTask { CreatedBy = Me };
            var err = await ApplyAsync(t, dto, true, ct);
            if (err != null) return No(err);
            _db.ContentTasks.Add(t);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = t.Id, row = ContentTracker.TaskRow(t, DateTime.UtcNow) });
        }

        [HttpPut("tasks/{id:guid}")]
        public async Task<IActionResult> UpdateTask(Guid id, [FromBody] ContentTaskDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return StatusCode(403, new { message = "You can see the tracker but not change it." });
            var t = await _db.ContentTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t == null) return NotFound();
            var err = await ApplyAsync(t, dto, false, ct);
            if (err != null) return No(err);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = t.Id, row = ContentTracker.TaskRow(t, DateTime.UtcNow) });
        }

        /// <summary>Marks a hand task done (or not done again with undo).</summary>
        [HttpPost("tasks/{id:guid}/done")]
        public async Task<IActionResult> Done(Guid id, [FromBody] ContentDoneDto? dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return StatusCode(403, new { message = "You can see the tracker but not change it." });
            var t = await _db.ContentTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t == null) return NotFound();
            if (dto?.Undo == true) { t.DoneAt = null; t.DoneBy = null; t.DoneVia = null; }
            else { t.DoneAt = DateTime.UtcNow; t.DoneBy = Me; t.DoneVia = _actor.Source; }
            t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = t.Id, row = ContentTracker.TaskRow(t, DateTime.UtcNow) });
        }

        /// <summary>Takes a hand task off the tracker (kept, not deleted).</summary>
        [HttpPost("tasks/{id:guid}/skip")]
        public async Task<IActionResult> Skip(Guid id, CancellationToken ct)
        {
            if (!await CanEditAsync()) return StatusCode(403, new { message = "You can see the tracker but not change it." });
            var t = await _db.ContentTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t == null) return NotFound();
            t.SkippedAt = DateTime.UtcNow; t.RepeatWeekly = false; t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }
    }
}
