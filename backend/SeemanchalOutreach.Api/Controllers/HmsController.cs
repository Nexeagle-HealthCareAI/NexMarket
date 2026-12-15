using System;
using System.Collections.Generic;
using System.Globalization;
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
    public class HmsSetupDto
    {
        public string? ApiUrl { get; set; }
        /// <summary>Only sent when changed; "" clears it.</summary>
        public string? ApiKey { get; set; }
        public string? DoctorId { get; set; }
        public string? DoctorName { get; set; }
        public string? HospitalName { get; set; }
    }

    public class HmsMoveDto
    {
        public string? Date { get; set; }
        public string? Time { get; set; }
    }

    public class HmsCancelDto
    {
        public string? Reason { get; set; }
    }

    /// <summary>OPD appointments booked in 1HMS from a lead (Leads → Book in 1HMS) and the 1HMS connection.</summary>
    [ApiController]
    [Route("api/v1/hms")]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    public class HmsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly HmsService _hms;

        public HmsController(IMarketingDbContext db, IAppSettings settings, HmsService hms)
        {
            _db = db; _settings = settings; _hms = hms;
        }

        private string Me => User.AgentIdOf();
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;

        private static DateOnly? Day(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        [HttpGet("setup")]
        public IActionResult Setup()
        {
            var c = _hms.Cfg;
            return Ok(new
            {
                ready = c.Ready, apiUrl = c.ApiUrl, hasKey = c.ApiKey != null, keyUnreadable = _settings.Unreadable(HmsConfig.Prefix + "apiKey"),
                doctorId = c.DoctorId, doctorName = c.DoctorName, hospitalName = c.HospitalName, isAdmin = User.IsAdmin(),
            });
        }

        [HttpPut("setup")]
        public async Task<IActionResult> SaveSetup([FromBody] HmsSetupDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change the 1HMS connection." });
            var url = (dto.ApiUrl ?? "").Trim().TrimEnd('/');
            if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https")) return BadRequest(new { message = "The 1HMS address must start with https://" });
            if (!string.IsNullOrWhiteSpace(dto.DoctorId) && !Guid.TryParse(dto.DoctorId.Trim(), out _)) return BadRequest(new { message = "Pick the doctor from the list." });
            var values = new Dictionary<string, string?>
            {
                [HmsConfig.Prefix + "apiUrl"] = url.Length == 0 || url == HmsConfig.DefaultUrl ? null : url,
                [HmsConfig.Prefix + "doctorId"] = dto.DoctorId?.Trim(),
                [HmsConfig.Prefix + "doctorName"] = dto.DoctorName?.Trim(),
                [HmsConfig.Prefix + "hospitalName"] = dto.HospitalName?.Trim(),
            };
            if (dto.ApiKey != null) values[HmsConfig.Prefix + "apiKey"] = dto.ApiKey.Trim();
            await _settings.SetAsync(values, HmsConfig.SecretKeys, Me, ct);
            return Setup();
        }

        /// <summary>Doctors listed in 1HMS (to pick the one to book for).</summary>
        [HttpGet("doctors")]
        public async Task<IActionResult> Doctors([FromQuery] string? q, [FromQuery] string? apiUrl, CancellationToken ct)
        {
            HmsConfig? cfg = null;
            if (!string.IsNullOrWhiteSpace(apiUrl) && User.IsAdmin())
            {
                cfg = _hms.Cfg;
                var url = apiUrl.Trim().TrimEnd('/');
                if (!(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https")) return BadRequest(new { message = "The 1HMS address must start with https://" });
                cfg.ApiUrl = url;
            }
            var (list, err) = await _hms.DoctorsAsync(q, ct, cfg);
            if (err != null) return StatusCode(502, new { message = err });
            return Ok(list);
        }

        [HttpGet("availability")]
        public async Task<IActionResult> Availability([FromQuery] string? date, [FromQuery] string? doctorId, CancellationToken ct)
        {
            var d = Day(date);
            if (d == null) return BadRequest(new { message = "Pick the day." });
            var doc = string.IsNullOrWhiteSpace(doctorId) ? _hms.Cfg.DoctorId : doctorId;
            if (doc == null) return BadRequest(new { message = "Pick the doctor in 1HMS setup first." });
            var (ok, why, shifts, err) = await _hms.AvailabilityAsync(doc, d.Value, ct);
            if (err != null) return StatusCode(502, new { message = err });
            return Ok(new { available = ok, reason = why, shifts });
        }

        [HttpPost("bookings")]
        public async Task<IActionResult> Book([FromBody] HmsService.BookInput dto, CancellationToken ct)
        {
            var r = await _hms.BookAsync(dto, Me, await MyNameAsync(ct), ct);
            if (r.NeedsConfirm) return Conflict(new { message = r.Error, needsConfirm = true });
            if (r.Booking == null) return BadRequest(new { message = r.Error });
            if (r.Error != null) return StatusCode(502, new { message = r.Error, booking = HmsService.View(r.Booking) });
            return Ok(HmsService.View(r.Booking));
        }

        /// <summary>Bookings for a lead, a phone, or a day range (upcoming by default).</summary>
        [HttpGet("bookings")]
        public async Task<IActionResult> Bookings([FromQuery] Guid? leadId, [FromQuery] string? phone, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] bool all = false, CancellationToken ct = default)
        {
            var q = _db.HmsBookings.AsNoTracking().AsQueryable();
            if (leadId != null) q = q.Where(b => b.LeadId == leadId);
            else if (!string.IsNullOrWhiteSpace(phone))
            {
                var p = LeadInbox.NormalizePhone(phone);
                if (p == null) return BadRequest(new { message = "Check the number." });
                q = q.Where(b => b.Phone == p);
            }
            else
            {
                var f = Day(from) ?? DateOnly.FromDateTime(IstClock.NowIst);
                var t = Day(to) ?? f.AddDays(30);
                q = q.Where(b => b.Date >= f && b.Date <= t);
            }
            if (!all) q = q.Where(b => b.Status != "failed");
            var rows = await q.OrderBy(b => b.Date).ThenBy(b => b.Time).Take(200).ToListAsync(ct);
            return Ok(rows.Select(HmsService.View));
        }

        [HttpPost("bookings/{id:guid}/cancel")]
        public async Task<IActionResult> Cancel(Guid id, [FromBody] HmsCancelDto dto, CancellationToken ct)
        {
            var b = await _db.HmsBookings.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (b == null) return NotFound(new { message = "Booking not found." });
            var err = await _hms.CancelAsync(b, dto.Reason?.Trim(), Me, ct);
            return err != null ? StatusCode(502, new { message = err }) : Ok(HmsService.View(b));
        }

        [HttpPost("bookings/{id:guid}/move")]
        public async Task<IActionResult> Move(Guid id, [FromBody] HmsMoveDto dto, CancellationToken ct)
        {
            var b = await _db.HmsBookings.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (b == null) return NotFound(new { message = "Booking not found." });
            var d = Day(dto.Date);
            if (d == null) return BadRequest(new { message = "Pick the new day." });
            var err = await _hms.RescheduleAsync(b, d.Value, dto.Time, Me, ct);
            return err != null ? StatusCode(502, new { message = err }) : Ok(HmsService.View(b));
        }

        [HttpPost("bookings/{id:guid}/refresh")]
        public async Task<IActionResult> Refresh(Guid id, CancellationToken ct)
        {
            var b = await _db.HmsBookings.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (b == null) return NotFound(new { message = "Booking not found." });
            var (_, err) = await _hms.RefreshAsync(b, ct);
            return err != null ? StatusCode(502, new { message = err }) : Ok(HmsService.View(b));
        }
    }
}
