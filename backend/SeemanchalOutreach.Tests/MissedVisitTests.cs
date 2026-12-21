using System;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The missed-visit message, the Kishanganj OPD, and moving a missed 1HMS booking.</summary>
    public class MissedVisitTests
    {
        // 21 Dec 2026, 11:00 am IST.
        private static readonly DateTime Morning = new(2026, 12, 21, 5, 30, 0, DateTimeKind.Utc);
        private static Lead L(string day, string status = "appointment") => new() { Name = "Rahul Kumar", Phone = "919000000001", Status = status, VisitOn = DateOnly.Parse(day) };

        [Fact]
        public void Goes_the_morning_after_a_missed_day() => Assert.True(LeadVisits.MissedDue(L("2026-12-20"), Morning, false));

        [Fact]
        public void Not_for_people_who_came_or_were_already_told()
        {
            Assert.False(LeadVisits.MissedDue(L("2026-12-20", "arrived"), Morning, false));
            Assert.False(LeadVisits.MissedDue(L("2026-12-20"), Morning, true));
            var opted = L("2026-12-20"); opted.OptOut = true;
            Assert.False(LeadVisits.MissedDue(opted, Morning, false));
        }

        [Fact]
        public void Not_for_today_or_long_ago_or_outside_the_morning()
        {
            Assert.False(LeadVisits.MissedDue(L("2026-12-21"), Morning, false));
            Assert.False(LeadVisits.MissedDue(L("2026-12-10"), Morning, false));
            Assert.False(LeadVisits.MissedDue(L("2026-12-20"), Morning.AddHours(5), false));
        }

        [Theory]
        [InlineData("CHECKED_IN", true)]
        [InlineData("COMPLETED", true)]
        [InlineData("PRE_APPOINTMENT", false)]
        [InlineData("CANCELLED", false)]
        [InlineData("NO_SHOW", false)]
        [InlineData(null, false)]
        public void Hms_says_whether_they_came(string? status, bool seen) => Assert.Equal(seen, HmsService.Seen(status));

        [Fact]
        public void Kishanganj_visits_are_known()
        {
            Assert.True(LeadVisits.IsKishanganj(LeadVisits.KishanganjDoctor));
            Assert.False(LeadVisits.IsKishanganj("Dr. Md Taquedis Noori"));
        }

        [Theory]
        [InlineData("📅 नया दिन चुनें")]
        [InlineData("Naya din chunein")]
        public void The_missed_visit_button_starts_booking(string text) => Assert.True(WaBookingBot.IsStartText(text));
    }
}
