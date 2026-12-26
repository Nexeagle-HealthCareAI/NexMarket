using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Patients the doctor wants back ("come back in 2 weeks", "after the scan"), and patients deciding on an operation.
    /// Two days before a follow-up date, one WhatsApp message asks which day suits them, with a button that starts the
    /// booking chat and one for "not now". The message never names the problem.
    /// </summary>
    public static class FollowUps
    {
        public const string Setting = "visit.recall";   // "off" stops the recall message
        public const string Use = "follow_up";          // the template's use (WhatsApp → Templates)
        public const string Source = "recall";
        public const string NotNowLabel = "अभी नहीं";
        public const string PickDayLabel = "📅 दिन चुनें";

        public static readonly (string Key, string Label)[] Stages =
        {
            ("advised", "Advised"), ("estimate", "Estimate given"), ("thinking", "Thinking it over"),
            ("fixed", "Date fixed"), ("done", "Done"), ("declined", "Not going ahead"),
        };
        public static bool IsStage(string? s) => s != null && Stages.Any(x => x.Key == s);
        public static string StageLabel(string? s) => Stages.FirstOrDefault(x => x.Key == s).Label ?? s ?? "";

        /// <summary>The day a follow-up visit was asked for, or null. Sets or clears it with a note on the lead.</summary>
        public static bool Set(IMarketingDbContext db, Lead l, DateOnly? day, string? reason, string? by)
        {
            reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            if (reason != null && reason.Length > 200) reason = reason[..200];
            if (l.FollowUpOn == day && (day == null || reason == null || l.FollowUpReason == reason)) return false;
            var now = DateTime.UtcNow;
            l.FollowUpOn = day;
            l.FollowUpReason = day == null ? null : reason ?? l.FollowUpReason;
            l.FollowUpSetAt = day == null ? null : now;
            l.RecallSentAt = null;
            l.LastActivityAt = now;
            db.LeadActivities.Add(new LeadActivity
            {
                LeadId = l.Id, Kind = "followup", By = by, CreatedAt = now,
                Text = day == null ? "Follow-up cleared" : $"Follow-up due {LeadVisits.Label(day.Value, null)}" + (l.FollowUpReason != null ? $": {l.FollowUpReason}" : ""),
            });
            return true;
        }

        public static bool SetStage(IMarketingDbContext db, Lead l, string? stage, string? what, string? by)
        {
            stage = string.IsNullOrWhiteSpace(stage) ? null : stage.Trim();
            if (stage != null && !IsStage(stage)) throw new ArgumentException("Unknown step.");
            what = string.IsNullOrWhiteSpace(what) ? null : what.Trim();
            if (what != null && what.Length > 120) what = what[..120];
            if (l.SurgeryStage == stage && (what == null || l.SurgeryWhat == what)) return false;
            var now = DateTime.UtcNow;
            var old = l.SurgeryStage;
            l.SurgeryStage = stage;
            if (what != null) l.SurgeryWhat = what;
            if (stage == null) l.SurgeryWhat = null;
            l.SurgeryStageAt = stage == null ? null : now;
            l.LastActivityAt = now;
            db.LeadActivities.Add(new LeadActivity
            {
                LeadId = l.Id, Kind = "surgery", By = by, CreatedAt = now,
                Text = stage == null ? "Operation step cleared"
                    : old == null ? $"Operation: {StageLabel(stage)}" + (l.SurgeryWhat != null ? $" ({l.SurgeryWhat})" : "")
                    : $"Operation: {StageLabel(old)} → {StageLabel(stage)}",
            });
            return true;
        }

        /// <summary>A visit booked on or after the day the follow-up was set counts as booked for it.</summary>
        public static bool Booked(Lead l) =>
            l.VisitOn != null && l.FollowUpSetAt != null && l.VisitOn >= DateOnly.FromDateTime(l.FollowUpSetAt.Value + IstClock.Offset);

        /// <summary>Whether the recall is due now: 6 to 9 pm, the follow-up is today, tomorrow or the day after, and not booked or sent yet.</summary>
        public static bool Due(Lead l, DateTime nowUtc)
        {
            if (l.FollowUpOn == null || l.RecallSentAt != null || l.OptOut || Booked(l) || l.SurgeryStage is "fixed" or "done") return false;
            if (l.FollowUpSetAt != null && nowUtc - l.FollowUpSetAt.Value < TimeSpan.FromHours(6)) return false;
            var ist = nowUtc + IstClock.Offset;
            if (ist.Hour < 18 || ist.Hour >= 21) return false;
            var today = DateOnly.FromDateTime(ist);
            return l.FollowUpOn >= today && l.FollowUpOn <= today.AddDays(2);
        }

        public static async Task<int> SweepAsync(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, CancellationToken ct)
        {
            if (string.Equals(settings.Get(Setting), "off", StringComparison.OrdinalIgnoreCase)) return 0;
            if (outbox.Config.Template(Use) == null) return 0;
            var now = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(now + IstClock.Offset);
            var until = today.AddDays(2);
            var leads = await db.Leads.Where(l => l.FollowUpOn != null && l.RecallSentAt == null && !l.OptOut && l.FollowUpOn >= today && l.FollowUpOn <= until).Take(300).ToListAsync(ct);
            if (leads.Count == 0) return 0;
            var stopped = await BroadcastPeople.StoppedAsync(db, ct);
            var doctor = HmsConfig.Load(settings).DoctorName ?? "डॉक्टर";
            var sent = 0;
            foreach (var l in leads)
            {
                if (!Due(l, now)) continue;
                l.RecallSentAt = now;
                if (stopped.Contains(l.Phone)) { await db.SaveChangesAsync(ct); continue; }
                var day = l.FollowUpOn!.Value;
                var values = new[] { LeadVisits.FirstName(l.Name), l.VisitDoctor != null && !LeadVisits.IsKishanganj(l.VisitDoctor) ? l.VisitDoctor : doctor, LeadVisits.DayText(day, today) };
                var msg = await outbox.SendUseAsync(l.Phone, Use, "hi", values, $"Follow-up recall for {LeadVisits.Label(day, null)}: pick a day / not now", Source, null, l.Id, null, ct);
                var failed = msg.Status is "failed" or "blocked";
                if (failed && (msg.Error ?? "").Contains("template", StringComparison.OrdinalIgnoreCase))
                {
                    l.RecallSentAt = null; // not approved yet: try again tomorrow
                    await db.SaveChangesAsync(ct);
                    break;
                }
                db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = l.Id, Kind = "note", CreatedAt = now,
                    Text = failed ? $"Follow-up recall not sent: {msg.Error}" : $"Follow-up recall sent for {LeadVisits.Label(day, null)}",
                });
                if (!failed) sent++;
                await db.SaveChangesAsync(ct);
            }
            return sent;
        }

        /// <summary>"अभी नहीं" (the recall's second button, or the same words typed).</summary>
        public static bool IsNotNow(string? text)
        {
            var t = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^a-z\u0900-\u097f ]", "").Trim();
            return t is "अभी नहीं" or "abhi nahi" or "abhi nahin" or "not now";
        }

        /// <summary>Answers "not now" to a recall sent in the last 7 days: no more recalls, a line back, and a note for the team.</summary>
        public static async Task<bool> HandleNotNowAsync(IMarketingDbContext db, WhatsAppOutbox outbox, Lead? lead, CancellationToken ct)
        {
            if (lead?.RecallSentAt == null || lead.RecallSentAt < DateTime.UtcNow.AddDays(-7) || lead.FollowUpOn == null) return false;
            var now = DateTime.UtcNow;
            db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "followup", CreatedAt = now, Text = $"Said \"not now\" to the follow-up recall for {LeadVisits.Label(lead.FollowUpOn.Value, null)}" });
            lead.FollowUpOn = null;
            lead.LastActivityAt = now;
            await db.SaveChangesAsync(ct);
            await outbox.SendTextAsync(lead.Phone, "ठीक है, कोई बात नहीं। जब भी ज़रूरत हो, इसी नंबर पर लिख दीजिए, हम दिन तय कर देंगे।", "recall_reply", null, lead.Id, ct);
            return true;
        }
    }
}
