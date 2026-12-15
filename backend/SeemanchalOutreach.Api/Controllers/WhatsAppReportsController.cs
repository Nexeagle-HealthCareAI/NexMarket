using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// Reports patients send on WhatsApp, what was read from them, and the alert to the doctor.
    ///
    /// Claude reads each photo or PDF (through the NexMarket connector), writes down the values in it and a short
    /// observation for the desk, and when the patient needs the doctor, sends the doctor an alert with the patient's
    /// name, number, a summary and the reports. The inbox shows all of it beside the chat.
    /// </summary>
    [ApiController]
    [Route("api/v1/whatsapp")]
    [Authorize]
    [PageAccess(Pages.WhatsApp, Pages.Desk)]
    public class WhatsAppReportsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;

        public WhatsAppReportsController(IMarketingDbContext db, IAppSettings settings, IConfiguration config)
        {
            _db = db; _settings = settings; _config = config;
        }

        private static readonly string[] Placeholders = { "📷 Photo", "Sticker" };
        private static string? Caption(WaMessage m) => string.IsNullOrWhiteSpace(m.Text) || Placeholders.Contains(m.Text) || m.Text.StartsWith("📄 ") ? null : m.Text;

        private async Task<Dictionary<string, (string Name, Guid? LeadId)>> ConvsAsync(IEnumerable<string> phones, CancellationToken ct)
        {
            var list = phones.Distinct().ToList();
            return await _db.WaConversations.AsNoTracking().Where(c => list.Contains(c.Phone))
                .ToDictionaryAsync(c => c.Phone, c => (c.Name, c.LeadId), ct);
        }

        private object Row(WaMessage m, Dictionary<string, (string Name, Guid? LeadId)> convs)
        {
            var f = PatientReports.Fields(m);
            var c = convs.GetValueOrDefault(m.Phone);
            return new
            {
                id = m.Id, phone = m.Phone, name = c.Name ?? "+" + m.Phone, leadId = c.LeadId ?? m.LeadId, at = m.CreatedAt, type = m.Type,
                mime = f.GetValueOrDefault("mime"), file = f.GetValueOrDefault("file"), caption = Caption(m),
                read = f.ContainsKey("reportAt"), data = f.GetValueOrDefault("reportData"), note = f.GetValueOrDefault("reportNote"),
                readBy = f.GetValueOrDefault("reportBy"), readAt = f.GetValueOrDefault("reportAt"), toDoctorAt = f.GetValueOrDefault("toDoctorAt"),
            };
        }

        /// <summary>Photos and documents people sent: all of them, one person's, or only those nobody has read yet.</summary>
        [HttpGet("reports")]
        public async Task<IActionResult> List([FromQuery] string? phone, [FromQuery] bool pending = false, [FromQuery] int days = 7, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 30);
            var since = DateTime.UtcNow.AddDays(-days);
            var q = _db.WaMessages.AsNoTracking().Where(m => m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.CreatedAt >= since && m.ParamsJson != null);
            if (!string.IsNullOrWhiteSpace(phone)) { var p = LeadInbox.NormalizePhone(phone) ?? phone; q = q.Where(m => m.Phone == p); }
            var msgs = (await q.OrderByDescending(m => m.CreatedAt).Take(200).ToListAsync(ct)).Where(PatientReports.IsReport).ToList();
            if (pending) msgs = msgs.Where(m => !PatientReports.Fields(m).ContainsKey("reportAt")).ToList();
            var convs = await ConvsAsync(msgs.Select(m => m.Phone), ct);
            var alert = PatientReports.LoadAlert(_settings);
            // The doctor's own chat is not a patient's.
            if (!string.IsNullOrEmpty(alert.Phone)) msgs = msgs.Where(m => m.Phone != alert.Phone).ToList();
            return Ok(new { items = msgs.Select(m => Row(m, convs)), unread = msgs.Count(m => !PatientReports.Fields(m).ContainsKey("reportAt")) });
        }

        /// <summary>
        /// The file itself for Claude to read: a photo comes back as a picture (mcpImages), a PDF as a file (mcpFiles).
        /// The NexMarket connector turns these into what Claude sees; nothing is stored.
        /// </summary>
        [HttpGet("reports/{id:guid}/content")]
        public async Task<IActionResult> Content(Guid id, [FromServices] IHttpClientFactory http, CancellationToken ct)
        {
            var m = await _db.WaMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m == null || !PatientReports.IsReport(m) || LeadInbox.MediaOf(m) is not { } media) return NotFound(new { message = "No photo or document with that id." });
            var cfg = LeadInbox.Wa(_settings, _config);
            var (bytes, mime, err) = await PatientReports.DownloadAsync(http, cfg, media.Id, media.Mime, ct);
            if (bytes == null) return StatusCode(410, new { message = err });
            var convs = await ConvsAsync(new[] { m.Phone }, ct);
            var b64 = Convert.ToBase64String(bytes);
            var isImage = mime is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
            if (isImage && bytes.Length > 4_800_000) return StatusCode(413, new { message = "The photo is too large to read here; open it in the inbox." });
            return Ok(new
            {
                report = Row(m, convs), size = bytes.Length,
                mcpImages = isImage ? new[] { new { mime, data = b64 } } : null,
                mcpFiles = !isImage ? new[] { new { mime, data = b64, name = PatientReports.Fields(m).GetValueOrDefault("file") ?? "report.pdf" } } : null,
            });
        }

        public class ReportReadDto
        {
            public string? Data { get; set; }
            public string? Note { get; set; }
        }

        /// <summary>Saves what was read from a report: the values in it and a short observation for the desk.</summary>
        [HttpPut("reports/{id:guid}")]
        public async Task<IActionResult> Save(Guid id, [FromBody] ReportReadDto dto, [FromServices] ILiveEvents live, CancellationToken ct)
        {
            var m = await _db.WaMessages.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m == null || !PatientReports.IsReport(m)) return NotFound();
            var data = (dto.Data ?? "").Trim();
            var note = (dto.Note ?? "").Trim();
            if (data.Length == 0 && note.Length == 0) return BadRequest(new { message = "Write what the report says, an observation, or both." });
            if (data.Length > 4000 || note.Length > 1000) return BadRequest(new { message = "Keep the data under 4,000 characters and the observation under 1,000." });
            var f = PatientReports.Fields(m);
            f["reportData"] = data.Length > 0 ? data : null;
            f["reportNote"] = note.Length > 0 ? note : null;
            f["reportBy"] = User.Identity?.Name ?? User.AgentIdOf();
            f["reportAt"] = DateTime.UtcNow.ToString("o");
            PatientReports.SetFields(m, f);
            var leadId = m.LeadId ?? await _db.WaConversations.Where(c => c.Phone == m.Phone).Select(c => c.LeadId).FirstOrDefaultAsync(ct);
            if (leadId != null && note.Length > 0)
                _db.LeadActivities.Add(new LeadActivity { LeadId = leadId.Value, Kind = "note", Text = "Report read: " + LeadInbox.Shorten(note, 400), By = User.AgentIdOf() });
            await _db.SaveChangesAsync(ct);
            await live.PublishAsync(new LiveEvent { Kind = "lead", Text = "A report sent on WhatsApp was read", RefId = leadId?.ToString() });
            return Ok(new { ok = true });
        }

        /// <summary>Where doctor alerts go, the template used, and reports still waiting for the doctor to open his chat.</summary>
        [HttpGet("doctor-alert")]
        public IActionResult AlertSettings()
        {
            var a = PatientReports.LoadAlert(_settings);
            var pending = PatientReports.LoadPending(_settings);
            return Ok(new { phone = a.Phone, template = a.Template, language = a.Language, waiting = pending.Select(p => new { patient = p.Patient, reports = p.Ids.Count, at = p.At }) });
        }

        public class AlertSettingsDto
        {
            public string? Phone { get; set; }
            public string? Template { get; set; }
            public string? Language { get; set; }
        }

        [HttpPut("doctor-alert")]
        public async Task<IActionResult> SetAlertSettings([FromBody] AlertSettingsDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return Forbid();
            var a = PatientReports.LoadAlert(_settings);
            if (dto.Phone != null)
            {
                if (dto.Phone.Trim().Length == 0) a.Phone = null;
                else
                {
                    var p = LeadInbox.NormalizePhone(dto.Phone);
                    if (p == null) return BadRequest(new { message = "That doesn't look like a WhatsApp number." });
                    a.Phone = p;
                }
            }
            if (!string.IsNullOrWhiteSpace(dto.Template))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(dto.Template.Trim(), "^[a-z0-9_]{1,100}$")) return BadRequest(new { message = "Template names are lowercase letters, numbers and underscores." });
                a.Template = dto.Template.Trim();
            }
            if (!string.IsNullOrWhiteSpace(dto.Language)) a.Language = dto.Language.Trim();
            await _settings.SetAsync(new Dictionary<string, string?> { [PatientReports.AlertKey] = JsonSerializer.Serialize(a, new JsonSerializerOptions(JsonSerializerDefaults.Web)) },
                Array.Empty<string>(), User.AgentIdOf(), ct);
            return Ok(new { phone = a.Phone, template = a.Template, language = a.Language });
        }

        public class DoctorAlertDto
        {
            /// <summary>One or two lines: what the patient says and what the reports show (the older one-paragraph alert).</summary>
            public string? Summary { get; set; }
            /// <summary>The patient's problem in a few words, in simple Hinglish (one line).</summary>
            public string? Problem { get; set; }
            /// <summary>What the doctor should see at a glance: key report findings and anything urgent, one point per item.</summary>
            public List<string>? Points { get; set; }
            /// <summary>Send again even though this patient was sent within the last 12 hours.</summary>
            public bool Force { get; set; }
        }

        /// <summary>
        /// Tells the doctor about this patient on his own WhatsApp: name, number, a short summary and a link to the chat, then
        /// the reports the patient sent in the last 7 days (straight away when the doctor's chat is open, otherwise as soon as
        /// he replies).
        /// </summary>
        [HttpPost("conversations/{phone}/alert-doctor")]
        public async Task<IActionResult> AlertDoctor(string phone, [FromBody] DoctorAlertDto dto, [FromServices] WhatsAppOutbox outbox,
            [FromServices] IHttpClientFactory http, [FromServices] IFileStore files, CancellationToken ct)
        {
            var a = PatientReports.LoadAlert(_settings);
            if (string.IsNullOrEmpty(a.Phone)) return BadRequest(new { message = "No doctor's number is set for alerts yet." });
            var p = LeadInbox.NormalizePhone(phone) ?? phone;
            var c = await _db.WaConversations.FirstOrDefaultAsync(x => x.Phone == p, ct);
            if (c == null) return NotFound();
            if (c.Phone == a.Phone) return BadRequest(new { message = "That is the doctor's own chat." });
            static string OneLine(string? t) => System.Text.RegularExpressions.Regex.Replace((t ?? "").Trim(), @"\s+", " ");
            var problem = OneLine(dto.Problem);
            var points = (dto.Points ?? new List<string>()).Select(OneLine).Where(x => x.Length > 0).Take(6).ToList();
            var summary = OneLine(dto.Summary);
            if (problem.Length == 0 && summary.Length == 0) return BadRequest(new { message = "Write the patient's problem (and the main points from the reports)." });
            if (problem.Length > 200 || points.Any(x => x.Length > 200) || summary.Length > 700) return BadRequest(new { message = "Keep the problem and each point under 200 characters." });
            if (summary.Length == 0) summary = problem + (points.Count > 0 ? ". " + string.Join("; ", points) : "");
            if (problem.Length == 0) problem = summary.Length > 200 ? summary[..200] : summary;

            // Once per patient in 12 hours unless asked again: the doctor shouldn't get the same patient twice.
            var since = DateTime.UtcNow.AddHours(-12);
            if (!dto.Force && await _db.WaMessages.AnyAsync(m => m.Phone == a.Phone && m.Direction == "out" && m.Source == "alert" && m.Type != "image" && m.Type != "document" && m.CreatedAt >= since && m.Status == "sent" && ((m.ParamsJson != null && m.ParamsJson.Contains(p)) || m.Text.Contains("?c=" + p)), ct))
                return Conflict(new { message = "The doctor already got an alert for this patient in the last 12 hours." });

            var reports = (await _db.WaMessages.Where(m => m.Phone == p && m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.CreatedAt >= DateTime.UtcNow.AddDays(-7))
                .OrderBy(m => m.CreatedAt).ToListAsync(ct)).Where(PatientReports.IsReport).Where(m => !PatientReports.Fields(m).ContainsKey("toDoctorAt")).Take(10).ToList();
            var name = c.Name.StartsWith("+") ? "Name not given" : c.Name;
            var reportsText = reports.Count == 0 ? "No reports sent" : reports.Count == 1 ? "1 report" : $"{reports.Count} reports";
            var origin = Request.Headers.Origin.ToString();
            var baseUrl = (origin.StartsWith("https://") ? origin : _config["App:WebUrl"] ?? "https://nexmarket.nexeagle.com").TrimEnd('/');
            var link = $"{baseUrl}/admin/whatsapp?c={p}";
            var key = points.Count == 0 ? "Report nahi bheja" : string.Join(" | ", points);
            if (key.Length > 600) key = key[..600] + "…";
            var reportsHi = reports.Count == 0 ? "Koi report nahi" : reports.Count == 1 ? "1 report" : $"{reports.Count} reports";

            await outbox.ConversationAsync(a.Phone, "Doctor alerts", ct);
            var docConv = await _db.WaConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Phone == a.Phone, ct);
            var docOpen = docConv?.LastInboundAt != null && docConv.LastInboundAt > DateTime.UtcNow.AddHours(-24);
            WaMessage msg;
            if (docOpen)
            {
                // The doctor wrote in the last 24 hours: a free message, laid out in points so he takes it in at a glance.
                var lines = new List<string> { "🩺 *Naya patient*", "", $"👤 *{name}*", $"📞 {PatientReports.Show(p)}", "", $"❗ *Problem:* {problem}" };
                if (points.Count > 0) { lines.Add(""); lines.Add("🔎 *Zaroori baatein:*"); lines.AddRange(points.Select(x => "• " + x)); }
                lines.Add(""); lines.Add($"📄 *Report:* {reportsHi}{(reports.Count > 0 ? " (neeche aa rahe hain)" : "")}");
                lines.Add($"💬 Chat: {link}");
                msg = await outbox.SendTextAsync(a.Phone, string.Join("\n", lines), "alert", User.AgentIdOf(), null, ct);
            }
            else
            {
                // Outside the 24 hours only an approved template goes. The old template takes one paragraph; any other takes
                // one value per line: name, number, problem, key points, reports, link.
                var legacy = a.Template == "nx_patient_alert";
                var values = legacy ? new List<string> { name, PatientReports.Show(p), summary, reportsText, link }
                    : new List<string> { name, PatientReports.Show(p), problem, key, reportsHi, link };
                var preview = legacy
                    ? $"New patient on WhatsApp: {name}, {PatientReports.Show(p)}. {summary} Reports: {reportsText}. Reply OK to get the reports here, or open the chat: {link}"
                    : $"🩺 Naya patient\n👤 {name}\n📞 {PatientReports.Show(p)}\n❗ Problem: {problem}\n🔎 Zaroori: {key}\n📄 Report: {reportsHi}\nReports yahin paane ke liye OK reply karein.\nChat: {link}";
                msg = await outbox.SendTemplateAsync(a.Phone, a.Template, a.Language, values, preview, "alert", User.AgentIdOf(), null, null, ct);
            }
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the alert." });

            if (c.LeadId != null)
                _db.LeadActivities.Add(new LeadActivity { LeadId = c.LeadId.Value, Kind = "note", Text = "Sent to the doctor on WhatsApp: " + LeadInbox.Shorten(summary, 300), By = User.AgentIdOf() });

            // The reports: now if the doctor's chat is open, else when he replies.
            var sent = 0; string? fileError = null; var waiting = 0;
            if (reports.Count > 0)
            {
                if (docOpen)
                    (sent, fileError) = await PatientReports.SendFilesAsync(_db, outbox, http, files, LeadInbox.Wa(_settings, _config), a.Phone, reports, $"{name} ({PatientReports.Show(p)})", User.AgentIdOf(), ct);
                var left = reports.Where(m => !PatientReports.Fields(m).ContainsKey("toDoctorAt")).Select(m => m.Id).ToList();
                if (left.Count > 0)
                {
                    var pending = PatientReports.LoadPending(_settings);
                    pending.RemoveAll(x => x.Patient == p);
                    pending.Add(new PatientReports.Pending { Patient = p, Ids = left, At = DateTime.UtcNow });
                    await PatientReports.SavePendingAsync(_settings, pending, User.AgentIdOf(), ct);
                    waiting = left.Count;
                }
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new
            {
                ok = true, alert = msg.Id, reportsSent = sent, reportsWaiting = waiting, fileError,
                note = waiting > 0 ? "The doctor's chat isn't open, so the reports go as soon as he replies to the alert." : null,
            });
        }
    }
}
