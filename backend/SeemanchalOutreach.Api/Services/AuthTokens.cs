using System;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>The sign-in token every NexMarket request carries, for the CRM, the phone app and a Claude connection alike.</summary>
    public static class AuthTokens
    {
        public static double ExpiryHours(IConfiguration config)
        {
            double.TryParse(config["Jwt:ExpiryHours"], out var h);
            return h <= 0 ? 12 : h;
        }

        public static string Jwt(IConfiguration config, FieldAgent agent, AgentRefreshToken session)
        {
            var signingKey = config["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
            var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, agent.Id.ToString()),
                new Claim("agentId", agent.AgentId),
                new Claim(ClaimTypes.Name, agent.Name),
                new Claim(ClaimTypes.Role, agent.Role),
                // Which session this token belongs to: checked on every request, so a session
                // replaced by a newer sign-in stops working straight away.
                new Claim("sid", session.Id.ToString()),
                new Claim("did", session.DeviceId),
                new Claim("dtype", session.DeviceType ?? DeviceKinds.Desktop),
                // Which organisation this person belongs to: every request with this token goes to that organisation's database.
                new Claim(OrgDirectory.Claim, OrgScope.Current?.Key ?? ""),
            };
            var token = new JwtSecurityToken(
                issuer: config["Jwt:Issuer"],
                audience: config["Jwt:Audience"],
                claims: claims,
                expires: DateTime.UtcNow.AddHours(ExpiryHours(config)),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        /// <summary>A long random token, safe in a URL.</summary>
        public static string Random(int bytes = 32) =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}
