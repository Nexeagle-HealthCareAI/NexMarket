using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Booking an OPD appointment inside WhatsApp. The instant reply to a new message carries an "Appointment lein"
    /// button; a tap starts a two-step chat. Step 1 asks, in one message, for what 1HMS needs (name, age, male or female,
    /// day) and the person types it all in one reply; only what is missing is asked again. Step 2 shows it to confirm.
    /// The number is their WhatsApp; a day closed in 1HMS is asked again with the open days.
    /// At the end it books the appointment in 1HMS (HmsService), moves the lead to Appointment, tells the desk and
    /// confirms in the same chat. A day left to the team is not booked: the desk calls to fix it.
    /// </summary>
    public class WaBookingBot
    {
        public const string StartLabel = "📅 Appointment lein";
        public const string Source = "booking";
        /// <summary>
        /// The step of a booking chat the bot gave up to a person: they asked something, sent a report, a staff member
        /// wrote, or the bot would only repeat itself. The desk (or Claude's rounds) answer from here; the bot stays quiet
        /// until they tap "Appointment lein" again.
        /// </summary>
        public const string Handed = "handed";
        /// <summary>The most messages the bot sends in one booking chat before it hands the chat to a person.</summary>
        public const int MaxAsks = 3;
        private static readonly TimeSpan Idle = TimeSpan.FromHours(6);

        private readonly IMarketingDbContext _db;
        private readonly WhatsAppOutbox _outbox;
        private readonly HmsService _hms;
        private readonly IPermissionService _perms;
        private readonly INotifier _notifier;
        private readonly ILogger<WaBookingBot> _log;

        public WaBookingBot(IMarketingDbContext db, WhatsAppOutbox outbox, HmsService hms, IPermissionService perms, INotifier notifier, ILogger<WaBookingBot> log)
        {
            _db = db; _outbox = outbox; _hms = hms; _perms = perms; _notifier = notifier; _log = log;
        }

        // ───────────────────────────── Meta's interactive messages ─────────────────────────────

        private static object Buttons(string body, params (string Id, string Title)[] buttons) => new
        {
            type = "button",
            body = new { text = Cut(body, 1024) },
            action = new { buttons = buttons.Take(3).Select(b => new { type = "reply", reply = new { id = b.Id, title = Cut(b.Title, 20) } }).ToArray() },
        };

        private static object List(string body, string button, string section, IEnumerable<(string Id, string Title, string? Desc)> rows) => new
        {
            type = "list",
            body = new { text = Cut(body, 1024) },
            action = new
            {
                button = Cut(button, 20),
                sections = new[] { new { title = Cut(section, 24), rows = rows.Take(10).Select(r => r.Desc == null ? (object)new { id = r.Id, title = Cut(r.Title, 24) } : new { id = r.Id, title = Cut(r.Title, 24), description = Cut(r.Desc, 72) }).ToArray() } },
            },
        };

        private static string Cut(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

        /// <summary>The instant reply with the button that starts booking.</summary>
        public static object StartButton(string body) => Buttons(body, ("bk_start", StartLabel));

        /// <summary>
        /// The instant reply with a picture on top (e.g. Memo waving hello) and the button that starts booking.
        /// WhatsApp fetches the picture from <paramref name="imageUrl"/>, so it must be a public https link to a JPG or PNG.
        /// </summary>
        public static object StartButton(string body, string? imageUrl)
        {
            if (!IsImageLink(imageUrl)) return StartButton(body);
            return new
            {
                type = "button",
                header = new { type = "image", image = new { link = imageUrl!.Trim() } },
                body = new { text = Cut(body, 1024) },
                action = new { buttons = new[] { new { type = "reply", reply = new { id = "bk_start", title = Cut(StartLabel, 20) } } } },
            };
        }

        /// <summary>A public https link to a JPG or PNG (what WhatsApp can fetch for a picture header).</summary>
        public static bool IsImageLink(string? url) =>
            Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            && Regex.IsMatch(u.AbsolutePath, @"\.(jpe?g|png)$", RegexOptions.IgnoreCase);

        /// <summary>The text of a template's quick-reply button that starts booking: "Appointment lein", "📅 Appointment lein", "Appointment book karein"…</summary>
        public static bool IsStartText(string? text)
        {
            var t = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^a-z\u0900-\u097f ]", "").Trim();
            return t is "appointment lein" or "appointment len" or "appointment book karein" or "book appointment" or "अपॉइंटमेंट लें" or "अपॉइंटमेंट बुक करें"
                // The missed-visit message's button.
                or "नया दिन चुनें" or "naya din chunein" or "naya din chune"
                // The follow-up recall's button.
                or "दिन चुनें" or "din chunein" or "din chune";
        }

        public static bool IsBookingReply(string? replyId) => replyId != null && replyId.StartsWith("bk_", StringComparison.Ordinal);

        /// <summary>Whether this number is in the middle of booking (a typed answer then belongs to the booking chat).</summary>
        public async Task<bool> ActiveAsync(string phone, CancellationToken ct)
        {
            var since = DateTime.UtcNow - Idle;
            return await _db.WaBookingFlows.AsNoTracking().AnyAsync(f => f.Phone == phone && f.Step != "done" && f.Step != "cancelled" && f.Step != Handed && f.UpdatedAt >= since, ct);
        }

        private Task Say(string phone, string text, Guid? leadId, CancellationToken ct) => _outbox.SendTextAsync(phone, text, Source, null, leadId, ct);
        private Task Ask(string phone, object interactive, string preview, Guid? leadId, CancellationToken ct) => _outbox.SendInteractiveAsync(phone, interactive, preview, Source, null, leadId, ct);

        // ───────────────────────────── The chat ─────────────────────────────
        // Two steps. 1: one message asks for everything needed (name, age, male or female, day) and the person types it
        // in one reply; whatever is missing is asked for again, only that. 2: a summary to confirm, then the booking.

        private static readonly HashSet<string> CancelWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "cancel", "nahi", "nahin", "no", "nahi chahiye", "nahin chahiye", "rehne do", "rahne do", "band karo", "abhi nahi", "नहीं", "नहीं चाहिए", "रहने दो",
        };

        /// <summary>
        /// One message from someone booking (or tapping "Appointment lein"). Returns false when it wasn't for the booking
        /// chat after all, so the desk and the usual replies handle it.
        /// </summary>
        public async Task<bool> HandleAsync(string phone, string? replyId, string type, string text, string? profileName, Lead? lead, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var flow = await _db.WaBookingFlows.FirstOrDefaultAsync(f => f.Phone == phone, ct);
            var t = (text ?? "").Trim();
            var leadId = lead?.Id;

            if (replyId == "bk_start")
            {
                if (flow == null) { flow = new WaBookingFlow { Phone = phone }; _db.WaBookingFlows.Add(flow); }
                flow.LeadId = leadId; flow.Step = "details"; flow.Name = null; flow.Age = null; flow.Sex = null; flow.Day = null; flow.Problem = null; flow.Town = null;
                flow.HmsBookingId = null; flow.DoneAt = null; flow.StartedAt = now; flow.UpdatedAt = now;
                // Details they already typed in the chat today ("Md Arshad, M, 40") count, so the bot doesn't ask again.
                var since = now.AddHours(-24);
                var earlier = await _db.WaMessages.Where(m => m.Phone == phone && m.Direction == "in" && m.Type == "text" && m.CreatedAt >= since)
                    .OrderBy(m => m.CreatedAt).Select(m => m.Text).Take(20).ToListAsync(ct);
                var today = DateOnly.FromDateTime(IstClock.NowIst);
                foreach (var e in earlier) TakeEarlier(flow, ReadDetails(e, today));
                if (flow.Name != null || flow.Age != null || flow.Sex != null) { await NextAsync(flow, ct); return true; }
                await Say(phone, AskAllText, leadId, ct);
                return true;
            }
            if (flow == null || flow.Step is "done" or "cancelled" or Handed || flow.UpdatedAt < now - Idle) return false;
            flow.LeadId ??= leadId;
            // A photo, voice note or document mid-booking (often a report): a person looks at it, the bot steps aside.
            if (type is not ("text" or "button")) return await HandOverAsync(flow, lead, "sent a photo or file", ct);
            // Someone on the desk (or Claude) wrote in this chat since the booking began: the bot steps aside.
            var started = flow.StartedAt;
            if (await _db.WaMessages.AsNoTracking().AnyAsync(m => m.Phone == phone && m.Direction == "out" && m.CreatedAt >= started
                    && m.Source != Source && m.Source != "auto" && m.Status != "failed" && m.Status != "blocked", ct))
                return await HandOverAsync(flow, lead, "the desk is talking to them", ct);
            flow.UpdatedAt = now;
            if (replyId == "bk_cancel" || (replyId == null && CancelWords.Contains(t.TrimEnd('.', '!', '।'))))
            {
                flow.Step = "cancelled";
                await Say(phone, "Theek hai, abhi booking rok di hai. Jab chahein yahan likh dijiye, team madad karegi.", leadId, ct);
                return true;
            }
            if (replyId == "bk_edit")
            {
                flow.Step = flow.Day == null && flow.Step == "confirm_anyday" ? "details_anyday" : "details";
                await Say(phone, "Jo badalna hai wahi likh dijiye, jaise: *parso* ya *umar 52* ya *naam Salma Khatoon*.", leadId, ct);
                return true;
            }
            var confirming = flow.Step is "confirm" or "confirm_anyday";
            if (confirming && (replyId == "bk_ok" || (replyId == null && Yes.IsMatch(t)))) return await BookAsync(flow, lead, ct);
            if (replyId != null) { await NextAsync(flow, ct); return true; } // a button from an earlier question

            // Anything typed (in step 1, or a correction in step 2) is read for all the details at once; later answers replace earlier ones.
            var d = ReadDetails(t, DateOnly.FromDateTime(IstClock.NowIst));
            // A question, a remark or a message with none of the details ("Fees kitna hai", "Prostate me cyst h", "Okh", ".")
            // isn't an answer: the bot never asks the same thing again, it hands the chat to a person.
            if (d.Name == null && d.Age == null && d.Sex == null && d.Day == null && !d.AnyDay)
            {
                if (d.Problem != null) flow.Problem ??= d.Problem;
                return await HandOverAsync(flow, lead, t.Contains('?') || d.NotAnAnswer ? "asked a question" : "wrote something other than the details", ct);
            }
            // A one-word "name" never replaces a name they already gave ("Rahul Kumar" then "Okh").
            if (d.Name != null && flow.Name != null && !d.Name.Contains(' ') && !Regex.IsMatch(t, @"\b(naam|name)\b|नाम", RegexOptions.IgnoreCase)) d = d with { Name = null };
            var anyDay = flow.Step.EndsWith("_anyday", StringComparison.Ordinal) || d.AnyDay;
            if (d.Name != null) flow.Name = d.Name;
            if (d.Age != null) flow.Age = d.Age;
            if (d.Sex != null) flow.Sex = d.Sex;
            if (d.Problem != null) flow.Problem = d.Problem;
            if (OrgText.IsFirst && d.KishanganjOpd) flow.Town = KishanganjOpd;
            else if (d.Town != null && flow.Town != KishanganjOpd) flow.Town = d.Town;
            if (d.Day != null) { flow.Day = d.Day; anyDay = false; }
            else if (d.AnyDay) flow.Day = null;
            flow.Step = anyDay ? "details_anyday" : "details";

            // Kishanganj is Fridays only, 2 to 6 pm.
            if (flow.Town == KishanganjOpd && flow.Day is DateOnly kd && kd.DayOfWeek != DayOfWeek.Friday)
            {
                flow.Day = null;
                await Say(phone, $"Kishanganj mein {PracticeProfile.Current.DoctorShort} sirf Friday ko dopahar 2 se 6 baje baithte hain. Kaunsa Friday theek rahega? Agla Friday {NextFriday(DateOnly.FromDateTime(IstClock.NowIst)).ToString("d MMM", CultureInfo.InvariantCulture)} hai.", leadId, ct);
                return true;
            }
            // A day the doctor has no OPD (by 1HMS) is asked again, with the open days.
            if (flow.Town != KishanganjOpd && flow.Day is DateOnly picked)
            {
                var open = await OpenDaysAsync(ct);
                if (open.Count > 0 && !open.Contains(picked) && picked <= open.Max())
                {
                    flow.Day = null;
                    await Say(phone, $"{picked.ToString("ddd d MMM", CultureInfo.InvariantCulture)} ko {PracticeProfile.Current.DoctorShort} ka OPD nahi hai. Inme se koi din likh dijiye: {DayList(open)}", leadId, ct);
                    return true;
                }
            }
            await NextAsync(flow, ct);
            return true;
        }

        private static readonly Regex Yes = new(@"^(haan|han|ha|haa|yes|ok|okay|theek|thik|sahi|book|हाँ|हां|ठीक|सही)\b", RegexOptions.IgnoreCase);

        private const string AskAllText =
            "Appointment ke liye ek hi message mein ye likh dijiye:\n\n1. Patient ka naam\n2. Umar\n3. Male ya female\n4. Kis din aana hai (aaj, kal, parso ya date)\n\n" +
            "Jaise: *Rahul Kumar, 45, male, kal*\n\nDin team se tay karwana ho to din ki jagah *team bataye* likhiye. OPD roz 10 se 4 baje.";

        /// <summary>What is still missing, in the words the question uses.</summary>
        private static List<string> Missing(WaBookingFlow f)
        {
            var m = new List<string>();
            if (f.Name == null) m.Add("patient ka naam");
            if (f.Age == null) m.Add("umar");
            if (f.Sex == null) m.Add("male ya female");
            if (f.Day == null && f.Step != "details_anyday" && f.Step != "confirm_anyday") m.Add("kis din aana hai (aaj, kal, parso ya date)");
            return m;
        }

        /// <summary>The question asking for only what is missing (null when nothing is).</summary>
        public static string? AskText(WaBookingFlow flow)
        {
            var missing = Missing(flow);
            if (missing.Count == 0) return null;
            var got = flow.Name != null || flow.Age != null || flow.Sex != null || flow.Day != null;
            var list = missing.Count == 1 ? missing[0] : string.Join(", ", missing.Take(missing.Count - 1)) + " aur " + missing[^1];
            return got ? $"Shukriya{(flow.Name != null ? $" {FirstName(flow.Name)} ji" : "")}. Bas {list} bhi likh dijiye." : AskAllText;
        }

        /// <summary>
        /// Asks for only what is missing, or moves to the confirmation when nothing is. The bot never sends the same
        /// question twice in a row and sends at most <see cref="MaxAsks"/> questions in one chat: after that a person takes over.
        /// </summary>
        private async Task NextAsync(WaBookingFlow flow, CancellationToken ct)
        {
            var confirm = flow.Step is "confirm" or "confirm_anyday" || Missing(flow).Count == 0;
            var asked = await _db.WaMessages.AsNoTracking()
                .Where(m => m.Phone == flow.Phone && m.Direction == "out" && m.Source == Source && m.CreatedAt >= flow.StartedAt)
                .OrderByDescending(m => m.CreatedAt).Select(m => m.Text).ToListAsync(ct);
            if (confirm)
            {
                if (flow.Step is not ("confirm" or "confirm_anyday")) flow.Step = flow.Day == null ? "confirm_anyday" : "confirm";
                if (asked.Count >= MaxAsks + 1) { await HandOverAsync(flow, null, "the bot asked enough times", ct); return; }
                await AskConfirmAsync(flow, ct);
                return;
            }
            var text = AskText(flow)!;
            if (ShouldHandOver(asked, text)) { await HandOverAsync(flow, null, "the bot would only repeat itself", ct); return; }
            await Say(flow.Phone, text, flow.LeadId, ct);
        }

        /// <summary>
        /// Whether the bot should stop and hand the chat to a person instead of sending <paramref name="next"/>:
        /// it already sent exactly that as its last message, or it has asked <see cref="MaxAsks"/> times in this chat.
        /// <paramref name="askedNewestFirst"/> are the bot's messages in this booking chat, newest first.
        /// </summary>
        public static bool ShouldHandOver(IReadOnlyList<string> askedNewestFirst, string next) =>
            askedNewestFirst.Count >= MaxAsks || (askedNewestFirst.Count > 0 && askedNewestFirst[0].Trim() == next.Trim());

        /// <summary>
        /// The bot steps aside: the chat goes back to the desk (and Claude's rounds), with a line on the lead saying why.
        /// The person gets no message from the bot; a person answers them. Returns false so the message is handled as usual.
        /// </summary>
        private async Task<bool> HandOverAsync(WaBookingFlow flow, Lead? lead, string why, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            flow.Step = Handed;
            flow.UpdatedAt = now;
            var leadId = lead?.Id ?? flow.LeadId;
            if (leadId != null)
                _db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = leadId.Value, Kind = "note", By = "whatsapp", CreatedAt = now,
                    Text = $"WhatsApp booking chat handed to the desk ({why}). Please reply to them" +
                        (flow.Name != null || flow.Age != null || flow.Sex != null || flow.Day != null
                            ? $"; they gave: {string.Join(" · ", new[] { flow.Name, flow.Age?.ToString(), flow.Sex, flow.Day?.ToString("d MMM", CultureInfo.InvariantCulture) }.Where(x => x != null))}."
                            : "."),
                });
            await _db.SaveChangesAsync(ct);
            return false;
        }

        /// <summary>The doctor's OPD days in the next 12, from 1HMS when it answers within 5 seconds (empty when it doesn't).</summary>
        private async Task<List<DateOnly>> OpenDaysAsync(CancellationToken ct)
        {
            var nowIst = IstClock.NowIst;
            var today = DateOnly.FromDateTime(nowIst);
            var first = nowIst.Hour < 14 ? today : today.AddDays(1);
            var days = Enumerable.Range(0, 12).Select(i => first.AddDays(i)).ToList();
            var cfg = _hms.Cfg;
            if (!cfg.Ready) return new();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var checks = days.ToDictionary(d => d, d => _hms.AvailabilityAsync(cfg.DoctorId!, d, cts.Token));
            try { await Task.WhenAll(checks.Values); } catch { /* a slow or failed check just keeps that day */ }
            if (checks.Values.All(c => !c.IsCompletedSuccessfully)) return new();
            return checks.Where(c => !(c.Value.IsCompletedSuccessfully && c.Value.Result.Error == null && c.Value.Result.Available == false)).Select(c => c.Key).OrderBy(d => d).ToList();
        }

        private static string DayList(List<DateOnly> days)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            return string.Join(", ", days.Take(6).Select(d => (d == today ? "aaj " : d == today.AddDays(1) ? "kal " : "") + d.ToString("ddd d MMM", CultureInfo.InvariantCulture)));
        }

        private Task AskConfirmAsync(WaBookingFlow flow, CancellationToken ct)
        {
            var lines = new List<string> { "Ye jaankari sahi hai?", "", $"👤 Naam: {flow.Name}" };
            var who = string.Join(", ", new[] { flow.Age != null ? $"{flow.Age} saal" : null, flow.Sex == "M" ? "Male" : flow.Sex == "F" ? "Female" : null }.Where(x => x != null));
            if (who.Length > 0) lines.Add($"🧑 {who}");
            var kishanganj = flow.Town == KishanganjOpd;
            lines.Add(flow.Day != null ? $"📅 Din: {flow.Day.Value.ToString("dddd, d MMM", CultureInfo.InvariantCulture)}, {(kishanganj ? "2 – 6 pm" : "OPD 10 am – 4 pm")}" : "📅 Din: team call karke tay karegi");
            if (flow.Problem != null) lines.Add($"🩺 Takleef: {flow.Problem}");
            lines.Add("");
            var names = PracticeProfile.Current;
            lines.Add(names.DoctorWithTitle);
            lines.Add(kishanganj ? "📍 Sarkar Medical, Bijli Office ke saamne, Marwari College Road, Madina Market ke paas, Kishanganj" : names.HospitalInTown);
            var body = string.Join("\n", lines);
            return Ask(flow.Phone, Buttons(body, ("bk_ok", "✅ Book karein"), ("bk_edit", "✏️ Badlein"), ("bk_cancel", "❌ Abhi nahi")),
                body + "\n[ ✅ Book karein ] [ ✏️ Badlein ] [ ❌ Abhi nahi ]", flow.LeadId, ct);
        }

        private async Task<bool> BookAsync(WaBookingFlow flow, Lead? lead, CancellationToken ct)
        {
            var phone = flow.Phone;
            var now = DateTime.UtcNow;
            var details = string.Join(" · ", new[]
            {
                flow.Name, flow.Age != null ? $"{flow.Age} y" : null, flow.Sex, flow.Problem, flow.Town,
                flow.Day != null ? flow.Day.Value.ToString("ddd d MMM", CultureInfo.InvariantCulture) : "day: team to fix",
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            await _db.SaveChangesAsync(ct); // the lead and this message must be saved before 1HMS's booking reads the lead

            string reply;
            bool booked;
            if (flow.Town == KishanganjOpd && flow.Day != null && lead != null)
            {
                var day = flow.Day.Value.ToString("dddd, d MMM", CultureInfo.InvariantCulture);
                LeadVisits.Set(_db, lead, flow.Day, "14:00", LeadVisits.KishanganjDoctor, "whatsapp", "Kishanganj OPD picked in the WhatsApp booking chat");
                if (lead.Status is "new" or "contacted" or "lost")
                {
                    _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", By = "whatsapp", CreatedAt = now, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("appointment")} (Kishanganj OPD on WhatsApp)" });
                    lead.Status = "appointment"; lead.ClosedAt = null; lead.LostReason = null;
                }
                booked = true;
                reply = $"✅ Appointment tay ho gaya\n\n👤 {flow.Name}\n📅 {day}, dopahar 2 se shaam 6 baje\n🩺 {PracticeProfile.Current.DoctorWithTitle}\n📍 Sarkar Medical, Bijli Office ke saamne, Marwari College Road, Madina Market ke paas, Kishanganj\n\nAate waqt purani report aur parchi saath laayein.";
                flow.Step = "done"; flow.DoneAt = now; flow.UpdatedAt = now;
                await Say(phone, reply, lead.Id, ct);
                var desk = lead.OwnerId != null ? new List<string> { lead.OwnerId } : await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
                _notifier.Notify(new NotifyJob
                {
                    To = desk, Kind = "lead", Title = $"Kishanganj OPD on WhatsApp: {flow.Name}", Body = details + " · kept in NexMarket (not 1HMS)",
                    Link = $"lead:{lead.Id}", RefId = lead.Id.ToString(),
                });
                return true;
            }
            booked = false;
            if (flow.Day == null || !_hms.Cfg.Ready)
            {
                reply = $"Shukriya {FirstName(flow.Name!)} ji, aapki jaankari team ko mil gayi hai. Team aapko isi number par call karke din aur samay tay karegi.";
                if (lead != null) _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", By = "whatsapp", CreatedAt = now, Text = $"Asked for an appointment on WhatsApp ({details}). Call to fix the day{(_hms.Cfg.Ready ? "" : "; 1HMS isn't connected, so it wasn't booked there")}." });
            }
            else
            {
                var r = await _hms.BookAsync(new HmsService.BookInput
                {
                    LeadId = lead?.Id, Phone = phone, Name = flow.Name, Age = flow.Age, Sex = flow.Sex, City = flow.Town, Date = flow.Day,
                    Reason = flow.Problem ?? "OPD consultation", Language = "hinglish",
                }, "whatsapp", "WhatsApp booking", ct);
                var day = flow.Day.Value.ToString("dddd, d MMM", CultureInfo.InvariantCulture);
                if (r.NeedsConfirm && r.Error != null && r.Error.Contains("already has", StringComparison.Ordinal))
                    reply = $"{FirstName(flow.Name!)} ji ka {day} ka appointment pehle se book hai. Team aapko call karke time pakka karegi.";
                else if (r.Booking != null && r.Error == null)
                {
                    booked = true;
                    flow.HmsBookingId = r.Booking.Id;
                    reply = $"✅ Appointment book ho gaya\n\n👤 {flow.Name}\n📅 {day}, OPD 10 am – 4 pm\n🩺 {PracticeProfile.Current.DoctorWithTitle}\n🏥 {(OrgText.IsFirst ? "Glisan Akbari Super Speciality Hospital, Dharamshala Road, Line Bazar, Purnia" : PracticeProfile.Current.Address is { Length: > 0 } ad ? ad : PracticeProfile.Current.HospitalInTown)}\n\nHospital ki team call karke aapka time pakka karegi. Aate waqt purani report aur parchi saath laayein.";
                }
                else
                {
                    _log.LogWarning("WhatsApp booking for {Phone} not booked in 1HMS: {Error}", phone, r.Error);
                    reply = $"Shukriya {FirstName(flow.Name!)} ji, aapki jaankari team ko mil gayi hai. Team aapko isi number par call karke {day} ka appointment pakka karegi.";
                    if (lead != null) _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", By = "whatsapp", CreatedAt = now, Text = $"Asked for an appointment on WhatsApp ({details}) but 1HMS didn't book it: {r.Error}. Call to confirm." });
                }
            }
            // A day picked in the chat but not booked in 1HMS still counts: the desk sees it under Visits and reminders go out.
            if (!booked && flow.Day != null && lead != null)
            {
                if (lead.Status is "new" or "contacted" or "lost")
                {
                    _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", By = "whatsapp", CreatedAt = now, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("appointment")} (picked a day on WhatsApp)" });
                    lead.Status = "appointment"; lead.ClosedAt = null; lead.LostReason = null;
                }
                LeadVisits.Set(_db, lead, flow.Day, null, null, "whatsapp", "picked in the WhatsApp booking chat");
            }
            flow.Step = "done";
            flow.DoneAt = now;
            flow.UpdatedAt = now;
            await Say(phone, reply, lead?.Id, ct);

            var to = lead?.OwnerId != null ? new List<string> { lead.OwnerId } : await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            _notifier.Notify(new NotifyJob
            {
                To = to, Kind = "lead",
                Title = booked ? $"Booked on WhatsApp: {flow.Name}" : $"Wants an appointment: {flow.Name}",
                Body = details + (booked ? " · in 1HMS, confirm the slot" : " · call to fix it"),
                Link = lead != null ? $"lead:{lead.Id}" : $"wa:{phone}",
                RefId = lead?.Id.ToString() ?? phone,
            });
            return true;
        }

        // ───────────────────────────── Reading answers ─────────────────────────────

        public sealed record Details(string? Name, int? Age, string? Sex, DateOnly? Day, bool AnyDay, string? Problem)
        {
            /// <summary>A town they named ("Kishanganj", "Araria"): never taken for the name.</summary>
            public string? Town { get; init; }
            /// <summary>They want the doctor's Friday OPD in Kishanganj ("Kishanganj mein Friday ko").</summary>
            public bool KishanganjOpd { get; init; }
            /// <summary>A question or a remark ("Fees kitna hai"), not booking details.</summary>
            public bool NotAnAnswer { get; init; }
        }

        /// <summary>Stored in the flow's Town when they asked for the Kishanganj Friday OPD rather than the hospital.</summary>
        public const string KishanganjOpd = "Kishanganj OPD";

        private static readonly Regex DayWords = new(
            @"\b(aaj|aj|today|parso|parson|day after tomorrow|kal|tomorrow)\b|(?<![\u0900-\u097F])(आज|परसों|कल)(?![\u0900-\u097F])" +
            @"|\b\d{1,2}\s*(?:[/\-.]\s*\d{1,2}|\s*(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*|\s*(?:tarikh|tareekh|tarik|date|तारीख))\b" +
            @"|\b(somvar|somwar|monday|mangalvar|mangalwar|mangal|tuesday|budhvar|budhwar|budh|wednesday|guruvar|guruwar|brihaspativar|thursday|shukravar|shukrawar|jumma|juma|friday|shanivar|shaniwar|saturday|ravivar|raviwar|itwar|etwar|sunday)\b",
            RegexOptions.IgnoreCase);
        private static readonly Regex AnyDayWords = new(@"\b(team\s*(bataye|batayegi|bata\s*de|tay\s*kare)|koi\s*bhi\s*din|kabhi\s*bhi|any\s*day)\b|टीम बताए|कोई भी दिन", RegexOptions.IgnoreCase);
        private static readonly Regex SexWords = new(@"\b(female|male|mahila|aurat|ladki|stri|purush|aadmi|admi|ladka|mard|f|m)\b|(?<![\u0900-\u097F])(फीमेल|फ़ीमेल|मेल|महिला|औरत|लड़की|स्त्री|पुरुष|आदमी|लड़का|मर्द)(?![\u0900-\u097F])", RegexOptions.IgnoreCase);
        /// <summary>Towns people come from or name for the visit; a town is never a name.</summary>
        private static readonly Regex TownWords = new(
            @"\b(kishanganj|kishangunj|kisanganj|purnia|purnea|katihar|araria|forbesganj|farbisganj|bahadurganj|thakurganj|kasba|banmankhi|baisi|amour|dalkhola|islampur|raiganj|siliguri|supaul|saharsa|madhepura|kochadhaman|pothia|dighalbank|terhagachh|jokihat|barsoi|balrampur|rupauli|dhamdaha|salmari|naugachia|bhagalpur)\b" +
            @"|(?<![\u0900-\u097F])(किशनगंज|पूर्णिया|पुर्णिया|कटिहार|अररिया|फारबिसगंज|बहादुरगंज|ठाकुरगंज|कसबा|बनमनखी|बायसी|अमौर|डालखोला|इस्लामपुर|रायगंज|सिलीगुड़ी|सुपौल|सहरसा|मधेपुरा)(?![\u0900-\u097F])",
            RegexOptions.IgnoreCase);
        private static readonly Regex KishanganjWord = new(@"kish?an?g[ua]nj|किशनगंज", RegexOptions.IgnoreCase);
        /// <summary>Words of a question or a remark, which never appear in a person's name.</summary>
        private static readonly Regex NotNameWords = new(
            @"\b(kitna|kitne|kitni|kya|kiya|kab|kaise|kahan|kaha|kyu|kyun|kyon|kaun|fees?|charges?|kharch|kharcha|kharchaa|cost|price|estimate|approx|minimum|dawai|dawa|dawaai|medicine|tablet|report|cyst|update|check|msg|message|copy|paste|tb|tab|phir|okh|okk|ohk|hm|hmm|hmmm|accha|acha|achha|yehi|yahi|wahi|bta|btao|skte|paisa|paise|rupaye?|rs|doctor|dr|daktar|sahab|saheb|sir|madam|hospital|opd|clinic|bataiye|batayen|batao|bata|hello|hi|hii|ok|okay|haan|han|nahi|nahin|theek|thik|salaam|salam|assalam|namaste|thanks|thank|shukriya|please|plz|pls|mil|milenge|baithte|aate|aayenge|kidhar|abhi|wahan|yahan|sakte|sakta|sakti|chahta|chahti|what|when|where|how|who|which|time|timing)\b" +
            @"|(?<![\u0900-\u097F])(कितना|कितने|कितनी|क्या|कब|कैसे|कहाँ|कहां|क्यों|कौन|फीस|फ़ीस|खर्चा|खर्च|दवा|दवाई|रिपोर्ट|अच्छा|पैसा|रुपये|डॉक्टर|डाक्टर|साहब|सर|अस्पताल|बताइए|बताइये|बताओ|बताएं|नमस्ते|धन्यवाद|शुक्रिया|ठीक|हाँ|हां|नहीं|मिलेंगे|बैठते|आते)(?![\u0900-\u097F])",
            RegexOptions.IgnoreCase);
        private static readonly Regex AgeWords = new(@"\b(?:umar|umr|age|aayu)?\s*[:\-]?\s*(\d{1,3})\s*(?:saal|sal|years?|yrs?|y|वर्ष|साल)?\b", RegexOptions.IgnoreCase);
        private static readonly Regex ProblemWords = new(@"\b(pathri|pathar|patthar|stone|kidney|peshab|pesab|urine|jalan|prostate|khoon|dard|infection)\b[^,\n]*|पथरी|पेशाब|प्रोस्टेट|जलन", RegexOptions.IgnoreCase);
        private static readonly Regex Filler = new(
            @"\b(mera|meri|mere|naam|name|patient|ka|ki|ke|ko|hai|he|h|hain|aana|aaunga|aayenge|ayenge|aaenge|din|date|appointment|ji|jee|se|me|mein|liye|for|on|aur|and|umar|umr|age|saal|sal|years?|yrs?|is|my|the|of|at|chahiye|dikhana|dikhane|book|karna|karein|kar|do|de|dijiye|sex|gender|ling)\b|मेरा|नाम|का|की|के|को|है|और|साल|उम्र|दिन",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// All the details from one typed message, such as "Rahul Kumar, 45, male, kal" or "salma khatoon 38 mahila 18 dec pathri".
        /// The day is read first (so "18 dec" isn't taken for an age), then male or female, the age, the problem, and what is left is the name.
        /// </summary>
        public static Details ReadDetails(string text, DateOnly today)
        {
            var t = " " + (text ?? "").Replace('\n', ',') + " ";
            DateOnly? day = null;
            var anyDay = AnyDayWords.IsMatch(t);
            t = AnyDayWords.Replace(t, " ");
            var dm = DayWords.Match(t);
            if (dm.Success)
            {
                var raw = Regex.Replace(dm.Value, @"\s*(tarikh|tareekh|tarik|date|तारीख)", "", RegexOptions.IgnoreCase).Trim();
                day = ParseDay(raw, today) ?? WeekDay(raw, today);
                if (day != null) t = t.Remove(dm.Index, dm.Length).Insert(dm.Index, " ");
            }
            string? sex = null;
            var sm = SexWords.Match(t);
            if (sm.Success) { sex = ParseAgeSex(sm.Value).Sex; t = SexWords.Replace(t, " "); } // "लड़का मेल": both words say male, neither is a name
            int? age = null;
            foreach (Match m in AgeWords.Matches(t))
                if (int.TryParse(m.Groups[1].Value, out var a) && a is >= 1 and <= 110) { age = a; t = t.Remove(m.Index, m.Length).Insert(m.Index, " "); break; }
            string? problem = null;
            var pm = ProblemWords.Match(t);
            if (pm.Success) { problem = pm.Value.Trim(' ', ',', '.'); if (problem.Length > 160) problem = problem[..160]; t = t.Remove(pm.Index, pm.Length).Insert(pm.Index, " "); }
            string? town = null;
            var kishanganjOpd = false;
            var tm = TownWords.Match(t);
            if (tm.Success)
            {
                town = Regex.IsMatch(tm.Value, "[a-z]", RegexOptions.IgnoreCase) ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tm.Value.ToLowerInvariant()) : tm.Value;
                // "Kishanganj mein", "Kishanganj wala OPD", or Kishanganj with a Friday: the doctor's Friday OPD there, not where they live.
                if (KishanganjWord.IsMatch(tm.Value))
                {
                    var after = t[(tm.Index + tm.Length)..];
                    kishanganjOpd = Regex.IsMatch(after, @"^\s*(mein|me|mai|में|wala|wale|vala|opd|clinic)\b", RegexOptions.IgnoreCase)
                        || (day is DateOnly fri && fri.DayOfWeek == DayOfWeek.Friday);
                    town = "Kishanganj";
                }
                t = TownWords.Replace(t, " ");
            }
            var notAnAnswer = NotNameWords.IsMatch(t);
            var rest = Filler.Replace(t, " ");
            rest = Regex.Replace(rest, @"[,;:.!\-/()]+", " ");
            rest = Regex.Replace(rest, @"\s+", " ").Trim();
            // "rahul kumar" → "Rahul Kumar"; a name typed with capitals or in Hindi stays as typed.
            if (Regex.IsMatch(rest, "[a-z]") && rest == rest.ToLowerInvariant()) rest = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(rest);
            // A question or a remark ("Fees kitna hai", "Dr sahab kab milenge") is never a name.
            var name = rest.Length > 0 && !notAnAnswer ? CleanName(rest) : null;
            return new Details(name, age, sex, day, anyDay && day == null, problem)
            {
                Town = town, KishanganjOpd = kishanganjOpd,
                NotAnAnswer = notAnAnswer && name == null && age == null && sex == null && day == null && !anyDay,
            };
        }

        /// <summary>"somvar", "friday", "jumma": the next such day (today counts if it is that day).</summary>
        public static DateOnly? WeekDay(string s, DateOnly today)
        {
            var t = s.Trim().ToLowerInvariant();
            DayOfWeek? want =
                Regex.IsMatch(t, "^(somvar|somwar|monday)") ? DayOfWeek.Monday :
                Regex.IsMatch(t, "^(mangal|tuesday)") ? DayOfWeek.Tuesday :
                Regex.IsMatch(t, "^(budh|wednesday)") ? DayOfWeek.Wednesday :
                Regex.IsMatch(t, "^(guru|brihaspati|thursday)") ? DayOfWeek.Thursday :
                Regex.IsMatch(t, "^(shukra|jumm?a|friday)") ? DayOfWeek.Friday :
                Regex.IsMatch(t, "^(shani|saturday)") ? DayOfWeek.Saturday :
                Regex.IsMatch(t, "^(ravi|itwar|etwar|sunday)") ? DayOfWeek.Sunday : null;
            if (want == null) return null;
            for (var i = 0; i < 7; i++) if (today.AddDays(i).DayOfWeek == want) return today.AddDays(i);
            return null;
        }

        /// <summary>
        /// Details from a message typed before the booking chat began. A name counts only when the same message also gave
        /// the age or male/female, so a greeting or a question never becomes the patient's name; the day is left to the chat.
        /// </summary>
        public static void TakeEarlier(WaBookingFlow flow, Details d)
        {
            if (d.NotAnAnswer) return;
            if (d.Name != null && (d.Age != null || d.Sex != null)) flow.Name = d.Name;
            if (d.Age != null) flow.Age = d.Age;
            if (d.Sex != null) flow.Sex = d.Sex;
            if (d.Problem != null) flow.Problem = d.Problem;
            if (OrgText.IsFirst && d.KishanganjOpd) flow.Town = KishanganjOpd;
        }

        private static DateOnly NextFriday(DateOnly today)
        {
            for (var i = 0; i < 7; i++) if (today.AddDays(i).DayOfWeek == DayOfWeek.Friday) return today.AddDays(i);
            return today;
        }

        private static string FirstName(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;

        /// <summary>A name from what they typed: letters, 2–60 characters, without "mera naam … hai".</summary>
        public static string? CleanName(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var t = s.Trim();
            t = Regex.Replace(t, @"^(mera\s+naam|my\s+name\s+is|naam|name|patient\s+ka\s+naam|मेरा\s+नाम|नाम)\s*[:\-]?\s*", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s+(hai|he|h|है)\.?$", "", RegexOptions.IgnoreCase).Trim(' ', '.', ',', '!');
            if (t.Length is < 2 or > 60 || t.Contains('?') || !Regex.IsMatch(t, @"\p{L}") || Regex.IsMatch(t, @"\d{4,}") || t.StartsWith('+')) return null;
            return t;
        }

        public static (int? Age, string? Sex) ParseAgeSex(string s)
        {
            var t = s.ToLowerInvariant();
            int? age = null;
            var m = Regex.Match(t, @"\b(\d{1,3})\b");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var a) && a is >= 1 and <= 110) age = a;
            string? sex = null;
            if (Regex.IsMatch(t, @"(\bfemale\b|\bf\b|mahila|aurat|ladki|\bstri\b|महिला|औरत|लड़की|स्त्री)")) sex = "F";
            else if (Regex.IsMatch(t, @"(\bmale\b|\bm\b|purush|aadmi|admi|ladka|\bmard\b|पुरुष|आदमी|लड़का|मर्द)")) sex = "M";
            return (age, sex);
        }

        /// <summary>"aaj", "kal", "parso", "18", "18 dec", "18/12": a day from today up to 60 days ahead.</summary>
        public static DateOnly? ParseDay(string s, DateOnly? todayOverride = null)
        {
            var today = todayOverride ?? DateOnly.FromDateTime(IstClock.NowIst);
            var t = s.Trim().ToLowerInvariant();
            if (Regex.IsMatch(t, @"^(aaj|aj|today|आज)\b")) return today;
            if (Regex.IsMatch(t, @"^(parso|parson|day after tomorrow|परसों)\b")) return today.AddDays(2);
            if (Regex.IsMatch(t, @"^(kal|tomorrow|कल)\b")) return today.AddDays(1);
            var m = Regex.Match(t, @"^(\d{1,2})(?:\s*[/\-.]\s*(\d{1,2})|\s*(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*)?");
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out var day) || day is < 1 or > 31) return null;
            int? month = null;
            if (m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var mm) && mm is >= 1 and <= 12) month = mm;
            else if (m.Groups[3].Success) month = Array.IndexOf(new[] { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" }, m.Groups[3].Value) + 1;
            for (var i = 0; i <= 60; i++)
            {
                var d = today.AddDays(i);
                if (d.Day == day && (month == null || d.Month == month)) return d;
            }
            return null;
        }
    }
}
