using System;
using System.Linq;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Days 61 to 90: plans, the set-up steps, the sign-in code, breaches, ABHA and arrivals.</summary>
    public class ReadyForHospitalsTests
    {
        private static Mfa NewMfa() => new(new ConfigurationBuilder().AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["Jwt:Key"] = "test-key-for-mfa-0123456789abcdef" }).Build());

        // ── Plans ──

        [Fact]
        public void Trial_holds_broadcasts_and_people_once_over()
        {
            var now = new DateTime(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);
            var over = new Plans.Current(Plans.Find("trial"), now.AddDays(-1));
            Assert.True(over.TrialOver(now));
            Assert.NotNull(Plans.CantBroadcast(over, new Plans.Usage(1, 1, 0), 10, now));
            Assert.NotNull(Plans.CantAddPerson(over, new Plans.Usage(1, 1, 0), now));
            var live = new Plans.Current(Plans.Find("trial"), now.AddDays(5));
            Assert.Equal(5, live.DaysLeft(now));
            Assert.Null(Plans.CantBroadcast(live, new Plans.Usage(1, 1, 900), 100, now));
            Assert.NotNull(Plans.CantBroadcast(live, new Plans.Usage(1, 1, 900), 101, now));
            Assert.NotNull(Plans.CantAddPerson(live, new Plans.Usage(5, 1, 0), now));
        }

        [Fact]
        public void Chain_has_no_limits_and_no_plan_means_none()
        {
            var now = DateTime.UtcNow;
            var chain = new Plans.Current(Plans.Find("chain"), null);
            Assert.Null(Plans.CantBroadcast(chain, new Plans.Usage(500, 9, 1_000_000), 50_000, now));
            Assert.Null(Plans.CantAddPerson(chain, new Plans.Usage(500, 9, 0), now));
            Assert.Null(Plans.Find("gold"));
        }

        // ── Set-up steps ──

        [Fact]
        public void Setup_steps_come_from_what_is_really_set()
        {
            var none = Setup.From(new Setup.Facts(false, 0, false, null, 1, 1, 0), new() { "whatsapp" });
            Assert.Equal(6, none.Count);
            Assert.All(none, s => Assert.False(s.Done));
            Assert.True(none.Single(s => s.Key == "whatsapp").Skipped);
            var all = Setup.From(new Setup.Facts(true, 2, true, "mocdoc", 4, 2, 2), new());
            Assert.All(all, s => Assert.True(s.Done));
            Assert.Equal("MocDoc", all.Single(s => s.Key == "software").Note);
            var oneAdminLeft = Setup.From(new Setup.Facts(true, 2, true, "none", 4, 2, 1), new());
            Assert.False(oneAdminLeft.Single(s => s.Key == "security").Done);
        }

        // ── Sign-in code ──

        [Fact]
        public void Totp_matches_the_rfc_6238_test_vector()
        {
            // RFC 6238, SHA-1, secret "12345678901234567890", T = 59 s → 94287082 (8 digits) → last 6: 287082.
            var secret = System.Text.Encoding.ASCII.GetBytes("12345678901234567890");
            Assert.Equal("287082", Mfa.Code(secret, Mfa.Step(DateTimeOffset.FromUnixTimeSeconds(59).UtcDateTime)));
            Assert.True(Mfa.Check(secret, "287 082", DateTimeOffset.FromUnixTimeSeconds(59 + 30).UtcDateTime));   // a step late still fits
            Assert.False(Mfa.Check(secret, "287082", DateTimeOffset.FromUnixTimeSeconds(59 + 120).UtcDateTime));
        }

        [Fact]
        public void Base32_round_trips_and_key_is_encrypted()
        {
            var mfa = NewMfa();
            var s = Mfa.NewSecret();
            Assert.Equal(s, Mfa.FromBase32(Mfa.Base32(s)));
            var stored = mfa.Encrypt(s);
            Assert.StartsWith("enc:v1:", stored);
            Assert.DoesNotContain(Mfa.Base32(s), stored);
            Assert.Equal(s, mfa.Decrypt(stored));
        }

        [Fact]
        public void Backup_codes_work_once()
        {
            var mfa = NewMfa();
            var codes = Mfa.NewBackupCodes();
            Assert.Equal(8, codes.Distinct().Count());
            var stored = string.Join(",", codes.Select(c => mfa.HashBackup("ADM-1", c)));
            var left = mfa.UseBackup("ADM-1", stored, codes[3].ToLowerInvariant());
            Assert.NotNull(left);
            Assert.Equal(7, left!.Split(',').Length);
            Assert.Null(mfa.UseBackup("ADM-1", left, codes[3]));
            Assert.Null(mfa.UseBackup("ADM-2", stored, codes[0]));   // another person's code
        }

        [Fact]
        public void Trusted_browser_ends_and_is_per_person()
        {
            var mfa = NewMfa();
            var now = DateTime.UtcNow;
            var t = mfa.TrustToken("ADM-1", "enc:v1:abc", now.AddDays(30));
            Assert.True(mfa.Trusted(t, "ADM-1", "enc:v1:abc", now));
            Assert.False(mfa.Trusted(t, "ADM-2", "enc:v1:abc", now));
            Assert.False(mfa.Trusted(t, "ADM-1", "enc:v1:new-key", now));
            Assert.False(mfa.Trusted(t, "ADM-1", "enc:v1:abc", now.AddDays(31)));
        }

        [Theory]
        [InlineData("admins", "admin", true)]
        [InlineData("admins", "marketingmanager", false)]
        [InlineData("managers", "marketingmanager", true)]
        [InlineData("managers", "field officer", false)]
        [InlineData("everyone", "field officer", true)]
        public void Who_must_use_a_code(string policy, string role, bool must) => Assert.Equal(must, Mfa.Required(policy, role));

        // ── Breaches ──

        [Fact]
        public void Breach_steps_and_72_hours()
        {
            var found = new DateTime(2027, 5, 14, 10, 10, 0, DateTimeKind.Utc);
            var c = new BreachCase { Title = "Lost phone", FoundAt = found };
            Assert.Equal(found.AddHours(72), Breaches.FullReportDue(c));
            Assert.Equal("contain", Breaches.Next(c));
            Assert.NotNull(Breaches.Mark(c, "close", true, found));      // can't close before the full report
            foreach (var s in new[] { "contain", "board_first", "people", "board_full" }) Assert.Null(Breaches.Mark(c, s, true, found));
            Assert.Equal("close", Breaches.Next(c));
            Assert.Null(Breaches.Mark(c, "close", true, found));
            Assert.Null(Breaches.Next(c));
            var p = new PracticeProfile { HospitalName = "City Care Clinic", City = "Katihar" };
            Assert.Contains("72 hours", Breaches.BoardFirst(c, p, "grievance@citycare.in"));
            var people = Breaches.People(c, p, null);
            Assert.Contains("City Care Clinic", people);
            Assert.Contains("OTP", people);
        }

        // ── ABHA and arrivals ──

        [Theory]
        [InlineData("91-4021-7738-5562", "91402177385562", null)]
        [InlineData("9140 2177 3855 6", null, "13 digits")]
        [InlineData("", null, null)]
        public void Abha_number(string typed, string? digits, string? problem)
        {
            var (d, p) = Abha.Number(typed);
            Assert.Equal(digits, d);
            if (problem == null) Assert.Null(p); else Assert.Contains(problem, p);
        }

        [Fact]
        public void Abha_address_and_display()
        {
            Assert.Equal("ramesh.yadav58@abdm", Abha.AddressOf(" Ramesh.Yadav58@ABDM ").Value);
            Assert.NotNull(Abha.AddressOf("ramesh@gmail.com").Problem);
            Assert.Equal("91-4021-7738-5562", Abha.Show("91402177385562"));
        }

        [Theory]
        [InlineData("2027-01-04", 2027, 1, 4)]
        [InlineData("04/01/2027", 2027, 1, 4)]
        [InlineData("04-Jan-2027", 2027, 1, 4)]
        [InlineData("2027-01-04 10:30", 2027, 1, 4)]
        public void Arrival_dates_read_from_exports(string s, int y, int m, int d) =>
            Assert.Equal(new DateOnly(y, m, d), Arrivals.DayOf(s, new DateOnly(2000, 1, 1)));

        [Fact]
        public void MocDoc_request_is_signed()
        {
            var (date, hash, auth) = MocDocClient.Sign("POST", new Uri("https://mocdoc.com/api/get/dr/abc"), "", "KEYID", Convert.ToBase64String(new byte[32]), new DateTime(2027, 1, 4, 10, 0, 0, DateTimeKind.Utc));
            Assert.Equal("Mon, 04 Jan 2027 10:00:00 GMT", date);
            Assert.Equal(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Array.Empty<byte>())), hash);
            Assert.StartsWith("MD KEYID:", auth);
        }
    }
}
