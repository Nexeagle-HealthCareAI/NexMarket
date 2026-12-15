using System;
using SeemanchalOutreach.Api;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Leads → visit day: when the evening-before and same-morning reminders go, and the words they carry.</summary>
    public class LeadVisitsTests
    {
        private static DateTime Ist(int day, int hour, int minute = 0) => new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc) - IstClock.Offset;

        private static Lead Coming(int day) => new() { Status = "appointment", VisitOn = new DateOnly(2026, 12, day), VisitSetAt = Ist(14, 10) };

        [Fact]
        public void Evening_reminder_goes_between_6_and_9_pm_the_day_before()
        {
            var l = Coming(16);
            Assert.Null(LeadVisits.Due(l, Ist(15, 17, 59)));
            Assert.Equal("eve", LeadVisits.Due(l, Ist(15, 18)));
            Assert.Equal("eve", LeadVisits.Due(l, Ist(15, 20, 59)));
            Assert.Null(LeadVisits.Due(l, Ist(15, 21)));
        }

        [Fact]
        public void Morning_reminder_goes_between_7_30_and_11_that_day()
        {
            var l = Coming(16);
            Assert.Null(LeadVisits.Due(l, Ist(16, 7, 29)));
            Assert.Equal("morning", LeadVisits.Due(l, Ist(16, 7, 30)));
            Assert.Null(LeadVisits.Due(l, Ist(16, 11)));
        }

        [Fact]
        public void Each_reminder_goes_once()
        {
            var l = Coming(16);
            l.RemindedEveAt = Ist(15, 18, 10);
            Assert.Null(LeadVisits.Due(l, Ist(15, 19)));
            l.RemindedMorningAt = Ist(16, 8);
            Assert.Null(LeadVisits.Due(l, Ist(16, 9)));
        }

        [Fact]
        public void No_reminder_right_after_the_day_was_set()
        {
            var l = Coming(16);
            l.VisitSetAt = Ist(15, 16);                       // booked at 4 pm for tomorrow: they just heard
            Assert.Null(LeadVisits.Due(l, Ist(15, 19)));
            Assert.Equal("morning", LeadVisits.Due(l, Ist(16, 8)));
        }

        [Theory]
        [InlineData("arrived")]
        [InlineData("admitted")]
        [InlineData("lost")]
        public void No_reminder_once_they_came_or_said_no(string status)
        {
            var l = Coming(16);
            l.Status = status;
            Assert.Null(LeadVisits.Due(l, Ist(16, 8)));
        }

        [Fact]
        public void No_reminder_after_stop()
        {
            var l = Coming(16);
            l.OptOut = true;
            Assert.Null(LeadVisits.Due(l, Ist(15, 19)));
        }

        [Fact]
        public void Day_and_time_words()
        {
            var today = new DateOnly(2026, 12, 15);
            Assert.Equal("आज, 15 दिसंबर", LeadVisits.DayText(today, today));
            Assert.Equal("कल, 16 दिसंबर", LeadVisits.DayText(today.AddDays(1), today));
            Assert.Equal("सुबह 10 से शाम 4", LeadVisits.TimeText(null, null));
            Assert.Equal("11:30", LeadVisits.TimeText("11:30", null));
        }

        [Theory]
        [InlineData("Mohammad Rizwi", "Mohammad")]
        [InlineData("aliasger2673", "जी")]
        [InlineData("+919199799294", "जी")]
        [InlineData("nakidrazan@gmail.com", "जी")]
        public void Greets_with_a_real_first_name_only(string name, string expected) => Assert.Equal(expected, LeadVisits.FirstName(name));
    }
}
