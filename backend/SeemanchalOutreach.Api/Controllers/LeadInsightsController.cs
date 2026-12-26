using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    /// <summary>
    /// Leads → Conversion: what happened to every lead (contacted, booked, came, admitted, lost), by source and by
    /// the person handling it, and how fast the first reply was.
    /// </summary>
    [ApiController]
    [Route("api/v1/leads/insights")]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    public class LeadInsightsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;

        public LeadInsightsController(IMarketingDbContext db, IAppSettings settings)
        {
            _db = db;
            _settings = settings;
        }

        private static readonly string[] Booked = { "appointment", "arrived", "admitted" };
        private static readonly string[] Came = { "arrived", "admitted" };
    
        private static double? Median(List<double> xs)
        {
            if (xs.Count == 0) return null;
            xs.Sort();
            return xs.Count % 2 == 1 ? xs[xs.Count / 2] : (xs[xs.Count / 2 - 1] + xs[xs.Count / 2]) / 2;
        }

        [HttpGet]
        public async Task<IActionResult> Get([FromQuery] int days = 30, [FromQuery] string? source = null, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 365);
            var from = DateTime.UtcNow.AddDays(-days);
            var q = _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= from);
            if (!string.IsNullOrWhiteSpace(source)) q = q.Where(l => l.Source == source);
            var rows = await q.Select(l => new { l.Id, l.Source, l.Status, l.OwnerId, l.CreatedAt, l.FirstResponseAt, l.LostReason }).ToListAsync(ct);

            bool Contacted(string status, DateTime? first) => first != null || status != "new";
            double? Mins(DateTime created, DateTime? first) => first == null ? null : Math.Max(0, (first.Value - created).TotalMinutes);

            var funnel = new[]
            {
                new { stage = "Leads", n = rows.Count },
                new { stage = "Contacted", n = rows.Count(r => Contacted(r.Status, r.FirstResponseAt)) },
                new { stage = "Appointment", n = rows.Count(r => Booked.Contains(r.Status)) },
                new { stage = "Came (OPD / camp)", n = rows.Count(r => Came.Contains(r.Status)) },
                new { stage = "Admitted", n = rows.Count(r => r.Status == "admitted") },
            };

            var replies = rows.Select(r => Mins(r.CreatedAt, r.FirstResponseAt)).Where(m => m != null).Select(m => m!.Value).ToList();
            var fast = rows.Where(r => Mins(r.CreatedAt, r.FirstResponseAt) is { } m && m <= 15).ToList();
            var slow = rows.Where(r => Mins(r.CreatedAt, r.FirstResponseAt) is { } m && m > 15).ToList();
            double Rate<T>(List<T> xs, Func<T, bool> ok) => xs.Count == 0 ? 0 : (double)xs.Count(ok) / xs.Count;

            var bySource = rows.GroupBy(r => r.Source).Select(g => new
            {
                source = g.Key, label = LeadInbox.SourceLabel(g.Key), leads = g.Count(),
                contacted = g.Count(r => Contacted(r.Status, r.FirstResponseAt)),
                booked = g.Count(r => Booked.Contains(r.Status)), came = g.Count(r => Came.Contains(r.Status)), admitted = g.Count(r => r.Status == "admitted"),
                lost = g.Count(r => r.Status == "lost"),
            }).OrderByDescending(x => x.leads).ToList();

            var ownerIds = rows.Where(r => r.OwnerId != null).Select(r => r.OwnerId!).Distinct().ToList();
            var names = ownerIds.Count == 0 ? new Dictionary<string, string>() : await _db.Agents.AsNoTracking().Where(a => ownerIds.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
            var byOwner = rows.GroupBy(r => r.OwnerId ?? "").Select(g => new
            {
                owner = g.Key, name = g.Key == "" ? "Nobody yet" : names.GetValueOrDefault(g.Key) ?? g.Key, leads = g.Count(),
                firstReplyMins = Median(g.Select(r => Mins(r.CreatedAt, r.FirstResponseAt)).Where(m => m != null).Select(m => m!.Value).ToList()),
                booked = g.Count(r => Booked.Contains(r.Status)), came = g.Count(r => Came.Contains(r.Status)), lost = g.Count(r => r.Status == "lost"),
            }).OrderByDescending(x => x.leads).ToList();

            var lostReasons = rows.Where(r => r.Status == "lost").GroupBy(r => string.IsNullOrWhiteSpace(r.LostReason) ? "No reason written" : r.LostReason!.Trim())
                .Select(g => new { reason = g.Key, n = g.Count() }).OrderByDescending(x => x.n).Take(12).ToList();

            return Ok(new
            {
                days, from, funnel, bySource, byOwner, lostReasons,
                firstReplyMedianMins = Median(replies),
                fastBookRate = Rate(fast, r => Booked.Contains(r.Status)),
                slowBookRate = Rate(slow, r => Booked.Contains(r.Status)),
            });
        }
    }
}
