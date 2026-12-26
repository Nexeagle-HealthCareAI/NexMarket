using System;
using System.Linq;
using SeemanchalOutreach.Api.Controllers;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>The evening feedback question after a visit and its three answers.</summary>
    public class VisitFeedbackTests
    {
        [Theory]
        [InlineData("अच्छा रहा", "good")]
        [InlineData("ठीक था", "okay")]
        [InlineData("अच्छा नहीं", "bad")]
        [InlineData(" Achha nahi ", "bad")]
        [InlineData("theek tha", "okay")]
        [InlineData("Good!", "good")]
        public void Reads_the_buttons_and_the_same_words_typed(string text, string key) => Assert.Equal(key, VisitFeedback.AnswerOf(text));

        [Theory]
        [InlineData("")]
        [InlineData("Doctor sahab kal milenge kya?")]
        [InlineData("पेशाब में जलन हो रही है, अच्छा नहीं लग रहा")]
        public void Anything_else_is_not_an_answer(string text) => Assert.Null(VisitFeedback.AnswerOf(text));

        [Fact]
        public void Every_answer_gets_the_review_link_alike()
        {
            const string link = "https://g.page/r/example/review";
            foreach (var key in new[] { "good", "okay", "bad" }) Assert.Contains(link, VisitFeedback.ReplyText(key, link));
            Assert.Contains("कॉल", VisitFeedback.ReplyText("bad", link));
            Assert.DoesNotContain("http", VisitFeedback.ReplyText("good", null));
        }

        [Fact]
        public void Asks_only_between_7_and_9_pm_india_time()
        {
            Assert.True(VisitFeedback.InWindow(new DateTime(2026, 12, 27, 13, 45, 0, DateTimeKind.Utc)));  // 7:15 pm IST
            Assert.False(VisitFeedback.InWindow(new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc)));  // 5:30 pm IST
            Assert.False(VisitFeedback.InWindow(new DateTime(2026, 12, 27, 15, 45, 0, DateTimeKind.Utc))); // 9:15 pm IST
        }

        [Fact]
        public void The_template_has_the_three_answers_as_buttons()
        {
            var t = WhatsAppTemplatesController.Pack("Glisan Akbari Hospital").Single(p => p.Use == VisitFeedback.Use).T;
            Assert.Equal(VisitFeedback.Answers.Select(a => a.Label), t.Buttons!.Select(b => b.Text));
            Assert.Contains("{{1}}", t.Body);
        }
    }
}
