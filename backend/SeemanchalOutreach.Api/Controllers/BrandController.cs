using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class BrandQuestionDto
    {
        public string? Text { get; set; }
        public string? Source { get; set; }
        public string? Topic { get; set; }
        public string? Status { get; set; }
    }

    public class BrandAnswerDto
    {
        public int? Version { get; set; }
        public string? Title { get; set; }
        public string? Body { get; set; }
        public Dictionary<string, string>? Bodies { get; set; }
        public List<BrandRules.Channel>? Channels { get; set; }
    }

    public class BrandAiDto
    {
        public string? Notes { get; set; }
        public string? Language { get; set; }
    }

    public class BrandSettingsDto
    {
        public string? DoctorName { get; set; }
        public string? DoctorTitle { get; set; }
    }

    /// <summary>
    /// Brand Studio: the questions patients ask, answered once by the doctor and spread to every channel in his name.
    /// Seeing and writing follow the Social page's access. Approving or sending back an answer needs "Website: review",
    /// the same right that approves medical articles, so the doctor (or whoever the hospital names) signs off.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/brand")]
    [PageAccess(Pages.Social)]
    public class BrandController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly IPermissionService _perms;
        private readonly INotifier _notifier;
        private readonly BrandStudioService _brand;

        public BrandController(IMarketingDbContext db, IAppSettings app, IPermissionService perms, INotifier notifier, BrandStudioService brand)
        { _db = db; _app = app; _perms = perms; _notifier = notifier; _brand = brand; }

        private string Me => User.AgentIdOf();
        private IActionResult No(string message) => BadRequest(new { message });
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
        private async Task<bool> CanAsync(string page) => User.IsAdmin() || await _perms.GetLevelAsync(User, page) >= Pages.Edit;

        public const string DoctorNameKey = "brand.doctorName", DoctorTitleKey = "brand.doctorTitle";

        /// <summary>The doctor the answers are written for: Brand Studio's own setting, else the doctor in Departments &amp; doctors → Names.</summary>
        private (string Name, string Title) Doctor()
        {
            var name = _app.Get(DoctorNameKey);
            var title = _app.Get(DoctorTitleKey);
            if (string.IsNullOrWhiteSpace(name)) name = PracticeProfile.Current.DoctorName;
            if (string.IsNullOrWhiteSpace(title)) title = OrgText.IsFirst ? "MCh Urology, Consultant Urologist and Kidney Transplant Surgeon, Purnia" : PracticeProfile.Current.DoctorTitle;
            return (name?.Trim() ?? "", title?.Trim() ?? "");
        }

        private static object QuestionRow(BrandQuestion q) => new
        {
            id = q.Id, text = q.Text, language = q.Language, topic = q.Topic, sources = BrandRules.SourceList(q.Sources), times = q.Times,
            others = BrandRules.Others(q.OthersJson), status = q.Status, answerId = q.AnswerId, lastSeenAt = q.LastSeenAt, createdAt = q.CreatedAt,
        };

        private const string MissedNote = "The AI couldn't write ";

        public sealed record ChannelInfoRow(string Key, string Label, int Max, bool Ads, string How, bool? Connected, string Note);

        /// <summary>
        /// How one channel's words go out: "direct" (Social → Publish posts it), "hand" (prepared there for a person to post)
        /// or "here" (kept in Brand Studio: a YouTube script, a WhatsApp broadcast, a Google Ads text).
        /// </summary>
        private ChannelInfoRow ChannelInfo(string key)
        {
            var c = BrandRules.Channels.First(x => x.Key == key);
            if (BrandRules.KeptHere.Contains(key))
                return new(key, c.Label, c.Max, c.Ads, "here", null, key switch
                {
                    "youtube" => "A script he records; it stays here for the video.",
                    "wastatus" => "Kept here for his WhatsApp Status: copy it into WhatsApp → Updates → My status, with the post's card.",
                    "yttitle" or "ytdesc" or "yttags" => "Kept here for YouTube: paste it when uploading the video in YouTube Studio.",
                    "whatsapp" => "Kept here for a WhatsApp broadcast: copy it into WhatsApp → Broadcasts. Only people who agreed to messages get it, and Meta charges for each one.",
                    _ => "Kept here for a Google Ads search ad to his answer's page: up to 3 headlines of 30 characters and 2 descriptions of 90, once Google Ads is set up.",
                });
            var p = SocialPlatforms.Find(key);
            if (p == null) return new(key, c.Label, c.Max, c.Ads, "here", null, "Kept here.");
            if (!p.CanDirect) return new(key, c.Label, c.Max, c.Ads, "hand", null, "Posted by hand: it waits in Social → Publish. " + p.Note);
            var connected = SocialKeys.Status(_app, key).Connected;
            return new(key, c.Label, c.Max, c.Ads, "direct", connected, connected ? "Posts by itself from Social → Publish once scheduled." : "Not connected yet: it waits in Social → Publish to be posted by hand.");
        }

        private static object AnswerRow(BrandAnswer a, BrandQuestion? q) => new
        {
            id = a.Id, questionId = a.QuestionId, question = q?.Text, questionLanguage = q?.Language, topic = q?.Topic, times = q?.Times,
            others = q == null ? new List<string>() : BrandRules.Others(q.OthersJson),
            title = a.Title, body = a.Body, bodies = BrandRules.Bodies(a.BodiesJson), channels = BrandRules.ChannelList(a.ChannelsJson, fill: true),
            claims = JsonNode.Parse(string.IsNullOrWhiteSpace(a.ClaimsJson) ? "[]" : a.ClaimsJson), status = a.Status, aiDrafted = a.AiDrafted, version = a.Version,
            note = a.Note, submittedAt = a.SubmittedAt, approvedByName = a.ApprovedByName, approvedAt = a.ApprovedAt, articleId = a.ArticleId,
            pagePath = a.PagePath, hubPostId = a.HubPostId, updatedAt = a.UpdatedAt,
        };

        // ───────────────────────────── Questions ─────────────────────────────

        [HttpGet("questions")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> Questions([FromQuery] string? status, [FromQuery] string? q, [FromQuery] string? topic, CancellationToken ct)
        {
            var all = _db.BrandQuestions.AsNoTracking();
            var list = all.Where(x => x.Status != "dismissed");
            if (status == "dismissed") list = all.Where(x => x.Status == "dismissed");
            else if (!string.IsNullOrEmpty(status) && BrandRules.Statuses.Contains(status)) list = list.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(topic)) list = list.Where(x => x.Topic == topic);
            if (!string.IsNullOrWhiteSpace(q)) { var s = q.Trim().ToLowerInvariant(); list = list.Where(x => x.Norm.Contains(s) || x.Text.ToLower().Contains(s)); }
            var rows = await list.OrderByDescending(x => x.Times).ThenByDescending(x => x.LastSeenAt).Take(300).ToListAsync(ct);
            var counts = await all.GroupBy(x => x.Status).Select(g => new { g.Key, n = g.Count() }).ToListAsync(ct);
            var topics = await all.Where(x => x.Status != "dismissed").GroupBy(x => x.Topic).Select(g => new { topic = g.Key, n = g.Count() }).OrderByDescending(g => g.n).ToListAsync(ct);
            var weekAgo = DateTime.UtcNow.AddDays(-7);
            var doctor = Doctor();
            return Ok(new
            {
                items = rows.Select(QuestionRow),
                counts = counts.ToDictionary(c => c.Key, c => c.n),
                topics,
                week = new
                {
                    published = await _db.BrandAnswers.CountAsync(a => a.Status == "approved" && a.ApprovedAt >= weekAgo, ct),
                    waiting = await _db.BrandAnswers.CountAsync(a => a.Status == "waiting", ct),
                    writing = await _db.BrandAnswers.CountAsync(a => a.Status == "draft" || a.Status == "sent_back", ct),
                },
                collectedOn = _app.Get(BrandCollector.RanKey),
                doctor = new { name = doctor.Name, title = doctor.Title },
                canEdit = await CanAsync(Pages.Social), canApprove = await CanAsync(Pages.WebsiteReview), isAdmin = User.IsAdmin(),
            });
        }

        [HttpPost("questions")]
        public async Task<IActionResult> AddQuestion([FromBody] BrandQuestionDto dto, CancellationToken ct)
        {
            var text = BrandRules.Clean(dto.Text);
            if (text == null) return No("Write the question as a patient would ask it (at least a few words).");
            var source = BrandRules.Sources.Contains(dto.Source) ? dto.Source! : "person";
            var (added, _) = await _brand.AddAsync(new[] { new BrandStudioService.Found(text.EndsWith('?') || text.EndsWith('।') ? text : text + "?", source, DateTime.UtcNow, 1) }, Me, ct);
            return Ok(new { added = added > 0, message = added > 0 ? "Added." : "That question is already in the bank, so it was counted there." });
        }

        [HttpPut("questions/{id:guid}")]
        public async Task<IActionResult> UpdateQuestion(Guid id, [FromBody] BrandQuestionDto dto, CancellationToken ct)
        {
            var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (q == null) return NotFound(new { message = "That question isn't here any more." });
            if (dto.Text != null)
            {
                var text = BrandRules.Clean(dto.Text);
                if (text == null) return No("The question is too short.");
                q.Text = text; q.Norm = BrandRules.Norm(text); q.Language = BrandRules.Language(text);
            }
            if (!string.IsNullOrWhiteSpace(dto.Topic)) q.Topic = dto.Topic.Trim().Length > 60 ? dto.Topic.Trim()[..60] : dto.Topic.Trim();
            if (dto.Status is "dismissed") q.Status = "dismissed";
            else if (dto.Status is "new" && q.Status == "dismissed") q.Status = q.AnswerId == null ? "new" : "writing";
            q.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(QuestionRow(q));
        }

        /// <summary>Looks through the last 90 days of searches, messages, field notes and reviews for questions.</summary>
        [HttpPost("collect")]
        public async Task<IActionResult> Collect(CancellationToken ct)
        {
            var (added, counted) = await _brand.CollectAsync(Me, 90, ct);
            await _app.SetAsync(new Dictionary<string, string?> { [BrandCollector.RanKey] = IstClock.NowIst.ToString("yyyy-MM-dd") }, Array.Empty<string>(), Me, ct);
            return Ok(new { added, counted });
        }

        // ───────────────────────────── Answers ─────────────────────────────

        /// <summary>Opens the answer to a question, making it the first time with every channel ticked.</summary>
        [HttpPost("questions/{id:guid}/answer")]
        public async Task<IActionResult> StartAnswer(Guid id, CancellationToken ct)
        {
            var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (q == null) return NotFound(new { message = "That question isn't here any more." });
            if (q.AnswerId != null && await _db.BrandAnswers.AnyAsync(a => a.Id == q.AnswerId, ct)) return Ok(new { id = q.AnswerId });
            var a = new BrandAnswer
            {
                QuestionId = q.Id, CreatedBy = Me,
                ChannelsJson = JsonSerializer.Serialize(BrandRules.Channels.Select(c => new BrandRules.Channel { Platform = c.Key, Text = "", On = !BrandRules.OffByDefault.Contains(c.Key) }), BrandRules.Json),
            };
            _db.BrandAnswers.Add(a);
            q.AnswerId = a.Id; q.Status = "writing"; q.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = a.Id });
        }

        [HttpGet("answers/{id:guid}")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> GetAnswer(Guid id, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            var q = await _db.BrandQuestions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == a.QuestionId, ct);
            var doctor = Doctor();
            return Ok(new
            {
                answer = AnswerRow(a, q),
                flags = BrandRules.NmcFlags(a.Body + "\n" + string.Join("\n", BrandRules.ChannelList(a.ChannelsJson).Where(c => c.On).Select(c => c.Text))),
                footer = doctor.Name.Length > 0 ? BrandRules.Footer(doctor.Name, doctor.Title) : null,
                channels = BrandRules.Channels.Select(c => ChannelInfo(c.Key)),
                canEdit = await CanAsync(Pages.Social), canApprove = await CanAsync(Pages.WebsiteReview),
            });
        }

        private static string? CantEdit(BrandAnswer a) => a.Status == "approved" ? "This answer is approved and has gone to the website and Social → Publish. Change it there." : null;

        [HttpPut("answers/{id:guid}")]
        public async Task<IActionResult> SaveAnswer(Guid id, [FromBody] BrandAnswerDto dto, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (CantEdit(a) is { } no) return No(no);
            if (dto.Version != null && dto.Version != a.Version) return Conflict(new { message = "Someone changed this answer while you were editing. Copy your text, reload, and add it again." });
            var changed = false;
            void Set(string? v, int max, Func<string> get, Action<string> set)
            {
                if (v == null) return;
                var t = v.Trim();
                if (t.Length > max) t = t[..max];
                if (t != get()) { set(t); changed = true; }
            }
            Set(dto.Title, 200, () => a.Title, v => a.Title = v);
            Set(dto.Body, 12000, () => a.Body, v => a.Body = v);
            if (dto.Bodies != null)
            {
                var b = dto.Bodies.Where(kv => kv.Key is "hi" or "bn" or "ur").ToDictionary(kv => kv.Key, kv => (kv.Value ?? "").Trim().Length > 12000 ? kv.Value!.Trim()[..12000] : (kv.Value ?? "").Trim());
                var json = JsonSerializer.Serialize(b);
                if (json != a.BodiesJson) { a.BodiesJson = json; changed = true; }
            }
            if (dto.Channels != null)
            {
                var list = dto.Channels.Where(c => BrandRules.IsChannel(c.Platform)).GroupBy(c => c.Platform).Select(g => g.First())
                    .Select(c => new BrandRules.Channel { Platform = c.Platform, On = c.On, Text = (c.Text ?? "").Trim().Length > 20000 ? c.Text!.Trim()[..20000] : (c.Text ?? "").Trim() }).ToList();
                var json = JsonSerializer.Serialize(list, BrandRules.Json);
                if (json != a.ChannelsJson) { a.ChannelsJson = json; changed = true; }
            }
            if (!changed) return Ok(new { version = a.Version, status = a.Status });
            a.Version++; a.UpdatedAt = DateTime.UtcNow;
            // An approval is for the exact words read: a change while it waits sends it back to the writer.
            if (a.Status == "waiting") { a.Status = "draft"; a.Note = "Changed after it was sent for approval, so it needs sending again."; await SetQuestionAsync(a, "writing", ct); }
            await _db.SaveChangesAsync(ct);
            return Ok(new { version = a.Version, status = a.Status });
        }

        private async Task SetQuestionAsync(BrandAnswer a, string status, CancellationToken ct)
        {
            var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.Id == a.QuestionId, ct);
            if (q != null && q.Status != "dismissed") { q.Status = status; q.UpdatedAt = DateTime.UtcNow; }
        }

        /// <summary>Claude writes the first answer and a version for each ticked channel. It fills only empty parts, unless asked to redo all.</summary>
        [HttpPost("answers/{id:guid}/ai/draft")]
        public async Task<IActionResult> AiDraft(Guid id, [FromBody] BrandAiDto dto, [FromServices] ChatAiService ai, [FromQuery] bool all, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (CantEdit(a) is { } no) return No(no);
            var q = await _db.BrandQuestions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == a.QuestionId, ct);
            if (q == null) return NotFound(new { message = "The question isn't here any more." });
            var doctor = Doctor();
            var chans = BrandRules.ChannelList(a.ChannelsJson, fill: true);
            var want = chans.Where(c => c.On && (all || c.Text.Length == 0)).Select(c => c.Platform).ToList();
            BrandRules.Channel? Find(string k) => chans.FirstOrDefault(c => c.Platform == k);
            ChatAiService.BrandDraft d;
            var keep = !all && a.Body.Trim().Length >= 80 ? (a.Title, a.Body) : ((string, string)?)null;
            try { d = await ai.BrandDraftAsync(Me, q.Text, BrandRules.Others(q.OthersJson), $"{doctor.Name}, {doctor.Title}".Trim(' ', ','), want, dto.Notes, keep, ct); }
            catch (ChatAiException ex) { return StatusCode(ex.Status, new { message = ex.Message }); }
            if (all || a.Title.Length == 0) a.Title = d.Title.Length > 200 ? d.Title[..200] : d.Title;
            if (all || a.Body.Length == 0) a.Body = d.Body;
            foreach (var k in want) if (Find(k) is { } c && d.Channels.TryGetValue(k, out var t) && t.Length > 0) c.Text = t;
            a.ChannelsJson = JsonSerializer.Serialize(chans, BrandRules.Json);
            a.AiDrafted = true; a.Version++; a.UpdatedAt = DateTime.UtcNow;
            if (a.Status == "waiting") { a.Status = "draft"; await SetQuestionAsync(a, "writing", ct); }
            if (d.Missed.Count > 0)
                a.Note = MissedNote + string.Join(", ", d.Missed.Select(k => BrandRules.Channels.First(x => x.Key == k).Label)) + " this time. Press Fill empty channels to try those again.";
            else if (a.Note?.StartsWith(MissedNote, StringComparison.Ordinal) == true || a.Note?.StartsWith("Vita couldn't write ", StringComparison.Ordinal) == true) a.Note = null;
            await _db.SaveChangesAsync(ct);
            return await GetAnswer(id, ct);
        }

        [HttpPost("answers/{id:guid}/ai/translate")]
        public async Task<IActionResult> AiTranslate(Guid id, [FromBody] BrandAiDto dto, [FromServices] ChatAiService ai, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (CantEdit(a) is { } no) return No(no);
            if (dto.Language is not ("hi" or "bn" or "ur")) return No("Pick Hindi, Bengali or Urdu.");
            if (a.Body.Trim().Length < 40) return No("Write the English answer first.");
            string text;
            try { text = await ai.BrandTranslateAsync(Me, a.Body, dto.Language, ct); }
            catch (ChatAiException ex) { return StatusCode(ex.Status, new { message = ex.Message }); }
            var b = BrandRules.Bodies(a.BodiesJson);
            b[dto.Language] = text;
            a.BodiesJson = JsonSerializer.Serialize(b);
            a.Version++; a.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await GetAnswer(id, ct);
        }

        /// <summary>Sentences to confirm: the NMC word check, and the AI's list of medical claims a doctor should look at.</summary>
        [HttpPost("answers/{id:guid}/check")]
        public async Task<IActionResult> Check(Guid id, [FromServices] ChatAiService ai, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (a.Body.Trim().Length < 40) return No("Write the answer first.");
            List<ChatAiService.Claim> claims;
            try { claims = await ai.ArticleClaimsAsync(Me, a.Title + "\n\n" + a.Body, ct); }
            catch (ChatAiException ex) { return StatusCode(ex.Status, new { message = ex.Message }); }
            a.ClaimsJson = JsonSerializer.Serialize(claims.Select(c => new { text = c.Text, why = c.Why }));
            await _db.SaveChangesAsync(ct);
            return await GetAnswer(id, ct);
        }

        [HttpPost("answers/{id:guid}/submit")]
        public async Task<IActionResult> Submit(Guid id, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (CantEdit(a) is { } no) return No(no);
            if (a.Title.Trim().Length < 10) return No("Write the title for his website.");
            if (a.Body.Trim().Length < 80) return No("Write the full answer first.");
            var chans = BrandRules.ChannelList(a.ChannelsJson, fill: true);
            var empty = chans.Where(c => c.On && c.Text.Trim().Length == 0).Select(c => BrandRules.Channels.First(x => x.Key == c.Platform).Label).ToList();
            if (empty.Count > 0) return No($"Write the version for {string.Join(", ", empty)}, or untick it.");
            var tooLong = chans.Where(c => c.On && c.Text.Length > BrandRules.Channels.First(x => x.Key == c.Platform).Max).Select(c => BrandRules.Channels.First(x => x.Key == c.Platform).Label).ToList();
            if (tooLong.Count > 0) return No($"Too long for {string.Join(", ", tooLong)}. Shorten it.");
            a.Status = "waiting"; a.SubmittedBy = Me; a.SubmittedAt = DateTime.UtcNow; a.Note = null; a.UpdatedAt = DateTime.UtcNow;
            await SetQuestionAsync(a, "waiting", ct);
            await _db.SaveChangesAsync(ct);
            var name = await MyNameAsync(ct);
            _notifier.Notify(new NotifyJob { ToOffice = true, Except = Me, Kind = "brand", Title = "Brand Studio: answer to approve", Body = $"{name} sent \"{a.Title}\" for approval.", Link = "brand:" + a.Id, RefId = a.Id.ToString() });
            return Ok(new { status = a.Status });
        }

        [HttpGet("approvals")]
        [PageAccess(Pages.Social, Pages.WebsiteReview)]
        public async Task<IActionResult> Approvals(CancellationToken ct)
        {
            var waiting = await _db.BrandAnswers.AsNoTracking().Where(a => a.Status == "waiting").OrderBy(a => a.SubmittedAt).Take(50).ToListAsync(ct);
            var qids = waiting.Select(a => a.QuestionId).ToList();
            var qs = await _db.BrandQuestions.AsNoTracking().Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
            return Ok(new
            {
                items = waiting.Select(a => new
                {
                    answer = AnswerRow(a, qs.GetValueOrDefault(a.QuestionId)),
                    flags = BrandRules.NmcFlags(a.Body + "\n" + string.Join("\n", BrandRules.ChannelList(a.ChannelsJson).Where(c => c.On).Select(c => c.Text))),
                }),
                canApprove = await CanAsync(Pages.WebsiteReview),
            });
        }

        /// <summary>
        /// The doctor approves the exact words he read. That makes his website article (approved by him, ready for the
        /// publisher in Website → Publish), a tracked link for its page, and a Social → Publish draft with each channel's
        /// version, ready to schedule. Nothing is posted by this step.
        /// </summary>
        [HttpPost("answers/{id:guid}/approve")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> Approve(Guid id, [FromQuery] int? version, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (a.Status != "waiting") return No(a.Status == "approved" ? "This is already approved." : "This answer isn't waiting for approval.");
            if (version != null && version != a.Version) return Conflict(new { message = "The answer changed while you were reading it. Read it again before approving." });
            var name = (await MyNameAsync(ct)).Trim();
            if (name.Length == 0 || name == Me) return No("Your account has no name. Your name is shown as the reviewer, so add it in Users & roles first.");
            var q = await _db.BrandQuestions.FirstOrDefaultAsync(x => x.Id == a.QuestionId, ct);
            var doctor = Doctor();
            var now = DateTime.UtcNow;

            // 1. The website article, approved by the person who approved this answer.
            var cfg = SiteConfig.Load(_app);
            var dept = cfg.Departments.Contains("urology") ? "urology" : cfg.Departments.FirstOrDefault() ?? "urology";
            var data = new JsonObject
            {
                ["title"] = a.Title.Trim(), ["excerpt"] = BrandRules.Excerpt(a.Body), ["departmentId"] = dept,
                ["author"] = doctor.Name.Length > 0 ? doctor.Name : name, ["sections"] = BrandRules.Sections(q?.Text ?? a.Title, a.Body),
                ["references"] = new JsonArray(), ["language"] = "en",
            };
            var d = SiteRules.Clean("article", data);
            var slug = SiteRules.Slug(a.Title);
            if (!SiteRules.SlugOk(slug)) slug = "answer-" + a.Id.ToString("N")[..8];
            var taken = await _db.SiteContents.AsNoTracking().Where(c => c.Type == "article").Select(c => c.Key).ToListAsync(ct);
            if (taken.Contains(slug)) { var n = 2; while (taken.Contains($"{slug}-{n}")) n++; slug = $"{slug}-{n}"; }
            d["slug"] = slug;
            var problems = SiteRules.Problems("article", d, cfg.Departments);
            var article = new SiteContent
            {
                Type = "article", Key = slug, Title = SiteRules.TitleOf("article", d), Data = d.ToJsonString(), AiDrafted = a.AiDrafted,
                CreatedBy = Me, CreatedByName = name, UpdatedByName = name,
                SubmittedBy = a.SubmittedBy, SubmittedByName = name, SubmittedAt = a.SubmittedAt,
            };
            if (problems.Count == 0)
            {
                article.Status = "approved"; article.ReviewedBy = Me; article.ReviewedByName = name; article.ReviewedAt = now; article.ReviewedOn = AttendanceService.TodayIst;
            }
            else article.Note = "From Brand Studio. Before it can be published: " + string.Join(" ", problems);
            _db.SiteContents.Add(article);
            _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = article.Id, Version = 1, Action = "created", Data = article.Data, Note = "Made from an answer approved in Brand Studio", By = Me, ByName = name });
            if (problems.Count == 0) _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = article.Id, Version = 1, Action = "approved", Data = article.Data, By = Me, ByName = name });
            var path = SitePublisher.BlogPath(slug);

            // 2. A tracked link for the page, so website enquiries from it count for this answer.
            var codes = (await _db.TrackedLinks.AsNoTracking().Select(l => l.Code).ToListAsync(ct)).ToHashSet();
            _db.TrackedLinks.Add(new TrackedLink
            {
                Code = Attribution.ContentCode("page", q?.Topic, a.Title, codes.Contains), Name = "Website: " + (a.Title.Length > 60 ? a.Title[..60] + "…" : a.Title),
                Channel = "website", Kind = "page", PagePath = path, CreatedBy = Me, OwnerId = a.CreatedBy, Note = "Made by Brand Studio.",
            });

            // 3. A Social → Publish draft with every ticked channel's own words (YouTube, WhatsApp broadcast and Google Ads stay here).
            var footer = doctor.Name.Length > 0 ? "\n\n" + BrandRules.Footer(doctor.Name, doctor.Title) : "";
            var chans = BrandRules.ChannelList(a.ChannelsJson).Where(c => c.On && !BrandRules.KeptHere.Contains(c.Platform) && SocialPlatforms.Find(c.Platform) != null).ToList();
            if (chans.Count > 0)
            {
                var post = new SocialHubPost
                {
                    Body = chans.First().Text, Topic = q?.Topic, LinkTo = "website", PagePath = path, Status = "draft", CreatedBy = a.SubmittedBy ?? Me, CreatedAt = now, UpdatedAt = now,
                };
                _db.SocialHubPosts.Add(post);
                foreach (var c in chans)
                {
                    var p = SocialPlatforms.Find(c.Platform)!;
                    var text = c.Platform == "gbp" ? c.Text : c.Text + footer;
                    if (text.Length > p.MaxChars) text = c.Text;
                    _db.SocialHubTargets.Add(new SocialHubTarget
                    {
                        PostId = post.Id, Platform = p.Key, Mode = p.CanDirect && SocialKeys.Status(_app, p.Key).Connected ? "direct" : "assisted",
                        Text = text, Title = p.HasTitle ? a.Title : null, Status = "draft", UpdatedAt = now,
                    });
                }
                a.HubPostId = post.Id;
            }

            a.Status = "approved"; a.ApprovedBy = Me; a.ApprovedByName = name; a.ApprovedAt = now; a.ArticleId = article.Id; a.PagePath = path; a.Note = null; a.UpdatedAt = now;
            if (q != null) { q.Status = "published"; q.UpdatedAt = now; }
            await _db.SaveChangesAsync(ct);
            var to = new List<string>();
            if (a.SubmittedBy != null) to.Add(a.SubmittedBy);
            if (to.Count > 0) _notifier.Notify(new NotifyJob { To = to, Except = Me, Kind = "brand", Title = "Brand Studio: approved", Body = $"{name} approved \"{a.Title}\". The article is ready to publish and the posts are in Social → Publish.", Link = "brand:" + a.Id, RefId = a.Id.ToString() });
            return Ok(new { status = a.Status, articleId = article.Id, articleReady = problems.Count == 0, articleProblems = problems, hubPostId = a.HubPostId });
        }

        [HttpPost("answers/{id:guid}/send-back")]
        [PageAccess(Pages.WebsiteReview)]
        public async Task<IActionResult> SendBack(Guid id, [FromBody] SiteNoteDto dto, CancellationToken ct)
        {
            var a = await _db.BrandAnswers.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound(new { message = "That answer isn't here any more." });
            if (a.Status != "waiting") return No("This answer isn't waiting for approval.");
            var note = (dto.Note ?? "").Trim();
            if (note.Length == 0) return No("Write what to change, so the writer knows.");
            if (note.Length > 1000) note = note[..1000];
            var name = await MyNameAsync(ct);
            a.Status = "sent_back"; a.Note = $"{name}: {note}"; a.UpdatedAt = DateTime.UtcNow;
            await SetQuestionAsync(a, "writing", ct);
            await _db.SaveChangesAsync(ct);
            if (a.SubmittedBy != null) _notifier.Notify(new NotifyJob { To = new() { a.SubmittedBy }, Except = Me, Kind = "brand", Title = "Brand Studio: changes asked for", Body = $"\"{a.Title}\": {note}", Link = "brand:" + a.Id, RefId = a.Id.ToString() });
            return Ok(new { status = a.Status });
        }

        // ───────────────────────────── Channels ─────────────────────────────

        /// <summary>Which channels are connected, and what approved answers brought in on each over the last <paramref name="days"/> days.</summary>
        [HttpGet("channels")]
        public async Task<IActionResult> Channels([FromQuery] int days = 30, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 7, 365);
            var results = await _brand.ResultsAsync(DateTime.UtcNow.AddDays(-days), ct);
            var connections = BrandRules.Channels.Select(c =>
            {
                var (connected, account, expiresAt) = SocialKeys.Status(_app, c.Key);
                var info = ChannelInfo(c.Key);
                return new { key = c.Key, label = c.Label, ads = c.Ads, how = info.How, direct = info.How == "direct", connected = info.How == "direct" && connected, account = info.How == "direct" ? account : null, expiresAt, expiresSoon = connected && expiresAt != null && expiresAt < DateTime.UtcNow.AddDays(7), note = info.Note };
            });
            // Leads from the hospital's Facebook and Instagram ads in the same period (all ads, not only answers' posts).
            var since = DateTime.UtcNow.AddDays(-days);
            var adLeads = await _db.Leads.AsNoTracking().Where(l => l.Source == "ad" && l.CreatedAt >= since).Select(l => l.Status).ToListAsync(ct);
            var ads = new { leads = adLeads.Count, booked = adLeads.Count(st => st == "arrived" || st == "admitted") };
            var li = SocialKeys.Get(_app, "linkedin", "postAs") ?? "page";
            return Ok(new { days, results, connections, ads, linkedinPostAs = li, isAdmin = User.IsAdmin() });
        }

        [HttpPut("settings")]
        [Authorize(Roles = "Admin,admin")]
        public async Task<IActionResult> Settings([FromBody] BrandSettingsDto dto, CancellationToken ct)
        {
            var name = (dto.DoctorName ?? "").Trim();
            var title = (dto.DoctorTitle ?? "").Trim();
            if (name.Length is < 3 or > 120) return No("Write the doctor's name as it should appear on posts.");
            if (title.Length > 200) return No("Keep the title under 200 characters.");
            await _app.SetAsync(new Dictionary<string, string?> { [DoctorNameKey] = name, [DoctorTitleKey] = title }, Array.Empty<string>(), Me, ct);
            return Ok(new { name, title });
        }
    }
}
