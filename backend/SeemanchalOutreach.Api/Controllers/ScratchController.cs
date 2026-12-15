using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class ScratchRowDto
    {
        public string? Name { get; set; }
        public string? Person { get; set; }
        public string? Type { get; set; }
        public string? Phone { get; set; }
        public string? Phone2 { get; set; }
        public string? Address { get; set; }
        public string? Town { get; set; }
        public string? District { get; set; }
        public string? State { get; set; }
        public string? Hours { get; set; }
        public string? Source { get; set; }
        public string? SourceUrl { get; set; }
    }

    public class ScratchAddDto
    {
        public List<ScratchRowDto> Rows { get; set; } = new();
        public Guid? RunId { get; set; }
        /// <summary>true: check only, save nothing.</summary>
        public bool DryRun { get; set; }
        /// <summary>true (Claude's searches): new rows wait in "To check" until someone adds them.</summary>
        public bool Review { get; set; } = true;
    }

    public class ScratchUpdateDto
    {
        public string? Status { get; set; }
        public string? Note { get; set; }
        /// <summary>"" for nobody.</summary>
        public string? OwnerId { get; set; }
        /// <summary>yyyy-MM-dd, "" to clear.</summary>
        public string? NextOn { get; set; }
        public bool? WaConsent { get; set; }
        public string? Name { get; set; }
        public string? Person { get; set; }
        public string? Type { get; set; }
        public string? Address { get; set; }
        public string? Town { get; set; }
    }

    public class ScratchIdsDto
    {
        public List<Guid> Ids { get; set; } = new();
        /// <summary>For accept: every row waiting to be checked.</summary>
        public bool All { get; set; }
    }

    public class ScratchRunDto
    {
        public List<string> Districts { get; set; } = new();
        public List<string> Kinds { get; set; } = new();
        public List<string> Sources { get; set; } = new();
        public string? Note { get; set; }
    }

    public class ScratchRunUpdateDto
    {
        public string? Status { get; set; }
        /// <summary>"District|kind" → how many found (-1 while searching).</summary>
        public Dictionary<string, int>? Progress { get; set; }
        public string? Note { get; set; }
    }

    /// <summary>All contacts → Scratch report: publicly listed contacts to call or visit, and the searches that find them.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    [Route("api/v1/contact-book/scratch")]
    public class ScratchController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IPermissionService _perms;
        private readonly IFileStore _files;
        public ScratchController(IMarketingDbContext db, IPermissionService perms, IFileStore files) { _db = db; _perms = perms; _files = files; }

        private string Me => User.AgentIdOf();
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;

        private static readonly string[] Spoke = { "interested", "callback", "not_interested", "partner" };
        private static readonly string[] Dead = { "wrong", "closed" };

        private IQueryable<ScratchContact> Filter(string? q, string? district, string? type, string? status)
        {
            var x = _db.ScratchContacts.AsNoTracking().AsQueryable();
            x = status == "review" ? x.Where(c => c.Status == "review") : x.Where(c => c.Status != "review");
            if (!string.IsNullOrWhiteSpace(status) && status != "review") x = x.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(district)) x = x.Where(c => c.District == district);
            if (!string.IsNullOrWhiteSpace(type)) x = x.Where(c => c.Type == type);
            var t = (q ?? "").Trim().ToLower();
            if (t.Length >= 2)
            {
                var digits = new string(t.Where(char.IsDigit).ToArray());
                x = digits.Length >= 4
                    ? x.Where(c => c.Phone.Contains(digits) || (c.Phone2 != null && c.Phone2.Contains(digits)))
                    : x.Where(c => c.Name.ToLower().Contains(t) || (c.Person != null && c.Person.ToLower().Contains(t)) || (c.Town != null && c.Town.ToLower().Contains(t)) || (c.Address != null && c.Address.ToLower().Contains(t)));
            }
            return x;
        }

        private static object Row(ScratchContact c, IReadOnlyDictionary<string, string> names) => new
        {
            c.Id, c.Name, c.Person, c.Type, typeLabel = ScratchReport.TypeLabel(c.Type), phone = c.Phone, phoneShow = ScratchReport.ShowPhone(c.Phone),
            phone2 = c.Phone2 != null ? ScratchReport.ShowPhone(c.Phone2) : null, c.Address, c.Town, c.District, c.State, c.Hours, c.Source, c.SourceUrl,
            c.Status, statusLabel = ScratchReport.StatusLabel(c.Status), c.WaConsent, c.Note, c.OwnerId, ownerName = c.OwnerId != null ? names.GetValueOrDefault(c.OwnerId) : null,
            nextOn = c.NextOn?.ToString("yyyy-MM-dd"), c.CalledAt, c.CreatedAt, c.UpdatedAt,
        };

        private async Task<List<(string Id, string Name)>> PeopleAsync(CancellationToken ct)
        {
            var ids = await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            var people = await _db.Agents.AsNoTracking().Where(a => ids.Contains(a.AgentId) && a.IsActive).Select(a => new { a.AgentId, a.Name }).ToListAsync(ct);
            return people.OrderBy(p => p.Name).Select(p => (p.AgentId, p.Name)).ToList();
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? district, [FromQuery] string? type, [FromQuery] string? status,
            [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default)
        {
            size = Math.Clamp(size, 10, 200);
            page = Math.Max(1, page);
            var hits = Filter(q, district, type, status);
            var total = await hits.CountAsync(ct);
            var rows = await hits.OrderBy(c => c.Status == "new" ? 0 : 1).ThenBy(c => c.NextOn == null).ThenBy(c => c.NextOn).ThenByDescending(c => c.CreatedAt)
                .Skip((page - 1) * size).Take(size).ToListAsync(ct);

            var all = await _db.ScratchContacts.AsNoTracking().GroupBy(c => new { c.District, c.Status }).Select(g => new { g.Key.District, g.Key.Status, n = g.Count() }).ToListAsync(ct);
            var kept = all.Where(a => a.Status != "review").ToList();
            var people = await PeopleAsync(ct);
            var names = people.ToDictionary(p => p.Id, p => p.Name);
            return Ok(new
            {
                total, page, size,
                rows = rows.Select(c => Row(c, names)),
                counts = new
                {
                    total = kept.Sum(a => a.n),
                    fresh = kept.Where(a => a.Status == "new").Sum(a => a.n),
                    spoke = kept.Where(a => Spoke.Contains(a.Status)).Sum(a => a.n),
                    interested = kept.Where(a => a.Status == "interested").Sum(a => a.n),
                    partners = kept.Where(a => a.Status == "partner").Sum(a => a.n),
                    dead = kept.Where(a => Dead.Contains(a.Status)).Sum(a => a.n),
                    review = all.Where(a => a.Status == "review").Sum(a => a.n),
                },
                districts = ScratchReport.Districts.Select(d => new
                {
                    name = d,
                    n = kept.Where(a => a.District == d).Sum(a => a.n),
                    called = kept.Where(a => a.District == d && a.Status != "new").Sum(a => a.n),
                }),
                types = ScratchReport.Types.Select(t => new { key = t.Key, label = t.Label }),
                statuses = ScratchReport.Statuses.Where(s => s.Key != "review").Select(s => new { key = s.Key, label = s.Label }),
                people = people.Select(p => new { agentId = p.Id, name = p.Name }),
            });
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var c = await _db.ScratchContacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound(new { message = "Not found." });
            var names = (await PeopleAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
            var who = ScratchReport.HistoryOf(c).Select(h => h.By).Where(b => !names.ContainsKey(b)).Distinct().ToList();
            foreach (var w in await _db.Agents.AsNoTracking().Where(a => who.Contains(a.AgentId)).Select(a => new { a.AgentId, a.Name }).ToListAsync(ct)) names[w.AgentId] = w.Name;
            return Ok(new
            {
                record = Row(c, names),
                sources = ScratchReport.SourcesOf(c).Select(s => new { label = s.Label, url = s.Url, at = s.At }),
                history = ScratchReport.HistoryOf(c).Select(h => new { at = h.At, by = h.By == "claude" ? "Claude" : names.GetValueOrDefault(h.By, h.By), text = h.Text }),
            });
        }

        /// <summary>Adds rows (Claude's searches, or a list someone gives). A number already here gets the new source added, not a second record.</summary>
        [HttpPost]
        public async Task<IActionResult> Add([FromBody] ScratchAddDto dto, CancellationToken ct)
        {
            if (dto.Rows.Count == 0) return BadRequest(new { message = "No rows." });
            if (dto.Rows.Count > 300) return BadRequest(new { message = "Up to 300 rows at a time." });
            ScratchRun? run = dto.RunId != null ? await _db.ScratchRuns.FirstOrDefaultAsync(r => r.Id == dto.RunId, ct) : null;
            if (dto.RunId != null && run == null) return BadRequest(new { message = "That search isn't here." });

            var by = Me == "" ? "claude" : Me;
            var phones = dto.Rows.Select(r => ScratchReport.Phone(r.Phone)).Where(p => p != null).Select(p => p!).Distinct().ToList();
            var existing = await _db.ScratchContacts.Where(c => phones.Contains(c.Phone)).ToDictionaryAsync(c => c.Phone, ct);
            var added = new List<object>(); var merged = new List<object>(); var refused = new List<object>();
            var seen = new HashSet<string>();
            var now = DateTime.UtcNow;
            for (var i = 0; i < dto.Rows.Count; i++)
            {
                var r = dto.Rows[i];
                var type = (r.Type ?? "").Trim().ToLowerInvariant();
                var why = ScratchReport.Refuse(r.Name, type, r.Source, ScratchReport.Clip(r.SourceUrl, 500));
                var phone = ScratchReport.Phone(r.Phone);
                var district = ScratchReport.District(r.District) ?? ScratchReport.District(r.Town) ?? ScratchReport.District(r.Address);
                if (why == null && phone == null) why = "No whole phone number (10-digit mobile, or a landline with its STD code).";
                if (why == null && district == null) why = "Not in a district this report covers: " + string.Join(", ", ScratchReport.Districts) + ".";
                if (why != null) { refused.Add(new { row = i + 1, name = r.Name, why }); continue; }
                if (!seen.Add(phone!)) { merged.Add(new { row = i + 1, name = r.Name, into = "an earlier row in this list" }); continue; }
                if (existing.TryGetValue(phone!, out var had))
                {
                    if (!dto.DryRun)
                    {
                        ScratchReport.AddSource(had, r.Source!.Trim(), ScratchReport.Clip(r.SourceUrl, 500));
                        had.Phone2 ??= ScratchReport.Phone(r.Phone2) is { } p2 && p2 != had.Phone ? p2 : null;
                        had.Address ??= ScratchReport.Clip(r.Address, 300);
                        had.Town ??= ScratchReport.Clip(r.Town, 80);
                        had.Person ??= ScratchReport.Clip(r.Person, 120);
                        had.UpdatedAt = now;
                    }
                    merged.Add(new { row = i + 1, name = r.Name, into = had.Name });
                    continue;
                }
                var c = new ScratchContact
                {
                    Name = ScratchReport.Clip(r.Name, 160)!, Person = ScratchReport.Clip(r.Person, 120), Type = type, Phone = phone!,
                    Phone2 = ScratchReport.Phone(r.Phone2) is { } q2 && q2 != phone ? q2 : null, Address = ScratchReport.Clip(r.Address, 300), Town = ScratchReport.Clip(r.Town, 80),
                    District = district!, State = ScratchReport.Clip(r.State, 40) ?? (district is "Uttar Dinajpur" or "Malda" ? "West Bengal" : "Bihar"),
                    Hours = ScratchReport.Clip(r.Hours, 80), Source = ScratchReport.Clip(r.Source, 120)!, SourceUrl = ScratchReport.Clip(r.SourceUrl, 500),
                    Status = dto.Review ? "review" : "new", RunId = run?.Id, CreatedBy = by, CreatedAt = now, UpdatedAt = now,
                };
                ScratchReport.AddHistory(c, by, $"Found on {c.Source}" + (dto.Review ? ", waiting to be checked" : ""));
                if (!dto.DryRun) { _db.ScratchContacts.Add(c); existing[phone!] = c; }
                added.Add(new { row = i + 1, name = c.Name, phone = ScratchReport.ShowPhone(c.Phone), c.District });
            }
            if (!dto.DryRun)
            {
                if (run != null) { run.Found += added.Count + merged.Count; run.UpdatedAt = now; if (run.Status == "requested") run.Status = "running"; }
                await _db.SaveChangesAsync(ct);
            }
            return Ok(new { dryRun = dto.DryRun, added = added.Count, merged = merged.Count, refused = refused.Count, addedRows = added.Take(50), mergedRows = merged.Take(50), refusedRows = refused });
        }

        [HttpPatch("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] ScratchUpdateDto dto, CancellationToken ct)
        {
            var c = await _db.ScratchContacts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound(new { message = "Not found." });
            var me = Me;
            var changes = new List<string>();
            if (dto.Status != null && dto.Status != c.Status)
            {
                if (ScratchReport.Statuses.All(s => s.Key != dto.Status) || dto.Status == "review") return BadRequest(new { message = "Unknown status." });
                changes.Add($"{ScratchReport.StatusLabel(c.Status)} → {ScratchReport.StatusLabel(dto.Status)}");
                if (c.Status is "new" or "review" && dto.Status != "new") c.CalledAt ??= DateTime.UtcNow;
                c.Status = dto.Status;
            }
            if (dto.WaConsent != null && dto.WaConsent != c.WaConsent)
            {
                c.WaConsent = dto.WaConsent.Value;
                changes.Add(c.WaConsent ? "Agreed to WhatsApp updates" : "No WhatsApp updates");
            }
            if (dto.OwnerId != null && dto.OwnerId != (c.OwnerId ?? ""))
            {
                c.OwnerId = dto.OwnerId == "" ? null : dto.OwnerId;
                var n = c.OwnerId == null ? "nobody" : await _db.Agents.AsNoTracking().Where(a => a.AgentId == c.OwnerId).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? c.OwnerId;
                changes.Add($"Handled by {n}");
            }
            if (dto.NextOn != null)
            {
                DateOnly? d = dto.NextOn == "" ? null : DateOnly.TryParseExact(dto.NextOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var x) ? x : (DateOnly?)DateOnly.MinValue;
                if (d == DateOnly.MinValue) return BadRequest(new { message = "Date as yyyy-MM-dd." });
                if (d != c.NextOn) { c.NextOn = d; changes.Add(d == null ? "No next step date" : $"Next step on {d:d MMM}"); }
            }
            if (dto.Note != null && dto.Note.Trim() != (c.Note ?? ""))
            {
                c.Note = ScratchReport.Clip(dto.Note, 2000);
                if (c.Note != null) changes.Add("Note: " + (c.Note.Length > 140 ? c.Note[..140] + "…" : c.Note));
            }
            if (dto.Name != null && ScratchReport.Clip(dto.Name, 160) is { Length: >= 2 } nm && nm != c.Name) { c.Name = nm; changes.Add("Name corrected"); }
            if (dto.Person != null) c.Person = ScratchReport.Clip(dto.Person, 120);
            if (dto.Type != null && ScratchReport.Types.Any(t => t.Key == dto.Type)) c.Type = dto.Type;
            if (dto.Address != null) c.Address = ScratchReport.Clip(dto.Address, 300);
            if (dto.Town != null) c.Town = ScratchReport.Clip(dto.Town, 80);
            c.UpdatedAt = DateTime.UtcNow;
            if (changes.Count > 0) ScratchReport.AddHistory(c, me, string.Join(" · ", changes));
            await _db.SaveChangesAsync(ct);
            var names = (await PeopleAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
            return Ok(Row(c, names));
        }

        /// <summary>Claude's finds, waiting to be checked (the first 100).</summary>
        [HttpGet("review")]
        public async Task<IActionResult> Review(CancellationToken ct)
        {
            var rows = await _db.ScratchContacts.AsNoTracking().Where(c => c.Status == "review").OrderBy(c => c.District).ThenBy(c => c.Name).Take(100).ToListAsync(ct);
            var total = await _db.ScratchContacts.CountAsync(c => c.Status == "review", ct);
            var names = new Dictionary<string, string>();
            return Ok(new { total, rows = rows.Select(c => Row(c, names)) });
        }

        [HttpPost("review/accept")]
        public async Task<IActionResult> Accept([FromBody] ScratchIdsDto dto, CancellationToken ct)
        {
            var q = _db.ScratchContacts.Where(c => c.Status == "review");
            if (!dto.All) q = q.Where(c => dto.Ids.Contains(c.Id));
            var rows = await q.ToListAsync(ct);
            var now = DateTime.UtcNow;
            foreach (var c in rows) { c.Status = "new"; c.UpdatedAt = now; ScratchReport.AddHistory(c, Me, "Checked and added to the Scratch report"); }
            foreach (var g in rows.Where(c => c.RunId != null).GroupBy(c => c.RunId))
            {
                var run = await _db.ScratchRuns.FirstOrDefaultAsync(r => r.Id == g.Key, ct);
                if (run != null) run.Added += g.Count();
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { added = rows.Count });
        }

        [HttpPost("review/remove")]
        public async Task<IActionResult> RemoveReview([FromBody] ScratchIdsDto dto, CancellationToken ct)
        {
            var rows = await _db.ScratchContacts.Where(c => c.Status == "review" && dto.Ids.Contains(c.Id)).ToListAsync(ct);
            _db.ScratchContacts.RemoveRange(rows);
            await _db.SaveChangesAsync(ct);
            return Ok(new { removed = rows.Count });
        }

        [HttpGet("export")]
        public async Task<IActionResult> Export([FromQuery] string? q, [FromQuery] string? district, [FromQuery] string? type, [FromQuery] string? status, CancellationToken ct)
        {
            var rows = await Filter(q, district, type, status == "review" ? null : status).OrderBy(c => c.District).ThenBy(c => c.Type).ThenBy(c => c.Name).Take(20000).ToListAsync(ct);
            var names = (await PeopleAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
            static string Cell(string? v) => v == null ? "" : v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
            var sb = new StringBuilder("Name,Person,Type,Phone,Other phone,Address,Town / block,District,State,Hours,Found on,Source link,Status,WhatsApp OK,Handled by,Next step,Note\r\n");
            foreach (var c in rows)
                sb.Append(string.Join(",", Cell(c.Name), Cell(c.Person), Cell(ScratchReport.TypeLabel(c.Type)), Cell(ScratchReport.ShowPhone(c.Phone)), Cell(c.Phone2 != null ? ScratchReport.ShowPhone(c.Phone2) : null),
                    Cell(c.Address), Cell(c.Town), Cell(c.District), Cell(c.State), Cell(c.Hours), Cell(c.Source), Cell(c.SourceUrl), Cell(ScratchReport.StatusLabel(c.Status)),
                    c.WaConsent ? "yes" : "", Cell(c.OwnerId != null ? names.GetValueOrDefault(c.OwnerId, c.OwnerId) : null), c.NextOn?.ToString("yyyy-MM-dd") ?? "", Cell(c.Note))).Append("\r\n");
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"scratch-report-{IstClock.NowIst:yyyy-MM-dd}.csv");
        }

        // ───────────────────────────── Searches (Find more contacts) ─────────────────────────────

        private static object RunView(ScratchRun r) => new
        {
            r.Id, districts = r.Districts.Split(',', StringSplitOptions.RemoveEmptyEntries), kinds = r.Kinds.Split(',', StringSplitOptions.RemoveEmptyEntries),
            sources = r.Sources.Split(',', StringSplitOptions.RemoveEmptyEntries), r.Status, r.Searched, r.Total, r.Found, r.Added, progress = ScratchReport.ProgressOf(r),
            r.Note, r.CreatedBy, r.CreatedAt, r.UpdatedAt,
        };

        [HttpGet("runs")]
        public async Task<IActionResult> Runs([FromQuery] bool open = false, CancellationToken ct = default)
        {
            var q = _db.ScratchRuns.AsNoTracking().AsQueryable();
            if (open) q = q.Where(r => r.Status == "requested" || r.Status == "running");
            var rows = await q.OrderByDescending(r => r.CreatedAt).Take(20).ToListAsync(ct);
            return Ok(new
            {
                runs = rows.Select(RunView),
                districts = ScratchReport.Districts,
                kinds = ScratchReport.Types.Select(t => new { key = t.Key, label = t.Label }),
                sources = ScratchReport.Sources.Select(s => new { key = s.Key, label = s.Label }),
            });
        }

        [HttpPost("runs")]
        public async Task<IActionResult> AddRun([FromBody] ScratchRunDto dto, CancellationToken ct)
        {
            var d = dto.Districts.Where(x => ScratchReport.Districts.Contains(x)).Distinct().ToList();
            var k = dto.Kinds.Where(x => ScratchReport.Types.Any(t => t.Key == x)).Distinct().ToList();
            var s = dto.Sources.Where(x => ScratchReport.Sources.Any(t => t.Key == x)).Distinct().ToList();
            if (d.Count == 0 || k.Count == 0 || s.Count == 0) return BadRequest(new { message = "Pick at least one district, one kind of place and one place to look." });
            if (await _db.ScratchRuns.AnyAsync(r => r.Status == "requested" || r.Status == "running", ct)) return Conflict(new { message = "A search is already waiting or running. Let it finish first." });
            var run = new ScratchRun
            {
                Districts = string.Join(",", d), Kinds = string.Join(",", k), Sources = string.Join(",", s), Total = d.Count * k.Count,
                Note = ScratchReport.Clip(dto.Note, 500), CreatedBy = await MyNameAsync(ct),
            };
            _db.ScratchRuns.Add(run);
            await _db.SaveChangesAsync(ct);
            return Ok(RunView(run));
        }

        /// <summary>Progress from whoever runs the search (Claude), or cancelling it.</summary>
        [HttpPatch("runs/{id:guid}")]
        public async Task<IActionResult> UpdateRun(Guid id, [FromBody] ScratchRunUpdateDto dto, CancellationToken ct)
        {
            var r = await _db.ScratchRuns.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r == null) return NotFound(new { message = "Not found." });
            if (dto.Status != null)
            {
                if (dto.Status is not ("running" or "done" or "cancelled")) return BadRequest(new { message = "Status: running, done or cancelled." });
                r.Status = dto.Status;
            }
            if (dto.Progress != null)
            {
                var p = ScratchReport.ProgressOf(r);
                foreach (var (key, n) in dto.Progress.Take(200)) if (key.Length <= 60 && key.Contains('|')) p[key] = n;
                r.ProgressJson = JsonSerializer.Serialize(p);
                r.Searched = p.Count(x => x.Value >= 0);
            }
            if (dto.Note != null) r.Note = ScratchReport.Clip(dto.Note, 500);
            r.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(RunView(r));
        }

        // ───────────────────────────── Signboard photos and lists ─────────────────────────────

        private const long MaxUpload = 15_000_000;
        private static readonly Dictionary<string, string> UploadTypes = new()
        {
            [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp",
            [".pdf"] = "application/pdf", [".csv"] = "text/csv", [".txt"] = "text/plain",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".xls"] = "application/vnd.ms-excel",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        };

        private static object UploadView(ScratchUpload u) => new
        {
            u.Id, u.Kind, u.FileName, u.Mime, u.Size, u.District, u.Town, u.Note, u.Status, u.Records, u.ReadNote, u.ByName, u.CreatedAt, u.ReadAt,
        };

        /// <summary>A signboard photo, or a list (Excel, CSV, PDF, Word, a photo of a printed list), for Claude to read into records.</summary>
        [HttpPost("uploads")]
        [RequestSizeLimit(MaxUpload + 1_000_000)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload + 1_000_000)]
        public async Task<IActionResult> Upload([FromForm] IFormFile file, [FromForm] string? kind, [FromForm] string? district, [FromForm] string? town, [FromForm] string? note, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return BadRequest(new { message = "Choose a file." });
            if (file.Length > MaxUpload) return BadRequest(new { message = "Files can be up to 15 MB." });
            var ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            if (!UploadTypes.TryGetValue(ext, out var mime)) return BadRequest(new { message = "Upload a photo (JPG, PNG), or a list as Excel, CSV, PDF or Word." });
            await using var s = file.OpenReadStream();
            var head = new byte[(int)Math.Min(512, file.Length)];
            var read = 0;
            while (read < head.Length) { var n = await s.ReadAsync(head.AsMemory(read), ct); if (n == 0) break; read += n; }
            if (!WorkDocsController.LooksLike(ext, head[..read])) return BadRequest(new { message = "This file isn't what its name says. Save it again and upload that." });
            s.Position = 0;
            var name = Path.GetFileName(file.FileName ?? "file" + ext);
            if (name.Length > 150) name = name[^150..];
            var key = await _files.SaveAsync("scratch", name, s, mime, ct);
            var d = ScratchReport.District(district);
            var u = new ScratchUpload
            {
                Kind = kind == "list" || !mime.StartsWith("image/") ? "list" : "photo", FileKey = key, FileName = name, Mime = mime, Size = (int)file.Length,
                District = d, Town = ScratchReport.Clip(town, 80), Note = ScratchReport.Clip(note, 300), By = Me, ByName = await MyNameAsync(ct),
            };
            _db.ScratchUploads.Add(u);
            await _db.SaveChangesAsync(ct);
            return Ok(UploadView(u));
        }

        [HttpGet("uploads")]
        public async Task<IActionResult> Uploads([FromQuery] string? status, CancellationToken ct)
        {
            var q = _db.ScratchUploads.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(u => u.Status == status);
            var rows = await q.OrderBy(u => u.Status == "waiting" ? 0 : 1).ThenByDescending(u => u.CreatedAt).Take(100).ToListAsync(ct);
            var waiting = await _db.ScratchUploads.CountAsync(u => u.Status == "waiting", ct);
            return Ok(new { waiting, uploads = rows.Select(UploadView) });
        }

        /// <summary>The photo or file itself.</summary>
        [HttpGet("uploads/{id:guid}/content")]
        public async Task<IActionResult> UploadContent(Guid id, CancellationToken ct)
        {
            var u = await _db.ScratchUploads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (u == null) return NotFound(new { message = "Not found." });
            var f = await _files.OpenAsync(u.FileKey, ct);
            if (f == null) return NotFound(new { message = "The file is no longer stored." });
            return File(f.Value.Content, u.Mime, u.FileName);
        }

        public class ScratchUploadDoneDto
        {
            /// <summary>read | skipped | waiting</summary>
            public string? Status { get; set; }
            public int? Records { get; set; }
            public string? Note { get; set; }
        }

        /// <summary>Marks a photo or list as read (with how many records it gave), or skipped with why.</summary>
        [HttpPatch("uploads/{id:guid}")]
        public async Task<IActionResult> UploadDone(Guid id, [FromBody] ScratchUploadDoneDto dto, CancellationToken ct)
        {
            var u = await _db.ScratchUploads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (u == null) return NotFound(new { message = "Not found." });
            if (dto.Status != null)
            {
                if (dto.Status is not ("read" or "skipped" or "waiting")) return BadRequest(new { message = "Status: read, skipped or waiting." });
                u.Status = dto.Status;
                u.ReadAt = dto.Status == "waiting" ? null : DateTime.UtcNow;
            }
            if (dto.Records != null) u.Records = Math.Max(0, dto.Records.Value);
            if (dto.Note != null) u.ReadNote = ScratchReport.Clip(dto.Note, 500);
            await _db.SaveChangesAsync(ct);
            return Ok(UploadView(u));
        }
    }
}
