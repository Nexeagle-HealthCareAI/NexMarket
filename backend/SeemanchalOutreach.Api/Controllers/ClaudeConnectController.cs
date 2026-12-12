using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class ClaudeRegisterDto
    {
        public List<string>? Redirect_uris { get; set; }
        public string? Client_name { get; set; }
    }

    public class ClaudeApproveDto
    {
        public string? Req { get; set; }
        public bool Allow { get; set; }
    }

    /// <summary>
    /// OAuth for the NexMarket connector in Claude: the discovery documents, client registration, the sign-in redirect
    /// and the token endpoint, which Claude calls itself; and the Allow page's calls, made by the signed-in person.
    /// </summary>
    [ApiController]
    public class ClaudeConnectController : ControllerBase
    {
        private readonly IConfiguration _config;
        private readonly IServiceScopeFactory _scopes;
        private readonly OrgDirectory _orgs;
        private readonly IMemoryCache _cache;

        public ClaudeConnectController(IConfiguration config, IServiceScopeFactory scopes, OrgDirectory orgs, IMemoryCache cache)
        {
            _config = config; _scopes = scopes; _orgs = orgs; _cache = cache;
        }

        /// <summary>This server's own address as Claude reaches it (https behind the proxy).</summary>
        public static string Base(HttpRequest req)
        {
            var host = req.Host.Value ?? "";
            var local = host.StartsWith("localhost") || host.StartsWith("127.0.0.1");
            return $"{(local ? req.Scheme : "https")}://{host}";
        }

        private string Frontend()
        {
            var allowed = (_config["Cors:AllowedOrigins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return (allowed.FirstOrDefault(a => a.StartsWith("https://")) ?? allowed.FirstOrDefault() ?? Base(Request)).TrimEnd('/');
        }

        // ── Discovery ────────────────────────────────────────────────────────────────

        [HttpGet("/.well-known/oauth-protected-resource")]
        [HttpGet("/.well-known/oauth-protected-resource/mcp")]
        [AllowAnonymous]
        public IActionResult ProtectedResource()
        {
            ClaudeConnector.Trace("discovery", true, "protected-resource " + Request.Path + " · " + Agent());
            var b = Base(Request);
            return Ok(new
            {
                resource = b + "/mcp",
                authorization_servers = new[] { b },
                scopes_supported = new[] { ClaudeConnector.Scope },
                bearer_methods_supported = new[] { "header" },
                resource_name = "NexMarket",
            });
        }

        [HttpGet("/.well-known/oauth-authorization-server")]
        [HttpGet("/.well-known/oauth-authorization-server/mcp")]
        [AllowAnonymous]
        public IActionResult AuthorizationServer()
        {
            ClaudeConnector.Trace("discovery", true, "authorization-server " + Request.Path + " · " + Agent());
            var b = Base(Request);
            return Ok(new
            {
                issuer = b,
                authorization_endpoint = b + "/oauth/authorize",
                token_endpoint = b + "/oauth/token",
                registration_endpoint = b + "/oauth/register",
                scopes_supported = new[] { ClaudeConnector.Scope },
                response_types_supported = new[] { "code" },
                grant_types_supported = new[] { "authorization_code", "refresh_token" },
                code_challenge_methods_supported = new[] { "S256" },
                token_endpoint_auth_methods_supported = new[] { "none" },
            });
        }

        // ── Registration ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Dynamic client registration. The client id is the signed list of addresses Claude may be sent back to, so
        /// nothing is stored; only Claude's own sites and this computer are accepted.
        /// </summary>
        [HttpPost("/oauth/register")]
        [AllowAnonymous]
        public IActionResult Register([FromBody] ClaudeRegisterDto dto)
        {
            var uris = (dto.Redirect_uris ?? new()).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().Take(10).ToList();
            ClaudeConnector.Trace("register", true, $"asked: {dto.Client_name} → {string.Join(", ", uris)} · {Agent()}");
            if (uris.Count == 0) return BadRequest(new { error = "invalid_redirect_uri", error_description = "Give at least one redirect_uri." });
            var bad = uris.FirstOrDefault(u => !ClaudeConnector.AllowedRedirect(u));
            if (bad != null) ClaudeConnector.Trace("register", false, "refused redirect " + bad);
            if (bad != null) return BadRequest(new { error = "invalid_redirect_uri", error_description = "NexMarket only connects to Claude (claude.ai, claude.com or this computer)." });
            var name = (dto.Client_name ?? "Claude").Trim();
            if (name.Length is 0 or > 80) name = "Claude";
            var id = ClaudeConnector.Sign(_config, "client", new ClaudeClient { N = name, R = uris });
            return StatusCode(StatusCodes.Status201Created, new
            {
                client_id = id,
                client_id_issued_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                client_name = name,
                redirect_uris = uris,
                grant_types = new[] { "authorization_code", "refresh_token" },
                response_types = new[] { "code" },
                token_endpoint_auth_method = "none",
            });
        }

        // ── Sign-in ──────────────────────────────────────────────────────────────────

        /// <summary>Claude sends the person here; they go on to NexMarket's Allow page, where they sign in if they need to.</summary>
        [HttpGet("/oauth/authorize")]
        [AllowAnonymous]
        public IActionResult Authorize(
            [FromQuery(Name = "response_type")] string? responseType, [FromQuery(Name = "client_id")] string? clientId,
            [FromQuery(Name = "redirect_uri")] string? redirectUri, [FromQuery(Name = "code_challenge")] string? challenge,
            [FromQuery(Name = "code_challenge_method")] string? method, [FromQuery] string? state)
        {
            var client = ClaudeConnector.Read<ClaudeClient>(_config, "client", clientId);
            ClaudeConnector.Trace("authorize", client != null, $"type={responseType} method={method} redirect={redirectUri} challenge={(challenge?.Length ?? 0)} chars, client {(client == null ? "NOT recognised" : client.N)} · {Agent()}");
            if (client == null) return Oops("This connection to NexMarket isn't recognised. Remove the connector in Claude and add it again.");
            var redirect = redirectUri ?? (client.R.Count == 1 ? client.R[0] : null);
            if (redirect == null || !client.R.Contains(redirect)) return Oops("Claude asked to be sent back to an address it didn't register.");
            // From here on, problems go back to Claude, which shows them to the person.
            IActionResult Back(string error, string text)
            {
                ClaudeConnector.Trace("authorize", false, error + ": " + text);
                return Redirect(Url(redirect, ("error", error), ("error_description", text), ("state", state)));
            }
            if (responseType != "code") return Back("unsupported_response_type", "NexMarket only supports response_type=code.");
            if (method != "S256" || string.IsNullOrWhiteSpace(challenge) || challenge.Length is < 43 or > 128)
                return Back("invalid_request", "NexMarket needs PKCE with S256.");
            var req = ClaudeConnector.Sign(_config, "request", new ClaudeAuthRequest
            {
                C = clientId!, N = client.N, R = redirect, S = state, Ch = challenge, X = ClaudeConnector.In(ClaudeConnector.RequestLife),
            });
            var to = $"{Frontend()}/connect/claude?req={Uri.EscapeDataString(req)}";
            ClaudeConnector.Trace("authorize", true, "sent the browser to " + to[..Math.Min(to.Length, 70)] + "…");
            return Redirect(to);
        }

        private static ContentResult Oops(string text) => new()
        {
            StatusCode = StatusCodes.Status400BadRequest, ContentType = "text/html; charset=utf-8",
            Content = $"<!doctype html><meta name=viewport content=\"width=device-width\"><title>NexMarket</title><body style=\"font-family:system-ui;max-width:32rem;margin:4rem auto;padding:0 1rem\"><h1>Can't connect</h1><p>{System.Net.WebUtility.HtmlEncode(text)}</p></body>",
        };

        private static string Url(string baseUrl, params (string Key, string? Value)[] q)
        {
            var parts = q.Where(p => p.Value != null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}");
            return baseUrl + (baseUrl.Contains('?') ? "&" : "?") + string.Join("&", parts);
        }

        /// <summary>For the Allow page: who is asking, and who the person is signed in as.</summary>
        [HttpGet("api/v1/connect/claude/request")]
        [Authorize]
        public async Task<IActionResult> Request_([FromQuery] string? req, [FromServices] IMarketingDbContext db, CancellationToken ct)
        {
            var r = ClaudeConnector.Read<ClaudeAuthRequest>(_config, "request", req);
            ClaudeConnector.Trace("allow-page", r != null && !ClaudeConnector.Expired(r.X), $"{User.AgentIdOf()} opened the Allow page, request {(r == null ? (string.IsNullOrEmpty(req) ? "MISSING" : "NOT valid") : ClaudeConnector.Expired(r.X) ? "expired" : "ok")}");
            if (r == null || ClaudeConnector.Expired(r.X)) return BadRequest(new { message = "This link has expired. Start again from Claude." });
            var me = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == User.AgentIdOf(), ct);
            if (me == null) return Unauthorized();
            var role = RoleChecks.CanonicalDashboardRole(me.Role);
            return Ok(new
            {
                client = r.N,
                returnsTo = new Uri(r.R).Host,
                name = me.Name,
                role = role ?? me.Role,
                org = OrgText.Name,
                canConnect = role != null && me.IsActive,
            });
        }

        /// <summary>Allow (or not): makes the Claude session and returns where to send the browser, with the one-time code.</summary>
        [HttpPost("api/v1/connect/claude/approve")]
        [Authorize]
        public async Task<IActionResult> Approve([FromBody] ClaudeApproveDto dto, [FromServices] IMarketingDbContext db, CancellationToken ct)
        {
            var r = ClaudeConnector.Read<ClaudeAuthRequest>(_config, "request", dto.Req);
            if (r == null || ClaudeConnector.Expired(r.X)) return BadRequest(new { message = "This link has expired. Start again from Claude." });
            ClaudeConnector.Trace("approve", r != null, $"{User.AgentIdOf()} pressed {(dto.Allow ? "Allow" : "Cancel")}");
            if (!dto.Allow) return Ok(new { redirect = Url(r.R, ("error", "access_denied"), ("error_description", "Not allowed in NexMarket."), ("state", r.S)) });

            var me = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == User.AgentIdOf(), ct);
            if (me == null || !me.IsActive) return Unauthorized();
            if (RoleChecks.CanonicalDashboardRole(me.Role) == null)
                return BadRequest(new { message = "Only people who use the CRM can connect Claude. Field agents use the phone app." });

            var session = new AgentRefreshToken
            {
                AgentId = me.AgentId,
                DeviceId = "claude-" + Guid.NewGuid().ToString("N")[..12],
                DeviceType = DeviceKinds.Claude,
                // No token until Claude swaps the code; until then the session can't be used, and it lapses unless swapped.
                TokenHash = "",
                ExpiresAt = DateTime.UtcNow.Add(ClaudeConnector.CodeLife),
                UserAgent = r.N.Length > 120 ? r.N[..120] : r.N,
                Ip = DeviceKinds.Ip(HttpContext),
                LastSeenAt = null,
            };
            db.AgentRefreshTokens.Add(session);
            db.AuditLogs.Add(AuthAudit.Event(HttpContext, me, "claude_connect", $"Allowed {r.N} to work in NexMarket", session.DeviceId, DeviceKinds.Claude));
            await db.SaveChangesAsync(ct);

            var code = ClaudeConnector.Sign(_config, "code", new ClaudeCode
            {
                O = OrgScope.Current?.Key ?? _orgs.Default.Key, Sid = session.Id, C = r.C, R = r.R, Ch = r.Ch, X = ClaudeConnector.In(ClaudeConnector.CodeLife),
            });
            return Ok(new { redirect = Url(r.R, ("code", code), ("state", r.S)) });
        }

        // ── Tokens ───────────────────────────────────────────────────────────────────

        [HttpPost("/oauth/token")]
        [AllowAnonymous]
        [Consumes("application/x-www-form-urlencoded")]
        public async Task<IActionResult> Token([FromForm(Name = "grant_type")] string? grant, [FromForm] string? code,
            [FromForm(Name = "redirect_uri")] string? redirectUri, [FromForm(Name = "code_verifier")] string? verifier,
            [FromForm(Name = "client_id")] string? clientId, [FromForm(Name = "refresh_token")] string? refresh, CancellationToken ct)
        {
            Response.Headers.CacheControl = "no-store";
            ClaudeConnector.Trace("token", true, $"grant={grant} code={(code == null ? "none" : "yes")} verifier={(verifier == null ? "none" : "yes")} redirect={redirectUri} · {Agent()}");
            if (grant == "authorization_code")
            {
                var c = ClaudeConnector.Read<ClaudeCode>(_config, "code", code);
                if (c == null || ClaudeConnector.Expired(c.X)) return Fail("invalid_grant", "The code is wrong or has expired.");
                if (clientId != null && clientId != c.C) return Fail("invalid_grant", "The code was made for another client.");
                if (redirectUri != null && redirectUri != c.R) return Fail("invalid_grant", "redirect_uri doesn't match.");
                if (!ClaudeConnector.PkceOk(verifier, c.Ch)) return Fail("invalid_grant", "code_verifier doesn't match.");
                return await InOrgAsync(c.O, async db =>
                {
                    var s = await db.AgentRefreshTokens.FirstOrDefaultAsync(t => t.Id == c.Sid && t.DeviceType == DeviceKinds.Claude, ct);
                    // A code works once: after the swap the session has a token.
                    if (s == null || s.RevokedAt != null || s.TokenHash != "" || s.ExpiresAt < DateTime.UtcNow) return Fail("invalid_grant", "The code was already used or has expired.");
                    return await IssueAsync(db, s, c.O, ct);
                });
            }
            if (grant == "refresh_token")
            {
                var split = ClaudeConnector.SplitRefresh(refresh);
                if (split == null) return Fail("invalid_grant", "Unknown refresh token.");
                var (org, secret) = split.Value;
                return await InOrgAsync(org, async db =>
                {
                    var hash = AuthTokens.Hash(secret);
                    var s = await db.AgentRefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.DeviceType == DeviceKinds.Claude, ct);
                    if (s == null || s.RevokedAt != null || s.ExpiresAt < DateTime.UtcNow) return Fail("invalid_grant", "This connection was ended in NexMarket. Connect again from Claude.");
                    return await IssueAsync(db, s, org, ct);
                });
            }
            return Fail("unsupported_grant_type", "Use authorization_code or refresh_token.");
        }

        private static ObjectResult Fail(string error, string text)
        {
            ClaudeConnector.Trace("token", false, error + ": " + text);
            return Fail0(error, text);
        }
        private static ObjectResult Fail0(string error, string text) => new(new { error, error_description = text }) { StatusCode = StatusCodes.Status400BadRequest };

        /// <summary>Nobody is signed in to the token endpoint, so the organisation comes from the code or the refresh token.</summary>
        private async Task<IActionResult> InOrgAsync(string orgKey, Func<IMarketingDbContext, Task<IActionResult>> work)
        {
            var org = _orgs.Find(orgKey);
            if (org == null) return Fail("invalid_grant", "This organisation is no longer active.");
            using var enter = OrgScope.Enter(org);
            using var scope = _scopes.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<IMarketingDbContext>());
        }

        /// <summary>A fresh access token and a new refresh token (the old one stops working).</summary>
        private async Task<IActionResult> IssueAsync(IMarketingDbContext db, AgentRefreshToken s, string org, CancellationToken ct)
        {
            var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == s.AgentId, ct);
            if (agent == null || !agent.IsActive || RoleChecks.CanonicalDashboardRole(agent.Role) == null)
            {
                SessionGuard.End(s, "This account can no longer connect Claude.", _cache);
                await db.SaveChangesAsync(ct);
                return Fail("invalid_grant", "This account can no longer use NexMarket.");
            }
            var secret = AuthTokens.Random();
            s.TokenHash = AuthTokens.Hash(secret);
            s.ExpiresAt = DateTime.UtcNow.AddDays(ClaudeConnector.RefreshDays);
            s.LastSeenAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            SessionGuard.Forget(_cache, s.Id);
            var hours = AuthTokens.ExpiryHours(_config);
            ClaudeConnector.Trace("token", true, $"issued tokens to {agent.AgentId}");
            return Ok(new
            {
                access_token = AuthTokens.Jwt(_config, agent, s),
                token_type = "Bearer",
                expires_in = (int)(hours * 3600) - 60,
                refresh_token = ClaudeConnector.RefreshToken(org, secret),
                scope = ClaudeConnector.Scope,
            });
        }

        private string Agent()
        {
            var ua = Request.Headers.UserAgent.ToString();
            return (ua.Length > 60 ? ua[..60] : ua) + " " + DeviceKinds.Ip(HttpContext);
        }

        /// <summary>Admins: the last steps of connecting Claude, to see where a connection stops.</summary>
        [HttpGet("api/v1/connect/claude/trace")]
        [Authorize(Roles = "Admin,admin")]
        public IActionResult TraceList() => Ok(ClaudeConnector.TraceList());

        // ── The person's own Claude connections ──────────────────────────────────────

        [HttpGet("api/v1/connect/claude/connections")]
        [Authorize]
        public async Task<IActionResult> Connections([FromServices] IMarketingDbContext db, CancellationToken ct)
        {
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;
            var list = await db.AgentRefreshTokens.AsNoTracking()
                .Where(t => t.AgentId == me && t.DeviceType == DeviceKinds.Claude && t.RevokedAt == null && t.ExpiresAt > now && t.TokenHash != "")
                .OrderByDescending(t => t.CreatedAt)
                .Select(t => new { id = t.Id, name = t.UserAgent, connectedAt = t.CreatedAt, lastUsedAt = t.LastSeenAt })
                .ToListAsync(ct);
            return Ok(list);
        }

        [HttpPost("api/v1/connect/claude/connections/{id:guid}/disconnect")]
        [Authorize]
        public async Task<IActionResult> Disconnect(Guid id, [FromServices] IMarketingDbContext db, CancellationToken ct)
        {
            var me = User.AgentIdOf();
            var s = await db.AgentRefreshTokens.FirstOrDefaultAsync(t => t.Id == id && t.AgentId == me && t.DeviceType == DeviceKinds.Claude, ct);
            if (s == null) return NotFound(new { message = "That connection isn't here any more." });
            if (s.RevokedAt == null)
            {
                SessionGuard.End(s, "Disconnected in NexMarket.", _cache);
                var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == me, ct);
                if (agent != null) db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "claude_disconnect", $"Disconnected {s.UserAgent ?? "Claude"}", s.DeviceId, DeviceKinds.Claude));
                await db.SaveChangesAsync(ct);
            }
            return Ok(new { disconnected = true });
        }
    }
}
