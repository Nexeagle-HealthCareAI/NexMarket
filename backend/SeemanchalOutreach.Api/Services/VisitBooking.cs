using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Books a patient's visit in one go, so nobody is left half booked: the lead (made if the chat has none), the
    /// booking (1HMS for the Purnia OPD, or the visit day in NexMarket for Kishanganj or when 1HMS can't take it), the
    /// confirmation on WhatsApp with the map pin, the chat's labels, and the doctor's alert. Each step reports what
    /// happened; a step that fails doesn't undo the ones before it, and the result says what is left to do.
    /// </summary>
    public class VisitBookingService
    {
        private readonly IMarketingDbContext _db;
        private readonly HmsService _hms;
        private readonly WhatsAppOutbox _outbox;
        private readonly IAppSettings _settings;
        private readonly DoctorAlertService _alerts;

        public VisitBookingService(IMarketingDbContext db, HmsService hms, WhatsAppOutbox outbox, IAppSettings settings, DoctorAlertService alerts)
        {
            _db = db; _hms = hms; _outbox = outbox; _settings = settings; _alerts = alerts;
        }

        public sealed class Input
        {
            public string Phone { get; set; } = "";
            public Guid? LeadId { get; set; }
            /// <summary>The patient's name, as they wrote it (may differ from the person chatting).</summary>
            public string Name { get; set; } = "";
            public int? Age { get; set; }
            /// <summary>M | F | O</summary>
            public string? Sex { get; set; }
            public DateOnly Date { get; set; }
            /// <summary>HH:mm, optional (Kishanganj defaults to 14:00).</summary>
            public string? Time { get; set; }
            /// <summary>purnia (the hospital OPD, booked in 1HMS) | kishanganj (Dr Noori's Friday OPD, kept in NexMarket).</summary>
            public string Place { get; set; } = "purnia";
            /// <summary>The problem in plain words, no medicines or tests.</summary>
            public string? Reason { get; set; }
            /// <summary>Send the confirmation (and, for Purnia, the map pin) on WhatsApp.</summary>
            public bool Confirm { get; set; } = true;
            /// <summary>The confirmation in the patient's language; empty for the standard Hinglish one.</summary>
            public string? Message { get; set; }
            public bool AlertDoctor { get; set; } = true;
            /// <summary>Up to 6 short Hinglish points for the doctor.</summary>
            public List<string>? Points { get; set; }
            /// <summary>Book in 1HMS even though the doctor isn't sitting that day by its calendar.</summary>
            public bool Force { get; set; }
        }

        public sealed class Step
        {
            public string Name { get; set; } = "";
            /// <summary>done | skipped | failed</summary>
            public string Status { get; set; } = "done";
            public string Detail { get; set; } = "";
        }

        public sealed class Result
        {
            /// <summary>booked | needs_confirm | failed</summary>
            public string Outcome { get; set; } = "booked";
            public string? Message { get; set; }
            public Guid? LeadId { get; set; }
            /// <summary>1hms | nexmarket</summary>
            public string? BookedIn { get; set; }
            public DateOnly? Date { get; set; }
            public string? Time { get; set; }
            public List<Step> Steps { get; } = new();
            void Add(string n, string s, string d) => Steps.Add(new Step { Name = n, Status = s, Detail = d });
            public void Done(string n, string d) => Add(n, "done", d);
            public void Skip(string n, string d) => Add(n, "skipped", d);
            public void Fail(string n, string d) => Add(n, "failed", d);
        }

        public static bool IsKishanganj(string? place) => string.Equals(place?.Trim(), "kishanganj", StringComparison.OrdinalIgnoreCase);

        /// <summary>The checks made before anything is booked; null when the request is fine.</summary>
        public static string? Check(Input x, DateOnly today)
        {
            if ((x.Name ?? "").Trim().Length < 2) return "Give the patient's name.";
            if (x.Date < today) return "That day has passed.";
            if (x.Date > today.AddDays(60)) return "Pick a day up to 60 days ahead.";
            var place = (x.Place ?? "purnia").Trim().ToLowerInvariant();
            if (place is not ("purnia" or "kishanganj")) return "The place is purnia or kishanganj.";
            if (IsKishanganj(place) && x.Date.DayOfWeek != DayOfWeek.Friday) return $"{PracticeProfile.Current.DoctorShort} is in Kishanganj only on Fridays; {x.Date:dddd d MMM} isn't a Friday.";
            if (!string.IsNullOrWhiteSpace(x.Time) && !TimeSpan.TryParseExact(x.Time.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out _)) return "Give the time as HH:mm.";
            if (x.Age is < 0 or > 120) return "Check the age.";
            return null;
        }

        /// <summary>The standard confirmation, in simple Hinglish.</summary>
        public static string DefaultMessage(string name, DateOnly date, string? time, bool kishanganj, string? doctor, ClaudeDeskSettings place)
        {
            var who = string.IsNullOrWhiteSpace(doctor) ? "doctor" : doctor.Trim();
            var day = date.ToString("dddd, d MMMM", CultureInfo.InvariantCulture);
            var lines = new List<string>();
            if (kishanganj)
            {
                lines.Add($"✅ {name} ji, aapka appointment {day} ko Kishanganj mein {PracticeProfile.Current.DoctorShort} ke saath tay ho gaya hai. Dopahar 2 se shaam 6 baje ke beech aaiye.");
                lines.Add("📍 Sarkar Medical, Bijli Office ke saamne, Marwari College Road, Madina Market ke paas, Kishanganj");
            }
            else
            {
                var at = string.IsNullOrWhiteSpace(time) ? "" : " " + DateTime.Today.Add(TimeSpan.Parse(time, CultureInfo.InvariantCulture)).ToString("h:mm tt", CultureInfo.InvariantCulture) + " baje";
                lines.Add($"✅ {name} ji, aapka appointment {day}{at} ko {who} ke saath book ho gaya hai.");
                lines.Add($"📍 {place.PlaceName}, {place.PlaceAddress}");
                if (!string.IsNullOrWhiteSpace(place.MapsUrl)) lines.Add(place.MapsUrl);
            }
            lines.Add("Purani report aur parche saath laayein.");
            return string.Join("\n", lines);
        }

        public async Task<Result> BookAsync(Input x, string by, string? byName, CancellationToken ct)
        {
            var res = new Result();
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var bad = Check(x, today);
            if (bad != null) { res.Outcome = "failed"; res.Message = bad; return res; }
            var name = x.Name.Trim(); if (name.Length > 80) name = name[..80];
            var kishanganj = IsKishanganj(x.Place);
            var time = string.IsNullOrWhiteSpace(x.Time) ? (kishanganj ? "14:00" : null) : x.Time.Trim();
            var phone = LeadInbox.NormalizePhone(x.Phone);

            // 1. The lead: the one given, the one on the chat, or a new one made from the chat.
            Lead? lead = x.LeadId != null ? await _db.Leads.FirstOrDefaultAsync(l => l.Id == x.LeadId, ct) : null;
            if (x.LeadId != null && lead == null) { res.Outcome = "failed"; res.Message = "Lead not found."; return res; }
            phone ??= lead?.Phone;
            if (phone == null) { res.Outcome = "failed"; res.Message = "Give the patient's WhatsApp number."; return res; }
            var conv = await _db.WaConversations.FirstOrDefaultAsync(c => c.Phone == phone, ct);
            if (lead == null && conv?.LeadId != null) lead = await _db.Leads.FirstOrDefaultAsync(l => l.Id == conv.LeadId, ct);
            lead ??= await _db.Leads.FirstOrDefaultAsync(l => l.Phone == phone, ct);
            var now = DateTime.UtcNow;
            if (lead == null)
            {
                lead = new Lead
                {
                    Name = name, Phone = phone, Source = conv?.PartnerClientId != null ? "partner" : "whatsapp", PartnerClientId = conv?.PartnerClientId,
                    OwnerId = conv?.AssignedTo ?? (by.StartsWith("ai:") ? null : by), CreatedBy = by, CreatedAt = now, LastActivityAt = now,
                    LastInboundAt = conv?.LastInboundAt, LastMessage = conv?.LastMessage, Status = "new",
                };
                _db.Leads.Add(lead);
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "created", By = by, CreatedAt = now, Text = "Made a lead to book a visit" });
                if (conv != null)
                {
                    conv.LeadId = lead.Id;
                    foreach (var m in await _db.WaMessages.Where(m => m.Phone == phone && m.LeadId == null).ToListAsync(ct)) m.LeadId = lead.Id;
                }
                await _db.SaveChangesAsync(ct);
                res.Done("lead", "Made a lead for this number.");
            }
            else
            {
                if (conv != null && conv.LeadId == null) conv.LeadId = lead.Id;
                if (lead.Name.StartsWith('+') || string.IsNullOrWhiteSpace(lead.Name)) lead.Name = name;
                res.Done("lead", "Lead: " + lead.Name);
            }
            res.LeadId = lead.Id;

            // 2. The booking.
            var reason = string.IsNullOrWhiteSpace(x.Reason) ? null : x.Reason.Trim();
            string? doctorName = null;
            if (!kishanganj)
            {
                var cfg = _hms.Cfg;
                doctorName = cfg.DoctorName;
                var r = await _hms.BookAsync(new HmsService.BookInput
                {
                    LeadId = lead.Id, Phone = phone, Name = name, Age = x.Age, Sex = x.Sex, Date = x.Date, Time = time, Reason = reason, Language = "hinglish", Force = x.Force,
                }, by, byName, ct);
                if (r.Error == null)
                {
                    res.BookedIn = "1hms";
                    res.Done("booking", $"Booked in 1HMS for {r.Booking!.Date:ddd d MMM}{(r.Booking.Date != x.Date ? "" : "")}. 1HMS sends its own confirmation; the desk confirms the slot.");
                }
                else if (r.NeedsConfirm && r.Error.Contains("already has a 1HMS booking", StringComparison.Ordinal))
                {
                    // Asked twice: the first booking stands, and the rest still runs (confirmation, labels, doctor).
                    res.BookedIn = "1hms";
                    res.Skip("booking", "Already booked in 1HMS for that day.");
                }
                else if (r.NeedsConfirm)
                {
                    res.Outcome = "needs_confirm"; res.Message = r.Error;
                    res.Skip("booking", r.Error + " Nothing was sent. Ask them for another day, or book again with force if they're sure.");
                    await _db.SaveChangesAsync(ct);
                    return res;
                }
                else
                {
                    // 1HMS couldn't take it: keep the day in NexMarket so the reminders still go, and tell the desk.
                    await SetDayAsync(lead, x.Date, time, null, by, "1HMS couldn't book it: day kept in NexMarket", ct);
                    res.BookedIn = "nexmarket";
                    res.Fail("booking", r.Error + " The day is kept in NexMarket instead, so the reminders still go; the desk should enter it in 1HMS.");
                }
            }
            else
            {
                await SetDayAsync(lead, x.Date, time, LeadVisits.KishanganjDoctor, by, "Kishanganj OPD", ct);
                res.BookedIn = "nexmarket";
                res.Done("booking", $"Kishanganj visit kept in NexMarket for {x.Date:ddd d MMM}, {time}. Reminders go the evening before and that morning.");
            }
            res.Date = x.Date; res.Time = time;

            // 3. The confirmation on WhatsApp, only while a free reply is possible.
            var place = ClaudeDeskSettings.Load(_settings);
            if (!x.Confirm) res.Skip("confirmation", "Not asked for.");
            else if (conv == null || conv.LastInboundAt == null || conv.LastInboundAt < now.AddHours(-24))
                res.Skip("confirmation", "Their 24-hour reply window is closed; " + (res.BookedIn == "1hms" ? "1HMS sends its confirmation and" : "") + " NexMarket's reminders will reach them.");
            else if (conv.OptOut) res.Skip("confirmation", "They asked not to get WhatsApp messages.");
            else
            {
                var text = string.IsNullOrWhiteSpace(x.Message) ? DefaultMessage(name, x.Date, time, kishanganj, doctorName, place) : x.Message.Trim();
                if (text.Length > 1500) text = text[..1500];
                var guard = ClaudeDesk.Guard(text);
                if (guard != null) res.Fail("confirmation", "Not sent: " + guard);
                else
                {
                    var src = by.StartsWith("ai:") ? "ai" : "inbox";
                    var msg = await _outbox.SendTextAsync(phone, text, src, by, lead.Id, ct);
                    if (msg.Status == "sent") res.Done("confirmation", "Sent: " + LeadInbox.Shorten(text, 120));
                    else res.Fail("confirmation", "WhatsApp didn't take it: " + (msg.Error ?? msg.Status));
                    if (msg.Status == "sent" && !kishanganj)
                    {
                        var pin = await _outbox.SendLocationAsync(phone, place.Lat, place.Lng, place.PlaceName, place.PlaceAddress, place.MapsUrl, src, by, lead.Id, ct);
                        if (pin.Status == "sent") res.Done("location", "Map pin sent.");
                        else res.Fail("location", "Map pin not sent: " + (pin.Error ?? pin.Status));
                    }
                }
            }

            // 4. The chat's labels and note, so whoever opens it next knows.
            if (conv != null)
            {
                var add = new List<string> { "booked" };
                if (kishanganj) add.Add("kishanganj");
                conv.Labels = ChatLabels.Apply(conv.Labels, null, add, new[] { "waiting-day", "missed" });
                var line = $"Booked {name}{(x.Age != null ? ", " + x.Age : "")} for {x.Date:ddd d MMM}{(time != null ? " " + time : "")}{(kishanganj ? ", Kishanganj" : "")}";
                conv.Notes = ChatLabels.AppendNote(conv.Notes, line, by.StartsWith("ai:") ? "Claude" : FirstName(byName), now);
                conv.NotesAt = now; conv.NotesBy = by;
                res.Done("labels", "Labelled booked" + (kishanganj ? " and kishanganj" : "") + ".");
            }
            await _db.SaveChangesAsync(ct);

            // 5. The doctor.
            if (!x.AlertDoctor) res.Skip("doctor", "Not asked for.");
            else if (conv == null) res.Skip("doctor", "No WhatsApp chat with this number, so no alert.");
            else
            {
                var visit = $"{x.Date:ddd d MMM}{(time != null ? " " + time : "")}{(kishanganj ? ", Kishanganj" : ", Purnia OPD")}";
                var points = new List<string>();
                if (x.Age != null || x.Sex != null) points.Add($"{name}{(x.Age != null ? ", " + x.Age : "")}{(x.Sex is "M" ? " M" : x.Sex is "F" ? " F" : "")}");
                if (reason != null) points.Add(reason.Length > 190 ? reason[..190] : reason);
                points.AddRange((x.Points ?? new()).Where(p => !string.IsNullOrWhiteSpace(p)).Take(6 - points.Count));
                var a = await _alerts.SendAsync(new DoctorAlertService.Input { Phone = phone, Kind = AlertKinds.Booked, Problem = visit, Points = points }, by, null, ct);
                if (a.Ok) res.Done("doctor", $"{PracticeProfile.Current.DoctorShort} was told about the visit.");
                else if (a.Code == "already") res.Skip("doctor", a.Message ?? "Already told.");
                else res.Fail("doctor", a.Message ?? "The alert didn't go.");
            }

            res.Message = res.Steps.Any(s => s.Status == "failed") ? "Booked, but some steps need the desk: see the steps." : "Booked.";
            return res;
        }

        private async Task SetDayAsync(Lead lead, DateOnly day, string? time, string? doctor, string by, string how, CancellationToken ct)
        {
            if (lead.Status is "new" or "contacted" or "lost")
            {
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", By = by, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("appointment")} (visit booked)" });
                lead.Status = "appointment"; lead.ClosedAt = null; lead.LostReason = null;
            }
            LeadVisits.Set(_db, lead, day, time, doctor, by, how);
            lead.LastActivityAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        private static string FirstName(string? name) => (name ?? "Desk").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Desk";
    }
}
