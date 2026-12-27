using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// The Today page: everything that needs someone now, from every part of NexMarket, in one list, and four numbers for
    /// the day. Each item is shown only to people who can open the page it links to.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/today")]
    public class TodayController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IPermissionService _perms;
        private readonly IAppSettings _settings;

        public TodayController(IMarketingDbContext db, IPermissionService perms, IAppSettings settings) { _db = db; _perms = perms; _settings = settings; }

        public sealed record TodayItem(string Key, string Title, string Sub, string Where, string Href, string Act, string Tone, int Count);

        private async Task<int> LevelAsync(string page) => User.IsAdmin() ? Pages.Edit : await _perms.GetLevelAsync(User, page);

        private static string Names(IEnumerable<string?> names, int total)
        {
            var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct().Take(3).ToList();
            if (list.Count == 0) return "";
            var more = total - list.Count;
            return string.Join(", ", list) + (more > 0 ? $" and {more} more" : "");
        }

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            var me = User.AgentIdOf();
            var name = await _db.Agents.AsNoTracking().Where(a => a.AgentId == me).Select(a => a.Name).FirstOrDefaultAsync(ct);
            var nowUtc = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var tomorrow = today.AddDays(1);
            var items = new List<TodayItem>();
            object? kpis = null;

            var wa = await LevelAsync(Pages.WhatsApp);
            var leads = Math.Max(wa, await LevelAsync(Pages.Dashboard));
            var social = await LevelAsync(Pages.Social);
            var website = await LevelAsync(Pages.Website);
            var review = await LevelAsync(Pages.WebsiteReview);

            if (wa >= Pages.View)
            {
                // People who wrote and got no answer for over half an hour, while a free reply is still possible (the
                // same rules as the inbox's Needs reply: not a lone "ok", not while staff or the booking bot are on it).
                var quiet = nowUtc.AddMinutes(-30);
                var need = await NeedsReply.PhonesAsync(_db, PatientReports.LoadAlert(_settings).Phone, ct);
                var waiting = await _db.WaConversations.AsNoTracking()
                    .Where(c => need.Contains(c.Phone) && c.Status == "open" && c.PartnerClientId == null && c.LastInboundAt < quiet)
                    .OrderBy(c => c.LastInboundAt).Select(c => new { c.Name, c.LastMessage, c.LastInboundAt }).ToListAsync(ct);
                if (waiting.Count > 0)
                {
                    var first = waiting[0];
                    var hours = (int)Math.Floor((nowUtc - first.LastInboundAt!.Value).TotalHours);
                    items.Add(new("wa", waiting.Count == 1 ? $"{first.Name} is waiting for a reply on WhatsApp" : $"{waiting.Count} WhatsApp messages waiting for a reply",
                        $"{first.Name}: “{Short(first.LastMessage, 70)}”{(hours >= 1 ? $" · {hours} h ago" : "")}", "WhatsApp", "/admin/whatsapp?f=needs_reply", "Reply", "bad", waiting.Count));
                }

                // People the team promised to phone: due today or already late.
                var endOfDay = IstClock.TodayStartUtc.AddDays(1);
                var calls = await _db.Callbacks.AsNoTracking().Where(x => x.Status == "open" && x.DueAt < endOfDay)
                    .OrderBy(x => x.DueAt).Select(x => new { x.Name, x.DueAt, x.Reason }).ToListAsync(ct);
                if (calls.Count > 0)
                {
                    var late = calls.Count(x => x.DueAt < nowUtc);
                    items.Add(new("callbacks", calls.Count == 1 ? $"Call {calls[0].Name} back" : $"{calls.Count} people to call back today",
                        (late > 0 ? $"{late} late. " : "") + $"{calls[0].Name}: {Short(calls[0].Reason, 60)}", "WhatsApp", "/admin/whatsapp?tab=callbacks", "Call",
                        late > 0 ? "bad" : "warn", calls.Count));
                }
            }

            if (leads >= Pages.View)
            {
                var visits = await _db.Leads.AsNoTracking().Where(l => l.VisitOn == today || l.VisitOn == tomorrow)
                    .Select(l => new { l.Name, l.VisitOn, l.VisitTime, l.Status }).ToListAsync(ct);
                var todays = visits.Where(v => v.VisitOn == today).ToList();
                var tomorrows = visits.Where(v => v.VisitOn == tomorrow).ToList();
                if (todays.Count > 0)
                    items.Add(new("visits", todays.Count == 1 ? $"{todays[0].Name} is coming today" : $"{todays.Count} patients are coming today",
                        Names(todays.OrderBy(v => v.VisitTime).Select(v => v.Name + (v.VisitTime != null ? $" ({v.VisitTime})" : "")), todays.Count) + ". Mark them when they arrive.",
                        "Visits", "/admin/leads", "Open", "warn", todays.Count));
                if (tomorrows.Count > 0)
                    items.Add(new("visits_tomorrow", tomorrows.Count == 1 ? $"{tomorrows[0].Name} is coming tomorrow" : $"{tomorrows.Count} patients are coming tomorrow",
                        Names(tomorrows.Select(v => v.Name), tomorrows.Count) + ". NexMarket reminds them this evening.", "Visits", "/admin/leads", "See", "info", tomorrows.Count));

                var fresh = await _db.Leads.AsNoTracking().Where(l => l.Status == "new" && !l.OptOut && l.PartnerClientId == null && l.CreatedAt > nowUtc.AddDays(-7))
                    .OrderByDescending(l => l.CreatedAt).Select(l => l.Name).ToListAsync(ct);
                if (fresh.Count > 0)
                    items.Add(new("new_leads", fresh.Count == 1 ? "1 new enquiry nobody has contacted" : $"{fresh.Count} new enquiries nobody has contacted",
                        Names(fresh, fresh.Count), "Leads", "/admin/leads", "Call", "warn", fresh.Count));

                var start7 = nowUtc.AddDays(-7); var start14 = nowUtc.AddDays(-14);
                var recent = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt > start14 && l.PartnerClientId == null)
                    .Select(l => new { l.CreatedAt, l.Status }).ToListAsync(ct);
                var thisWeek = recent.Where(l => l.CreatedAt > start7).ToList();
                var lastWeek = recent.Count - thisWeek.Count;
                var came = thisWeek.Count(l => l.Status is "arrived" or "admitted");
                kpis = new
                {
                    comingToday = todays.Count, comingTomorrow = tomorrows.Count,
                    enquiries = thisWeek.Count, enquiriesBefore = lastWeek,
                    came, cameShare = thisWeek.Count == 0 ? 0 : (int)Math.Round(100.0 * came / thisWeek.Count),
                };
            }

            if (social >= Pages.View || review >= Pages.Edit)
            {
                var vids = await _db.BrandVideos.AsNoTracking().Where(v => v.Status == "review" || v.Status == "waiting" || v.Status == "sent_back" || v.Status == "failed")
                    .Select(v => new { v.Title, v.Status, v.Kind }).ToListAsync(ct);
                if (social >= Pages.Edit)
                {
                    var check = vids.Where(v => v.Status is "review" or "sent_back" or "failed").ToList();
                    if (check.Count > 0)
                        items.Add(new("videos", check.Count == 1 ? (check[0].Status == "sent_back" ? "A video was sent back with changes" : check[0].Status == "failed" ? "A video needs another try" : "A video version is ready to check") : $"{check.Count} videos need you",
                            Names(check.Select(v => (v.Kind == "memo" ? "Mascot video: " : "") + v.Title), check.Count), "Brand Studio", "/admin/brand?tab=videos", "Watch", "warn", check.Count));
                }
                if (review >= Pages.Edit)
                {
                    var wait = vids.Where(v => v.Status == "waiting").ToList();
                    if (wait.Count > 0)
                        items.Add(new("videos_approve", wait.Count == 1 ? "A video is waiting for your approval" : $"{wait.Count} videos are waiting for your approval",
                            Names(wait.Select(v => v.Title), wait.Count), "Brand Studio", "/admin/brand?tab=videos", "Watch", "warn", wait.Count));
                    var answers = await _db.BrandAnswers.AsNoTracking().Where(a => a.Status == "waiting").Select(a => a.Title).ToListAsync(ct);
                    if (answers.Count > 0)
                        items.Add(new("answers", answers.Count == 1 ? "An answer is waiting for your approval" : $"{answers.Count} answers are waiting for your approval",
                            Names(answers, answers.Count), "Brand Studio", "/admin/brand?tab=approvals", "Review", "warn", answers.Count));
                    var pages = await _db.SiteContents.AsNoTracking().Where(c => c.Status == "review" && !c.Archived).Select(c => c.Title).ToListAsync(ct);
                    if (pages.Count > 0)
                        items.Add(new("pages_review", pages.Count == 1 ? "A website page is waiting for your check" : $"{pages.Count} website pages are waiting for your check",
                            Names(pages, pages.Count), "Website", "/admin/website", "Review", "warn", pages.Count));
                }
            }

            if (social >= Pages.View)
            {
                var unreplied = await _db.GoogleReviews.AsNoTracking().Where(r => r.ReplyText == null || r.ReplyText == "")
                    .OrderByDescending(r => r.PostedAt).Select(r => new { r.ReviewerName, r.Stars }).ToListAsync(ct);
                if (unreplied.Count > 0)
                {
                    var low = unreplied.Count(r => r.Stars is > 0 and <= 3);
                    items.Add(new("reviews", $"{unreplied.Count} Google review{(unreplied.Count == 1 ? " has" : "s have")} no reply",
                        (low > 0 ? $"{low} with 3 stars or fewer. " : "") + "Newest: " + Names(unreplied.Select(r => r.ReviewerName), unreplied.Count),
                        "Google", "/admin/google", "Reply", low > 0 ? "warn" : "info", unreplied.Count));
                }
            }

            if (website >= Pages.Edit)
            {
                var toPublish = await _db.SiteContents.AsNoTracking().Where(c => c.Status == "approved" && !c.Archived).Select(c => c.Title).ToListAsync(ct);
                if (toPublish.Count > 0)
                    items.Add(new("pages_publish", toPublish.Count == 1 ? "An approved page is ready to publish" : $"{toPublish.Count} approved pages are ready to publish",
                        Names(toPublish, toPublish.Count), "Website", "/admin/website", "Publish", "info", toPublish.Count));
            }

            // The sprint rhythm: a sprint whose start day passed without Start, or that runs past its last day, is easy to
            // forget, and then the board has no velocity. Shown to whoever can run the Team board.
            if (await LevelAsync(Pages.Work) >= Pages.Edit)
            {
                var open = await _db.WorkSprints.AsNoTracking().Where(x => x.Status != "closed").ToListAsync(ct);
                foreach (var sp in open)
                {
                    var late = WorkBoardController.SprintLate(sp, today);
                    if (late == null) continue;
                    var (title, what, action) = late switch
                    {
                        "not_completed" => ($"{sp.Name} ended on {sp.EndDate:d MMM}", "Complete it: done issues stay, the rest move to the next sprint or the backlog.", "Complete"),
                        "dates_over" => ($"{sp.Name} was never started and its dates are over", "Complete it so its work counts, then start the next sprint.", "Complete"),
                        _ => ($"{sp.Name} should have started on {sp.StartDate:d MMM}", "Start it so the board counts its work.", "Start"),
                    };
                    items.Add(new("sprint", title, what, "Team board", "/admin/work?v=backlog", action, "warn", 1));
                }
            }

            // The Content tracker (below on this page): pieces of this week, or the two before, still not out.
            if (social >= Pages.View || await LevelAsync(Pages.Work) >= Pages.View)
            {
                var tracker = HttpContext.RequestServices.GetRequiredService<ContentTracker>();
                var rows = await tracker.WeekAsync(ContentTracker.WeekStart(today), nowUtc, ct);
                var late = rows.Where(r => r.State == "late").ToList();
                var due = rows.Where(r => r.State == "due").ToList();
                if (late.Count > 0)
                    items.Add(new("content_late", late.Count == 1 ? "A post or shoot is late" : $"{late.Count} posts or shoots are late",
                        Short(ContentTracker.LateLines(late).FirstOrDefault(), 90), "Content tracker", "/admin/work?v=content", "Open", "bad", late.Count));
                if (due.Count > 0)
                    items.Add(new("content_due", due.Count == 1 ? $"\"{Short(due[0].Title, 40)}\" goes out today" : $"{due.Count} pieces go out today",
                        "Post them and mark each platform with its link.", "Content tracker", "/admin/work?v=content", "Open", "warn", due.Count));
            }

            var order = new Dictionary<string, int> { ["bad"] = 0, ["warn"] = 1, ["info"] = 2 };
            items = items.OrderBy(i => order.GetValueOrDefault(i.Tone, 3)).ToList();
            return Ok(new { name, today = today.ToString("yyyy-MM-dd"), items, kpis });
        }

        private static string Short(string? s, int max)
        {
            s = (s ?? "").Replace("\n", " ").Trim();
            return s.Length > max ? s[..max].TrimEnd() + "…" : s;
        }
    }
}
