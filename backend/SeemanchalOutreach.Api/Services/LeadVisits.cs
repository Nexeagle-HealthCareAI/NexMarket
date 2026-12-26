using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The day a lead said they'll come. It is set when they are booked in 1HMS (or moved), when they pick a day in the
    /// WhatsApp booking chat, or by the desk. Changing the day clears the reminders, so the new day gets its own.
    /// </summary>
    public static class LeadVisits
    {
        public const string SettingOn = "visit.reminders";      // "off" turns the WhatsApp reminders off
        public const string SettingHours = "visit.opdHours";    // e.g. "सुबह 10 से शाम 4", used when no time is given
        public const string SettingMissed = "visit.missedMessage"; // "off" stops the missed-visit message

        /// <summary>Dr Noori's Friday OPD away from the hospital. A visit there is kept in NexMarket (not 1HMS) with this place.</summary>
        public const string KishanganjDoctor = "डॉ. मो. तक़दीस नूरी (किशनगंज)";
        public const string KishanganjPlace = "सरकार मेडिकल, बिजली ऑफ़िस के सामने, मारवाड़ी कॉलेज रोड, मदीना मार्केट के पास, किशनगंज";
        public static bool IsKishanganj(string? doctor) => doctor != null && (doctor.Contains("किशनगंज") || doctor.Contains("Kishanganj", StringComparison.OrdinalIgnoreCase));

        /// <summary>Sets (or clears, with day null) the visit day. Returns true when something changed.</summary>
        public static bool Set(IMarketingDbContext db, Lead lead, DateOnly? day, string? time, string? doctor, string by, string how)
        {
            time = string.IsNullOrWhiteSpace(time) ? null : time.Trim();
            if (lead.VisitOn == day && lead.VisitTime == time && (doctor == null || lead.VisitDoctor == doctor)) return false;
            var now = DateTime.UtcNow;
            var old = lead.VisitOn;
            var dayChanged = old != day || lead.VisitTime != time;
            lead.VisitOn = day;
            lead.VisitTime = day == null ? null : time;
            if (doctor != null) lead.VisitDoctor = doctor;
            if (dayChanged) { lead.RemindedEveAt = null; lead.RemindedMorningAt = null; lead.VisitSetAt = day == null ? null : now; }
            lead.LastActivityAt = now;
            var text = day == null
                ? $"Visit day cleared ({how})"
                : old == null ? $"Coming on {Label(day.Value, time)} ({how})" : $"Visit moved from {Label(old.Value, null)} to {Label(day.Value, time)} ({how})";
            db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "visit", By = by, CreatedAt = now, Text = text });
            return true;
        }

        public static string Label(DateOnly day, string? time) =>
            day.ToString("ddd d MMM", CultureInfo.InvariantCulture) + (string.IsNullOrWhiteSpace(time) ? "" : " at " + time);

        private static readonly string[] HindiMonths = { "जनवरी", "फ़रवरी", "मार्च", "अप्रैल", "मई", "जून", "जुलाई", "अगस्त", "सितंबर", "अक्टूबर", "नवंबर", "दिसंबर" };

        /// <summary>"कल, 16 दिसंबर" or "आज, 16 दिसंबर" for the template's day value.</summary>
        public static string DayText(DateOnly day, DateOnly today)
        {
            var d = $"{day.Day} {HindiMonths[day.Month - 1]}";
            return day == today ? "आज, " + d : day == today.AddDays(1) ? "कल, " + d : d;
        }

        /// <summary>The time value: the booked time ("11:30"), or the OPD hours when none was given ("सुबह 10 से शाम 4").</summary>
        public static string TimeText(string? time, string? opdHours) =>
            !string.IsNullOrWhiteSpace(time) ? time.Trim() : string.IsNullOrWhiteSpace(opdHours) ? "सुबह 10 से शाम 4" : opdHours.Trim();

        /// <summary>A first name to greet with; "जी" when the saved name is a handle, a number or an email.</summary>
        public static string FirstName(string? name)
        {
            var first = (name ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (first.Length < 2 || first.StartsWith('+') || first.Contains('@') || Regex.IsMatch(first, @"\d") || first.Length > 20) return "जी";
            return first;
        }

        /// <summary>Which reminder is due now, if any: "eve" from 6 to 9 pm the day before, "morning" from 7:30 to 11 am that day.</summary>
        public static string? Due(Lead l, DateTime nowUtc)
        {
            if (l.VisitOn == null || l.Status != "appointment" || l.OptOut) return null;
            var ist = nowUtc + IstClock.Offset;
            var today = DateOnly.FromDateTime(ist);
            var mins = ist.Hour * 60 + ist.Minute;
            var setAgo = l.VisitSetAt == null ? TimeSpan.MaxValue : nowUtc - l.VisitSetAt.Value;
            if (l.VisitOn == today.AddDays(1) && l.RemindedEveAt == null && mins >= 18 * 60 && mins < 21 * 60 && setAgo > TimeSpan.FromHours(6)) return "eve";
            if (l.VisitOn == today && l.RemindedMorningAt == null && mins >= 7 * 60 + 30 && mins < 11 * 60 && setAgo > TimeSpan.FromHours(3)) return "morning";
            return null;
        }

        /// <summary>Sends the reminders that are due now. Returns how many went out.</summary>
        public static async Task<int> SweepAsync(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, CancellationToken ct)
        {
            if (string.Equals(settings.Get(SettingOn), "off", StringComparison.OrdinalIgnoreCase)) return 0;
            var cfg = outbox.Config;
            if (cfg.Template("visit_reminder") == null) return 0;
            var now = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var tomorrow = today.AddDays(1);
            var leads = await db.Leads.Where(l => l.Status == "appointment" && !l.OptOut && (l.VisitOn == today || l.VisitOn == tomorrow)).Take(400).ToListAsync(ct);
            if (leads.Count == 0) return 0;
            var stopped = await BroadcastPeople.StoppedAsync(db, ct);
            var hms = HmsConfig.Load(settings);
            var hours = settings.Get(SettingHours);
            var sent = 0;
            foreach (var l in leads)
            {
                var kind = Due(l, now);
                if (kind == null) continue;
                if (kind == "eve") l.RemindedEveAt = now; else l.RemindedMorningAt = now;
                if (stopped.Contains(l.Phone)) continue;
                var doctor = l.VisitDoctor ?? hms.DoctorName ?? "डॉक्टर";
                WaMessage msg;
                if (IsKishanganj(l.VisitDoctor))
                {
                    // The usual reminder names the hospital in Purnia: a Kishanganj visit gets the one with the place in it.
                    var kv = new[] { FirstName(l.Name), DayText(l.VisitOn!.Value, today), string.IsNullOrWhiteSpace(l.VisitTime) ? "2 से 6" : l.VisitTime!, "डॉ. मो. तक़दीस नूरी", KishanganjPlace };
                    msg = await outbox.SendUseAsync(l.Phone, "visit_reminder_place", "hi", kv,
                        $"Visit reminder ({(kind == "eve" ? "evening before" : "that morning")}), Kishanganj: {kv[1]}, {kv[2]}", "reminder", null, l.Id, null, ct);
                }
                else
                {
                    var values = new[] { FirstName(l.Name), DayText(l.VisitOn!.Value, today), TimeText(l.VisitTime, hours), doctor };
                    var preview = $"Visit reminder ({(kind == "eve" ? "evening before" : "that morning")}): {values[1]}, {values[2]}, {doctor}";
                    msg = await outbox.SendUseAsync(l.Phone, "visit_reminder", "hi", values, preview, "reminder", null, l.Id, null, ct);
                }
                db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = l.Id, Kind = "note", By = null, CreatedAt = now,
                    Text = msg.Status is "failed" or "blocked"
                        ? $"WhatsApp reminder ({(kind == "eve" ? "evening before" : "morning")}) not sent: {msg.Error}"
                        : $"WhatsApp reminder sent ({(kind == "eve" ? "evening before" : "morning of")} {Label(l.VisitOn.Value, l.VisitTime)})",
                });
                if (msg.Status is not ("failed" or "blocked")) sent++;
                await db.SaveChangesAsync(ct);
            }
            await db.SaveChangesAsync(ct);
            return sent;
        }

        /// <summary>Whether a missed-visit message is due now for this lead: 10 am to 1 pm, one to three days after the day.</summary>
        public static bool MissedDue(Lead l, DateTime nowUtc, bool alreadySent)
        {
            if (alreadySent || l.VisitOn == null || l.Status != "appointment" || l.OptOut) return false;
            var ist = nowUtc + IstClock.Offset;
            var today = DateOnly.FromDateTime(ist);
            if (ist.Hour < 10 || ist.Hour >= 13) return false;
            return l.VisitOn < today && l.VisitOn >= today.AddDays(-3);
        }

        /// <summary>
        /// The morning after a booked day: people the desk didn't mark as arrived (and 1HMS doesn't show as seen) get one
        /// WhatsApp message saying they missed it, with a button to pick a new day. Once per visit day.
        /// </summary>
        public static async Task<int> MissedSweepAsync(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, HmsService hms, CancellationToken ct)
        {
            if (string.Equals(settings.Get(SettingMissed), "off", StringComparison.OrdinalIgnoreCase)) return 0;
            if (outbox.Config.Template("missed_visit") == null) return 0;
            var now = DateTime.UtcNow;
            var ist = now + IstClock.Offset;
            if (ist.Hour < 10 || ist.Hour >= 13) return 0;
            var today = DateOnly.FromDateTime(ist);
            var from = today.AddDays(-3);
            var leads = await db.Leads.Where(l => l.Status == "appointment" && !l.OptOut && l.VisitOn != null && l.VisitOn < today && l.VisitOn >= from).Take(200).ToListAsync(ct);
            if (leads.Count == 0) return 0;
            var ids = leads.Select(l => l.Id).ToList();
            var sentFor = await db.LeadActivities.AsNoTracking().Where(a => ids.Contains(a.LeadId) && a.Kind == "missed").Select(a => new { a.LeadId, a.Text }).ToListAsync(ct);
            var stopped = await BroadcastPeople.StoppedAsync(db, ct);
            var hmsCfg = HmsConfig.Load(settings);
            var sent = 0;
            foreach (var l in leads)
            {
                var day = l.VisitOn!.Value;
                var marker = "Missed-visit message for " + Label(day, null);
                if (!MissedDue(l, now, sentFor.Any(a => a.LeadId == l.Id && a.Text.StartsWith(marker)))) continue;
                // 1HMS may know they came even if nobody marked it here.
                var booking = await db.HmsBookings.Where(b => b.LeadId == l.Id && b.Date == day && b.Status == "requested").FirstOrDefaultAsync(ct);
                if (booking != null)
                {
                    await hms.RefreshAsync(booking, ct);
                    if (HmsService.Seen(booking.HmsStatus)) continue;
                }
                var doctor = IsKishanganj(l.VisitDoctor) ? "डॉ. मो. तक़दीस नूरी (किशनगंज)" : l.VisitDoctor ?? hmsCfg.DoctorName ?? "डॉक्टर";
                var dayText = $"{day.Day} {HindiMonths[day.Month - 1]}";
                db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "missed", CreatedAt = now, Text = marker + (stopped.Contains(l.Phone) ? ": not sent (they stopped WhatsApp messages)" : "") });
                if (stopped.Contains(l.Phone)) { await db.SaveChangesAsync(ct); continue; }
                var values = new[] { FirstName(l.Name), dayText, doctor };
                var msg = await outbox.SendUseAsync(l.Phone, "missed_visit", "hi", values, $"Missed visit ({Label(day, null)}): offered a new day", "reminder", null, l.Id, null, ct);
                db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = l.Id, Kind = "note", CreatedAt = now.AddMilliseconds(1),
                    Text = msg.Status is "failed" or "blocked" ? $"Missed-visit WhatsApp not sent: {msg.Error}" : $"Didn't come on {Label(day, null)}: WhatsApp sent offering a new day",
                });
                if (msg.Status is not ("failed" or "blocked")) sent++;
                await db.SaveChangesAsync(ct);
            }
            return sent;
        }
    }

    /// <summary>Every 10 minutes: the evening-before and same-morning WhatsApp reminders, the missed-visit message and the evening feedback question, for each organisation.</summary>
    public class VisitReminders : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<VisitReminders> _logger;
        private readonly OrgDirectory _orgs;
        public VisitReminders(IServiceScopeFactory scopes, ILogger<VisitReminders> logger, OrgDirectory orgs) { _scopes = scopes; _logger = logger; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var mins = IstClock.NowIst.Hour * 60 + IstClock.NowIst.Minute;
                    if (mins >= 10 * 60 && mins < 13 * 60)
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var n = await LeadVisits.MissedSweepAsync(sp.GetRequiredService<IMarketingDbContext>(), sp.GetRequiredService<WhatsAppOutbox>(), sp.GetRequiredService<IAppSettings>(), sp.GetRequiredService<HmsService>(), stoppingToken);
                            if (n > 0) _logger.LogInformation("Sent {Count} missed-visit messages", n);
                        });
                    if (mins >= 18 * 60 && mins < 21 * 60)
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var n = await FollowUps.SweepAsync(sp.GetRequiredService<IMarketingDbContext>(), sp.GetRequiredService<WhatsAppOutbox>(), sp.GetRequiredService<IAppSettings>(), stoppingToken);
                            if (n > 0) _logger.LogInformation("Sent {Count} follow-up recalls", n);
                        });
                    // Once each evening, before the feedback questions: who came, from MocDoc, where a hospital uses it.
                    if (mins >= 18 * 60 + 30 && mins < 21 * 60)
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var settings = sp.GetRequiredService<IAppSettings>();
                            var cfg = MocDocConfig.Load(settings);
                            var today = DateOnly.FromDateTime(IstClock.NowIst).ToString("yyyy-MM-dd");
                            if (!cfg.Ready || settings.Get(Setup.SoftwareKey) != "mocdoc" || settings.Get("mocdoc.lastAuto") == today) return;
                            await settings.SetAsync(new Dictionary<string, string?> { ["mocdoc.lastAuto"] = today }, Array.Empty<string>(), "system", stoppingToken);
                            var (rows, err) = await sp.GetRequiredService<MocDocClient>().BookedAsync(cfg, DateOnly.FromDateTime(IstClock.NowIst), stoppingToken);
                            if (err != null) { _logger.LogWarning("MocDoc evening pull: {Error}", err); return; }
                            var r = await Arrivals.ApplyAsync(sp.GetRequiredService<IMarketingDbContext>(), rows, "MocDoc", "system", stoppingToken);
                            if (r.MarkedArrived > 0) _logger.LogInformation("MocDoc: {Count} marked as came", r.MarkedArrived);
                        });
                    if (mins >= 19 * 60 && mins < 21 * 60)
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var n = await VisitFeedback.SweepAsync(sp.GetRequiredService<IMarketingDbContext>(), sp.GetRequiredService<WhatsAppOutbox>(), sp.GetRequiredService<IAppSettings>(), sp.GetRequiredService<HmsService>(), stoppingToken);
                            if (n > 0) _logger.LogInformation("Sent {Count} visit feedback questions", n);
                        });
                    if ((mins >= 7 * 60 + 30 && mins < 11 * 60) || (mins >= 18 * 60 && mins < 21 * 60))
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var n = await LeadVisits.SweepAsync(sp.GetRequiredService<IMarketingDbContext>(), sp.GetRequiredService<WhatsAppOutbox>(), sp.GetRequiredService<IAppSettings>(), stoppingToken);
                            if (n > 0) _logger.LogInformation("Sent {Count} visit reminders", n);
                        });
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Visit reminders failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
