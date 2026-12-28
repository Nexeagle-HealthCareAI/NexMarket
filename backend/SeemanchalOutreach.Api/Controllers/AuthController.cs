using System;
using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;
using SeemanchalOutreach.Api.Services;

namespace SeemanchalOutreach.Api.Controllers
{
    public class LoginRequestDto
    {
        [Required]
        public string UserId { get; set; } = string.Empty;   // FieldAgent.AgentId (e.g. "MKT-1001") or phone

        [Required]
        public string Password { get; set; } = string.Empty;

        public string? DeviceId { get; set; }                // client-generated, stable per install; echoed back

        /// <summary>The 6-digit sign-in code (or a backup code), on the second try when the first answered mfaRequired.</summary>
        public string? Code { get; set; }

        /// <summary>Don't ask for the code again on this browser for 30 days.</summary>
        public bool Remember { get; set; }
    }

    public class FindOrgDto
    {
        public string? UserId { get; set; }
        public string? Password { get; set; }
    }

    public class RefreshRequestDto
    {
        [Required]
        public string AgentId { get; set; } = string.Empty;

        [Required]
        public string DeviceId { get; set; } = string.Empty;

        // The refresh token itself is read from the httpOnly cookie, not the body
        // — it's never exposed to client JS, so the client has no way to send it
        // here even if it wanted to. AgentId/DeviceId are just identifiers (not
        // secrets), needed to look up which session to refresh.

        /// <summary>Only from the phone app (X-Client: mobile), which keeps it in the device keystore. Browsers leave it empty.</summary>
        public string? RefreshToken { get; set; }
    }

