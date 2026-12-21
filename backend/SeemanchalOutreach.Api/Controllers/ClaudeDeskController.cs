using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// Settings and log for Claude on the WhatsApp desk (WhatsApp → Automation → Claude replies). Anyone on the WhatsApp
    /// page sees it; only an admin changes it or saves the API key. The key is never sent back, only whether it is set.
    /// </summary>
    [ApiController]
    [Route("api/v1/whatsapp/claude-desk")]
    [Authorize]
    [PageAccess(Pages.WhatsApp)]
    public class ClaudeDeskController : ControllerBase
    {
        private readonly IAppSettings _settings;
        private readonly ClaudeDesk _desk;
        private readonly IMarketingDbContext _db;

        public ClaudeDeskController(IAppSettings settings, ClaudeDesk desk, IMarketingDbContext db) { _settings = settings; _desk = desk; _db = db; }

        public class DeskDto
        {
            public string Mode { get; set; } = "off";
            public string? Model { get; set; }
            public string? Rules { get; set; }
            public int DailyCap { get; set; } = 300;
            public int PerChatCap { get; set; } = 8;
            public int WaitSeconds { get; set; } = 45;
            public int StaffQuietMinutes { get; set; } = 20;
            public List<ClaudeDeskSettings.DeskDoc> Docs { get; set; } = new();
            /// <summary>A new API key; empty keeps the saved one.</summary>
            public string? ApiKey { get; set; }
            public bool ClearKey { get; set; }
        }

        public class TryDto { public string Phone { get; set; } = ""; }

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            var s = _desk.Settings;
            var actAs = s.ActAs == null ? null : _db.Agents.Where(a => a.AgentId == s.ActAs).Select(a => a.Name).FirstOrDefault();
            List<WhatsAppHubController.WaDoc> docs;
            try { docs = JsonSerializer.Deserialize<List<WhatsAppHubController.WaDoc>>(_settings.Get("whatsapp.documents") ?? "[]") ?? new(); }
            catch (JsonException) { docs = new(); }
            return Ok(new
            {
                mode = s.Mode, model = s.Model, rules = s.Rules ?? "", defaultRules = ClaudeDeskRules.Default,
                dailyCap = s.DailyCap, perChatCap = s.PerChatCap, waitSeconds = s.WaitSeconds, staffQuietMinutes = s.StaffQuietMinutes,
                docs = s.Docs, documents = docs.Select(d => new { id = d.Id, name = d.Name, mime = d.Mime }),
                keySet = _desk.KeySet, keyUnreadable = _settings.Unreadable(ClaudeDeskSettings.ApiKeyKey),
                actAs = actAs, changedAt = s.ChangedAt, canEdit = User.IsAdmin(),
                repliesToday = await _desk.RepliesTodayAsync(ct),
                log = ClaudeDeskLog.Recent(50),
            });
        }

        [HttpPut]
        public async Task<IActionResult> Save([FromBody] DeskDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change Claude replies." });
            if (!ClaudeDeskSettings.Modes.Contains(dto.Mode)) return BadRequest(new { message = "Pick off, draft or on." });
            if (dto.DailyCap is < 1 or > 5000) return BadRequest(new { message = "Daily limit must be between 1 and 5,000." });
            if (dto.PerChatCap is < 1 or > 50) return BadRequest(new { message = "Per-chat limit must be between 1 and 50." });
            if (dto.WaitSeconds is < 10 or > 900) return BadRequest(new { message = "Wait must be between 10 seconds and 15 minutes." });
            if (dto.StaffQuietMinutes is < 0 or > 720) return BadRequest(new { message = "Staff quiet time must be between 0 and 720 minutes." });
            if ((dto.Rules ?? "").Length > 20000) return BadRequest(new { message = "The rules are too long (up to 20,000 characters)." });
            var model = (dto.Model ?? "").Trim();
            if (model.Length == 0) model = ClaudeDeskSettings.DefaultModel;
            if (model.Length > 80 || !model.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '.' or '_')) return BadRequest(new { message = "That model name doesn't look right." });
            var docs = dto.Docs.Where(d => !string.IsNullOrWhiteSpace(d.Id)).Select(d => new ClaudeDeskSettings.DeskDoc { Id = d.Id.Trim(), When = (d.When ?? "").Trim() }).Take(20).ToList();
            if (docs.Any(d => d.When.Length > 300)) return BadRequest(new { message = "Keep each 'when to send' under 300 characters." });

            var key = (dto.ApiKey ?? "").Trim();
            if (key.Length > 0 && (key.Length > 300 || key.Any(char.IsWhiteSpace))) return BadRequest(new { message = "That API key doesn't look right." });
            if (key.Length > 0 || dto.ClearKey)
                await _settings.SetAsync(new Dictionary<string, string?> { [ClaudeDeskSettings.ApiKeyKey] = dto.ClearKey ? null : key }, new[] { ClaudeDeskSettings.ApiKeyKey }, User.AgentIdOf(), ct);
            if (dto.Mode != "off" && !_desk.KeySet && key.Length == 0) return BadRequest(new { message = "Save the Claude API key first." });

            var current = _desk.Settings;
            var s = new ClaudeDeskSettings
            {
                Mode = dto.Mode, Model = model, Rules = string.IsNullOrWhiteSpace(dto.Rules) || dto.Rules.Trim() == ClaudeDeskRules.Default.Trim() ? null : dto.Rules,
                DailyCap = dto.DailyCap, PerChatCap = dto.PerChatCap, WaitSeconds = dto.WaitSeconds, StaffQuietMinutes = dto.StaffQuietMinutes,
                Docs = docs, ActAs = dto.Mode == "off" ? current.ActAs : User.AgentIdOf(), ChangedAt = DateTime.UtcNow,
            };
            await s.SaveAsync(_settings, User.AgentIdOf(), ct);
            return Ok(new { ok = true });
        }

        /// <summary>What Claude would do in one chat right now. Nothing is sent, booked or alerted.</summary>
        [HttpPost("try")]
        public async Task<IActionResult> Try([FromBody] TryDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can try Claude replies." });
            var phone = LeadInbox.NormalizePhone(dto.Phone) ?? dto.Phone;
            if (string.IsNullOrWhiteSpace(phone)) return BadRequest(new { message = "Pick a chat." });
            var run = await _desk.RunAsync(phone, true, true, ct);
            return Ok(run);
        }
    }
}
