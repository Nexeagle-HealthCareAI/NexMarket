using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// One planned post on the doctor's Google Business Profile: its day, what it is about and the search it answers,
    /// the card's words, and where it stands. The post itself (text, picture, schedule) is a Social → Publish post.
    /// </summary>
    public sealed class GPost
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>India date, yyyy-MM-dd.</summary>
        public string Day { get; set; } = "";
        /// <summary>India time, HH:mm.</summary>
        public string Time { get; set; } = "10:00";
        public string Topic { get; set; } = "";
        public string Search { get; set; } = "";
        /// <summary>hi | hinglish | en</summary>
        public string Lang { get; set; } = "hi";
        public string? PagePath { get; set; }
        /// <summary>The card's headline and its three short points.</summary>
        public string Title { get; set; } = "";
        public List<string> Points { get; set; } = new();
        /// <summary>light | blue</summary>
        public string Style { get; set; } = "light";
        /// <summary>planned | waiting | sent_back | approved | live | failed | skipped</summary>
        public string Status { get; set; } = "planned";
        public string? Note { get; set; }
        public string? Error { get; set; }
        public Guid? HubPostId { get; set; }
        public string? AnimKey { get; set; }
        public string? AnimType { get; set; }
        public string? AnimToken { get; set; }
        public string? AnimUrl { get; set; }
        /// <summary>null (not sent) | uploaded | failed | skipped</summary>
        public string? AnimStatus { get; set; }
        public string? AnimError { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string CreatedBy { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Topics for Google posts by season, each with the search it answers and the website page it links to.</summary>
    public static class GPostTopics
    {
        public sealed record Topic(int[] Months, string Title, string Search, string Page);

        private const string Kidney = "/services/kidney-stone-treatment-in-purnia", Uro = "/services/urologist-in-purnia",
            Prostate = "/services/prostate-treatment-in-purnia", Doctor = "/doctors/dr-md-taquedis-noori";
        private static readonly int[] Winter = { 12, 1, 2 }, Summer = { 3, 4, 5, 6 }, Rains = { 7, 8, 9 }, Autumn = { 10, 11 }, All = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

        public static readonly Topic[] Bank =
        {
            new(Winter, "सर्दी में कम पानी और पथरी", "kidney stone treatment purnia", Kidney),
            new(All, "Urologist ya Nephrologist: kise dikhayein?", "urologist in purnia", Uro),
            new(Winter, "सर्दी में बार-बार पेशाब: कब दिखाएं", "prostate doctor purnia", Prostate),
            new(All, "Peshab mein jalan: mahilaon ke liye 3 baatein", "urine infection doctor purnia", Uro),
            new(All, "पेशाब में ख़ून: कभी नज़रअंदाज़ न करें", "urologist near me purnia", Uro),
            new(Winter, "Peshab ka rang: kidney ki aasaan jaanch", "kidney stone purnia", Kidney),
            new(All, "डॉक्टर के पास क्या लेकर जाएं", "urology doctor purnia", Doctor),
            new(All, "Pathri kitni badi ho to operation?", "kidney stone operation purnia", Kidney),
            new(Winter, "ज़ुकाम की दवा और पेशाब रुकना", "prostate treatment purnia", Prostate),
            new(All, "Hydrocele kya hai?", "hydrocele treatment purnia", Uro),
            new(All, "पथरी निकलने के बाद दोबारा न बने", "kidney stone treatment purnia", Kidney),
            new(All, "Gutkha aur peshab mein khoon", "urologist in purnia", Uro),
            new(Summer, "गर्मी में पथरी का दर्द क्यों बढ़ता है", "kidney stone treatment purnia", Kidney),
            new(Summer, "Khet mein kaam aur paani: pathri se bachav", "kidney stone purnia", Kidney),
            new(Summer, "रोज़े में पानी और पथरी", "kidney stone purnia", Kidney),
            new(Rains, "बाढ़ के बाद पेशाब का संक्रमण", "urine infection doctor purnia", Uro),
            new(Rains, "Baarish mein UTI se bachav", "urine infection doctor purnia", Uro),
            new(Autumn, "व्रत और त्योहार में पानी न भूलें", "kidney stone purnia", Kidney),
            new(Autumn, "Prostate ki baat karne mein sharm kyon?", "prostate doctor purnia", Prostate),
        };

        /// <summary>The next topic for <paramref name="month"/>, avoiding the ones already used or planned.</summary>
        public static Topic Next(int month, ICollection<string> used)
        {
            var fit = Bank.Where(t => t.Months.Contains(month)).ToList();
            return fit.FirstOrDefault(t => !used.Contains(t.Title))
                ?? Bank.FirstOrDefault(t => !used.Contains(t.Title))
                ?? fit.First();
        }
    }

    /// <summary>
    /// Google posts: two a week on the doctor's Business Profile, planned from the season, written by Claude, approved by
    /// the doctor, then published by Social → Publish at the set time. The card and the 8-second animation are made in
    /// the browser from the post's own words and uploaded with it; the animation also goes to the profile's videos.
    /// </summary>
    public class GooglePostsService
    {
        public const string Key = "google.posts", OnKey = "google.posts.on", DaysKey = "google.posts.days", TimeKey = "google.posts.time";
        public const string HubTopic = "Google post";
        private static readonly Regex Phone = new(@"(\+?\d[\d\s-]{8,}\d)");

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IFileStore _files;
        private readonly ChatAiService _ai;
        private readonly GoogleApi _google;
        private readonly SocialHubService _hub;

        public GooglePostsService(IMarketingDbContext db, IAppSettings settings, IFileStore files, ChatAiService ai, GoogleApi google, SocialHubService hub)
        {
            _db = db; _settings = settings; _files = files; _ai = ai; _google = google; _hub = hub;
        }

        public bool On => _settings.Get(OnKey) == "1";

        /// <summary>Days of the week posts go out (0 = Sunday); Monday and Thursday unless changed.</summary>
        public int[] Days
        {
            get
            {
                var raw = _settings.Get(DaysKey);
                var d = (raw ?? "1,4").Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => int.TryParse(x, out var n) ? n : -1).Where(n => n is >= 0 and <= 6).Distinct().OrderBy(n => n).ToArray();
                return d.Length == 0 ? new[] { 1, 4 } : d;
            }
        }

        public string Time => Regex.IsMatch(_settings.Get(TimeKey) ?? "", @"^\d{2}:\d{2}$") ? _settings.Get(TimeKey)! : "10:00";

        public List<GPost> All()
        {
            var raw = _settings.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<GPost>>(raw) ?? new(); } catch (JsonException) { return new(); }
        }

        public async Task SaveAsync(List<GPost> posts, string by, CancellationToken ct)
        {
            // Posts more than six months old drop off, so the list stays small.
            var cutoff = IstClock.NowIst.AddMonths(-6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var keep = posts.Where(p => string.CompareOrdinal(p.Day, cutoff) >= 0).OrderBy(p => p.Day).ThenBy(p => p.Time).ToList();
            await _settings.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(keep) }, Array.Empty<string>(), by, ct);
        }

        public (string Name, string Title) Doctor()
        {
            var name = _settings.Get(Controllers.BrandController.DoctorNameKey);
            var title = _settings.Get(Controllers.BrandController.DoctorTitleKey);
            if (string.IsNullOrWhiteSpace(name)) name = PracticeProfile.Current.DoctorName;
            if (string.IsNullOrWhiteSpace(title)) title = OrgText.IsFirst ? "MCh Urologist, Purnia" : PracticeProfile.Current.DoctorTitle;
            return (name?.Trim() ?? "", title?.Trim() ?? "");
        }

        /// <summary>The UTC moment a post's India day and time stand for.</summary>
        public static DateTime? WhenUtc(GPost p)
        {
            if (!DateTime.TryParseExact($"{p.Day} {p.Time}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
            return DateTime.SpecifyKind(local - IstClock.Offset, DateTimeKind.Utc);
        }

        public static string LangOf(string text) => Regex.IsMatch(text, @"[ऀ-ॿ]") ? "hi" : "hinglish";

        /// <summary>Plans a slot on each posting day of the next <paramref name="weeks"/> weeks that has none yet.</summary>
        public async Task<int> PlanAsync(int weeks, string by, CancellationToken ct)
        {
            var posts = All();
            var used = posts.Where(p => p.Status != "skipped").Select(p => p.Topic).ToHashSet();
            var today = IstClock.NowIst.Date;
            var days = Days;
            var added = 0;
            for (var i = 1; i <= Math.Clamp(weeks, 1, 8) * 7; i++)
            {
                var d = today.AddDays(i);
                if (!days.Contains((int)d.DayOfWeek)) continue;
                var day = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (posts.Any(p => p.Day == day && p.Status != "skipped")) continue;
                var t = GPostTopics.Next(d.Month, used);
                used.Add(t.Title);
                posts.Add(new GPost { Day = day, Time = Time, Topic = t.Title, Search = t.Search, PagePath = t.Page, Lang = LangOf(t.Title), Title = t.Title, CreatedBy = by });
                added++;
            }
            if (added > 0) await SaveAsync(posts, by, ct);
            return added;
        }

        /// <summary>Claude writes the card's words and the post, and the post waits for the doctor. Throws when the AI fails.</summary>
        public async Task<GPost> DraftAsync(Guid id, string by, CancellationToken ct)
        {
            var posts = All();
            var p = posts.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException();
            var (name, title) = Doctor();
            var d = await _ai.GooglePostDraftAsync(by, p.Topic, p.Search, p.Lang, $"{name}, {title}".Trim(' ', ','), ct);
            p.Title = d.Title;
            p.Points = d.Points;
            var text = d.Text.Trim();
            if (name.Length > 0 && !text.Contains(name, StringComparison.OrdinalIgnoreCase)) text += $"\n– {name}, {title}".TrimEnd(' ', ',');
            text = Phone.Replace(text, "").Trim();
            await HubTextAsync(p, text, by, ct);
            if (p.Status is "planned" or "sent_back") p.Status = "waiting";
            p.Error = null;
            p.UpdatedAt = DateTime.UtcNow;
            await SaveAsync(posts, by, ct);
            return p;
        }

        /// <summary>The Social → Publish draft behind a planned post, made when it is first written.</summary>
        public async Task<SocialHubPost> HubTextAsync(GPost p, string text, string by, CancellationToken ct)
        {
            SocialHubPost? hub = p.HubPostId == null ? null : await _db.SocialHubPosts.FirstOrDefaultAsync(x => x.Id == p.HubPostId, ct);
            if (hub == null)
            {
                // The Learn more button opens WhatsApp with "Ref: CODE" filled in: people here would rather message than
                // fill in a form, and the code still credits the lead to this post. Can be switched per post in Social → Publish.
                hub = new SocialHubPost { CreatedBy = by, Topic = HubTopic, LinkTo = "whatsapp" };
                _db.SocialHubPosts.Add(hub);
                _db.SocialHubTargets.Add(new SocialHubTarget { PostId = hub.Id, Platform = "gbp", Mode = "direct" });
                p.HubPostId = hub.Id;
            }
            if (hub.Status is not ("draft" or "scheduled")) return hub;
            hub.Body = text.Length > 1500 ? text[..1500] : text;
            hub.PagePath = string.IsNullOrWhiteSpace(p.PagePath) ? null : Attribution.PathOf(p.PagePath);
            hub.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return hub;
        }

        /// <summary>What the hub post holds now: its text, picture and status, for the planner.</summary>
        public async Task<Dictionary<Guid, SocialHubPost>> HubPostsAsync(IEnumerable<GPost> posts, CancellationToken ct)
        {
            var ids = posts.Where(p => p.HubPostId != null).Select(p => p.HubPostId!.Value).ToList();
            return ids.Count == 0 ? new() : await _db.SocialHubPosts.AsNoTracking().Where(h => ids.Contains(h.Id)).ToDictionaryAsync(h => h.Id, ct);
        }

        /// <summary>
        /// Keeps each approved post in step with Social → Publish (live or failed), and once a post is live sends its
        /// animation to the profile's photos and videos.
        /// </summary>
        public async Task SyncAsync(string by, CancellationToken ct)
        {
            var posts = All();
            var changed = false;
            var hubs = await HubPostsAsync(posts.Where(p => p.Status is "approved" or "live"), ct);
            var hubIds = hubs.Keys.ToList();
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => hubIds.Contains(t.PostId) && t.Platform == "gbp").ToListAsync(ct);
            foreach (var p in posts.Where(p => p.Status == "approved" && p.HubPostId != null))
            {
                var t = targets.FirstOrDefault(x => x.PostId == p.HubPostId);
                if (t == null) continue;
                if (t.Status == "posted") { p.Status = "live"; p.Error = null; p.UpdatedAt = DateTime.UtcNow; changed = true; }
                else if (t.Status == "failed") { p.Status = "failed"; p.Error = t.Error; p.UpdatedAt = DateTime.UtcNow; changed = true; }
            }
            foreach (var p in posts.Where(p => p.Status == "live" && p.AnimKey != null && p.AnimStatus == null))
            {
                if (p.AnimType != "video/mp4" || p.AnimUrl == null) { p.AnimStatus = "skipped"; p.AnimError = "Google takes MP4 videos only; this browser made a WebM file."; changed = true; continue; }
                var err = await UploadVideoAsync(p.AnimUrl, ct);
                p.AnimStatus = err == null ? "uploaded" : "failed";
                p.AnimError = err;
                p.UpdatedAt = DateTime.UtcNow;
                changed = true;
            }
            if (changed) await SaveAsync(posts, by, ct);
        }

        private async Task<string?> UploadVideoAsync(string url, CancellationToken ct)
        {
            var g = GoogleConfig.Load(_settings);
            if (!g.Connected || g.GbpAccount == null || g.GbpLocation == null) return "Google Business Profile isn't connected.";
            var body = new Dictionary<string, object> { ["mediaFormat"] = "VIDEO", ["locationAssociation"] = new { category = "ADDITIONAL" }, ["sourceUrl"] = url };
            var r = await _google.PostAsync(g, $"https://mybusiness.googleapis.com/v4/{g.GbpAccount}/{g.GbpLocation}/media", body, ct);
            r.Doc?.Dispose();
            return r.Ok ? null : "Google said " + (r.Error ?? r.Status.ToString(CultureInfo.InvariantCulture));
        }

        public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    /// <summary>
    /// Every ten minutes, where Google posts are switched on: keeps two weeks of posts planned, has Claude write the next one
    /// that is due within ten days (one per run, to go easy on the AI), and follows approved posts until they are live.
    /// </summary>
    public class GooglePostsWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly OrgDirectory _orgs;
        private readonly ILogger<GooglePostsWorker> _log;
        public GooglePostsWorker(IServiceScopeFactory scopes, OrgDirectory orgs, ILogger<GooglePostsWorker> log) { _scopes = scopes; _orgs = orgs; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        var svc = scope.ServiceProvider.GetRequiredService<GooglePostsService>();
                        if (!svc.On) return;
                        await svc.PlanAsync(2, "vita", stoppingToken);
                        var soon = IstClock.NowIst.Date.AddDays(10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        var next = svc.All().Where(p => p.Status == "planned" && string.CompareOrdinal(p.Day, soon) <= 0).OrderBy(p => p.Day).FirstOrDefault();
                        if (next != null)
                        {
                            try { await svc.DraftAsync(next.Id, "vita", stoppingToken); }
                            catch (ChatAiException ex) { _log.LogInformation("Google post draft waits: {Message}", ex.Message); }
                        }
                        await svc.SyncAsync("vita", stoppingToken);
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Google posts run failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
