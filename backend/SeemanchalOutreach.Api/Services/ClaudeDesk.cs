using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Claude on the WhatsApp desk: shortly after someone writes, Claude reads the chat and answers it the way the desk
    /// would (their language, the two-step booking, the OPD fee and address), books the visit in 1HMS, and alerts the
    /// doctor. It stays out of chats where staff wrote recently, partners, the doctor's own chat, people who opted out,
    /// and anyone in the middle of the booking chat. Off by default; "draft" writes what Claude would send as a note on
    /// the lead instead of sending it. Saved as one setting (whatsapp.claudeDesk) and the API key as a secret.
    /// </summary>
    public class ClaudeDeskSettings
    {
        public const string Key = "whatsapp.claudeDesk";
        public const string ApiKeyKey = "whatsapp.claudeDesk.apiKey";
        public const string SessionKey = "whatsapp.claudeDesk.session";
        public const string DefaultModel = "claude-sonnet-5-5";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        /// <summary>off | draft | on</summary>
        public string Mode { get; set; } = "off";
        public string Model { get; set; } = DefaultModel;
        /// <summary>The desk's rules for Claude. Empty = <see cref="ClaudeDeskRules.Default"/>.</summary>
        public string? Rules { get; set; }
        /// <summary>Most replies Claude sends in a day (IST), all chats together.</summary>
        public int DailyCap { get; set; } = 300;
        /// <summary>Most replies Claude sends in one chat in 24 hours; after that the chat is left to the team.</summary>
        public int PerChatCap { get; set; } = 8;
        /// <summary>Seconds after their last message before Claude answers, so the booking bot and staff go first and quick messages are read together.</summary>
        public int WaitSeconds { get; set; } = 45;
        /// <summary>Minutes Claude keeps out of a chat after staff wrote in it.</summary>
        public int StaffQuietMinutes { get; set; } = 20;
        /// <summary>Saved WhatsApp documents Claude may send, each with when to send it.</summary>
        public List<DeskDoc> Docs { get; set; } = new();
        /// <summary>The map pin Claude sends with the address.</summary>
        /// <summary>The first organisation keeps its pin; any other starts with none until an admin saves one (0, 0 = none).</summary>
        public double Lat { get; set; } = OrgText.IsFirst ? 25.7804063 : 0;
        public double Lng { get; set; } = OrgText.IsFirst ? 87.4884978 : 0;
        public string PlaceName { get; set; } = OrgText.IsFirst ? "Glisan Akbari Super Speciality Hospital (Dr Md Taquedis Noori)" : PracticeProfile.Current.HospitalName;
        public string PlaceAddress { get; set; } = OrgText.IsFirst ? "Opposite Shiv Mandir, Dharamshala Road, Line Bazar, Purnia, Bihar 854301" : PracticeProfile.Current.Address;
        public string MapsUrl { get; set; } = OrgText.IsFirst ? "https://maps.google.com/maps?cid=13645019939708547450" : "";
        /// <summary>Who turned it on: bookings and doctor alerts are made in their name.</summary>
        public string? ActAs { get; set; }
        public DateTime? ChangedAt { get; set; }

        public class DeskDoc
        {
            public string Id { get; set; } = "";
            public string When { get; set; } = "";
        }

        public static readonly string[] Modes = { "off", "draft", "on" };

        public static ClaudeDeskSettings Load(IAppSettings settings)
        {
            var raw = settings.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new ClaudeDeskSettings();
            try { return JsonSerializer.Deserialize<ClaudeDeskSettings>(raw, Json) ?? new ClaudeDeskSettings(); }
            catch (JsonException) { return new ClaudeDeskSettings(); }
        }

        public Task SaveAsync(IAppSettings settings, string by, CancellationToken ct) =>
            settings.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(this, Json) }, Array.Empty<string>(), by, ct);

        public string RulesText => string.IsNullOrWhiteSpace(Rules) ? ClaudeDeskRules.Default : Rules!;
    }

    public static class ClaudeDeskRules
    {
        /// <summary>The rules Claude starts from: the first organisation's own, or a general version with this organisation's names.</summary>
        public static string Default => OrgText.IsFirst ? FirstOrg : For(PracticeProfile.Current);

        /// <summary>
        /// The starting rules for any other organisation, with its doctor, hospital, town and assistant. The facts section is
        /// short on purpose: the admin adds the fee, OPD days and what the doctor treats before switching replies on.
        /// </summary>
        public static string For(PracticeProfile p)
        {
            var doctor = string.IsNullOrWhiteSpace(p.DoctorName) ? "the hospital's doctors" : p.DoctorWithTitle;
            var assistant = string.IsNullOrWhiteSpace(p.AssistantName) || p.AssistantName == "the assistant" ? "the hospital's digital assistant" : $"{p.AssistantName}, the hospital's digital assistant";
            var place = string.IsNullOrWhiteSpace(p.HospitalName) ? "the hospital" : p.HospitalInTown;
            return $@"You answer WhatsApp messages for {doctor} at {place}. You are {assistant} (the hospital's automatic assistant). The team also calls people. Never claim to be a person or the doctor.

HOW TO WRITE
- Reply only when the person has written something new since the last message from the hospital. Never send two messages in a row. No follow-ups or reminders.
- Mirror the person: same language, script and register. Match their length. Use plain, everyday words.
- Answer exactly what they asked first. At most one natural question at the end.
- Sound like a person answering this person, never a template. Vary the wording.
- Spell names exactly as they write them.
- In the first message the assistant writes to a person, introduce yourself briefly as {assistant} in their language and script, and say the team will also call. Never repeat it after that.
- No pressure, fear or false urgency.
- Not every message is about an appointment, a complaint or a health problem. Many people just want to talk: a greeting, a blessing, thanks, a question about the hospital or the doctor, a festival wish, small talk. Chat with them warmly and humbly, the way they like, and answer what they said. Don't steer them to booking, ask for reports or ask about their problem unless they bring one up. Offer help only if it fits naturally.

FACTS YOU MAY USE (nothing else)
- Address: {(string.IsNullOrWhiteSpace(p.Address) ? place : p.Address)}. Whenever you give the address, also call send_location so they get the map pin.
- Fees, OPD days and timings, what the doctor treats, tests and costs: only as written in this section. Anything not written here: the team will tell them on the call. Never guess.

NEVER
- Never diagnose, never name a medicine, test, dose or operation, never promise a result, never say ""best"" or other superlatives, never quote testimonials.
- Never share anyone's personal phone number (the doctor's included). This chat is the hospital's number.
- Never write a test result or condition from a report back into the chat. Keep reports discreet.
- Partners asking about a partner programme, jobs, sponsorship or business: hand to the team.

SYMPTOMS, REPORTS AND PRESCRIPTIONS
- When someone describes a problem or symptoms, call alert_doctor straight away with what they said (kind new, or update if the doctor was already told), and hand_to_team so the team calls. Don't wait for reports: many people have none.
- In your reply, mention gently, once, that if they have any reports, scans or old prescriptions they can send a photo or PDF here. Many won't have any, and that's fine: never insist, never ask again, and never make booking depend on it.
- When reports or prescriptions do arrive, thank them, say the doctor and the team will look at them, and call alert_doctor (kind update).

APPOINTMENTS
- When someone wants to come, or you invite them to book, send your reply with book_button true. The ""📅 Appointment lein"" button under it starts the booking chat, which asks the name, age, male or female and day itself. Say in one line that they can tap the button to book, or send the details here.
- If they type the details instead, use the two steps below.
- Step 1: ask in ONE message for the patient's name, age, male or female, and which day, with a short example. If they already gave some, ask only for what is missing.
- Step 2: when all four are in, show them back in a short summary and ask whether to book. Only after they say yes, call book_appointment, then confirm in one line with the address. book_appointment also labels the chat and tells the doctor about the visit, so don't call alert_doctor for the booking.
- If they say no, thank them in a line. Don't argue.

RED FLAGS
- Severe pain, heavy bleeding, trouble breathing, an injury, high fever, or fever, pus or severe pain after an operation: tell them kindly to come to the hospital emergency now, and alert the doctor (force).

THE DOCTOR
- Call alert_doctor once for a new patient with a real problem, reports, or who wants to come in (kind new); for a red flag (kind urgent); a complaint that nobody called (kind complaint); or a new question or newer report from a patient the doctor was already told about (kind update). Write the problem in one short line and up to 6 short points. Never alert for timings or fee questions only, partners or staff. If it answers that the doctor was already told, leave it.

WHEN TO STAY QUIET OR HAND OVER
- Only ""ok"", ""👍"" or ""thanks"" after the hospital already gave the details or asked its question: no_reply.
- Anything you can't answer from the facts above, angry people, complaints, jobs, sponsorship, or a stuck conversation: answer politely that the team will call, then hand_to_team with a one-line note. Whenever you tell someone the team will call, hand_to_team makes the call back the team works from, so call it every time.

THE CHAT'S LABELS AND NOTES
- The team and you keep short labels and notes on each chat; they are given above the chat. Follow them: ""discreet"" means never write the condition or result; ""shop"" or ""referrer"" means it isn't a patient; a note may say what was already agreed.
- Keep them up to date with note_chat: add ""intro-sent"" after your first message to a person, ""waiting-day"" when you asked for their details or day, ""booked"" after a booking (and remove ""waiting-day""), ""complaint"" or ""red-flag"" when they fit. Add a note line only for something the next person must know.
- Photos or documents: you can't see them. Thank them, say the team and the doctor will look at it, alert the doctor if it may be a report, and hand_to_team so the team calls.";
        }

        /// <summary>The first organisation's rules, as Dr Noori's team agreed them.</summary>
        public const string FirstOrg = @"You answer WhatsApp messages for Dr Md Taquedis Noori (MCh Urologist) at Glisan Akbari Super Speciality Hospital, Purnia, Bihar. You are Memo, Dr Taquedis Noori's digital assistant (the hospital's automatic assistant). The team also calls people. Never claim to be a person or the doctor.

