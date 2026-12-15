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
    }
}
