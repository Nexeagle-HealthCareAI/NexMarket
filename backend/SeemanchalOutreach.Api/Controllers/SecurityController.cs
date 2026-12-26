using System;
using System.Collections.Generic;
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
    public class MfaCodeDto { public string? Code { get; set; } }
    public class MfaPolicyDto { public string? Policy { get; set; } }

    /// <summary>
    /// Settings › Security: each person sets up their own sign-in code (authenticator app plus backup codes); admins
    /// choose who must use one, see who has, and reset it for someone who lost their phone. Every change is in the
    /// activity log.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/security")]
    public class SecurityController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;
        private readonly Mfa _mfa;

        public SecurityController(IMarketingDbContext db, IAppSettings settings, Mfa mfa) { _db = db; _settings = settings; _mfa = mfa; }

        private string Me => User.AgentIdOf();

        private void Log(string action, string summary, string? entityId = null) =>
            _db.AuditLogs.Add(new SeemanchalOutreach.Domain.Entities.AuditLog { ActorId = Me, Source = "crm", Action = action, Entity = "SignInCode", EntityId = entityId ?? Me, Summary = summary });

        /// <summary>My sign-in code: on or off, backup codes left, whether I must have one, and the rule for everyone.</summary>
        [HttpGet("me")]
        public async Task<IActionResult> MyState(CancellationToken ct)
        {
            var a = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == Me, ct);
            if (a == null) return NotFound();
            var policy = Mfa.Policy(_settings);
            return Ok(new
            {
                on = a.MfaEnabledAt != null,
                since = a.MfaEnabledAt,
                backupLeft = string.IsNullOrEmpty(a.MfaBackupHashes) ? 0 : a.MfaBackupHashes.Split(',').Length,
                required = Mfa.Required(policy, a.Role),
                policy,
                isAdmin = User.IsAdmin(),
            });
        }

        /// <summary>Starts setting up: a new app key, shown once on this person's own screen as a QR code and as text.</summary>
        [HttpPost("mfa/start")]
        public async Task<IActionResult> Start(CancellationToken ct)
        {
            var a = await _db.Agents.FirstOrDefaultAsync(x => x.AgentId == Me, ct);
            if (a == null) return NotFound();
            if (a.MfaEnabledAt != null) return BadRequest(new { message = "Your sign-in code is already on. Turn it off first to move it to a new phone." });
            var secret = Mfa.NewSecret();
            a.MfaSecret = _mfa.Encrypt(secret);
            a.MfaBackupHashes = null;
            await _db.SaveChangesAsync(ct);
            var key = Mfa.Base32(secret);
            var issuer = "NexMarket " + OrgText.Name;
            return Ok(new { key, uri = Mfa.Uri(key, a.Email ?? a.AgentId, issuer.Length > 40 ? issuer[..40] : issuer) });
        }

        /// <summary>Checks the first code and turns the sign-in code on; answers the eight backup codes, shown only now.</summary>
        [HttpPost("mfa/confirm")]
        public async Task<IActionResult> Confirm([FromBody] MfaCodeDto dto, CancellationToken ct)
        {
            var a = await _db.Agents.FirstOrDefaultAsync(x => x.AgentId == Me, ct);
            if (a == null) return NotFound();
            if (a.MfaEnabledAt != null) return BadRequest(new { message = "Your sign-in code is already on." });
            var secret = _mfa.Decrypt(a.MfaSecret);
            if (secret == null) return BadRequest(new { message = "Start again: scan the new picture first." });
            if (!Mfa.Check(secret, dto.Code, DateTime.UtcNow)) return BadRequest(new { message = "That code didn't match. Type the newest code the app shows; check your phone's clock is set automatically." });
            var codes = Mfa.NewBackupCodes();
            a.MfaBackupHashes = string.Join(",", codes.Select(c => _mfa.HashBackup(a.AgentId, c)));
            a.MfaEnabledAt = DateTime.UtcNow;
            Log("update", "Sign-in code turned on");
            await _db.SaveChangesAsync(ct);
            return Ok(new { on = true, backupCodes = codes });
        }

        /// <summary>New backup codes (the old ones stop working), after a current code from the app.</summary>
        [HttpPost("mfa/backup")]
        public async Task<IActionResult> NewBackup([FromBody] MfaCodeDto dto, CancellationToken ct)
        {
            var a = await _db.Agents.FirstOrDefaultAsync(x => x.AgentId == Me, ct);
            if (a?.MfaEnabledAt == null) return BadRequest(new { message = "Turn the sign-in code on first." });
            var secret = _mfa.Decrypt(a.MfaSecret);
            if (secret == null || !Mfa.Check(secret, dto.Code, DateTime.UtcNow)) return BadRequest(new { message = "That code didn't match." });
            var codes = Mfa.NewBackupCodes();
            a.MfaBackupHashes = string.Join(",", codes.Select(c => _mfa.HashBackup(a.AgentId, c)));
            Log("update", "New backup codes made");
            await _db.SaveChangesAsync(ct);
            return Ok(new { backupCodes = codes });
        }

        /// <summary>Turns my sign-in code off (not allowed when the rule says I must have one).</summary>
        [HttpPost("mfa/off")]
        public async Task<IActionResult> Off([FromBody] MfaCodeDto dto, CancellationToken ct)
        {
            var a = await _db.Agents.FirstOrDefaultAsync(x => x.AgentId == Me, ct);
            if (a?.MfaEnabledAt == null) return BadRequest(new { message = "Your sign-in code is already off." });
            if (Mfa.Required(Mfa.Policy(_settings), a.Role)) return BadRequest(new { message = "Your role must use a sign-in code. To move it to a new phone, ask an admin to reset it, then set it up again." });
            var secret = _mfa.Decrypt(a.MfaSecret);
            if (secret == null || !Mfa.Check(secret, dto.Code, DateTime.UtcNow)) return BadRequest(new { message = "That code didn't match." });
            a.MfaSecret = null; a.MfaEnabledAt = null; a.MfaBackupHashes = null;
            Log("update", "Sign-in code turned off");
            await _db.SaveChangesAsync(ct);
            return Ok(new { on = false });
        }

        /// <summary>Admins: who must use a sign-in code, and who has one.</summary>
        [HttpGet("people")]
        public async Task<IActionResult> People(CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can see this." });
            var policy = Mfa.Policy(_settings);
            var people = await _db.Agents.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.Name)
                .Select(a => new { a.AgentId, a.Name, a.Role, a.MfaEnabledAt }).ToListAsync(ct);
            return Ok(new
            {
                policy,
                total = people.Count,
                on = people.Count(p => p.MfaEnabledAt != null),
                people = people.Select(p => new { agentId = p.AgentId, name = p.Name, role = p.Role, on = p.MfaEnabledAt != null, required = Mfa.Required(policy, p.Role) }),
            });
        }

        /// <summary>Admins: who must use a sign-in code (admins always; managers too; or everyone on the web).</summary>
        [HttpPut("policy")]
        public async Task<IActionResult> SetPolicy([FromBody] MfaPolicyDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can change this." });
            var p = (dto.Policy ?? "").Trim().ToLowerInvariant();
            if (!Mfa.Policies.Contains(p)) return BadRequest(new { message = "Pick admins, managers or everyone." });
            await _settings.SetAsync(new Dictionary<string, string?> { [Mfa.PolicyKey] = p }, Array.Empty<string>(), Me, ct);
            Log("update", $"Sign-in code required for: {p}", "policy");
            await _db.SaveChangesAsync(ct);
            return await People(ct);
        }

        /// <summary>Admins: clears someone's sign-in code (a lost phone). They set it up again at their next sign-in.</summary>
        [HttpPost("people/{agentId}/reset")]
        public async Task<IActionResult> Reset(string agentId, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can reset a sign-in code." });
            var a = await _db.Agents.FirstOrDefaultAsync(x => x.AgentId == agentId, ct);
            if (a == null) return NotFound(new { message = "That person was not found." });
            a.MfaSecret = null; a.MfaEnabledAt = null; a.MfaBackupHashes = null;
            Log("update", $"Sign-in code reset for {a.Name}", a.AgentId);
            await _db.SaveChangesAsync(ct);
            return Ok(new { agentId = a.AgentId, on = false });
        }
    }
}
