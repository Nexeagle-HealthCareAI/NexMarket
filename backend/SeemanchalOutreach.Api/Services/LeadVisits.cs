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
                var values = new[] { FirstName(l.Name), DayText(l.VisitOn!.Value, today), TimeText(l.VisitTime, hours), doctor };
                var preview = $"Visit reminder ({(kind == "eve" ? "evening before" : "that morning")}): {values[1]}, {values[2]}, {doctor}";
                var msg = await outbox.SendUseAsync(l.Phone, "visit_reminder", "hi", values, preview, "reminder", null, l.Id, null, ct);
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
    }

    /// <summary>Every 10 minutes, sends the evening-before and same-morning WhatsApp reminders for each organisation.</summary>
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
