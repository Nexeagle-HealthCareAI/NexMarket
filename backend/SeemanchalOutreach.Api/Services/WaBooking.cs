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
    /// button; a tap starts a short chat: name, male or female, age, day (the doctor's next OPD days from 1HMS), the
    /// problem and the town. Only the name is needed; everything else can be skipped, and the number is their WhatsApp.
    /// At the end it books the appointment in 1HMS (HmsService), moves the lead to Appointment, tells the desk and
    /// confirms in the same chat. A day left to the team is not booked: the desk calls to fix it.
    /// </summary>
    public class WaBookingBot
    {
        public const string StartLabel = "📅 Appointment lein";
        public const string Source = "booking";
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

        /// <summary>The text of a template's quick-reply button that starts booking: "Appointment lein", "📅 Appointment lein", "Appointment book karein"…</summary>
        public static bool IsStartText(string? text)
        {
            var t = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^a-z\u0900-\u097f ]", "").Trim();
            return t is "appointment lein" or "appointment len" or "appointment book karein" or "book appointment" or "अपॉइंटमेंट लें" or "अपॉइंटमेंट बुक करें";
        }

        public static bool IsBookingReply(string? replyId) => replyId != null && replyId.StartsWith("bk_", StringComparison.Ordinal);

        /// <summary>Whether this number is in the middle of booking (a typed answer then belongs to the booking chat).</summary>
        public async Task<bool> ActiveAsync(string phone, CancellationToken ct)
        {
            var since = DateTime.UtcNow - Idle;
            return await _db.WaBookingFlows.AsNoTracking().AnyAsync(f => f.Phone == phone && f.Step != "done" && f.Step != "cancelled" && f.UpdatedAt >= since, ct);
        }

        private Task Say(string phone, string text, Guid? leadId, CancellationToken ct) => _outbox.SendTextAsync(phone, text, Source, null, leadId, ct);
        private Task Ask(string phone, object interactive, string preview, Guid? leadId, CancellationToken ct) => _outbox.SendInteractiveAsync(phone, interactive, preview, Source, null, leadId, ct);

        // ───────────────────────────── The chat ─────────────────────────────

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

            if (replyId == "bk_start" || replyId == "bk_edit")
            {
                if (flow == null) { flow = new WaBookingFlow { Phone = phone }; _db.WaBookingFlows.Add(flow); }
                flow.LeadId = leadId; flow.Step = "name"; flow.Age = null; flow.Sex = null; flow.Day = null; flow.Problem = null; flow.Town = null;
                flow.HmsBookingId = null; flow.DoneAt = null; flow.StartedAt = now; flow.UpdatedAt = now;
                if (replyId == "bk_start") flow.Name = null;
                await AskNameAsync(flow, flow.Name ?? profileName ?? (lead != null && !lead.Name.StartsWith('+') ? lead.Name : null), replyId == "bk_edit", ct);
                return true;
            }
            if (flow == null || flow.Step is "done" or "cancelled" || flow.UpdatedAt < now - Idle) return false;
            if (type is not ("text" or "button")) return false; // a photo or voice note mid-booking goes to the desk as usual

            flow.LeadId ??= leadId;
            flow.UpdatedAt = now;
            if (replyId == "bk_cancel" || (replyId == null && CancelWords.Contains(t.TrimEnd('.', '!', '।'))))
            {
                flow.Step = "cancelled";
                await Say(phone, "Theek hai, abhi booking rok di hai. Jab chahein yahan likh dijiye, team madad karegi.", leadId, ct);
                return true;
            }
            var skip = replyId == "bk_skip";
            if (replyId != null && !Expected(flow.Step, replyId)) { await AskAgainAsync(flow, profileName, ct); return true; } // a button from an earlier question

            switch (flow.Step)
            {
                case "name":
                {
                    var name = replyId == "bk_name_wa" ? CleanName(flow.Name ?? profileName ?? lead?.Name) : CleanName(t);
                    if (name == null) { await AskNameAsync(flow, profileName, true, ct); return true; }
                    flow.Name = name;
                    flow.Step = "sex";
                    await Ask(phone, Buttons($"Shukriya. {FirstName(name)} ji male hain ya female?\nUmar bhi likh sakte hain, jaise: 45 male", ("bk_sex_M", "Male"), ("bk_sex_F", "Female"), ("bk_skip", "Chhod dein")),
                        $"{FirstName(name)} ji male hain ya female? Umar bhi likh sakte hain.\n[ Male ] [ Female ] [ Chhod dein ]", leadId, ct);
                    return true;
                }
                case "sex":
                {
                    if (replyId == "bk_sex_M") flow.Sex = "M";
                    else if (replyId == "bk_sex_F") flow.Sex = "F";
                    else if (!skip)
                    {
                        var (age, sex) = ParseAgeSex(t);
                        flow.Age = age ?? flow.Age; flow.Sex = sex ?? flow.Sex;
                    }
                    if (flow.Age == null && !skip && flow.Sex != null && replyId != null)
                    {
                        flow.Step = "age";
                        await Ask(phone, Buttons("Umar kitni hai? Sirf number likhiye, jaise 45.", ("bk_skip", "Chhod dein")), "Umar kitni hai?\n[ Chhod dein ]", leadId, ct);
                        return true;
                    }
                    await AskDayAsync(flow, ct);
                    return true;
                }
                case "age":
                {
                    if (!skip)
                    {
                        var (age, sex) = ParseAgeSex(t);
                        if (age == null) { await Ask(phone, Buttons("Umar number mein likhiye, jaise 45. Na batana ho to Chhod dein dabaiye.", ("bk_skip", "Chhod dein")), "Umar number mein likhiye.\n[ Chhod dein ]", leadId, ct); return true; }
                        flow.Age = age; flow.Sex ??= sex;
                    }
                    await AskDayAsync(flow, ct);
                    return true;
                }
                case "day":
                {
                    if (replyId == "bk_day_any") flow.Day = null;
                    else if (replyId != null && replyId.StartsWith("bk_day_") && DateOnly.TryParseExact(replyId[7..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) flow.Day = d;
                    else
                    {
                        var d2 = ParseDay(t);
                        if (d2 == null) { await AskDayAsync(flow, ct, again: true); return true; }
                        flow.Day = d2;
                    }
                    flow.Step = "problem";
                    await Ask(phone, List("Kis takleef ke liye dikhana hai?", "Takleef chunein", "Takleef", Problems), "Kis takleef ke liye dikhana hai? Apne shabdon mein bhi likh sakte hain.\n[ Takleef chunein ]", leadId, ct);
                    return true;
                }
                case "problem":
                {
                    flow.Problem = replyId switch
                    {
                        "bk_pr_stone" => "Kidney / pathri", "bk_pr_urine" => "Peshab ki takleef", "bk_pr_prostate" => "Prostate", "bk_pr_other" => "Doosri takleef",
                        "bk_skip" => null, _ => t.Length is > 0 and <= 160 ? t : t.Length > 160 ? t[..160] : null,
                    };
                    flow.Step = "town";
                    await Ask(phone, Buttons("Aap kis jagah se hain? Gaon ya shahar ka naam likhiye.", ("bk_skip", "Chhod dein")), "Aap kis jagah se hain?\n[ Chhod dein ]", leadId, ct);
                    return true;
                }
                case "town":
                {
                    if (!skip)
                    {
                        if (t.Length is < 2 or > 60 || t.Contains('?')) { await Ask(phone, Buttons("Sirf gaon ya shahar ka naam likhiye, jaise Purnia.", ("bk_skip", "Chhod dein")), "Gaon ya shahar ka naam likhiye.\n[ Chhod dein ]", leadId, ct); return true; }
                        flow.Town = t;
                    }
                    flow.Step = "confirm";
                    await AskConfirmAsync(flow, ct);
                    return true;
                }
                case "confirm":
                {
                    if (replyId != "bk_ok")
                    {
                        if (Regex.IsMatch(t, @"^(haan|han|ha|yes|ok|okay|theek|thik|हाँ|हां|ठीक)\b", RegexOptions.IgnoreCase)) return await BookAsync(flow, lead, ct);
                        await AskConfirmAsync(flow, ct);
                        return true;
                    }
                    return await BookAsync(flow, lead, ct);
                }
            }
            return false;
        }

        /// <summary>Which buttons answer each question (anything else is an old button, and the question is asked again).</summary>
        private static bool Expected(string step, string id) => step switch
        {
            "name" => id == "bk_name_wa",
            "sex" => id is "bk_sex_M" or "bk_sex_F" or "bk_skip",
            "age" => id == "bk_skip",
            "day" => id.StartsWith("bk_day_", StringComparison.Ordinal),
            "problem" => id.StartsWith("bk_pr_", StringComparison.Ordinal) || id == "bk_skip",
            "town" => id == "bk_skip",
            "confirm" => id == "bk_ok",
            _ => false,
        };

        private Task AskAgainAsync(WaBookingFlow flow, string? profileName, CancellationToken ct) => flow.Step switch
        {
            "name" => AskNameAsync(flow, flow.Name ?? profileName, true, ct),
            "day" => AskDayAsync(flow, ct, again: true),
            "confirm" => AskConfirmAsync(flow, ct),
            "sex" => Ask(flow.Phone, Buttons("Male hain ya female? Umar bhi likh sakte hain, jaise: 45 male", ("bk_sex_M", "Male"), ("bk_sex_F", "Female"), ("bk_skip", "Chhod dein")), "Male hain ya female?\n[ Male ] [ Female ] [ Chhod dein ]", flow.LeadId, ct),
            "age" => Ask(flow.Phone, Buttons("Umar kitni hai? Sirf number likhiye, jaise 45.", ("bk_skip", "Chhod dein")), "Umar kitni hai?\n[ Chhod dein ]", flow.LeadId, ct),
            "problem" => Ask(flow.Phone, List("Kis takleef ke liye dikhana hai?", "Takleef chunein", "Takleef", Problems), "Kis takleef ke liye dikhana hai?\n[ Takleef chunein ]", flow.LeadId, ct),
            _ => Ask(flow.Phone, Buttons("Aap kis jagah se hain? Gaon ya shahar ka naam likhiye.", ("bk_skip", "Chhod dein")), "Aap kis jagah se hain?\n[ Chhod dein ]", flow.LeadId, ct),
        };

        private static readonly (string, string, string?)[] Problems =
        {
            ("bk_pr_stone", "Kidney / pathri", null), ("bk_pr_urine", "Peshab ki takleef", "Jalan, baar-baar, ruk-ruk kar"), ("bk_pr_prostate", "Prostate", null),
            ("bk_pr_other", "Doosri takleef", null), ("bk_skip", "Chhod dein", null),
        };

        private Task AskNameAsync(WaBookingFlow flow, string? suggested, bool again, CancellationToken ct)
        {
            var intro = again ? "Patient ka naam likhiye." : "Theek hai, appointment ke liye bas kuch baatein. Sirf naam zaroori hai, baaki chhod bhi sakte hain.\n\nPatient ka naam kya hai?";
            var name = CleanName(suggested);
            if (name != null)
                return Ask(flow.Phone, Buttons(intro + "\n\nAapka hi appointment hai to neeche dabaiye, warna naam likhiye.", ("bk_name_wa", name)), intro + $"\n[ {name} ]", flow.LeadId, ct);
            return Say(flow.Phone, intro, flow.LeadId, ct);
        }

        /// <summary>The next OPD days (up to 7), from the doctor's schedule in 1HMS when it answers in time.</summary>
        private async Task AskDayAsync(WaBookingFlow flow, CancellationToken ct, bool again = false)
        {
            flow.Step = "day";
            var nowIst = IstClock.NowIst;
            var today = DateOnly.FromDateTime(nowIst);
            var first = nowIst.Hour < 14 ? today : today.AddDays(1);
            var days = Enumerable.Range(0, 12).Select(i => first.AddDays(i)).ToList();
            var hours = new Dictionary<DateOnly, string?>();
            var cfg = _hms.Cfg;
            if (cfg.Ready)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var checks = days.ToDictionary(d => d, d => _hms.AvailabilityAsync(cfg.DoctorId!, d, cts.Token));
                try { await Task.WhenAll(checks.Values); } catch { /* a slow or failed check just keeps that day */ }
                foreach (var (d, task) in checks)
                {
                    if (!task.IsCompletedSuccessfully) continue;
                    var (ok, _, shifts, err) = task.Result;
                    if (err == null && ok == false) hours[d] = "no";
                    else if (shifts.Count > 0)
                        hours[d] = string.Join(", ", shifts.Select(s => s.GetType().GetProperty("start")?.GetValue(s) + "–" + s.GetType().GetProperty("end")?.GetValue(s)));
                }
            }
            var open = days.Where(d => !(hours.TryGetValue(d, out var h) && h == "no")).Take(7).ToList();
            var rows = open.Select(d => ($"bk_day_{d:yyyy-MM-dd}",
                (d == today ? "Aaj · " : d == today.AddDays(1) ? "Kal · " : "") + d.ToString("ddd d MMM", CultureInfo.InvariantCulture),
                (string?)(hours.TryGetValue(d, out var h) && h != null ? "OPD " + h : "OPD 10 am – 4 pm"))).ToList();
            rows.Add(("bk_day_any", "Team din tay kare", "Team call karke batayegi"));
            var body = again ? "Din list se chuniye, ya likhiye jaise: kal, parso, 18 Dec." : "Kis din aana theek rahega? Dr Md Taquedis Noori ke OPD ke din:";
            await Ask(flow.Phone, List(body, "Din chunein", "OPD ke din", rows), body + "\n" + string.Join("\n", rows.Select(r => "• " + r.Item2)), flow.LeadId, ct);
        }

        private Task AskConfirmAsync(WaBookingFlow flow, CancellationToken ct)
        {
            var lines = new List<string> { "Ye jaankari sahi hai?", "", $"👤 Naam: {flow.Name}" };
            var who = string.Join(", ", new[] { flow.Age != null ? $"{flow.Age} saal" : null, flow.Sex == "M" ? "Male" : flow.Sex == "F" ? "Female" : null }.Where(x => x != null));
            if (who.Length > 0) lines.Add($"🧑 {who}");
            lines.Add(flow.Day != null ? $"📅 Din: {flow.Day.Value.ToString("dddd, d MMM", CultureInfo.InvariantCulture)}, OPD 10 am – 4 pm" : "📅 Din: team call karke tay karegi");
            if (flow.Problem != null) lines.Add($"🩺 Takleef: {flow.Problem}");
            if (flow.Town != null) lines.Add($"📍 Jagah: {flow.Town}");
            lines.Add("");
            lines.Add("Dr Md Taquedis Noori (MCh Urologist)");
            lines.Add("Glisan Akbari Super Speciality Hospital, Line Bazar, Purnia");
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
            bool booked = false;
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
                    reply = $"✅ Appointment book ho gaya\n\n👤 {flow.Name}\n📅 {day}, OPD 10 am – 4 pm\n🩺 Dr Md Taquedis Noori (MCh Urologist)\n🏥 Glisan Akbari Super Speciality Hospital, Dharamshala Road, Line Bazar, Purnia\n\nHospital ki team call karke aapka time pakka karegi. Aate waqt purani report aur parchi saath laayein.";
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
