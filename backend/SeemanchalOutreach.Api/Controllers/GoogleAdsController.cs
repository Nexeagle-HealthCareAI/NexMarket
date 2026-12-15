using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class GAdsStatusDto { public bool On { get; set; } }
    public class GAdsBudgetDto { public decimal Daily { get; set; } public bool Confirm { get; set; } }
    public class GAdsTermDto { public string? Text { get; set; } }
    public class GAdsDraftDto
    {
        public string? Name { get; set; }
        public string? Goal { get; set; }
        public List<GoogleAdsService.Place>? Places { get; set; }
        public List<string>? Languages { get; set; }
        public bool? PresenceOnly { get; set; }
        public List<GoogleAdsService.Keyword>? Keywords { get; set; }
        public string? Negatives { get; set; }
        public List<string>? Headlines { get; set; }
        public List<string>? Descriptions { get; set; }
        public string? PagePath { get; set; }
        public bool? CallButton { get; set; }
        public string? Phone { get; set; }
        public int? DailyBudget { get; set; }
        public int? MaxCpc { get; set; }
        /// <summary>True clears the most-per-click (NexMarket then uses ₹30).</summary>
        public bool? NoMaxCpc { get; set; }
        public DateOnly? StartOn { get; set; }
        public DateOnly? EndOn { get; set; }
    }
    public class GAdsApproveDto
    {
        /// <summary>on_approval: runs from its start date once Google approves the ad. paused: sent paused.</summary>
        public string? Start { get; set; }
        /// <summary>The approver ticked that they understand the most it can spend.</summary>
        public bool Confirm { get; set; }
    }
    public class GAdsSendBackDto { public string? Note { get; set; } }

    /// <summary>
    /// Google → Google Ads: the hospital's campaigns run from the CRM. Reading needs view access to Facebook &amp; Instagram (the
    /// marketing pages); switching, budgets, blocking searches and drafts need Edit. Approving a new campaign (which sends it to
    /// Google) needs the website reviewer's right, the same person who approves medical content: Dr Noori.
    /// </summary>
    [ApiController]
    [Route("api/v1/google/ads")]
    [Authorize]
    [PageAccess(Pages.Social)]
    public class GoogleAdsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IPermissionService _perms;
        private readonly INotifier _notifier;
        private readonly GoogleAdsService _ads;

        public GoogleAdsController(IMarketingDbContext db, IAppSettings settings, IConfiguration config, IPermissionService perms, INotifier notifier, GoogleAdsService ads)
        {
            _db = db; _settings = settings; _config = config; _perms = perms; _notifier = notifier; _ads = ads;
        }

        private string Me => User.AgentIdOf();
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
        private async Task<bool> CanAsync(string page) => User.IsAdmin() || await _perms.GetLevelAsync(User, page) >= Pages.Edit;
        private Task<bool> CanEditAsync() => CanAsync(Pages.Social);
        private Task<bool> CanApproveAsync() => CanAsync(Pages.WebsiteReview);
        private IActionResult NoEdit() => StatusCode(403, new { message = "You can look but not change Google Ads (needs Edit on Facebook & Instagram)." });

        /// <summary>The public address Google's lead-form webhook posts to.</summary>
        private string WebhookUrl()
        {
            var api = (_config["Google:PublicApiUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');
            return api + "/api/v1/public/google-lead";
        }

        private static (DateOnly From, DateOnly To, string? Error) Range(string? from, string? to)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var f = DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) ? a : today.AddDays(-29);
            var t = DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? b : today;
            if (t > today) t = today;
            if (f > t) return (f, t, "The start date is after the end date.");
            if (t.DayNumber - f.DayNumber > 366) return (f, t, "Pick up to a year.");
            return (f, t, null);
        }

        // ───────────────────────────── What the screens need ─────────────────────────────

        [HttpGet("meta")]
        public async Task<IActionResult> Meta(CancellationToken ct)
        {
            var since = DateOnly.FromDateTime(IstClock.NowIst).AddDays(-90);
            var metrics = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => ((m.Source == "ga4" && m.Dimension.StartsWith("landing:") && m.Metric == "sessions") || (m.Source == "gsc" && m.Dimension.StartsWith("page:") && m.Metric == "clicks")) && m.Date >= since)
                .GroupBy(m => m.Dimension).Select(g => new { g.Key, v = g.Sum(x => x.Value) }).ToListAsync(ct);
            var pages = metrics.Select(m => new { path = Attribution.PathOf(m.Key.StartsWith("landing:") ? m.Key[8..] : m.Key[5..]), m.v })
                .Where(p => p.path != null && p.path.StartsWith('/') && !p.path.Contains('?'))
                .GroupBy(p => p.path!).Select(g => new { path = g.Key, visits = g.Sum(x => x.v) })
                .OrderByDescending(p => p.visits).Take(80).ToList();
            var wa = LeadInbox.DisplayPhone(LeadInbox.Wa(_settings, _config));
            var key = _ads.LeadKey();
            return Ok(new
            {
                ready = _ads.NotReady() == null, problem = _ads.NotReady(), currency = _ads.Currency, account = _ads.Cfg.AdsName,
                canEdit = await CanEditAsync(), canApprove = await CanApproveAsync(), isAdmin = User.IsAdmin(),
                places = AdPlaces.All.Select(p => new { name = p.Name, lat = p.Lat, lng = p.Lng }),
                languages = GoogleAdsService.LanguageIds.Select(l => new { code = l.Key, label = l.Value.Label }),
                pages, siteUrl = SiteConfig.Load(_settings).SiteUrl, phone = wa != null ? "+" + wa : null,
                webhookUrl = WebhookUrl(), hasLeadKey = key != null,
                leadKey = User.IsAdmin() ? key : null,
            });
        }

        /// <summary>Keywords to pick for a campaign, from Keywords / Keyword Planner: the most searched first, those wanting treatment before those only reading.</summary>
        [HttpGet("keyword-ideas")]
        public async Task<IActionResult> KeywordIdeas([FromQuery] string? q, CancellationToken ct)
        {
            var query = _db.KwKeywords.AsNoTracking().Where(k => k.Volume != null && k.Volume > 0);
            var term = (q ?? "").Trim().ToLowerInvariant();
            if (term.Length >= 2) query = query.Where(k => k.Text.ToLower().Contains(term));
            var rows = await query.OrderByDescending(k => k.Intent != "learn").ThenByDescending(k => k.Volume).Take(60)
                .Select(k => new { text = k.Text, searches = k.Volume, k.Intent, k.Lang, k.BidLowMicros, k.BidHighMicros }).ToListAsync(ct);
            return Ok(rows.Select(k => new
            {
                k.text, k.searches, k.Intent, k.Lang,
                low = k.BidLowMicros != null ? Math.Round(k.BidLowMicros.Value / 1_000_000m, 0) : (decimal?)null,
                high = k.BidHighMicros != null ? Math.Round(k.BidHighMicros.Value / 1_000_000m, 0) : (decimal?)null,
            }));
        }

        // ───────────────────────────── Campaigns ─────────────────────────────

        [HttpGet("campaigns")]
        public async Task<IActionResult> Campaigns([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
        {
            var (f, t, bad) = Range(from, to);
            if (bad != null) return BadRequest(new { message = bad });
            var (rows, error) = await _ads.CampaignsAsync(f, t, ct);
            var drafts = await _db.GoogleAdDrafts.AsNoTracking().Where(d => d.Status != "published").OrderByDescending(d => d.UpdatedAt).Take(30).ToListAsync(ct);
            var spend = rows.Sum(r => r.Spend);
            var leads = rows.Sum(r => r.Leads);
            var came = rows.Sum(r => r.Came);
            var on = rows.Where(r => r.State == "on").ToList();
            return Ok(new
            {
                from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), currency = _ads.Currency, account = _ads.Cfg.AdsName, error,
                rows,
                totals = new
                {
                    spend, leads, came, admitted = rows.Sum(r => r.Admitted), calls = rows.Sum(r => r.Calls), clicks = rows.Sum(r => r.Clicks),
                    byWhatsApp = rows.Sum(r => r.ByWhatsApp), byForm = rows.Sum(r => r.ByForm), byLeadForm = rows.Sum(r => r.ByLeadForm),
                    running = on.Count, dailyRunning = on.Sum(r => r.DailyBudget ?? 0),
                    costPerLead = leads > 0 && spend > 0 ? Math.Round(spend / leads, 0) : (decimal?)null,
                    costPerPatient = came > 0 && spend > 0 ? Math.Round(spend / came, 0) : (decimal?)null,
                },
                drafts = drafts.Select(d => new
                {
                    d.Id, d.Name, d.Goal, d.Status, d.Error, d.ReviewNote, d.DailyBudget, d.StartOn, d.EndOn, d.UpdatedAt, d.SubmittedAt,
                    maxSpend = d.EndOn != null && d.EndOn >= d.StartOn ? (d.EndOn.Value.DayNumber - d.StartOn.DayNumber + 1) * d.DailyBudget : (int?)null,
                }),
            });
        }

        [HttpGet("campaigns/{id}")]
        public async Task<IActionResult> Campaign(string id, [FromQuery] int days = 14, CancellationToken ct = default)
        {
            if (!GoogleAdsService.IsId(id)) return NotFound();
            if (_ads.NotReady() is { } nr) return BadRequest(new { message = nr });
            var r = await _ads.CampaignAsync(id, Math.Clamp(days, 7, 90), ct);
            return r == null ? NotFound(new { message = "Google didn't find that campaign in the connected Ads account." }) : Ok(r);
        }

        [HttpPost("campaigns/{id}/status")]
        public async Task<IActionResult> Status(string id, [FromBody] GAdsStatusDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var err = await _ads.SetStatusAsync(id, dto.On, Me, await MyNameAsync(ct), ct);
            return err == null ? Ok(new { ok = true, status = dto.On ? "ENABLED" : "PAUSED" }) : BadRequest(new { message = err });
        }

        /// <summary>A raise of more than half answers 409 with needsConfirm, so a slip of the keyboard can't multiply spend.</summary>
        [HttpPut("campaigns/{id}/budget")]
        public async Task<IActionResult> Budget(string id, [FromBody] GAdsBudgetDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var daily = Math.Round(dto.Daily, 0);
            var (err, old, needs, _) = await _ads.SetBudgetAsync(id, daily, dto.Confirm, Me, await MyNameAsync(ct), ct);
            if (needs) return Conflict(new { needsConfirm = true, message = err });
            return err == null ? Ok(new { ok = true, daily, old }) : BadRequest(new { message = err });
        }

        [HttpPost("campaigns/{id}/block")]
        public async Task<IActionResult> Block(string id, [FromBody] GAdsTermDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var err = await _ads.BlockAsync(id, dto.Text ?? "", Me, await MyNameAsync(ct), ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }

        [HttpPost("campaigns/{id}/keyword")]
        public async Task<IActionResult> Keyword(string id, [FromBody] GAdsTermDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var err = await _ads.AddKeywordAsync(id, dto.Text ?? "", Me, await MyNameAsync(ct), ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }

        // ───────────────────────────── New Search campaigns ─────────────────────────────

        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        private object View(GoogleAdDraft d, GAdsCheck? check = null) => new
        {
            d.Id, d.Name, d.Goal, places = GoogleAdsService.Places(d), languages = d.Languages.Split(',', StringSplitOptions.RemoveEmptyEntries),
            d.PresenceOnly, keywords = GoogleAdsService.Keywords(d), d.Negatives, headlines = GoogleAdsService.Lines(d.HeadlinesJson), descriptions = GoogleAdsService.Lines(d.DescriptionsJson),
            d.PagePath, d.CallButton, d.Phone, d.DailyBudget, d.MaxCpc, d.StartOn, d.EndOn, d.Status, d.ReviewNote, d.SubmittedBy, d.SubmittedAt,
            d.ApprovedBy, d.ApprovedByName, d.ApprovedAt, d.StartMode, d.CampaignId, d.Error, d.CreatedBy, d.CreatedAt, d.UpdatedAt, d.PublishedAt,
            siteUrl = SiteConfig.Load(_settings).SiteUrl,
            check = check == null ? null : new { check.Problems, check.Warnings, check.Passed, check.MaxSpend, check.Days },
        };

        private static string? Clean(string? s, int max) { var t = Regex.Replace((s ?? "").Trim(), @"[\u0000-\u001f]", " "); return t.Length == 0 ? null : t.Length > max ? t[..max] : t; }

        private static string? Apply(GoogleAdDraft d, GAdsDraftDto x)
        {
            if (x.Name != null) d.Name = Clean(x.Name, 120) ?? d.Name;
            if (x.Goal != null)
            {
                if (x.Goal is not ("whatsapp" or "form" or "calls")) return "Pick what people should do.";
                d.Goal = x.Goal;
            }
            if (x.Places != null)
            {
                if (x.Places.Count > 20) return "Up to 20 places.";
                foreach (var p in x.Places)
                {
                    if (p.Lat is < -90 or > 90 || p.Lng is < -180 or > 180) return "A place is off the map.";
                    p.Km = Math.Clamp(p.Km, 1, 80);
                    p.Name = Clean(p.Name, 60) ?? "Place";
                }
                d.PlacesJson = JsonSerializer.Serialize(x.Places, Web);
            }
            if (x.Languages != null) d.Languages = string.Join(",", x.Languages.Where(GoogleAdsService.LanguageIds.ContainsKey).Distinct());
            if (x.PresenceOnly != null) d.PresenceOnly = x.PresenceOnly.Value;
            if (x.Keywords != null)
            {
                var list = x.Keywords.Select(k => new GoogleAdsService.Keyword { Text = GoogleAdsService.CleanTerm(k.Text) ?? "", Searches = k.Searches, Low = k.Low, High = k.High })
                    .Where(k => k.Text.Length > 0).GroupBy(k => k.Text).Select(g => g.First()).Take(80).ToList();
                d.KeywordsJson = JsonSerializer.Serialize(list, Web);
            }
            if (x.Negatives != null) d.Negatives = string.Join(", ", x.Negatives.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(GoogleAdsService.CleanTerm).Where(t => t != null).Distinct().Take(100));
            if (x.Headlines != null) d.HeadlinesJson = JsonSerializer.Serialize(x.Headlines.Take(20).Select(h => Clean(h, 60) ?? "").ToList(), Web);
            if (x.Descriptions != null) d.DescriptionsJson = JsonSerializer.Serialize(x.Descriptions.Take(6).Select(h => Clean(h, 140) ?? "").ToList(), Web);
            if (x.PagePath != null) { var p = Attribution.PathOf(x.PagePath); d.PagePath = p is null or "" ? null : p; }
            if (x.CallButton != null) d.CallButton = x.CallButton.Value;
            if (x.Phone != null)
            {
                var digits = Regex.Replace(x.Phone, @"[^\d+]", "");
                if (digits.Length == 10) digits = "+91" + digits;
                else if (digits.StartsWith("0") && digits.Length == 11) digits = "+91" + digits[1..];
                else if (!digits.StartsWith("+") && digits.Length == 12 && digits.StartsWith("91")) digits = "+" + digits;
                d.Phone = digits.Length == 0 ? null : digits;
            }
            if (x.DailyBudget != null) d.DailyBudget = Math.Clamp(x.DailyBudget.Value, 0, 1_000_000);
            if (x.NoMaxCpc == true) d.MaxCpc = null;
            else if (x.MaxCpc != null) d.MaxCpc = Math.Clamp(x.MaxCpc.Value, 0, 10_000);
            if (x.StartOn != null) d.StartOn = x.StartOn.Value;
            if (x.EndOn != null) d.EndOn = x.EndOn;
            d.UpdatedAt = DateTime.UtcNow;
            return null;
        }

        /// <summary>A new draft: tomorrow for two weeks, Purnia 25 km, Hindi and English, the hospital's WhatsApp number for calls.</summary>
        [HttpPost("drafts")]
        public async Task<IActionResult> NewDraft([FromBody] GAdsDraftDto? dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var tomorrow = DateOnly.FromDateTime(IstClock.NowIst).AddDays(1);
            var purnia = AdPlaces.All[0];
            var wa = LeadInbox.DisplayPhone(LeadInbox.Wa(_settings, _config));
            var d = new GoogleAdDraft
            {
                Name = "Search · " + IstClock.NowIst.ToString("d MMM", CultureInfo.InvariantCulture), CreatedBy = Me, StartOn = tomorrow, EndOn = tomorrow.AddDays(13),
                PlacesJson = JsonSerializer.Serialize(new[] { new GoogleAdsService.Place { Name = purnia.Name, Lat = purnia.Lat, Lng = purnia.Lng, Km = 25 } }, Web),
                Phone = wa != null ? "+" + wa : null, Negatives = "job, vacancy, salary, free, home remedy, course, mbbs", MaxCpc = 30,
            };
            if (dto != null && Apply(d, dto) is { } err) return BadRequest(new { message = err });
            _db.GoogleAdDrafts.Add(d);
            await _db.SaveChangesAsync(ct);
            return Ok(View(d));
        }

        [HttpGet("drafts/{id:guid}")]
        public async Task<IActionResult> Draft(Guid id, CancellationToken ct)
        {
            var d = await _db.GoogleAdDrafts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return d == null ? NotFound() : Ok(View(d, _ads.Check(d)));
        }

        /// <summary>Saves a draft. Editing one that is with the approver brings it back to a draft (they review the final text).</summary>
        [HttpPut("drafts/{id:guid}")]
        public async Task<IActionResult> SaveDraft(Guid id, [FromBody] GAdsDraftDto dto, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var d = await _db.GoogleAdDrafts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (d.Status == "published") return BadRequest(new { message = "This campaign is on Google already: change it from the campaign list." });
            if (Apply(d, dto) is { } err) return BadRequest(new { message = err });
            if (d.Status is "review" or "failed") d.Status = "draft";
            await _db.SaveChangesAsync(ct);
            return Ok(View(d, _ads.Check(d)));
        }

        [HttpDelete("drafts/{id:guid}")]
        public async Task<IActionResult> DeleteDraft(Guid id, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var d = await _db.GoogleAdDrafts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (d.Status == "published") return BadRequest(new { message = "It's on Google already: pause it from the campaign list." });
            _db.GoogleAdDrafts.Remove(d);
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>Asks Google to check the whole campaign without making it (validate only).</summary>
        [HttpPost("drafts/{id:guid}/google-check")]
        public async Task<IActionResult> GoogleCheck(Guid id, CancellationToken ct)
        {
            var d = await _db.GoogleAdDrafts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            var check = _ads.Check(d);
            if (check.Problems.Count > 0) return BadRequest(new { message = "Fix the problems first: " + check.Problems[0] });
            var (_, err) = await _ads.PublishAsync(d, true, true, WebhookUrl(), ct);
            return Ok(new { ok = err == null, message = err ?? "Google checked the campaign and would accept it." });
        }

        [HttpPost("drafts/{id:guid}/submit")]
        public async Task<IActionResult> Submit(Guid id, CancellationToken ct)
        {
            if (!await CanEditAsync()) return NoEdit();
            var d = await _db.GoogleAdDrafts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (d.Status is "published") return BadRequest(new { message = "It's on Google already." });
            var check = _ads.Check(d);
            if (check.Problems.Count > 0) return BadRequest(new { message = check.Problems[0], problems = check.Problems });
            var now = DateTime.UtcNow;
            d.Status = "review"; d.SubmittedBy = Me; d.SubmittedAt = now; d.ReviewNote = null; d.Error = null; d.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            var who = await MyNameAsync(ct);
            var approvers = await ApproversAsync(ct);
            if (approvers.Count > 0)
                _notifier.Notify(new NotifyJob
                {
                    To = approvers, Except = Me, Kind = "google_ads", Title = "Google ad to approve",
                    Body = $"{who} sent \"{d.Name}\": {GoogleAdsService.Money(d.DailyBudget)} a day, at most {GoogleAdsService.Money(check.MaxSpend)}.",
                    Link = "gads:" + d.Id, RefId = d.Id.ToString(),
                });
            return Ok(View(d, check));
        }

        private async Task<List<string>> ApproversAsync(CancellationToken ct)
        {
            var people = await _db.Agents.AsNoTracking().Where(a => a.IsActive).Select(a => new { a.AgentId, a.Role }).ToListAsync(ct);
            var list = new List<string>();
            var cache = new Dictionary<string, bool>();
            foreach (var p in people)
            {
                var role = RoleChecks.CanonicalDashboardRole(p.Role);
                if (role == null) continue;
                if (!cache.TryGetValue(role, out var ok))
                {
                    var levels = await _perms.GetLevelsAsync(role);
                    ok = levels.TryGetValue(Pages.WebsiteReview, out var r) && r >= Pages.Edit;
                    cache[role] = ok;
                }
                if (ok) list.Add(p.AgentId);
            }
            return list;
        }

        [HttpPost("drafts/{id:guid}/send-back")]
        public async Task<IActionResult> SendBack(Guid id, [FromBody] GAdsSendBackDto dto, CancellationToken ct)
        {
            if (!await CanApproveAsync()) return StatusCode(403, new { message = "Only the doctor or another approver can send it back." });
            var d = await _db.GoogleAdDrafts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (d.Status != "review") return BadRequest(new { message = "It isn't waiting for approval." });
            var note = Clean(dto.Note, 1000);
            if (note == null) return BadRequest(new { message = "Say what should change." });
            d.Status = "changes"; d.ReviewNote = note; d.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (d.SubmittedBy != null)
                _notifier.Notify(new NotifyJob { To = new List<string> { d.SubmittedBy }, Except = Me, Kind = "google_ads", Title = "Google ad sent back", Body = $"\"{d.Name}\": {note}", Link = "gads:" + d.Id, RefId = d.Id.ToString() });
            return Ok(View(d, _ads.Check(d)));
        }

        /// <summary>
        /// The approver approves: the draft is checked again and sent to Google as one change. "on_approval" makes it run from its
        /// start date once Google approves the ad; "paused" sends it paused. Confirm is the "I understand it can spend up to…" tick.
        /// </summary>
        [HttpPost("drafts/{id:guid}/approve")]
        public async Task<IActionResult> Approve(Guid id, [FromBody] GAdsApproveDto dto, CancellationToken ct)
        {
            if (!await CanApproveAsync()) return StatusCode(403, new { message = "Only the doctor or another approver can approve a Google ad." });
            var d = await _db.GoogleAdDrafts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (d.Status is not ("review" or "failed")) return BadRequest(new { message = d.Status == "published" ? "It's on Google already." : "It hasn't been sent for approval." });
            var check = _ads.Check(d);
            if (check.Problems.Count > 0) return BadRequest(new { message = check.Problems[0], problems = check.Problems });
            if (!dto.Confirm) return BadRequest(new { message = $"Tick that you understand it can spend up to {GoogleAdsService.Money(check.MaxSpend)}." });
            var paused = dto.Start == "paused";
            var name = await MyNameAsync(ct);
            var now = DateTime.UtcNow;
            d.ApprovedBy = Me; d.ApprovedByName = name; d.ApprovedAt = now; d.StartMode = paused ? "paused" : "on_approval";
            var (campaignId, err) = await _ads.PublishAsync(d, paused, false, WebhookUrl(), ct);
            if (err != null)
            {
                d.Status = "failed"; d.Error = err; d.UpdatedAt = now;
                await _db.SaveChangesAsync(ct);
                return BadRequest(new { message = "Approved, but Google refused it: " + err, draft = View(d, check) });
            }
            d.Status = "published"; d.CampaignId = campaignId; d.PublishedAt = now; d.Error = null; d.UpdatedAt = now;
            _db.GoogleAdChanges.Add(new GoogleAdChange
            {
                CampaignId = campaignId!, CampaignName = d.Name, Kind = "publish", By = Me, ByName = name, At = now,
                Text = $"Approved and sent to Google {(paused ? "paused" : "to run from " + d.StartOn.ToString("d MMM", CultureInfo.InvariantCulture))}: {GoogleAdsService.Money(d.DailyBudget)} a day, at most {GoogleAdsService.Money(check.MaxSpend)}",
            });
            await _db.SaveChangesAsync(ct);
            if (d.SubmittedBy != null)
                _notifier.Notify(new NotifyJob { To = new List<string> { d.SubmittedBy }, Except = Me, Kind = "google_ads", Title = "Google ad approved", Body = $"{name} approved \"{d.Name}\". Google reviews the ad, usually within a working day.", Link = "gads:" + d.Id, RefId = d.Id.ToString() });
            return Ok(View(d, check));
        }

        // ───────────────────────────── How leads arrive ─────────────────────────────

        [HttpGet("leads-setup")]
        public async Task<IActionResult> LeadsSetup(CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-30);
            var codes = await _db.GoogleAdClicks.AsNoTracking().Where(c => c.CreatedAt >= since).CountAsync(ct);
            var codeLeads = await _db.GoogleAdClicks.AsNoTracking().Where(c => c.CreatedAt >= since && c.LeadId != null).CountAsync(ct);
            var webLeads = await _db.LeadTouches.AsNoTracking().Where(t => t.Kind == "ad" && t.AdId == null && t.Channel == "web" && t.At >= since).Select(t => t.LeadId).Distinct().CountAsync(ct);
            var lastForm = await _db.GoogleFormLeads.AsNoTracking().OrderByDescending(f => f.ReceivedAt).Select(f => new { f.ReceivedAt, f.IsTest, f.Error }).FirstOrDefaultAsync(ct);
            var formLeads = await _db.GoogleFormLeads.AsNoTracking().Where(f => !f.IsTest && f.ReceivedAt >= since).CountAsync(ct);
            var cfg = _ads.Cfg;
            var key = _ads.LeadKey();
            return Ok(new
            {
                whatsapp = new { codes, leads = codeLeads },
                web = new { leads = webLeads },
                leadForm = new { url = WebhookUrl(), hasKey = key != null, key = User.IsAdmin() ? key : null, last = lastForm, leads = formLeads },
                conversions = new { arrived = cfg.ConvArrived != null, admitted = cfg.ConvAdmitted != null, sentAt = cfg.ConvSentAt },
            });
        }

        [HttpPost("lead-key")]
        public async Task<IActionResult> NewLeadKey(CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can make a new key." });
            var key = await _ads.NewLeadKeyAsync(Me, ct);
            return Ok(new { key });
        }
    }

    /// <summary>
    /// What the website and Google call without signing in: a short code for an ad click (for the WhatsApp message) and the
    /// Google Ads lead-form webhook. Both rate-limited; the webhook checks Google's key and answers 200 only for real leads.
    /// </summary>
    [ApiController]
    [Route("api/v1/public")]
    [AllowAnonymous]
    public class GoogleAdsPublicController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly GoogleAdsService _ads;
        private readonly INotifier _notifier;
        private readonly ILiveEvents _live;
        private readonly IPermissionService _perms;

        public GoogleAdsPublicController(IMarketingDbContext db, GoogleAdsService ads, INotifier notifier, ILiveEvents live, IPermissionService perms)
        {
            _db = db; _ads = ads; _notifier = notifier; _live = live; _perms = perms;
        }

        public class ClickDto
        {
            public string? Gclid { get; set; }
            public string? Gbraid { get; set; }
            public string? Wbraid { get; set; }
            public string? Campaign { get; set; }
            public string? Keyword { get; set; }
            public string? Page { get; set; }
        }

        private static string? Clean(string? s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = Regex.Replace(s.Trim(), @"[\u0000-\u001f<>]", "");
            return s.Length > max ? s[..max] : s;
        }

        /// <summary>The website asks this once per ad visit; the answer goes into the WhatsApp message as "(Ref: GA-7K2M)".</summary>
        [HttpPost("google-click")]
        [EnableRateLimiting("adclick")]
        public async Task<IActionResult> Click([FromBody] ClickDto dto, CancellationToken ct)
        {
            var gclid = GoogleConversions.CleanClickId(dto.Gclid);
            var gbraid = GoogleConversions.CleanClickId(dto.Gbraid);
            var wbraid = GoogleConversions.CleanClickId(dto.Wbraid);
            if (gclid == null && gbraid == null && wbraid == null) return BadRequest(new { message = "No ad click." });
            var code = await _ads.ClickCodeAsync(gclid, gbraid, wbraid, Clean(dto.Campaign, 30), Clean(dto.Keyword, 80), Attribution.PathOf(Clean(dto.Page, 200)), ct);
            return Ok(new { code });
        }

        /// <summary>
        /// Google Ads lead forms post each lead here (Google's webhook, payload version 3). The key must match; test leads prove
        /// the connection and are kept only as "last test"; a lead is stored once per Google lead ID and joins the Leads inbox as a
        /// "Google ad" lead with its campaign and click, so Arrived and Admitted go back to Google.
        /// </summary>
        [HttpPost("google-lead")]
        [EnableRateLimiting("adclick")]
        public async Task<IActionResult> Lead([FromBody] JsonElement body, CancellationToken ct)
        {
            string? Str(string k) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null : null;
            var key = _ads.LeadKey();
            var sent = Str("google_key");
            if (key == null || sent == null || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(sent)))
                return StatusCode(401, new { message = "Wrong key." });
            var leadId = Clean(Str("lead_id"), 120);
            if (leadId == null) return BadRequest(new { message = "No lead_id." });
            var isTest = body.TryGetProperty("is_test", out var t) && t.ValueKind == JsonValueKind.True;
            if (await _db.GoogleFormLeads.AnyAsync(f => f.GoogleLeadId == leadId, ct)) return Ok();

            string? name = null, phone = null;
            if (body.TryGetProperty("user_column_data", out var cols) && cols.ValueKind == JsonValueKind.Array)
                foreach (var c in cols.EnumerateArray())
                {
                    var id = c.TryGetProperty("column_id", out var ci) ? ci.GetString() : null;
                    var val = c.TryGetProperty("string_value", out var sv) ? sv.GetString() : null;
                    if (id is "FULL_NAME" or "FIRST_NAME") name = Clean(name == null ? val : name + " " + val, 80);
                    else if (id == "LAST_NAME") name = Clean((name ?? "") + " " + val, 80);
                    else if (id == "PHONE_NUMBER") phone = LeadInbox.NormalizePhone(val);
                }
            var form = new GoogleFormLead
            {
                GoogleLeadId = leadId, FormId = Clean(Str("form_id"), 40), CampaignId = Clean(Str("campaign_id"), 30), AdGroupId = Clean(Str("adgroup_id"), 30),
                Gclid = GoogleConversions.CleanClickId(Str("gcl_id")), FieldsJson = body.TryGetProperty("user_column_data", out var raw) ? raw.GetRawText() : null,
                Name = name, Phone = phone, IsTest = isTest,
            };
            _db.GoogleFormLeads.Add(form);
            if (isTest || phone == null)
            {
                if (!isTest) form.Error = "No phone number in the form.";
                await _db.SaveChangesAsync(ct);
                return Ok();
            }

            var now = DateTime.UtcNow;
            var existing = await _db.Leads.FirstOrDefaultAsync(l => l.Phone == phone, ct);
            var lead = existing ?? new Lead
            {
                Name = name ?? "+" + phone, Phone = phone, Source = "google_ads", SourceRef = "Google lead form", Status = "new", Unread = 1,
                CreatedBy = "google", CreatedAt = now, LastActivityAt = now, Note = "Filled the Google Ads lead form",
            };
            if (existing == null)
            {
                _db.Leads.Add(lead);
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "created", CreatedAt = now, Text = "Google Ads lead form" });
            }
            else
            {
                existing.LastActivityAt = now; existing.Unread += 1;
                _db.LeadActivities.Add(new LeadActivity { LeadId = existing.Id, Kind = "note", CreatedAt = now, Text = "Filled a Google Ads lead form again" });
            }
            if (form.Gclid != null && lead.Gclid == null && lead.AdsArrivedSentAt == null) { lead.Gclid = form.Gclid; lead.GclidAt = now; }
            form.LeadId = lead.Id;
            if (GoogleAdsService.IsId(form.CampaignId)) await Attribution.TouchAsync(_db, lead.Id, "form", "ad", ct, @ref: form.CampaignId, detail: null);
            await _db.SaveChangesAsync(ct);
            _notifier.Notify(new NotifyJob
            {
                To = await LeadInbox.DeskPeopleAsync(_db, _perms, ct), Kind = "lead",
                Title = $"New Google ad lead: {lead.Name}", Body = "Filled the lead form on a Google ad. Call them.", Link = $"lead:{lead.Id}", RefId = lead.Id.ToString(),
            });
            await _live.PublishAsync(new LiveEvent { Kind = "lead", Text = $"New lead: {lead.Name} (Google ad form)", RefId = lead.Id.ToString() });
            return Ok();
        }
    }
}
