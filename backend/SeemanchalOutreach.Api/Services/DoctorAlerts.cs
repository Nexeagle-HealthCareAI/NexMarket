using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// What an alert to the doctor is about, and how often NexMarket lets it go for one patient. Every alert's first line
    /// says its kind, so the rules can be checked against the alerts already sent.
    /// </summary>
    public static class AlertKinds
    {
        public const string New = "new", Booked = "booked", Urgent = "urgent", Complaint = "complaint", Update = "update";
        public static readonly string[] All = { New, Booked, Urgent, Complaint, Update };
        /// <summary>Alerts for one patient in one day (India time); urgent ones have their own, higher limit.</summary>
        public const int PerDay = 4, UrgentPerDay = 6;

        public static string Header(string kind) => kind switch
        {
            Booked => "📅 Visit booked", Urgent => "🚨 Urgent", Complaint => "⚠️ Shikayat", Update => "🔄 Update", _ => "🩺 Naya patient",
        };

        public static string Normalize(string? kind) => All.Contains((kind ?? "").Trim().ToLowerInvariant()) ? kind!.Trim().ToLowerInvariant() : New;

        /// <summary>The kind of an alert already sent, from its first line (older alerts, before kinds, count as new).</summary>
        public static string Of(string? text)
        {
            var t = Regex.Replace(text ?? "", @"[*_]", "").TrimStart();
            foreach (var k in All) if (k != New && t.StartsWith(Header(k), StringComparison.Ordinal)) return k;
            return New;
        }

        public record Sent(DateTime At, string Kind);

        /// <summary>
        /// Why another alert of this kind for this patient shouldn't go now, or null when it may.
        /// A new patient goes once in 12 hours. Booked visits, complaints and updates go once per kind in 12 hours.
        /// force lets one more of a kind through. Urgent always goes, up to its own daily limit. Never more than
        /// <see cref="PerDay"/> alerts a day for one patient.
        /// </summary>
        public static string? WhyNot(string kind, bool force, IReadOnlyList<Sent> sent, DateTime nowUtc)
        {
            var dayStart = (nowUtc + IstClock.Offset).Date - IstClock.Offset;
            var today = sent.Where(s => s.At >= dayStart).ToList();
            if (kind == Urgent)
                return today.Count(s => s.Kind == Urgent) >= UrgentPerDay ? $"The doctor already got {UrgentPerDay} urgent alerts for this patient today." : null;
            if (today.Count(s => s.Kind != Urgent) >= PerDay) return $"The doctor already got {PerDay} alerts for this patient today. Call him if it can't wait.";
            if (force) return null;
            var since = nowUtc.AddHours(-12);
            var recent = sent.Where(s => s.At >= since).ToList();
            if (kind == New && recent.Count > 0) return "The doctor already got an alert for this patient in the last 12 hours.";
            if (kind != New && recent.Any(s => s.Kind == kind)) return $"The doctor already got a \"{Header(kind)}\" alert for this patient in the last 12 hours.";
            return null;
        }
    }

    /// <summary>
    /// Tells the doctor about a patient on his own WhatsApp: name, number, the problem in points and a link to the chat,
    /// then the reports the patient sent in the last 7 days (straight away when his chat is open, else when he replies).
    /// </summary>
    public class DoctorAlertService
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly WhatsAppOutbox _outbox;
        private readonly IHttpClientFactory _http;
        private readonly IFileStore _files;

        public DoctorAlertService(IMarketingDbContext db, IAppSettings settings, IConfiguration config, WhatsAppOutbox outbox, IHttpClientFactory http, IFileStore files)
        {
            _db = db; _settings = settings; _config = config; _outbox = outbox; _http = http; _files = files;
        }

        public sealed class Input
        {
            public string Phone { get; set; } = "";
            public string? Kind { get; set; }
            public string? Problem { get; set; }
            public List<string>? Points { get; set; }
            public string? Summary { get; set; }
            public bool Force { get; set; }
        }

        /// <summary>Code: ok | bad (a mistake in the request) | not_found | already (the rules held it back) | failed (WhatsApp refused).</summary>
        public sealed record Result(string Code, string? Message, Guid? Alert = null, int ReportsSent = 0, int ReportsWaiting = 0, string? FileError = null, string? Note = null, string Kind = AlertKinds.New)
        {
            public bool Ok => Code == "ok";
        }

        /// <summary>The alerts already sent to the doctor about this patient in the last two days (not the report files).</summary>
        public async Task<List<AlertKinds.Sent>> SentAsync(string doctorPhone, string patient, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddHours(-48);
            var rows = await _db.WaMessages.AsNoTracking()
                .Where(m => m.Phone == doctorPhone && m.Direction == "out" && m.Source == "alert" && m.Type != "image" && m.Type != "document" && m.CreatedAt >= since && m.Status != "failed" && m.Status != "blocked"
                    && ((m.ParamsJson != null && m.ParamsJson.Contains(patient)) || m.Text.Contains("?c=" + patient)))
                .Select(m => new { m.CreatedAt, m.Text }).ToListAsync(ct);
            return rows.Select(r => new AlertKinds.Sent(r.CreatedAt, AlertKinds.Of(r.Text))).ToList();
        }

        public async Task<Result> SendAsync(Input dto, string by, string? baseUrl, CancellationToken ct)
        {
            var a = PatientReports.LoadAlert(_settings);
            if (string.IsNullOrEmpty(a.Phone)) return new("bad", "No doctor's number is set for alerts yet.");
            var p = LeadInbox.NormalizePhone(dto.Phone) ?? dto.Phone;
            var c = await _db.WaConversations.FirstOrDefaultAsync(x => x.Phone == p, ct);
            if (c == null) return new("not_found", "No WhatsApp chat with that number.");
            if (c.Phone == a.Phone) return new("bad", "That is the doctor's own chat.");
            static string OneLine(string? t) => Regex.Replace((t ?? "").Trim(), @"\s+", " ");
            var kind = AlertKinds.Normalize(dto.Kind);
            var problem = OneLine(dto.Problem);
            var points = (dto.Points ?? new List<string>()).Select(OneLine).Where(x => x.Length > 0).Take(6).ToList();
            // No points given: the values read from the reports they sent this week.
            if (points.Count == 0) points = (await ReportReader.PointsAsync(_db, p, ct)).Select(OneLine).ToList();
            var summary = OneLine(dto.Summary);
            if (problem.Length == 0 && summary.Length == 0) return new("bad", "Write the patient's problem (and the main points from the reports).");
            if (problem.Length > 200 || points.Any(x => x.Length > 200) || summary.Length > 700) return new("bad", "Keep the problem and each point under 200 characters.");
            if (summary.Length == 0) summary = problem + (points.Count > 0 ? ". " + string.Join("; ", points) : "");
            if (problem.Length == 0) problem = summary.Length > 200 ? summary[..200] : summary;

            var why = AlertKinds.WhyNot(kind, dto.Force, await SentAsync(a.Phone, p, ct), DateTime.UtcNow);
            if (why != null) return new("already", why, Kind: kind);

            var reports = (await _db.WaMessages.Where(m => m.Phone == p && m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.CreatedAt >= DateTime.UtcNow.AddDays(-7))
                .OrderBy(m => m.CreatedAt).ToListAsync(ct)).Where(PatientReports.IsReport).Where(m => !PatientReports.Fields(m).ContainsKey("toDoctorAt")).Take(10).ToList();
            var name = c.Name.StartsWith("+") ? "Name not given" : c.Name;
            var reportsText = reports.Count == 0 ? "No reports sent" : reports.Count == 1 ? "1 report" : $"{reports.Count} reports";
            var root = (baseUrl != null && baseUrl.StartsWith("https://") ? baseUrl : _config["App:WebUrl"] ?? "https://nexmarket.nexeagle.com").TrimEnd('/');
            var link = $"{root}/admin/whatsapp?c={p}";
            var key = points.Count == 0 ? "Report nahi bheja" : string.Join(" | ", points);
            if (key.Length > 600) key = key[..600] + "…";
            var reportsHi = reports.Count == 0 ? "Koi report nahi" : reports.Count == 1 ? "1 report" : $"{reports.Count} reports";
            var header = AlertKinds.Header(kind);

            await _outbox.ConversationAsync(a.Phone, "Doctor alerts", ct);
            var docConv = await _db.WaConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Phone == a.Phone, ct);
            var docOpen = docConv?.LastInboundAt != null && docConv.LastInboundAt > DateTime.UtcNow.AddHours(-24);
            WaMessage msg;
            if (docOpen)
            {
                // The doctor wrote in the last 24 hours: a free message, laid out in points so he takes it in at a glance.
                var lines = new List<string> { $"*{header}*", "", $"👤 *{name}*", $"📞 {PatientReports.Show(p)}", "", $"❗ *{(kind == AlertKinds.Booked ? "Visit" : "Problem")}:* {problem}" };
                if (points.Count > 0) { lines.Add(""); lines.Add("🔎 *Zaroori baatein:*"); lines.AddRange(points.Select(x => "• " + x)); }
                lines.Add(""); lines.Add($"📄 *Report:* {reportsHi}{(reports.Count > 0 ? " (neeche aa rahe hain)" : "")}");
                lines.Add($"💬 Chat: {link}");
                msg = await _outbox.SendTextAsync(a.Phone, string.Join("\n", lines), "alert", by, null, ct);
            }
            else
            {
                // Outside the 24 hours only an approved template goes. Its wording is fixed, so the kind leads the problem line.
                var legacy = a.Template == "nx_patient_alert";
                var prefix = kind == AlertKinds.New ? "" : header + ": ";
                var values = legacy ? new List<string> { name, PatientReports.Show(p), prefix + summary, reportsText, link }
                    : new List<string> { name, PatientReports.Show(p), prefix + problem, key, reportsHi, link };
                var preview = legacy
                    ? $"{header}: {name}, {PatientReports.Show(p)}. {summary} Reports: {reportsText}. Reply OK to get the reports here, or open the chat: {link}"
                    : $"{header}\n👤 {name}\n📞 {PatientReports.Show(p)}\n❗ Problem: {prefix}{problem}\n🔎 Zaroori: {key}\n📄 Report: {reportsHi}\nReports yahin paane ke liye OK reply karein.\nChat: {link}";
                msg = await _outbox.SendTemplateAsync(a.Phone, a.Template, a.Language, values, preview, "alert", by, null, null, ct);
            }
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return new("failed", msg.Error ?? "WhatsApp didn't accept the alert.", Kind: kind);

            if (c.LeadId != null)
                _db.LeadActivities.Add(new LeadActivity { LeadId = c.LeadId.Value, Kind = "note", Text = $"Sent to the doctor on WhatsApp ({header}): " + LeadInbox.Shorten(summary, 300), By = by });

            // The reports: now if the doctor's chat is open, else when he replies.
            var sentFiles = 0; string? fileError = null; var waiting = 0;
            if (reports.Count > 0)
            {
                if (docOpen)
                    (sentFiles, fileError) = await PatientReports.SendFilesAsync(_db, _outbox, _http, _files, LeadInbox.Wa(_settings, _config), a.Phone, reports, $"{name} ({PatientReports.Show(p)})", by, ct);
                var left = reports.Where(m => !PatientReports.Fields(m).ContainsKey("toDoctorAt")).Select(m => m.Id).ToList();
                if (left.Count > 0)
                {
                    var pending = PatientReports.LoadPending(_settings);
                    pending.RemoveAll(x => x.Patient == p);
                    pending.Add(new PatientReports.Pending { Patient = p, Ids = left, At = DateTime.UtcNow });
                    await PatientReports.SavePendingAsync(_settings, pending, by, ct);
                    waiting = left.Count;
                }
            }
            await _db.SaveChangesAsync(ct);
            return new("ok", null, msg.Id, sentFiles, waiting, fileError,
                waiting > 0 ? "The doctor's chat isn't open, so the reports go as soon as he replies to the alert." : null, kind);
        }
    }
}
