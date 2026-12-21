using System;
using System.Collections.Generic;
using SeemanchalOutreach.Api;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>How often the doctor is alerted about one patient, and the checks before a visit is booked in one go.</summary>
    public class BookingAndAlertTests
    {
        // 22 Dec 2026, 3 pm IST (a Tuesday).
        private static readonly DateTime Now = new(2026, 12, 22, 9, 30, 0, DateTimeKind.Utc);
        private static AlertKinds.Sent At(double hoursAgo, string kind) => new(Now.AddHours(-hoursAgo), kind);
        private static string? Why(string kind, bool force, params AlertKinds.Sent[] sent) => AlertKinds.WhyNot(kind, force, sent, Now);

        [Fact]
        public void First_alert_goes() => Assert.Null(Why(AlertKinds.New, false));

        [Fact]
        public void New_patient_alert_goes_once_in_twelve_hours()
        {
            Assert.NotNull(Why(AlertKinds.New, false, At(3, AlertKinds.New)));
            Assert.NotNull(Why(AlertKinds.New, false, At(3, AlertKinds.Booked)));
            Assert.Null(Why(AlertKinds.New, false, At(13, AlertKinds.New)));
        }

        [Fact]
        public void Booked_visit_goes_after_the_new_patient_alert_but_not_twice()
        {
            Assert.Null(Why(AlertKinds.Booked, false, At(2, AlertKinds.New)));
            Assert.NotNull(Why(AlertKinds.Booked, false, At(2, AlertKinds.New), At(1, AlertKinds.Booked)));
            Assert.Null(Why(AlertKinds.Booked, true, At(2, AlertKinds.New), At(1, AlertKinds.Booked)));
        }

        [Fact]
        public void Urgent_always_goes_up_to_its_limit()
        {
            Assert.Null(Why(AlertKinds.Urgent, false, At(1, AlertKinds.Urgent), At(1, AlertKinds.New), At(1, AlertKinds.Booked), At(1, AlertKinds.Update), At(1, AlertKinds.Complaint)));
            var six = new List<AlertKinds.Sent>();
            for (var i = 0; i < AlertKinds.UrgentPerDay; i++) six.Add(At(0.5 + i * 0.1, AlertKinds.Urgent));
            Assert.NotNull(AlertKinds.WhyNot(AlertKinds.Urgent, true, six, Now));
        }

        [Fact]
        public void Never_more_than_four_a_day_even_with_force() =>
            Assert.NotNull(Why(AlertKinds.Update, true, At(5, AlertKinds.New), At(4, AlertKinds.Booked), At(3, AlertKinds.Update), At(2, AlertKinds.Complaint)));

        [Fact]
        public void Yesterdays_alerts_dont_count_for_the_daily_limit()
        {
            // 22 Dec 3 pm IST: four alerts on 21 Dec evening, more than 12 hours ago.
            Assert.Null(Why(AlertKinds.New, false, At(20, AlertKinds.New), At(19, AlertKinds.Booked), At(18, AlertKinds.Update), At(17, AlertKinds.Complaint)));
        }

        [Theory]
        [InlineData("*📅 Visit booked*\n\n👤 Rahul", "booked")]
        [InlineData("🚨 Urgent\n👤 X", "urgent")]
        [InlineData("*⚠️ Shikayat*", "complaint")]
        [InlineData("🩺 *Naya patient*", "new")]
        [InlineData("New patient on WhatsApp: Rahul", "new")]
        public void Kind_is_read_from_the_first_line(string text, string kind) => Assert.Equal(kind, AlertKinds.Of(text));

        [Fact]
        public void Unknown_kind_counts_as_new() => Assert.Equal("new", AlertKinds.Normalize("whatever"));

        private static VisitBookingService.Input In(string date, string place = "purnia", string name = "Rahul Kumar", string? time = null) =>
            new() { Phone = "919000000001", Name = name, Date = DateOnly.Parse(date), Place = place, Time = time };
        private static readonly DateOnly Today = new(2026, 12, 22);

        [Fact]
        public void A_fine_booking_passes() => Assert.Null(VisitBookingService.Check(In("2026-12-23"), Today));

        [Fact]
        public void Kishanganj_is_fridays_only()
        {
            Assert.Null(VisitBookingService.Check(In("2026-12-25", "kishanganj"), Today));
            Assert.Contains("Friday", VisitBookingService.Check(In("2026-12-24", "kishanganj"), Today));
        }

        [Fact]
        public void Bad_bookings_are_refused_before_anything_happens()
        {
            Assert.NotNull(VisitBookingService.Check(In("2026-12-21"), Today));
            Assert.NotNull(VisitBookingService.Check(In("2027-03-01"), Today));
            Assert.NotNull(VisitBookingService.Check(In("2026-12-23", name: "R"), Today));
            Assert.NotNull(VisitBookingService.Check(In("2026-12-23", place: "patna"), Today));
            Assert.NotNull(VisitBookingService.Check(In("2026-12-23", time: "11am"), Today));
        }

        [Fact]
        public void Standard_confirmation_has_the_address_and_no_phone_number()
        {
            var s = new ClaudeDeskSettings();
            var purnia = VisitBookingService.DefaultMessage("Rahul", new DateOnly(2026, 12, 23), "11:30", false, "Dr. Md Taquedis Noori", s);
            Assert.Contains("Wednesday, 23 December 11:30 AM baje", purnia);
            Assert.Contains(s.MapsUrl, purnia);
            Assert.Null(ClaudeDesk.Guard(purnia));
            var kish = VisitBookingService.DefaultMessage("Rahul", new DateOnly(2026, 12, 25), "14:00", true, null, s);
            Assert.Contains("Sarkar Medical", kish);
            Assert.DoesNotContain(s.MapsUrl, kish);
            Assert.Null(ClaudeDesk.Guard(kish));
        }
    }
}
