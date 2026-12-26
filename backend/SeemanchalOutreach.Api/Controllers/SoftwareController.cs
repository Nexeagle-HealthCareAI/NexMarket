using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    public class MocDocKeysDto { public string? EntityKey { get; set; } public string? AccessKeyId { get; set; } public string? AccessKey { get; set; } public string? Location { get; set; } }
    public class ArrivalsDto { public string? Source { get; set; } public List<ArrivalRowDto>? Rows { get; set; } }
    public class ArrivalRowDto { public string? Phone { get; set; } public string? Name { get; set; } public string? Date { get; set; } public bool Came { get; set; } }
    public class SyncDto { public DateOnly? Date { get; set; } }

    /// <summary>
    /// Settings › Hospital software: which system the front desk uses, MocDoc's keys (an admin pastes them; the access key
    /// is kept encrypted and never shown again), and bringing in who came, from MocDoc or from an Insta export.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/software")]
    public class SoftwareController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly MocDocClient _mocdoc;

        public SoftwareController(IMarketingDbContext db, IAppSettings settings, MocDocClient mocdoc) { _db = db; _settings = settings; _mocdoc = mocdoc; }

        private static string? Tail(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Length <= 4 ? "••••" : "••••" + s[^4..];

        [HttpGet]
        public IActionResult Get()
        {
            var m = MocDocConfig.Load(_settings);
            return Ok(new
            {
                choice = _settings.Get(Setup.SoftwareKey) ?? (HmsConfig.Load(_settings).Ready ? "1hms" : null),
                onehms = HmsConfig.Load(_settings).Ready,
                mocdoc = new { ready = m.Ready, entityKey = m.EntityKey, accessKeyId = Tail(m.AccessKeyId), accessKeySaved = !string.IsNullOrWhiteSpace(m.AccessKey), location = m.Location, lastSync = _settings.Get("mocdoc.lastSync") },
                canEdit = User.IsAdmin(),
            });
        }

        /// <summary>Saves MocDoc's keys (blank fields keep what was saved) and checks them by reading the doctors.</summary>
        [HttpPut("mocdoc")]
        public async Task<IActionResult> SaveMocDoc([FromBody] MocDocKeysDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change MocDoc's keys." });
            var values = new Dictionary<string, string?>();
            void Put(string key, string? v, int max) { var t = (v ?? "").Trim(); if (t.Length > 0) values[MocDocConfig.Prefix + key] = t.Length > max ? t[..max] : t; }
            Put("entityKey", dto.EntityKey, 120); Put("accessKeyId", dto.AccessKeyId, 200); Put("accessKey", dto.AccessKey, 400);
            values[MocDocConfig.Prefix + "location"] = string.IsNullOrWhiteSpace(dto.Location) ? null : dto.Location.Trim();
            values[Setup.SoftwareKey] = "mocdoc";
            await _settings.SetAsync(values, MocDocConfig.SecretKeys, User.AgentIdOf(), ct);
            return await CheckMocDoc(ct);
        }

        [HttpPost("mocdoc/check")]
        public async Task<IActionResult> CheckMocDoc(CancellationToken ct)
        {
            var (doctors, err) = await _mocdoc.DoctorsAsync(MocDocConfig.Load(_settings), ct);
            if (err != null) return BadRequest(new { message = err });
            return Ok(new { ok = true, doctors = doctors.Select(d => new { key = d.Key, name = d.Name }) });
        }

        /// <summary>Reads a day's MocDoc appointments and marks the ones who came (also run each evening).</summary>
        [HttpPost("mocdoc/sync")]
        [PageAccess(Pages.Desk, Level = Pages.Edit)]
        public async Task<IActionResult> SyncMocDoc([FromBody] SyncDto? dto, CancellationToken ct)
        {
            var day = dto?.Date ?? DateOnly.FromDateTime(IstClock.NowIst);
            var (rows, err) = await _mocdoc.BookedAsync(MocDocConfig.Load(_settings), day, ct);
            if (err != null) return BadRequest(new { message = err });
            var r = await Arrivals.ApplyAsync(_db, rows, "MocDoc", User.AgentIdOf(), ct);
            await _settings.SetAsync(new Dictionary<string, string?> { ["mocdoc.lastSync"] = DateTime.UtcNow.ToString("O") }, Array.Empty<string>(), User.AgentIdOf(), ct);
            return Ok(r);
        }

        /// <summary>Rows read from an Insta (or any) export: phone, name, day and whether they came.</summary>
        [HttpPost("arrivals")]
        [PageAccess(Pages.Desk, Level = Pages.Edit)]
        public async Task<IActionResult> Import([FromBody] ArrivalsDto dto, CancellationToken ct)
        {
            var rows = (dto.Rows ?? new()).Select(r => new Arrivals.Row(r.Phone, r.Name, r.Date, r.Came)).ToList();
            if (rows.Count == 0) return BadRequest(new { message = "The file had no rows." });
            if (rows.Count > 5000) return BadRequest(new { message = "Up to 5,000 rows at a time." });
            var source = (dto.Source ?? "Insta").Trim();
            return Ok(await Arrivals.ApplyAsync(_db, rows, source.Length > 30 ? source[..30] : source, User.AgentIdOf(), ct));
        }
    }
}
