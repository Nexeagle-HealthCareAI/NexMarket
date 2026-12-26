using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class VideoNewDto
    {
        public string? Title { get; set; }
        public string? Lang { get; set; }
        public Guid? ScriptId { get; set; }
        public string? FileName { get; set; }
        public long? Bytes { get; set; }
        public string? Kind { get; set; }
    }

    public class VideoPlanDto
    {
        public VideoPlan? Plan { get; set; }
        /// <summary>True renders the versions straight after saving.</summary>
        public bool? Render { get; set; }
    }

    public class VideoFeedbackDto
    {
        public string? Text { get; set; }
        public int? Version { get; set; }
    }

    public class VideoTextDto
    {
        public string? Platform { get; set; }
        public string? Title { get; set; }
        public string? Text { get; set; }
        public List<string>? Tags { get; set; }
    }

    public class VideoTextsDto { public List<VideoTextDto>? Texts { get; set; } }

    public class VideoSubmitDto { public int? Version { get; set; } }

    public class VideoScheduleDto
    {
        public DateTime? At { get; set; }
        public List<string>? Platforms { get; set; }
    }

    public class MemoNewDto
    {
        public string? Title { get; set; }
        public string? Lang { get; set; }
        public MemoPlan? Plan { get; set; }
    }

    public class MemoPlanDto
    {
        public MemoPlan? Plan { get; set; }
        public bool? Render { get; set; }
    }

    public class VideoTitleDto
    {
        public string? Title { get; set; }
        public string? Lang { get; set; }
    }

    /// <summary>
    /// Brand Studio → Videos. The team uploads a clip shot on a phone; NexMarket writes out what is said with timings;
    /// Claude (through the connector) or a person writes the edit plan; NexMarket renders the shapes; the team asks for
    /// changes until it is right; the doctor approves one version; it goes out at the time chosen. Nothing is posted
    /// before the doctor's approval.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/brand/videos")]
    [PageAccess(Pages.Social)]
    public class VideoStudioController : ControllerBase
    {
        public static readonly string[] PostPlatforms = { "youtube", "youtube_short", "instagram", "facebook" };
        private readonly IMarketingDbContext _db;
        private readonly IFileStore _files;
        private readonly IPermissionService _perms;
        private readonly INotifier _notifier;
        private readonly IAppSettings _app;

        public VideoStudioController(IMarketingDbContext db, IFileStore files, IPermissionService perms, INotifier notifier, IAppSettings app)
        { _db = db; _files = files; _perms = perms; _notifier = notifier; _app = app; }

        private string Me => User.AgentIdOf();
        private IActionResult No(string message) => BadRequest(new { message });
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
        private async Task<bool> CanAsync(string page) => User.IsAdmin() || await _perms.GetLevelAsync(User, page) >= Pages.Edit;
        private static string? Trim(string? s, int max) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length > max ? s[..max] : s; }

        private void Notify(string? to, string title, string body, Guid id)
        {
            if (string.IsNullOrEmpty(to)) return;
            _notifier.Notify(new NotifyJob { To = new List<string> { to }, Except = Me, Kind = "brand", Title = title, Body = body, Link = "brand:videos", RefId = id.ToString() });
        }

        private string FileUrl(BrandVideo v, VideoVersion x) => $"/api/v1/brand/video-files/{v.ShareToken}/{x.N}/{x.Shape}";

        private object Summary(BrandVideo v)
        {
            var versions = VideoStudio.Versions(v);
            var latest = versions.Count == 0 ? 0 : versions.Max(x => x.N);
            var poster = versions.Where(x => x.N == latest).OrderBy(x => x.Shape == "9x16" ? 0 : 1).FirstOrDefault();
            return new
            {
                v.Id, v.Title, v.Lang, v.Kind, v.Status, v.ScriptId, v.SourceName, v.SourceBytes, v.Seconds, v.Width, v.Height,
                hasTranscript = v.TranscriptJson != null, hasPlan = v.PlanJson != null, v.PlanVersion, latestVersion = latest,
                poster = poster == null ? null : FileUrl(v, poster) + "/poster",
                openFeedback = VideoStudio.Feedback(v).Count(f => !f.Done),
                v.ApprovedVersion, v.ApprovedBy, v.ApprovedAt, v.ScheduledAt, v.Platforms, v.Note, v.Error,
                v.CreatedByName, v.CreatedAt, v.UpdatedAt,
            };
        }

        private object Detail(BrandVideo v, bool canApprove, bool canEdit)
        {
            var plan = VideoStudio.Plan(v);
            var words = VideoStudio.Words(v.TranscriptJson);
            var versions = VideoStudio.Versions(v);
            return new
            {
                video = Summary(v),
                sentences = VideoStudio.Sentences(v.TranscriptJson),
                text = words.Count == 0 ? null : string.Join(' ', words.Select(w => w.Text)),
                plan,
                memo = VideoStudio.Memo(v),
                finishedSeconds = plan != null ? Math.Round(VideoStudio.Length(plan), 2) : VideoStudio.Memo(v) is { } mp ? Math.Round(MemoStudio.Length(mp), 2) : (double?)null,
                captions = plan == null ? null : VideoStudio.Captions(plan, words).Select(c => new { from = Math.Round(c.From, 2), to = Math.Round(c.To, 2), c.Text }),
                versions = versions.OrderByDescending(x => x.N).ThenBy(x => x.Shape).Select(x => new
                {
                    x.N, x.PlanVersion, x.Shape, label = VideoStudio.ShapeLabel(x.Shape), x.Seconds, x.Bytes, x.Width, x.Height, x.At,
                    url = FileUrl(v, x), poster = x.PosterKey == null ? null : FileUrl(v, x) + "/poster",
                }),
                feedback = VideoStudio.Feedback(v),
                texts = string.IsNullOrEmpty(v.PostTextJson) ? new List<VideoTextDto>() : JsonSerializer.Deserialize<List<VideoTextDto>>(v.PostTextJson, VideoStudio.Json) ?? new(),
                posted = string.IsNullOrEmpty(v.PostedJson) ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(v.PostedJson),
                canApprove, canEdit,
            };
        }

        [HttpGet]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> List([FromQuery] string? status, CancellationToken ct)
        {
            var q = _db.BrandVideos.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.Status == status);
            var rows = await q.OrderByDescending(v => v.UpdatedAt).Take(100).ToListAsync(ct);
            return Ok(new
            {
                videos = rows.Select(Summary),
                waiting = rows.Count(v => v.Status == "waiting"),
                canEdit = await CanAsync(Pages.Social), canApprove = await CanAsync(Pages.WebsiteReview),
                chunkBytes = VideoStudio.ChunkBytes, maxBytes = VideoStudio.MaxBytes,
            });
        }

        [HttpGet("{id:guid}")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            return Ok(Detail(v, await CanAsync(Pages.WebsiteReview), await CanAsync(Pages.Social)));
        }

        /// <summary>Starts an upload: the clip then comes in pieces of chunkBytes (PUT chunk/0, 1, 2 …) and finish.</summary>
        [HttpPost]
        public async Task<IActionResult> Create([FromBody] VideoNewDto dto, CancellationToken ct)
        {
            var title = Trim(dto.Title, 120);
            if (title == null) return No("Give the video a short title.");
            var name = Path.GetFileName(dto.FileName ?? "");
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (!VideoStudio.VideoExt.Contains(ext)) return No("Upload a video file (MP4 or MOV from the phone).");
            if (dto.Bytes is not > 0) return No("The file is empty.");
            if (dto.Bytes > VideoStudio.MaxBytes) return No("Videos can be up to 1.5 GB. Send it from the phone at 1080p instead of 4K.");
            var lang = VideoStudio.Langs.Contains(dto.Lang) ? dto.Lang! : "hi";
            if (dto.ScriptId != null && !HttpContext.RequestServices.GetRequiredService<BrandPlanService>().Scripts().Any(s => s.Id == dto.ScriptId)) dto.ScriptId = null;
            var v = new BrandVideo
            {
                Title = title, Lang = lang, ScriptId = dto.ScriptId, Kind = dto.Kind == "memo" ? "memo" : "doctor", SourceName = name.Length > 150 ? name[^150..] : name,
                SourceBytes = dto.Bytes.Value, Status = "uploading", CreatedBy = Me, CreatedByName = await MyNameAsync(ct),
            };
            _db.BrandVideos.Add(v);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = v.Id, chunkBytes = VideoStudio.ChunkBytes, chunks = (int)((v.SourceBytes + VideoStudio.ChunkBytes - 1) / VideoStudio.ChunkBytes) });
        }

        // ───────────────────────────── Memo videos ─────────────────────────────

        /// <summary>A starting set of four scenes for a topic, to edit before making the video.</summary>
        [HttpGet("memo/sample")]
        public IActionResult MemoSample([FromQuery] string? topic) => Ok(MemoStudio.Sample(Trim(topic, 80) ?? "पानी"));

        /// <summary>A new weekly Memo video: no clip to upload, the scenes are drawn. Starts from the sample when no scenes are sent.</summary>
        [HttpPost("memo")]
        public async Task<IActionResult> CreateMemo([FromBody] MemoNewDto dto, CancellationToken ct)
        {
            var title = Trim(dto.Title, 120);
            if (title == null) return No("Give the mascot video a short title (the week's topic).");
            var lang = VideoStudio.Langs.Contains(dto.Lang) ? dto.Lang! : "hi";
            var plan = dto.Plan ?? MemoStudio.Sample(title);
            if (string.IsNullOrWhiteSpace(plan.Topic)) plan.Topic = title;
            var problems = MemoStudio.Tidy(plan);
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems), problems });
            var v = new BrandVideo
            {
                Title = title, Lang = lang, Kind = "memo", SourceName = "", Status = "ready", PlanVersion = 1,
                PlanJson = JsonSerializer.Serialize(plan, VideoStudio.Json), CreatedBy = Me, CreatedByName = await MyNameAsync(ct),
            };
            _db.BrandVideos.Add(v);
            await _db.SaveChangesAsync(ct);
            return Ok(Summary(v));
        }

        /// <summary>Saves a Memo video's scenes; with render true it makes the new version straight after.</summary>
        [HttpPut("{id:guid}/memo")]
        public async Task<IActionResult> SaveMemo(Guid id, [FromBody] MemoPlanDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Kind != "memo") return No("This is a filmed clip: save its edit with PUT plan.");
            if (v.Status is "waiting" or "approved" or "scheduled" or "posted") return No("This video is with the doctor or already approved. Take it back first.");
            if (v.Status == "rendering") return No("A version is being made right now. Wait for it to finish.");
            if (dto.Plan == null) return No("Send the scenes.");
            var problems = MemoStudio.Tidy(dto.Plan);
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems), problems });
            var words = dto.Plan.Scenes.SelectMany(s => new[] { s.Label, s.Title, s.Bubble }.Concat(s.Lines).Concat(s.Say)).Where(x => x != null);
            var flags = BrandRules.NmcFlags(string.Join(" ", words));
            if (dto.Plan.Music?.Key is { Length: > 0 } mk && !Music().Any(m => m.Key == mk)) dto.Plan.Music = null;
            v.PlanJson = JsonSerializer.Serialize(dto.Plan, VideoStudio.Json);
            v.PlanVersion++;
            if (dto.Render == true) { v.Status = "rendering"; v.Attempts = 0; v.WorkStartedAt = null; }
            else if (v.Status is "failed") v.Status = "ready";
            v.Error = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (dto.Render == true) VideoWorker.Poke();
            return Ok(new { planVersion = v.PlanVersion, status = v.Status, seconds = Math.Round(MemoStudio.Length(dto.Plan), 2), flags = flags.Select(f => new { f.Text, f.Why }) });
        }

        private static string PartPath(Guid id) => Path.Combine(VideoStudio.WorkDir(), $"up-{id:N}.part");

        [HttpPut("{id:guid}/chunk/{index:int}")]
        [RequestSizeLimit(VideoStudio.ChunkBytes + 64 * 1024)]
        public async Task<IActionResult> Chunk(Guid id, int index, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status != "uploading") return No("This upload is already finished.");
            if (index < v.ChunksIn) return Ok(new { next = v.ChunksIn });
            if (index > v.ChunksIn) return Conflict(new { message = "A piece is missing; carry on from the next one.", next = v.ChunksIn });
            var path = PartPath(id);
            if (index == 0 && System.IO.File.Exists(path)) System.IO.File.Delete(path);
            var expect = (long)index * VideoStudio.ChunkBytes;
            if (System.IO.File.Exists(path) && new FileInfo(path).Length != expect)
            {
                // The server restarted mid-upload: start again from the beginning.
                v.ChunksIn = 0; await _db.SaveChangesAsync(ct);
                return Conflict(new { message = "The upload was interrupted. It starts again.", next = 0 });
            }
            long got;
            await using (var o = new FileStream(path, FileMode.Append, FileAccess.Write))
            {
                await Request.Body.CopyToAsync(o, ct);
                got = o.Length;
            }
            if (got > v.SourceBytes) { System.IO.File.Delete(path); v.ChunksIn = 0; await _db.SaveChangesAsync(ct); return No("More data came than the file's size. Upload it again."); }
            v.ChunksIn = index + 1;
            v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { next = v.ChunksIn, received = got });
        }

        [HttpPost("{id:guid}/finish")]
        public async Task<IActionResult> Finish(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status != "uploading") return Ok(Summary(v));
            var path = PartPath(id);
            if (!System.IO.File.Exists(path) || new FileInfo(path).Length != v.SourceBytes) return No("Not all of the file arrived. Upload it again.");
            var head = new byte[16];
            await using (var f = System.IO.File.OpenRead(path)) await f.ReadAsync(head, ct);
            // MP4/MOV/3GP start with an 'ftyp' box; MKV/WebM with the EBML magic.
            var isMp4 = head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p';
            var isMkv = head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3;
            if (!isMp4 && !isMkv) { System.IO.File.Delete(path); _db.BrandVideos.Remove(v); await _db.SaveChangesAsync(ct); return No("This file isn't a video. Upload the MP4 or MOV from the phone."); }
            var ext = Path.GetExtension(v.SourceName).ToLowerInvariant();
            var mime = ext switch { ".mov" => "video/quicktime", ".webm" => "video/webm", ".mkv" => "video/x-matroska", ".3gp" => "video/3gpp", _ => "video/mp4" };
            await using (var f = System.IO.File.OpenRead(path)) v.SourceKey = await _files.SaveAsync("brand-videos/raw", v.SourceName, f, mime, ct);
            // Keep the local copy so the worker doesn't fetch it back.
            System.IO.File.Move(path, Path.Combine(VideoStudio.WorkDir(), $"src-{v.Id:N}{(VideoStudio.VideoExt.Contains(ext) ? ext : ".mp4")}"), true);
            v.Status = "uploaded"; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            VideoWorker.Poke();
            return Ok(Summary(v));
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Rename(Guid id, [FromBody] VideoTitleDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            var title = Trim(dto.Title, 120);
            if (title != null) v.Title = title;
            if (dto.Lang != null && VideoStudio.Langs.Contains(dto.Lang) && dto.Lang != v.Lang)
            {
                v.Lang = dto.Lang;
                // A different language means writing the sound out again.
                if (v.Status is "ready" or "review" or "sent_back") { v.Status = "uploaded"; v.TranscriptJson = null; v.Attempts = 0; v.WorkStartedAt = null; VideoWorker.Poke(); }
            }
            v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(Summary(v));
        }

        /// <summary>The written-out sound: every word and sentence with its time in the raw clip (seconds).</summary>
        [HttpGet("{id:guid}/transcript")]
        public async Task<IActionResult> Transcript(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.TranscriptJson == null) return Ok(new { status = v.Status, v.Seconds, message = v.Status is "uploaded" or "transcribing" ? "Still being written out. Try again in a minute." : v.Error ?? "No words were written out." });
            var words = VideoStudio.Words(v.TranscriptJson);
            return Ok(new
            {
                v.Title, v.Lang, v.Seconds, v.Width, v.Height, v.ScriptId,
                sentences = VideoStudio.Sentences(v.TranscriptJson),
                words = words.Select(w => new { t = w.Text, a = Math.Round(w.From, 2), b = Math.Round(w.To, 2) }),
                gaps = words.Zip(words.Skip(1)).Where(p => p.Second.From - p.First.To >= 0.7).Select(p => new { from = Math.Round(p.First.To, 2), to = Math.Round(p.Second.From, 2) }),
            });
        }

        /// <summary>Saves an edit plan (a new plan version); with render true, renders it straight away.</summary>
        [HttpPut("{id:guid}/plan")]
        public async Task<IActionResult> SavePlan(Guid id, [FromBody] VideoPlanDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is "uploading" or "uploaded" or "transcribing") return No("Wait until the clip has been written out.");
            if (v.Status is "waiting" or "approved" or "scheduled" or "posted") return No("This video is with the doctor or already approved. Take it back first.");
            if (v.Status == "rendering") return No("A version is being made right now. Wait for it to finish.");
            if (v.Kind == "memo") return No("This is a mascot video: save its scenes with PUT memo.");
            if (dto.Plan == null) return No("Send the plan.");
            var problems = VideoStudio.Tidy(dto.Plan, v.Seconds);
            if (problems.Count > 0) return BadRequest(new { message = string.Join(" ", problems), problems });
            var flags = BrandRules.NmcFlags(string.Join(" ", new[] { dto.Plan.Hook?.Text, dto.Plan.NameStrip?.Title }.Concat(dto.Plan.Ending?.Lines ?? new()).Concat(dto.Plan.Captions.Lines.Select(l => l.Text)).Where(s => s != null)));
            v.PlanJson = JsonSerializer.Serialize(dto.Plan, VideoStudio.Json);
            v.PlanVersion++;
            if (dto.Render == true) { v.Status = "rendering"; v.Attempts = 0; v.WorkStartedAt = null; }
            else if (v.Status is "ready" or "failed") v.Status = "ready";
            v.Error = null;
            v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (dto.Render == true) VideoWorker.Poke();
            return Ok(new
            {
                planVersion = v.PlanVersion, status = v.Status, finishedSeconds = Math.Round(VideoStudio.Length(dto.Plan), 2),
                captions = VideoStudio.Captions(dto.Plan, VideoStudio.Words(v.TranscriptJson)).Count,
                flags = flags.Select(f => new { f.Text, f.Why }),
            });
        }

        [HttpPost("{id:guid}/render")]
        public async Task<IActionResult> Render(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.PlanJson == null) return No("Write the edit plan first.");
            if (v.Status is "waiting" or "approved" or "scheduled" or "posted") return No("This video is with the doctor or already approved.");
            if (v.Status == "rendering") return Ok(Summary(v));
            v.Status = "rendering"; v.Attempts = 0; v.WorkStartedAt = null; v.Error = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            VideoWorker.Poke();
            return Ok(Summary(v));
        }

        /// <summary>What to change, in plain words, for Claude (through the connector) or the team to act on.</summary>
        [HttpPost("{id:guid}/feedback")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> AddFeedback(Guid id, [FromBody] VideoFeedbackDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            var text = Trim(dto.Text, 1500);
            if (text == null) return No("Write what to change.");
            var fb = VideoStudio.Feedback(v);
            fb.Add(new VideoFeedback { By = Me, ByName = await MyNameAsync(ct), Text = text, Version = dto.Version });
            v.FeedbackJson = JsonSerializer.Serialize(fb, VideoStudio.Json);
            v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (v.CreatedBy != Me) Notify(v.CreatedBy, "Brand Studio: change asked on a video", $"{v.Title}: {text}", v.Id);
            return Ok(new { feedback = fb });
        }

        /// <summary>Each platform's caption, title and tags for when it is posted.</summary>
        [HttpPut("{id:guid}/texts")]
        public async Task<IActionResult> SaveTexts(Guid id, [FromBody] VideoTextsDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is "scheduled" or "posted") return No("It's already scheduled or posted.");
            var list = new List<VideoTextDto>();
            foreach (var t in dto.Texts ?? new())
            {
                var p = t.Platform?.Trim().ToLowerInvariant();
                if (p == null || !PostPlatforms.Contains(p)) return No("Platforms: youtube, youtube_short, instagram, facebook.");
                var max = p.StartsWith("youtube") ? 5000 : 2200;
                list.Add(new VideoTextDto
                {
                    Platform = p, Title = Trim(t.Title, 100), Text = Trim(t.Text, max),
                    Tags = (t.Tags ?? new()).Select(x => x.Trim().TrimStart('#')).Where(x => x.Length is > 0 and <= 60).Distinct().Take(20).ToList(),
                });
            }
            var flags = BrandRules.NmcFlags(string.Join(" ", list.Select(x => x.Title + " " + x.Text)));
            v.PostTextJson = JsonSerializer.Serialize(list, VideoStudio.Json);
            v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { texts = list, flags = flags.Select(f => new { f.Text, f.Why }) });
        }

        [HttpPost("{id:guid}/submit")]
        public async Task<IActionResult> Submit(Guid id, [FromBody] VideoSubmitDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is not ("review" or "sent_back")) return No(v.Status == "waiting" ? "It's already with the doctor." : "Make a version first.");
            var versions = VideoStudio.Versions(v);
            var n = dto.Version ?? (versions.Count == 0 ? 0 : versions.Max(x => x.N));
            if (!versions.Any(x => x.N == n)) return No("Pick a version that has been made.");
            if (string.IsNullOrEmpty(v.PostTextJson)) return No("Write the captions for each platform first (Posting text).");
            v.ApprovedVersion = n; v.Status = "waiting"; v.Note = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(Summary(v));
        }

        [HttpPost("{id:guid}/approve")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status != "waiting") return No(v.Status is "approved" or "scheduled" ? "This is already approved." : "This video isn't waiting for approval.");
            var name = (await MyNameAsync(ct)).Trim();
            if (name.Length == 0 || name == Me) return No("Your account has no name. Your name is shown as the reviewer, so add it in Users & roles first.");
            v.Status = "approved"; v.ApprovedBy = name; v.ApprovedAt = DateTime.UtcNow; v.Note = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            Notify(v.CreatedBy, "Brand Studio: video approved", $"{name} approved \"{v.Title}\" (version {v.ApprovedVersion}). Choose when it goes out.", v.Id);
            return Ok(Summary(v));
        }

        [HttpPost("{id:guid}/send-back")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> SendBack(Guid id, [FromBody] PlanNoteDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status != "waiting") return No("This video isn't waiting for approval.");
            var note = Trim(dto.Note, 1500);
            if (note == null) return No("Write what to change.");
            var fb = VideoStudio.Feedback(v);
            fb.Add(new VideoFeedback { By = Me, ByName = await MyNameAsync(ct), Text = note, Version = v.ApprovedVersion });
            v.FeedbackJson = JsonSerializer.Serialize(fb, VideoStudio.Json);
            v.Status = "sent_back"; v.Note = note; v.ApprovedVersion = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            Notify(v.CreatedBy, "Brand Studio: video sent back", $"{v.Title}: {note}", v.Id);
            return Ok(Summary(v));
        }

        /// <summary>Takes an approved or waiting video back to editing (nothing has gone out yet).</summary>
        [HttpPost("{id:guid}/reopen")]
        public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is not ("waiting" or "approved" or "scheduled")) return No("Only a video waiting, approved or scheduled can be taken back.");
            v.Status = "review"; v.ApprovedVersion = null; v.ApprovedBy = null; v.ApprovedAt = null; v.ScheduledAt = null; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(Summary(v));
        }

        /// <summary>When the approved version goes out, and where. NexMarket posts it then (YouTube, Instagram, Facebook).</summary>
        [HttpPost("{id:guid}/schedule")]
        public async Task<IActionResult> Schedule(Guid id, [FromBody] VideoScheduleDto dto, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is not ("approved" or "scheduled")) return No("The doctor approves it first.");
            var platforms = (dto.Platforms ?? new()).Select(p => p.Trim().ToLowerInvariant()).Where(p => PostPlatforms.Contains(p)).Distinct().ToList();
            if (platforms.Count == 0) return No("Pick at least one platform.");
            var at = dto.At?.ToUniversalTime() ?? DateTime.UtcNow.AddMinutes(5);
            if (at < DateTime.UtcNow.AddMinutes(-2)) return No("Pick a time from now on.");
            var versions = VideoStudio.Versions(v).Where(x => x.N == v.ApprovedVersion).ToList();
            foreach (var p in platforms)
            {
                var need = p is "youtube" ? "16x9" : "9x16";
                if (!versions.Any(x => x.Shape == need) && !(p == "facebook" && versions.Count > 0))
                    return No($"The approved version has no {VideoStudio.ShapeLabel(need)} shape for {p}. Make that shape, then send it for approval again.");
            }
            v.Platforms = string.Join(",", platforms); v.ScheduledAt = at; v.Status = "scheduled"; v.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(Summary(v));
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var v = await _db.BrandVideos.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null) return NotFound(new { message = "Not found." });
            if (v.Status is "scheduled" or "posted") return No("It's scheduled or posted; take it back first.");
            if (v.Status == "rendering") return No("A version is being made right now. Wait for it to finish.");
            if (v.SourceKey != null) await _files.DeleteAsync(v.SourceKey, ct);
            foreach (var x in VideoStudio.Versions(v)) { await _files.DeleteAsync(x.Key, ct); if (x.PosterKey != null) await _files.DeleteAsync(x.PosterKey, ct); }
            try { foreach (var f in Directory.EnumerateFiles(VideoStudio.WorkDir(), $"*{v.Id:N}*")) System.IO.File.Delete(f); } catch (IOException) { }
            _db.BrandVideos.Remove(v);
            await _db.SaveChangesAsync(ct);
            return Ok(new { deleted = true });
        }

        // ───────────────────────────── Logo and music ─────────────────────────────

        public sealed class MusicItem
        {
            public string Key { get; set; } = "";
            public string Name { get; set; } = "";
            public string? Mood { get; set; }
            public string? Licence { get; set; }
        }

        private List<MusicItem> Music() =>
            _app.Get(VideoAssets.MusicKey) is { Length: > 0 } j ? JsonSerializer.Deserialize<List<MusicItem>>(j, VideoStudio.Json) ?? new() : new();

        [HttpGet("assets")]
        public IActionResult Assets() => Ok(new { logo = _app.Get(VideoAssets.LogoKey) is { Length: > 0 }, memo = _app.Get(VideoAssets.MemoKey) is { Length: > 0 }, music = Music() });

        [HttpGet("assets/memo")]
        public async Task<IActionResult> MemoFile(CancellationToken ct)
        {
            if (_app.Get(VideoAssets.MemoKey) is not { Length: > 0 } key) return NotFound(new { message = "No mascot picture yet." });
            var f = await _files.OpenAsync(key, ct);
            return f == null ? NotFound(new { message = "No mascot picture yet." }) : File(f.Value.Content, "image/png");
        }

        /// <summary>Memo, the mascot, for the weekly videos: a PNG with a clear background, standing, facing the camera.</summary>
        [HttpPost("assets/memo")]
        [RequestSizeLimit(12_000_000)]
        public async Task<IActionResult> SetMemo([FromForm] IFormFile file, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return No("Choose the mascot's picture.");
            if (file.Length > 10_000_000) return No("The picture can be up to 10 MB.");
            await using var s = file.OpenReadStream();
            var head = new byte[8];
            await s.ReadAsync(head, ct);
            if (!(head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')) return No("Upload the mascot as a PNG with a clear background (not a JPG or a WhatsApp photo).");
            s.Position = 0;
            var key = await _files.SaveAsync("brand-videos/assets", "memo.png", s, "image/png", ct);
            await _app.SetAsync(new Dictionary<string, string?> { [VideoAssets.MemoKey] = key }, Array.Empty<string>(), Me, ct);
            return Ok(new { memo = true });
        }

        [HttpGet("assets/logo")]
        public async Task<IActionResult> LogoFile(CancellationToken ct)
        {
            if (_app.Get(VideoAssets.LogoKey) is not { Length: > 0 } key) return NotFound(new { message = "No logo yet." });
            var f = await _files.OpenAsync(key, ct);
            return f == null ? NotFound(new { message = "No logo yet." }) : File(f.Value.Content, "image/png");
        }

        /// <summary>The logo shown in the top corner: a PNG with a clear background.</summary>
        [HttpPost("assets/logo")]
        [RequestSizeLimit(3_000_000)]
        public async Task<IActionResult> SetLogo([FromForm] IFormFile file, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return No("Choose the logo.");
            if (file.Length > 2_500_000) return No("Logos can be up to 2.5 MB.");
            await using var s = file.OpenReadStream();
            var head = new byte[8];
            await s.ReadAsync(head, ct);
            if (!(head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')) return No("Upload the logo as a PNG with a clear background.");
            s.Position = 0;
            var key = await _files.SaveAsync("brand-videos/assets", "logo.png", s, "image/png", ct);
            await _app.SetAsync(new Dictionary<string, string?> { [VideoAssets.LogoKey] = key }, Array.Empty<string>(), Me, ct);
            return Ok(new { logo = true });
        }

        /// <summary>A music track for under the voice. Only music the hospital is allowed to use (royalty-free or bought).</summary>
        [HttpPost("assets/music")]
        [RequestSizeLimit(25_000_000)]
        public async Task<IActionResult> AddMusic([FromForm] IFormFile file, [FromForm] string? name, [FromForm] string? mood, [FromForm] string? licence, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return No("Choose the music file.");
            if (file.Length > 24_000_000) return No("Music files can be up to 24 MB.");
            var ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            if (ext is not (".mp3" or ".m4a" or ".aac" or ".wav")) return No("Upload MP3, M4A or WAV.");
            if (Trim(licence, 200) == null) return No("Say where the music is from and that it may be used (for example: YouTube Audio Library, free to use).");
            var list = Music();
            if (list.Count >= 30) return No("Keep up to 30 tracks; remove one first.");
            await using var s = file.OpenReadStream();
            var key = await _files.SaveAsync("brand-videos/music", "track" + ext, s, ext == ".wav" ? "audio/wav" : ext == ".mp3" ? "audio/mpeg" : "audio/mp4", ct);
            list.Add(new MusicItem { Key = key, Name = Trim(name, 80) ?? Path.GetFileNameWithoutExtension(file.FileName ?? "Track"), Mood = Trim(mood, 40), Licence = Trim(licence, 200) });
            await _app.SetAsync(new Dictionary<string, string?> { [VideoAssets.MusicKey] = JsonSerializer.Serialize(list, VideoStudio.Json) }, Array.Empty<string>(), Me, ct);
            return Ok(new { music = list });
        }

        [HttpDelete("assets/music")]
        public async Task<IActionResult> RemoveMusic([FromQuery] string key, CancellationToken ct)
        {
            var list = Music();
            var m = list.FirstOrDefault(x => x.Key == key);
            if (m == null) return NotFound(new { message = "Not found." });
            list.Remove(m);
            await _app.SetAsync(new Dictionary<string, string?> { [VideoAssets.MusicKey] = JsonSerializer.Serialize(list, VideoStudio.Json) }, Array.Empty<string>(), Me, ct);
            return Ok(new { music = list });
        }
    }

    /// <summary>
    /// The rendered files and their stills, for the Brand Studio player (which seeks with range requests) and for
    /// Instagram and Facebook, which fetch a video from a public address. Not behind the CRM login; each video's address
    /// carries a random 32-character key.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("api/v1/brand/video-files")]
    public class VideoFilesController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IFileStore _files;
        public VideoFilesController(IMarketingDbContext db, IFileStore files) { _db = db; _files = files; }

        [HttpGet("{token}/{n:int}/{shape}")]
        public Task<IActionResult> Video(string token, int n, string shape, CancellationToken ct) => Serve(token, n, shape, false, ct);

        [HttpGet("{token}/{n:int}/{shape}/poster")]
        public Task<IActionResult> Poster(string token, int n, string shape, CancellationToken ct) => Serve(token, n, shape, true, ct);

        private async Task<IActionResult> Serve(string token, int n, string shape, bool poster, CancellationToken ct)
        {
            if (token.Length != 32 || !token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return NotFound();
            var v = await _db.BrandVideos.AsNoTracking().FirstOrDefaultAsync(x => x.ShareToken == token, ct);
            if (v == null) return NotFound();
            var x = VideoStudio.Versions(v).FirstOrDefault(q => q.N == n && q.Shape == shape);
            var key = poster ? x?.PosterKey : x?.Key;
            if (key == null) return NotFound();
            var path = await VideoFiles.LocalAsync(_files, key, ct);
            if (path == null) return NotFound();
            Response.Headers.CacheControl = "private, max-age=3600";
            return PhysicalFile(path, poster ? "image/jpeg" : "video/mp4", enableRangeProcessing: true);
        }
    }
}
