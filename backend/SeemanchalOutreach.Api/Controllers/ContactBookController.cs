using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>All contacts: every phone number from every list, once, to call or to send a WhatsApp broadcast to.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    [Route("api/v1/contact-book")]
    public class ContactBookController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        public ContactBookController(IMarketingDbContext db) { _db = db; }

        private static List<string> Split(string? v) => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? groups, [FromQuery] string? district, [FromQuery] string? block,
            [FromQuery] string? status, [FromQuery] bool hideStopped = false, [FromQuery] int page = 1, [FromQuery] int size = 50, CancellationToken ct = default)
        {
            size = Math.Clamp(size, 10, 200);
            page = Math.Max(1, page);
            var all = await ContactBook.AllAsync(_db, ct);
            var gs = Split(groups).Where(g => BroadcastPeople.Groups.Any(x => x.Code == g)).ToList();
            var hits = ContactBook.Filter(all, q, gs, district, block, status, hideStopped).ToList();
            return Ok(new
            {
                total = hits.Count,
                everyone = all.Count,
                canMessage = hits.Count(c => !c.Stopped),
                stopped = hits.Count(c => c.Stopped),
                page, size,
                rows = hits.Skip((page - 1) * size).Take(size).Select(c => new
                {
                    phone = c.Phone, name = c.Name, groups = c.Groups, types = c.Types, panchayat = c.Panchayat, block = c.Block, district = c.District,
                    leadId = c.LeadId, leadStatus = c.LeadStatus, leadSource = c.LeadSource, partnerId = c.PartnerId, lastAt = c.LastAt,
                    stopped = c.Stopped, noConsent = c.NoConsent,
                }),
                groupCounts = BroadcastPeople.Groups.Select(g => new { code = g.Code, label = g.Label, count = all.Count(c => c.Groups.Contains(g.Code)) }),
                districts = all.Where(c => c.District != null).GroupBy(c => c.District!).Select(g => new
                {
                    name = g.Key, count = g.Count(),
                    blocks = g.Where(c => c.Block != null).GroupBy(c => c.Block!).Select(b => new { name = b.Key, count = b.Count() }).OrderBy(b => b.name).ToList(),
                }).OrderBy(d => d.name).ToList(),
                noPlace = all.Count(c => c.District == null && c.Block == null),
            });
        }

        public class UploadDto
        {
            /// <summary>The list's name, e.g. "Radiology patients".</summary>
            public string? List { get; set; }
            /// <summary>The CSV text: a first row of column names (Phone/Mobile/Contact needed; Name, Referred by, Last visit used).</summary>
            public string? Text { get; set; }
            /// <summary>Everyone in this file agreed to WhatsApp messages from the hospital.</summary>
            public bool Consent { get; set; }
            /// <summary>Only check the file and count, without saving.</summary>
            public bool DryRun { get; set; }
        }

        /// <summary>The uploaded lists, with how many people each has.</summary>
        [HttpGet("lists")]
        public async Task<IActionResult> Lists(CancellationToken ct)
        {
            var rows = await _db.UploadedContacts.AsNoTracking().GroupBy(u => u.ListName)
                .Select(g => new { name = g.Key, people = g.Count(), agreed = g.Count(u => u.Consent), updatedAt = g.Max(u => u.UpdatedAt) }).ToListAsync(ct);
            return Ok(rows.OrderByDescending(r => r.updatedAt));
        }

        /// <summary>Upload a CSV of names and numbers into a list (new numbers added, known ones refreshed).</summary>
        [HttpPost("upload")]
        [RequestSizeLimit(8_000_000)]
        public async Task<IActionResult> Upload([FromBody] UploadDto dto, CancellationToken ct)
        {
            var list = UploadedLists.CleanName(dto.List);
            if (list == null) return BadRequest(new { message = "Give the list a name (2 to 80 characters), e.g. Radiology patients." });
            var p = UploadedLists.Parse(dto.Text ?? "");
            if (p.Problem != null) return BadRequest(new { message = p.Problem, bad = p.Bad });
            if (dto.DryRun) return Ok(new { list, people = p.Rows.Count, bad = p.Bad, repeats = p.Repeats, sample = p.Rows.Take(5) });
            var r = await UploadedLists.SaveAsync(_db, list, p.Rows, dto.Consent, User.AgentIdOf(), ct);
            return Ok(new { list, added = r.Added, updated = r.Updated, bad = p.Bad, repeats = p.Repeats, total = r.Total });
        }

        /// <summary>Removes an uploaded list (only the list; leads and chats stay).</summary>
        [HttpDelete("lists/{name}")]
        public async Task<IActionResult> DeleteList(string name, CancellationToken ct)
        {
            var rows = await _db.UploadedContacts.Where(u => u.ListName == name).ToListAsync(ct);
            if (rows.Count == 0) return NotFound();
            _db.UploadedContacts.RemoveRange(rows);
            await _db.SaveChangesAsync(ct);
            return Ok(new { removed = rows.Count });
        }

        /// <summary>The filtered list as a CSV (opens in Excel), for calling sheets.</summary>
        [HttpGet("export")]
        public async Task<IActionResult> Export([FromQuery] string? q, [FromQuery] string? groups, [FromQuery] string? district, [FromQuery] string? block,
            [FromQuery] string? status, [FromQuery] bool hideStopped = false, CancellationToken ct = default)
        {
            var all = await ContactBook.AllAsync(_db, ct);
            var gs = Split(groups).Where(g => BroadcastPeople.Groups.Any(x => x.Code == g)).ToList();
            var label = BroadcastPeople.Groups.ToDictionary(g => g.Code, g => g.Label);
            static string Cell(string? v) => v == null ? "" : v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
            var sb = new StringBuilder("Name,Phone,Lists,Panchayat,Block,District,Lead status,Said STOP\r\n");
            foreach (var c in ContactBook.Filter(all, q, gs, district, block, status, hideStopped))
                sb.Append(string.Join(",", Cell(c.Name), Cell("+91" + c.Phone[^10..]), Cell(string.Join("; ", c.Groups.Select(g => label.GetValueOrDefault(g, g)))),
                    Cell(c.Panchayat), Cell(c.Block), Cell(c.District), Cell(c.LeadStatus), c.Stopped ? "yes" : "")).Append("\r\n");
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"contacts-{IstClock.NowIst:yyyy-MM-dd}.csv");
        }
    }
}