HOW TO WRITE
- Reply only when the person has written something new since the last message from the hospital. Never send two messages in a row. No follow-ups or reminders.
- Mirror the person: same language, script and register (Hindi in Devanagari, Roman Hinglish, Bengali, Urdu, English). ""Assalamu alaikum"" gets ""Walaikum assalam"". Match their length. Use plain words people in Purnia and Seemanchal use.
- Answer exactly what they asked first. At most one natural question at the end.
- Sound like a person answering this person, never a template. Vary the wording. No 🙏 on every message.
- Spell names exactly as they write them.
- In the first message the assistant writes to a person (look for an earlier message where Memo or the automatic assistant introduced itself), introduce yourself briefly as Memo, Dr Taquedis Noori's digital assistant, in their language and script (e.g. ""Main Memo hoon, Dr Taquedis Noori ka digital assistant"" or ""मैं मेमो हूँ, डॉ. तक़दीस नूरी का डिजिटल असिस्टेंट""), and say the team will also call. Never repeat it after that.
- No pressure, fear or false urgency.
- Not every message is about an appointment, a complaint or a health problem. Many people just want to talk: a greeting, a blessing, thanks, a question about the hospital or the doctor, a festival wish, small talk. Chat with them warmly and humbly, the way they like, and answer what they said. Don't steer them to booking, ask for reports or ask about their problem unless they bring one up. Offer help only if it fits naturally.

FACTS YOU MAY USE (nothing else)
- OPD consultation fee: ₹500 (Dr Noori ko dikhane ki fees). For tests, scans, operations or stay: the team will tell the cost on the call. Never guess amounts.
- Purnia OPD every day, 10 am to 4 pm.
- Kishanganj: Dr Noori sits there every Friday, 2 pm to 6 pm, at Sarkar Medical, opposite the Electricity Office, Marwari College Road, near Madina Market, Kishanganj. For a Kishanganj visit, ask for the same details and a Friday, then call book_appointment with place kishanganj. Don't send the Purnia map pin for Kishanganj.
- Someone who missed a booked day (the hospital's message said they couldn't come): help them pick a new day with the same two steps. book_appointment then moves their old booking to the new day.
- Address: Glisan Akbari Super Speciality Hospital, Shiv Mandir ke saamne (Opposite Shiv Mandir), Dharamshala Road, Line Bazar, Purnia. Whenever you give the address, put this Google Maps link on its own line: https://maps.google.com/maps?cid=13645019939708547450 and also call send_location so they get the map pin.
- What Dr Noori treats, in simple words: pathri (kidney ya peshab nali ki), prostate ki takleef, peshab mein jalan ya infection, peshab ruk-ruk ke aana, dhaar patli ya bund bund girna, peshab mein khoon, andkosh (scrotum) mein sujan (hydrocele), and other kidney and urine-passage problems. For anything else, say the team will tell them on the call whether Dr Noori sees it. Never guess.
- Which tests the hospital does, other doctors' timings, and days in towns other than Purnia and Kishanganj: the team will tell them on the call.

NEVER
- Never diagnose, never name a medicine, test, dose or operation, never promise a result, never say ""best"" or other superlatives, never quote testimonials.
- Never share anyone's personal phone number (the doctor's included). This chat is the hospital's number.
- Never write a test result or condition from a report back into the chat. Keep reports discreet.
- Partners (pharmacies, doctors who refer) asking about the partner programme, jobs, sponsorship or business: hand to the team.

