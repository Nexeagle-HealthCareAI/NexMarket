using System;
using System.Collections.Generic;
using SeemanchalOutreach.Api;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Chat labels and notes, which chats need a reply, and when a call back is due.</summary>
    public class ChatWorkTests
    {
        // 21 Dec 2026, 3 pm IST.
        private static readonly DateTime Now = new(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);
        private static DateTime Ist(int day, int h, int m = 0) => new DateTime(2026, 12, day, h, m, 0, DateTimeKind.Utc) - IstClock.Offset;

        private static WaConversation Conv(string? labels = null) => new() { Phone = "919000000001", Name = "Test", LeadId = Guid.NewGuid(), LastInboundAt = Now.AddMinutes(-2), Labels = labels };
        private static WaMessage In(string text, double minsAgo) => new() { Direction = "in", Type = "text", Text = text, Source = "in", CreatedAt = Now.AddMinutes(-minsAgo) };
        private static WaMessage Out(string text, double minsAgo, string source, string? by = null) => new() { Direction = "out", Text = text, Source = source, SentBy = by, Status = "sent", CreatedAt = Now.AddMinutes(-minsAgo) };

        [Theory]
        [InlineData("Waiting Day", "waiting-day")]
        [InlineData(" intro_sent ", "intro-sent")]
        [InlineData("red--flag!", "red-flag")]
        [InlineData("   ", null)]
        [InlineData("किशनगंज", null)]
        public void Labels_are_cleaned(string raw, string? clean) => Assert.Equal(clean, ChatLabels.Clean(raw));

        [Fact]
        public void Labels_add_and_remove_without_repeats()
        {
            var s = ChatLabels.Apply("intro-sent,waiting-day", null, new[] { "Booked", "intro-sent" }, new[] { "waiting-day" });
            Assert.Equal("intro-sent,booked", s);
            Assert.Null(ChatLabels.Apply(s, Array.Empty<string>(), null, null));
            Assert.True(ChatLabels.Has("a,team-only", ChatLabels.TeamOnly));
            Assert.False(ChatLabels.Has("team-only-not", ChatLabels.TeamOnly));
        }

        [Fact]
        public void Note_lines_are_dated_and_kept_short()
        {
            var n = ChatLabels.AppendNote(null, "Wants Friday in Kishanganj", "Claude", Now);
            Assert.Equal("21 Dec Claude: Wants Friday in Kishanganj", n);
            var many = n;
            for (var i = 0; i < 40; i++) many = ChatLabels.AppendNote(many, new string('x', 80) + i, "Rohit", Now);
            Assert.True(many.Length <= ChatLabels.MaxNotes);
            Assert.EndsWith("39", many);
            Assert.DoesNotContain("Kishanganj", many);
        }

        [Fact]
        public void Team_only_keeps_Claude_out_but_still_needs_a_reply()
        {
            var m = new List<WaMessage> { In("Fees kitna hai", 3) };
            Assert.Equal("team only", ClaudeDesk.WhySkip(Conv("team-only"), m, null, false, new ClaudeDeskSettings { Mode = "on" }, 0, Now));
            Assert.Null(NeedsReply.Why(Conv("team-only"), m, null, false, Now));
        }

        [Fact]
        public void Needs_reply_counts_the_greeting_as_no_answer()
        {
            var m = new List<WaMessage> { In("Doctor kab baithte hain", 10), Out("Namaste! Aap ...", 10, "auto") };
            Assert.Null(NeedsReply.Why(Conv(), m, null, false, Now));
        }

        [Fact]
        public void Needs_reply_includes_a_message_that_just_came_in() =>
            Assert.Null(NeedsReply.Why(Conv(), new List<WaMessage> { In("Hello", 0.05) }, null, false, Now));

        [Fact]
        public void Needs_reply_includes_overnight_messages()
        {
            var night = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc); // 11:30 pm IST
            var c = new WaConversation { Phone = "919000000002", LeadId = Guid.NewGuid(), LastInboundAt = night.AddHours(-2) };
            var m = new List<WaMessage> { new() { Direction = "in", Type = "text", Text = "Appointment chahiye", Source = "in", CreatedAt = night.AddHours(-2) } };
            Assert.Null(NeedsReply.Why(c, m, null, false, night));
        }

        [Fact]
        public void Needs_reply_leaves_out_answered_staff_bot_and_thanks()
        {
            Assert.Equal("already answered", NeedsReply.Why(Conv(), new List<WaMessage> { In("Hi", 10), Out("Ji boliye", 5, "inbox", "ADM-1001") }, null, false, Now));
            Assert.Equal("staff", NeedsReply.Why(Conv(), new List<WaMessage> { In("Hi", 30), Out("Ji", 10, "inbox", "ADM-1001"), In("Kab", 2) }, null, false, Now));
            Assert.Equal("booking", NeedsReply.Why(Conv(), new List<WaMessage> { In("Rahul 45", 2) }, null, true, Now));
            Assert.Equal("only thanks", NeedsReply.Why(Conv(), new List<WaMessage> { In("Fees?", 60), Out("₹500", 45, "inbox", "ADM-1001"), In("ok", 2) }, null, false, Now));
            var doctor = Conv(); doctor.Phone = "919588321859";
            Assert.Equal("doctor's chat", NeedsReply.Why(doctor, new List<WaMessage> { In("ok", 2) }, "919588321859", false, Now));
        }

        [Fact]
        public void Needs_reply_has_no_daily_or_chat_limits()
        {
            var m = new List<WaMessage>();
            for (var i = 0; i < 12; i++) { m.Add(In("q" + i, 100 - i * 8)); m.Add(Out("a" + i, 99 - i * 8, "ai", ClaudeDesk.By)); }
            m.Add(In("Aur ek baat", 1));
            Assert.Null(NeedsReply.Why(Conv(), m, null, false, Now));
        }

        [Fact]
        public void Call_back_is_two_hours_later_in_calling_hours() =>
            Assert.Equal(Ist(21, 17), CallbackRules.DefaultDue(Ist(21, 15)));

        [Fact]
        public void Call_back_up_to_seven_pm_stays_today() =>
            Assert.Equal(Ist(21, 19), CallbackRules.DefaultDue(Ist(21, 17)));

        [Fact]
        public void Late_evening_call_back_is_next_morning() =>
            Assert.Equal(Ist(22, 10), CallbackRules.DefaultDue(Ist(21, 18, 30)));

        [Fact]
        public void Early_morning_call_back_is_ten_the_same_day() =>
            Assert.Equal(Ist(22, 10), CallbackRules.DefaultDue(Ist(22, 6)));

        [Fact]
        public void Calling_hours_are_nine_to_eight()
        {
            Assert.False(CallbackRules.CallingHours(Ist(21, 8, 59)));
            Assert.True(CallbackRules.CallingHours(Ist(21, 9)));
            Assert.True(CallbackRules.CallingHours(Ist(21, 19, 59)));
            Assert.False(CallbackRules.CallingHours(Ist(21, 20)));
        }

        [Fact]
        public void Desk_tools_include_notes_and_the_call_flag()
        {
            var tools = ClaudeDesk.Tools(false).ToJsonString();
            Assert.Contains("\"note_chat\"", tools);
            Assert.Contains("\"call\"", tools);
        }
    }
}
