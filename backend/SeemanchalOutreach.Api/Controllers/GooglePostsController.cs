using System.Globalization;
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
    public class GPostEditDto
    {
        public string? Day { get; set; }
        public string? Time { get; set; }
        public string? Topic { get; set; }
        public string? Search { get; set; }
        public string? Lang { get; set; }
        public string? PagePath { get; set; }
        public string? Title { get; set; }
        public List<string>? Points { get; set; }
        public string? Style { get; set; }
        public string? Text { get; set; }
    }

    public class GPostPlanDto { public int Weeks { get; set; } = 4; }
    public class GPostNoteDto { public string? Note { get; set; } }
    public class GPostSettingsDto { public bool? On { get; set; } public List<int>? Days { get; set; } public string? Time { get; set; } }

    /// <summary>
    /// Google → Posts: two posts a week on the doctor's Business Profile. Claude plans and writes them; the doctor approves
    /// (Website: review); Social → Publish puts them up at the set time with the card made in the browser.
    /// </summary>
    [ApiController]
    [Route("api/v1/google/posts")]
    [Authorize]
    [PageAccess(Pages.Social)]
    public class GooglePostsController : ControllerBase
    {
        private const long MaxPicture = 8L << 20, MaxVideo = 60L << 20;
        private readonly IMarketingDbContext _db;
        private readonly IFileStore _files;
        private readonly GooglePostsService _svc;
        private readonly SocialHubService _hub;
        private readonly IAppSettings _settings;

        public GooglePostsController(IMarketingDbContext db, IFileStore files, GooglePostsService svc, SocialHubService hub, IAppSettings settings)
        {
            _db = db; _files = files; _svc = svc; _hub = hub; _settings = settings;
        }

        /// <summary>The address Google fetches an animation from (no sign-in; the key is random).</summary>
        public static string PublicVideoUrl(HttpRequest req, string token)
        {
            var host = req.Host.Value ?? "";
            var local = host.StartsWith("localhost") || host.StartsWith("127.0.0.1");
            var org = OrgScope.Current?.Key;
            return $"{(local ? req.Scheme : "https")}://{host}/api/v1/google/post-media/{token}" + (org != null ? $"?{OrgDirectory.Claim}={Uri.EscapeDataString(org)}" : "");
        }

        private async Task<object> ViewAsync(CancellationToken ct)
        {
            var posts = _svc.All().OrderBy(p => p.Day).ThenBy(p => p.Time).ToList();
            var hubs = await _svc.HubPostsAsync(posts, ct);
            var today = IstClock.NowIst.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var (name, title) = _svc.Doctor();
            return new
            {
                on = _svc.On, days = _svc.Days, time = _svc.Time,
                doctor = new { name, title },
                items = posts.Select(p =>
                {
                    var h = p.HubPostId != null && hubs.TryGetValue(p.HubPostId.Value, out var x) ? x : null;
                    return new
                    {
                        id = p.Id, day = p.Day, time = p.Time, topic = p.Topic, search = p.Search, lang = p.Lang, pagePath = p.PagePath,
                        title = p.Title, points = p.Points, style = p.Style, status = p.Status, note = p.Note, error = p.Error,
                        text = h?.Body ?? "", picture = h?.MediaUrl, hubStatus = h?.Status, hubPostId = p.HubPostId,
                        animation = p.AnimUrl, animType = p.AnimType, animStatus = p.AnimStatus, animError = p.AnimError,
                        approvedBy = p.ApprovedBy, approvedAt = p.ApprovedAt, past = string.CompareOrdinal(p.Day, today) < 0,
                    };
                }),
                counts = new
                {
                    waiting = posts.Count(p => p.Status == "waiting"),
                    planned = posts.Count(p => p.Status == "planned"),
                    approved = posts.Count(p => p.Status == "approved"),
                    live = posts.Count(p => p.Status == "live"),
                },
            };
        }

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct) => Ok(await ViewAsync(ct));

        /// <summary>Switches Google posts on (if needed) and plans the posting days of the next few weeks.</summary>
        [HttpPost("plan")]
        public async Task<IActionResult> Plan([FromBody] GPostPlanDto? dto, CancellationToken ct)
        {
            var by = User.AgentIdOf();
            if (!_svc.On) await SettingsSave(new GPostSettingsDto { On = true }, by, ct);
            var n = await _svc.PlanAsync(dto?.Weeks ?? 4, by, ct);
            return Ok(new { added = n, view = await ViewAsync(ct) });
        }

        [HttpPut("settings")]
        public async Task<IActionResult> Settings([FromBody] GPostSettingsDto dto, CancellationToken ct)
        {
            var err = await SettingsSave(dto, User.AgentIdOf(), ct);
            if (err != null) return BadRequest(new { message = err });
            return Ok(await ViewAsync(ct));
        }

        private async Task<string?> SettingsSave(GPostSettingsDto dto, string by, CancellationToken ct)
        {
            var v = new Dictionary<string, string?>();
            if (dto.On != null) v[GooglePostsService.OnKey] = dto.On.Value ? "1" : null;
            if (dto.Days != null)
            {
                var d = dto.Days.Where(x => x is >= 0 and <= 6).Distinct().OrderBy(x => x).ToList();
                if (d.Count is 0 or > 4) return "Pick one to four days a week.";
                v[GooglePostsService.DaysKey] = string.Join(',', d);
            }
            if (dto.Time != null)
            {
                if (!DateTime.TryParseExact(dto.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Give the time as HH:mm, for example 10:00.";
                v[GooglePostsService.TimeKey] = dto.Time;
            }
            if (v.Count > 0) await _settings.SetAsync(v, Array.Empty<string>(), by, ct);
            return null;
        }

        private static bool Editable(GPost p) => p.Status is "planned" or "waiting" or "sent_back" or "failed";

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] GPostEditDto dto, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (!Editable(p)) return BadRequest(new { message = p.Status == "approved" ? "It's approved. Press Change to take it back first." : "This post has gone out." });
            if (dto.Day != null)
            {
                if (!DateTime.TryParseExact(dto.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return BadRequest(new { message = "Pick a day." });
                p.Day = dto.Day;
            }
            if (dto.Time != null)
            {
                if (!DateTime.TryParseExact(dto.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return BadRequest(new { message = "Give the time as HH:mm." });
                p.Time = dto.Time;
            }
            static string? T(string? s, int max) { var t = (s ?? "").Trim(); return t.Length > max ? t[..max] : t; }
            if (dto.Topic != null) p.Topic = T(dto.Topic, 120)!;
            if (dto.Search != null) p.Search = T(dto.Search, 120)!;
            if (dto.Lang is "hi" or "hinglish" or "en") p.Lang = dto.Lang;
            if (dto.PagePath != null) p.PagePath = string.IsNullOrWhiteSpace(dto.PagePath) ? null : Attribution.PathOf(dto.PagePath);
            if (dto.Title != null) p.Title = T(dto.Title, 80)!;
            if (dto.Points != null) p.Points = dto.Points.Select(x => T(x, 60)!).Where(x => x.Length > 0).Take(3).ToList();
            if (dto.Style is "light" or "blue") p.Style = dto.Style;
            if (dto.Text != null)
            {
                var text = dto.Text.Trim();
                if (text.Length > 1500) return BadRequest(new { message = "Google takes up to 1,500 characters." });
                await _svc.HubTextAsync(p, text, User.AgentIdOf(), ct);
                if (p.Status is "planned" && text.Length > 0) p.Status = "waiting";
            }
            if (p.Status == "failed") p.Status = "waiting";
            p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        /// <summary>Claude writes (or rewrites) the card's words and the post.</summary>
        [HttpPost("{id:guid}/draft")]
        public async Task<IActionResult> Draft(Guid id, CancellationToken ct)
        {
            var p = _svc.All().FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (!Editable(p)) return BadRequest(new { message = "Only a post not yet approved can be rewritten." });
            try { await _svc.DraftAsync(id, User.AgentIdOf(), ct); }
            catch (ChatAiException ex) { return StatusCode(ex.Status, new { message = ex.Message }); }
            return Ok(await ViewAsync(ct));
        }

        /// <summary>The card, made in the browser from the post's words: the picture that goes on the post.</summary>
        [HttpPost("{id:guid}/card")]
        [RequestSizeLimit(MaxPicture + 64 * 1024)]
        public async Task<IActionResult> Card(Guid id, IFormFile? file, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (!Editable(p)) return BadRequest(new { message = "This post can't change now." });
            if (file == null || file.Length == 0 || file.Length > MaxPicture) return BadRequest(new { message = "The card didn't come through. Try again." });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var type = MetaUpload.Sniff(ms.ToArray());
            if (type is not ("image/png" or "image/jpeg")) return BadRequest(new { message = "The card must be a PNG or JPG." });
            ms.Position = 0;
            var hub = p.HubPostId == null ? null : await _db.SocialHubPosts.FirstOrDefaultAsync(h => h.Id == p.HubPostId, ct);
            hub ??= await _svc.HubTextAsync(p, "", User.AgentIdOf(), ct);
            var key = await _files.SaveAsync("social", "google-post.png", ms, type, ct);
            var old = hub.MediaKey;
            hub.MediaKey = key; hub.MediaType = type; hub.MediaName = "google-post.png";
            hub.MediaToken = GooglePostsService.NewToken();
            hub.MediaUrl = SocialHubController.PublicMediaUrl(Request, hub.MediaToken);
            hub.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (old != null) await _files.DeleteAsync(old, ct);
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        /// <summary>The 8-second animation, made in the browser (MP4 where the browser can, else WebM).</summary>
        [HttpPost("{id:guid}/animation")]
        [RequestSizeLimit(MaxVideo + 64 * 1024)]
        public async Task<IActionResult> Animation(Guid id, IFormFile? file, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (!Editable(p)) return BadRequest(new { message = "This post can't change now." });
            if (file == null || file.Length == 0 || file.Length > MaxVideo) return BadRequest(new { message = "The animation didn't come through, or is over 60 MB." });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var b = ms.ToArray();
            var type = MetaUpload.Sniff(b) == "video/mp4" ? "video/mp4"
                : b.Length > 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3 ? "video/webm" : null;
            if (type == null) return BadRequest(new { message = "The animation must be an MP4 or WebM video." });
            ms.Position = 0;
            var key = await _files.SaveAsync("social", type == "video/mp4" ? "google-post.mp4" : "google-post.webm", ms, type, ct);
            var old = p.AnimKey;
            p.AnimKey = key; p.AnimType = type; p.AnimToken = GooglePostsService.NewToken();
            p.AnimUrl = PublicVideoUrl(Request, p.AnimToken);
            p.AnimStatus = null; p.AnimError = null; p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            if (old != null) await _files.DeleteAsync(old, ct);
            return Ok(await ViewAsync(ct));
        }

        /// <summary>The doctor's yes: the post is scheduled in Social → Publish for its day and time.</summary>
        [HttpPost("{id:guid}/approve")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("waiting" or "sent_back" or "failed")) return BadRequest(new { message = p.Status == "planned" ? "The AI hasn't written it yet." : "It's already approved." });
            var hub = p.HubPostId == null ? null : await _db.SocialHubPosts.FirstOrDefaultAsync(h => h.Id == p.HubPostId, ct);
            if (hub == null || string.IsNullOrWhiteSpace(hub.Body)) return BadRequest(new { message = "Write the post first." });
            if (hub.MediaKey == null) return BadRequest(new { message = "Make the card first." });
            if (hub.Status is not ("draft" or "scheduled")) return BadRequest(new { message = "This post has gone out." });
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => t.PostId == hub.Id).ToListAsync(ct);
            if (targets.Count == 0) return BadRequest(new { message = "The post has no Google target. Write it again." });
            var preview = await _hub.PreviewCodesAsync(hub, ct);
            var problems = targets.SelectMany(t =>
            {
                var pl = SocialPlatforms.Find(t.Platform)!;
                return _hub.Compose(hub, t, hub.LinkTo == "none" ? null : preview(pl), true).Problems;
            }).ToList();
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems) });
            var at = GooglePostsService.WhenUtc(p) ?? DateTime.UtcNow;
            if (at < DateTime.UtcNow.AddMinutes(2)) at = DateTime.UtcNow.AddMinutes(2);
            hub.Status = "scheduled"; hub.ScheduledAt = at; hub.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            p.Status = "approved"; p.Note = null; p.Error = null; p.ApprovedBy = User.AgentIdOf(); p.ApprovedAt = DateTime.UtcNow; p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        [HttpPost("{id:guid}/send-back")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> SendBack(Guid id, [FromBody] GPostNoteDto? dto, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("waiting" or "approved")) return BadRequest(new { message = "Only a post waiting for approval can be sent back." });
            if (!await UnscheduleAsync(p, ct)) return BadRequest(new { message = "It's going out right now, so it can't be sent back." });
            p.Status = "sent_back"; p.Note = (dto?.Note ?? "").Trim() is { Length: > 0 } n ? (n.Length > 500 ? n[..500] : n) : null; p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        /// <summary>Takes an approved post back to waiting, so it can be changed.</summary>
        [HttpPost("{id:guid}/reopen")]
        public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is not ("approved" or "skipped")) return BadRequest(new { message = "It isn't approved." });
            if (!await UnscheduleAsync(p, ct)) return BadRequest(new { message = "It's going out right now." });
            p.Status = p.HubPostId == null ? "planned" : "waiting"; p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        [HttpPost("{id:guid}/skip")]
        public async Task<IActionResult> Skip(Guid id, CancellationToken ct)
        {
            var posts = _svc.All();
            var p = posts.FirstOrDefault(x => x.Id == id);
            if (p == null) return NotFound();
            if (p.Status is "live") return BadRequest(new { message = "It's already on Google." });
            if (!await UnscheduleAsync(p, ct)) return BadRequest(new { message = "It's going out right now." });
            p.Status = "skipped"; p.UpdatedAt = DateTime.UtcNow;
            await _svc.SaveAsync(posts, User.AgentIdOf(), ct);
            return Ok(await ViewAsync(ct));
        }

        private async Task<bool> UnscheduleAsync(GPost p, CancellationToken ct)
        {
            if (p.HubPostId == null) return true;
            var hub = await _db.SocialHubPosts.FirstOrDefaultAsync(h => h.Id == p.HubPostId, ct);
            if (hub == null || hub.Status == "draft") return true;
            if (hub.Status != "scheduled") return false;
            hub.Status = "draft"; hub.ScheduledAt = null; hub.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return true;
        }
    }

    /// <summary>
    /// A Google post's animation, for Google to fetch when it is added to the profile (Google needs a public address).
    /// Not behind the CRM login; the address carries a random 32-character key.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("api/v1/google/post-media")]
    public class GooglePostMediaController : ControllerBase
    {
        private readonly GooglePostsService _svc;
        private readonly IFileStore _files;
        public GooglePostMediaController(GooglePostsService svc, IFileStore files) { _svc = svc; _files = files; }

        [HttpGet("{token}")]
        public async Task<IActionResult> Get(string token, CancellationToken ct)
        {
            if (token.Length != 32 || !token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return NotFound();
            var p = _svc.All().FirstOrDefault(x => x.AnimToken == token);
            if (p?.AnimKey == null) return NotFound();
            var f = await _files.OpenAsync(p.AnimKey, ct);
            if (f == null) return NotFound();
            Response.Headers.CacheControl = "public, max-age=86400";
            return File(f.Value.Content, p.AnimType ?? f.Value.ContentType, enableRangeProcessing: true);
        }
    }
}
