using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One platform a post or video went up on: when, where, and the numbers the team copied back from the app.</summary>
    public sealed class PubMark
    {
        public string Platform { get; set; } = "";
        public string? Url { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string By { get; set; } = "";
        public int? Views { get; set; }
        public int? Likes { get; set; }
        public int? Comments { get; set; }
        public int? Shares { get; set; }
        public string? Note { get; set; }
        public DateTime? CountedAt { get; set; }
    }

    /// <summary>
    /// One of the week's two Brand Studio posts: the topic and the search it answers, the places it speaks to, the card's
    /// words (the same card and 8-second animation Google posts use), each platform's own text, and where it went up.
    /// </summary>
    public sealed class WeekPost
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>India date it goes out, yyyy-MM-dd.</summary>
        public string Day { get; set; } = "";
        public string Time { get; set; } = "18:30";
        public string Topic { get; set; } = "";
        /// <summary>The search it answers, as people type it ("pathri ka ilaj purnia").</summary>
        public string Search { get; set; } = "";
        /// <summary>The towns and districts it names (Purnia, Kishanganj, Siliguri, ...).</summary>
        public List<string> Areas { get; set; } = new();
        /// <summary>hi | hinglish | en | bn | ur: the card's language.</summary>
        public string Lang { get; set; } = "hi";
        public string Title { get; set; } = "";
        public List<string> Points { get; set; } = new();
        /// <summary>light | blue</summary>
        public string Style { get; set; } = "light";
        public string? PagePath { get; set; }
        public List<BrandRules.Channel> Channels { get; set; } = new();
        /// <summary>draft | waiting | sent_back | approved | scheduled | out | skipped</summary>
        public string Status { get; set; } = "draft";
        public string? Note { get; set; }
        public List<PubMark> Marks { get; set; } = new();
        public Guid? HubPostId { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string CreatedBy { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A one-minute script the doctor speaks to camera: the hook, what he says, and how he closes.</summary>
    public sealed class VideoScript
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>India date it is meant for (the week's recording day), yyyy-MM-dd.</summary>
        public string Day { get; set; } = "";
        public string Topic { get; set; } = "";
        /// <summary>The feeling it carries: trust | fear | family | dignity | hope | habit | myth.</summary>
        public string Theme { get; set; } = "";
        public string Lang { get; set; } = "hinglish";
        /// <summary>The first 3 seconds.</summary>
        public string Hook { get; set; } = "";
        public string Script { get; set; } = "";
        /// <summary>The last line and what to do next.</summary>
        public string Close { get; set; } = "";
        /// <summary>The words on screen, and what to show while he speaks.</summary>
        public string? Screen { get; set; }
        public string? Caption { get; set; }
        public List<string> Tags { get; set; } = new();
        /// <summary>draft | waiting | sent_back | approved | recorded | out | skipped</summary>
        public string Status { get; set; } = "draft";
        public string? Note { get; set; }
        public List<PubMark> Marks { get; set; } = new();
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public DateTime? RecordedAt { get; set; }
        public string CreatedBy { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Brand Studio's weekly plan: two posts a week for every platform, and a one-minute video script for the doctor.
    /// Both are kept as JSON in the organisation's settings (a year of them is small), like Google posts.
    /// </summary>
    public class BrandPlanService
    {
        public const string PostsKey = "brand.weekly", ScriptsKey = "brand.scripts";
        public const string HubTopic = "Brand week";
        public static readonly string[] VideoPlatforms = { "instagram", "facebook", "youtube", "snapchat", "sharechat", "wachannel" };
        public static readonly string[] Themes = { "trust", "fear", "family", "dignity", "hope", "habit", "myth" };
        public static readonly string[] Langs = { "hi", "hinglish", "en", "bn", "ur" };
        /// <summary>How alike two topics can be before the newer one is flagged as a repeat.</summary>
        public const double Repeat = 0.45;
        /// <summary>Words a minute the doctor speaks at, for the script's length.</summary>
        public const int WordsPerMinute = 140;

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly IAppSettings _settings;
        private readonly IMarketingDbContext _db;

        public BrandPlanService(IAppSettings settings, IMarketingDbContext db) { _settings = settings; _db = db; }

        // ───────────────────────────── Storage ─────────────────────────────

        private List<T> Load<T>(string key)
        {
            var raw = _settings.Get(key);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<T>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }

        private static string Cutoff => IstClock.NowIst.AddMonths(-12).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public List<WeekPost> Posts() => Load<WeekPost>(PostsKey);
        public List<VideoScript> Scripts() => Load<VideoScript>(ScriptsKey);

        public async Task SavePostsAsync(List<WeekPost> posts, string by, CancellationToken ct)
        {
            var keep = posts.Where(p => string.CompareOrdinal(p.Day, Cutoff) >= 0).OrderBy(p => p.Day).ThenBy(p => p.Time).ToList();
            await _settings.SetAsync(new Dictionary<string, string?> { [PostsKey] = JsonSerializer.Serialize(keep, Json) }, Array.Empty<string>(), by, ct);
        }

        public async Task SaveScriptsAsync(List<VideoScript> scripts, string by, CancellationToken ct)
        {
            var keep = scripts.Where(s => string.CompareOrdinal(s.Day, Cutoff) >= 0).OrderBy(s => s.Day).ToList();
            await _settings.SetAsync(new Dictionary<string, string?> { [ScriptsKey] = JsonSerializer.Serialize(keep, Json) }, Array.Empty<string>(), by, ct);
        }

        // ───────────────────────────── Rules ─────────────────────────────

        public static bool IsDay(string? d) => DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        public static bool IsTime(string? t) => t != null && Regex.IsMatch(t, @"^([01]\d|2[0-3]):[0-5]\d$");

        /// <summary>The Monday of the week a day falls in.</summary>
        public static string WeekOf(string day)
        {
            var d = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            return d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static DateTime? WhenUtc(string day, string time)
        {
            if (!DateTime.TryParseExact($"{day} {time}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
            return DateTime.SpecifyKind(local - IstClock.Offset, DateTimeKind.Utc);
        }

        public static int Words(string text) => Regex.Matches(text ?? "", @"\S+").Count;

        /// <summary>Seconds the doctor takes to say the hook, the script and the close.</summary>
        public static int Seconds(VideoScript s) => (int)Math.Round((Words(s.Hook) + Words(s.Script) + Words(s.Close)) * 60.0 / WordsPerMinute);

        public sealed record Similar(Guid Id, string Day, string Topic, string Kind, double Score);

        /// <summary>Earlier posts and scripts about the same thing as <paramref name="text"/>, most alike first.</summary>
        public List<Similar> SimilarTo(string text, Guid? except = null)
        {
            var hits = new List<Similar>();
            foreach (var p in Posts().Where(p => p.Id != except && p.Status != "skipped"))
            {
                var score = BrandRules.Alike(text, p.Topic + " " + p.Title + " " + p.Search);
                if (score >= Repeat) hits.Add(new(p.Id, p.Day, p.Topic, "post", Math.Round(score, 2)));
            }
            foreach (var s in Scripts().Where(s => s.Id != except && s.Status != "skipped"))
            {
                var score = Math.Max(BrandRules.Alike(text, s.Topic + " " + s.Hook), BrandRules.Alike(text, s.Topic));
                if (score >= Repeat) hits.Add(new(s.Id, s.Day, s.Topic, "video", Math.Round(score, 2)));
            }
            return hits.OrderByDescending(h => h.Score).Take(5).ToList();
        }

        /// <summary>Each ticked channel once, in Brand Studio's order, with its text trimmed to the channel's limit.</summary>
        public static List<BrandRules.Channel> CleanChannels(IEnumerable<BrandRules.Channel>? list)
        {
            var l = (list ?? Enumerable.Empty<BrandRules.Channel>()).Where(c => BrandRules.IsChannel(c.Platform)).GroupBy(c => c.Platform).Select(g => g.Last()).ToList();
            foreach (var c in l)
            {
                var max = BrandRules.Channels.First(x => x.Key == c.Platform).Max;
                c.Text = (c.Text ?? "").Trim();
                if (c.Text.Length > max) c.Text = c.Text[..max];
            }
            return l.OrderBy(c => Array.FindIndex(BrandRules.Channels, x => x.Key == c.Platform)).ToList();
        }

        public static List<BrandRules.Flag> Flags(WeekPost p) =>
            BrandRules.NmcFlags(p.Title + "\n" + string.Join("\n", p.Points) + "\n" + string.Join("\n", p.Channels.Where(c => c.On).Select(c => c.Text)));

        public static List<BrandRules.Flag> Flags(VideoScript s) => BrandRules.NmcFlags(s.Hook + "\n" + s.Script + "\n" + s.Close + "\n" + s.Caption);

        // ───────────────────────────── Results ─────────────────────────────

        public sealed record PlatformResult(string Platform, string Status, string? Url, DateTime? At, int? Views, int? Likes, int? Comments, int? Shares, int Leads, int Booked, Guid? TargetId, string? Mode);

        /// <summary>
        /// Where each post went and what it brought: Social → Publish's own record for the platforms it handles (with the
        /// leads its tracked links brought), and the team's marks for the rest. Keyed by post.
        /// </summary>
        public async Task<Dictionary<Guid, List<PlatformResult>>> ResultsAsync(IEnumerable<WeekPost> posts, CancellationToken ct)
        {
            var list = posts.ToList();
            var hubIds = list.Where(p => p.HubPostId != null).Select(p => p.HubPostId!.Value).ToList();
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => hubIds.Contains(t.PostId)).ToListAsync(ct);
            var linkIds = targets.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).ToList();
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => t.LinkId != null && linkIds.Contains(t.LinkId.Value)).Select(t => new { t.LinkId, t.LeadId }).ToListAsync(ct);
            var leadIds = touches.Select(t => t.LeadId).Distinct().ToList();
            var came = (await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id) && (l.Status == "arrived" || l.Status == "admitted")).Select(l => l.Id).ToListAsync(ct)).ToHashSet();

            var map = new Dictionary<Guid, List<PlatformResult>>();
            foreach (var p in list)
            {
                var rows = new List<PlatformResult>();
                var mine = p.HubPostId == null ? new List<SocialHubTarget>() : targets.Where(t => t.PostId == p.HubPostId).ToList();
                foreach (var c in p.Channels.Where(c => c.On && c.Text.Length > 0))
                {
                    var t = mine.FirstOrDefault(x => x.Platform == c.Platform);
                    var m = p.Marks.FirstOrDefault(x => x.Platform == c.Platform);
                    var leads = t?.LinkId == null ? new List<Guid>() : touches.Where(x => x.LinkId == t.LinkId).Select(x => x.LeadId).Distinct().ToList();
                    var status = t?.Status == "posted" || m != null ? "posted" : t?.Status ?? "ready";
                    rows.Add(new(c.Platform, status, t?.Url ?? m?.Url, t?.PostedAt ?? m?.At, m?.Views, m?.Likes, m?.Comments, m?.Shares, leads.Count, leads.Count(came.Contains), t?.Id, t?.Mode));
                }
                map[p.Id] = rows;
            }
            return map;
        }
    }
}
