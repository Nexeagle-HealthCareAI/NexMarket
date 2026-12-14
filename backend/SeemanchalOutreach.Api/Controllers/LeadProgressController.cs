using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>A stretch of India time the leads pages look at: today, yesterday, this week, this month, the last 7 or 30 days, or two dates.</summary>
    public sealed record LeadPeriod(string Key, string Label, DateTime FromUtc, DateTime ToUtc)
    {
        public static readonly string[] Keys = { "today", "yesterday", "week", "month", "7", "30", "90", "custom" };

        private static string Day(DateTime utc) => (utc + IstClock.Offset).ToString("d MMM", CultureInfo.InvariantCulture);

        /// <summary>The period asked for; anything unknown is this month. Custom dates are India days, both included, up to a year.</summary>
        public static LeadPeriod Resolve(string? key, string? from, string? to)
        {
            var today = IstClock.TodayStartUtc;
            var now = DateTime.UtcNow;
            switch (key)
            {
                case "today": return new("today", "Today", today, now);
                case "yesterday": return new("yesterday", "Yesterday", today.AddDays(-1), today);
                case "week":
                    var monday = today.AddDays(-(((int)IstClock.NowIst.DayOfWeek + 6) % 7));
                    return new("week", "This week", monday, now);
                case "7": return new("7", "Last 7 days", today.AddDays(-6), now);
                case "30": return new("30", "Last 30 days", today.AddDays(-29), now);
                case "90": return new("90", "Last 3 months", today.AddDays(-89), now);
                case "custom":
                    if (DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
                        && DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && t >= f && t.DayNumber - f.DayNumber <= 366)
                    {
                        var a = IstClock.StartOfIstDayUtc(f);
                        var b = IstClock.StartOfIstDayUtc(t).AddDays(1);
                        return new("custom", f == t ? Day(a) : $"{Day(a)} to {Day(b.AddDays(-1))}", a, b > now ? now : b);
                    }
                    break;
            }
            return new("month", "This month", IstClock.MonthStartUtc, now);
        }

        public object View => new { key = Key, label = Label, from = (FromUtc + IstClock.Offset).ToString("yyyy-MM-dd"), to = (ToUtc.AddSeconds(-1) + IstClock.Offset).ToString("yyyy-MM-dd") };
    }

    /// <summary>
    /// How the leads work is going in a period: leads that came in and how far they got, how fast the team replied, what
    /// each person did (replies, calls, notes, moves), sources, and a day-by-day line. Leads → Progress.
    /// </summary>
    [ApiController]
    [Route("api/v1/leads/progress")]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    public class LeadProgressController : ControllerBase
    {
        private static readonly string[] Automatic = { "auto", "followup", "broadcast", "test" };
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        public LeadProgressController(IMarketingDbContext db, IAppSettings settings) { _db = db; _settings = settings; }

        /// <summary>The status a status line moved to ("New → Contacted (…)" gives contacted).</summary>
        private static string? MovedTo(string text)
        {
            var i = text.IndexOf('→');
            if (i < 0) return null;
            var rest = text[(i + 1)..].Trim();
            var p = rest.IndexOf(" (", StringComparison.Ordinal);
            if (p >= 0) rest = rest[..p];
            rest = rest.TrimEnd('.', ' ');
            return LeadInbox.Statuses.FirstOrDefault(s => string.Equals(LeadInbox.StatusLabel(s), rest, StringComparison.OrdinalIgnoreCase));
        }

        [HttpGet]
        public async Task<IActionResult> Get([FromQuery] string? period, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
        {
            var p = LeadPeriod.Resolve(period, from, to);
            var target = Math.Clamp(WaAutomation.Load(_settings).ReplyTargetMinutes, 1, 24 * 60);

            var leads = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= p.FromUtc && l.CreatedAt < p.ToUtc)
                .Select(l => new { l.Id, l.Source, l.Status, l.OwnerId, l.CreatedAt, l.FirstResponseAt }).ToListAsync(ct);
            var acts = await _db.LeadActivities.AsNoTracking().Where(a => a.CreatedAt >= p.FromUtc && a.CreatedAt < p.ToUtc && (a.Kind == "status" || a.Kind == "note" || a.Kind == "call" || a.Kind == "reopened"))
                .Select(a => new { a.LeadId, a.Kind, a.Text, a.By, a.CreatedAt }).ToListAsync(ct);
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.CreatedAt >= p.FromUtc && m.CreatedAt < p.ToUtc)
                .Select(m => new { m.Direction, m.SentBy, m.Source, m.Phone, m.CreatedAt, m.BroadcastId }).ToListAsync(ct);
            var openNow = await _db.Leads.AsNoTracking().Where(l => LeadInbox.Open.Contains(l.Status))
                .Select(l => new { l.OwnerId, l.Status, l.CreatedAt, l.FirstResponseAt }).ToListAsync(ct);
            var late = DateTime.UtcNow.AddMinutes(-target);

            var replies = leads.Where(l => l.FirstResponseAt != null).Select(l => (l.FirstResponseAt!.Value - l.CreatedAt).TotalMinutes).OrderBy(x => x).ToList();
            double? median = replies.Count == 0 ? null : Math.Round(replies[replies.Count / 2]);
            var moves = acts.Where(a => a.Kind == "status").Select(a => new { a.LeadId, a.By, a.CreatedAt, To = MovedTo(a.Text) }).Where(a => a.To != null).ToList();
            var outMsgs = msgs.Where(m => m.Direction == "out" && m.BroadcastId == null).ToList();

            var agentIds = moves.Select(m => m.By).Concat(acts.Select(a => a.By)).Concat(outMsgs.Select(m => m.SentBy)).Concat(openNow.Select(o => o.OwnerId)).Concat(leads.Select(l => l.OwnerId))
                .Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct().ToList();
            var names = await _db.Agents.AsNoTracking().Where(a => agentIds.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);

            var team = agentIds.Select(id => new
            {
                agentId = id, name = names.GetValueOrDefault(id) ?? id,
                leadsGiven = leads.Count(l => l.OwnerId == id),
                replies = outMsgs.Count(m => m.SentBy == id && !Automatic.Contains(m.Source)),
                peopleReplied = outMsgs.Where(m => m.SentBy == id && !Automatic.Contains(m.Source)).Select(m => m.Phone).Distinct().Count(),
                calls = acts.Count(a => a.By == id && a.Kind == "call"),
                notes = acts.Count(a => a.By == id && a.Kind == "note"),
                moves = moves.Count(m => m.By == id),
                booked = moves.Count(m => m.By == id && m.To == "appointment"),
                came = moves.Count(m => m.By == id && m.To is "arrived" or "admitted"),
                openNow = openNow.Count(o => o.OwnerId == id),
                lateNow = openNow.Count(o => o.OwnerId == id && o.Status == "new" && o.FirstResponseAt == null && o.CreatedAt < late),
            }).Where(t => t.leadsGiven + t.replies + t.calls + t.notes + t.moves + t.openNow > 0)
              .OrderByDescending(t => t.replies + t.calls + t.moves).ToList();

            // Day by day in India time (one row for today or yesterday).
            var days = new List<object>();
            for (var d = IstClock.StartOfDayUtc(p.FromUtc); d < p.ToUtc && days.Count < 370; d = d.AddDays(1))
            {
                var e = d.AddDays(1);
                days.Add(new
                {
                    day = (d + IstClock.Offset).ToString("yyyy-MM-dd"),
                    leads = leads.Count(l => l.CreatedAt >= d && l.CreatedAt < e),
                    replied = leads.Count(l => l.CreatedAt >= d && l.CreatedAt < e && l.FirstResponseAt != null),
                    booked = moves.Count(m => m.CreatedAt >= d && m.CreatedAt < e && m.To == "appointment"),
                    came = moves.Count(m => m.CreatedAt >= d && m.CreatedAt < e && m.To is "arrived" or "admitted"),
                    replies = outMsgs.Count(m => m.CreatedAt >= d && m.CreatedAt < e),
                    inbound = msgs.Count(m => m.Direction == "in" && m.CreatedAt >= d && m.CreatedAt < e),
                });
            }

            return Ok(new
            {
                period = p.View, targetMinutes = target,
                leads = leads.Count,
                replied = leads.Count(l => l.FirstResponseAt != null),
                repliedInTime = replies.Count(x => x <= target),
                medianReplyMinutes = median,
                status = LeadInbox.Statuses.ToDictionary(s => s, s => leads.Count(l => l.Status == s)),
                moves = LeadInbox.Statuses.Where(s => s != "new").ToDictionary(s => s, s => moves.Count(m => m.To == s)),
                reopened = acts.Count(a => a.Kind == "reopened"),
                messages = new
                {
                    inbound = msgs.Count(m => m.Direction == "in"),
                    people = msgs.Where(m => m.Direction == "in").Select(m => m.Phone).Distinct().Count(),
                    team = outMsgs.Count(m => !Automatic.Contains(m.Source)),
                    automatic = outMsgs.Count(m => Automatic.Contains(m.Source)),
                },
                calls = acts.Count(a => a.Kind == "call"), notes = acts.Count(a => a.Kind == "note"),
                now = new
                {
                    open = openNow.Count,
                    unassigned = openNow.Count(o => o.OwnerId == null),
                    late = openNow.Count(o => o.Status == "new" && o.FirstResponseAt == null && o.CreatedAt < late),
                    appointments = openNow.Count(o => o.Status == "appointment"),
                },
                bySource = leads.GroupBy(l => l.Source).Select(g => new
                {
                    source = g.Key, label = LeadInbox.SourceLabel(g.Key), n = g.Count(),
                    replied = g.Count(l => l.FirstResponseAt != null),
                    booked = g.Count(l => l.Status is "appointment" or "arrived" or "admitted"),
                    came = g.Count(l => l.Status is "arrived" or "admitted"),
                }).OrderByDescending(x => x.n).ToList(),
                team, days,
            });
        }
    }
}
