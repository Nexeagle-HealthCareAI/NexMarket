using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The sign-in code: a 6-digit code from an authenticator app (TOTP, RFC 6238: 30 seconds, SHA-1, as every common app
    /// expects), eight one-time backup codes, and a "don't ask again on this computer for 30 days" mark. The app key is
    /// kept encrypted; backup codes only as keyed hashes.
    /// </summary>
    public class Mfa
    {
        public const string PolicyKey = "security.mfa.required";
        public const string TrustCookie = "nx_mfa_trust";
        public static readonly string[] Policies = { "admins", "managers", "everyone" };
        public const int TrustDays = 30;

        private readonly byte[] _encKey, _macKey;

        public Mfa(IConfiguration config)
        {
            var secret = config["Settings:EncryptionKey"] ?? config["Jwt:Key"] ?? "";
            if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Settings:EncryptionKey (or Jwt:Key) is needed for sign-in codes.");
            _encKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, Encoding.UTF8.GetBytes("nexmarket-mfa"), Encoding.UTF8.GetBytes("mfa-secret-v1"));
            _macKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, Encoding.UTF8.GetBytes("nexmarket-mfa"), Encoding.UTF8.GetBytes("mfa-mac-v1"));
        }

        /// <summary>Who must use a sign-in code under a policy: admins always; managers too; or everyone.</summary>
        public static bool Required(string? policy, string? role)
        {
            var r = RoleChecks.CanonicalDashboardRole(role);
            if (r == RoleChecks.Admin) return true;
            return policy switch
            {
                "everyone" => true,
                "managers" => string.Equals(role, "marketingmanager", StringComparison.OrdinalIgnoreCase) || string.Equals(r, "marketingmanager", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }

        public static string Policy(IAppSettings s) => Policies.Contains(s.Get(PolicyKey)) ? s.Get(PolicyKey)! : "admins";

        // ── The app key ──

        public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

        private const string B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static string Base32(byte[] data)
        {
            var sb = new StringBuilder();
            int buffer = 0, bits = 0;
            foreach (var b in data)
            {
                buffer = (buffer << 8) | b; bits += 8;
                while (bits >= 5) { sb.Append(B32[(buffer >> (bits - 5)) & 31]); bits -= 5; }
            }
            if (bits > 0) sb.Append(B32[(buffer << (5 - bits)) & 31]);
            return sb.ToString();
        }

        public static byte[] FromBase32(string s)
        {
            var clean = s.Trim().TrimEnd('=').Replace(" ", "").ToUpperInvariant();
            var bytes = new List<byte>();
            int buffer = 0, bits = 0;
            foreach (var c in clean)
            {
                var v = B32.IndexOf(c);
                if (v < 0) throw new FormatException("Not base32.");
                buffer = (buffer << 5) | v; bits += 5;
                if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xff)); bits -= 8; }
            }
            return bytes.ToArray();
        }

        /// <summary>The 6-digit code for a 30-second step (RFC 6238 / RFC 4226).</summary>
        public static string Code(byte[] secret, long step)
        {
            var msg = BitConverter.GetBytes(step);
            if (BitConverter.IsLittleEndian) Array.Reverse(msg);
            using var h = new HMACSHA1(secret);
            var hash = h.ComputeHash(msg);
            var o = hash[^1] & 0x0f;
            var bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
            return (bin % 1_000_000).ToString("D6");
        }

        public static long Step(DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds() / 30;

        /// <summary>Does the typed code fit now, a step before or a step after (for a phone clock a little off)?</summary>
        public static bool Check(byte[] secret, string? typed, DateTime utc)
        {
            var t = new string((typed ?? "").Where(char.IsDigit).ToArray());
            if (t.Length != 6) return false;
            var now = Step(utc);
            for (var d = -1; d <= 1; d++)
                if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, now + d)), Encoding.ASCII.GetBytes(t))) return true;
            return false;
        }

        /// <summary>The address an authenticator app reads from the QR code.</summary>
        public static string Uri(string secretB32, string account, string issuer) =>
            $"otpauth://totp/{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(account)}?secret={secretB32}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period=30";

        public string Encrypt(byte[] secret)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[secret.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(_encKey, 16)) aes.Encrypt(nonce, secret, cipher, tag);
            return "enc:v1:" + Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
        }

        public byte[]? Decrypt(string? stored)
        {
            if (stored == null || !stored.StartsWith("enc:v1:")) return null;
            try
            {
                var all = Convert.FromBase64String(stored[7..]);
                if (all.Length < 29) return null;
                var plain = new byte[all.Length - 28];
                using (var aes = new AesGcm(_encKey, 16)) aes.Decrypt(all[..12], all[28..], all[12..28], plain);
                return plain;
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException) { return null; }
        }

        // ── Backup codes ──

        private const string Readable = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

        public static List<string> NewBackupCodes() =>
            Enumerable.Range(0, 8).Select(_ =>
            {
                var c = new string(Enumerable.Range(0, 8).Select(__ => Readable[RandomNumberGenerator.GetInt32(Readable.Length)]).ToArray());
                return c[..4] + "-" + c[4..];
            }).ToList();

        private static string Norm(string code) => new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        public string HashBackup(string agentId, string code)
        {
            using var h = new HMACSHA256(_macKey);
            return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(agentId + "|" + Norm(code))));
        }

        /// <summary>Uses a backup code: the hashes left after taking it out, or null when it doesn't match one.</summary>
        public string? UseBackup(string agentId, string? stored, string? typed)
        {
            if (string.IsNullOrWhiteSpace(stored) || Norm(typed ?? "").Length != 8) return null;
            var list = stored.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var h = HashBackup(agentId, typed!);
            var i = list.FindIndex(x => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(x), Encoding.ASCII.GetBytes(h)));
            if (i < 0) return null;
            list.RemoveAt(i);
            return string.Join(",", list);
        }

        // ── "Don't ask again on this computer" ──

        public string TrustToken(string agentId, string? secretStored, DateTime until)
        {
            var exp = new DateTimeOffset(until, TimeSpan.Zero).ToUnixTimeSeconds();
            return exp + "." + Mac(agentId, secretStored, exp);
        }

        /// <summary>Valid only for this person, until it runs out, and only while their app key is the same one.</summary>
        public bool Trusted(string? token, string agentId, string? secretStored, DateTime now)
        {
            var parts = (token ?? "").Split('.');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var exp)) return false;
            if (exp < new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds()) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[1]), Encoding.ASCII.GetBytes(Mac(agentId, secretStored, exp)));
        }

        private string Mac(string agentId, string? secretStored, long exp)
        {
            using var h = new HMACSHA256(_macKey);
            return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes($"trust|{agentId}|{secretStored}|{exp}"))).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }
    }
}
