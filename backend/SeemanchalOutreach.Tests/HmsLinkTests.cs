using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The 1HMS link: the key 1HMS's admin made, what it allows, and how its records move leads.</summary>
    public class HmsLinkTests
    {
        private sealed class Settings : IAppSettings
        {
            public Dictionary<string, string> Values = new();
            public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;
            public bool Unreadable(string key) => false;
            public DateTime? UpdatedAt(string key) => null;
            public Task SetAsync(IDictionary<string, string?> values, ICollection<string> secretKeys, string updatedBy, CancellationToken ct = default)
            {
                foreach (var (k, v) in values) { if (string.IsNullOrEmpty(v)) Values.Remove(k); else Values[k] = v; }
                return Task.CompletedTask;
            }
        }

        private const string WhoAmI = """
            {"hospital":{"id":"h1","name":"Glisan Akbari Super Speciality Hospital","location":"Purnia"},
             "permissions":["book_opd","prescriptions","opd_records"],
             "doctors":[{"id":"d-1","name":"Dr Md Taquedis Noori"}]}
            """;

        [Fact]
        public void Whoami_keeps_the_hospital_permissions_and_doctors()
        {
            var s = new Settings();
            using var doc = JsonDocument.Parse(WhoAmI);
            s.SetAsync(HmsLinkService.WhoAmIValues(doc.RootElement), HmsLinkConfig.SecretKeys, "t").Wait();
            s.Values[HmsLinkConfig.Prefix + "key"] = "hms_link_TESTVALUE";
            var c = HmsLinkConfig.Load(s);
            Assert.True(c.Connected);
            Assert.Equal("Glisan Akbari Super Speciality Hospital", c.HospitalName);
            Assert.True(c.May("prescriptions"));
            Assert.True(c.May("opd_records"));
            Assert.False(c.May("ipd_records"));
            Assert.False(c.May("request_admission"));
            Assert.Equal("Dr Md Taquedis Noori", Assert.Single(c.Doctors).Name);
            Assert.Equal("connected", c.State);
        }

        [Fact]
        public void The_key_is_kept_as_a_secret() => Assert.Contains(HmsLinkConfig.Prefix + "key", HmsLinkConfig.SecretKeys);

        [Fact]
        public void Nothing_is_allowed_before_connecting()
        {
            var c = HmsLinkConfig.Load(new Settings());
            Assert.False(c.Connected);
            Assert.Empty(c.Permissions);
            Assert.False(c.May("book_opd"));
        }

        [Fact]
        public void A_paused_or_revoked_key_is_told_apart()
        {
            Assert.Equal("paused", HmsLinkService.StateOf(new HmsLinkService.Reply(false, null, "Paused", 403, "paused")));
            Assert.Equal("revoked", HmsLinkService.StateOf(new HmsLinkService.Reply(false, null, "Bad key", 401, "invalid_key")));
            Assert.Null(HmsLinkService.StateOf(new HmsLinkService.Reply(false, null, "Down", 0, "unreachable")));
            Assert.Equal("connected", HmsLinkService.StateOf(new HmsLinkService.Reply(true, null, null, 200, null)));
        }

        [Theory]
        [InlineData("new", "arrived", true)]
        [InlineData("appointment", "arrived", true)]
        [InlineData("lost", "arrived", true)]
        [InlineData("arrived", "admitted", true)]
        [InlineData("admitted", "arrived", false)]
        [InlineData("arrived", "arrived", false)]
        public void Leads_only_move_forward(string current, string target, bool moves) => Assert.Equal(moves, HmsLinkService.Moves(current, target));

        [Theory]
        [InlineData("Male", "M")]
        [InlineData("f", "F")]
        [InlineData("Other", "O")]
        [InlineData("", null)]
        public void Sex_is_read_from_1hms_words(string s, string? code) => Assert.Equal(code, HmsLinkService.Sex(s));

        [Fact]
        public async Task Without_a_key_nothing_is_sent()
        {
            var link = new HmsLinkService(null!, new Settings(), null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<HmsLinkService>.Instance, null!);
            var r = await link.SendAsync(System.Net.Http.HttpMethod.Get, "/whoami", null, CancellationToken.None);
            Assert.False(r.Ok);
            Assert.Equal("not_connected", r.Code);
        }

        [Fact]
        public async Task A_key_that_does_not_look_right_is_refused_before_calling_1hms()
        {
            var link = new HmsLinkService(null!, new Settings(), null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<HmsLinkService>.Instance, null!);
            var (ok, err) = await link.ConnectAsync("abc123", "t", CancellationToken.None);
            Assert.False(ok);
            Assert.Contains("hms_link_", err);
        }

        [Theory]
        [InlineData("KIDNEY STONE", "Kidney stone")]
        [InlineData("", "Not shared")]
        [InlineData(null, "Not shared")]
        public void Problems_are_grouped_loosely(string? p, string group) => Assert.Equal(group, HospitalData.ProblemGroup(p));

        [Fact]
        public void Sources_name_the_referrer_type_first()
        {
            Assert.Equal("Referred: RMP", HospitalData.SourceOf("WhatsApp", "RMP"));
            Assert.Equal("Walk-in or desk", HospitalData.SourceOf(null, null));
            Assert.Equal("link:NexMarket", HospitalData.SourceOf("link:NexMarket", null));
        }

        [Fact]
        public void The_report_window_defaults_to_six_months_and_keeps_order()
        {
            var w = HospitalData.Range("2026-12-31", "2026-07-01");
            Assert.Equal(new DateOnly(2026, 7, 1), w.From);
            Assert.Equal(new DateOnly(2026, 12, 31), w.To);
            var d = HospitalData.Range(null, "2026-12-27");
            Assert.Equal(new DateOnly(2026, 7, 1), d.From);
        }
    }
}