    public class ChangePasswordRequestDto
    {
        [Required]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required, MinLength(8)]
        public string NewPassword { get; set; } = string.Empty;
    }

    [ApiController]
    [Route("api/v1/[controller]")]
    [EnableRateLimiting("auth")]
    public class AuthController : ControllerBase
    {
        private const int RefreshTokenDays = 30;

        private readonly IMarketingDbContext _db;
        private readonly IConfiguration _config;
        private readonly IMemoryCache _cache;
        private readonly INotifier _notifier;

        public AuthController(IMarketingDbContext db, IConfiguration config, IMemoryCache cache, INotifier notifier)
        {
            _notifier = notifier;
            _db = db;
            _config = config;
            _cache = cache;
        }

        /// <summary>The NexEagle Field phone app sends "X-Client: mobile".</summary>
        private bool IsMobileClient =>
            string.Equals(Request.Headers["X-Client"].ToString(), "mobile", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Step one of sign-in without the organisation box: which organisations this mobile number, email or User ID
        /// and password open. Wrong or unknown gives the same answer, and five wrong tries lock it for a while.
        /// </summary>
        [HttpPost("find-org")]
        public async Task<IActionResult> FindOrg([FromBody] FindOrgDto request, [FromServices] SignInFinder finder, CancellationToken cancellationToken)
        {
            var typed = (request?.UserId ?? "").Trim();
            if (typed.Length == 0 || typed.Length > 120 || (request?.Password ?? "").Length is 0 or > 200)
                return Unauthorized(new { message = "Wrong mobile number, email or password." });

            // Counted apart from each organisation's own sign-in lock, in the server's shared memory.
            var lockKey = "find:" + LoginGuard.Key(typed);
            using (OrgScope.Enter(null))
            {
                if (_cache.TryGetValue<DateTime>(LoginGuard.LockPrefix + lockKey, out var lockedUntil) && lockedUntil > DateTime.UtcNow)
                    return StatusCode(StatusCodes.Status423Locked, new { message = LoginGuard.LockedMessage(lockedUntil), lockedUntil });
            }

            var found = await finder.FindAsync(typed, request!.Password, cancellationToken);
            using (OrgScope.Enter(null))
            {
                if (found.Count == 0)
                {
                    var (fails, until) = LoginGuard.Fail(_cache, lockKey);
                    if (until != null) return StatusCode(StatusCodes.Status423Locked, new { message = LoginGuard.LockedMessage(until.Value), lockedUntil = until });
                    var left = LoginGuard.MaxFails - fails;
                    return Unauthorized(new
                    {
                        message = left <= 2 ? $"Wrong mobile number, email or password. {left} more {(left == 1 ? "try" : "tries")} before sign-in is locked for a while." : "Wrong mobile number, email or password.",
                        attemptsLeft = left,
                    });
                }
                LoginGuard.Reset(_cache, lockKey);
            }
            return Ok(new { orgs = found.Select(o => new { key = o.Key, name = o.Name }) });
        }

        [HttpPost("login")]
        public async Task<ActionResult<object>> Login([FromBody] LoginRequestDto request, [FromServices] Mfa mfa, [FromServices] IAppSettings settings, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid) return ValidationProblem(ModelState);

            var typed = (request.UserId ?? "").Trim();
            if (typed.Length == 0 || typed.Length > 120 || (request.Password ?? "").Length > 200)
                return Unauthorized(new { message = "Wrong User ID or password." });

            // Too many wrong passwords for this User ID: locked for a while, whatever is typed now.
            var lockKey = LoginGuard.Key(typed);
            if (_cache.TryGetValue<DateTime>(LoginGuard.LockPrefix + lockKey, out var lockedUntil) && lockedUntil > DateTime.UtcNow)
                return StatusCode(StatusCodes.Status423Locked, new { message = LoginGuard.LockedMessage(lockedUntil), lockedUntil });

            // A mobile number may be typed with spaces or +91, and an email in capitals: match what is stored.
            var (_, phone10, emailLower) = SignInFinder.Ids(typed);
            var agent = await _db.Agents.FirstOrDefaultAsync(
                a => a.AgentId == typed || a.Phone == typed || (phone10 != null && a.Phone == phone10)
                     || (a.Email != null && (a.Email == typed || (emailLower != null && a.Email.ToLower() == emailLower))),
                cancellationToken);

            // Always check a hash, even for an unknown User ID, so the answer takes the same time either way.
            var ok = BCrypt.Net.BCrypt.Verify(request.Password, agent != null && !string.IsNullOrEmpty(agent.PasswordHash) ? agent.PasswordHash : LoginGuard.DummyHash);
            if (agent == null || string.IsNullOrEmpty(agent.PasswordHash) || !ok)
            {
                var (fails, until) = LoginGuard.Fail(_cache, lockKey);
                if (agent != null)
                {
                    _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, until != null ? "sign_in_locked" : "sign_in_failed",
                        until != null ? $"Locked until {until:HH:mm} UTC after {fails} wrong passwords" : $"Wrong password ({fails} of {LoginGuard.MaxFails})",
                        request.DeviceId, DeviceKinds.Detect(Request)));
                    await _db.SaveChangesAsync(cancellationToken);
                    if (until != null)
                    {
                        // Tell the person and the admins: it may be someone trying to get in.
                        var admins = await _db.Agents.AsNoTracking().Where(a => a.IsActive && a.Role == RoleChecks.Admin && a.AgentId != agent.AgentId).Select(a => a.AgentId).ToListAsync(cancellationToken);
                        _notifier.Notify(new NotifyJob
                        {
                            To = admins.Append(agent.AgentId).ToList(), Kind = "note",
                            Title = $"Sign-in locked: {agent.Name}",
                            Body = $"{fails} wrong passwords in a row from {DeviceKinds.Ip(HttpContext) ?? "an unknown address"}. Locked for {Math.Max(1, (int)Math.Round((until.Value - DateTime.UtcNow).TotalMinutes))} minutes. If this wasn't them, reset the password in Users & roles.",
                        });
                    }
                }
                if (until != null) return StatusCode(StatusCodes.Status423Locked, new { message = LoginGuard.LockedMessage(until.Value), lockedUntil = until });
                var left = LoginGuard.MaxFails - fails;
                return Unauthorized(new { message = left <= 2 ? $"Wrong User ID or password. {left} more {(left == 1 ? "try" : "tries")} before sign-in is locked for a while." : "Wrong User ID or password.", attemptsLeft = left });
            }

            if (!agent.IsActive)
            {
                return Unauthorized(new { message = "This account has been switched off. Ask your admin." });
            }
            // The second step: a code from the authenticator app, unless this browser was trusted for 30 days.
            if (agent.MfaEnabledAt != null && agent.MfaSecret != null)
            {
                var trustName = Mfa.TrustCookie + "_" + new string(agent.AgentId.Where(char.IsLetterOrDigit).ToArray());
                var trusted = !IsMobileClient && mfa.Trusted(Request.Cookies.TryGetValue(trustName, out var tv) ? tv : null, agent.AgentId, agent.MfaSecret, DateTime.UtcNow);
                if (!trusted)
                {
                    if (string.IsNullOrWhiteSpace(request.Code)) return Ok(new { mfaRequired = true });
                    var secret = mfa.Decrypt(agent.MfaSecret);
                    var codeOk = secret != null && Mfa.Check(secret, request.Code, DateTime.UtcNow);
                    var usedBackup = false;
                    if (!codeOk && mfa.UseBackup(agent.AgentId, agent.MfaBackupHashes, request.Code) is string left)
                    {
                        agent.MfaBackupHashes = left; codeOk = true; usedBackup = true;
                    }
                    if (!codeOk)
                    {
                        var (codeFails, codeUntil) = LoginGuard.Fail(_cache, lockKey);
                        _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "sign_in_failed", $"Wrong sign-in code ({codeFails} of {LoginGuard.MaxFails})", request.DeviceId, DeviceKinds.Detect(Request)));
                        await _db.SaveChangesAsync(cancellationToken);
                        if (codeUntil != null) return StatusCode(StatusCodes.Status423Locked, new { message = LoginGuard.LockedMessage(codeUntil.Value), lockedUntil = codeUntil });
                        return Unauthorized(new { message = "That code didn't work. Type the newest code from the app; if it still fails, check that your phone's clock is set automatically.", mfaRequired = true });
                    }
                    if (usedBackup)
                        _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "sign_in_backup_code", "Signed in with a backup code", request.DeviceId, DeviceKinds.Detect(Request)));
                    if (request.Remember && !IsMobileClient)
                    {
                        var until = DateTime.UtcNow.AddDays(Mfa.TrustDays);
                        Response.Cookies.Append(trustName, mfa.TrustToken(agent.AgentId, agent.MfaSecret, until),
                            new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Expires = until, IsEssential = true });
                    }
                }
            }
            var mfaSetupRequired = agent.MfaEnabledAt == null && !IsMobileClient && Mfa.Required(Mfa.Policy(settings), agent.Role);

            LoginGuard.Reset(_cache, lockKey);

            string deviceId = string.IsNullOrWhiteSpace(request.DeviceId)
                ? Guid.NewGuid().ToString()
                : request.DeviceId;

            // One sign-in per kind of device: a new sign-in on a phone ends the earlier phone session
            // (same for tablet, and for laptop/desktop). The other kinds stay signed in.
            string deviceType = DeviceKinds.Detect(Request);
            var replaced = await _db.AgentRefreshTokens
                .Where(t => t.AgentId == agent.AgentId && t.DeviceId != deviceId && t.RevokedAt == null && t.ExpiresAt > DateTime.UtcNow)
                .Where(t => t.DeviceType == deviceType || (t.DeviceType == null && deviceType == DeviceKinds.Desktop && !IsMobileClient))
                .ToListAsync(cancellationToken);
            foreach (var old in replaced)
            {
                SessionGuard.End(old, $"You were signed out because this account signed in on another {DeviceKinds.Label(deviceType)}.", _cache);
                _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "session_replaced",
                    $"Earlier {DeviceKinds.Label(deviceType)} session ended by a new sign-in", old.DeviceId, deviceType));
            }

            var (refreshToken, session) = await IssueRefreshTokenAsync(agent.AgentId, deviceId, cancellationToken);
            session.DeviceType = deviceType;
            _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "sign_in", $"Signed in on a {DeviceKinds.Label(deviceType)}", deviceId, deviceType));
            await _db.SaveChangesAsync(cancellationToken);

            string jwt = GenerateJwt(agent, session);
            SetAuthCookies(jwt, refreshToken);

            return Ok(new
            {
                agentId = agent.AgentId,
                name = agent.Name,
                role = agent.Role,
                district = agent.District,
                block = agent.Block,
                deviceId,
                deviceType,
                signedOutElsewhere = replaced.Count,
                profileCompleted = agent.ProfileCompleted,
                mustChangePassword = agent.MustChangePassword,
                mfaSetupRequired,
                language = agent.Language,
                orgName = OrgText.Name,
                orgFirst = OrgText.IsFirst,
                orgPlace = OrgText.Place,
                // The phone app has no cookie jar it can trust across restarts: it keeps both
                // tokens in the device keystore and sends "Authorization: Bearer". Browsers
                // never get them in the body.
                accessToken = IsMobileClient ? jwt : null,
                refreshToken = IsMobileClient ? refreshToken : null,
            });
        }

        [HttpPost("refresh")]
        public async Task<ActionResult<object>> Refresh([FromBody] RefreshRequestDto request, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid) return ValidationProblem(ModelState);

            string? refreshTokenCookie = IsMobileClient && !string.IsNullOrEmpty(request.RefreshToken)
                ? request.RefreshToken
                : (Request.Cookies.TryGetValue(AuthCookies.RefreshToken, out var cookieValue) ? cookieValue : null);
            if (string.IsNullOrEmpty(refreshTokenCookie))
            {
                return Unauthorized("Refresh token is invalid or expired — sign in again.");
            }

            var agent = await _db.Agents.FirstOrDefaultAsync(a => a.AgentId == request.AgentId, cancellationToken);
            if (agent == null || !agent.IsActive)
            {
                return Unauthorized("Refresh token is invalid or expired — sign in again.");
            }

            // Scoped to (AgentId, DeviceId) — a session on one device can't be
            // refreshed using a token issued to a different device.
            var session = await _db.AgentRefreshTokens.FirstOrDefaultAsync(
                t => t.AgentId == request.AgentId && t.DeviceId == request.DeviceId, cancellationToken);

            if (session != null && session.RevokedAt != null && !string.IsNullOrEmpty(session.RevokedReason))
            {
                // Tell the device why, so it can show it on the sign-in screen.
                Response.Headers["X-Session-Ended"] = "replaced";
                return Unauthorized(session.RevokedReason);
            }

            if (session == null
                || session.ExpiresAt < DateTime.UtcNow
                || session.TokenHash != HashToken(refreshTokenCookie))
            {
                return Unauthorized("Refresh token is invalid or expired — sign in again.");
            }

            session.DeviceType ??= DeviceKinds.Detect(Request);
            // One sign-in per kind of device also holds for sessions from before that rule (they never
            // went through a new sign-in): the device that is in use keeps going, other ones of the
            // same kind are ended.
            var sameKind = session.DeviceType;
            var nowUtc = DateTime.UtcNow;
            var duplicates = await _db.AgentRefreshTokens
                .Where(t => t.AgentId == agent.AgentId && t.Id != session.Id && t.RevokedAt == null && t.ExpiresAt > nowUtc)
                .Where(t => t.DeviceType == sameKind || (t.DeviceType == null && sameKind == DeviceKinds.Desktop))
                .ToListAsync(cancellationToken);
            foreach (var old in duplicates)
            {
                SessionGuard.End(old, $"You were signed out because this account is signed in on another {DeviceKinds.Label(sameKind)}.", _cache);
                _db.AuditLogs.Add(AuthAudit.Event(HttpContext, agent, "session_replaced",
                    $"Older {DeviceKinds.Label(sameKind)} session ended (one sign-in per device type)", old.DeviceId, sameKind));
            }
            var (newRefreshToken, _) = await IssueRefreshTokenAsync(agent.AgentId, request.DeviceId, cancellationToken); // rotate — the old token can't be reused
            await _db.SaveChangesAsync(cancellationToken);

            string newJwt = GenerateJwt(agent, session);
            SetAuthCookies(newJwt, newRefreshToken);

            return Ok(new
            {
                accessToken = IsMobileClient ? newJwt : null,
                refreshToken = IsMobileClient ? newRefreshToken : null,
                agentId = agent.AgentId,
                name = agent.Name,
                role = agent.Role,
                district = agent.District,
                block = agent.Block,
                profileCompleted = agent.ProfileCompleted,
                mustChangePassword = agent.MustChangePassword,
                orgName = OrgText.Name,
                orgFirst = OrgText.IsFirst,
                orgPlace = OrgText.Place,
            });
        }

        [HttpPost("logout")]
        [Authorize]
        public async Task<IActionResult> Logout(CancellationToken cancellationToken)
        {
            string? agentId = User.FindFirst("agentId")?.Value;
            string? refreshTokenCookie = Request.Cookies.TryGetValue(AuthCookies.RefreshToken, out var fromCookie) ? fromCookie : null;
            if (IsMobileClient)
            {
                // The phone app sends {"refreshToken": "..."} in the body (it has no cookies).
                try
                {
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(Request.Body, cancellationToken: cancellationToken);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("refreshToken", out var rt) && rt.ValueKind == System.Text.Json.JsonValueKind.String)
                        refreshTokenCookie = rt.GetString();
                }
                catch (System.Text.Json.JsonException) { /* empty or invalid body: nothing to revoke */ }
            }
            if (!string.IsNullOrEmpty(agentId) && !string.IsNullOrEmpty(refreshTokenCookie))
            {
                // Best-effort: revoke this device's session server-side too, not just
                // the client-side cookies, so the (now-cleared) refresh token can't
                // be replayed by anyone who captured it in transit before this call.
                var hash = HashToken(refreshTokenCookie);
                var session = await _db.AgentRefreshTokens
                    .FirstOrDefaultAsync(t => t.AgentId == agentId && t.TokenHash == hash, cancellationToken);
                var me = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == agentId, cancellationToken);
                if (session != null)
                {
                    // Keep the row (as sign-in history); it just can't be used any more.
                    SessionGuard.End(session, "You signed out.", _cache);
                    if (me != null) _db.AuditLogs.Add(AuthAudit.Event(HttpContext, me, "sign_out", $"Signed out on a {DeviceKinds.Label(session.DeviceType)}", session.DeviceId, session.DeviceType));
                    await _db.SaveChangesAsync(cancellationToken);
                }
            }

            ClearAuthCookies();
            return Ok(new { message = "Logged out." });
        }

        [HttpPost("change-password")]
        [Authorize]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequestDto request, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid) return ValidationProblem(ModelState);

            string? agentId = User.FindFirst("agentId")?.Value;
            if (string.IsNullOrEmpty(agentId)) return Unauthorized();

            var agent = await _db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, cancellationToken);
            if (agent == null) return Unauthorized();

            if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, agent.PasswordHash))
            {
                return BadRequest("Current password is incorrect.");
            }
            if (BCrypt.Net.BCrypt.Verify(request.NewPassword, agent.PasswordHash))
            {
                return BadRequest("New password must be different from the current password.");
            }
            if (LoginGuard.Weak(request.NewPassword, agent.AgentId, agent.Phone, agent.Name) is { } why)
            {
                return BadRequest(why);
            }

            agent.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
            agent.MustChangePassword = false;

            // A password change is often prompted by a suspected leak — revoke every
            // device's session so whoever already holds a refresh token can't keep
            // using it for up to 30 more days regardless of the password change. The
            // device making this request will simply get a new one on its next login.
            var existingSessions = await _db.AgentRefreshTokens
                .Where(t => t.AgentId == agentId && t.RevokedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var s in existingSessions) SessionGuard.End(s, "Your password was changed. Please sign in with the new password.", _cache);

            await _db.SaveChangesAsync(cancellationToken);

            // This device's own cookies are now for a revoked session too — clear
            // them so the client doesn't keep sending a refresh token that will
            // just fail next time, and force a clean re-login.
            ClearAuthCookies();

            return Ok(new { message = "Password updated." });
        }

        private async Task<(string Token, AgentRefreshToken Session)> IssueRefreshTokenAsync(string agentId, string deviceId, CancellationToken cancellationToken)
        {
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .Replace('+', '-').Replace('/', '_').TrimEnd('=');

            var session = await _db.AgentRefreshTokens.FirstOrDefaultAsync(
                t => t.AgentId == agentId && t.DeviceId == deviceId, cancellationToken);
            if (session == null)
            {
                session = new AgentRefreshToken { AgentId = agentId, DeviceId = deviceId };
                _db.AgentRefreshTokens.Add(session);
            }

            session.TokenHash = HashToken(token);
            session.ExpiresAt = DateTime.UtcNow.AddDays(RefreshTokenDays);
            session.RevokedAt = null;
            session.RevokedReason = null;
            session.LastSeenAt = DateTime.UtcNow;
            session.Ip = DeviceKinds.Ip(HttpContext);
            var ua = Request.Headers.UserAgent.ToString();
            session.UserAgent = ua.Length > 300 ? ua[..300] : ua;
            SessionGuard.Forget(_cache, session.Id);
            return (token, session);
        }

        private static string HashToken(string token)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            return Convert.ToHexString(bytes);
        }

        // Secure is tied to the request's actual scheme (via UseForwardedHeaders
        // trusting Caddy's X-Forwarded-Proto), not the environment name — so this
        // correctly requires HTTPS in every deployed environment while still
        // working over plain http://localhost for local `dotnet run`.
        private void SetAuthCookies(string jwt, string refreshToken)
        {
            double.TryParse(_config["Jwt:ExpiryHours"], out var expiryHours);
            if (expiryHours <= 0) expiryHours = 12;

            Response.Cookies.Append(AuthCookies.AccessToken, jwt, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddHours(expiryHours),
            });

            // Not a secret: only remembers which organisation this browser signs in to, for the sign-in page and for
            // renewing the session. A signed-in request never uses it; the token decides.
            if (OrgScope.Current != null)
                Response.Cookies.Append(OrgDirectory.Cookie, OrgScope.Current.Key, new CookieOptions
                {
                    HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/",
                    Expires = DateTimeOffset.UtcNow.AddDays(400),
                });

            Response.Cookies.Append(AuthCookies.RefreshToken, refreshToken, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/api/v1/auth",
                Expires = DateTimeOffset.UtcNow.AddDays(RefreshTokenDays),
            });
        }

        private void ClearAuthCookies()
        {
            Response.Cookies.Delete(AuthCookies.AccessToken, new CookieOptions { Path = "/" });
            Response.Cookies.Delete(AuthCookies.RefreshToken, new CookieOptions { Path = "/api/v1/auth" });
        }

        private string GenerateJwt(FieldAgent agent, AgentRefreshToken session) => AuthTokens.Jwt(_config, agent, session);
    }
}
