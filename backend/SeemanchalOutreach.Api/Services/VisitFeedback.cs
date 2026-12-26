using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The evening after a visit, everyone who came gets one WhatsApp question with three buttons: how was your visit?
    /// Every answer gets a thank-you with the Google review link (Google doesn't allow asking only happy patients, and
    /// nobody is offered anything). "Not good" also goes on the call-back list and to the doctor as a complaint.
    /// </summary>
    public static class VisitFeedback
    {
        public const string Setting = "visit.feedback";   // "off" stops the question
        public const string Use = "visit_feedback";       // the template's use (WhatsApp → Account setup)
        public const string Source = "feedback";          // the question's WaMessage source
        public const string ReplySource = "feedback_reply";
        public const string Kind = "feedback";            // LeadActivity kind: "Visit feedback: good|okay|bad"
        public const string AskedKind = "feedback_asked"; // LeadActivity kind: one per visit day

        public static readonly (string Key, string Label, string[] Also)[] Answers =
        {
            ("good", "अच्छा रहा", new[] { "achha raha", "acha raha", "good", "अच्छा" }),
            ("okay", "ठीक था", new[] { "theek tha", "thik tha", "okay", "ok tha", "ठीक" }),
            ("bad", "अच्छा नहीं", new[] { "achha nahi", "acha nahi", "not good", "बुरा", "अच्छा नहीं रहा" }),
        };

        public static string Label(string key) => Answers.FirstOrDefault(a => a.Key == key).Label ?? key;

        /// <summary>Which answer a reply is: a tapped button's words, or the same words typed. Null when it is anything else.</summary>
        public static string? AnswerOf(string? text)
        {
            var t = (text ?? "").Trim().Trim('.', '!', '।').ToLowerInvariant();
            if (t.Length == 0 || t.Length > 30) return null;
            foreach (var a in Answers)
                if (t == a.Label.ToLowerInvariant() || a.Also.Contains(t)) return a.Key;
            return null;
        }

        public static bool On(IAppSettings settings, WhatsAppOutbox outbox) =>
            !string.Equals(settings.Get(Setting), "off", StringComparison.OrdinalIgnoreCase) && outbox.Config.Template(Use) != null;

        /// <summary>The question goes out from 7 to 9 pm India time.</summary>
        public static bool InWindow(DateTime nowUtc)
        {
            var ist = nowUtc + IstClock.Offset;
            return ist.Hour >= 19 && ist.Hour < 21;
        }

        public static string Marker(DateOnly day) => "Feedback asked for the visit on " + LeadVisits.Label(day, null);

        /// <summary>
        /// Asks everyone who came today. "Came" = marked Arrived or Admitted today, or booked for today and 1HMS shows them
        /// as seen (they are then marked Arrived too). Once per person per day; never people who said stop.
        /// </summary>
        public static async Task<int> SweepAsync(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, HmsService hms, CancellationToken ct)
        {
            if (!On(settings, outbox)) return 0;
            var now = DateTime.UtcNow;
            if (!InWindow(now)) return 0;
            var today = DateOnly.FromDateTime(now + IstClock.Offset);
            var since = IstClock.StartOfIstDayUtc(today);
            var arrived = LeadInbox.StatusLabel("arrived");
            var admitted = LeadInbox.StatusLabel("admitted");

            // Marked as came today, by the desk, a partner update or a referral.
            var markedIds = await db.LeadActivities.AsNoTracking()
                .Where(a => a.Kind == "status" && a.CreatedAt >= since && (a.Text.Contains("→ " + arrived) || a.Text.Contains("→ " + admitted)))
                .Select(a => a.LeadId).Distinct().Take(300).ToListAsync(ct);
            var leads = await db.Leads.Where(l => markedIds.Contains(l.Id) && (l.Status == "arrived" || l.Status == "admitted")).ToListAsync(ct);

            // Booked for today and seen in 1HMS, though nobody marked it here.
            var booked = await db.Leads.Where(l => l.Status == "appointment" && l.VisitOn == today).Take(200).ToListAsync(ct);
            foreach (var l in booked)
            {
                var booking = await db.HmsBookings.Where(b => b.LeadId == l.Id && b.Date == today && b.Status == "requested").FirstOrDefaultAsync(ct);
                if (booking == null) continue;
                try { await hms.RefreshAsync(booking, ct); } catch (Exception ex) when (ex is not OperationCanceledException) { continue; }
                if (!HmsService.Seen(booking.HmsStatus)) continue;
                db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "status", CreatedAt = now, Text = $"{LeadInbox.StatusLabel(l.Status)} → {arrived} (1HMS shows them seen)" });
                l.Status = "arrived";
                l.LastActivityAt = now;
                leads.Add(l);
            }
            await db.SaveChangesAsync(ct);
            if (leads.Count == 0) return 0;

            var ids = leads.Select(l => l.Id).ToList();
            var marker = Marker(today);
            var asked = await db.LeadActivities.AsNoTracking().Where(a => ids.Contains(a.LeadId) && a.Kind == AskedKind && a.Text.StartsWith(marker)).Select(a => a.LeadId).ToListAsync(ct);
            var stopped = await BroadcastPeople.StoppedAsync(db, ct);
            var sent = 0;
            foreach (var l in leads.GroupBy(x => x.Id).Select(g => g.First()))
            {
                if (asked.Contains(l.Id) || l.OptOut) continue;
                // One question per phone number a day, even when two leads share it.
                if (await db.WaMessages.AnyAsync(m => m.Phone == l.Phone && m.Source == Source && m.CreatedAt >= since, ct)) continue;
                if (stopped.Contains(l.Phone))
                {
                    db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = AskedKind, CreatedAt = now, Text = marker + ": not sent (they stopped WhatsApp messages)" });
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                var msg = await outbox.SendUseAsync(l.Phone, Use, "hi", new[] { LeadVisits.FirstName(l.Name) },
                    "Visit feedback question: अच्छा रहा / ठीक था / अच्छा नहीं", Source, null, l.Id, null, ct);
                var failed = msg.Status is "failed" or "blocked";
                db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = l.Id, Kind = AskedKind, CreatedAt = now,
                    Text = failed ? $"{marker}: not sent ({msg.Error})" : marker,
                });
                await db.SaveChangesAsync(ct);
                // A template WhatsApp refuses (not approved yet) fails for everyone: stop for tonight.
                if (failed && (msg.Error ?? "").Contains("template", StringComparison.OrdinalIgnoreCase)) break;
                if (!failed) sent++;
            }
            return sent;
        }

        /// <summary>The thank-you each answer gets. The review link goes to every answer alike.</summary>
        public static string ReplyText(string key, string? reviewLink)
        {
            var link = string.IsNullOrWhiteSpace(reviewLink) ? "" : reviewLink.Trim();
            return key switch
            {
                "good" => "बहुत शुक्रिया! आपकी बात सुनकर अच्छा लगा।" + (link.Length > 0 ? "\nअगर आप चाहें, तो अपना अनुभव Google पर दो लाइन में लिख सकते हैं, इससे इलाके के दूसरे लोगों को जानकारी मिलती है:\n" + link : ""),
                "okay" => "शुक्रिया, आपकी बात हम तक पहुँच गई। कुछ बेहतर हो सकता था तो यहीं लिख दें, हम ध्यान देंगे।" + (link.Length > 0 ? "\nअगर आप चाहें, तो Google पर भी अपना अनुभव लिख सकते हैं:\n" + link : ""),
                _ => "माफ़ कीजिए कि आपका अनुभव अच्छा नहीं रहा। हमारी टीम आपको जल्द कॉल करेगी। चाहें तो यहीं लिख दें कि क्या परेशानी हुई।" + (link.Length > 0 ? "\nअगर आप चाहें, तो Google पर भी अपनी बात लिख सकते हैं:\n" + link : ""),
            };
        }
    }

    /// <summary>Handles a tapped answer to the feedback question (from the WhatsApp webhook).</summary>
    public class VisitFeedbackReplies
    {
        private readonly IMarketingDbContext _db;
        private readonly WhatsAppOutbox _outbox;
        private readonly CallbackService _callbacks;
        private readonly DoctorAlertService _alerts;
        private readonly SeoListing _listing;

        public VisitFeedbackReplies(IMarketingDbContext db, WhatsAppOutbox outbox, CallbackService callbacks, DoctorAlertService alerts, SeoListing listing)
        {
            _db = db; _outbox = outbox; _callbacks = callbacks; _alerts = alerts; _listing = listing;
        }

        /// <summary>True when the message's words are an answer and a question went to this number in the last 3 days.</summary>
        public async Task<bool> IsAnswerAsync(string phone, string type, string? text, CancellationToken ct)
        {
            if (type is not ("button" or "text") || VisitFeedback.AnswerOf(text) == null) return false;
            var since = DateTime.UtcNow.AddDays(-3);
            return await _db.WaMessages.AnyAsync(m => m.Phone == phone && m.Direction == "out" && m.Source == VisitFeedback.Source && m.CreatedAt >= since && m.Status != "failed" && m.Status != "blocked", ct);
        }

        /// <summary>Saves the answer and replies once. A second tap on the same question is saved as nothing new.</summary>
        public async Task<bool> HandleAsync(string phone, string? text, Lead? lead, CancellationToken ct)
        {
            var key = VisitFeedback.AnswerOf(text);
            if (key == null) return false;
            var since = DateTime.UtcNow.AddDays(-3);
            var ask = await _db.WaMessages.AsNoTracking()
                .Where(m => m.Phone == phone && m.Direction == "out" && m.Source == VisitFeedback.Source && m.CreatedAt >= since && m.Status != "failed" && m.Status != "blocked")
                .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
            if (ask == null) return false;
            var leadId = lead?.Id ?? ask.LeadId;
            if (leadId == null) return false;
            if (await _db.LeadActivities.AnyAsync(a => a.LeadId == leadId && a.Kind == VisitFeedback.Kind && a.CreatedAt >= ask.CreatedAt, ct)) return true;

            var now = DateTime.UtcNow;
            _db.LeadActivities.Add(new LeadActivity { LeadId = leadId.Value, Kind = VisitFeedback.Kind, CreatedAt = now, Text = $"Visit feedback: {key} ({VisitFeedback.Label(key)})" });
            await _db.SaveChangesAsync(ct);

            string? link = null;
            try { link = _listing.Read().ReviewUri; } catch { /* no listing read yet: thank them without the link */ }
            var reply = await _outbox.SendTextAsync(phone, VisitFeedback.ReplyText(key, link), VisitFeedback.ReplySource, null, leadId, ct);
            if (key == "bad")
            {
                try { await _callbacks.CreateAsync(phone, lead?.Name, "Visit feedback: not good. Call, say sorry and listen.", null, null, "system", ct); }
                catch (ArgumentException) { }
                var name = lead?.Name ?? phone;
                await _alerts.SendAsync(new DoctorAlertService.Input
                {
                    Phone = phone, Kind = "complaint",
                    Problem = "Visit feedback: anubhav achha nahi raha",
                    Points = new List<string> { $"{name} ne visit ke baad 'achha nahi' chuna", "Team call karegi" },
                }, "system", null, ct);
            }
            await _db.SaveChangesAsync(ct);
            return reply.Status is not ("failed" or "blocked");
        }
    }
}
