using System.Collections.Generic;
using System.Linq;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Lists uploaded in All contacts: reading the CSV, and who a broadcast to them reaches.</summary>
    public class UploadedListsTests
    {
        private const string Csv =
            "\uFEFFName,Phone,Other names on this number,Referred by (latest),Last visit,First visit,Visits\r\n" +
            "HASAN RAZA,+916206151140,,Dr. Barkatullah,2026-11-21,2026-11-21,1\r\n" +
            "\"Khan, Md Kausar\",919942582944,Anjala Begum,Salauddin,2026-09-29,2026-08-07,2\r\n" +
            "Repeat,6206151140,,,2026-10-01,,1\r\n" +
            "Short,707934137,,,,,1\r\n" +
            "Fake,4564564565,,,,,1\r\n" +
            "Walk In,08789736136,,SELF / WALK-IN,2026-07-02,,1\r\n";

        [Fact]
        public void Reads_names_numbers_notes_and_dates()
        {
            var p = UploadedLists.Parse(Csv);
            Assert.Null(p.Problem);
            Assert.Equal(3, p.Rows.Count);
            Assert.Equal(2, p.Bad);      // 9 digits, and a number not starting 6–9
            Assert.Equal(1, p.Repeats);  // the same number again keeps the first row
            var a = p.Rows[0];
            Assert.Equal("Hasan Raza", a.Name);
            Assert.Equal("6206151140", a.Phone);
            Assert.Equal("Dr. Barkatullah", a.Note);
            Assert.Equal(2026, a.LastVisitAt!.Value.Year);
            Assert.Equal("Khan, Md Kausar", p.Rows[1].Name);
            Assert.Equal("8789736136", p.Rows[2].Phone);
            Assert.Null(p.Rows[2].Note); // "Self / walk-in" is not a referrer
        }

        [Fact]
        public void Needs_a_phone_column()
        {
            Assert.NotNull(UploadedLists.Parse("Name,City\nA,Purnia\n").Problem);
            Assert.NotNull(UploadedLists.Parse("").Problem);
            Assert.NotNull(UploadedLists.Parse("Name,Mobile\nA,123\n").Problem);
            Assert.Null(UploadedLists.Parse("Patient name;Mobile\nAmina;9876543210\n").Problem);
        }

        [Theory]
        [InlineData("  Radiology   patients ", "Radiology patients")]
        [InlineData("x", null)]
        [InlineData("", null)]
        public void List_names(string raw, string? clean) => Assert.Equal(clean, UploadedLists.CleanName(raw));

        [Fact]
        public void Broadcast_leaves_out_people_who_did_not_agree_unless_asked()
        {
            var rows = new List<BroadcastRow>
            {
                new("u:1", "Amina", "9876543210", "uploaded", null, null, null, null, false),
                new("u:2", "Rafiq", "9876543211", "uploaded", null, null, null, null, true),
                new("l:1", "Amina", "9876543210", "enquiries", null, null, null),
            };
            var a = new BroadcastAudience { Groups = new() { "uploaded" } };
            var (people, counts) = BroadcastPeople.Pick(a, rows.Take(2).ToList(), new HashSet<string>());
            Assert.Single(people);
            Assert.Equal(1, counts.UploadedNoConsent);

            a.IncludeUploadedNoConsent = true;
            (people, counts) = BroadcastPeople.Pick(a, rows.Take(2).ToList(), new HashSet<string>());
            Assert.Equal(2, people.Count);
            Assert.Equal(0, counts.UploadedNoConsent);

            (people, _) = BroadcastPeople.Pick(a, rows.Take(2).ToList(), new HashSet<string> { "919876543210" });
            Assert.Single(people); // said STOP
        }
    }
}
