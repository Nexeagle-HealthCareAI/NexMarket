using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class HmsLinkKeyDto { public string? Key { get; set; } }
    public class HmsLinkDisconnectDto { public bool RemoveData { get; set; } }
    public class HmsDocumentSendDto
    {
        /// <summary>The patient's phone in 1HMS (the documents are found by it).</summary>
        public string? Phone { get; set; }
        public string? DocumentId { get; set; }
        /// <summary>Another number to send to (family). Needs Checked.</summary>
        public string? To { get; set; }
        /// <summary>Staff checked that the other number is the patient's or family's.</summary>
        public bool Checked { get; set; }
        public string? PatientName { get; set; }
    }
    public class HmsAdmissionDto
    {
        public Guid? LeadId { get; set; }
        public string? Phone { get; set; }
        public string? Name { get; set; }
        public string? DoctorId { get; set; }
        public string? PlannedDate { get; set; }
        public string? Reason { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>
    /// The 1HMS link: Settings › Hospital software › 1HMS (paste the key the 1HMS admin made, see what 1HMS allows, sync),
    /// the 1HMS panel on a lead or chat (visits, admissions, documents, sending a document on WhatsApp, requesting an
    /// admission), and Reports › Hospital data.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/hms-link")]
    public class HmsLinkController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly HmsLinkService _link;
        private readonly WhatsAppOutbox _outbox;
        private readonly IFileStore _files;
        private readonly System.Net.Http.IHttpClientFactory _http;

        public HmsLinkController(IMarketingDbContext db, HmsLinkService link, WhatsAppOutbox outbox, IFileStore files, System.Net.Http.IHttpClientFactory http)
        {
            _db = db; _link = link; _outbox = outbox; _files = files; _http = http;
        }

        private string Me => User.AgentIdOf();
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;

        public static readonly Dictionary<string, string> PermissionLabels = new()
        {
            ["book_opd"] = "Book OPD", ["request_admission"] = "Request admissions", ["prescriptions"] = "Prescriptions",
            ["discharge"] = "Discharge letters", ["opd_records"] = "OPD records", ["ipd_records"] = "IPD records",
        };

        // ───────────────────────────── Settings ─────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            var c = _link.Cfg;
            return Ok(new
            {
                connected = c.Connected, state = c.Connected ? c.State ?? "connected" : null, hospital = c.HospitalName, error = c.LastError,
                permissions = c.Permissions.Select(p => new { key = p, label = PermissionLabels.TryGetValue(p, out var l) ? l : p }),
                doctors = c.Doctors.Select(d => new { id = d.Id, name = d.Name }),
                lastSync = c.LastSync,
                visits = await _db.HmsVisits.CountAsync(ct), admissions = await _db.HmsAdmissions.CountAsync(ct),
                canEdit = User.IsAdmin(),
            });
        }

        /// <summary>Checks the key with 1HMS and keeps it (encrypted) only when 1HMS accepts it.</summary>
        [HttpPut("key")]
        public async Task<IActionResult> SaveKey([FromBody] HmsLinkKeyDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can connect 1HMS." });
            var (ok, err) = await _link.ConnectAsync(dto.Key ?? "", Me, ct);
            if (!ok) return BadRequest(new { message = err });
            return await Get(ct);
        }

        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh(CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can do this." });
            var (ok, err) = await _link.RefreshAsync(Me, ct);
            if (!ok) return BadRequest(new { message = err });
            return await Get(ct);
        }

        [HttpPost("sync")]
        [PageAccess(Pages.Desk, Level = Pages.Edit)]
        public async Task<IActionResult> Sync(CancellationToken ct)
        {
            var r = await _link.SyncAsync(Me, ct);
            return Ok(new { visits = r.Visits, admissions = r.Admissions, requests = r.Requests, arrived = r.Arrived, admitted = r.Admitted, error = r.Error });
        }

        [HttpPost("disconnect")]
        public async Task<IActionResult> Disconnect([FromBody] HmsLinkDisconnectDto? dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can disconnect 1HMS." });
            await _link.DisconnectAsync(dto?.RemoveData == true, Me, ct);
            return await Get(ct);
        }

        // ───────────────────────────── The 1HMS panel ─────────────────────────────

        /// <summary>What 1HMS has for a phone: visits and admissions brought in, admission requests, and documents (read live).</summary>
        [HttpGet("patient/{phone}")]
        [PageAccess(Pages.Desk, Pages.WhatsApp)]
        public async Task<IActionResult> Patient(string phone, CancellationToken ct)
        {
            var p = LeadInbox.NormalizePhone(phone);
            if (p == null) return BadRequest(new { message = "A 10-digit mobile number is needed." });
            var c = _link.Cfg;
            if (!c.Connected) return Ok(new { connected = false });
            var visits = await _db.HmsVisits.AsNoTracking().Where(v => v.Phone == p).OrderByDescending(v => v.Day).Take(20)
                .Select(v => new { day = v.Day.ToString("yyyy-MM-dd"), status = v.Status, came = v.Status, doctor = v.DoctorName, problem = v.Problem }).ToListAsync(ct);
            var admissions = await _db.HmsAdmissions.AsNoTracking().Where(a => a.Phone == p).OrderByDescending(a => a.AdmittedAt).Take(10)
                .Select(a => new { admittedAt = a.AdmittedAt, dischargedAt = a.DischargedAt, status = a.Status, doctor = a.DoctorName, procedure = a.Procedure }).ToListAsync(ct);
            var requests = (await _db.HmsAdmissionRequests.AsNoTracking().Where(r => r.Phone == p).OrderByDescending(r => r.CreatedAt).Take(10).ToListAsync(ct))
                .Select(HmsLinkService.View).ToList();
            List<object> docs = new();
            string? docError = null;
            if (c.May("prescriptions") || c.May("discharge"))
            {
                var (items, err) = await _link.DocumentsAsync(p, ct);
                docError = err;
                docs = items.Select(d => (object)new { id = d.Id, kind = d.Kind, label = HmsLinkService.KindLabel(d.Kind), doctor = d.DoctorName, date = d.Date, fileName = d.FileName, source = d.Source }).ToList();
            }
            var chat = await _db.WaConversations.AsNoTracking().Where(x => x.Phone == p).Select(x => new { x.LastInboundAt }).FirstOrDefaultAsync(ct);
            return Ok(new
            {
                connected = true, state = c.State, phone = p,
                may = new { admission = c.May("request_admission"), documents = c.May("prescriptions") || c.May("discharge"), records = c.May("opd_records") || c.May("ipd_records") },
                doctors = c.Doctors.Select(d => new { id = d.Id, name = d.Name }),
                visits, admissions, requests, documents = docs, documentsError = docError,
                windowOpen = chat?.LastInboundAt > DateTime.UtcNow.AddHours(-24),
            });
        }

        /// <summary>Opens a document from 1HMS (for View).</summary>
        [HttpGet("documents/{documentId}")]
        [PageAccess(Pages.Desk, Pages.WhatsApp)]
        public async Task<IActionResult> Open(string documentId, CancellationToken ct)
        {
            var (bytes, mime, name, err) = await _link.FileAsync(documentId, ct);
            if (bytes == null) return BadRequest(new { message = err });
            return File(bytes, mime, name);
        }

        /// <summary>
        /// Sends a prescription or discharge letter on WhatsApp. To the patient's own 1HMS number; another number only when
        /// staff ticked that they checked it is the patient's or family's. Inside the 24-hour window it goes as a document;
        /// outside, as the share template with the document on top. People who said stop get nothing.
        /// </summary>
        [HttpPost("documents/send")]
        [PageAccess(Pages.WhatsApp, Level = Pages.Edit)]
        public async Task<IActionResult> Send([FromBody] HmsDocumentSendDto dto, CancellationToken ct)
        {
            var r = await SendDocumentAsync(_db, _link, _outbox, _files, _http, dto, Me, ct);
            return r.Error != null ? BadRequest(new { message = r.Error }) : Ok(new { ok = true, status = r.Status, via = r.Via });
        }

        public sealed record SendResult(string? Status, string? Via, string? Error);

        public static async Task<SendResult> SendDocumentAsync(IMarketingDbContext db, HmsLinkService link, WhatsAppOutbox outbox, IFileStore files,
            System.Net.Http.IHttpClientFactory http, HmsDocumentSendDto dto, string by, CancellationToken ct)
        {
            var patient = LeadInbox.NormalizePhone(dto.Phone);
            if (patient == null) return new SendResult(null, null, "A 10-digit mobile number is needed.");
            var to = LeadInbox.NormalizePhone(dto.To) ?? patient;
            if (to != patient && !dto.Checked) return new SendResult(null, null, "This isn't the patient's number in 1HMS. Tick that you checked it is the patient's or family's number.");
            var id = (dto.DocumentId ?? "").Trim();
            var (docs, err) = await link.DocumentsAsync(patient, ct);
            if (err != null) return new SendResult(null, null, err);
            var doc = docs.FirstOrDefault(d => d.Id == id);
            if (doc == null) return new SendResult(null, null, "This document isn't one of this patient's in 1HMS.");
            var lead = await db.Leads.AsNoTracking().Where(l => l.Phone == to).OrderByDescending(l => l.LastActivityAt).FirstOrDefaultAsync(ct);
            if (lead?.OptOut == true) return new SendResult(null, null, "This person asked not to be messaged.");
            var (bytes, mime, name, ferr) = await link.FileAsync(id, ct);
            if (bytes == null) return new SendResult(null, null, ferr);
            await using var stream = new MemoryStream(bytes);
            var key = await files.SaveAsync("wa-sent", $"{Guid.NewGuid():N}-{name}", stream, mime, ct);
            var label = HmsLinkService.KindLabel(doc.Kind);
            var chat = await db.WaConversations.AsNoTracking().Where(x => x.Phone == to).Select(x => new { x.LastInboundAt }).FirstOrDefaultAsync(ct);
            var open = chat?.LastInboundAt > DateTime.UtcNow.AddHours(-24);
            var who = string.IsNullOrWhiteSpace(dto.PatientName) ? lead?.Name : dto.PatientName!.Trim();
            if (open)
            {
                var caption = $"{label}" + (doc.DoctorName != null ? $", {doc.DoctorName}" : "") + (doc.Date != null ? $", {(doc.Date.Value + IstClock.Offset):d MMM yyyy}" : "");
                var msg = await outbox.SendMediaAsync(http, to, bytes, mime, name, caption, key, "hms", by, lead?.Id, ct);
                return msg.Status == "sent" ? new SendResult(msg.Status, "document", null) : new SendResult(null, null, msg.Error ?? "WhatsApp didn't accept the file.");
            }
            var (mediaId, uerr) = await MetaUpload.MediaAsync(http, outbox.Config, bytes, mime, name, ct);
            if (mediaId == null) return new SendResult(null, null, uerr);
            var template = doc.Kind == "prescription" ? "nx_prescription_share" : "nx_discharge_share";
            var preview = $"📄 {label} (template {template})";
            var t = await outbox.SendTemplateAsync(to, template, "hi", new[] { string.IsNullOrWhiteSpace(who) ? "Namaste" : who! },
                new WaHeader { Type = "document", MediaId = mediaId, FileName = name }, preview, "hms", by, lead?.Id, null, ct);
            return t.Status == "sent" ? new SendResult(t.Status, "template", null) : new SendResult(null, null, t.Error ?? "WhatsApp didn't accept the template.");
        }

        [HttpPost("admission-requests")]
        [PageAccess(Pages.Desk, Level = Pages.Edit)]
        public async Task<IActionResult> RequestAdmission([FromBody] HmsAdmissionDto dto, CancellationToken ct)
        {
            DateOnly? day = DateOnly.TryParseExact(dto.PlannedDate, "yyyy-MM-dd", out var d) ? d : null;
            var (req, err) = await _link.RequestAdmissionAsync(new HmsLinkService.AdmissionInput
            {
                LeadId = dto.LeadId, Phone = dto.Phone, Name = dto.Name, DoctorId = dto.DoctorId, PlannedDate = day, Reason = dto.Reason, Notes = dto.Notes,
            }, Me, await MyNameAsync(ct), ct);
            return req == null ? BadRequest(new { message = err }) : Ok(HmsLinkService.View(req));
        }

        // ───────────────────────────── Reports › Hospital data ─────────────────────────────

        /// <summary>OPD and IPD brought in from 1HMS, by month, area, doctor, problem and source, with lead → OPD → IPD.</summary>
        [HttpGet("report")]
        [PageAccess(Pages.HospitalData)]
        public async Task<IActionResult> Report([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct) =>
            Ok(await HospitalData.SummaryAsync(_db, HospitalData.Range(from, to), ct));
    }
}
