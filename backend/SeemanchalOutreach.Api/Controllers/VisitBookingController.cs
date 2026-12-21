using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class BookVisitDto
    {
        public string Phone { get; set; } = string.Empty;
        public Guid? LeadId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? Age { get; set; }
        public string? Sex { get; set; }
        /// <summary>yyyy-MM-dd</summary>
        public string Date { get; set; } = string.Empty;
        public string? Time { get; set; }
        public string? Place { get; set; }
        public string? Reason { get; set; }
        public bool? Confirm { get; set; }
        public string? Message { get; set; }
        public bool? AlertDoctor { get; set; }
        public List<string>? Points { get; set; }
        public bool Force { get; set; }
    }

    /// <summary>Books a patient's visit in one go: lead, booking, WhatsApp confirmation with the map pin, labels and the doctor's alert.</summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/visits")]
    [PageAccess(Pages.WhatsApp, Pages.Desk)]
    public class VisitBookingController : ControllerBase
    {
        private readonly VisitBookingService _svc;
        private readonly IMarketingDbContext _db;

        public VisitBookingController(VisitBookingService svc, IMarketingDbContext db) { _svc = svc; _db = db; }

        [HttpPost("book")]
        public async Task<IActionResult> Book([FromBody] BookVisitDto dto, CancellationToken ct)
        {
            if (!DateOnly.TryParseExact((dto.Date ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return BadRequest(new { message = "Give the date as yyyy-MM-dd." });
            var me = User.AgentIdOf();
            var myName = await _db.Agents.AsNoTracking().Where(a => a.AgentId == me).Select(a => a.Name).FirstOrDefaultAsync(ct);
            var r = await _svc.BookAsync(new VisitBookingService.Input
            {
                Phone = dto.Phone, LeadId = dto.LeadId, Name = dto.Name, Age = dto.Age, Sex = dto.Sex?.Trim().ToUpperInvariant() is "M" or "F" or "O" ? dto.Sex.Trim().ToUpperInvariant() : null,
                Date = day, Time = dto.Time, Place = string.IsNullOrWhiteSpace(dto.Place) ? "purnia" : dto.Place, Reason = dto.Reason,
                Confirm = dto.Confirm ?? true, Message = dto.Message, AlertDoctor = dto.AlertDoctor ?? true, Points = dto.Points, Force = dto.Force,
            }, me, myName, ct);
            var body = new
            {
                outcome = r.Outcome, message = r.Message, leadId = r.LeadId, bookedIn = r.BookedIn, date = r.Date?.ToString("yyyy-MM-dd"), time = r.Time,
                steps = r.Steps.Select(s => new { step = s.Name, status = s.Status, detail = s.Detail }),
            };
            return r.Outcome == "failed" && r.Steps.Count == 0 ? BadRequest(body) : Ok(body);
        }
    }
}
