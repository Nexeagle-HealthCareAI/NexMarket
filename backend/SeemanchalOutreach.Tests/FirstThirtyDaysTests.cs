using System.Linq;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The first-30-days rules: the NMC block before publishing, WhatsApp cost, reminder replies, consent kinds.</summary>
    public class FirstThirtyDaysTests
    {
        [Theory]
        [InlineData("Dr Noori is the best urologist in Purnia.")]
        [InlineData("100% cure for kidney stones, guaranteed.")]
        [InlineData("पथरी का पक्का इलाज।")]
        [InlineData("Take 5 mg tablet daily.")]
        [InlineData("Flat 20% off on surgery this week.")]
        public void Nmc_block_stops_clear_breaks(string text) => Assert.NotNull(ComplianceCheck.Blocker(text));

        [Theory]
        [InlineData("Dr Noori sees kidney stones and prostate problems. OPD consultation ₹500, every day 10 am to 4 pm.")]
        [InlineData("डॉ. नूरी पथरी और प्रोस्टेट की तकलीफ़ देखते हैं।")]
        [InlineData("")]
        public void Nmc_block_lets_plain_information_through(string text) => Assert.Null(ComplianceCheck.Blocker(text));

        [Fact]
        public void Nmc_block_names_the_sentence()
        {
            var msg = ComplianceCheck.Blocker("Come to OPD on Friday. We are number one in Bihar.")!;
            Assert.Contains("number one in Bihar", msg);
            Assert.DoesNotContain("Come to OPD", msg);
        }

        [Fact]
        public void WhatsApp_cost_counts_by_category()
        {
            var r = WhatsAppCost.Count(new[]
            {
                ("template", (string?)"nx_wishes", true),          // marketing
                ("template", (string?)"nx_appointment_confirm", false), // utility
                ("template", (string?)"some_offer", true),         // unknown, broadcast → marketing
                ("template", (string?)"some_notice", false),       // unknown, one to one → utility
                ("text", (string?)null, false),                    // reply in the window → free
            });
            Assert.Equal(2, r.Marketing);
            Assert.Equal(2, r.Utility);
            Assert.Equal(1, r.Free);
            Assert.Equal(System.Math.Round(2 * WhatsAppCost.Marketing, 2) + System.Math.Round(2 * WhatsAppCost.Utility, 2), r.Cost);
        }

        [Theory]
        [InlineData("हाँ आ रहे हैं", "yes")]
        [InlineData("ok", "yes")]
        [InlineData("Haan kal aayenge", "yes")]
        [InlineData("nahi aa payenge, Monday ko", "no")]
        [InlineData("दिन बदल दीजिए", "no")]
        [InlineData("fees kitna hai?", "other")]
        [InlineData("", "none")]
        public void Reminder_reply_is_read(string text, string answer) => Assert.Equal(answer, ReminderReplies.AnswerOf(text));

        [Fact]
        public void Consent_kinds_cover_whatsapp_marketing_and_sharing()
        {
            var keys = Consents.Kinds.Select(k => k.Key).ToList();
            Assert.Contains("whatsapp", keys);
            Assert.Contains("marketing", keys);
            Assert.Contains("share", keys);
        }
    }
}
