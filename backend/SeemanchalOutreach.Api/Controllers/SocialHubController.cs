using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class HubTargetDto
    {
        public string? Platform { get; set; }
        /// <summary>direct | assisted</summary>
        public string? Mode { get; set; }
        public string? Text { get; set; }
        public string? Title { get; set; }
        public string? Place { get; set; }
    }

    public class HubPostDto
    {
        public string? Body { get; set; }
        public string? Topic { get; set; }
        public Guid? TopicId { get; set; }
        /// <summary>website | whatsapp | none</summary>
        public string? LinkTo { get; set; }
        public string? PagePath { get; set; }
        public List<HubTargetDto>? Targets { get; set; }
    }

    public class HubSendDto
    {
        /// <summary>When to post; empty (or within a minute) posts now.</summary>
        public DateTime? At { get; set; }
    }

    public class HubDoneDto { public string? Url { get; set; } }

    /// <summary>
    /// Social → Publish: one post written once and sent to Facebook, Instagram, Google Business Profile, X, LinkedIn,
    /// Threads and Telegram directly, and prepared for Quora, Reddit, Substack and ShareChat to post by hand. Every post
    /// carries its own tracked link, so the leads it brings show in Lead sources.
    /// </summary>
    [ApiController]
    [Route("api/v1/social/hub")]
    [Authorize]
    [PageAccess(Pages.Social)]
    public class SocialHubController : ControllerBase
    {
        private const long MaxPicture = 8 * 1024 * 1024;
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IFileStore _files;
        private readonly SocialHubService _hub;

        public SocialHubController(IMarketingDbContext db, IAppSettings settings, IConfiguration config, IFileStore files, SocialHubService hub)
        {
            _db = db; _settings = settings; _config = config; _files = files; _hub = hub;
        }

        /// <summary>The address Instagram, Threads and Google fetch the picture from (no sign-in; the key is random).</summary>
        public static string PublicMediaUrl(HttpRequest req, string token)
        {
            var host = req.Host.Value ?? "";
            var local = host.StartsWith("localhost") || host.StartsWith("127.0.0.1");
            var org = OrgScope.Current?.Key;
            return $"{(local ? req.Scheme : "https")}://{host}/api/v1/social/media/{token}" + (org != null ? $"?{OrgDirectory.Claim}={Uri.EscapeDataString(org)}" : "");
        }

        [HttpGet("platforms")]
        public async Task<IActionResult> Platforms(CancellationToken ct)
        {
            var departments = await _db.Departments.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.Order).Select(d => d.Name).ToListAsync(ct);
            var kw = await _db.KwTopics.AsNoTracking().Where(t => t.Status != "dismissed").OrderBy(t => t.Name).Select(t => new { id = t.Id, name = t.Name }).ToListAsync(ct);
            var wa = LeadInbox.Wa(_settings, _config);
            return Ok(new
            {
                platforms = SocialPlatforms.All.Select(p =>
                {
                    var (connected, account, expiresAt) = SocialKeys.Status(_settings, p.Key);
                    return new
                    {
                        key = p.Key, label = p.Label, canDirect = p.CanDirect, connected, account, expiresAt, maxChars = p.MaxChars,
                        needsPicture = p.NeedsPicture, linkInText = p.LinkInText, hasTitle = p.HasTitle, placeLabel = p.PlaceLabel, note = p.Note,
                    };
                }),
                topics = departments.Concat(SocialPostsService.Themes).Distinct(),
                keywordTopics = kw,
                siteUrl = SiteConfig.Load(_settings).SiteUrl,
                whatsapp = LeadInbox.DisplayPhone(wa) != null,
                counts = await CountsAsync(ct),
            });
        }

        private async Task<object> CountsAsync(CancellationToken ct)
        {
            var t = await _db.SocialHubTargets.AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, n = g.Count() }).ToListAsync(ct);
            var p = await _db.SocialHubPosts.AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, n = g.Count() }).ToListAsync(ct);
            int T(string s) => t.FirstOrDefault(x => x.Key == s)?.n ?? 0;
            int P(string s) => p.FirstOrDefault(x => x.Key == s)?.n ?? 0;
            return new { drafts = P("draft"), scheduled = P("scheduled"), todo = T("todo"), failed = T("failed") };
        }

        // ───────────────────────────── Posts ─────────────────────────────

        private async Task<object> ViewAsync(SocialHubPost post, List<SocialHubTarget> targets, Func<SocialPlatform, string>? preview, CancellationToken ct)
        {
            var linkIds = targets.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).ToList();
            var codes = linkIds.Count == 0 ? new Dictionary<Guid, string>() : await _db.TrackedLinks.AsNoTracking().Where(l => linkIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Code, ct);
            var meta = MetaConfig.Load(_settings);
            var hasPicture = post.MediaKey != null;
            var order = SocialPlatforms.All.Select(p => p.Key).ToList();
            return new
            {
                id = post.Id, body = post.Body, topic = post.Topic, topicId = post.TopicId, linkTo = post.LinkTo, pagePath = post.PagePath,
                picture = post.MediaToken == null ? null : new { url = post.MediaUrl, name = post.MediaName, type = post.MediaType },
                scheduledAt = post.ScheduledAt, status = post.Status, createdBy = post.CreatedBy, createdAt = post.CreatedAt, updatedAt = post.UpdatedAt,
                targets = targets.OrderBy(t => order.IndexOf(t.Platform)).Select(t =>
                {
                    var p = SocialPlatforms.Find(t.Platform)!;
                    var code = t.LinkId != null && codes.TryGetValue(t.LinkId.Value, out var c) ? c : post.LinkTo == "none" ? null : preview?.Invoke(p);
                    var composed = _hub.Compose(post, t, code, hasPicture);
                    return new
                    {
                        id = t.Id, platform = t.Platform, label = p.Label, mode = t.Mode, text = t.Text, title = t.Title, place = t.Place,
                        status = t.Status, url = t.Url, error = t.Error, postedAt = t.PostedAt, postedBy = t.PostedBy, attempts = t.Attempts,
                        code, codeFinal = t.LinkId != null,
                        preview = new { text = composed.Text, length = composed.Length, max = composed.Max, problems = composed.Problems, warnings = composed.Warnings, link = composed.LinkUrl },
                        handUrl = t.Mode == "assisted" || t.Status == "failed" ? SocialAdapters.HandUrl(t.Platform, composed.Text, t.Title, t.Place, composed.LinkUrl, meta) : null,
                    };
                }),
            };
        }

        /// <summary>drafts | scheduled | todo (waiting for a person or failed) | sent</summary>
        [HttpGet("posts")]
        public async Task<IActionResult> List([FromQuery] string? view, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        {
            page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 5, 50);
            var q = _db.SocialHubPosts.AsNoTracking();
            q = view switch
            {
                "drafts" => q.Where(p => p.Status == "draft"),
                "scheduled" => q.Where(p => p.Status == "scheduled" || p.Status == "sending"),
                "todo" => q.Where(p => _db.SocialHubTargets.Any(t => t.PostId == p.Id && (t.Status == "todo" || t.Status == "failed"))),
                _ => q.Where(p => p.Status == "sent"),
            };
            var total = await q.CountAsync(ct);
            var posts = await (view == "scheduled" ? q.OrderBy(p => p.ScheduledAt) : q.OrderByDescending(p => p.ScheduledAt ?? p.UpdatedAt))
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            var ids = posts.Select(p => p.Id).ToList();
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => ids.Contains(t.PostId)).ToListAsync(ct);
            var items = new List<object>();
            foreach (var p in posts)
            {
                var preview = p.Status is "draft" or "scheduled" ? await _hub.PreviewCodesAsync(p, ct) : null;
                items.Add(await ViewAsync(p, targets.Where(t => t.PostId == p.Id).ToList(), preview, ct));
            }
            return Ok(new { total, page, pageSize, items, counts = await CountsAsync(ct) });
        }

        [HttpGet("posts/{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => t.PostId == id).ToListAsync(ct);
            return Ok(await ViewAsync(post, targets, await _hub.PreviewCodesAsync(post, ct), ct));
        }

        private static string? Clean(string? s, int max) { var t = (s ?? "").Trim(); return t.Length == 0 ? null : t.Length > max ? t[..max] : t; }

        private string? Apply(SocialHubPost post, HubPostDto dto, List<SocialHubTarget> existing, out List<SocialHubTarget> targets)
        {
            targets = existing;
            post.Body = (dto.Body ?? "").Trim();
            if (post.Body.Length > 100_000) return "The post is too long.";
            post.Topic = Clean(dto.Topic, 80);
            post.TopicId = dto.TopicId;
            post.LinkTo = dto.LinkTo is "website" or "whatsapp" or "none" ? dto.LinkTo : "website";
            var path = Attribution.PathOf(dto.PagePath);
            post.PagePath = path is null or "/" ? null : path;
            post.UpdatedAt = DateTime.UtcNow;
            if (dto.Targets == null) return null;
            var seen = new HashSet<string>();
            var next = new List<SocialHubTarget>();
            foreach (var d in dto.Targets)
            {
                var p = SocialPlatforms.Find(d.Platform);
                if (p == null) return $"Unknown platform: {d.Platform}";
                if (!seen.Add(p.Key)) continue;
                var t = existing.FirstOrDefault(x => x.Platform == p.Key) ?? new SocialHubTarget { PostId = post.Id, Platform = p.Key };
                t.Mode = p.CanDirect && d.Mode != "assisted" ? "direct" : "assisted";
                var own = Clean(d.Text, 100_000);
                t.Text = own == null || own == post.Body ? null : own;
                t.Title = Clean(d.Title, 300);
                t.Place = Clean(d.Place, 300);
                t.UpdatedAt = DateTime.UtcNow;
                next.Add(t);
            }
            targets = next;
            return null;
        }

        [HttpPost("posts")]
        public async Task<IActionResult> Create([FromBody] HubPostDto dto, CancellationToken ct)
        {
            var post = new SocialHubPost { CreatedBy = User.AgentIdOf() };
            var err = Apply(post, dto, new(), out var targets);
            if (err != null) return BadRequest(new { message = err });
            _db.SocialHubPosts.Add(post);
            _db.SocialHubTargets.AddRange(targets);
            await _db.SaveChangesAsync(ct);
            return await Get(post.Id, ct);
        }

        [HttpPut("posts/{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] HubPostDto dto, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            if (post.Status is not ("draft" or "scheduled")) return BadRequest(new { message = "This post has gone out, so it can't be changed here. Edit it on each platform." });
            var existing = await _db.SocialHubTargets.Where(t => t.PostId == id).ToListAsync(ct);
            var err = Apply(post, dto, existing, out var targets);
            if (err != null) return BadRequest(new { message = err });
            if (dto.Targets != null)
            {
                _db.SocialHubTargets.RemoveRange(existing.Where(e => !targets.Contains(e)));
                _db.SocialHubTargets.AddRange(targets.Where(t => !existing.Contains(t)));
            }
            await _db.SaveChangesAsync(ct);
            return await Get(id, ct);
        }

        [HttpPost("posts/{id:guid}/picture")]
        [RequestSizeLimit(MaxPicture + 64 * 1024)]
        public async Task<IActionResult> Picture(Guid id, IFormFile? file, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            if (post.Status is not ("draft" or "scheduled")) return BadRequest(new { message = "This post has gone out." });
            if (file == null || file.Length == 0) return BadRequest(new { message = "Pick a picture." });
            if (file.Length > MaxPicture) return BadRequest(new { message = "The picture is over 8 MB. Make it smaller first." });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var type = MetaUpload.Sniff(bytes);
            if (type is not ("image/jpeg" or "image/png")) return BadRequest(new { message = "Use a JPG or PNG picture." });
            ms.Position = 0;
            var name = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120) name = type == "image/png" ? "picture.png" : "picture.jpg";
            var key = await _files.SaveAsync("social", name, ms, type, ct);
            var old = post.MediaKey;
            post.MediaKey = key; post.MediaType = type; post.MediaName = name;
            post.MediaToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            post.MediaUrl = PublicMediaUrl(Request, post.MediaToken);
            post.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (old != null) await _files.DeleteAsync(old, ct);
            return await Get(id, ct);
        }

        [HttpDelete("posts/{id:guid}/picture")]
        public async Task<IActionResult> RemovePicture(Guid id, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            if (post.Status is not ("draft" or "scheduled")) return BadRequest(new { message = "This post has gone out." });
            var old = post.MediaKey;
            post.MediaKey = null; post.MediaType = null; post.MediaName = null; post.MediaToken = null; post.MediaUrl = null; post.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (old != null) await _files.DeleteAsync(old, ct);
            return await Get(id, ct);
        }

        /// <summary>Posts now, or at the time given. Checks every platform first; nothing goes out while one has a problem.</summary>
        [HttpPost("posts/{id:guid}/send")]
        public async Task<IActionResult> Send(Guid id, [FromBody] HubSendDto? dto, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            if (post.Status is not ("draft" or "scheduled")) return BadRequest(new { message = "This post has already gone out." });
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => t.PostId == id).ToListAsync(ct);
            if (targets.Count == 0) return BadRequest(new { message = "Pick at least one platform." });
            var preview = await _hub.PreviewCodesAsync(post, ct);
            var problems = targets.SelectMany(t =>
            {
                var p = SocialPlatforms.Find(t.Platform)!;
                return _hub.Compose(post, t, post.LinkTo == "none" ? null : preview(p), post.MediaKey != null).Problems.Select(x => $"{p.Label}: {x}");
            }).ToList();
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems), problems });
            var own = string.Join("\n", targets.Select(t => t.Text).Where(x => !string.IsNullOrWhiteSpace(x)));
            if (ComplianceCheck.Blocker(post.Body + "\n" + own) is { } rule) return BadRequest(new { message = rule });

            var at = dto?.At?.ToUniversalTime();
            if (at != null && at > DateTime.UtcNow.AddMinutes(1))
            {
                if (at > DateTime.UtcNow.AddDays(120)) return BadRequest(new { message = "Pick a time within the next four months." });
                post.Status = "scheduled"; post.ScheduledAt = at; post.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return await Get(id, ct);
            }
            post.Status = "sending"; post.ScheduledAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            await _hub.SendAsync(id, User.AgentIdOf(), ct);
            return await Get(id, ct);
        }

        [HttpPost("posts/{id:guid}/unschedule")]
        public async Task<IActionResult> Unschedule(Guid id, CancellationToken ct)
        {
            var n = await _db.SocialHubPosts.Where(p => p.Id == id && p.Status == "scheduled")
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "draft").SetProperty(p => p.ScheduledAt, (DateTime?)null).SetProperty(p => p.UpdatedAt, DateTime.UtcNow), ct);
            if (n == 0) return BadRequest(new { message = "It isn't scheduled any more; it may be going out now." });
            return await Get(id, ct);
        }

        [HttpDelete("posts/{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var post = await _db.SocialHubPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (post == null) return NotFound();
            var targets = await _db.SocialHubTargets.Where(t => t.PostId == id).ToListAsync(ct);
            if (targets.Any(t => t.Status is "posted" or "posting") || post.Status == "sending")
                return BadRequest(new { message = "Some of it has gone out already, so it stays here. Delete it on the platform if it shouldn't be up." });
            var linkIds = targets.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).ToList();
            foreach (var l in await _db.TrackedLinks.Where(l => linkIds.Contains(l.Id)).ToListAsync(ct)) { l.IsActive = false; l.UpdatedAt = DateTime.UtcNow; }
            _db.SocialHubTargets.RemoveRange(targets);
            _db.SocialHubPosts.Remove(post);
            await _db.SaveChangesAsync(ct);
            if (post.MediaKey != null) await _files.DeleteAsync(post.MediaKey, ct);
            return Ok(new { ok = true });
        }

        // ───────────────────────────── One platform ─────────────────────────────

        private async Task<SocialHubTarget?> TargetAsync(Guid id, CancellationToken ct) => await _db.SocialHubTargets.FirstOrDefaultAsync(t => t.Id == id, ct);

        /// <summary>Posted by hand: the link to the post is pasted back.</summary>
        [HttpPost("targets/{id:guid}/done")]
        public async Task<IActionResult> Done(Guid id, [FromBody] HubDoneDto dto, CancellationToken ct)
        {
            var t = await TargetAsync(id, ct);
            if (t == null) return NotFound();
            if (t.Status is not ("todo" or "failed")) return BadRequest(new { message = t.Status == "posted" ? "It's already marked posted." : "Send the post first." });
            var err = await _hub.MarkDoneAsync(t, dto.Url ?? "", User.AgentIdOf(), ct);
            if (err != null) return BadRequest(new { message = err });
            return await Get(t.PostId, ct);
        }

        [HttpPost("targets/{id:guid}/retry")]
        public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
        {
            var t = await TargetAsync(id, ct);
            if (t == null) return NotFound();
            if (t.Status != "failed" || t.Mode != "direct") return BadRequest(new { message = "Only a post that failed can be tried again." });
            t.Status = "queued"; t.Error = null; t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            var post = await _db.SocialHubPosts.FirstAsync(p => p.Id == t.PostId, ct);
            await _hub.PostQueuedAsync(post, User.AgentIdOf(), ct);
            return await Get(t.PostId, ct);
        }

        /// <summary>A failed direct post is posted by hand instead.</summary>
        [HttpPost("targets/{id:guid}/by-hand")]
        public async Task<IActionResult> ByHand(Guid id, CancellationToken ct)
        {
            var t = await TargetAsync(id, ct);
            if (t == null) return NotFound();
            if (t.Status != "failed") return BadRequest(new { message = "Only a post that failed can be switched to posting by hand." });
            t.Mode = "assisted"; t.Status = "todo"; t.Error = null; t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await Get(t.PostId, ct);
        }

        [HttpPost("targets/{id:guid}/skip")]
        public async Task<IActionResult> Skip(Guid id, CancellationToken ct)
        {
            var t = await TargetAsync(id, ct);
            if (t == null) return NotFound();
            if (t.Status is not ("todo" or "failed")) return BadRequest(new { message = "Only a post still waiting can be left out." });
            t.Status = "skipped"; t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await Get(t.PostId, ct);
        }

        [HttpPost("targets/{id:guid}/reopen")]
        public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
        {
            var t = await TargetAsync(id, ct);
            if (t == null) return NotFound();
            if (t.Status != "skipped") return BadRequest(new { message = "It isn't left out." });
            t.Status = t.Mode == "direct" ? "failed" : "todo"; t.Error = t.Mode == "direct" ? "Left out earlier. Press Try again to post it." : null; t.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await Get(t.PostId, ct);
        }
    }

    /// <summary>
    /// A post's picture, for Instagram, Threads and Google to fetch when posting (they need a public address). Not behind
    /// the CRM login; the address carries a random 32-character key, and only pictures added in Social → Publish and Ads are here.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("api/v1/social/media")]
    public class SocialMediaController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IFileStore _files;
        public SocialMediaController(IMarketingDbContext db, IFileStore files) { _db = db; _files = files; }

        [HttpGet("{token}")]
        public async Task<IActionResult> Get(string token, CancellationToken ct)
        {
            if (token.Length != 32 || !token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return NotFound();
            var post = await _db.SocialHubPosts.AsNoTracking().Where(p => p.MediaToken == token).Select(p => new { p.MediaKey, p.MediaType }).FirstOrDefaultAsync(ct)
                ?? await _db.MetaAds.AsNoTracking().Where(p => p.MediaToken == token).Select(p => new { p.MediaKey, p.MediaType }).FirstOrDefaultAsync(ct);
            if (post?.MediaKey == null) return NotFound();
            var f = await _files.OpenAsync(post.MediaKey, ct);
            if (f == null) return NotFound();
            Response.Headers.CacheControl = "public, max-age=86400";
            return File(f.Value.Content, post.MediaType ?? f.Value.ContentType);
        }
    }

    /// <summary>
    /// Social → Setup → More platforms: X, LinkedIn and Threads (each with the hospital's own developer app and a
    /// sign-in), and Telegram (a bot). Secrets are stored encrypted and never sent back.
    /// </summary>
    [ApiController]
    [Route("api/v1/settings/social-platforms")]
    [Authorize(Roles = "Admin,admin")]
    public class SocialPlatformsSettingsController : ControllerBase
    {
        public static readonly string[] OAuthPlatforms = { "x", "linkedin", "threads" };
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly SocialAdapters _adapters;

        public SocialPlatformsSettingsController(IAppSettings settings, IConfiguration config, SocialAdapters adapters) { _settings = settings; _config = config; _adapters = adapters; }

        private string? G(string p, string k) => SocialKeys.Get(_settings, p, k);
        private static string? Hint(string? s) => string.IsNullOrEmpty(s) ? null : s.Length <= 6 ? "••••" : "••••" + s[^4..];
        private object SecretInfo(string p, string k) => new { set = G(p, k) != null, hint = Hint(G(p, k)), unreadable = SocialKeys.Unreadable(_settings, p, k) };

        public static string RedirectUri(HttpRequest req, string platform)
        {
            var host = req.Host.Value ?? "";
            var local = host.StartsWith("localhost") || host.StartsWith("127.0.0.1");
            return $"{(local ? req.Scheme : "https")}://{host}/api/v1/social/oauth/{platform}/callback";
        }

        [HttpGet]
        public IActionResult Get()
        {
            object St(string p)
            {
                var (connected, account, expiresAt) = SocialKeys.Status(_settings, p);
                return new { connected, account, expiresAt, connectedAt = SocialKeys.Date(_settings, p, "connectedAt") };
            }
            return Ok(new
            {
                x = new { clientId = G("x", "clientId"), clientSecret = SecretInfo("x", "clientSecret"), redirectUri = RedirectUri(Request, "x"), status = St("x") },
                linkedin = new
                {
                    clientId = G("linkedin", "clientId"), clientSecret = SecretInfo("linkedin", "clientSecret"), version = G("linkedin", "version") ?? SocialAdapters.DefaultLinkedInVersion,
                    redirectUri = RedirectUri(Request, "linkedin"), orgId = G("linkedin", "orgId"), signedIn = G("linkedin", "accessToken") != null,
                    postAs = G("linkedin", "postAs") ?? "page", personName = G("linkedin", "personName"),
                    renews = G("linkedin", "refreshToken") != null, status = St("linkedin"),
                },
                threads = new { appId = G("threads", "appId"), appSecret = SecretInfo("threads", "appSecret"), redirectUri = RedirectUri(Request, "threads"), status = St("threads") },
                telegram = new { botToken = SecretInfo("telegram", "botToken"), chatId = G("telegram", "chatId"), chatUsername = G("telegram", "chatUsername"), status = St("telegram") },
            });
        }

        /// <summary>Saves a platform's app details. Changing the app signs it out, since the old sign-in belongs to the old app.</summary>
        [HttpPut("{platform}")]
        public async Task<IActionResult> Save(string platform, [FromBody] Dictionary<string, string?> body, CancellationToken ct)
        {
            string? V(string k) => body.TryGetValue(k, out var v) ? v?.Trim() : null;
            bool Has(string k) => body.ContainsKey(k);
            var save = new Dictionary<string, string?>();
            var by = User.AgentIdOf();
            switch (platform)
            {
                case "x":
                case "linkedin":
                case "threads":
                {
                    var idKey = platform == "threads" ? "appId" : "clientId";
                    var secretKey = platform == "threads" ? "appSecret" : "clientSecret";
                    if (Has(idKey))
                    {
                        var id = V(idKey) ?? "";
                        if (id.Length > 200 || id.Contains(' ')) return BadRequest(new { message = "That doesn't look like an app or client ID." });
                        if (id != (G(platform, idKey) ?? "")) { save[idKey] = id; SignOut(platform, save); }
                    }
                    if (Has(secretKey) && !string.IsNullOrEmpty(V(secretKey)))
                    {
                        var s = V(secretKey)!;
                        if (s.Length < 8 || s.Length > 200 || s.Contains(' ')) return BadRequest(new { message = "That doesn't look like a secret." });
                        save[secretKey] = s;
                    }
                    if (platform == "linkedin" && Has("version"))
                    {
                        var v = V("version") ?? "";
                        if (v.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(v, @"^20\d{4}$")) return BadRequest(new { message = "The LinkedIn version looks like 202605 (year and month)." });
                        save["version"] = v;
                    }
                    // The company page or one person's own profile. Changing it signs out: the two need different LinkedIn permissions.
                    if (platform == "linkedin" && Has("postAs"))
                    {
                        var postAs = V("postAs") == "person" ? "person" : "page";
                        if (postAs != (G("linkedin", "postAs") ?? "page")) { save["postAs"] = postAs; SignOut(platform, save); }
                    }
                    break;
                }
                case "telegram":
                {
                    var token = Has("botToken") && !string.IsNullOrEmpty(V("botToken")) ? V("botToken")! : G("telegram", "botToken");
                    var chat = Has("chatId") ? V("chatId") : G("telegram", "chatId");
                    if (token == null) return BadRequest(new { message = "Paste the bot token from @BotFather." });
                    if (!System.Text.RegularExpressions.Regex.IsMatch(token, @"^\d{5,15}:[A-Za-z0-9_\-]{30,50}$")) return BadRequest(new { message = "A bot token looks like 123456789:AA… (from @BotFather)." });
                    if (string.IsNullOrWhiteSpace(chat)) return BadRequest(new { message = "Add the channel, as @channelname." });
                    chat = chat.StartsWith("https://t.me/", StringComparison.OrdinalIgnoreCase) ? "@" + chat[13..].Trim('/') : chat;
                    var check = await CheckTelegramAsync(token, chat, ct);
                    if (check.Error != null) return BadRequest(new { message = check.Error });
                    save["botToken"] = token; save["chatId"] = check.ChatId; save["chatTitle"] = check.Title; save["chatUsername"] = check.Username;
                    save["connectedAt"] = DateTime.UtcNow.ToString("o");
                    break;
                }
                default:
                    return NotFound();
            }
            if (save.Count > 0) await SocialKeys.SaveAsync(_settings, platform, save, by, ct);
            return Get();
        }

        private static void SignOut(string platform, Dictionary<string, string?> save)
        {
            save["accessToken"] = null; save["refreshToken"] = null; save["expiresAt"] = null; save["connectedAt"] = null;
            if (platform == "x") save["handle"] = null;
            if (platform == "threads") { save["userId"] = null; save["username"] = null; }
            if (platform == "linkedin") { save["orgId"] = null; save["orgName"] = null; save["personId"] = null; save["personName"] = null; }
        }

        private sealed record TelegramCheck(string? ChatId, string? Title, string? Username, string? Error);

        /// <summary>The bot must work and be an admin of the channel with the right to post.</summary>
        private async Task<TelegramCheck> CheckTelegramAsync(string token, string chat, CancellationToken ct)
        {
            var me = await _adapters.SendAsync(new HttpRequestMessage(HttpMethod.Get, SocialAdapters.TelegramUrl(token, "getMe")), ct);
            var botId = SocialAdapters.Str(me.Root, "result", "id");
            if (!me.Ok || botId == null) return new(null, null, null, me.Status == 0 ? "Could not reach Telegram." : "Telegram doesn't know that bot token. Copy it again from @BotFather.");
            var c = await _adapters.SendAsync(new HttpRequestMessage(HttpMethod.Get, SocialAdapters.TelegramUrl(token, "getChat") + "?chat_id=" + Uri.EscapeDataString(chat)), ct);
            if (!c.Ok) return new(null, null, null, "The bot can't see that channel. Add the bot to the channel as an admin, then try again.");
            var id = SocialAdapters.Str(c.Root, "result", "id");
            var m = await _adapters.SendAsync(new HttpRequestMessage(HttpMethod.Get, SocialAdapters.TelegramUrl(token, "getChatMember") + $"?chat_id={Uri.EscapeDataString(chat)}&user_id={botId}"), ct);
            var status = SocialAdapters.Str(m.Root, "result", "status");
            var canPost = m.Root.ValueKind == JsonValueKind.Object && m.Root.TryGetProperty("result", out var r) && r.TryGetProperty("can_post_messages", out var cp) && cp.ValueKind == JsonValueKind.True;
            var type = SocialAdapters.Str(c.Root, "result", "type");
            if (status != "administrator" || (type == "channel" && !canPost)) return new(null, null, null, "The bot isn't an admin of the channel with permission to post messages. Make it one in the channel's settings.");
            return new(id, SocialAdapters.Str(c.Root, "result", "title"), SocialAdapters.Str(c.Root, "result", "username"), null);
        }

        /// <summary>Starts the sign-in: returns the platform's sign-in page to send the admin to.</summary>
        [HttpPost("{platform}/connect")]
        public async Task<IActionResult> Connect(string platform, [FromBody] GoogleConnectDto dto, CancellationToken ct)
        {
            if (!OAuthPlatforms.Contains(platform)) return NotFound();
            var idKey = platform == "threads" ? "appId" : "clientId";
            var secretKey = platform == "threads" ? "appSecret" : "clientSecret";
            var id = G(platform, idKey);
            if (id == null || G(platform, secretKey) == null) return BadRequest(new { message = "Save the app's ID and secret first." });
            var allowed = (_config["Cors:AllowedOrigins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var returnTo = dto.ReturnTo?.TrimEnd('/');
            if (returnTo == null || !(allowed.Contains(returnTo, StringComparer.OrdinalIgnoreCase) || returnTo.StartsWith("http://localhost")))
                returnTo = allowed.FirstOrDefault() ?? "";
            var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            var redirect = Uri.EscapeDataString(RedirectUri(Request, platform));
            string url;
            var save = new Dictionary<string, string?> { ["oauthState"] = state, ["stateAt"] = DateTime.UtcNow.ToString("o"), ["returnTo"] = returnTo };
            switch (platform)
            {
                case "x":
                {
                    var verifier = B64(RandomNumberGenerator.GetBytes(32));
                    var challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                    save["verifier"] = verifier;
                    url = $"https://x.com/i/oauth2/authorize?response_type=code&client_id={Uri.EscapeDataString(id)}&redirect_uri={redirect}" +
                          $"&scope={Uri.EscapeDataString("tweet.read tweet.write users.read offline.access media.write")}&state={state}&code_challenge={challenge}&code_challenge_method=S256";
                    break;
                }
                case "linkedin":
                    url = $"https://www.linkedin.com/oauth/v2/authorization?response_type=code&client_id={Uri.EscapeDataString(id)}&redirect_uri={redirect}" +
                          $"&state={state}&scope={Uri.EscapeDataString(G("linkedin", "postAs") == "person" ? "openid profile w_member_social" : "r_organization_social w_organization_social rw_organization_admin")}";
                    break;
                default:
                    url = $"https://threads.net/oauth/authorize?client_id={Uri.EscapeDataString(id)}&redirect_uri={redirect}" +
                          $"&scope={Uri.EscapeDataString("threads_basic,threads_content_publish")}&response_type=code&state={state}";
                    break;
            }
            await SocialKeys.SaveAsync(_settings, platform, save, User.AgentIdOf(), ct);
            return Ok(new { url });
        }

        private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        [HttpPost("{platform}/disconnect")]
        public async Task<IActionResult> Disconnect(string platform, CancellationToken ct)
        {
            var save = new Dictionary<string, string?>();
            if (platform == "telegram") { save["botToken"] = null; save["chatId"] = null; save["chatTitle"] = null; save["chatUsername"] = null; save["connectedAt"] = null; }
            else if (OAuthPlatforms.Contains(platform)) SignOut(platform, save);
            else return NotFound();
            await SocialKeys.SaveAsync(_settings, platform, save, User.AgentIdOf(), ct);
            return Get();
        }

        /// <summary>The LinkedIn pages the signed-in person administers.</summary>
        [HttpGet("linkedin/pages")]
        public async Task<IActionResult> LinkedInPages(CancellationToken ct)
        {
            var (pages, error) = await LinkedInPagesAsync(_adapters, ct);
            if (error != null) return BadRequest(new { message = error });
            return Ok(new { pages = pages.Select(p => new { id = p.Id, name = p.Name }) });
        }

        public static async Task<(List<(string Id, string Name)> Pages, string? Error)> LinkedInPagesAsync(SocialAdapters a, CancellationToken ct)
        {
            var (token, err) = await a.LinkedInTokenAsync(ct);
            if (token == null) return (new(), err);
            var r = await a.SendAsync(a.LinkedIn(HttpMethod.Get, "/rest/organizationAcls?q=roleAssignee&role=ADMINISTRATOR&state=APPROVED", token), ct);
            if (!r.Ok) return (new(), r.Status == 403 ? "LinkedIn hasn't given this app the Community Management API yet, or this person isn't an admin of a page." : $"LinkedIn said {r.Status}.");
            var list = new List<(string, string)>();
            if (r.Root.TryGetProperty("elements", out var els) && els.ValueKind == JsonValueKind.Array)
                foreach (var e in els.EnumerateArray())
                {
                    var urn = SocialAdapters.Str(e, "organization") ?? SocialAdapters.Str(e, "organizationTarget");
                    var id = urn?.Split(':').LastOrDefault();
                    if (id == null || list.Any(x => x.Item1 == id)) continue;
                    var o = await a.SendAsync(a.LinkedIn(HttpMethod.Get, $"/rest/organizations/{id}", token), ct);
                    list.Add((id, SocialAdapters.Str(o.Root, "localizedName") ?? $"Page {id}"));
                }
            return (list, null);
        }

        public class LinkedInPageDto { public string? OrgId { get; set; } }

        [HttpPut("linkedin/page")]
        public async Task<IActionResult> PickLinkedInPage([FromBody] LinkedInPageDto dto, CancellationToken ct)
        {
            var (pages, error) = await LinkedInPagesAsync(_adapters, ct);
            if (error != null) return BadRequest(new { message = error });
            var page = pages.FirstOrDefault(p => p.Id == dto.OrgId);
            if (page.Id == null) return BadRequest(new { message = "Pick one of the pages listed." });
            await SocialKeys.SaveAsync(_settings, "linkedin", new() { ["orgId"] = page.Id, ["orgName"] = page.Name }, User.AgentIdOf(), ct);
            return Get();
        }
    }

    /// <summary>
    /// X, LinkedIn and Threads send the admin back here after signing in. Not behind the CRM login (it's a browser
    /// redirect), so it only accepts the one-time state made by Connect within the last 15 minutes.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("api/v1/social/oauth")]
    public class SocialOAuthController : ControllerBase
    {
        private readonly IAppSettings _settings;
        private readonly SocialAdapters _a;
        public SocialOAuthController(IAppSettings settings, SocialAdapters adapters) { _settings = settings; _a = adapters; }

        [HttpGet("{platform}/callback")]
        public async Task<IActionResult> Callback(string platform, [FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error,
            [FromQuery(Name = "error_description")] string? errorDescription, CancellationToken ct)
        {
            if (!SocialPlatformsSettingsController.OAuthPlatforms.Contains(platform)) return NotFound();
            string? G(string k) => SocialKeys.Get(_settings, platform, k);
            var back = (G("returnTo") ?? "") + $"/admin/social?tab=setup&platform={platform}";
            IActionResult Done(string? problem) => Redirect(back + (problem == null ? "&connected=1" : "&error=" + Uri.EscapeDataString(problem)));
            var label = SocialPlatforms.Label(platform);

            var at = SocialKeys.Date(_settings, platform, "stateAt") ?? DateTime.MinValue;
            var saved = G("oauthState");
            var fresh = saved != null && state != null && at > DateTime.UtcNow.AddMinutes(-15)
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(saved), Encoding.UTF8.GetBytes(state));
            if (!fresh) return Done("This sign-in link has expired. Press Connect again.");
            var verifier = G("verifier");
            await SocialKeys.SaveAsync(_settings, platform, new() { ["oauthState"] = null, ["stateAt"] = null, ["verifier"] = null }, platform, ct);
            if (error != null) return Done(error is "access_denied" or "user_cancelled_login" or "user_cancelled_authorize" ? $"{label} sign-in was cancelled." : $"{label} said: {errorDescription ?? error}");
            if (string.IsNullOrWhiteSpace(code)) return Done($"{label} didn't send a sign-in code.");
            var redirect = SocialPlatformsSettingsController.RedirectUri(Request, platform);
            var now = DateTime.UtcNow;

            switch (platform)
            {
                case "x":
                {
                    var id = G("clientId") ?? ""; var secret = G("clientSecret") ?? "";
                    var req = new HttpRequestMessage(HttpMethod.Post, $"{SocialAdapters.XApi}/2/oauth2/token")
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier ?? "", ["client_id"] = id,
                        }),
                    };
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{id}:{secret}")));
                    var r = await _a.SendAsync(req, ct);
                    var access = SocialAdapters.Str(r.Root, "access_token");
                    var refresh = SocialAdapters.Str(r.Root, "refresh_token");
                    if (!r.Ok || access == null) return Done("X didn't finish the sign-in: " + (SocialAdapters.Str(r.Root, "error_description") ?? r.Status.ToString(CultureInfo.InvariantCulture)));
                    if (refresh == null) return Done("X didn't give a lasting sign-in. Check the app has offline.access (OAuth 2.0, Web App, read and write).");
                    var secs = int.TryParse(SocialAdapters.Str(r.Root, "expires_in"), out var s) ? s : 7200;
                    var me = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{SocialAdapters.XApi}/2/users/me") { Headers = { Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access) } }, ct);
                    await SocialKeys.SaveAsync(_settings, "x", new()
                    {
                        ["accessToken"] = access, ["refreshToken"] = refresh, ["expiresAt"] = now.AddSeconds(secs).ToString("o"),
                        ["handle"] = SocialAdapters.Str(me.Root, "data", "username"), ["connectedAt"] = now.ToString("o"),
                    }, "x", ct);
                    return Done(null);
                }
                case "linkedin":
                {
                    var r = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://www.linkedin.com/oauth/v2/accessToken")
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = G("clientId") ?? "", ["client_secret"] = G("clientSecret") ?? "",
                        }),
                    }, ct);
                    var access = SocialAdapters.Str(r.Root, "access_token");
                    if (!r.Ok || access == null) return Done("LinkedIn didn't finish the sign-in: " + (SocialAdapters.Str(r.Root, "error_description") ?? r.Status.ToString(CultureInfo.InvariantCulture)));
                    var secs = int.TryParse(SocialAdapters.Str(r.Root, "expires_in"), out var s) ? s : 5184000;
                    await SocialKeys.SaveAsync(_settings, "linkedin", new()
                    {
                        ["accessToken"] = access, ["refreshToken"] = SocialAdapters.Str(r.Root, "refresh_token"), ["expiresAt"] = now.AddSeconds(secs).ToString("o"), ["connectedAt"] = now.ToString("o"),
                    }, "linkedin", ct);
                    // Posting as a person: who signed in is who the posts come from (OpenID userinfo gives their member id).
                    if (G("postAs") == "person")
                    {
                        var me = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://api.linkedin.com/v2/userinfo") { Headers = { Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access) } }, ct);
                        var sub = SocialAdapters.Str(me.Root, "sub");
                        if (!me.Ok || sub == null) return Done("LinkedIn didn't say who signed in. Check the app has \"Sign In with LinkedIn using OpenID Connect\" and \"Share on LinkedIn\".");
                        await SocialKeys.SaveAsync(_settings, "linkedin", new() { ["personId"] = sub, ["personName"] = SocialAdapters.Str(me.Root, "name") }, "linkedin", ct);
                        return Done(null);
                    }
                    // One page: picked straight away. Several: the admin picks in Setup.
                    var (pages, _) = await SocialPlatformsSettingsController.LinkedInPagesAsync(_a, ct);
                    if (pages.Count == 1) await SocialKeys.SaveAsync(_settings, "linkedin", new() { ["orgId"] = pages[0].Id, ["orgName"] = pages[0].Name }, "linkedin", ct);
                    return Done(null);
                }
                default:
                {
                    var r = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{SocialAdapters.ThreadsApi}/oauth/access_token")
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["client_id"] = G("appId") ?? "", ["client_secret"] = G("appSecret") ?? "", ["grant_type"] = "authorization_code", ["redirect_uri"] = redirect, ["code"] = code,
                        }),
                    }, ct);
                    var shortToken = SocialAdapters.Str(r.Root, "access_token");
                    if (!r.Ok || shortToken == null) return Done("Threads didn't finish the sign-in: " + (SocialAdapters.Str(r.Root, "error", "message") ?? SocialAdapters.Str(r.Root, "error_message") ?? r.Status.ToString(CultureInfo.InvariantCulture)));
                    var l = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Get,
                        $"{SocialAdapters.ThreadsApi}/access_token?grant_type=th_exchange_token&client_secret={Uri.EscapeDataString(G("appSecret") ?? "")}&access_token={Uri.EscapeDataString(shortToken)}"), ct);
                    var access = SocialAdapters.Str(l.Root, "access_token");
                    if (!l.Ok || access == null) return Done("Threads didn't give a lasting sign-in. Check the app secret is the Threads app secret.");
                    var secs = int.TryParse(SocialAdapters.Str(l.Root, "expires_in"), out var s) ? s : 5184000;
                    var me = await _a.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{SocialAdapters.ThreadsApi}/v1.0/me?fields=id,username&access_token={Uri.EscapeDataString(access)}"), ct);
                    await SocialKeys.SaveAsync(_settings, "threads", new()
                    {
                        ["accessToken"] = access, ["expiresAt"] = now.AddSeconds(secs).ToString("o"), ["connectedAt"] = now.ToString("o"),
                        ["userId"] = SocialAdapters.Str(me.Root, "id") ?? SocialAdapters.Str(r.Root, "user_id"), ["username"] = SocialAdapters.Str(me.Root, "username"),
                    }, "threads", ct);
                    return Done(null);
                }
            }
        }
    }
}
