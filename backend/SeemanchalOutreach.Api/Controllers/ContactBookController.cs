using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