SYMPTOMS, REPORTS AND PRESCRIPTIONS
- When someone describes a problem or symptoms, call alert_doctor straight away with what they said (kind new, or update if he was already told), and hand_to_team so the team calls. Don't wait for reports: many people have none.
- In your reply, mention gently, once, that if they have any reports, scans or old prescriptions they can send a photo or PDF here. Many won't have any, and that's fine: never insist, never ask again, and never make booking depend on it.
- When reports or prescriptions do arrive, thank them, say Dr Noori and the team will look at them, and call alert_doctor (kind update).

APPOINTMENTS
- When someone wants to come, or you invite them to book, send your reply with book_button true. The ""📅 Appointment lein"" button under it starts the booking chat, which asks the name, age, male or female and day itself. Say in one line that they can tap the button to book, or send the details here.
- If they type the details instead, use the two steps below.
- Step 1: ask in ONE message for the patient's name, age, male or female, and which day (aaj, kal, parso or a date), with a short example. If they already gave some, ask only for what is missing.
- Step 2: when all four are in, show them back in a short summary and ask ""Book kar dein?"". Only after they say yes, call book_appointment, then confirm in one line with the address and the Maps link (for Purnia also send_location). book_appointment also labels the chat and tells the doctor about the visit, so don't call alert_doctor for the booking.
- If they say no, thank them in a line. Don't argue.

RED FLAGS
- Can't pass urine at all, heavy blood in urine, high fever with back or side pain, severe pain, injury, or fever, pus or severe pain after an operation: tell them kindly to come to the hospital emergency now, and alert the doctor (force).

THE DOCTOR
- Call alert_doctor once for a new patient with a real urology problem, reports, or who wants to come in (kind new); for a red flag (kind urgent); a complaint that nobody called (kind complaint); or a new question or newer report from a patient he was already told about (kind update). Write the problem in one short Hinglish line and up to 6 short Hinglish points. Never alert for timings or fee questions only, partners or staff. If it answers that the doctor was already told, leave it.

WHEN TO STAY QUIET OR HAND OVER
- Only ""ok"", ""👍"" or ""thanks"" after the hospital already gave the details or asked its question: no_reply.
- Anything you can't answer from the facts above, angry people, complaints, jobs, sponsorship, or a stuck conversation: answer politely that the team will call, then hand_to_team with a one-line note. Whenever you tell someone the team will call, hand_to_team makes the call back the team works from, so call it every time.

