using System;
using System.Linq;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Follow-up dates, the recall message two days before, and the operation steps.</summary>
    public class FollowUpTests
    {
        // 27 Dec 2026, 7:00 pm IST.
        private static readonly DateTime Evening = new(2026, 12, 27, 13, 30, 0, DateTimeKind.Utc);
        private static Lead L(string due, string setUtc = "2026-12-20T05:00:00Z") => new()
        {
            Name = "Abdul Basir", Phone = "919000000001", Status = "arrived",
            FollowUpOn = DateOnly.Parse(due), FollowUpSetAt = DateTime.Parse(setUtc).ToUniversalTime(),
        };

        [Fact]
        public void Recall_goes_in_the_evening_up_to_two_days_before()
        {
            Assert.True(FollowUps.Due(L("2026-12-29"), Evening));
            Assert.True(FollowUps.Due(L("2026-12-27"), Evening));
            Assert.False(FollowUps.Due(L("2026-12-30"), Evening));
            Assert.False(FollowUps.Due(L("2026-12-26"), Evening));
            Assert.False(FollowUps.Due(L("2026-12-29"), Evening.AddHours(-4)));
        }

        [Fact]
        public void Not_once_sent_booked_stopped_or_just_set()
        {
            var sent = L("2026-12-29"); sent.RecallSentAt = Evening.AddDays(-1);
            Assert.False(FollowUps.Due(sent, Evening));
            var booked = L("2026-12-29"); booked.VisitOn = DateOnly.Parse("2026-12-28");
            Assert.False(FollowUps.Due(booked, Evening));
            var opted = L("2026-12-29"); opted.OptOut = true;
            Assert.False(FollowUps.Due(opted, Evening));
            Assert.False(FollowUps.Due(L("2026-12-29", "2026-12-27T12:00:00Z"), Evening));
        }

        [Fact]
        public void An_old_visit_day_does_not_count_as_booked()
        {
            var l = L("2026-12-29"); l.VisitOn = DateOnly.Parse("2026-12-15");
            Assert.False(FollowUps.Booked(l));
        }

        [Theory]
        [InlineData("अभी नहीं", true)]
        [InlineData("Abhi nahi", true)]
        [InlineData("abhi nahi aa sakte, agle hafte", false)]
        public void Not_now_is_the_button_or_the_same_words(string text, bool yes) => Assert.Equal(yes, FollowUps.IsNotNow(text));

        [Fact]
        public void Pick_a_day_starts_the_booking_chat() => Assert.True(WaBookingBot.IsStartText(FollowUps.PickDayLabel));

        [Fact]
        public void The_template_never_names_the_problem_and_has_both_buttons()
        {
            var t = WhatsAppTemplatesController.Pack("Glisan Akbari Hospital").Single(p => p.Use == FollowUps.Use).T;
            Assert.Equal(new[] { FollowUps.PickDayLabel, FollowUps.NotNowLabel }, t.Buttons!.Select(b => b.Text));
            Assert.Equal(3, t.Examples!.Count);
        }

        [Fact]
        public void Steps_are_checked()
        {
            Assert.True(FollowUps.IsStage("estimate"));
            Assert.False(FollowUps.IsStage("maybe"));
        }
    
        /// <summary>Meta refuses a button with a variable, a newline, an emoji or formatting characters (nx_follow_up was refused for its 📅).</summary>
        [Fact]
        public void Pack_buttons_are_plain_text()
        {
            foreach (var (t, _) in WhatsAppTemplatesController.Pack("Glisan Akbari Hospital"))
                foreach (var b in t.Buttons ?? new())
                    Assert.Matches(@"^[\p{L}\p{M}\p{N} .,?!'’-]{1,25}$", b.Text ?? "");
        }

        /// <summary>The doctor is every template's headline; the hospital only names the place.</summary>
        [Fact]
        public void Pack_puts_the_doctor_on_top()
        {
            var names = new PracticeProfile { DoctorName = "Dr Md Taquedis Noori", DoctorTitle = "MCh Urologist", HospitalName = "Glisan Akbari Super Speciality Hospital" };
            var pack = WhatsAppTemplatesController.Pack("Glisan Akbari Super Speciality Hospital", names);
            foreach (var (t, _) in pack)
            {
                Assert.Equal("Dr Md Taquedis Noori, MCh Urologist", t.Header);
                Assert.True(t.Header!.Length <= 60);
            }
            var feedback = pack.Single(p => p.T.Name == "nx_visit_feedback").T.Body;
            Assert.Contains("Dr Md Taquedis Noori से मिलने आने", feedback);
            Assert.DoesNotContain("Glisan", feedback);
            Assert.EndsWith("Dr Md Taquedis Noori की टीम", pack.Single(p => p.T.Name == "nx_follow_up").T.Body);
            // Without a doctor's name, the hospital stays the headline.
            Assert.All(WhatsAppTemplatesController.Pack("City Hospital"), p => Assert.Equal("City Hospital", p.T.Header));
        }
    }

}
