using System;
using System.Collections.Generic;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Claude on the WhatsApp desk: when it answers, when it keeps out, and what it may send.</summary>
    public class ClaudeDeskTests
    {
        // 21 Dec 2026, 3 pm IST.
        private static readonly DateTime Now = new(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);
        private static readonly ClaudeDeskSettings On = new() { Mode = "on" };

        private static WaConversation Conv(DateTime? lastIn = null) => new() { Phone = "919000000001", Name = "Test", LeadId = Guid.NewGuid(), LastInboundAt = lastIn ?? Now.AddMinutes(-2) };
        private static WaMessage In(string text, double minsAgo, string type = "text") => new() { Direction = "in", Type = type, Text = text, Source = "in", CreatedAt = Now.AddMinutes(-minsAgo) };
        private static WaMessage Out(string text, double minsAgo, string source, string? by = null) => new() { Direction = "out", Text = text, Source = source, SentBy = by, Status = "sent", CreatedAt = Now.AddMinutes(-minsAgo) };

        private static string? Why(WaConversation c, List<WaMessage> m, bool booking = false, int today = 0, string? doctor = "919588321859", ClaudeDeskSettings? s = null, DateTime? now = null)
            => ClaudeDesk.WhySkip(c, m, doctor, booking, s ?? On, today, now ?? Now);

        [Fact]
        public void New_question_after_the_greeting_is_answered()
        {
            var m = new List<WaMessage> { In("Fees kitna hai", 2), Out("Namaste! Aap ...", 2, "auto") };
            Assert.Null(Why(Conv(), m));
        }

        [Fact]
        public void Waits_for_the_head_start() =>
            Assert.Equal("wait", Why(Conv(Now.AddSeconds(-10)), new List<WaMessage> { In("Hi", 10.0 / 60) }));

        [Fact]
        public void Keeps_out_while_staff_are_talking()
        {
            var m = new List<WaMessage> { In("Hello", 30), Out("Ji boliye", 10, "inbox", "ADM-1001"), In("Kab aana hai", 2) };
            Assert.Equal("staff", Why(Conv(), m));
        }

        [Fact]
        public void Answers_once_staff_have_been_quiet()
        {
            var m = new List<WaMessage> { In("Hello", 60), Out("Ji boliye", 40, "inbox", "ADM-1001"), In("Kab aana hai", 2) };
            Assert.Null(Why(Conv(), m));
        }

        [Fact]
        public void Never_answers_twice()
        {
            var m = new List<WaMessage> { In("Hello", 5), Out("Namaste ji", 3, "ai", ClaudeDesk.By) };
            Assert.Equal("already answered", Why(Conv(), m));
        }

        [Fact]
        public void Leaves_the_booking_chat_to_the_bot() =>
            Assert.Equal("booking", Why(Conv(), new List<WaMessage> { In("Rahul 45 male kal", 2) }, booking: true));

        [Fact]
        public void Skips_the_doctor_partners_and_opt_outs()
        {
            var m = new List<WaMessage> { In("Hello", 2) };
            var doc = Conv(); doc.Phone = "919588321859";
            Assert.Equal("doctor's chat", Why(doc, m));
            var partner = Conv(); partner.LeadId = null; partner.PartnerClientId = "P-1";
            Assert.Equal("partner", Why(partner, m));
            var opted = Conv(); opted.OptOut = true;
            Assert.Equal("opted out", Why(opted, m));
        }

        [Fact]
        public void Only_thanks_after_an_answer_needs_nothing()
        {
            var m = new List<WaMessage> { In("Fees?", 30), Out("₹500", 20, "ai", ClaudeDesk.By), In("ok 👍", 2) };
            Assert.Equal("only thanks", Why(Conv(), m));
        }

        [Fact]
        public void Night_messages_wait_for_the_morning()
        {
            var late = new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc); // 11:30 pm IST
            var c = Conv(late.AddHours(-1));
            var m = new List<WaMessage> { new() { Direction = "in", Text = "Hello", Source = "in", CreatedAt = late.AddHours(-1) } };
            Assert.Equal("night", Why(c, m, now: late));
            Assert.True(ClaudeDesk.Transient("night"));
        }

        [Fact]
        public void Limits_stop_it()
        {
            var m = new List<WaMessage> { In("Hello", 2) };
            Assert.Equal("daily limit", Why(Conv(), m, today: 300));
            var chat = new List<WaMessage>();
            for (var i = 0; i < 8; i++) { chat.Add(In("q" + i, 200 - i * 20)); chat.Add(Out("a" + i, 199 - i * 20, "ai", ClaudeDesk.By)); }
            chat.Add(In("aur?", 2));
            Assert.Equal("chat limit", Why(Conv(), chat));
        }

        [Theory]
        [InlineData("Dr sahab ka number 9876543210 hai")]
        [InlineData("Purnia ke best doctor")]
        [InlineData("100% guarantee")]
        public void Replies_with_numbers_or_promises_are_stopped(string text) => Assert.NotNull(ClaudeDesk.Guard(text));

        [Fact]
        public void Normal_reply_passes() =>
            Assert.Null(ClaudeDesk.Guard("OPD fees ₹500 hai. Address:\nhttps://maps.google.com/maps?cid=13645019939708547450"));

        [Fact]
        public void Transcript_names_who_wrote()
        {
            var t = ClaudeDesk.Transcript(new List<WaMessage>
            {
                In("Hi", 10), Out("Namaste!", 10, "auto"), Out("Patient ka naam?", 9, "booking"), Out("Ji boliye", 8, "inbox", "ADM-1001"), Out("Namaste ji", 7, "ai", ClaudeDesk.By), In("report", 5, "image"),
            });
            Assert.Contains("person: Hi", t);
            Assert.Contains("hospital (instant greeting)", t);
            Assert.Contains("booking bot", t);
            Assert.Contains("hospital staff", t);
            Assert.Contains("assistant: Namaste ji", t);
            Assert.Contains("person [photo]", t);
        }

        [Fact]
        public void The_map_pin_is_the_hospital()
        {
            var s = new ClaudeDeskSettings();
            Assert.InRange(s.Lat, 25.7, 25.9);
            Assert.InRange(s.Lng, 87.4, 87.6);
            Assert.Contains("13645019939708547450", s.MapsUrl);
        }

        [Fact]
        public void Tools_include_documents_only_when_some_are_allowed()
        {
            Assert.DoesNotContain("send_document", ClaudeDesk.Tools(false).ToJsonString());
            Assert.Contains("send_document", ClaudeDesk.Tools(true).ToJsonString());
            Assert.Contains("send_location", ClaudeDesk.Tools(false).ToJsonString());
        }
    }
}
