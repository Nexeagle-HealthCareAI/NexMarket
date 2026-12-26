using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    // ───────────────────────────── Scorecard ─────────────────────────────

    public sealed record FunnelRow(string Source, string Label, int Leads, int Replied, int Booked, int Arrived, int Admitted);
    public sealed record PeriodFigures(
        string From, string To, int Leads, int Replied, int Booked, int Arrived, int Admitted,
        double? MedianReplyMinutes, double? RepliedIn15Share, int VisitsDue, int VisitsCame, List<FunnelRow> BySource);
    public sealed record CallbackFigures(int Open, int Late, int DoneInPeriod, double? MedianHoursLate, List<OwnerLate> LateByOwner);
    public sealed record OwnerLate(string Who, int Late);
    public sealed record SpendFigures(decimal? GoogleAds, decimal? Meta, int AdPatients, decimal? CostPerAdPatient, string? Note);
    public sealed record Leak(string Area, string Text, int Count, int Weight);
    public sealed record Scorecard(PeriodFigures Now, PeriodFigures Before, CallbackFigures Callbacks, SpendFigures Spend, int ChatsUnanswered, List<Leak> Leaks, string Note);

    // ───────────────────────────── Playbooks and ledger ─────────────────────────────

    /// <summary>One version of a playbook. Claude or the team proposes; a person (not Claude) approves, rejects or rolls back.</summary>
    public sealed class PlaybookVersion
    {
        public int N { get; set; }
        public string Text { get; set; } = "";
        public string Why { get; set; } = "";
        /// <summary>proposed | active | retired | rejected</summary>
        public string Status { get; set; } = "proposed";
        public string By { get; set; } = "";
        public string Via { get; set; } = "crm";
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
    }

    /// <summary>Written instructions an automated job follows (how to reply on WhatsApp, how to reply to reviews, SEO rules…).
    /// The jobs read the active version every run, so a change approved here takes effect on the next run.</summary>
    public sealed class Playbook
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Area { get; set; } = "";
        public List<PlaybookVersion> Versions { get; set; } = new();
        public PlaybookVersion? Active => Versions.Where(v => v.Status == "active").OrderByDescending(v => v.N).FirstOrDefault();
        public PlaybookVersion? Proposed => Versions.Where(v => v.Status == "proposed").OrderByDescending(v => v.N).FirstOrDefault();
    }

    /// <summary>A line in the improvement ledger: a lesson learnt, or a change made with the figure it should move and when to look again.</summary>
    public sealed class LedgerEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateTime At { get; set; } = DateTime.UtcNow;
        /// <summary>whatsapp | callbacks | ads | seo | reviews | content | system</summary>
        public string Area { get; set; } = "";
        /// <summary>lesson | change | experiment</summary>
        public string Kind { get; set; } = "lesson";
        public string Title { get; set; } = "";
        public string? Detail { get; set; }
        /// <summary>Where it came from: a chat, a staff correction, a report, the scorecard…</summary>
        public string? Source { get; set; }
        /// <summary>For a change or experiment: the figure it should move, its value before, and the day to look again.</summary>
        public string? Metric { get; set; }
        public string? Before { get; set; }
        public string? After { get; set; }
        public string? CheckOn { get; set; }
        /// <summary>open | kept | reverted | noted</summary>
        public string Status { get; set; } = "open";
        public string? Result { get; set; }
        public string By { get; set; } = "";
        public string Via { get; set; } = "crm";
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary>
    /// Daily self-improvement for NexMarket's automated marketing: a scorecard measured on patients who came (not leads or replies),
    /// playbooks the jobs follow (versioned; changes proposed by Claude go live only when a person approves them), and a ledger of
    /// lessons and changes with the figure each should move and when to check it, so each change is kept or reverted on evidence.
    /// </summary>
    public class Improve
    {
        public const string PlaybooksKey = "improve.playbooks";
        public const string LedgerKey = "improve.ledger";
        public static readonly string[] Areas = { "whatsapp", "callbacks", "ads", "seo", "reviews", "content", "system" };
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly MetaService _meta;
        private readonly ILogger<Improve> _log;
        public Improve(IMarketingDbContext db, IAppSettings app, MetaService meta, ILogger<Improve> log) { _db = db; _app = app; _meta = meta; _log = log; }

        private static DateTime Utc(DateOnly istDay) => DateTime.SpecifyKind(istDay.ToDateTime(TimeOnly.MinValue) - IstClock.Offset, DateTimeKind.Utc);
        private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public static bool Booked(string s) => s is "appointment" or "arrived" or "admitted";
        public static bool Came(string s) => s is "arrived" or "admitted";

        public static double? Median(IEnumerable<double> xs)
        {
            var l = xs.OrderBy(x => x).ToList();
            if (l.Count == 0) return null;
            return l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2;
        }

        public sealed record LeadRow(string Source, string Status, DateTime CreatedAt, DateTime? FirstResponseAt, DateOnly? VisitOn);

        /// <summary>The funnel for leads that came in on these days (a cohort: their status today).</summary>
        public static PeriodFigures Figures(IReadOnlyList<LeadRow> leads, DateOnly from, DateOnly to, IReadOnlyList<LeadRow>? visits = null)
        {
            var mins = leads.Where(l => l.FirstResponseAt != null).Select(l => Math.Max(0, (l.FirstResponseAt!.Value - l.CreatedAt).TotalMinutes)).ToList();
            var v = visits ?? Array.Empty<LeadRow>();
            return new PeriodFigures(D(from), D(to), leads.Count, mins.Count,
                leads.Count(l => Booked(l.Status)), leads.Count(l => Came(l.Status)), leads.Count(l => l.Status == "admitted"),
                Median(mins) is double m ? Math.Round(m) : null,
                leads.Count > 0 ? Math.Round((double)mins.Count(x => x <= 15) / leads.Count, 2) : null,
                v.Count, v.Count(x => Came(x.Status)),
                leads.GroupBy(l => l.Source).Select(g => new FunnelRow(g.Key, LeadInbox.SourceLabel(g.Key), g.Count(), g.Count(x => x.FirstResponseAt != null),
                    g.Count(x => Booked(x.Status)), g.Count(x => Came(x.Status)), g.Count(x => x.Status == "admitted"))).OrderByDescending(x => x.Leads).ToList());
        }

        /// <summary>Where patients are being lost, biggest first. Plain rules over the figures; each line is something a person can act on.</summary>
        public static List<Leak> Leaks(PeriodFigures now, CallbackFigures cb, SpendFigures spend, int chatsUnanswered)
        {
            var list = new List<Leak>();
            if (cb.Late > 0)
                list.Add(new("callbacks", $"{cb.Late} call backs are late" + (cb.LateByOwner.Count > 0 ? $" ({string.Join(", ", cb.LateByOwner.Take(3).Select(x => $"{x.Who} {x.Late}"))})" : "") + ". People told \"the team will call\" and nobody did.", cb.Late, 90));
            var unreplied = now.Leads - now.Replied;
            if (unreplied > 0) list.Add(new("whatsapp", $"{unreplied} of {now.Leads} new leads got no reply at all.", unreplied, 85));
            if (chatsUnanswered > 0) list.Add(new("whatsapp", $"{chatsUnanswered} WhatsApp chats wrote last and are waiting for an answer.", chatsUnanswered, 80));
            if (now.MedianReplyMinutes is double mr && mr > 15) list.Add(new("whatsapp", $"Half of new leads waited more than {mr:0} minutes for the first reply (aim: 15).", (int)mr, 60));
            var noShow = now.VisitsDue - now.VisitsCame;
            if (noShow > 0) list.Add(new("visits", $"{noShow} of {now.VisitsDue} booked visits in these days didn't come.", noShow, 75));
            foreach (var s in now.BySource.Where(s => s.Leads >= 10 && s.Arrived * 20 < s.Leads))
                list.Add(new(s.Source == "ad" ? "ads" : "leads", $"{s.Label}: {s.Leads} leads, {s.Booked} booked, {s.Arrived} came.", s.Leads - s.Arrived, s.Source == "ad" ? 70 : 50));
            if (spend.CostPerAdPatient is decimal cpp) list.Add(new("ads", $"Ads cost ₹{cpp:0} for each patient who came.", (int)cpp, 40));
            else if ((spend.GoogleAds ?? 0) + (spend.Meta ?? 0) > 0 && spend.AdPatients == 0) list.Add(new("ads", $"₹{(spend.GoogleAds ?? 0) + (spend.Meta ?? 0):0} spent on ads and no patient from ads came yet.", 1, 72));
            return list.OrderByDescending(l => l.Weight).ToList();
        }

        public async Task<Scorecard> ScorecardAsync(int days, CancellationToken ct)
        {
            days = Math.Clamp(days, 1, 90);
            var to = AttendanceService.TodayIst.AddDays(-1);
            var from = to.AddDays(1 - days);
            var pTo = from.AddDays(-1);
            var pFrom = pTo.AddDays(1 - days);
            var rows = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= Utc(pFrom) && l.CreatedAt < Utc(to.AddDays(1)))
                .Select(l => new LeadRow(l.Source, l.Status, l.CreatedAt, l.FirstResponseAt, l.VisitOn)).ToListAsync(ct);
            var visits = await _db.Leads.AsNoTracking().Where(l => l.VisitOn != null && l.VisitOn >= pFrom && l.VisitOn <= to)
                .Select(l => new LeadRow(l.Source, l.Status, l.CreatedAt, l.FirstResponseAt, l.VisitOn)).ToListAsync(ct);
            var now = Figures(rows.Where(r => r.CreatedAt >= Utc(from)).ToList(), from, to, visits.Where(v => v.VisitOn >= from).ToList());
            var before = Figures(rows.Where(r => r.CreatedAt < Utc(from)).ToList(), pFrom, pTo, visits.Where(v => v.VisitOn < from).ToList());

            var utcNow = DateTime.UtcNow;
            var open = await _db.Callbacks.AsNoTracking().Where(c => c.Status == "open").Select(c => new { c.DueAt, c.AssignedTo }).ToListAsync(ct);
            var done = await _db.Callbacks.AsNoTracking().Where(c => c.DoneAt != null && c.DoneAt >= Utc(from) && c.DoneAt < Utc(to.AddDays(1)))
                .Select(c => new { c.DueAt, DoneAt = c.DoneAt!.Value }).ToListAsync(ct);
            var lateOpen = open.Where(c => c.DueAt < utcNow).ToList();
            var ownerIds = lateOpen.Select(c => c.AssignedTo).Where(x => x != null).Distinct().ToList();
            var names = await _db.Agents.AsNoTracking().Where(a => ownerIds.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
            var cb = new CallbackFigures(open.Count, lateOpen.Count, done.Count,
                Median(done.Select(d => Math.Max(0, (d.DoneAt - d.DueAt).TotalHours))) is double mh ? Math.Round(mh, 1) : null,
                lateOpen.GroupBy(c => c.AssignedTo == null ? "Nobody" : names.GetValueOrDefault(c.AssignedTo, c.AssignedTo)).Select(g => new OwnerLate(g.Key, g.Count())).OrderByDescending(x => x.Late).ToList());

            decimal? google = null, meta = null; string? note = null;
            var g = await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "google_ads" && m.Dimension == "" && m.Metric == "cost" && m.Date >= from && m.Date <= to).Select(m => m.Value).ToListAsync(ct);
            if (g.Count > 0) google = Math.Round(g.Sum());
            try
            {
                var (camps, _, err) = await _meta.AdsAsync(from, to, ct);
                if (err == null) meta = Math.Round(camps.Sum(c => c.Spend)); else note = "Meta spend: " + err;
            }
            catch (Exception ex) { _log.LogInformation(ex, "Meta spend unavailable for the scorecard"); note = "Meta spend couldn't be read."; }
            var adPatients = now.BySource.Where(s => s.Source == "ad").Sum(s => s.Arrived);
            var spent = (google ?? 0) + (meta ?? 0);
            var spend = new SpendFigures(google, meta, adPatients, adPatients > 0 && spent > 0 ? Math.Round(spent / adPatients) : null, note);

            // Chats where the person wrote last more than 30 minutes ago and the free-reply window is still open.
            var since = utcNow.AddHours(-24);
            var unanswered = await _db.Leads.AsNoTracking().CountAsync(l => !l.OptOut && l.LastInboundAt != null && l.LastInboundAt > since && l.LastInboundAt < utcNow.AddMinutes(-30)
                && !_db.WaMessages.Any(m => m.Phone == l.Phone && m.Direction == "out" && m.CreatedAt > l.LastInboundAt), ct);

            return new Scorecard(now, before, cb, spend, unanswered, Leaks(now, cb, spend, unanswered),
                $"Leads that came in from {D(from)} to {D(to)} (India time), against the {days} days before; booked, came and admitted are their status today, so the latest days keep filling in. " +
                "Visits are the booked visit days in the same dates. Call backs are as of now. Ad spend: Google Ads as synced, Meta read live.");
        }

        // ── Playbooks ──

        public List<Playbook> Playbooks()
        {
            var raw = _app.Get(PlaybooksKey);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<Playbook>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }
        private Task SavePlaybooksAsync(List<Playbook> list, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [PlaybooksKey] = JsonSerializer.Serialize(list, Json) }, Array.Empty<string>(), by, ct);

        public static string? CleanKey(string? key)
        {
            var k = (key ?? "").Trim().ToLowerInvariant();
            return System.Text.RegularExpressions.Regex.IsMatch(k, "^[a-z0-9][a-z0-9-]{1,40}$") ? k : null;
        }

        /// <summary>Adds a proposed version (replacing an earlier open proposal). The first version of a new playbook is a proposal too.</summary>
        public async Task<(Playbook? Book, string? Error)> ProposeAsync(string? key, string? title, string? area, string? text, string? why, string by, string via, CancellationToken ct)
        {
            var k = CleanKey(key);
            if (k == null) return (null, "The key is 2 to 41 letters, digits or dashes, e.g. whatsapp-replies.");
            text = (text ?? "").Trim();
            if (text.Length < 20 || text.Length > 30_000) return (null, "The playbook text must be 20 to 30,000 letters.");
            if (string.IsNullOrWhiteSpace(why)) return (null, "Say why: the evidence behind the change.");
            var list = Playbooks();
            var b = list.FirstOrDefault(x => x.Key == k);
            if (b == null)
            {
                if (string.IsNullOrWhiteSpace(title)) return (null, "A new playbook needs a title.");
                b = new Playbook { Key = k, Title = title.Trim(), Area = Areas.Contains(area) ? area! : "system" };
                list.Add(b);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(title)) b.Title = title.Trim();
                if (Areas.Contains(area)) b.Area = area!;
            }
            if (b.Active?.Text == text) return (null, "That is the same as the version in use.");
            foreach (var p in b.Versions.Where(v => v.Status == "proposed")) { p.Status = "rejected"; p.DecidedBy = by; p.DecidedAt = DateTime.UtcNow; }
            b.Versions.Add(new PlaybookVersion { N = b.Versions.Count == 0 ? 1 : b.Versions.Max(v => v.N) + 1, Text = text, Why = why.Trim(), By = by, Via = via });
            if (b.Versions.Count > 40) b.Versions = b.Versions.OrderByDescending(v => v.Status is "active" or "proposed").ThenByDescending(v => v.N).Take(40).ToList();
            await SavePlaybooksAsync(list, by, ct);
            return (b, null);
        }

        /// <summary>approve | reject | rollback (makes an earlier version the one in use).</summary>
        public async Task<string?> DecideAsync(string key, int n, string action, string by, CancellationToken ct)
        {
            var list = Playbooks();
            var b = list.FirstOrDefault(x => x.Key == key);
            var v = b?.Versions.FirstOrDefault(x => x.N == n);
            if (b == null || v == null) return "No such playbook version.";
            switch (action)
            {
                case "approve" when v.Status == "proposed":
                case "rollback" when v.Status is "retired" or "rejected":
                    foreach (var a in b.Versions.Where(x => x.Status == "active")) a.Status = "retired";
                    v.Status = "active";
                    break;
                case "reject" when v.Status == "proposed":
                    v.Status = "rejected";
                    break;
                default: return $"Can't {action} a version that is {v.Status}.";
            }
            v.DecidedBy = by; v.DecidedAt = DateTime.UtcNow;
            await SavePlaybooksAsync(list, by, ct);
            if (action != "reject") await ApplyAsync(b, by, ct);
            return null;
        }

        /// <summary>The WhatsApp desk (Memo) answers patients with these rules: the playbook's version in use is written into the desk's settings.</summary>
        public const string DeskKey = "whatsapp-replies";

        /// <summary>Puts a playbook's version in use where its job reads it, so the change takes effect on the job's next run.</summary>
        private async Task ApplyAsync(Playbook b, string by, CancellationToken ct)
        {
            if (b.Key != DeskKey || b.Active == null) return;
            var desk = ClaudeDeskSettings.Load(_app);
            desk.Rules = b.Active.Text;
            desk.ChangedAt = DateTime.UtcNow;
            await desk.SaveAsync(_app, by, ct);
        }

        /// <summary>Whether a playbook's text in use differs from what its job reads (someone edited the desk rules directly).</summary>
        public bool Drifted(Playbook b) => b.Key == DeskKey && b.Active != null && ClaudeDeskSettings.Load(_app).RulesText.Trim() != b.Active.Text.Trim();

        /// <summary>Brings in rules that are already in use (the WhatsApp desk's) as version 1, in use: nothing changes for patients.</summary>
        public async Task<(Playbook? Book, string? Error)> ImportAsync(string key, string by, CancellationToken ct)
        {
            if (key != DeskKey) return (null, "Only the WhatsApp desk rules can be brought in.");
            var list = Playbooks();
            var b = list.FirstOrDefault(x => x.Key == key);
            var text = ClaudeDeskSettings.Load(_app).RulesText.Trim();
            if (b?.Active?.Text.Trim() == text) return (null, "The playbook already matches the desk rules.");
            if (b == null) { b = new Playbook { Key = key, Title = "WhatsApp replies (Memo)", Area = "whatsapp" }; list.Add(b); }
            foreach (var a in b.Versions.Where(x => x.Status == "active")) a.Status = "retired";
            b.Versions.Add(new PlaybookVersion
            {
                N = b.Versions.Count == 0 ? 1 : b.Versions.Max(x => x.N) + 1, Text = text, Status = "active", By = by, Via = "crm",
                Why = "The rules the WhatsApp desk uses now, brought in as they are.", DecidedBy = by, DecidedAt = DateTime.UtcNow,
            });
            await SavePlaybooksAsync(list, by, ct);
            return (b, null);
        }

        // ── Daily history ──

        public const string HistoryKey = "improve.history";

        /// <summary>One day's figures, saved each night so the trend has history (Meta spend included, which is otherwise only read live).</summary>
        public sealed record DayStat(string Day, int Leads, int Replied, int Booked, int Arrived, int Admitted, double? MedianReplyMinutes,
            int? LateCallbacks, int? ChatsWaiting, decimal? GoogleAds, decimal? Meta, int AdLeads, int AdArrived);

        public List<DayStat> History()
        {
            var raw = _app.Get(HistoryKey);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<DayStat>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }

        public static List<DayStat> Merge(IEnumerable<DayStat> old, IEnumerable<DayStat> add, int keep = 400) =>
            old.Concat(add).GroupBy(d => d.Day).Select(g => g.Last()).OrderBy(d => d.Day).TakeLast(keep).ToList();

        /// <summary>Saves yesterday (with call backs, chats and Meta spend as of now) and fills up to 28 missing days before it from leads alone.
        /// Lead figures are each day's cohort as it stands now, so recent days keep filling in; they are re-saved for 7 days.</summary>
        public async Task<int> SnapshotAsync(CancellationToken ct)
        {
            var yesterday = AttendanceService.TodayIst.AddDays(-1);
            var hist = History();
            var have = hist.ToDictionary(d => d.Day);
            var days = Enumerable.Range(0, 28).Select(i => yesterday.AddDays(-i))
                .Where(d => !have.ContainsKey(D(d)) || d >= yesterday.AddDays(-6)).OrderBy(d => d).ToList();
            if (days.Count == 0) return 0;
            var first = days[0];
            var rows = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= Utc(first) && l.CreatedAt < Utc(yesterday.AddDays(1)))
                .Select(l => new LeadRow(l.Source, l.Status, l.CreatedAt, l.FirstResponseAt, l.VisitOn)).ToListAsync(ct);
            var google = (await _db.ChannelMetrics.AsNoTracking().Where(m => m.Source == "google_ads" && m.Dimension == "" && m.Metric == "cost" && m.Date >= first && m.Date <= yesterday)
                .Select(m => new { m.Date, m.Value }).ToListAsync(ct)).GroupBy(m => m.Date).ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Value)));
            var add = new List<DayStat>();
            foreach (var d in days)
            {
                var f = Figures(rows.Where(r => r.CreatedAt >= Utc(d) && r.CreatedAt < Utc(d.AddDays(1))).ToList(), d, d);
                var ad = f.BySource.FirstOrDefault(s => s.Source == "ad");
                var prev = have.GetValueOrDefault(D(d));
                add.Add(new DayStat(D(d), f.Leads, f.Replied, f.Booked, f.Arrived, f.Admitted, f.MedianReplyMinutes,
                    prev?.LateCallbacks, prev?.ChatsWaiting, google.TryGetValue(d, out var gv) ? gv : prev?.GoogleAds, prev?.Meta, ad?.Leads ?? 0, ad?.Arrived ?? 0));
            }
            // Yesterday's live figures: call backs late and chats waiting as of now, Meta spend for the day.
            var y = add[^1];
            if (y.Day == D(yesterday) && have.GetValueOrDefault(y.Day)?.LateCallbacks == null)
            {
                var utcNow = DateTime.UtcNow;
                var late = await _db.Callbacks.AsNoTracking().CountAsync(c => c.Status == "open" && c.DueAt < utcNow, ct);
                var since = utcNow.AddHours(-24);
                var waiting = await _db.Leads.AsNoTracking().CountAsync(l => !l.OptOut && l.LastInboundAt != null && l.LastInboundAt > since && l.LastInboundAt < utcNow.AddMinutes(-30)
                    && !_db.WaMessages.Any(m => m.Phone == l.Phone && m.Direction == "out" && m.CreatedAt > l.LastInboundAt), ct);
                decimal? meta = null;
                try { var (camps, _, err) = await _meta.AdsAsync(yesterday, yesterday, ct); if (err == null) meta = Math.Round(camps.Sum(c => c.Spend)); }
                catch (Exception ex) { _log.LogInformation(ex, "Meta spend unavailable for the daily snapshot"); }
                add[^1] = y with { LateCallbacks = late, ChatsWaiting = waiting, Meta = meta };
            }
            await _app.SetAsync(new Dictionary<string, string?> { [HistoryKey] = JsonSerializer.Serialize(Merge(hist, add), Json) }, Array.Empty<string>(), "system", ct);
            return add.Count;
        }

        // ── Ledger ──

        public List<LedgerEntry> Ledger()
        {
            var raw = _app.Get(LedgerKey);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<LedgerEntry>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }
        private Task SaveLedgerAsync(List<LedgerEntry> list, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [LedgerKey] = JsonSerializer.Serialize(list.OrderByDescending(e => e.At).Take(600).ToList(), Json) }, Array.Empty<string>(), by, ct);

        public static string? Validate(LedgerEntry e)
        {
            if (!Areas.Contains(e.Area)) return "Area must be " + string.Join(", ", Areas) + ".";
            if (e.Kind is not ("lesson" or "change" or "experiment")) return "Kind must be lesson, change or experiment.";
            if (string.IsNullOrWhiteSpace(e.Title) || e.Title.Length > 200) return "A title under 200 letters is needed.";
            if ((e.Detail ?? "").Length > 3000) return "Keep the detail under 3,000 letters.";
            if (e.Kind != "lesson" && string.IsNullOrWhiteSpace(e.Metric)) return "A change or experiment needs the figure it should move (metric).";
            if (e.CheckOn != null && !DateOnly.TryParseExact(e.CheckOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "checkOn must be yyyy-MM-dd.";
            return null;
        }

        public async Task<(LedgerEntry? Entry, string? Error)> AddAsync(LedgerEntry e, string by, string via, CancellationToken ct)
        {
            e.Area = (e.Area ?? "").Trim().ToLowerInvariant(); e.Kind = (e.Kind ?? "lesson").Trim().ToLowerInvariant(); e.Title = (e.Title ?? "").Trim();
            var err = Validate(e);
            if (err != null) return (null, err);
            e.Id = Guid.NewGuid(); e.At = DateTime.UtcNow; e.By = by; e.Via = via; e.UpdatedAt = null;
            e.Status = e.Kind == "lesson" ? "noted" : "open";
            if (e.Kind != "lesson" && e.CheckOn == null) e.CheckOn = D(AttendanceService.TodayIst.AddDays(14));
            var list = Ledger();
            list.Add(e);
            await SaveLedgerAsync(list, by, ct);
            return (e, null);
        }

        /// <summary>Records what happened: the figure after, and whether the change was kept or reverted.</summary>
        public async Task<string?> ResultAsync(Guid id, string? after, string? status, string? result, string by, CancellationToken ct)
        {
            var list = Ledger();
            var e = list.FirstOrDefault(x => x.Id == id);
            if (e == null) return "No such entry.";
            if (status is not (null or "open" or "kept" or "reverted" or "noted")) return "Status must be open, kept, reverted or noted.";
            if (!string.IsNullOrWhiteSpace(after)) e.After = after.Trim();
            if (status != null) e.Status = status;
            if (!string.IsNullOrWhiteSpace(result)) e.Result = result.Trim();
            e.UpdatedAt = DateTime.UtcNow;
            await SaveLedgerAsync(list, by, ct);
            return null;
        }

        /// <summary>Open changes whose check day has come.</summary>
        public static List<LedgerEntry> Due(IEnumerable<LedgerEntry> list, DateOnly today) =>
            list.Where(e => e.Status == "open" && e.CheckOn != null && DateOnly.TryParseExact(e.CheckOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d <= today)
                .OrderBy(e => e.CheckOn).ToList();
    }
}

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>Each night after 1 am (India time): saves yesterday's figures to the improvement history, once a day per organisation.</summary>
    public class ImproveWorker : BackgroundService
    {
        public const string RanKey = "improve.snapshotOn";
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ImproveWorker> _log;
        private readonly OrgDirectory _orgs;
        public ImproveWorker(IServiceScopeFactory scopes, ILogger<ImproveWorker> log, OrgDirectory orgs) { _scopes = scopes; _log = log; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(4), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (IstClock.NowIst.Hour >= 1)
                    {
                        var today = AttendanceService.TodayIst.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var app = sp.GetRequiredService<IAppSettings>();
                            if (app.Get(RanKey) == today) return;
                            await sp.GetRequiredService<Improve>().SnapshotAsync(stoppingToken);
                            await app.SetAsync(new Dictionary<string, string?> { [RanKey] = today }, Array.Empty<string>(), "system", stoppingToken);
                        });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogInformation(ex, "Improvement snapshot failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
