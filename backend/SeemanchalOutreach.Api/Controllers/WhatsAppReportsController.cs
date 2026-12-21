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
            /// <summary>new (default) | booked | urgent | complaint | update: what the alert is about.</summary>
            public string? Kind { get; set; }
            /// <summary>Let one more of this kind through even though one went in the last 12 hours.</summary>
            public bool Force { get; set; }
        }

        /// <summary>
        /// Tells the doctor about this patient on his own WhatsApp (see <see cref="DoctorAlertService"/>): name, number, the
        /// problem in points and a link to the chat, then the reports the patient sent in the last 7 days.
        /// </summary>
        [HttpPost("conversations/{phone}/alert-doctor")]
        public async Task<IActionResult> AlertDoctor(string phone, [FromBody] DoctorAlertDto dto, [FromServices] DoctorAlertService alerts, CancellationToken ct)
        {
            var r = await alerts.SendAsync(new DoctorAlertService.Input { Phone = phone, Kind = dto.Kind, Problem = dto.Problem, Points = dto.Points, Summary = dto.Summary, Force = dto.Force },
                User.AgentIdOf(), Request.Headers.Origin.ToString(), ct);
            return r.Code switch
            {
                "not_found" => NotFound(new { message = r.Message }),
                "already" => Conflict(new { message = r.Message, kind = r.Kind }),
                "bad" or "failed" => BadRequest(new { message = r.Message }),
                _ => Ok(new { ok = true, alert = r.Alert, kind = r.Kind, reportsSent = r.ReportsSent, reportsWaiting = r.ReportsWaiting, fileError = r.FileError, note = r.Note }),
            };
        }

        /// <summary>The alerts the doctor got about this patient in the last two days, and whether another may go now.</summary>
        [HttpGet("conversations/{phone}/alerts")]
        public async Task<IActionResult> Alerts(string phone, [FromServices] DoctorAlertService alerts, CancellationToken ct)
        {
            var a = PatientReports.LoadAlert(_settings);
            if (string.IsNullOrEmpty(a.Phone)) return Ok(new { items = Array.Empty<object>(), canSend = new Dictionary<string, string?>() });
            var p = LeadInbox.NormalizePhone(phone) ?? phone;
            var sent = await alerts.SentAsync(a.Phone, p, ct);
            var now = DateTime.UtcNow;
            return Ok(new
            {
                items = sent.OrderByDescending(s => s.At).Select(s => new { at = s.At, kind = s.Kind }),
                // For each kind: null when one may go now, else why not.
                canSend = AlertKinds.All.ToDictionary(k => k, k => AlertKinds.WhyNot(k, false, sent, now)),
            });
        }
    }
}
