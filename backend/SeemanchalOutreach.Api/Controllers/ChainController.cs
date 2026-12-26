using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class ChainSwitchDto { public string? To { get; set; } public string? DeviceId { get; set; } }
    public class ChainGrantDto { public Guid? PersonId { get; set; } public string? AgentId { get; set; } public string? To { get; set; } public string? Role { get; set; } }
    public class ChainRevokeDto { public Guid PersonId { get; set; } public string? From { get; set; } }

    /// <summary>
    /// A chain of centres: the centre switcher, adding a centre, the all-centres board, who works where, and patients sent
    /// between centres. Everyone signed in to the dashboard sees their own centres; only chain admins add centres, give
    /// people centres and see the whole chain.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/chain")]
    public class ChainController : ControllerBase
    {
        private readonly ChainService _chains;
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _config;
        private readonly IMarketingDbContext _db;

        public ChainController(ChainService chains, IServiceScopeFactory scopes, IConfiguration config, IMarketingDbContext db)
        {
            _chains = chains; _scopes = scopes; _config = config; _db = db;
        }

        private string Me => User.AgentIdOf();

        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;

        /// <summary>My centres for the switcher. No chain yet: an admin is offered "New centre".</summary>
        [HttpGet("me")]
        public async Task<IActionResult> Mine(CancellationToken ct)
        {
            var mine = await _chains.MineAsync(Me, ct);
            return Ok(new
            {
                chain = mine == null ? null : new { id = mine.ChainId, name = mine.ChainName },
                chainAdmin = mine?.ChainAdmin ?? false,
                canAddCentre = User.IsAdmin() && (mine == null || mine.ChainAdmin),
                current = _chains.CurrentKey,
                centres = (mine?.Centres ?? new()).Select(c => new { key = c.Key, name = c.Name, kinds = c.Kinds, town = c.Town, status = c.Status, headOffice = c.HeadOffice, current = c.Current }),
                kinds = Signup.Kinds.Select(k => new { key = k.Key, label = k.Label }),
                copyParts = ChainService.CopyParts.Select(p => new { key = p.Key, label = p.Label }),
            });
        }

        /// <summary>
        /// Opens another centre of the chain: a new sign-in there, for the same person, without a password. The browser's
        /// cookies (or the app's tokens) now belong to that centre.
        /// </summary>
        [HttpPost("switch")]
        public async Task<IActionResult> Switch([FromBody] ChainSwitchDto dto, CancellationToken ct)
        {
            var to = (dto.To ?? "").Trim().ToLowerInvariant();
            var (org, agentId, problem) = await _chains.SwitchTargetAsync(Me, to, ct);
            if (problem != null || org == null || agentId == null) return BadRequest(new { message = problem ?? "That centre can't be opened." });
            var fromName = (await _chains.MineAsync(Me, ct))?.Centres.FirstOrDefault(c => c.Current)?.Name;

            using var enter = OrgScope.Enter(org);
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
            var agent = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
            if (agent == null || !agent.IsActive) return BadRequest(new { message = "Your account in that centre is switched off. Ask a chain admin." });
            if (!RoleChecks.IsDashboardRole(agent.Role)) return BadRequest(new { message = "Your role in that centre doesn't open the dashboard." });

            var deviceId = string.IsNullOrWhiteSpace(dto.DeviceId) ? Guid.NewGuid().ToString() : dto.DeviceId!.Trim();
            if (deviceId.Length > 100) deviceId = deviceId[..100];
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            var session = await db.AgentRefreshTokens.FirstOrDefaultAsync(t => t.AgentId == agentId && t.DeviceId == deviceId, ct);
            if (session == null) { session = new AgentRefreshToken { AgentId = agentId, DeviceId = deviceId }; db.AgentRefreshTokens.Add(session); }
            session.TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
            session.ExpiresAt = DateTime.UtcNow.AddDays(30);
            session.RevokedAt = null; session.RevokedReason = null; session.LastSeenAt = DateTime.UtcNow;
            session.Ip = DeviceKinds.Ip(HttpContext);
            session.DeviceType = DeviceKinds.Detect(Request);
            var ua = Request.Headers.UserAgent.ToString();
            session.UserAgent = ua.Length > 300 ? ua[..300] : ua;
            db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "sign_in", $"Opened this centre from {fromName ?? "another centre"} (chain switch)", deviceId, session.DeviceType));
            await db.SaveChangesAsync(ct);

            var jwt = AuthTokens.Jwt(_config, agent, session);
            var mobile = string.Equals(Request.Headers["X-Client"].ToString(), "mobile", StringComparison.OrdinalIgnoreCase);
            double.TryParse(_config["Jwt:ExpiryHours"], out var hours);
            if (hours <= 0) hours = 12;
            Response.Cookies.Append(AuthCookies.AccessToken, jwt, new CookieOptions { HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/", Expires = DateTimeOffset.UtcNow.AddHours(hours) });
            Response.Cookies.Append(OrgDirectory.Cookie, org.Key, new CookieOptions { HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/", Expires = DateTimeOffset.UtcNow.AddDays(400) });
            Response.Cookies.Append(AuthCookies.RefreshToken, token, new CookieOptions { HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/v1/auth", Expires = DateTimeOffset.UtcNow.AddDays(30) });
            return Ok(new
            {
                org = org.Key, orgName = org.Name, agentId = agent.AgentId, name = agent.Name, role = agent.Role, deviceId,
                accessToken = mobile ? jwt : null, refreshToken = mobile ? token : null,
            });
        }

        /// <summary>Adds a centre to the chain (a chain starts the first time an admin adds one).</summary>
        [HttpPost("centres")]
        public async Task<IActionResult> Create([FromBody] ChainService.NewCentre dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can add a centre." });
            var mine = await _chains.MineAsync(Me, ct);
            if (mine != null && !mine.ChainAdmin) return StatusCode(403, new { message = "Only a chain admin can add a centre." });
            var (key, bad, problem) = await _chains.CreateAsync(dto ?? new(), Me, ct);
            if (bad != null && bad.Count > 0) return BadRequest(new { message = "Please check the form.", fields = bad });
            if (problem != null) return StatusCode(problem.StartsWith("Only") ? 403 : 500, new { message = problem });
            return Ok(new { key });
        }

        /// <summary>Is this sign-in name free for a new centre?</summary>
        [HttpGet("centres/check")]
        public async Task<IActionResult> Check([FromQuery] string? key, [FromQuery] string? name, CancellationToken ct)
        {
            var k = OrgNames.Key(string.IsNullOrWhiteSpace(key) ? Signup.Suggest(name) : key);
            if (k == null) return Ok(new { key = (string?)null, available = false, message = "3 to 30 of a–z, 0–9 and dashes, starting with a letter." });
            using var platform = OrgScope.Enter(null);
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
            var taken = Signup.Reserved.Contains(k) || await db.Organisations.AnyAsync(o => o.Key == k && o.Status != "failed", ct) || k == OrgScope.Current?.Key;
            return Ok(new { key = k, available = !taken, message = taken ? "This name is taken. Choose another." : "Free to use. Staff type it on the sign-in page." });
        }

        /// <summary>Every centre's figures side by side (Improve's scorecard), with patients sent between centres.</summary>
        [HttpGet("board")]
        public async Task<IActionResult> Board([FromQuery] int days = 7, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 90);
            var (mine, rows) = await _chains.BoardAsync(Me, days, ct);
            if (mine == null) return Ok(new { chain = (object?)null, rows });
            if (!mine.ChainAdmin) return StatusCode(403, new { message = "The all-centres board is for chain admins." });
            return Ok(new { chain = new { id = mine.ChainId, name = mine.ChainName }, days, rows });
        }

        [HttpGet("people")]
        public async Task<IActionResult> People(CancellationToken ct)
        {
            var mine = await _chains.MineAsync(Me, ct);
            if (mine == null) return Ok(new { people = Array.Empty<object>(), others = Array.Empty<object>(), centres = Array.Empty<object>(), chainAdmin = false });
            if (!mine.ChainAdmin) return StatusCode(403, new { message = "Only a chain admin sees who works where." });
            var people = await _chains.PeopleAsync(mine, ct);
            var others = await _chains.NotYetInChainAsync(mine, ct);
            return Ok(new
            {
                chainAdmin = true,
                people = people.Select(p => new { personId = p.PersonId, name = p.Name, centres = p.Centres.Select(c => new { key = c.Key, name = c.Name, agentId = c.AgentId, role = c.Role, active = c.Active, chainAdmin = c.ChainAdmin }) }),
                others = others.Select(o => new { agentId = o.AgentId, name = o.Name, role = o.Role }),
                centres = mine.Centres.Where(c => c.Status == "active").Select(c => new { key = c.Key, name = c.Name }),
                roles = new[] { RoleChecks.Admin, RoleChecks.MarketingManager, RoleChecks.HospitalRep, RoleChecks.DigitalMarketing },
            });
        }

        [HttpPost("people/grant")]
        public async Task<IActionResult> Grant([FromBody] ChainGrantDto dto, CancellationToken ct)
        {
            var mine = await _chains.MineAsync(Me, ct);
            if (mine == null) return BadRequest(new { message = "This centre isn't part of a chain yet. Add a centre first." });
            var err = await _chains.GrantAsync(mine, dto.PersonId, dto.AgentId, (dto.To ?? "").Trim().ToLowerInvariant(), dto.Role ?? "", Me, ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }

        [HttpPost("people/revoke")]
        public async Task<IActionResult> Revoke([FromBody] ChainRevokeDto dto, CancellationToken ct)
        {
            var mine = await _chains.MineAsync(Me, ct);
            if (mine == null) return BadRequest(new { message = "This centre isn't part of a chain." });
            var err = await _chains.RevokeAsync(mine, dto.PersonId, (dto.From ?? "").Trim().ToLowerInvariant(), Me, ct);
            return err == null ? Ok(new { ok = true }) : BadRequest(new { message = err });
        }

        /// <summary>Sends a lead to another centre of the chain; the other centre gets a new lead.</summary>
        [HttpPost("leads/{id:guid}/send")]
        [PageAccess(Pages.Desk, Pages.WhatsApp)]
        public async Task<IActionResult> Send(Guid id, [FromBody] ChainService.SendLead dto, CancellationToken ct)
        {
            var mine = await _chains.MineAsync(Me, ct);
            if (mine == null) return BadRequest(new { message = "This centre isn't part of a chain." });
            var (toLead, problem) = await _chains.SendAsync(mine, id, dto ?? new(), Me, await MyNameAsync(ct), ct);
            return problem == null ? Ok(new { toLeadId = toLead }) : BadRequest(new { message = problem });
        }

        /// <summary>Patients sent to or from this centre (a chain admin: the whole chain), or for one lead.</summary>
        [HttpGet("transfers")]
        public async Task<IActionResult> Transfers([FromQuery] Guid? leadId, [FromQuery] int days = 90, CancellationToken ct = default)
        {
            var mine = await _chains.MineAsync(Me, ct);
            if (mine == null) return Ok(new { items = Array.Empty<object>() });
            var rows = await _chains.TransfersAsync(mine, leadId, days, ct);
            return Ok(new
            {
                items = rows.Select(r => new
                {
                    id = r.Id, from = r.FromKey, fromName = r.FromName, to = r.ToKey, toName = r.ToName, name = r.Name, note = r.Note, at = r.At,
                    status = r.Status, fromLeadId = r.FromLeadId, toLeadId = r.ToLeadId, outgoing = r.FromKey == _chains.CurrentKey,
                }),
            });
        }
    }
}
