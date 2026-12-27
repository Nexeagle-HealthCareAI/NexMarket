using System;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>WhatsApp → booking chat: reading the day, age, sex and name people type.</summary>
    public class WaBookingTests
    {
        private static readonly DateOnly Today = new(2026, 12, 15);

        [Theory]
        [InlineData("aaj", "2026-12-15")]
        [InlineData("kal", "2026-12-16")]
        [InlineData("parso", "2026-12-17")]
        [InlineData("18", "2026-12-18")]
        [InlineData("18 dec", "2026-12-18")]
        [InlineData("3/1", "2027-01-03")]
        public void Days_are_read(string text, string expected) => Assert.Equal(expected, WaBookingBot.ParseDay(text, Today)?.ToString("yyyy-MM-dd"));

        [Theory]
        [InlineData("40")]
        [InlineData("jaldi")]
        public void Unclear_days_are_asked_again(string text) => Assert.Null(WaBookingBot.ParseDay(text, Today));

        [Theory]
        [InlineData("45 male", 45, "M")]
        [InlineData("female 32", 32, "F")]
        [InlineData("mahila", null, "F")]
        [InlineData("45", 45, null)]
        public void Age_and_sex_are_read(string text, int? age, string? sex) => Assert.Equal((age, sex), WaBookingBot.ParseAgeSex(text));

        [Theory]
        [InlineData("mera naam Rahul Kumar hai", "Rahul Kumar")]
        [InlineData("Md Akash", "Md Akash")]
        [InlineData("सलमा खातून", "सलमा खातून")]
        public void Names_are_cleaned(string text, string expected) => Assert.Equal(expected, WaBookingBot.CleanName(text));

        [Theory]
        [InlineData("Rahul?")]
        [InlineData("+919609926820")]
        [InlineData("A")]
        public void Not_names(string text) => Assert.Null(WaBookingBot.CleanName(text));
    

        [Theory]
        [InlineData("Rahul Kumar, 45, male, kal", "Rahul Kumar", 45, "M", "2026-12-16")]
        [InlineData("salma khatoon 38 mahila 18 dec pathri", "Salma Khatoon", 38, "F", "2026-12-18")]
        [InlineData("mera naam Tabrez Alam hai, umar 52 saal, purush, shukravar ko aana hai", "Tabrez Alam", 52, "M", "2026-12-18")]
        [InlineData("सलमा खातून 40 महिला कल", "सलमा खातून", 40, "F", "2026-12-16")]
        [InlineData("45 male", null, 45, "M", null)]
        [InlineData("kal", null, null, null, "2026-12-16")]
        public void One_message_gives_all_details(string text, string? name, int? age, string? sex, string? day)
        {
            var d = WaBookingBot.ReadDetails(text, Today);
            Assert.Equal((name, age, sex, day), (d.Name, d.Age, d.Sex, d.Day?.ToString("yyyy-MM-dd")));
        }

        [Fact]
        public void Team_can_fix_the_day() => Assert.True(WaBookingBot.ReadDetails("Rizwan, 60, male, team bataye", Today).AnyDay);
    
        // Three real chats where the bot took a sentence for the patient's name.
        [Fact]
        public void A_place_and_a_day_are_not_a_name()
        {
            var d = WaBookingBot.ReadDetails("Kishanganj mein is Friday ko", Today);
            Assert.Null(d.Name);
            Assert.Equal(new DateOnly(2026, 12, 18), d.Day);
            Assert.True(d.KishanganjOpd);
            Assert.Equal("Kishanganj", d.Town);
        }

        [Fact]
        public void Male_in_Hindi_is_not_a_name()
        {
            var d = WaBookingBot.ReadDetails("लड़का मेल", Today);
            Assert.Null(d.Name);
            Assert.Equal("M", d.Sex);
        }

        [Theory]
        [InlineData("Fees kitna hai")]
        [InlineData("Dr sahab kab milenge")]
        [InlineData("नमस्ते, मुझे डॉ. नूरी से अपॉइंटमेंट चाहिए।")]
        [InlineData("फीस कितना है")]
        public void A_question_is_not_a_name(string text)
        {
            var d = WaBookingBot.ReadDetails(text, Today);
            Assert.Null(d.Name);
            Assert.True(d.NotAnAnswer);
        }

        [Fact]
        public void A_home_town_is_kept_apart_from_the_name()
        {
            var d = WaBookingBot.ReadDetails("Abdul Basir, 80, male, Bahadurganj, kal", Today);
            Assert.Equal("Abdul Basir", d.Name);
            Assert.Equal("Bahadurganj", d.Town);
            Assert.False(d.KishanganjOpd);
        }

        [Fact]
        public void Details_typed_before_the_tap_are_used()
        {
            var flow = new SeemanchalOutreach.Domain.Entities.WaBookingFlow { Phone = "916206460385" };
            WaBookingBot.TakeEarlier(flow, WaBookingBot.ReadDetails("नमस्ते, मुझे डॉ. नूरी से अपॉइंटमेंट चाहिए।", Today));
            WaBookingBot.TakeEarlier(flow, WaBookingBot.ReadDetails("Md Arshad \nSex, M\nAge, 40", Today));
            Assert.Equal("Md Arshad", flow.Name);
            Assert.Equal(40, flow.Age);
            Assert.Equal("M", flow.Sex);
            Assert.Null(flow.Day);
        }
}
}
