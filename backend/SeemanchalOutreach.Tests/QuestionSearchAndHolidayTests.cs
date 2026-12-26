using System;
using System.Linq;
using System.Text.Json;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Long and question-style searches, and holiday hours on the Google listing.</summary>
    public class QuestionSearchAndHolidayTests
    {
        [Theory]
        [InlineData("how to remove kidney stone without surgery", "question")]
        [InlineData("pathri kaise nikale", "question")]
        [InlineData("urine me jalan ko english mein kya kahate hain", "question")]
        [InlineData("पथरी के लक्षण क्या है", "question")]
        [InlineData("can kidney stone cause back pain", "question")]
        [InlineData("is it safe?", "question")]
        [InlineData("peshab me jalan in english", "long")]
        [InlineData("kidney stone symptoms in women", "long")]
        [InlineData("venous leak embolization near me", "long")]
        public void Finds_question_and_long_searches(string q, string kind) => Assert.Equal(kind, SeoQuestions.KindOf(q));

        [Theory]
        [InlineData("urologist purnia")]
        [InlineData("kidney stone starting symptoms")]
        [InlineData("dr. md taquedis noori, mch urologist purnia reviews")]
        [InlineData("stone is")]
        [InlineData("best urology near me purnia")]
        [InlineData("top urologist near me purnia")]
        [InlineData("andrologist near me for male")]
        public void Leaves_out_short_and_name_searches(string q) => Assert.Null(SeoQuestions.KindOf(q));

        [Theory]
        [InlineData("how to remove kidney stone", "English")]
        [InlineData("best urologist near me", "English")]
        [InlineData("peshab me jalan in english", "Hinglish")]
        [InlineData("pathri kaise nikale", "Hinglish")]
        [InlineData("महिलाओं में पथरी के लक्षण", "Hindi")]
        [InlineData("কিডনিতে পাথর কেন হয়", "Bengali")]
        public void Names_the_language(string q, string lang) => Assert.Equal(lang, SeoQuestions.LanguageOf(q));

        [Theory]
        [InlineData("pathri hone ke lakshan", "Kidney stone")]
        [InlineData("prostate badhne ke lakshan", "Prostate")]
        [InlineData("peshab me jalan in english", "Urine and burning")]
        [InlineData("urologist or nephrologist which is better", "Finding a doctor")]
        [InlineData("best neurologist near me purnia", "Other departments")]
        [InlineData("what is the weather", "Other")]
        public void Puts_each_search_under_a_topic(string q, string topic) => Assert.Equal(topic, SeoQuestions.TopicOf(q));

        [Fact]
        public void Matches_a_search_to_the_heading_that_answers_it()
        {
            var headings = new[] { "Kidney stone symptoms in women", "When to see a urologist", "Pathri ke lakshan" };
            Assert.Equal("Kidney stone symptoms in women", SeoQuestions.AnsweringHeading("kidney stone symptoms in women", headings));
            Assert.Equal("Pathri ke lakshan", SeoQuestions.AnsweringHeading("pathar ke lakshan kya hai", headings));
            Assert.Null(SeoQuestions.AnsweringHeading("how much does prostate surgery cost", headings));
        }

        [Fact]
        public void Crawl_keeps_headings_and_faq_questions()
        {
            var html = "<html><head><title>T</title><script type=\"application/ld+json\">{\"@type\":\"FAQPage\",\"mainEntity\":[{\"@type\":\"Question\",\"name\":\"Can medicine remove a kidney stone?\",\"acceptedAnswer\":{\"@type\":\"Answer\",\"text\":\"…\"}}]}</script></head>"
                + "<body><h1>Stones</h1><h2>When to see a <em>urologist</em></h2><h3>Pathri ke lakshan</h3></body></html>";
            var p = SeoEngine.Parse("/blogs/x", html, "example.in");
            Assert.Contains("Can medicine remove a kidney stone?", p.Headings);
            Assert.Contains("When to see a urologist", p.Headings);
            Assert.Contains("Pathri ke lakshan", p.Headings);
        }

        [Fact]
        public void Lists_coming_national_holidays()
        {
            var list = Holidays.Upcoming(new DateOnly(2026, 12, 26), 60);
            Assert.Single(list);
            Assert.Equal(new DateOnly(2027, 1, 26), list[0].Date);
            Assert.Empty(Holidays.Upcoming(new DateOnly(2027, 3, 1), 60));
            Assert.Equal(2, Holidays.Upcoming(new DateOnly(2027, 8, 10), 60).Count);
        }

        [Fact]
        public void Reads_holiday_hours_from_google()
        {
            using var d = JsonDocument.Parse("{\"specialHours\":{\"specialHourPeriods\":[" +
                "{\"startDate\":{\"year\":2027,\"month\":1,\"day\":26},\"openTime\":{\"hours\":10},\"closeTime\":{\"hours\":16}}," +
                "{\"startDate\":{\"year\":2027,\"month\":3,\"day\":21},\"endDate\":{\"year\":2027,\"month\":3,\"day\":22},\"closed\":true}]}}");
            var s = SeoListing.SpecialOf(d.RootElement);
            Assert.Equal(3, s.Count);
            Assert.Equal(new SpecialDay("2027-01-26", false, "10:00", "16:00"), s[0]);
            Assert.True(s[1].Closed && s[2].Closed && s[2].Date == "2027-03-22");
        }

        private static ListingSnapshot Snap() => new() { At = DateTime.UtcNow, Title = "Dr Md Taquedis Noori" };
        private static ListingCheck Check(ListingSnapshot s) => SeoListing.Checks(s, null, new DateOnly(2026, 12, 26)).Single(c => c.Key == "holidays");

        [Fact]
        public void Holiday_check_wants_the_opd_open_on_national_holidays()
        {
            var none = Check(Snap());
            Assert.False(none.Ok);
            Assert.Contains("Republic Day", none.Detail);
            Assert.Contains("open 10 am to 4 pm", none.Fix);

            var closed = Snap(); closed.SpecialHours.Add(new SpecialDay("2027-01-26", true, null, null));
            Assert.False(Check(closed).Ok);
            Assert.Contains("says closed", Check(closed).Fix);

            var open = Snap(); open.SpecialHours.Add(new SpecialDay("2027-01-26", false, "10:00", "16:00"));
            Assert.True(Check(open).Ok);
        }

        [Fact]
        public void No_holiday_check_without_a_holiday_soon() =>
            Assert.DoesNotContain(SeoListing.Checks(Snap(), null, new DateOnly(2027, 3, 1)), c => c.Key == "holidays");

        [Fact]
        public void Holiday_hours_proposals_are_checked()
        {
            var soon = AttendanceService.TodayIst.AddDays(20).ToString("yyyy-MM-dd");
            Assert.Null(SeoListingEdits.Validate(new ListingEdit { Field = "holidays", Dates = { soon }, Open = "10:00", Close = "16:00" }));
            Assert.Null(SeoListingEdits.Validate(new ListingEdit { Field = "holidays", Dates = { soon }, Closed = true }));
            Assert.NotNull(SeoListingEdits.Validate(new ListingEdit { Field = "holidays", Dates = { "26-01-2027" }, Open = "10:00", Close = "16:00" }));
            Assert.NotNull(SeoListingEdits.Validate(new ListingEdit { Field = "holidays", Dates = { "2020-01-26" }, Open = "10:00", Close = "16:00" }));
            Assert.NotNull(SeoListingEdits.Validate(new ListingEdit { Field = "holidays", Dates = { soon }, Open = "16:00", Close = "10:00" }));
            Assert.NotNull(SeoListingEdits.Validate(new ListingEdit { Field = "holidays" }));
        }
    }
}
