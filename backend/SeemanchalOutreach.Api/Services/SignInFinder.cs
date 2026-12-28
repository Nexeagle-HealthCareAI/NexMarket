using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Sign-in without typing the organisation: finds which organisations a mobile number, email or User ID belongs to.
    /// An organisation is named only when the password is right there, so nobody can learn where a number is registered.
    /// </summary>
    public class SignInFinder
    {
        public sealed record Match(string Key, string Name);

        private readonly OrgDirectory _orgs;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SignInFinder> _logger;

        public SignInFinder(OrgDirectory orgs, IServiceScopeFactory scopes, ILogger<SignInFinder> logger)
        {
            _orgs = orgs;
            _scopes = scopes;
            _logger = logger;
        }

        /// <summary>
        /// What a typed sign-in can match: the text as typed, the 10-digit mobile number inside it ("+91 98765 43210",
        /// "098765 43210"), and the email in small letters.
        /// </summary>
        public static (string Typed, string? Phone, string? Email) Ids(string? typed)
        {
            var t = (typed ?? "").Trim();
            string? phone = null, email = null;
            if (t.Contains('@')) email = t.ToLowerInvariant();
            else if (t.Length > 0 && t.All(c => char.IsDigit(c) || c is ' ' or '+' or '-' or '(' or ')'))
                phone = Hoardings.Phone(t);
            return (t, phone, email);
        }

        /// <summary>The organisations where this sign-in and password are right, in the order the server lists them.</summary>
        public async Task<List<Match>> FindAsync(string typed, string password, CancellationToken ct)
        {
            var (t, phone, email) = Ids(typed);
            var found = new List<Match>();
            var checkedAny = false;
            if (t.Length == 0) return found;

            foreach (var org in _orgs.All())
            {
                try
                {
                    using var enter = OrgScope.Enter(org);
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
                    var hashes = await db.Agents.AsNoTracking()
                        .Where(a => a.AgentId == t || (phone != null && a.Phone == phone) || a.Phone == t
                                    || (a.Email != null && (a.Email == t || (email != null && a.Email.ToLower() == email))))
                        .Select(a => a.PasswordHash)
                        .Take(3)
                        .ToListAsync(ct);
                    foreach (var h in hashes.Where(h => !string.IsNullOrEmpty(h)))
                    {
                        checkedAny = true;
                        if (BCrypt.Net.BCrypt.Verify(password, h)) { found.Add(new Match(org.Key, org.Name)); break; }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One organisation's database being down must not stop sign-in to the others.
                    _logger.LogWarning(ex, "Sign-in lookup failed for organisation {Org}", org.Key);
                }
            }

            // Same time whether or not the sign-in exists anywhere.
            if (!checkedAny) BCrypt.Net.BCrypt.Verify(password, LoginGuard.DummyHash);
            return found;
        }
    }
}
