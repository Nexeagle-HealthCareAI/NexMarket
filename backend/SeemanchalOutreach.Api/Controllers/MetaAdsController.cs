using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    public class MetaAdDto
    {
        public string? Name { get; set; }
        public string? Goal { get; set; }
        public List<AdPlace>? Places { get; set; }
        public int? AgeMin { get; set; }
        public int? AgeMax { get; set; }
        public List<string>? Languages { get; set; }
        public string? Text { get; set; }
        public string? Headline { get; set; }
        public string? FormId { get; set; }
        public string? FormName { get; set; }
        public string? PagePath { get; set; }
        public string? Phone { get; set; }
        public int? DailyBudget { get; set; }
        public DateOnly? StartOn { get; set; }
        public DateOnly? EndOn { get; set; }
        /// <summary>True runs it until someone stops it (no end date).</summary>
        public bool? NoEnd { get; set; }
    }

    public class AdPublishDto
    {
        /// <summary>active: switched on once Meta approves it. paused: sent paused.</summary>
        public string? Start { get; set; }
        /// <summary>The person ticked that they understand the most it can spend.</summary>
        public bool Confirm { get; set; }
    }

    public class AdStatusDto { public bool On { get; set; } }
    public class AdBudgetDto { public decimal Daily { get; set; } public bool Confirm { get; set; } }

    public class AdRuleDto
    {
        public string? Kind { get; set; }
        public bool? IsOn { get; set; }
        public string? CampaignId { get; set; }
        public string? CampaignName { get; set; }
        public int? MinSpend { get; set; }
        public int? CostPerPatient { get; set; }
        public int? WindowDays { get; set; }
        public int? RaisePercent { get; set; }
        public int? RaiseCap { get; set; }
    }

    /// <summary>
    /// Social → Ads: the Meta ad account run from the CRM. Reading needs view access to Facebook &amp; Instagram; switching,
    /// budgets, publishing and rules need Edit. Payment stays in Meta's own billing.
    /// </summary>
    [ApiController]
    [Route("api/v1/social/meta-ads")]
    [Authorize]
    [PageAccess(Pages.Social)]
    public class MetaAdsController : ControllerBase
    {
        private const long MaxPicture = 8 * 1024 * 1024;
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IFileStore _files;
        private readonly MetaGraph _graph;
        private readonly MetaAdsService _ads;

        public MetaAdsController(IMarketingDbContext db, IAppSettings settings, IConfiguration config, IFileStore files, MetaGraph graph, MetaAdsService ads)
        {
            _db = db; _settings = settings; _config = config; _files = files; _graph = graph; _ads = ads;
        }

        private string Me => User.AgentIdOf();

        /// <summary>What the ad screens need: places, lead forms, Publish posts to start from, the default number for call ads.</summary>
        [HttpGet("meta")]
        public async Task<IActionResult> Meta(CancellationToken ct)
        {
            var cfg = _ads.Cfg;
            var forms = new List<object>();
            if (cfg.PageConnected)
            {
                var r = await _graph.GetAsync(cfg.ApiVersion, $"{cfg.PageId}/leadgen_forms?fields=id,name,status&limit=100", cfg.PageToken, ct);
                if (r.Ok && r.Doc != null)
                    using (r.Doc)
                        if (r.Doc.RootElement.TryGetProperty("data", out var d))
                            foreach (var f in d.EnumerateArray())
                                if (f.TryGetProperty("status", out var st) && st.GetString() == "ACTIVE")
                                    forms.Add(new { id = f.GetProperty("id").GetString(), name = f.TryGetProperty("name", out var n) ? n.GetString() : null });
            }
            var posts = await _db.SocialHubPosts.AsNoTracking().OrderByDescending(p => p.UpdatedAt).Take(20)
                .Select(p => new { p.Id, p.Body, p.MediaUrl, p.Status, p.UpdatedAt }).ToListAsync(ct);
            var wa = LeadInbox.DisplayPhone(LeadInbox.Wa(_settings, _config));
            return Ok(new
            {
                ready = _ads.NotReady() == null && cfg.PageConnected, problem = _ads.NotReady() ?? (cfg.PageConnected ? null : "Connect the Facebook Page in Setup."),
                adAccount = cfg.AdAccountName, currency = cfg.Currency ?? "INR", page = cfg.PageName, instagram = cfg.IgUsername,
                places = AdPlaces.All.Select(p => new { name = p.Name, lat = p.Lat, lng = p.Lng }),
                forms, posts = posts.Select(p => new { id = p.Id, body = p.Body.Length > 160 ? p.Body[..160] + "…" : p.Body, picture = p.MediaUrl, status = p.Status }),
                siteUrl = SiteConfig.Load(_settings).SiteUrl, phone = wa != null ? "+" + wa : null,
            });
        }

        // ───────────────────────────── Campaigns ─────────────────────────────

        [HttpGet("campaigns")]
        public async Task<IActionResult> Campaigns([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var f = DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) ? a : today.AddDays(-29);
            var t = DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? b : today;
            if (t > today) t = today;
            if (f > t) return BadRequest(new { message = "The start date is after the end date." });
            if (t.DayNumber - f.DayNumber > 366) return BadRequest(new { message = "Pick up to a year." });
            var (rows, error) = await _ads.CampaignsAsync(f, t, ct);
            var drafts = await _db.MetaAds.AsNoTracking().Where(x => x.Status != "published").OrderByDescending(x => x.UpdatedAt).Take(20).ToListAsync(ct);
            var since = DateTime.UtcNow.AddHours(-48);
            var recent = await _db.MetaAdChanges.AsNoTracking().Where(x => (x.Kind == "rule" || x.Kind == "alert") && x.At >= since).OrderByDescending(x => x.At).Take(5).ToListAsync(ct);
            var spend = rows.Sum(r => r.Spend);
            var came = rows.Sum(r => r.Arrived);
            var leads = rows.Sum(r => Math.Max(r.MetaLeads + r.Chats, r.CrmLeads));
            return Ok(new
            {
                from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), currency = _ads.Cfg.Currency ?? "INR", error, adAccount = _ads.Cfg.AdAccountName,
                rows,
                totals = new
                {
                    spend, leads, chats = rows.Sum(r => r.Chats), formLeads = rows.Sum(r => r.MetaLeads), crmLeads = rows.Sum(r => r.CrmLeads), came, admitted = rows.Sum(r => r.Admitted),
                    running = rows.Count(r => r.Status == "ACTIVE" && !r.Ended), dailyRunning = rows.Where(r => r.Status == "ACTIVE" && !r.Ended).Sum(r => r.DailyBudget ?? 0),
                    ended = rows.Count(r => r.Ended),
                    costPerLead = leads > 0 && spend > 0 ? Math.Round(spend / leads, 0) : (decimal?)null,
                    costPerPatient = came > 0 && spend > 0 ? Math.Round(spend / came, 0) : (decimal?)null,
                },
                drafts = drafts.Select(d => new { d.Id, d.Name, d.Goal, d.Status, d.Error, d.DailyBudget, d.UpdatedAt }),
                recent = recent.Select(x => new { x.CampaignId, x.CampaignName, x.Kind, x.Text, x.At }),
            });
        }

        [HttpGet("campaigns/{id}")]
        public async Task<IActionResult> Campaign(string id, [FromQuery] int days = 14, CancellationToken ct = default)
        {
            if (!Regex.IsMatch(id, @"^\d{5,25}$")) return NotFound();
            var r = await _ads.CampaignAsync(id, Math.Clamp(days, 7, 90), ct);
            return r == null ? NotFound(new { message = "Meta didn't find that campaign in the connected ad account." }) : Ok(r);
        }

        [HttpPost("campaigns/{id}/status")]
        public async Task<IActionResult> Status(string id, [FromBody] AdStatusDto dto, CancellationToken ct)
        {
            var err = await _ads.SetStatusAsync(id, dto.On, Me, ct);
            return err == null ? Ok(new { ok = true, status = dto.On ? "ACTIVE" : "PAUSED" }) : BadRequest(new { message = err });
        }

        /// <summary>A raise of more than half asks for a second confirmation (needsConfirm), so a slip of the keyboard can't multiply spend.</summary>
        [HttpPut("campaigns/{id}/budget")]
        public async Task<IActionResult> Budget(string id, [FromBody] AdBudgetDto dto, CancellationToken ct)
        {
            if (dto.Daily < 100) return BadRequest(new { message = "Meta needs a daily budget of at least about ₹100." });
            if (dto.Daily > 100000) return BadRequest(new { message = "That's over ₹1,00,000 a day. Set it in Ads Manager if it's right." });
            if (!dto.Confirm)
            {
                var (rows, _) = await _ads.CampaignsAsync(DateOnly.FromDateTime(IstClock.NowIst), DateOnly.FromDateTime(IstClock.NowIst), ct);
                var now = rows.FirstOrDefault(r => r.Id == id)?.DailyBudget;
                if (now != null && dto.Daily > now * 1.5m)
                    return Conflict(new { needsConfirm = true, message = $"That raises the budget from {_ads.Money(now.Value)} to {_ads.Money(dto.Daily)} a day. Save it anyway?" });
            }
            var (err, old) = await _ads.SetBudgetAsync(id, Math.Round(dto.Daily, 0), Me, ct);
            return err == null ? Ok(new { ok = true, daily = Math.Round(dto.Daily, 0), old }) : BadRequest(new { message = err });
        }

        // ───────────────────────────── New ads ─────────────────────────────

        private object View(MetaAd a, MetaAdsService.AdCheck? check = null) => new
        {
            a.Id, a.Name, a.Goal, places = MetaAdsService.Places(a), a.AgeMin, a.AgeMax, languages = a.Languages.Split(',', StringSplitOptions.RemoveEmptyEntries),
            a.Text, a.Headline, a.FormId, a.FormName, a.PagePath, a.Phone, a.DailyBudget, a.StartOn, a.EndOn, a.Status, a.Error,
            picture = a.MediaUrl == null ? null : new { url = a.MediaUrl, name = a.MediaName, type = a.MediaType },
            a.CampaignId, a.AdId, a.HubPostId, a.CreatedAt, a.UpdatedAt, a.PublishedAt,
            check = check == null ? null : new { check.Problems, check.Warnings, check.Passed, check.MaxSpend, check.Days },
        };

        private static string? Clean(string? s, int max) { var t = (s ?? "").Trim(); return t.Length == 0 ? null : t.Length > max ? t[..max] : t; }

        private static string? Apply(MetaAd a, MetaAdDto d)
        {
            if (d.Name != null) a.Name = Clean(d.Name, 120) ?? a.Name;
            if (d.Goal != null)
            {
                if (d.Goal is not ("whatsapp" or "form" or "calls" or "web")) return "Pick a goal.";
                a.Goal = d.Goal;
            }
            if (d.Places != null)
            {
                if (d.Places.Count > 20) return "Up to 20 places.";
                foreach (var p in d.Places)
                {
                    if (p.Lat is < -90 or > 90 || p.Lng is < -180 or > 180) return "A place is off the map.";
                    p.Km = Math.Clamp(p.Km, 1, 80);
                    p.Name = Clean(p.Name, 60) ?? "Place";
                }
                a.PlacesJson = JsonSerializer.Serialize(d.Places, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            if (d.AgeMin != null) a.AgeMin = Math.Clamp(d.AgeMin.Value, 13, 65);
            if (d.AgeMax != null) a.AgeMax = Math.Clamp(d.AgeMax.Value, 13, 65);
            if (d.Languages != null) a.Languages = string.Join(",", d.Languages.Where(l => l is "hi" or "en" or "bn" or "ur").Distinct());
            if (d.Text != null) a.Text = d.Text.Trim().Length > 5000 ? d.Text.Trim()[..5000] : d.Text.Trim();
            if (d.Headline != null) a.Headline = Clean(d.Headline, 120);
            if (d.FormId != null) { a.FormId = Clean(d.FormId, 40); a.FormName = Clean(d.FormName, 200); }
            if (d.PagePath != null) { var p = Attribution.PathOf(d.PagePath); a.PagePath = p is null or "/" ? null : p; }
            if (d.Phone != null)
            {
                var digits = Regex.Replace(d.Phone, @"[^\d+]", "");
                if (digits.Length == 10) digits = "+91" + digits;
                else if (digits.StartsWith("0") && digits.Length == 11) digits = "+91" + digits[1..];
                else if (!digits.StartsWith("+") && digits.Length == 12 && digits.StartsWith("91")) digits = "+" + digits;
                a.Phone = digits.Length == 0 ? null : digits;
            }
            if (d.DailyBudget != null) a.DailyBudget = Math.Clamp(d.DailyBudget.Value, 0, 1_000_000);
            a.StartOn = d.StartOn ?? a.StartOn;
            if (d.NoEnd == true) a.EndOn = null;
            else if (d.EndOn != null) a.EndOn = d.EndOn;
            a.UpdatedAt = DateTime.UtcNow;
            return null;
        }

        private MetaAd NewAd()
        {
            var tomorrow = DateOnly.FromDateTime(IstClock.NowIst).AddDays(1);
            var purnia = AdPlaces.All[0];
            var wa = LeadInbox.DisplayPhone(LeadInbox.Wa(_settings, _config));
            return new MetaAd
            {
                Name = "New ad " + IstClock.NowIst.ToString("d MMM", CultureInfo.InvariantCulture), CreatedBy = Me, StartOn = tomorrow, EndOn = tomorrow.AddDays(13),
                PlacesJson = JsonSerializer.Serialize(new[] { new AdPlace { Name = purnia.Name, Lat = purnia.Lat, Lng = purnia.Lng, Km = 25 } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Phone = wa != null ? "+" + wa : null,
            };
        }

        [HttpPost("ads")]
        public async Task<IActionResult> Create([FromBody] MetaAdDto dto, CancellationToken ct)
        {
            var a = NewAd();
            var err = Apply(a, dto);
            if (err != null) return BadRequest(new { message = err });
            _db.MetaAds.Add(a);
            await _db.SaveChangesAsync(ct);
            return Ok(View(a));
        }

        /// <summary>A new ad from a Publish post: its text, and a copy of its picture.</summary>
        [HttpPost("ads/from-post/{postId:guid}")]
        public async Task<IActionResult> FromPost(Guid postId, CancellationToken ct)
        {
            var p = await _db.SocialHubPosts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == postId, ct);
            if (p == null) return NotFound();
            var a = NewAd();
            a.Text = p.Body; a.HubPostId = p.Id;
            var first = Regex.Replace(p.Body, @"\s+", " ").Trim();
            a.Name = first.Length == 0 ? a.Name : first.Length > 50 ? first[..50] + "…" : first;
            if (p.MediaKey != null && await _files.OpenAsync(p.MediaKey, ct) is { } f)
            {
                await using var s = f.Content;
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms, ct);
                ms.Position = 0;
                a.MediaKey = await _files.SaveAsync("ads", p.MediaName ?? "ad.jpg", ms, p.MediaType ?? f.ContentType, ct);
                a.MediaType = p.MediaType ?? f.ContentType; a.MediaName = p.MediaName;
                a.MediaToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                a.MediaUrl = SocialHubController.PublicMediaUrl(Request, a.MediaToken);
            }
            _db.MetaAds.Add(a);
            await _db.SaveChangesAsync(ct);
            return Ok(View(a));
        }

        [HttpGet("ads/{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var a = await _db.MetaAds.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            return a == null ? NotFound() : Ok(View(a, await _ads.CheckAsync(a, ct)));
        }

        [HttpPut("ads/{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] MetaAdDto dto, CancellationToken ct)
        {
            var a = await _db.MetaAds.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound();
            if (a.Status is "published" or "publishing") return BadRequest(new { message = "This ad is on Meta now. Change it from its campaign, or in Ads Manager." });
            var err = Apply(a, dto);
            if (err != null) return BadRequest(new { message = err });
            if (a.Status == "failed") a.Status = "draft";
            await _db.SaveChangesAsync(ct);
            return Ok(View(a, await _ads.CheckAsync(a, ct)));
        }

        [HttpPost("ads/{id:guid}/picture")]
        [RequestSizeLimit(MaxPicture + 64 * 1024)]
        public async Task<IActionResult> Picture(Guid id, IFormFile? file, CancellationToken ct)
        {
            var a = await _db.MetaAds.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound();
            if (a.Status is "published" or "publishing") return BadRequest(new { message = "This ad is on Meta now." });
            if (file == null || file.Length == 0) return BadRequest(new { message = "Pick a picture." });
            if (file.Length > MaxPicture) return BadRequest(new { message = "The picture is over 8 MB. Make it smaller first." });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var type = MetaUpload.Sniff(ms.ToArray());
            if (type is not ("image/jpeg" or "image/png")) return BadRequest(new { message = "Use a JPG or PNG picture." });
            ms.Position = 0;
            var name = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120) name = type == "image/png" ? "ad.png" : "ad.jpg";
            var old = a.MediaKey;
            a.MediaKey = await _files.SaveAsync("ads", name, ms, type, ct);
            a.MediaType = type; a.MediaName = name;
            a.MediaToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            a.MediaUrl = SocialHubController.PublicMediaUrl(Request, a.MediaToken);
            a.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (old != null) await _files.DeleteAsync(old, ct);
            return Ok(View(a, await _ads.CheckAsync(a, ct)));
        }

        [HttpDelete("ads/{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var a = await _db.MetaAds.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound();
            if (a.Status is "published" or "publishing") return BadRequest(new { message = "This ad is on Meta. Pause it instead; its history stays here." });
            _db.MetaAds.Remove(a);
            await _db.SaveChangesAsync(ct);
            if (a.MediaKey != null) await _files.DeleteAsync(a.MediaKey, ct);
            return Ok(new { ok = true });
        }

        [HttpPost("ads/{id:guid}/publish")]
        public async Task<IActionResult> Publish(Guid id, [FromBody] AdPublishDto dto, CancellationToken ct)
        {
            if (!dto.Confirm) return BadRequest(new { message = "Tick that you understand what this can spend." });
            var a = await _db.MetaAds.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a == null) return NotFound();
            if (a.Status == "published") return BadRequest(new { message = "This ad is already on Meta." });
            var err = await _ads.PublishAsync(a, dto.Start == "active", Me, ct);
            var after = await _db.MetaAds.AsNoTracking().FirstAsync(x => x.Id == id, ct);
            return err == null ? Ok(View(after)) : BadRequest(new { message = err, ad = View(after) });
        }

        // ───────────────────────────── Rules ─────────────────────────────

        [HttpGet("rules")]
        public async Task<IActionResult> Rules(CancellationToken ct)
        {
            var rules = await _db.MetaAdRules.AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(ct);
            return Ok(new { rules = rules.Select(MetaAdsService.RuleView), ranOn = _settings.Get(MetaAdsWorker.RanKey) });
        }

        private static string? ApplyRule(MetaAdRule r, AdRuleDto d)
        {
            if (d.Kind != null) { if (d.Kind is not ("pause" or "raise" or "alert")) return "Pick what the rule does."; r.Kind = d.Kind; }
            if (d.IsOn != null) r.IsOn = d.IsOn.Value;
            if (d.CampaignId != null) { r.CampaignId = d.CampaignId == "" ? null : d.CampaignId; r.CampaignName = r.CampaignId == null ? null : Clean(d.CampaignName, 200); }
            if (d.MinSpend != null) r.MinSpend = Math.Clamp(d.MinSpend.Value, 0, 10_000_000);
            if (d.CostPerPatient != null) r.CostPerPatient = Math.Clamp(d.CostPerPatient.Value, 1, 10_000_000);
            if (d.WindowDays != null) r.WindowDays = Math.Clamp(d.WindowDays.Value, 1, 30);
            if (d.RaisePercent != null) r.RaisePercent = Math.Clamp(d.RaisePercent.Value, 5, 50);
            if (d.RaiseCap != null) r.RaiseCap = Math.Clamp(d.RaiseCap.Value, 100, 100_000);
            if (r.CampaignId != null && !Regex.IsMatch(r.CampaignId, @"^\d{5,25}$")) return "That isn't a campaign ID.";
            return null;
        }

        [HttpPost("rules")]
        public async Task<IActionResult> AddRule([FromBody] AdRuleDto dto, CancellationToken ct)
        {
            // A rule that raises budgets starts off, so spending never grows until someone switches it on.
            var r = new MetaAdRule { CreatedBy = Me, IsOn = dto.Kind != "raise" };
            var err = ApplyRule(r, new AdRuleDto { Kind = dto.Kind, CampaignId = dto.CampaignId, CampaignName = dto.CampaignName, MinSpend = dto.MinSpend, CostPerPatient = dto.CostPerPatient, WindowDays = dto.WindowDays, RaisePercent = dto.RaisePercent, RaiseCap = dto.RaiseCap });
            if (err != null) return BadRequest(new { message = err });
            _db.MetaAdRules.Add(r);
            await _db.SaveChangesAsync(ct);
            return await Rules(ct);
        }

        [HttpPut("rules/{id:guid}")]
        public async Task<IActionResult> UpdateRule(Guid id, [FromBody] AdRuleDto dto, CancellationToken ct)
        {
            var r = await _db.MetaAdRules.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r == null) return NotFound();
            var err = ApplyRule(r, dto);
            if (err != null) return BadRequest(new { message = err });
            await _db.SaveChangesAsync(ct);
            return await Rules(ct);
        }

        [HttpDelete("rules/{id:guid}")]
        public async Task<IActionResult> DeleteRule(Guid id, CancellationToken ct)
        {
            var r = await _db.MetaAdRules.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r == null) return NotFound();
            _db.MetaAdRules.Remove(r);
            await _db.SaveChangesAsync(ct);
            return await Rules(ct);
        }

        /// <summary>Runs the rules now instead of waiting for 7:00. They act for real.</summary>
        [HttpPost("rules/run")]
        public async Task<IActionResult> RunRules(CancellationToken ct)
        {
            if (_ads.NotReady() is { } nr) return BadRequest(new { message = nr });
            var done = await _ads.RunRulesAsync(ct);
            return Ok(new { done });
        }
    }
}
