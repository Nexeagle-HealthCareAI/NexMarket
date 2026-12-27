using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class WeekPostDto
    {
        public string? Day { get; set; }
        public string? Time { get; set; }
        public string? Topic { get; set; }
        public string? Search { get; set; }
        public List<string>? Areas { get; set; }
        public string? Lang { get; set; }
        public string? Title { get; set; }
        public List<string>? Points { get; set; }
        public string? Style { get; set; }
        public string? PagePath { get; set; }
        public List<BrandRules.Channel>? Channels { get; set; }
        /// <summary>True sends it for the doctor's approval once saved.</summary>
        public bool? Submit { get; set; }
    }

    public class VideoScriptDto
    {
        public string? Day { get; set; }
        public string? Topic { get; set; }
        public string? Theme { get; set; }
        public string? Lang { get; set; }
        public string? Hook { get; set; }
        public string? Script { get; set; }
        public string? Close { get; set; }
        public string? Screen { get; set; }
        public string? Caption { get; set; }
        public List<string>? Tags { get; set; }
        public bool? Submit { get; set; }
    }

    public class PubMarkDto
    {
        public string? Platform { get; set; }
        public string? Url { get; set; }
        public int? Views { get; set; }
        public int? Likes { get; set; }
        public int? Comments { get; set; }
        public int? Shares { get; set; }
        public string? Note { get; set; }
        /// <summary>True takes the mark off.</summary>
        public bool? Remove { get; set; }
    }

    public class PlanNoteDto { public string? Note { get; set; } }
    public class PlanScheduleDto { public DateTime? At { get; set; } }
    public class PlanSimilarDto { public string? Text { get; set; } }

    /// <summary>
    /// Brand Studio's week: two posts for every platform and the doctor's one-minute video script, each approved by the
    /// doctor (Website: review) before anything goes out, then scheduled through Social → Publish or posted by hand and
    /// marked here, with what each one brought. Also the WhatsApp broadcasts that are waiting to go.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/brand")]
    [PageAccess(Pages.Social)]
    public class BrandPlanController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly IPermissionService _perms;
        private readonly INotifier _notifier;
        private readonly BrandPlanService _plan;
        private readonly SocialHubService _hub;
        private readonly IAuditActor _actor;

        public BrandPlanController(IMarketingDbContext db, IAppSettings app, IPermissionService perms, INotifier notifier, BrandPlanService plan, SocialHubService hub, IAuditActor actor)
        { _db = db; _app = app; _perms = perms; _notifier = notifier; _plan = plan; _hub = hub; _actor = actor; }

        private string Me => User.AgentIdOf();
        private IActionResult No(string message) => BadRequest(new { message });
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
        private async Task<bool> CanAsync(string page) => User.IsAdmin() || await _perms.GetLevelAsync(User, page) >= Pages.Edit;
        private static string Today => IstClock.NowIst.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private (string Name, string Title) Doctor()
        {
            var name = _app.Get(BrandController.DoctorNameKey);
            var title = _app.Get(BrandController.DoctorTitleKey);
            if (string.IsNullOrWhiteSpace(name)) name = PracticeProfile.Current.DoctorName;
            if (string.IsNullOrWhiteSpace(title)) title = OrgText.IsFirst ? "MCh Urology, Consultant Urologist and Kidney Transplant Surgeon, Purnia" : PracticeProfile.Current.DoctorTitle;
            return (name?.Trim() ?? "", title?.Trim() ?? "");
        }

        private static string? Trim(string? s, int max) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length > max ? s[..max] : s; }

        private void Notify(string? to, string title, string body, string link, Guid id)
        {
            if (string.IsNullOrEmpty(to)) return;
            _notifier.Notify(new NotifyJob { To = new List<string> { to }, Except = Me, Kind = "brand", Title = title, Body = body, Link = link, RefId = id.ToString() });
        }

        // ───────────────────────────── The week's posts ─────────────────────────────

        private async Task<object> PostsViewAsync(int weeks, CancellationToken ct)
        {
            var all = _plan.Posts();
            var from = BrandPlanService.WeekOf(Today);
            var since = DateTime.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-7 * Math.Clamp(weeks, 1, 52)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var shown = all.Where(p => string.CompareOrdinal(p.Day, since) >= 0 || p.Status is "waiting" or "approved" or "scheduled").ToList();
            var results = await _plan.ResultsAsync(shown, ct);
            var hubIds = shown.Where(p => p.HubPostId != null).Select(p => p.HubPostId!.Value).ToList();
            var hubs = await _db.SocialHubPosts.AsNoTracking().Where(h => hubIds.Contains(h.Id)).ToDictionaryAsync(h => h.Id, ct);

            object Row(WeekPost p)
            {
                var r = results.GetValueOrDefault(p.Id) ?? new();
                var hub = p.HubPostId == null ? null : hubs.GetValueOrDefault(p.HubPostId.Value);
                var status = p.Status is "approved" or "scheduled" && r.Count > 0 && r.All(x => x.Status == "posted") ? "out" : p.Status;
                return new
                {
                    p.Id, p.Day, p.Time, week = BrandPlanService.WeekOf(p.Day), p.Topic, p.Search, p.Areas, p.Lang, p.Title, p.Points, p.Style, p.PagePath,
                    channels = p.Channels, status, p.Note, p.ApprovedBy, p.ApprovedAt, p.HubPostId, hubStatus = hub?.Status, hubScheduledAt = hub?.ScheduledAt,
                    hasPicture = hub?.MediaKey != null, results = r, leads = r.Sum(x => x.Leads), booked = r.Sum(x => x.Booked),
                    views = r.Sum(x => x.Views ?? 0), flags = BrandPlanService.Flags(p), p.CreatedAt, p.UpdatedAt,
                };
            }

            var summary = shown.Where(p => p.Status != "skipped").GroupBy(p => BrandPlanService.WeekOf(p.Day)).OrderByDescending(g => g.Key).Select(g =>
            {
                var rs = g.SelectMany(p => results.GetValueOrDefault(p.Id) ?? new()).ToList();
                return new
                {
                    week = g.Key, posts = g.Count(), approved = g.Count(p => p.Status is "approved" or "scheduled"), waiting = g.Count(p => p.Status == "waiting"),
                    platforms = rs.Count, posted = rs.Count(x => x.Status == "posted"), views = rs.Sum(x => x.Views ?? 0),
                    likes = rs.Sum(x => x.Likes ?? 0), leads = rs.Sum(x => x.Leads), booked = rs.Sum(x => x.Booked),
                };
            }).ToList();

            var doctor = Doctor();
            return new
            {
                items = shown.OrderByDescending(p => p.Day).ThenBy(p => p.Time).Select(Row).ToList(),
                weeks = summary, thisWeek = from, doctor = new { name = doctor.Name, title = doctor.Title },
                channels = BrandRules.Channels.Select(c => new { key = c.Key, label = c.Label, max = c.Max, ads = c.Ads, here = BrandRules.KeptHere.Contains(c.Key) }),
                canEdit = await CanAsync(Pages.Social), canApprove = await CanAsync(Pages.WebsiteReview),
            };
        }

        /// <summary>The posts of the last <paramref name="weeks"/> weeks and every one ahead, with where each went and what it brought.</summary>
        [HttpGet("weekly")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> Weekly([FromQuery] int weeks = 8, CancellationToken ct = default) => Ok(await PostsViewAsync(weeks, ct));

        private string? Apply(WeekPost p, WeekPostDto d)
        {
            if (d.Day != null) { if (!BrandPlanService.IsDay(d.Day)) return "Give the day as yyyy-MM-dd."; p.Day = d.Day; }
            if (d.Time != null) { if (!BrandPlanService.IsTime(d.Time)) return "Give the time as HH:mm, India time."; p.Time = d.Time; }
            if (d.Topic != null) p.Topic = Trim(d.Topic, 160) ?? "";
            if (d.Search != null) p.Search = Trim(d.Search, 120) ?? "";
            if (d.Areas != null) p.Areas = d.Areas.Select(a => Trim(a, 40)).Where(a => a != null).Select(a => a!).Distinct().Take(12).ToList();
            if (d.Lang != null) { if (!BrandPlanService.Langs.Contains(d.Lang)) return "The language is hi, hinglish, en, bn or ur."; p.Lang = d.Lang; }
            if (d.Title != null) p.Title = Trim(d.Title, 90) ?? "";
            if (d.Points != null) p.Points = d.Points.Select(x => Trim(x, 80)).Where(x => x != null).Select(x => x!).Take(3).ToList();
            if (d.Style != null) p.Style = d.Style == "blue" ? "blue" : "light";
            if (d.PagePath != null) p.PagePath = Trim(d.PagePath, 200);
            if (d.Channels != null) p.Channels = BrandPlanService.CleanChannels(d.Channels);
            if (p.Topic.Length < 3) return "Write what the post is about.";
            if (p.Day.Length == 0) return "Pick the day it goes out.";
            return null;
        }

        private static string? ReadyProblem(WeekPost p)
        {
            if (p.Title.Length < 3) return "Write the card's headline.";
            if (!p.Channels.Any(c => c.On && c.Text.Length > 0)) return "Write the text for at least one platform.";
            return null;
        }

        [HttpPost("weekly")]
        public async Task<IActionResult> AddPost([FromBody] WeekPostDto dto, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = new WeekPost { CreatedBy = Me };
            var err = Apply(p, dto);
            if (err != null) return No(err);
            if (dto.Submit == true) { err = ReadyProblem(p); if (err != null) return No(err); p.Status = "waiting"; }
            all.Add(p);
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(new { id = p.Id, status = p.Status, similar = _plan.SimilarTo(p.Topic + " " + p.Title + " " + p.Search, p.Id), flags = BrandPlanService.Flags(p) });
        }

        [HttpPut("weekly/{id:guid}")]
        public async Task<IActionResult> UpdatePost(Guid id, [FromBody] WeekPostDto dto, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound(new { message = "That post isn't here any more." });
            if (p.Status is not ("draft" or "waiting" or "sent_back")) return No("It's approved. Press Reopen to change it, then send it for approval again.");
            var err = Apply(p, dto);
            if (err != null) return No(err);
            if (dto.Submit == true) { err = ReadyProblem(p); if (err != null) return No(err); p.Status = "waiting"; p.Note = null; }
            p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(new { id = p.Id, status = p.Status, similar = _plan.SimilarTo(p.Topic + " " + p.Title + " " + p.Search, p.Id), flags = BrandPlanService.Flags(p) });
        }

        [HttpPost("weekly/{id:guid}/submit")]
        public async Task<IActionResult> SubmitPost(Guid id, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("draft" or "sent_back")) return No(p.Status == "waiting" ? "It's already waiting for approval." : "It's already approved.");
            var err = ReadyProblem(p);
            if (err != null) return No(err);
            p.Status = "waiting"; p.Note = null; p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(await PostsViewAsync(8, ct));
        }

        /// <summary>
        /// The doctor approves the exact words. That makes a Social → Publish draft with each platform's text (the Learn
        /// more and WhatsApp links open WhatsApp with the post's code). Nothing goes out until it is scheduled.
        /// </summary>
        [HttpPost("weekly/{id:guid}/approve")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> ApprovePost(Guid id, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status != "waiting") return No(p.Status is "approved" or "scheduled" ? "This is already approved." : "This post isn't waiting for approval.");
            var name = (await MyNameAsync(ct)).Trim();
            if (name.Length == 0 || name == Me) return No("Your account has no name. Your name is shown as the reviewer, so add it in Users & roles first.");
            var now = DateTime.UtcNow;
            var doctor = Doctor();
            var footer = doctor.Name.Length > 0 ? "\n\n" + BrandRules.Footer(doctor.Name, doctor.Title) : "";
            var chans = p.Channels.Where(c => c.On && c.Text.Length > 0 && !BrandRules.KeptHere.Contains(c.Platform) && SocialPlatforms.Find(c.Platform) != null).ToList();
            if (chans.Count > 0)
            {
                var post = new SocialHubPost
                {
                    Body = chans.First().Text, Topic = BrandPlanService.HubTopic, LinkTo = "whatsapp", PagePath = p.PagePath, Status = "draft",
                    CreatedBy = p.CreatedBy.Length > 0 ? p.CreatedBy : Me, CreatedAt = now, UpdatedAt = now,
                };
                _db.SocialHubPosts.Add(post);
                foreach (var c in chans)
                {
                    var sp = SocialPlatforms.Find(c.Platform)!;
                    var text = c.Platform == "gbp" ? c.Text : c.Text + footer;
                    if (text.Length > sp.MaxChars) text = c.Text;
                    _db.SocialHubTargets.Add(new SocialHubTarget
                    {
                        PostId = post.Id, Platform = sp.Key, Mode = sp.CanDirect && SocialKeys.Status(_app, sp.Key).Connected ? "direct" : "assisted",
                        Text = text, Title = sp.HasTitle ? p.Title : null, Status = "draft", UpdatedAt = now,
                    });
                }
                await _db.SaveChangesAsync(ct);
                p.HubPostId = post.Id;
            }
            p.Status = "approved"; p.ApprovedBy = name; p.ApprovedAt = now; p.Note = null; p.UpdatedAt = now;
            await _plan.SavePostsAsync(all, Me, ct);
            Notify(p.CreatedBy, "Brand Studio: post approved", $"{name} approved \"{p.Title}\". Schedule it in Brand Studio → This week.", "brand:weekly", p.Id);
            return Ok(await PostsViewAsync(8, ct));
        }

        [HttpPost("weekly/{id:guid}/send-back")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> SendBackPost(Guid id, [FromBody] PlanNoteDto dto, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status != "waiting") return No("This post isn't waiting for approval.");
            var note = Trim(dto.Note, 1000);
            if (note == null) return No("Write what to change.");
            p.Status = "sent_back"; p.Note = note; p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            Notify(p.CreatedBy, "Brand Studio: post sent back", note, "brand:weekly", p.Id);
            return Ok(await PostsViewAsync(8, ct));
        }

        /// <summary>Takes an approved post back to draft. Only while nothing has gone out: its Social → Publish draft is removed.</summary>
        [HttpPost("weekly/{id:guid}/reopen")]
        public async Task<IActionResult> ReopenPost(Guid id, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.HubPostId != null)
            {
                var hub = await _db.SocialHubPosts.FirstOrDefaultAsync(h => h.Id == p.HubPostId, ct);
                if (hub != null && hub.Status != "draft") return No("It's scheduled or has gone out. Unschedule it in Social → Publish first.");
                if (hub != null)
                {
                    _db.SocialHubTargets.RemoveRange(await _db.SocialHubTargets.Where(t => t.PostId == hub.Id).ToListAsync(ct));
                    _db.SocialHubPosts.Remove(hub);
                    await _db.SaveChangesAsync(ct);
                }
                p.HubPostId = null;
            }
            p.Status = "draft"; p.ApprovedBy = null; p.ApprovedAt = null; p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(await PostsViewAsync(8, ct));
        }

        /// <summary>
        /// Schedules an approved post in Social → Publish for its day and time (or <c>at</c>). The card must be on it
        /// first (the page uploads it); Social → Publish posts the connected platforms and lists the rest to post by hand.
        /// </summary>
        [HttpPost("weekly/{id:guid}/schedule")]
        public async Task<IActionResult> SchedulePost(Guid id, [FromBody] PlanScheduleDto? dto, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("approved" or "scheduled")) return No("Only an approved post can be scheduled.");
            if (p.HubPostId == null) return No("This post has no Social → Publish platforms. Post it by hand and mark each one here.");
            var hub = await _db.SocialHubPosts.FirstOrDefaultAsync(h => h.Id == p.HubPostId, ct);
            if (hub == null) return No("Its Social → Publish post was removed. Press Reopen and approve it again.");
            if (hub.Status is not ("draft" or "scheduled")) return No("It has already gone out.");
            var at = dto?.At?.ToUniversalTime() ?? BrandPlanService.WhenUtc(p.Day, p.Time);
            if (at == null || at < DateTime.UtcNow.AddMinutes(2)) return No("That time has passed. Pick a time ahead.");
            if (at > DateTime.UtcNow.AddDays(120)) return No("Pick a time within the next four months.");
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => t.PostId == hub.Id).ToListAsync(ct);
            var preview = await _hub.PreviewCodesAsync(hub, ct);
            var problems = targets.SelectMany(t =>
            {
                var sp = SocialPlatforms.Find(t.Platform)!;
                return _hub.Compose(hub, t, hub.LinkTo == "none" ? null : preview(sp), hub.MediaKey != null).Problems.Select(x => $"{sp.Label}: {x}");
            }).ToList();
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems), problems });
            hub.Status = "scheduled"; hub.ScheduledAt = at; hub.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            p.Status = "scheduled"; p.UpdatedAt = DateTime.UtcNow;
            var ist = at.Value + IstClock.Offset;
            p.Day = ist.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); p.Time = ist.ToString("HH:mm", CultureInfo.InvariantCulture);
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(await PostsViewAsync(8, ct));
        }

        /// <summary>
        /// Marks a platform posted, with its link and the numbers from the app (views, likes, comments, shares). For a
        /// platform Social → Publish left for a person, the link also closes it there, so its leads are counted.
        /// </summary>
        [HttpPost("weekly/{id:guid}/mark")]
        public async Task<IActionResult> MarkPost(Guid id, [FromBody] PubMarkDto dto, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("approved" or "scheduled")) return No("Only an approved post can be marked posted.");
            var platform = dto.Platform?.Trim().ToLowerInvariant();
            if (!BrandRules.IsChannel(platform)) return No("Pick the platform.");
            var err = await MarkAsync(p.Marks, platform!, dto, p.HubPostId, ct);
            if (err != null) return No(err);
            p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(await PostsViewAsync(8, ct));
        }

        private Task<string?> MarkAsync(List<PubMark> marks, string platform, PubMarkDto dto, Guid? hubPostId, CancellationToken ct) =>
            ApplyMarkAsync(_db, _hub, marks, platform, dto, hubPostId, Me, _actor.Source, ct);

        /// <summary>
        /// Sets or clears one platform's mark: its link, the numbers from the app, who marked it and through what (a person
        /// in NexMarket, the app, or Claude). Also used by the Content tracker on Today.
        /// </summary>
        public static async Task<string?> ApplyMarkAsync(IMarketingDbContext db, SocialHubService hub, List<PubMark> marks, string platform, PubMarkDto dto,
            Guid? hubPostId, string me, string via, CancellationToken ct)
        {
            marks.RemoveAll(m => m.Platform == platform && dto.Remove == true);
            if (dto.Remove == true) return null;
            var url = Trim(dto.Url, 500);
            if (url != null && (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http"))) return "Paste the post's full link, starting with https://";
            if (hubPostId != null && url != null)
            {
                var t = await db.SocialHubTargets.FirstOrDefaultAsync(x => x.PostId == hubPostId && x.Platform == platform, ct);
                var post = await db.SocialHubPosts.AsNoTracking().FirstOrDefaultAsync(h => h.Id == hubPostId, ct);
                if (t != null && post?.Status == "sent" && t.Status is "todo" or "failed")
                {
                    var e = await hub.MarkDoneAsync(t, url, me, ct);
                    if (e != null) return e;
                }
            }
            var m = marks.FirstOrDefault(x => x.Platform == platform);
            if (m == null) { m = new PubMark { Platform = platform, By = me, Via = via }; marks.Add(m); }
            else if (url != null && m.Url == null) { m.By = me; m.Via = via; }
            if (url != null) m.Url = url;
            if (dto.Views != null || dto.Likes != null || dto.Comments != null || dto.Shares != null) m.CountedAt = DateTime.UtcNow;
            m.Views = dto.Views ?? m.Views; m.Likes = dto.Likes ?? m.Likes; m.Comments = dto.Comments ?? m.Comments; m.Shares = dto.Shares ?? m.Shares;
            if (dto.Note != null) m.Note = Trim(dto.Note, 300);
            return null;
        }

        [HttpPost("weekly/{id:guid}/skip")]
        public async Task<IActionResult> SkipPost(Guid id, CancellationToken ct)
        {
            var all = _plan.Posts();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is "approved" or "scheduled") return No("Press Reopen first: an approved post has a Social → Publish draft.");
            p.Status = "skipped"; p.UpdatedAt = DateTime.UtcNow;
            await _plan.SavePostsAsync(all, Me, ct);
            return Ok(await PostsViewAsync(8, ct));
        }

        /// <summary>Earlier posts and video scripts about the same thing, so a new one doesn't repeat them.</summary>
        [HttpPost("similar")]
        public IActionResult Similar([FromBody] PlanSimilarDto dto) => Ok(new { similar = _plan.SimilarTo(dto.Text ?? "") });

        // ───────────────────────────── Video scripts ─────────────────────────────

        private async Task<object> ScriptsViewAsync(CancellationToken ct)
        {
            var all = _plan.Scripts();
            var doctor = Doctor();
            return new
            {
                items = all.OrderByDescending(s => s.Day).Select(s => new
                {
                    s.Id, s.Day, week = BrandPlanService.WeekOf(s.Day), s.Topic, s.Theme, s.Lang, s.Hook, s.Script, s.Close, s.Screen, s.Caption, s.Tags,
                    status = s.Status is "recorded" && VideoPlatformsDone(s) ? "out" : s.Status, s.Note, s.ApprovedBy, s.ApprovedAt, s.RecordedAt,
                    marks = s.Marks, seconds = BrandPlanService.Seconds(s), views = s.Marks.Sum(m => m.Views ?? 0),
                    flags = BrandPlanService.Flags(s), similar = _plan.SimilarTo(s.Topic + " " + s.Hook, s.Id), s.CreatedAt, s.UpdatedAt,
                }).ToList(),
                platforms = BrandPlanService.VideoPlatforms, themes = BrandPlanService.Themes, thisWeek = BrandPlanService.WeekOf(Today),
                doctor = new { name = doctor.Name, title = doctor.Title },
                canEdit = await CanAsync(Pages.Social), canApprove = await CanAsync(Pages.WebsiteReview),
            };
        }

        private static bool VideoPlatformsDone(VideoScript s) => BrandPlanService.VideoPlatforms.All(p => s.Marks.Any(m => m.Platform == p));

        [HttpGet("scripts")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> ScriptsList(CancellationToken ct) => Ok(await ScriptsViewAsync(ct));

        private static string? Apply(VideoScript s, VideoScriptDto d)
        {
            if (d.Day != null) { if (!BrandPlanService.IsDay(d.Day)) return "Give the day as yyyy-MM-dd."; s.Day = d.Day; }
            if (d.Topic != null) s.Topic = Trim(d.Topic, 160) ?? "";
            if (d.Theme != null) s.Theme = BrandPlanService.Themes.Contains(d.Theme) ? d.Theme : "";
            if (d.Lang != null) { if (!BrandPlanService.Langs.Contains(d.Lang)) return "The language is hi, hinglish, en, bn or ur."; s.Lang = d.Lang; }
            if (d.Hook != null) s.Hook = Trim(d.Hook, 300) ?? "";
            if (d.Script != null) s.Script = Trim(d.Script, 2000) ?? "";
            if (d.Close != null) s.Close = Trim(d.Close, 300) ?? "";
            if (d.Screen != null) s.Screen = Trim(d.Screen, 1000);
            if (d.Caption != null) s.Caption = Trim(d.Caption, 2200);
            if (d.Tags != null) s.Tags = d.Tags.Select(t => Trim(t, 40)).Where(t => t != null).Select(t => t!.TrimStart('#')).Distinct().Take(15).ToList();
            if (s.Topic.Length < 3) return "Write what the video is about.";
            if (s.Day.Length == 0) return "Pick the week's recording day.";
            return null;
        }

        private static string? ReadyProblem(VideoScript s)
        {
            if (s.Hook.Length < 5 || s.Script.Length < 40) return "Write the hook and the script.";
            var sec = BrandPlanService.Seconds(s);
            if (sec > 75) return $"It runs about {sec} seconds when spoken. Cut it to a minute.";
            return null;
        }

        [HttpPost("scripts")]
        public async Task<IActionResult> AddScript([FromBody] VideoScriptDto dto, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = new VideoScript { CreatedBy = Me };
            var err = Apply(s, dto);
            if (err != null) return No(err);
            if (dto.Submit == true) { err = ReadyProblem(s); if (err != null) return No(err); s.Status = "waiting"; }
            all.Add(s);
            await _plan.SaveScriptsAsync(all, Me, ct);
            return Ok(new { id = s.Id, status = s.Status, seconds = BrandPlanService.Seconds(s), similar = _plan.SimilarTo(s.Topic + " " + s.Hook, s.Id), flags = BrandPlanService.Flags(s) });
        }

        [HttpPut("scripts/{id:guid}")]
        public async Task<IActionResult> UpdateScript(Guid id, [FromBody] VideoScriptDto dto, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = all.FirstOrDefault(x => x.Id == id);
            if (s == null) return NotFound(new { message = "That script isn't here any more." });
            if (s.Status is not ("draft" or "waiting" or "sent_back")) return No("It's approved. Press Reopen to change it, then send it for approval again.");
            var err = Apply(s, dto);
            if (err != null) return No(err);
            if (dto.Submit == true) { err = ReadyProblem(s); if (err != null) return No(err); s.Status = "waiting"; s.Note = null; }
            s.UpdatedAt = DateTime.UtcNow;
            await _plan.SaveScriptsAsync(all, Me, ct);
            return Ok(new { id = s.Id, status = s.Status, seconds = BrandPlanService.Seconds(s), similar = _plan.SimilarTo(s.Topic + " " + s.Hook, s.Id), flags = BrandPlanService.Flags(s) });
        }

        /// <summary>submit | reopen | recorded | skip (approve and send-back are below, for the doctor).</summary>
        [HttpPost("scripts/{id:guid}/{step:regex(^(submit|reopen|recorded|skip)$)}")]
        public async Task<IActionResult> ScriptStep(Guid id, string step, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = all.FirstOrDefault(x => x.Id == id);
            if (s == null) return NotFound();
            switch (step)
            {
                case "submit":
                    if (s.Status is not ("draft" or "sent_back")) return No(s.Status == "waiting" ? "It's already waiting for approval." : "It's already approved.");
                    var err = ReadyProblem(s);
                    if (err != null) return No(err);
                    s.Status = "waiting"; s.Note = null; break;
                case "reopen":
                    if (s.Status is "recorded" or "out") return No("He has recorded it. Write a new script instead.");
                    s.Status = "draft"; s.ApprovedBy = null; s.ApprovedAt = null; break;
                case "recorded":
                    if (s.Status != "approved") return No("Only an approved script can be marked recorded.");
                    s.Status = "recorded"; s.RecordedAt = DateTime.UtcNow; break;
                case "skip":
                    if (s.Status is "recorded" or "out") return No("He has recorded it already.");
                    s.Status = "skipped"; break;
            }
            s.UpdatedAt = DateTime.UtcNow;
            await _plan.SaveScriptsAsync(all, Me, ct);
            return Ok(await ScriptsViewAsync(ct));
        }

        [HttpPost("scripts/{id:guid}/approve")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> ApproveScript(Guid id, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = all.FirstOrDefault(x => x.Id == id);
            if (s == null) return NotFound();
            if (s.Status != "waiting") return No(s.Status == "approved" ? "This is already approved." : "This script isn't waiting for approval.");
            var name = (await MyNameAsync(ct)).Trim();
            if (name.Length == 0 || name == Me) return No("Your account has no name. Your name is shown as the reviewer, so add it in Users & roles first.");
            s.Status = "approved"; s.ApprovedBy = name; s.ApprovedAt = DateTime.UtcNow; s.Note = null; s.UpdatedAt = DateTime.UtcNow;
            await _plan.SaveScriptsAsync(all, Me, ct);
            Notify(s.CreatedBy, "Brand Studio: script approved", $"{name} approved the video script \"{s.Topic}\".", "brand:scripts", s.Id);
            return Ok(await ScriptsViewAsync(ct));
        }

        [HttpPost("scripts/{id:guid}/send-back")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> SendBackScript(Guid id, [FromBody] PlanNoteDto dto, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = all.FirstOrDefault(x => x.Id == id);
            if (s == null) return NotFound();
            if (s.Status != "waiting") return No("This script isn't waiting for approval.");
            var note = Trim(dto.Note, 1000);
            if (note == null) return No("Write what to change.");
            s.Status = "sent_back"; s.Note = note; s.UpdatedAt = DateTime.UtcNow;
            await _plan.SaveScriptsAsync(all, Me, ct);
            Notify(s.CreatedBy, "Brand Studio: script sent back", note, "brand:scripts", s.Id);
            return Ok(await ScriptsViewAsync(ct));
        }

        /// <summary>Marks the video posted on a platform (Instagram, Facebook, YouTube, Snapchat, ShareChat, WhatsApp Channel) with its link and numbers.</summary>
        [HttpPost("scripts/{id:guid}/mark")]
        public async Task<IActionResult> MarkScript(Guid id, [FromBody] PubMarkDto dto, CancellationToken ct)
        {
            var all = _plan.Scripts();
            var s = all.FirstOrDefault(x => x.Id == id);
            if (s == null) return NotFound();
            if (s.Status is not ("approved" or "recorded")) return No("Mark it recorded first.");
            var platform = dto.Platform?.Trim().ToLowerInvariant();
            if (platform == null || !BrandPlanService.VideoPlatforms.Contains(platform)) return No("Pick Instagram, Facebook, YouTube, Snapchat, ShareChat or WhatsApp Channel.");
            if (s.Status == "approved") { s.Status = "recorded"; s.RecordedAt ??= DateTime.UtcNow; }
            var err = await MarkAsync(s.Marks, platform, dto, null, ct);
            if (err != null) return No(err);
            s.UpdatedAt = DateTime.UtcNow;
            await _plan.SaveScriptsAsync(all, Me, ct);
            return Ok(await ScriptsViewAsync(ct));
        }

        // ───────────────────────────── What people asked ─────────────────────────────

        /// <summary>
        /// What people wrote on WhatsApp, Instagram and Messenger in the last <paramref name="days"/> days, by topic and town,
        /// with the words they used and the most asked questions, so the week's posts and video answer them.
        /// </summary>
        [HttpGet("asked")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> Asked([FromQuery] int days = 7, CancellationToken ct = default) => Ok(await _plan.AskedAsync(days, ct));

        // ───────────────────────────── Broadcasts ─────────────────────────────

        /// <summary>WhatsApp broadcasts waiting to go, and the ones sent in the last <paramref name="days"/> days with how they did.</summary>
        [HttpGet("broadcasts")]
        public async Task<IActionResult> Broadcasts([FromQuery] int days = 30, CancellationToken ct = default)
        {
            var since = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 365));
            var list = await _db.Broadcasts.AsNoTracking()
                .Where(b => b.Status == "scheduled" || b.Status == "sending" || b.CreatedAt >= since || (b.SentAt != null && b.SentAt >= since))
                .OrderByDescending(b => b.ScheduledAt ?? b.CreatedAt).Take(200).ToListAsync(ct);
            var ids = list.Select(b => b.Id).ToList();
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => t.BroadcastId != null && ids.Contains(t.BroadcastId.Value)).Select(t => new { t.BroadcastId, t.LeadId }).ToListAsync(ct);
            var leadIds = touches.Select(t => t.LeadId).Distinct().ToList();
            var came = (await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id) && (l.Status == "arrived" || l.Status == "admitted")).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            var by = list.Select(b => b.CreatedBy).Distinct().ToList();
            var names = await _db.Agents.AsNoTracking().Where(a => by.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
            var rows = list.Select(b =>
            {
                var mine = touches.Where(t => t.BroadcastId == b.Id).Select(t => t.LeadId).Distinct().ToList();
                return new
                {
                    b.Id, b.Kind, b.Title, b.Language, b.PreviewText, b.RecipientCount, b.ScheduledAt, b.Status, b.Error, b.SentAt, b.CreatedAt,
                    b.SentCount, b.DeliveredCount, b.ReadCount, b.ReplyCount, b.FailedCount, audience = BroadcastsController.Describe(b.AudienceJson),
                    createdBy = names.GetValueOrDefault(b.CreatedBy) ?? b.CreatedBy, leads = mine.Count, booked = mine.Count(came.Contains),
                };
            }).ToList();
            return Ok(new
            {
                upcoming = rows.Where(r => r.Status is "scheduled" or "sending").OrderBy(r => r.ScheduledAt ?? r.CreatedAt).ToList(),
                recent = rows.Where(r => r.Status is not ("scheduled" or "sending")).ToList(),
                days,
            });
        }
    }
}
