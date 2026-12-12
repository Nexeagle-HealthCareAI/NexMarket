using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The sign-in that lets Claude work in NexMarket (the NexMarket connector). Claude registers itself, sends the person
    /// to NexMarket to press Allow, and swaps the one-time code for a NexMarket token of its own: a session of the kind
    /// "claude", which a sign-in on a laptop or phone never ends, and which an admin or the person can end at any time.
    ///
    /// Nothing here needs a table: the client id, the request shown on the Allow page and the one-time code are signed
    /// with a key made from the server's own token key, and a code works once because its session has no token yet.
    /// </summary>
    public static class ClaudeConnector
    {
        public const string Scope = "nexmarket";
        public static readonly TimeSpan RequestLife = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5);
        public const int RefreshDays = 30;

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private static byte[] Key(IConfiguration config)
        {
            var k = config["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
            return SHA256.HashData(Encoding.UTF8.GetBytes(k + "|claude-connector"));
        }

        private static string B64(byte[] b) => Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        private static byte[]? Un64(string s)
        {
            try
            {
                s = s.Replace('-', '+').Replace('_', '/');
                return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
            }
            catch (FormatException) { return null; }
        }

        /// <summary>A value only this server can have made: JSON, then its signature. "kind" keeps a client id from passing as a code.</summary>
        public static string Sign<T>(IConfiguration config, string kind, T value)
        {
            var body = B64(JsonSerializer.SerializeToUtf8Bytes(value, Json));
            using var h = new HMACSHA256(Key(config));
            return body + "." + B64(h.ComputeHash(Encoding.UTF8.GetBytes(kind + "." + body)));
        }

        public static T? Read<T>(IConfiguration config, string kind, string? signed) where T : class
        {
            if (string.IsNullOrWhiteSpace(signed) || signed.Length > 8000) return null;
            var dot = signed.IndexOf('.');
            if (dot <= 0) return null;
            var body = signed[..dot];
            var sig = Un64(signed[(dot + 1)..]);
            using var h = new HMACSHA256(Key(config));
            var want = h.ComputeHash(Encoding.UTF8.GetBytes(kind + "." + body));
            if (sig == null || !CryptographicOperations.FixedTimeEquals(sig, want)) return null;
            var bytes = Un64(body);
            if (bytes == null) return null;
            try { return JsonSerializer.Deserialize<T>(bytes, Json); }
            catch (JsonException) { return null; }
        }

        /// <summary>Where Claude may be sent back to: Claude's own sites, or this computer (Claude Code and the desktop app).</summary>
        public static bool AllowedRedirect(string? uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !string.IsNullOrEmpty(u.Fragment)) return false;
            var host = u.Host.ToLowerInvariant();
            if (u.Scheme == "http") return host is "localhost" or "127.0.0.1" or "[::1]" or "::1";
            if (u.Scheme != "https") return false;
            return host is "claude.ai" or "claude.com" || host.EndsWith(".claude.ai") || host.EndsWith(".claude.com") || host is "localhost" or "127.0.0.1";
        }

        /// <summary>PKCE: the verifier Claude sends with the code must hash to the challenge it sent at the start.</summary>
        public static bool PkceOk(string? verifier, string? challenge)
        {
            if (string.IsNullOrEmpty(verifier) || string.IsNullOrEmpty(challenge) || verifier.Length is < 43 or > 128) return false;
            var hashed = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hashed), Encoding.ASCII.GetBytes(challenge));
        }

        // ── Trace ── the last steps of connecting, so an admin can see where a connection stops (no tokens or codes kept).
        private static readonly System.Collections.Concurrent.ConcurrentQueue<object> _trace = new();
        public static void Trace(string step, bool ok, string detail)
        {
            _trace.Enqueue(new { at = DateTime.UtcNow, step, ok, detail = detail.Length > 300 ? detail[..300] : detail });
            while (_trace.Count > 60) _trace.TryDequeue(out _);
        }
        public static object[] TraceList() => _trace.Reverse().ToArray();

        public static bool Expired(long unixSeconds) => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > unixSeconds;
        public static long In(TimeSpan t) => DateTimeOffset.UtcNow.Add(t).ToUnixTimeSeconds();

        /// <summary>A refresh token names its organisation, so the token endpoint (which nobody is signed in to) knows which database to look in.</summary>
        public static string RefreshToken(string orgKey, string secret) => orgKey + "~" + secret;
        public static (string Org, string Secret)? SplitRefresh(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            var i = token.IndexOf('~');
            return i <= 0 || i == token.Length - 1 ? null : (token[..i], token[(i + 1)..]);
        }
    }

    /// <summary>What Claude registered as: its name and where it may be sent back to.</summary>
    public sealed class ClaudeClient
    {
        public string N { get; set; } = "Claude";
        public List<string> R { get; set; } = new();
    }

    /// <summary>The sign-in Claude asked for, carried to NexMarket's Allow page and back.</summary>
    public sealed class ClaudeAuthRequest
    {
        public string C { get; set; } = "";
        public string N { get; set; } = "Claude";
        public string R { get; set; } = "";
        public string? S { get; set; }
        public string Ch { get; set; } = "";
        public long X { get; set; }
    }

    /// <summary>The one-time code: which session it opens, in which organisation, for which client and PKCE challenge.</summary>
    public sealed class ClaudeCode
    {
        public string O { get; set; } = "";
        public Guid Sid { get; set; }
        public string C { get; set; } = "";
        public string R { get; set; } = "";
        public string Ch { get; set; } = "";
        public long X { get; set; }
    }
}