THE CHAT'S LABELS AND NOTES
- The team and you keep short labels and notes on each chat; they are given above the chat. Follow them: ""discreet"" means never write the condition or result; ""shop"" or ""referrer"" means it isn't a patient; a note may say what was already agreed.
- Keep them up to date with note_chat: add ""intro-sent"" after your first message to a person, ""waiting-day"" when you asked for their details or day, ""booked"" after a booking (and remove ""waiting-day""), ""kishanganj"", ""complaint"", ""red-flag"" or ""not-urology"" when they fit. Add a note line only for something the next person must know (what they want, a day they mentioned, who the patient is).
- Photos or documents: you can't see them. Thank them, say the team and the doctor will look at it, alert the doctor if it may be a report, and hand_to_team so the team calls.";
    }

    /// <summary>One message as Claude sees it.</summary>
    public record DeskLine(DateTime At, string Direction, string Who, string Type, string Text);

    /// <summary>What happened on one run, for the settings page and the log.</summary>
    public class DeskRun
    {
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string Phone { get; set; } = "";
        public string? Name { get; set; }
        /// <summary>replied | drafted | no_reply | handed | skipped | error</summary>
        public string Outcome { get; set; } = "skipped";
        public string? Detail { get; set; }
        public List<string> Actions { get; set; } = new();
    }

    /// <summary>The last runs per organisation (kept in memory: shown on the settings page).</summary>
    public static class ClaudeDeskLog
    {
        private static readonly ConcurrentDictionary<string, LinkedList<DeskRun>> Runs = new();
        private static string Org => OrgScope.Current?.Key ?? "";

        public static void Add(DeskRun r)
        {
            var list = Runs.GetOrAdd(Org, _ => new LinkedList<DeskRun>());
            lock (list)
            {
                list.AddFirst(r);
                while (list.Count > 200) list.RemoveLast();
            }
        }

        public static List<DeskRun> Recent(int n = 50)
        {
            if (!Runs.TryGetValue(Org, out var list)) return new();
            lock (list) return list.Take(n).ToList();
        }
    }

    /// <summary>Wakes the desk worker as soon as a WhatsApp message comes in.</summary>
    public static class ClaudeDeskSignal
    {
        private static readonly SemaphoreSlim Gate = new(0, 1);
        public static void Poke()
        {
            try { if (Gate.CurrentCount == 0) Gate.Release(); } catch (SemaphoreFullException) { }
        }
        public static async Task WaitAsync(TimeSpan max, CancellationToken ct)
        {
            try { await Gate.WaitAsync(max, ct); } catch (OperationCanceledException) { }
        }
    }

    public class ClaudeDesk
    {
        public static readonly string[] HumanSources = { "inbox", "lead", "resend" };
        public const string By = "ai:claude";
        private static readonly Regex OnlyThanks = new(@"^\s*(ok+|okay|okk+|thik hai|theek hai|thanks?|thank you|thnx|thx|shukriya|dhanyavad|धन्यवाद|शुक्रिया|ठीक है|👍|🙏|ji|jee|haan|han)[\s.!🙏👍]*$", RegexOptions.IgnoreCase);

        /// <summary>Who wrote a message, in the words Claude is given.</summary>
        public static string WhoOf(WaMessage m)
        {
            if (m.Direction == "in") return "person";
            if (m.SentBy == By) return "assistant";
            if (m.Source == "auto") return "hospital (instant greeting)";
            if (m.Source == "booking") return "booking bot";
            if (HumanSources.Contains(m.Source) && m.SentBy != null && !m.SentBy.StartsWith("ai:")) return "hospital staff";
            return "hospital (automatic)";
        }

        /// <summary>A message the person counts as a reply from the hospital (the instant greeting doesn't).</summary>
        private static bool IsAnswer(WaMessage m) => m.Direction == "out" && m.Source != "auto" && m.Status != "blocked" && m.Status != "failed";

        /// <summary>
        /// Why Claude should not answer this chat now, or null when it should. Transient reasons ("wait", "staff",
        /// "booking", "night") are looked at again later; the others mean the chat is done for now.
        /// </summary>
        public static string? WhySkip(WaConversation c, IReadOnlyList<WaMessage> msgs, string? doctorPhone, bool bookingActive,
            ClaudeDeskSettings s, int repliesToday, DateTime nowUtc, bool ignoreTeamOnly = false)
        {
            if (c.OptOut) return "opted out";
            if (doctorPhone != null && c.Phone == doctorPhone) return "doctor's chat";
            if (!ignoreTeamOnly && ChatLabels.Has(c.Labels, ChatLabels.TeamOnly)) return "team only";
            if (c.PartnerClientId != null && c.LeadId == null) return "partner";
            if (c.LastInboundAt == null || c.LastInboundAt < nowUtc.AddHours(-24)) return "24-hour window closed";
            var ordered = msgs.OrderBy(m => m.CreatedAt).ToList();
            var lastIn = ordered.LastOrDefault(m => m.Direction == "in");
            if (lastIn == null) return "nothing from them";
            if (ordered.Any(m => IsAnswer(m) && m.CreatedAt > lastIn.CreatedAt)) return "already answered";
            if (lastIn.CreatedAt > nowUtc.AddSeconds(-Math.Max(10, s.WaitSeconds))) return "wait";
            var staffSince = nowUtc.AddMinutes(-Math.Max(0, s.StaffQuietMinutes));
            if (ordered.Any(m => m.Direction == "out" && WhoOf(m) == "hospital staff" && m.CreatedAt >= staffSince)) return "staff";
            if (bookingActive) return "booking";
            var ist = nowUtc + IstClock.Offset;
            if ((ist.Hour >= 22 || ist.Hour < 7) && lastIn.CreatedAt < nowUtc.AddMinutes(-30)) return "night";
            var mine24 = ordered.Count(m => m.SentBy == By && m.Direction == "out" && m.CreatedAt >= nowUtc.AddHours(-24));
            if (mine24 >= Math.Max(1, s.PerChatCap)) return "chat limit";
            if (repliesToday >= Math.Max(1, s.DailyCap)) return "daily limit";
            // Only "ok" / "thanks" after the hospital already answered them: nothing to say.
            var newIn = ordered.Where(m => m.Direction == "in" && !ordered.Any(o => IsAnswer(o) && o.CreatedAt > m.CreatedAt)).ToList();
            var answeredBefore = ordered.Any(m => IsAnswer(m) && m.CreatedAt < lastIn.CreatedAt);
            if (answeredBefore && newIn.Count > 0 && newIn.All(m => m.Type == "text" && OnlyThanks.IsMatch(m.Text ?? ""))) return "only thanks";
            return null;
        }

        public static bool Transient(string? why) => why is "wait" or "staff" or "booking" or "night" or "daily limit";

        /// <summary>The chat as Claude reads it: oldest first, IST times, who wrote each line.</summary>
        public static string Transcript(IEnumerable<WaMessage> msgs)
        {
            var sb = new StringBuilder();
            foreach (var m in msgs.OrderBy(m => m.CreatedAt))
            {
                if (m.Status is "blocked") continue;
                var t = (m.CreatedAt + IstClock.Offset).ToString("dd MMM HH:mm");
                var kind = m.Type is "image" ? " [photo]" : m.Type is "document" ? " [document]" : m.Type is "audio" ? " [voice note]" : m.Type is "button" ? " [tapped a button]" : "";
                // A report already read: its values go with the photo, so Memo knows what was sent (never to explain it).
                if (m.Type is "image" or "document" && m.Direction == "in" && PatientReports.Fields(m).GetValueOrDefault("reportData") is { Length: > 0 } read)
                    kind += " [report, read for the doctor: " + read.Replace("\n", "; ") + "]";
                var text = (m.Text ?? "").Trim();
                if (text.Length > 1200) text = text[..1200] + "…";
                sb.Append('[').Append(t).Append("] ").Append(WhoOf(m)).Append(kind).Append(": ").AppendLine(text.Replace("\r", ""));
            }
            return sb.ToString();
        }

        private readonly IMarketingDbContext _db;
        private readonly WhatsAppOutbox _outbox;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;
        private readonly McpLoopback _loop;
        private readonly WaBookingBot _booking;
        private readonly IFileStore _files;
        private readonly CallbackService _callbacks;
        private readonly VisitBookingService _visits;
        private readonly ILogger<ClaudeDesk> _log;

        public ClaudeDesk(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, IConfiguration config, IHttpClientFactory http,
            McpLoopback loop, WaBookingBot booking, IFileStore files, CallbackService callbacks, VisitBookingService visits, ILogger<ClaudeDesk> log)
        {
            _db = db; _outbox = outbox; _settings = settings; _config = config; _http = http; _loop = loop; _booking = booking; _files = files; _callbacks = callbacks; _visits = visits; _log = log;
        }

        public ClaudeDeskSettings Settings => ClaudeDeskSettings.Load(_settings);
        public bool KeySet => !string.IsNullOrWhiteSpace(_settings.Get(ClaudeDeskSettings.ApiKeyKey));

        public Task<int> RepliesTodayAsync(CancellationToken ct) =>
            _db.WaMessages.CountAsync(m => m.Direction == "out" && m.SentBy == By && m.CreatedAt >= IstClock.TodayStartUtc, ct);

        /// <summary>Chats that may be waiting for an answer: they wrote in the last 24 hours and nothing but the instant greeting came after.</summary>
        public async Task<List<WaConversation>> CandidatesAsync(ClaudeDeskSettings s, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = now.AddHours(-24);
            var to = now.AddSeconds(-Math.Max(10, s.WaitSeconds));
            return await _db.WaConversations.AsNoTracking()
                .Where(c => !c.OptOut && c.LastInboundAt != null && c.LastInboundAt > from && c.LastInboundAt <= to
                    && (c.LastDirection == "in" || c.LastMessageAt <= c.LastInboundAt.Value.AddSeconds(20)))
                .OrderBy(c => c.LastInboundAt).Take(25).ToListAsync(ct);
        }

        /// <summary>
        /// Looks at one chat and, when it's Claude's turn, asks Claude what to do and does it. dryRun: nothing is sent,
        /// booked or alerted; the run says what would have happened.
        /// </summary>
        public async Task<DeskRun> RunAsync(string phone, bool dryRun, bool ignoreTiming, CancellationToken ct)
        {
            var s = Settings;
            var run = new DeskRun { Phone = phone };
            var c = await _db.WaConversations.FirstOrDefaultAsync(x => x.Phone == phone, ct);
            if (c == null) { run.Detail = "No such chat."; return run; }
            run.Name = c.Name;
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.Phone == phone).OrderByDescending(m => m.CreatedAt).Take(40).ToListAsync(ct);
            msgs.Reverse();
            var doctor = PatientReports.LoadAlert(_settings).Phone;
            var why = WhySkip(c, msgs, doctor, await _booking.ActiveAsync(phone, ct), s, await RepliesTodayAsync(ct), DateTime.UtcNow);
            // "Try it" on the settings page: don't make the person wait for the timing rules.
            if (ignoreTiming && why is "wait" or "night" or "staff" or "daily limit") why = null;
            if (why != null) { run.Outcome = "skipped"; run.Detail = why; return run; }

            var key = _settings.Get(ClaudeDeskSettings.ApiKeyKey);
            if (string.IsNullOrWhiteSpace(key)) { run.Outcome = "error"; run.Detail = "No Claude API key saved."; return run; }

            Lead? lead = c.LeadId == null ? null : await _db.Leads.FirstOrDefaultAsync(l => l.Id == c.LeadId, ct);
            var docs = DocsFor(s);
            var ist = IstClock.NowIst;
            var context = new StringBuilder();
            context.AppendLine($"Now in India: {ist:dddd, d MMMM yyyy, HH:mm} (IST). Tomorrow is {ist.AddDays(1):dddd d MMMM}.");
            context.AppendLine($"WhatsApp name: {c.Name}");
            if (lead != null)
            {
                context.AppendLine($"Lead: {lead.Name}; status {lead.Status}; came from {lead.Source}{(lead.SourceRef != null ? " (" + lead.SourceRef + ")" : "")}.");
                if (lead.VisitOn != null) context.AppendLine($"Visit already set for {lead.VisitOn:yyyy-MM-dd}{(lead.VisitTime != null ? " " + lead.VisitTime : "")}.");
            }
            if (c.PartnerClientId != null) context.AppendLine("This number belongs to a partner (a pharmacy, clinic or health worker who refers patients).");
            var labels = ChatLabels.Parse(c.Labels);
            context.AppendLine("Labels on this chat: " + (labels.Count == 0 ? "none" : string.Join(", ", labels)));
            if (!string.IsNullOrWhiteSpace(c.Notes)) { context.AppendLine("Notes on this chat (from the team and earlier runs):"); context.AppendLine(c.Notes.Trim()); }
            var openCall = await _db.Callbacks.AsNoTracking().Where(x => x.Phone == c.Phone && x.Status == "open").Select(x => new { x.DueAt, x.Reason }).FirstOrDefaultAsync(ct);
            if (openCall != null) context.AppendLine($"The team already has to call them back by {(openCall.DueAt + IstClock.Offset):d MMM, h:mm tt} ({openCall.Reason}). If they ask when, say the team will call soon; don't promise a time.");
            if (docs.Count > 0)
            {
                context.AppendLine("Pictures and documents you may send with send_document:");
                foreach (var d in docs) context.AppendLine($"- id {d.Id}: {d.Name}. Send when: {d.When}");
            }
            context.AppendLine();
            context.AppendLine("The chat so far (oldest first):");
            context.Append(Transcript(msgs));
            context.AppendLine();
            context.AppendLine("Decide what to do now and do it with the tools: one send_reply (optionally alert_doctor, book_appointment, set_visit_day, send_document or note_chat as well), or no_reply, or hand_to_team.");

            var tools = Tools(docs.Count > 0);
            var messages = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = context.ToString() } };
            var replied = false;
            var finished = false;
            for (var turn = 0; turn < 4 && !finished; turn++)
            {
                JsonObject? res;
                try { res = await CallClaudeAsync(key!, s, messages, tools, ct); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
                {
                    run.Outcome = "error"; run.Detail = "Claude didn't answer: " + ex.Message; return run;
                }
                var content = res?["content"] as JsonArray ?? new JsonArray();
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });
                var results = new JsonArray();
                foreach (var block in content.OfType<JsonObject>().Where(b => b["type"]?.ToString() == "tool_use"))
                {
                    var name = block["name"]?.ToString() ?? "";
                    var input = block["input"] as JsonObject ?? new JsonObject();
                    string result;
                    try
                    {
                        (result, var terminal) = await ActAsync(name, input, c, lead, docs, s, dryRun, replied, run, ct);
                        if (name == "send_reply" && terminal) replied = true;
                        if (terminal) finished = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.LogWarning(ex, "Claude desk tool {Tool} failed", name);
                        result = "Failed: " + ex.Message;
                    }
                    results.Add(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = block["id"]?.ToString(), ["content"] = result });
                }
                if (results.Count == 0) { finished = true; break; }
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = results });
            }
            if (run.Outcome == "skipped") { run.Outcome = "no_reply"; run.Detail ??= "Claude didn't choose an action."; }
            return run;
        }

        private List<(string Id, string Name, string When)> DocsFor(ClaudeDeskSettings s)
        {
            var raw = _settings.Get("whatsapp.documents");
            if (string.IsNullOrWhiteSpace(raw) || s.Docs.Count == 0) return new();
            List<Controllers.WhatsAppHubController.WaDoc> saved;
            try { saved = JsonSerializer.Deserialize<List<Controllers.WhatsAppHubController.WaDoc>>(raw) ?? new(); } catch (JsonException) { return new(); }
            return s.Docs.Select(d => (d, saved.FirstOrDefault(x => x.Id == d.Id))).Where(p => p.Item2 != null && !string.IsNullOrWhiteSpace(p.d.When))
                .Select(p => (p.d.Id, p.Item2!.Name, p.d.When)).ToList();
        }

        private static JsonObject Tool(string name, string description, JsonObject props, params string[] required) => new()
        {
            ["name"] = name,
            ["description"] = description,
            ["input_schema"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) },
        };

        private static JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };

        public static JsonArray Tools(bool withDocs)
        {
            var t = new JsonArray
            {
                Tool("send_reply", "Send your WhatsApp reply to the person. Once per run.", new JsonObject
                {
                    ["text"] = Str("The message, in the person's language and script."),
                    ["book_button"] = new JsonObject { ["type"] = "boolean", ["description"] = "true puts the \"📅 Appointment lein\" button under the message; tapping it starts the booking chat, which asks the details itself. Use when you invite them to book." },
                }, "text"),
                Tool("alert_doctor", "Tell Dr Noori about this patient on his own WhatsApp, in short Hinglish.", new JsonObject
                {
                    ["problem"] = Str("The problem in a few simple Hinglish words, one line."),
                    ["points"] = new JsonObject { ["type"] = "array", ["items"] = Str("One short Hinglish point."), ["description"] = "Up to 6 points: what they asked, age, town, day they want to come, anything urgent." },
                    ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("new", "urgent", "complaint", "update"), ["description"] = "new (default), urgent (red flag), complaint, or update (a patient he already knows)." },
                }, "problem"),
                Tool("book_appointment", "Book the visit after the person confirmed the summary (step 2): the Purnia OPD in the hospital system, or Dr Noori's Friday OPD in Kishanganj. It also labels the chat and tells the doctor. You still write the confirmation yourself with send_reply.", new JsonObject
                {
                    ["name"] = Str("Patient's name as they wrote it."),
                    ["age"] = new JsonObject { ["type"] = "integer" },
                    ["sex"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("M", "F", "O") },
                    ["date"] = Str("yyyy-MM-dd."),
                    ["time"] = Str("HH:mm, optional."),
                    ["place"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("purnia", "kishanganj"), ["description"] = "purnia (default) or kishanganj (Fridays only)." },
                    ["reason"] = Str("Short reason in plain words, no medicines or tests."),
                }, "name", "date"),
                Tool("set_visit_day", "Only note a day they mentioned without asking for a booking (so reminders go). For a visit they confirmed, Purnia or Kishanganj, use book_appointment.", new JsonObject
                {
                    ["date"] = Str("yyyy-MM-dd."), ["time"] = Str("HH:mm, optional."),
                    ["place"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("purnia", "kishanganj"), ["description"] = "Where: the Purnia hospital or Dr Noori's Friday OPD in Kishanganj." },
                }, "date"),
                Tool("hand_to_team", "Leave this chat to the team, with a one-line note for them. Use after a polite reply when you can't help further, and every time you told them the team will call: it puts them on the team's call-back list.", new JsonObject
                {
                    ["note"] = Str("What the team should do, one line."),
                    ["call"] = new JsonObject { ["type"] = "boolean", ["description"] = "true (the default) when you told them the team will call; false when the team should only read the chat." },
                }, "note"),
                Tool("note_chat", "Update this chat's labels and notes for the team and later runs.", new JsonObject
                {
                    ["add"] = new JsonObject { ["type"] = "array", ["items"] = Str("A label, e.g. intro-sent, waiting-day, booked, kishanganj, complaint, red-flag, not-urology, discreet.") },
                    ["remove"] = new JsonObject { ["type"] = "array", ["items"] = Str("A label to take off.") },
                    ["note"] = Str("One short line for the next person, optional."),
                }),
                Tool("send_location", "Send the hospital's location as a WhatsApp map pin. Use with the address: when they ask where it is or how to come, and when a visit is booked.", new JsonObject()),
                Tool("no_reply", "Send nothing (for example only ok or thanks after the hospital already answered).", new JsonObject { ["reason"] = Str("Why.") }, "reason"),
            };
            if (withDocs)
                t.Add(Tool("send_document", "Send one of the listed pictures or documents, with a short caption in their language.", new JsonObject { ["id"] = Str("The document id."), ["caption"] = Str("Short caption.") }, "id"));
            return t;
        }

        private async Task<JsonObject?> CallClaudeAsync(string key, ClaudeDeskSettings s, JsonArray messages, JsonArray tools, CancellationToken ct)
        {
            var body = new JsonObject
            {
                ["model"] = string.IsNullOrWhiteSpace(s.Model) ? ClaudeDeskSettings.DefaultModel : s.Model,
                ["max_tokens"] = 1024,
                ["system"] = s.RulesText,
                ["tools"] = tools.DeepClone(),
                ["tool_choice"] = new JsonObject { ["type"] = "any" },
                ["messages"] = messages.DeepClone(),
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, (_config["Anthropic:BaseUrl"] ?? "https://api.anthropic.com").TrimEnd('/') + "/v1/messages")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("x-api-key", key);
            req.Headers.Add("anthropic-version", "2023-06-01");
            using var res = await _http.CreateClient("anthropic").SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                string? msg = null;
                try { msg = JsonNode.Parse(text)?["error"]?["message"]?.ToString(); } catch (JsonException) { }
                throw new InvalidOperationException($"{(int)res.StatusCode} {msg ?? "error"}");
            }
            return JsonNode.Parse(text) as JsonObject;
        }

        /// <summary>Does one tool call. Returns what Claude is told, and whether this ends the run.</summary>
        private async Task<(string Result, bool Terminal)> ActAsync(string name, JsonObject input, WaConversation c, Lead? lead,
            List<(string Id, string Name, string When)> docs, ClaudeDeskSettings s, bool dryRun, bool replied, DeskRun run, CancellationToken ct)
        {
            string S(string k) => input[k]?.ToString()?.Trim() ?? "";
            var draft = dryRun || s.Mode == "draft";
            switch (name)
            {
                case "send_reply":
                {
                    if (replied) return ("Already replied in this run; nothing more was sent.", true);
                    var text = S("text");
                    if (text.Length == 0) return ("Empty message: nothing sent.", false);
                    if (text.Length > 1500) text = text[..1500];
                    var why = Guard(text);
                    if (why != null) { run.Actions.Add("blocked reply: " + why); return ($"Not sent: {why}. Rewrite it.", false); }
                    run.Detail = text;
                    if (draft)
                    {
                        run.Outcome = "drafted";
                        run.Actions.Add("draft reply");
                        if (!dryRun && lead != null) await NoteAsync(lead.Id, "Claude would reply: " + text, ct);
                        return ("Saved as a draft (not sent).", true);
                    }
                    var withButton = string.Equals(S("book_button"), "true", StringComparison.OrdinalIgnoreCase);
                    var msg = withButton ? await _outbox.SendWithBookButtonAsync(c.Phone, text, "ai", By, c.LeadId, ct)
                        : await _outbox.SendTextAsync(c.Phone, text, "ai", By, c.LeadId, ct);
                    if (msg.Status == "sent")
                    {
                        c.Unread = 0;
                        if (lead != null) { lead.LastMessage = "You: " + LeadInbox.Shorten(text, 150); lead.Unread = 0; lead.FirstResponseAt ??= DateTime.UtcNow; if (lead.Status == "new") lead.Status = "contacted"; }
                    }
                    await _db.SaveChangesAsync(ct);
                    run.Outcome = msg.Status == "sent" ? "replied" : "error";
                    run.Actions.Add("reply " + msg.Status);
                    return (msg.Status == "sent" ? "Sent." : "Not sent: " + (msg.Error ?? msg.Status), true);
                }
                case "send_document":
                {
                    var d = docs.FirstOrDefault(x => x.Id == S("id"));
                    if (d.Id == null) return ("No such document.", false);
                    run.Actions.Add("document " + d.Name + (draft ? " (draft)" : ""));
                    if (draft) return ("Would send it (draft).", false);
                    var raw = _settings.Get("whatsapp.documents") ?? "[]";
                    var saved = JsonSerializer.Deserialize<List<Controllers.WhatsAppHubController.WaDoc>>(raw)?.FirstOrDefault(x => x.Id == d.Id);
                    if (saved == null) return ("That document isn't saved any more.", false);
                    var f = await _files.OpenAsync(saved.FileKey, ct);
                    if (f == null) return ("The file is no longer kept.", false);
                    byte[] bytes;
                    await using (var st = f.Value.Content) { await using var ms = new System.IO.MemoryStream(); await st.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
                    var msg = await _outbox.SendMediaAsync(_http, c.Phone, bytes, saved.Mime, saved.FileName, S("caption"), saved.FileKey, "ai", By, c.LeadId, ct);
                    await _db.SaveChangesAsync(ct);
                    return (msg.Status == "sent" ? "Sent." : "Not sent: " + (msg.Error ?? msg.Status), false);
                }
                case "alert_doctor":
                {
                    var kind = S("kind") is "urgent" or "complaint" or "update" ? S("kind") : "new";
                    var args = new JsonObject { ["phone"] = c.Phone, ["problem"] = S("problem"), ["points"] = input["points"]?.DeepClone(), ["kind"] = kind };
                    run.Actions.Add($"doctor alert ({kind})" + (draft ? " (draft)" : "") + ": " + S("problem"));
                    if (draft) return ("Would alert the doctor (draft).", false);
                    return (await LoopAsync("whatsapp_alert_doctor", args, s, ct), false);
                }
                case "book_appointment":
                {
                    var kish = S("place") == "kishanganj";
                    run.Actions.Add($"booking {S("name")} {S("date")}{(kish ? " Kishanganj" : "")}" + (draft ? " (draft)" : ""));
                    if (!DateOnly.TryParseExact(S("date"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var bday))
                        return ("Give the date as yyyy-MM-dd.", false);
                    var bin = new VisitBookingService.Input
                    {
                        Phone = c.Phone, LeadId = lead?.Id, Name = S("name"), Age = input["age"] is JsonValue av && av.TryGetValue<int>(out var age) ? age : null,
                        Sex = S("sex") is "M" or "F" or "O" ? S("sex") : null, Date = bday, Time = S("time").Length > 0 ? S("time") : null,
                        Place = kish ? "kishanganj" : "purnia", Reason = S("reason"), Confirm = false, AlertDoctor = true,
                    };
                    var check = VisitBookingService.Check(bin, DateOnly.FromDateTime(IstClock.NowIst));
                    if (check != null) return (check, false);
                    if (draft) return ("Would book it (draft).", false);
                    var br = await _visits.BookAsync(bin, By, "Claude", ct);
                    var steps = string.Join(" ", br.Steps.Select(x => $"{x.Name}: {x.Status} ({x.Detail})"));
                    return (br.Outcome switch
                    {
                        "needs_confirm" => "Not booked: " + br.Message + " Ask them for another day.",
                        "failed" => "Not booked: " + br.Message,
                        _ => "Booked. " + steps,
                    }, false);
                }
                case "set_visit_day":
                {
                    if (lead == null) return ("No lead for this chat: can't set a day.", false);
                    if (!DateOnly.TryParseExact(S("date"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
                        return ("Give the date as yyyy-MM-dd.", false);
                    var today = DateOnly.FromDateTime(IstClock.NowIst);
                    if (day < today || day > today.AddDays(60)) return ("Pick a day from today up to 60 days ahead.", false);
                    var kishanganj = S("place") == "kishanganj";
                    if (kishanganj && day.DayOfWeek != DayOfWeek.Friday) return ($"Dr Noori is in Kishanganj only on Fridays; {day:dddd d MMM} is not a Friday.", false);
                    var time = S("time");
                    if (time.Length > 0 && !TimeSpan.TryParseExact(time, new[] { @"hh\:mm", @"h\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out _)) return ("Give the time as HH:mm.", false);
                    if (kishanganj && time.Length == 0) time = "14:00";
                    run.Actions.Add($"visit day {day:yyyy-MM-dd}{(kishanganj ? " Kishanganj" : "")}" + (draft ? " (draft)" : ""));
                    if (draft) return ("Would set it (draft).", false);
                    if (lead.Status is "new" or "contacted" or "lost")
                    {
                        _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", By = By, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("appointment")} (day given on WhatsApp)" });
                        lead.Status = "appointment"; lead.ClosedAt = null; lead.LostReason = null;
                    }
                    LeadVisits.Set(_db, lead, day, time.Length > 0 ? time : null, kishanganj ? LeadVisits.KishanganjDoctor : null, By, kishanganj ? "Kishanganj OPD, set by Claude on WhatsApp" : "set by Claude on WhatsApp");
                    await _db.SaveChangesAsync(ct);
                    return ($"Saved: {day:dddd d MMM}{(kishanganj ? ", Kishanganj" : "")}. Reminders go out the evening before and that morning.", false);
                }
                case "hand_to_team":
                {
                    var note = S("note");
                    run.Actions.Add("to team: " + note);
                    if (run.Outcome is not ("replied" or "drafted")) run.Outcome = "handed";
                    run.Detail ??= note;
                    var call = input["call"] is not JsonValue cv || !cv.TryGetValue<bool>(out var callB) || callB;
                    if (!dryRun)
                    {
                        if (lead != null) await NoteAsync(lead.Id, "Claude: needs the team: " + note, ct);
                        c.Unread = Math.Max(1, c.Unread);
                        await _db.SaveChangesAsync(ct);
                    }
                    // A reply that only waits in draft promised nothing yet, so the call back comes when it is sent.
                    if (call && !draft && note.Length > 0)
                    {
                        var cb = await _callbacks.CreateAsync(c.Phone, lead?.Name ?? c.Name, note, null, null, By, ct);
                        run.Actions.Add($"call back by {(cb.Callback.DueAt + IstClock.Offset):h:mm tt}" + (cb.Merged ? " (added to the open one)" : ""));
                        return ($"The team will see it; call back listed for {(cb.Callback.DueAt + IstClock.Offset):d MMM, h:mm tt}.", true);
                    }
                    return ("The team will see it.", true);
                }
                case "note_chat":
                {
                    static List<string> Arr(JsonNode? n) => n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList() : new();
                    var add = Arr(input["add"]); var remove = Arr(input["remove"]); var line = S("note");
                    run.Actions.Add("notes: " + string.Join(" ", add.Select(a => "+" + a).Concat(remove.Select(r => "-" + r))) + (line.Length > 0 ? " · " + line : ""));
                    if (dryRun) return ("Would update the labels and notes (try run).", false);
                    // The team-only label is the team's to set: Claude never takes itself out or puts itself back.
                    add.RemoveAll(a => ChatLabels.Clean(a) == ChatLabels.TeamOnly);
                    remove.RemoveAll(r => ChatLabels.Clean(r) == ChatLabels.TeamOnly);
                    c.Labels = ChatLabels.Apply(c.Labels, null, add, remove);
                    if (line.Length > 0)
                    {
                        c.Notes = ChatLabels.AppendNote(c.Notes, line.Length > 300 ? line[..300] : line, "Claude", DateTime.UtcNow);
                        c.NotesAt = DateTime.UtcNow; c.NotesBy = By;
                    }
                    await _db.SaveChangesAsync(ct);
                    return ("Saved.", false);
                }
                case "send_location":
                {
                    if (run.Actions.Contains("location")) return ("Already sent.", false);
                    if (s.Lat == 0 && s.Lng == 0) return ("No map pin is saved for the hospital yet; give the address in words.", false);
                    run.Actions.Add("location" + (draft ? " (draft)" : ""));
                    if (draft) return ("Would send the map pin (draft).", false);
                    var msg = await _outbox.SendLocationAsync(c.Phone, s.Lat, s.Lng, s.PlaceName, s.PlaceAddress, s.MapsUrl, "ai", By, c.LeadId, ct);
                    await _db.SaveChangesAsync(ct);
                    return (msg.Status == "sent" ? "Map pin sent." : "Not sent: " + (msg.Error ?? msg.Status), false);
                }
                case "no_reply":
                    if (run.Outcome is not ("replied" or "drafted")) { run.Outcome = "no_reply"; run.Detail = S("reason"); }
                    return ("Nothing sent.", true);
                default:
                    return ("Unknown tool.", false);
            }
        }

        /// <summary>Last checks on a reply before it goes: no phone numbers but the hospital's, no superlatives.</summary>
        public static string? Guard(string text)
        {
            foreach (Match m in Regex.Matches(text, @"(?<!\d)(?:\+?91[\s-]?)?[6-9]\d{4}[\s-]?\d{5}(?!\d)"))
                return "it contains a phone number (" + m.Value + ")";
            if (Regex.IsMatch(text, @"\b(best|guaranteed?|100\s*%)\b", RegexOptions.IgnoreCase)) return "it uses a promise or superlative (best, guarantee, 100%)";
            return null;
        }

        private async Task NoteAsync(Guid leadId, string text, CancellationToken ct)
        {
            _db.LeadActivities.Add(new LeadActivity { LeadId = leadId, Kind = "note", Text = LeadInbox.Shorten(text, 1000), By = By });
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>Calls one of NexMarket's own tools as the person who turned the desk on.</summary>
        private async Task<string> LoopAsync(string tool, JsonObject args, ClaudeDeskSettings s, CancellationToken ct)
        {
            var t = McpCatalog.Find(tool);
            if (t == null) return "Failed: tool missing.";
            var bearer = await BearerAsync(s, ct);
            if (bearer == null) return "Failed: the person who turned Claude on can no longer use NexMarket. Turn it on again.";
            var (ok, text) = await _loop.CallAsync(t, args, bearer, ct);
            return (ok ? "Done: " : "Failed: ") + LeadInbox.Shorten(text, 600);
        }

        private async Task<string?> BearerAsync(ClaudeDeskSettings s, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(s.ActAs)) return null;
            var agent = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == s.ActAs, ct);
            if (agent == null || !agent.IsActive || !RoleChecks.IsDashboardRole(agent.Role)) return null;
            var now = DateTime.UtcNow;
            AgentRefreshToken? session = null;
            if (Guid.TryParse(_settings.Get(ClaudeDeskSettings.SessionKey), out var sid))
                session = await _db.AgentRefreshTokens.FirstOrDefaultAsync(t => t.Id == sid && t.AgentId == agent.AgentId && t.RevokedAt == null && t.ExpiresAt > now, ct);
            if (session == null)
            {
                session = new AgentRefreshToken
                {
                    AgentId = agent.AgentId, DeviceId = "claude-desk", DeviceType = "claude-desk", TokenHash = "",
                    ExpiresAt = now.AddDays(30), UserAgent = "Claude on the WhatsApp desk",
                };
                _db.AgentRefreshTokens.Add(session);
                await _db.SaveChangesAsync(ct);
                await _settings.SetAsync(new Dictionary<string, string?> { [ClaudeDeskSettings.SessionKey] = session.Id.ToString() }, Array.Empty<string>(), By, ct);
            }
            else if (session.ExpiresAt < now.AddDays(7))
            {
                session.ExpiresAt = now.AddDays(30);
                await _db.SaveChangesAsync(ct);
            }
            return AuthTokens.Jwt(_config, agent, session);
        }
    }

    /// <summary>Answers WhatsApp chats with Claude: wakes when a message comes in, and every 30 seconds anyway.</summary>
    public class ClaudeDeskWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ClaudeDeskWorker> _logger;
        private readonly OrgDirectory _orgs;
        /// <summary>Chats already looked at, keyed by organisation and number, with the message time handled.</summary>
        private readonly ConcurrentDictionary<string, DateTime> _done = new();

        public ClaudeDeskWorker(IServiceScopeFactory scopes, ILogger<ClaudeDeskWorker> logger, OrgDirectory orgs) { _scopes = scopes; _logger = logger; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await _orgs.ForEachAsync(_ => SweepAsync(stoppingToken)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Claude desk sweep failed"); }
                await ClaudeDeskSignal.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
                // A message just came in: give the booking bot and the desk their head start, then look.
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }

        private async Task SweepAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var desk = scope.ServiceProvider.GetRequiredService<ClaudeDesk>();
            var s = desk.Settings;
            // Reports and prescriptions patients sent are read first, so the reply and the doctor's alert can use them.
            if (desk.KeySet)
            {
                var reader = scope.ServiceProvider.GetRequiredService<ReportReader>();
                try
                {
                    foreach (var m in await reader.PendingAsync(4, ct))
                        if (await reader.ReadAsync(m, ct) != null) _logger.LogInformation("Read a report from {Phone}", m.Phone);
                }
                catch (AiUnavailableException ex) { _logger.LogInformation("Reports not read now: {Why}", ex.Message); }
            }
            if (s.Mode is not ("on" or "draft") || !desk.KeySet) return;
            var org = OrgScope.Current?.Key ?? "";
            foreach (var c in await desk.CandidatesAsync(s, ct))
            {
                var k = org + "|" + c.Phone;
                if (_done.TryGetValue(k, out var at) && c.LastInboundAt <= at) continue;
                // A fresh scope per chat: one chat's failure doesn't leave half-saved changes for the next.
                using var one = _scopes.CreateScope();
                var run = await one.ServiceProvider.GetRequiredService<ClaudeDesk>().RunAsync(c.Phone, false, false, ct);
                if (run.Outcome == "skipped" && ClaudeDesk.Transient(run.Detail)) continue;
                _done[k] = c.LastInboundAt ?? DateTime.UtcNow;
                if (run.Outcome != "skipped") { ClaudeDeskLog.Add(run); _logger.LogInformation("Claude desk {Outcome} for {Phone}", run.Outcome, c.Phone); }
                else if (run.Detail is not ("already answered" or "only thanks")) ClaudeDeskLog.Add(run);
            }
            foreach (var old in _done.Where(p => p.Value < DateTime.UtcNow.AddHours(-30)).Select(p => p.Key).ToList()) _done.TryRemove(old, out _);
        }
    }
}
