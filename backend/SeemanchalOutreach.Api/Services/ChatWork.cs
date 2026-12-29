using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The small things the desk and Claude keep about each WhatsApp chat: labels and a short note.
    /// Labels are lowercase words joined by hyphens ("waiting-day"); the suggested ones are listed for the inbox.
    /// </summary>
    public static class ChatLabels
    {
        public const int MaxNotes = 1500;
        public const int MaxLabels = 12;
        /// <summary>The label that keeps Claude out of a chat: the team answers it.</summary>
        public const string TeamOnly = "team-only";

        public static readonly (string Key, string Label, string Hint)[] Suggested =
        {
            ("intro-sent", "Intro sent", "The automatic assistant already said who it is"),
            ("waiting-day", "Waiting for a day", "Asked for the patient's details or day; waiting for their answer"),
            ("booked", "Booked", "A visit is booked"),
            ("missed", "Missed visit", "Booked but didn't come"),
            ("discreet", "Keep discreet", "Sensitive: never write the condition or result in the chat"),
            ("complaint", "Complaint", "Unhappy: someone senior should call"),
            ("red-flag", "Urgent", "Said something that may need emergency care"),
            ("shop", "Shop or pharmacy", "A medical shop or pharmacy, not a patient"),
            ("referrer", "Referring doctor", "A doctor or health worker who sends patients"),
            ("not-urology", "Not urology", "Asked about another doctor's work"),
            ("kishanganj", "Kishanganj", "Wants the Friday OPD in Kishanganj"),
            (TeamOnly, "Team only", "Claude doesn't answer this chat; the team does"),
        };

        private static readonly Regex Bad = new(@"[^a-z0-9\-]+", RegexOptions.Compiled);

        public static string? Clean(string? label)
        {
            if (string.IsNullOrWhiteSpace(label)) return null;
            var s = Bad.Replace(label.Trim().ToLowerInvariant().Replace(' ', '-').Replace('_', '-'), "");
            s = Regex.Replace(s, "-{2,}", "-").Trim('-');
            if (s.Length == 0) return null;
            return s.Length > 30 ? s[..30].Trim('-') : s;
        }

        public static List<string> Parse(string? labels) =>
            (labels ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Clean).Where(l => l != null).Select(l => l!).Distinct().ToList();

        public static string? Join(IEnumerable<string> labels)
        {
            var list = labels.Select(Clean).Where(l => l != null).Select(l => l!).Distinct().Take(MaxLabels).ToList();
            return list.Count == 0 ? null : string.Join(",", list);
        }

        /// <summary>
        /// Applies a change to a chat's labels: a full set replaces them, otherwise add and remove are applied in turn.
        /// Returns the new comma-separated value, or null when none are left.
        /// </summary>
        public static string? Apply(string? current, IEnumerable<string>? set, IEnumerable<string>? add, IEnumerable<string>? remove)
        {
            var list = set != null ? set.Select(Clean).Where(l => l != null).Select(l => l!).ToList() : Parse(current);
            if (add != null) foreach (var a in add.Select(Clean)) if (a != null && !list.Contains(a)) list.Add(a);
            if (remove != null) { var r = remove.Select(Clean).Where(x => x != null).ToHashSet(); list.RemoveAll(l => r.Contains(l)); }
            return Join(list);
        }

        public static bool Has(string? labels, string label) => Parse(labels).Contains(label);

        /// <summary>A note line added by someone, newest last, keeping the whole note short (oldest lines go first).</summary>
        public static string AppendNote(string? current, string line, string who, DateTime nowUtc)
        {
            var stamp = (nowUtc + IstClock.Offset).ToString("d MMM");
            var add = $"{stamp} {who}: {line.Trim().Replace("\r", "").Replace('\n', ' ')}";
            var lines = (current ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add(add);
            while (lines.Count > 1 && string.Join("\n", lines).Length > MaxNotes) lines.RemoveAt(0);
            var s = string.Join("\n", lines);
            return s.Length > MaxNotes ? s[^MaxNotes..] : s;
        }

        public static string? Trim(string? notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return null;
            var s = notes.Trim().Replace("\r", "");
            return s.Length > MaxNotes ? s[..MaxNotes] : s;
        }
    }

    /// <summary>
    /// Which chats need an answer from the hospital now. The same rules Claude's desk uses, without its limits: the
    /// person wrote last (the instant greeting doesn't count as an answer), the free-reply window is open, no one on
    /// the desk wrote in the last 20 minutes, the booking bot isn't in the middle of asking, it isn't a lone "ok" or
    /// "thanks", and it isn't the doctor, a partner, or someone who said stop.
    /// </summary>
    public static class NeedsReply
    {
        private static readonly ClaudeDeskSettings Rules = new() { WaitSeconds = 10, StaffQuietMinutes = 20, PerChatCap = int.MaxValue, DailyCap = int.MaxValue };

        /// <summary>Null when the chat needs an answer; otherwise why not.</summary>
        public static string? Why(WaConversation c, IReadOnlyList<WaMessage> msgs, string? doctorPhone, bool bookingActive, DateTime nowUtc)
        {
            var why = ClaudeDesk.WhySkip(c, msgs, doctorPhone, bookingActive, Rules, 0, nowUtc, ignoreTeamOnly: true);
            // A message that came in seconds ago, or overnight, still needs an answer.
            return why is "wait" or "night" ? null : why;
        }

        /// <summary>The numbers of the chats that need an answer now, longest waiting first.</summary>
        public static async Task<List<string>> PhonesAsync(IMarketingDbContext db, string? doctorPhone, CancellationToken ct, int max = 200)
        {
            var now = DateTime.UtcNow;
            var from = now.AddHours(-24);
            var cands = await db.WaConversations.AsNoTracking()
                .Where(c => !c.OptOut && c.LastInboundAt != null && c.LastInboundAt > from
                    && (c.LastDirection == "in" || c.LastMessageAt <= c.LastInboundAt.Value.AddSeconds(30)))
                .OrderBy(c => c.LastInboundAt).Take(max).ToListAsync(ct);
            if (cands.Count == 0) return new();
            var phones = cands.Select(c => c.Phone).ToList();
            var since = now.AddHours(-30);
            var msgs = (await db.WaMessages.AsNoTracking().Where(m => phones.Contains(m.Phone) && m.CreatedAt >= since).ToListAsync(ct))
                .GroupBy(m => m.Phone).ToDictionary(g => g.Key, g => (IReadOnlyList<WaMessage>)g.OrderBy(m => m.CreatedAt).ToList());
            var idle = now.AddHours(-6);
            var booking = (await db.WaBookingFlows.AsNoTracking().Where(f => phones.Contains(f.Phone) && f.Step != "done" && f.Step != "cancelled" && f.Step != WaBookingBot.Handed && f.UpdatedAt >= idle)
                .Select(f => f.Phone).ToListAsync(ct)).ToHashSet();
            var result = new List<string>();
            foreach (var c in cands)
            {
                var m = msgs.TryGetValue(c.Phone, out var list) ? list : Array.Empty<WaMessage>();
                if (Why(c, m, doctorPhone, booking.Contains(c.Phone), now) == null) result.Add(c.Phone);
            }
            return result;
        }
    }

    /// <summary>When a call back is due by default, and the hours the desk phones people.</summary>
    public static class CallbackRules
    {
        public const int FirstHour = 9;
        public const int LastHour = 19;
        public const int Hours = 2;

        /// <summary>
        /// Two hours from now when that is still in calling hours (9 am to 7 pm in India); otherwise 10 am on the next
        /// calling morning.
        /// </summary>
        public static DateTime DefaultDue(DateTime nowUtc)
        {
            var ist = nowUtc + IstClock.Offset;
            var due = ist.AddHours(Hours);
            if (ist.Hour >= FirstHour && due.Date == ist.Date && (due.Hour < LastHour || (due.Hour == LastHour && due.Minute == 0)))
                return due - IstClock.Offset;
            var day = ist.Hour < FirstHour ? ist.Date : ist.Date.AddDays(1);
            return day.AddHours(10) - IstClock.Offset;
        }

        public static bool CallingHours(DateTime nowUtc)
        {
            var h = (nowUtc + IstClock.Offset).Hour;
            return h >= FirstHour && h < LastHour + 1;
        }
    }

    /// <summary>
    /// Call backs: people the team promised to phone. One open call back per number: asking again adds the new reason
    /// to the open one and keeps the earlier time.
    /// </summary>
    public class CallbackService
    {
        public const string ClaudeBy = "ai:claude";
        private readonly IMarketingDbContext _db;
        private readonly INotifier _notifier;
        private readonly IPermissionService _perms;

        public CallbackService(IMarketingDbContext db, INotifier notifier, IPermissionService perms) { _db = db; _notifier = notifier; _perms = perms; }

        public record Result(Callback Callback, bool Merged);

        public async Task<Result> CreateAsync(string phone, string? name, string reason, DateTime? dueAt, string? assignedTo, string by, CancellationToken ct)
        {
            var p = LeadInbox.NormalizePhone(phone) ?? throw new ArgumentException("That isn't a phone number.");
            reason = (reason ?? "").Trim().Replace("\r", "");
            if (reason.Length == 0) throw new ArgumentException("Say why to call.");
            if (reason.Length > 500) reason = reason[..500];
            var now = DateTime.UtcNow;
            var due = dueAt ?? CallbackRules.DefaultDue(now);
            if (due < now.AddMinutes(-5)) due = now;

            var open = await _db.Callbacks.FirstOrDefaultAsync(x => x.Phone == p && x.Status == "open", ct);
            if (open != null)
            {
                if (!open.Reason.Contains(reason, StringComparison.OrdinalIgnoreCase))
                {
                    var merged = open.Reason + "; " + reason;
                    open.Reason = merged.Length > 1000 ? merged[..1000] : merged;
                }
                if (due < open.DueAt) { open.DueAt = due; open.LateAlertAt = null; }
                if (assignedTo != null) open.AssignedTo = assignedTo.Length == 0 ? null : assignedTo;
                await _db.SaveChangesAsync(ct);
                return new(open, true);
            }

            var conv = await _db.WaConversations.AsNoTracking().FirstOrDefaultAsync(c => c.Phone == p, ct);
            var lead = conv?.LeadId != null ? await _db.Leads.FirstOrDefaultAsync(l => l.Id == conv.LeadId, ct)
                : await _db.Leads.FirstOrDefaultAsync(l => l.Phone == p, ct);
            var cb = new Callback
            {
                Phone = p, Name = FirstName(name, lead?.Name, conv?.Name, p), LeadId = lead?.Id, Reason = reason, DueAt = due,
                AssignedTo = string.IsNullOrEmpty(assignedTo) ? (conv?.AssignedTo ?? lead?.OwnerId) : assignedTo, CreatedAt = now, CreatedBy = by,
            };
            _db.Callbacks.Add(cb);
            if (lead != null)
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", By = by, CreatedAt = now, Text = $"Call back by {(due + IstClock.Offset):d MMM, h:mm tt}: {reason}" });
            await _db.SaveChangesAsync(ct);

            var to = cb.AssignedTo != null ? new List<string> { cb.AssignedTo } : await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            _notifier.Notify(new NotifyJob
            {
                To = to, Kind = "callback", Title = $"Call back {cb.Name}", RefId = cb.Phone, Link = "callbacks",
                Body = $"By {(due + IstClock.Offset):h:mm tt, d MMM}: {reason}", Except = by.StartsWith("ai:") ? null : by,
            });
            return new(cb, false);
        }

        public async Task<Callback?> CloseAsync(Guid id, string status, string? outcome, string by, CancellationToken ct)
        {
            var cb = await _db.Callbacks.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (cb == null) return null;
            if (cb.Status != "open") return cb;
            cb.Status = status;
            cb.Outcome = string.IsNullOrWhiteSpace(outcome) ? null : outcome.Trim()[..Math.Min(500, outcome.Trim().Length)];
            cb.DoneAt = DateTime.UtcNow;
            cb.DoneBy = by;
            if (cb.LeadId != null)
                _db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = cb.LeadId.Value, Kind = "note", By = by, CreatedAt = cb.DoneAt.Value,
                    Text = (status == "done" ? "Called back" : "Call back dropped") + (cb.Outcome != null ? ": " + cb.Outcome : ""),
                });
            await _db.SaveChangesAsync(ct);
            return cb;
        }

        /// <summary>Tells the desk (or the person it was given to) about call backs that are now late, once each.</summary>
        public async Task<int> AlertLateAsync(DateTime nowUtc, CancellationToken ct)
        {
            if (!CallbackRules.CallingHours(nowUtc)) return 0;
            var late = await _db.Callbacks.Where(x => x.Status == "open" && x.DueAt < nowUtc && x.LateAlertAt == null).OrderBy(x => x.DueAt).Take(50).ToListAsync(ct);
            if (late.Count == 0) return 0;
            var desk = await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            foreach (var cb in late)
            {
                cb.LateAlertAt = nowUtc;
                var mins = (int)(nowUtc - cb.DueAt).TotalMinutes;
                _notifier.Notify(new NotifyJob
                {
                    To = cb.AssignedTo != null ? new List<string> { cb.AssignedTo } : desk, Kind = "callback", Title = $"Late: call {cb.Name} back",
                    Body = $"Was due {(mins < 60 ? $"{Math.Max(1, mins)} min" : $"{mins / 60} h")} ago: {cb.Reason}", RefId = cb.Phone, Link = "callbacks",
                });
            }
            await _db.SaveChangesAsync(ct);
            return late.Count;
        }

        private static string FirstName(params string?[] names)
        {
            foreach (var n in names) if (!string.IsNullOrWhiteSpace(n)) { var t = n.Trim(); return t.Length > 120 ? t[..120] : t; }
            return "";
        }
    }

    /// <summary>Every five minutes: tells the desk about call backs that became late.</summary>
    public class CallbackWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<CallbackWorker> _logger;
        private readonly OrgDirectory _orgs;

        public CallbackWorker(IServiceScopeFactory scopes, ILogger<CallbackWorker> logger, OrgDirectory orgs) { _scopes = scopes; _logger = logger; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<CallbackService>().AlertLateAsync(DateTime.UtcNow, stoppingToken);
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Late call back check failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
