using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The doctor, hospital and assistant names: the first organisation keeps its own, others start neutral.</summary>
    public class PracticeTests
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

        [Fact]
        public void The_first_organisation_keeps_its_names()
        {
            using (OrgScope.Enter(null))
            {
                var p = PracticeProfile.Load(new Settings());
                Assert.Equal("Dr Md Taquedis Noori", p.DoctorName);
                Assert.Equal("Dr Noori", p.DoctorShort);
                Assert.Equal("Memo", p.AssistantName);
                Assert.Equal("Dr Md Taquedis Noori (MCh Urologist)", p.DoctorWithTitle);
                Assert.Equal("Noori", p.NameMark);
                Assert.Equal(ClaudeDeskRules.FirstOrg, ClaudeDeskRules.Default);
            }
        }

        [Fact]
        public void Another_organisation_starts_with_its_own_name_and_neutral_words()
        {
            using (OrgScope.Enter(new OrgInfo("citycare", "City Care Hospital", "nm_citycare")))
            {
                var p = PracticeProfile.Load(new Settings());
                Assert.Equal("City Care Hospital", p.HospitalName);
                Assert.Equal("the doctor", p.DoctorShort);
                Assert.Equal("", p.DoctorName);
                Assert.Null(p.NameMark);
                var rules = ClaudeDeskRules.For(p);
                Assert.Contains("City Care Hospital", rules);
                Assert.DoesNotContain("Noori", rules);
                Assert.DoesNotContain("Kishanganj", rules);
                Assert.DoesNotContain("Memo", rules);
            }
        }

        [Fact]
        public async Task Saved_names_win_and_blanks_keep_the_default()
        {
            using (OrgScope.Enter(new OrgInfo("citycare", "City Care Hospital", "nm_citycare")))
            {
                var s = new Settings();
                await new PracticeProfile { DoctorName = "Dr Asha Verma", DoctorTitle = "MS Orthopaedics", City = "Katihar", AssistantName = "Sakhi" }.SaveAsync(s, "admin", default);
                var p = PracticeProfile.Load(s);
                Assert.Equal("Dr Asha Verma", p.DoctorName);
                Assert.Equal("Dr Asha Verma", p.DoctorShort);       // no short form saved: the full name
                Assert.Equal("City Care Hospital", p.HospitalName);  // blank: the organisation's own name
                Assert.Equal("City Care Hospital, Katihar", p.HospitalInTown);
                Assert.Equal("Verma", p.NameMark);
                var rules = ClaudeDeskRules.For(p);
                Assert.Contains("Dr Asha Verma (MS Orthopaedics) at City Care Hospital, Katihar", rules);
                Assert.Contains("You are Sakhi, the hospital's digital assistant", rules);
            }
        }

        [Fact]
        public void Names_that_are_too_long_are_refused()
        {
            Assert.Null(new PracticeProfile { DoctorName = "Dr Asha Verma" }.Problem());
            Assert.NotNull(new PracticeProfile { AssistantName = new string('a', 41) }.Problem());
        }
    }
}
