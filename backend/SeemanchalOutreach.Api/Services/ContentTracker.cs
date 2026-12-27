using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The Content tracker on Today: every piece of the week (Brand Studio posts, the doctor's video scripts and videos,
    /// WhatsApp broadcasts, Google posts and hand tasks) in one grid of eight platform columns, each cell posted, scheduled,
    /// due today, late, ready, being written or not needed, with who marked it: a person, NexMarket itself or Claude.
    /// </summary>
    public class ContentTracker
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        /// <summary>The eight columns (decided 27 Dec 2026) and the platform keys each one holds.</summary>
        public static readonly (string Key, string Label, string[] Platforms)[] Columns =
        {
            ("instagram", "Instagram", new[] { "instagram" }),
            ("facebook", "Facebook", new[] { "facebook" }),
            ("youtube", "YouTube", new[] { "youtube" }),
            ("x", "X", new[] { "x" }),
            ("linkedin", "LinkedIn", new[] { "linkedin" }),
            ("google", "Google", new[] { "gbp" }),
            ("whatsapp", "WhatsApp", new[] { "wachannel", "wastatus", "whatsapp" }),
            ("others", "Others", new[] { "snapchat", "sharechat", "substack", "quora", "reddit", "practo", "justdial" }),
        };

        /// <summary>Platforms the tracker knows, with their names.</summary>
        public static readonly Dictionary<string, string> PlatformLabels = new()
        {
            ["instagram"] = "Instagram", ["facebook"] = "Facebook", ["youtube"] = "YouTube", ["x"] = "X", ["linkedin"] = "LinkedIn",
            ["gbp"] = "Google profile", ["wachannel"] = "WhatsApp Channel", ["wastatus"] = "WhatsApp Status", ["whatsapp"] = "WhatsApp broadcast",
            ["snapchat"] = "Snapchat", ["sharechat"] = "ShareChat", ["substack"] = "Substack", ["quora"] = "Quora", ["reddit"] = "Reddit",
            ["practo"] = "Practo", ["justdial"] = "Justdial",
        };

        public static string? ColumnOf(string platform) => Columns.FirstOrDefault(c => c.Platforms.Contains(platform)).Key;

        public static readonly string[] TaskKinds = { "shoot", "post", "reel", "camp", "print", "other" };

        /// <summary>posted | scheduled | due | late | ready | writing | failed (a cell's state, most urgent last in this list's order of display).</summary>
        public sealed class Part
        {
            public string Platform { get; set; } = "";
            public string Label { get; set; } = "";
            public string State { get; set; } = "ready";
            public string? Url { get; set; }
            public string? By { get; set; }
            public string? Via { get; set; }
            public DateTime? At { get; set; }
            /// <summary>Whether a person can mark it here (a post, a script or a task; not a broadcast or a Google post).</summary>
            public bool Markable { get; set; }
        }

        public sealed class Cell
        {
            public string Column { get; set; } = "";
            public string State { get; set; } = "none";
            public string? Note { get; set; }
            public List<Part> Parts { get; set; } = new();
        }

        public sealed class Step
        {
            public string Key { get; set; } = "";
            public string Label { get; set; } = "";
            public bool Done { get; set; }
            public bool Late { get; set; }
            public DateTime? At { get; set; }
        }

        public sealed class Row
        {
            /// <summary>post | script | video | broadcast | gpost | task</summary>
            public string Source { get; set; } = "";
            public string Id { get; set; } = "";
            public string Kind { get; set; } = "";
            public string Title { get; set; } = "";
            public string Day { get; set; } = "";
            public string? Time { get; set; }
            public DateTime DueAt { get; set; }
            public string? Owner { get; set; }
            public string? OwnerName { get; set; }
            /// <summary>done | late | due | upcoming | writing | skipped: the row as a whole.</summary>
            public string State { get; set; } = "upcoming";
            public string Href { get; set; } = "";
            public List<Step> Steps { get; set; } = new();
            public List<Cell> Cells { get; set; } = new();
        }

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;

        public ContentTracker(IMarketingDbContext db, IAppSettings settings) { _db = db; _settings = settings; }

        public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

        public static DateTime DueUtc(string day, string? time)
        {
            var d = DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var x) ? x : DateOnly.FromDateTime(IstClock.NowIst);
            var t = TimeOnly.TryParseExact(time ?? "", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var tt) ? tt : new TimeOnly(18, 30);
            return DateTime.SpecifyKind(d.ToDateTime(t) - IstClock.Offset, DateTimeKind.Utc);
        }

        /// <summary>A platform not yet out, by its due time: late once the time passed, due on the day, else ready.</summary>
        public static string Timing(DateTime dueUtc, DateTime nowUtc)
        {
            if (nowUtc > dueUtc) return "late";
            var dueDay = DateOnly.FromDateTime(dueUtc + IstClock.Offset);
            var today = DateOnly.FromDateTime(nowUtc + IstClock.Offset);
            return dueDay == today ? "due" : "ready";
        }

        private static readonly string[] Urgency = { "late", "failed", "due", "writing", "ready", "scheduled", "posted" };

        /// <summary>One cell from its parts: posted only when every part is; otherwise its most urgent part.</summary>
        public static Cell CellOf(string column, List<Part> parts)
        {
            var c = new Cell { Column = column, Parts = parts };
            if (parts.Count == 0) { c.State = "none"; return c; }
            if (parts.All(p => p.State == "posted")) { c.State = "posted"; }
            else c.State = Urgency.First(u => parts.Any(p => p.State == u));
            var posted = parts.Count(p => p.State == "posted");
            if (parts.Count > 1) c.Note = $"{posted} of {parts.Count} out";
            else if (parts[0].State == "posted") c.Note = parts[0].Via == "claude" ? "by Claude" : parts[0].Via == "system" ? "by NexMarket" : parts[0].By;
            return c;
        }

        public static List<Cell> Cells(IEnumerable<Part> parts)
        {
            var list = parts.ToList();
            return Columns.Select(col => CellOf(col.Key, list.Where(p => col.Platforms.Contains(p.Platform)).ToList())).ToList();
        }

        /// <summary>The row as a whole, from its cells (or, for a task with no platforms, from its own done mark).</summary>
        public static string RowState(Row r, DateTime nowUtc)
        {
            var states = r.Cells.Where(c => c.State != "none").Select(c => c.State).ToList();
            if (states.Count == 0) return r.State;
            if (states.All(s => s == "posted" || s == "scheduled")) return "done";
            if (states.Contains("late") || states.Contains("failed")) return "late";
            if (states.Contains("due")) return "due";
            if (states.All(s => s == "writing" || s == "posted" || s == "scheduled")) return "writing";
            return "upcoming";
        }

        private static List<T> Load<T>(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<T>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }

        public static List<string> PlatformsOf(ContentTask t) => Load<string>(t.PlatformsJson).Where(p => PlatformLabels.ContainsKey(p)).Distinct().ToList();
        public static List<PubMark> MarksOf(ContentTask t) => Load<PubMark>(t.MarksJson);
        public static void SetMarks(ContentTask t, List<PubMark> marks) => t.MarksJson = JsonSerializer.Serialize(marks, Json);

        private static Part MarkPart(string platform, PubMark? m, string pending, bool markable) => new()
        {
            Platform = platform, Label = PlatformLabels.GetValueOrDefault(platform, platform), Markable = markable,
            State = m != null ? "posted" : pending, Url = m?.Url, By = m?.By, Via = m?.Via, At = m?.At,
        };

        /// <summary>The week from Monday <paramref name="monday"/>, plus anything earlier still late (up to 14 days back).</summary>
        public async Task<List<Row>> WeekAsync(DateOnly monday, DateTime nowUtc, CancellationToken ct)
        {
            var sunday = monday.AddDays(6);
            var thisWeek = WeekStart(DateOnly.FromDateTime(nowUtc + IstClock.Offset)) == monday;
            var lateFrom = thisWeek ? monday.AddDays(-14) : monday;
            string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool InWeek(string day, bool orLate) => string.CompareOrdinal(day, D(orLate ? lateFrom : monday)) >= 0 && string.CompareOrdinal(day, D(sunday)) <= 0;
            var rows = new List<Row>();

            // Brand Studio posts.
            var posts = Load<WeekPost>(_settings.Get(BrandPlanService.PostsKey)).Where(p => p.Status != "skipped" && InWeek(p.Day, true)).ToList();
            var hubIds = posts.Where(p => p.HubPostId != null).Select(p => p.HubPostId!.Value).ToList();
            var hubs = await _db.SocialHubPosts.AsNoTracking().Where(h => hubIds.Contains(h.Id)).ToDictionaryAsync(h => h.Id, ct);
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => hubIds.Contains(t.PostId)).ToListAsync(ct);
            foreach (var p in posts)
            {
                var due = DueUtc(p.Day, p.Time);
                var approved = p.Status is "approved" or "scheduled" or "out";
                var hub = p.HubPostId == null ? null : hubs.GetValueOrDefault(p.HubPostId.Value);
                var parts = new List<Part>();
                foreach (var ch in p.Channels.Where(c => c.On && c.Text.Length > 0 && ColumnOf(c.Platform) != null))
                {
                    var m = p.Marks.FirstOrDefault(x => x.Platform == ch.Platform);
                    var t = targets.FirstOrDefault(x => x.PostId == p.HubPostId && x.Platform == ch.Platform);
                    Part part;
                    if (m != null) part = MarkPart(ch.Platform, m, "posted", approved);
                    else if (t?.Status == "posted") part = new Part { Platform = ch.Platform, Label = PlatformLabels.GetValueOrDefault(ch.Platform, ch.Platform), State = "posted", Url = t.Url, At = t.PostedAt, By = t.PostedBy, Via = t.Mode == "direct" ? "system" : null };
                    else if (!approved) part = MarkPart(ch.Platform, null, "writing", false);
                    else if (t?.Status == "failed") part = MarkPart(ch.Platform, null, "failed", true);
                    else if (t != null && t.Mode == "direct" && hub?.Status == "scheduled" && hub.ScheduledAt > nowUtc) part = MarkPart(ch.Platform, null, "scheduled", true);
                    else part = MarkPart(ch.Platform, null, Timing(due, nowUtc), true);
                    parts.Add(part);
                }
                var row = new Row
                {
                    Source = "post", Id = p.Id.ToString(), Kind = "Post", Title = string.IsNullOrWhiteSpace(p.Topic) ? p.Title : p.Topic, Day = p.Day, Time = p.Time,
                    DueAt = due, Owner = p.CreatedBy, Href = "/admin/brand?tab=week", Cells = Cells(parts),
                    Steps = new()
                    {
                        new Step { Key = "written", Label = "Written", Done = p.Status != "draft" },
                        new Step { Key = "approved", Label = "Approved by the doctor", Done = approved, At = p.ApprovedAt },
                        new Step { Key = "posted", Label = "Posted everywhere", Done = parts.Count > 0 && parts.All(x => x.State == "posted") },
                    },
                };
                row.State = RowState(row, nowUtc);
                if (!InWeek(p.Day, false) && row.State != "late") continue;
                rows.Add(row);
            }

            // The doctor's video scripts and their videos.
            var scripts = Load<VideoScript>(_settings.Get(BrandPlanService.ScriptsKey)).Where(s => s.Status != "skipped" && InWeek(s.Day, true)).ToList();
            var scriptIds = scripts.Select(s => (Guid?)s.Id).ToList();
            var fromUtc = IstClock.StartOfIstDayUtc(lateFrom);
            var toUtc = IstClock.StartOfIstDayUtc(sunday.AddDays(1));
            var videos = await _db.BrandVideos.AsNoTracking()
                .Where(v => (v.ScriptId != null && scriptIds.Contains(v.ScriptId)) || (v.ScriptId == null && v.CreatedAt >= fromUtc && v.CreatedAt < toUtc && v.Status != "deleted"))
                .Select(v => new { v.Id, v.ScriptId, v.Title, v.Status, v.ApprovedAt, v.ScheduledAt, v.CreatedAt, v.CreatedBy }).ToListAsync(ct);
            foreach (var s in scripts)
            {
                var shootDue = DueUtc(s.Day, "18:00");
                var postDue = shootDue.AddDays(2);
                var video = videos.Where(v => v.ScriptId == s.Id).OrderByDescending(v => v.CreatedAt).FirstOrDefault();
                var recorded = s.RecordedAt != null || video != null || s.Status is "recorded" or "out";
                var videoOk = video?.ApprovedAt != null || s.Status == "out" || s.Marks.Count > 0;
                var parts = BrandPlanService.VideoPlatforms.Where(pl => ColumnOf(pl) != null).Select(pl =>
                {
                    var m = s.Marks.FirstOrDefault(x => x.Platform == pl);
                    var pending = !videoOk ? (nowUtc > postDue ? "late" : "writing") : video?.ScheduledAt > nowUtc ? "scheduled" : Timing(postDue, nowUtc);
                    return MarkPart(pl, m, pending, s.Status is "approved" or "recorded" or "out");
                }).ToList();
                var shootLate = !recorded && s.Status is "approved" && nowUtc > shootDue;
                var row = new Row
                {
                    Source = "script", Id = s.Id.ToString(), Kind = "Video", Title = s.Topic, Day = s.Day, Time = "18:00", DueAt = shootDue, Owner = s.CreatedBy,
                    Href = video != null ? $"/admin/brand?tab=videos&video={video.Id}" : "/admin/brand?tab=scripts", Cells = Cells(parts),
                    Steps = new()
                    {
                        new Step { Key = "approved", Label = "Script approved by the doctor", Done = s.Status is "approved" or "recorded" or "out", At = s.ApprovedAt },
                        new Step { Key = "shot", Label = "Shot and uploaded", Done = recorded, Late = shootLate, At = s.RecordedAt ?? video?.CreatedAt },
                        new Step { Key = "edited", Label = "Edited and approved", Done = videoOk, Late = video?.Status == "failed", At = video?.ApprovedAt },
                        new Step { Key = "posted", Label = "Posted everywhere", Done = parts.All(x => x.State == "posted") },
                    },
                };
                row.State = shootLate ? "late" : RowState(row, nowUtc);
                if (!InWeek(s.Day, false) && row.State != "late") continue;
                rows.Add(row);
            }
            foreach (var v in videos.Where(v => v.ScriptId == null))
            {
                var row = new Row
                {
                    Source = "video", Id = v.Id.ToString(), Kind = "Video", Title = v.Title, Day = D(DateOnly.FromDateTime(v.CreatedAt + IstClock.Offset)),
                    DueAt = v.ScheduledAt ?? v.CreatedAt, Owner = v.CreatedBy, Href = $"/admin/brand?tab=videos&video={v.Id}", Cells = Cells(Array.Empty<Part>()),
                    State = v.Status switch { "posted" => "done", "scheduled" => "done", "failed" => "late", _ => "writing" },
                    Steps = new() { new Step { Key = "edited", Label = "Edited and approved", Done = v.ApprovedAt != null, Late = v.Status == "failed", At = v.ApprovedAt } },
                };
                rows.Add(row);
            }

            // WhatsApp broadcasts.
            var bcs = await _db.Broadcasts.AsNoTracking()
                .Where(b => b.Status != "cancelled" && ((b.ScheduledAt >= fromUtc && b.ScheduledAt < toUtc) || (b.SentAt >= IstClock.StartOfIstDayUtc(monday) && b.SentAt < toUtc)))
                .Select(b => new { b.Id, b.Title, b.Status, b.ScheduledAt, b.SentAt, b.CreatedBy, b.RecipientCount, b.SentCount, b.CreatedAt }).ToListAsync(ct);
            foreach (var b in bcs)
            {
                var at = b.SentAt ?? b.ScheduledAt ?? b.CreatedAt;
                var state = b.Status switch { "sent" => "posted", "sending" => "scheduled", "failed" => "failed", _ => at > nowUtc ? "scheduled" : "late" };
                if (!InWeek(D(DateOnly.FromDateTime(at + IstClock.Offset)), state is "late" or "failed")) continue;
                var part = new Part { Platform = "whatsapp", Label = "WhatsApp broadcast", State = state, At = b.SentAt, Via = "system", By = $"{(b.SentCount > 0 ? b.SentCount : b.RecipientCount):N0} people" };
                var row = new Row
                {
                    Source = "broadcast", Id = b.Id.ToString(), Kind = "Broadcast", Title = b.Title, Day = D(DateOnly.FromDateTime(at + IstClock.Offset)),
                    Time = (at + IstClock.Offset).ToString("HH:mm", CultureInfo.InvariantCulture), DueAt = at, Owner = b.CreatedBy, Href = "/admin/broadcasts",
                    Cells = Cells(new[] { part }),
                };
                row.State = RowState(row, nowUtc);
                rows.Add(row);
            }

            // Google posts.
            var gposts = Load<GPost>(_settings.Get(GooglePostsService.Key)).Where(g => g.Status != "skipped" && InWeek(g.Day, true)).ToList();
            foreach (var g in gposts)
            {
                var due = DueUtc(g.Day, g.Time);
                var state = g.Status switch
                {
                    "live" => "posted", "failed" => "failed", "approved" => due > nowUtc ? "scheduled" : "late",
                    _ => nowUtc > due ? "late" : "writing",
                };
                var part = new Part { Platform = "gbp", Label = "Google profile", State = state, Via = g.Status == "live" ? "system" : null };
                var row = new Row
                {
                    Source = "gpost", Id = g.Id.ToString(), Kind = "Google post", Title = string.IsNullOrWhiteSpace(g.Topic) ? g.Title : g.Topic, Day = g.Day, Time = g.Time,
                    DueAt = due, Owner = g.CreatedBy, Href = "/admin/google?tab=posts", Cells = Cells(new[] { part }),
                };
                row.State = RowState(row, nowUtc);
                if (!InWeek(g.Day, false) && row.State != "late") continue;
                rows.Add(row);
            }

            // Hand tasks.
            var tasks = await _db.ContentTasks.AsNoTracking()
                .Where(t => t.SkippedAt == null && ((t.DueAt >= IstClock.StartOfIstDayUtc(monday) && t.DueAt < toUtc) || (t.DueAt >= fromUtc && t.DueAt < toUtc && t.DoneAt == null)))
                .ToListAsync(ct);
            foreach (var t in tasks) rows.Add(TaskRow(t, nowUtc));

            var owners = rows.Select(r => r.Owner).Where(o => !string.IsNullOrEmpty(o)).Distinct().ToList();
            var names = await _db.Agents.AsNoTracking().Where(a => owners.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
            foreach (var r in rows) r.OwnerName = r.Owner == "claude" ? "Claude" : r.Owner != null ? names.GetValueOrDefault(r.Owner) : null;
            return rows.OrderBy(r => r.DueAt).ToList();
        }

        public static Row TaskRow(ContentTask t, DateTime nowUtc)
        {
            var marks = MarksOf(t);
            var parts = PlatformsOf(t).Select(p => MarkPart(p, marks.FirstOrDefault(m => m.Platform == p), Timing(t.DueAt, nowUtc), true)).ToList();
            var ist = t.DueAt + IstClock.Offset;
            var row = new Row
            {
                Source = "task", Id = t.Id.ToString(), Kind = char.ToUpperInvariant(t.Kind[0]) + t.Kind[1..], Title = t.Title,
                Day = ist.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Time = ist.ToString("HH:mm", CultureInfo.InvariantCulture), DueAt = t.DueAt,
                Owner = t.Owner, Href = "/admin/work?v=content", Cells = Cells(parts),
                State = t.DoneAt != null ? "done" : Timing(t.DueAt, nowUtc) switch { "late" => "late", "due" => "due", _ => "upcoming" },
                Steps = new() { new Step { Key = "done", Label = t.Kind == "shoot" ? "Shot and uploaded" : "Done", Done = t.DoneAt != null, At = t.DoneAt, Late = t.DoneAt == null && nowUtc > t.DueAt } },
            };
            if (parts.Count > 0 && t.DoneAt == null) row.State = RowState(row, nowUtc);
            return row;
        }

        /// <summary>The counts on the tiles: cells by state, and rows with no platforms (a shoot) by their own state.</summary>
        public static Dictionary<string, int> Counts(IEnumerable<Row> rows)
        {
            var list = rows.ToList();
            var cells = list.SelectMany(r => r.Cells).Where(c => c.State != "none").ToList();
            int Rows(string s) => list.Count(r => r.Cells.All(c => c.State == "none") && r.State == s);
            return new Dictionary<string, int>
            {
                ["posted"] = cells.Count(c => c.State == "posted") + Rows("done"),
                ["scheduled"] = cells.Count(c => c.State == "scheduled"),
                ["due"] = cells.Count(c => c.State == "due") + Rows("due"),
                ["late"] = cells.Count(c => c.State is "late" or "failed") + Rows("late"),
                ["ready"] = cells.Count(c => c.State is "ready" or "writing") + Rows("upcoming") + Rows("writing"),
            };
        }

        /// <summary>Plain lines naming what is late: "Monday's post isn't on LinkedIn yet".</summary>
        public static List<string> LateLines(IEnumerable<Row> rows)
        {
            var lines = new List<string>();
            foreach (var r in rows)
            {
                var day = DateOnly.ParseExact(r.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("dddd", CultureInfo.InvariantCulture);
                var lateCols = r.Cells.Where(c => c.State is "late" or "failed").Select(c => Columns.First(x => x.Key == c.Column).Label).ToList();
                var lateStep = r.Steps.FirstOrDefault(s => s.Late);
                if (lateStep != null && lateCols.Count == 0) lines.Add($"{day}'s {r.Kind.ToLowerInvariant()} \"{Short(r.Title)}\": {lateStep.Label.ToLowerInvariant()} is late");
                else if (lateCols.Count > 0) lines.Add($"{day}'s {r.Kind.ToLowerInvariant()} \"{Short(r.Title)}\" isn't out on {string.Join(", ", lateCols)} yet");
                else if (r.State == "late") lines.Add($"{day}'s {r.Kind.ToLowerInvariant()} \"{Short(r.Title)}\" is late");
            }
            return lines;
        }

        private static string Short(string s) => s.Length > 50 ? s[..50].TrimEnd() + "…" : s;
    }
}

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// At 7 pm India time, once a day: each owner gets one message with their late and due content and tomorrow's hand
    /// tasks (decided 27 Dec 2026: the owner only). Also makes next week's copy of a task set to repeat weekly.
    /// </summary>
    public class ContentReminders : BackgroundService
    {
        public const string SentKey = "content.remindedOn";
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ContentReminders> _log;
        private readonly OrgDirectory _orgs;
        public ContentReminders(IServiceScopeFactory scopes, ILogger<ContentReminders> log, OrgDirectory orgs) { _scopes = scopes; _log = log; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        var sp = scope.ServiceProvider;
                        var db = sp.GetRequiredService<IMarketingDbContext>();
                        await RepeatAsync(db, DateTime.UtcNow, stoppingToken);
                        var settings = sp.GetRequiredService<IAppSettings>();
                        var now = IstClock.NowIst;
                        var today = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                        if (now.Hour < 19 || now.Hour >= 22 || settings.Get(SentKey) == today) return;
                        await settings.SetAsync(new Dictionary<string, string?> { [SentKey] = today }, Array.Empty<string>(), "system", stoppingToken);
                        var tracker = sp.GetRequiredService<ContentTracker>();
                        var day = DateOnly.FromDateTime(now);
                        var rows = await tracker.WeekAsync(ContentTracker.WeekStart(day), DateTime.UtcNow, stoppingToken);
                        if (day.DayOfWeek == DayOfWeek.Sunday) rows.AddRange(await tracker.WeekAsync(ContentTracker.WeekStart(day.AddDays(1)), DateTime.UtcNow, stoppingToken));
                        var tomorrowTasks = await db.ContentTasks.AsNoTracking()
                            .Where(t => t.Remind && t.DoneAt == null && t.SkippedAt == null && t.DueAt >= IstClock.StartOfIstDayUtc(day.AddDays(1)) && t.DueAt < IstClock.StartOfIstDayUtc(day.AddDays(2)))
                            .Select(t => t.Id.ToString()).ToListAsync(stoppingToken);
                        var notifier = sp.GetRequiredService<INotifier>();
                        foreach (var d in Digests(rows, tomorrowTasks)) notifier.Notify(new NotifyJob { To = new() { d.Owner }, Kind = "content", Title = d.Title, Body = d.Body, Link = "/admin/work?v=content" });
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Content reminders failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }

        public sealed record Digest(string Owner, string Title, string Body);

        /// <summary>One message per owner: late, due today, and tomorrow's tasks. Claude and NexMarket's own work get none.</summary>
        public static List<Digest> Digests(IEnumerable<ContentTracker.Row> rows, ICollection<string> tomorrowTaskIds)
        {
            var list = rows.Where(r => !string.IsNullOrEmpty(r.Owner) && r.Owner is not ("claude" or "system")).GroupBy(r => r.Id).Select(g => g.First()).ToList();
            var result = new List<Digest>();
            foreach (var g in list.GroupBy(r => r.Owner!))
            {
                var late = g.Where(r => r.State == "late").ToList();
                var due = g.Where(r => r.State == "due").ToList();
                var tomorrow = g.Where(r => r.Source == "task" && tomorrowTaskIds.Contains(r.Id)).ToList();
                if (late.Count + due.Count + tomorrow.Count == 0) continue;
                var parts = new List<string>();
                if (late.Count > 0) parts.Add($"{late.Count} late");
                if (due.Count > 0) parts.Add($"{due.Count} still to post today");
                if (tomorrow.Count > 0) parts.Add($"{tomorrow.Count} for tomorrow");
                var lines = ContentTracker.LateLines(late).Take(3)
                    .Concat(due.Take(2).Select(r => $"Today: {r.Title}")).Concat(tomorrow.Take(2).Select(r => $"Tomorrow {r.Time}: {r.Title}")).ToList();
                result.Add(new Digest(g.Key, "Content: " + string.Join(", ", parts), string.Join(" · ", lines)));
            }
            return result;
        }

        /// <summary>For a task set to repeat weekly, makes next week's copy once this one's day has come.</summary>
        public static async Task<int> RepeatAsync(IMarketingDbContext db, DateTime nowUtc, CancellationToken ct)
        {
            var due = await db.ContentTasks.Where(t => t.RepeatWeekly && t.SkippedAt == null && t.DueAt <= nowUtc.AddDays(1)).ToListAsync(ct);
            if (due.Count == 0) return 0;
            var ids = due.Select(t => (Guid?)t.Id).ToList();
            var made = (await db.ContentTasks.AsNoTracking().Where(t => ids.Contains(t.RepeatOf)).Select(t => t.RepeatOf).ToListAsync(ct)).ToHashSet();
            var n = 0;
            foreach (var t in due.Where(t => !made.Contains(t.Id)))
            {
                db.ContentTasks.Add(new ContentTask
                {
                    Kind = t.Kind, Title = t.Title, Note = t.Note, DueAt = t.DueAt.AddDays(7), Owner = t.Owner, PlatformsJson = t.PlatformsJson,
                    Remind = t.Remind, RepeatWeekly = true, RepeatOf = t.Id, CreatedBy = t.CreatedBy,
                });
                n++;
            }
            if (n > 0) await db.SaveChangesAsync(ct);
            return n;
        }
    }
}
