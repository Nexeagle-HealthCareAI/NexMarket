using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>All contacts → Scratch report: numbers, districts and what is kept out.</summary>
    public class ScratchReportTests
    {
        [Theory]
        [InlineData("9876543210", "919876543210")]
        [InlineData("+91 98765 43210", "919876543210")]
        [InlineData("09876543210", "919876543210")]
        [InlineData("06454-222333", "06454222333")]
        [InlineData("03592 222333", "03592222333")]
        public void Listed_numbers_are_kept_whole(string input, string expected) => Assert.Equal(expected, ScratchReport.Phone(input));

        [Theory]
        [InlineData("12345")]
        [InlineData("")]
        public void Part_numbers_are_refused(string input) => Assert.Null(ScratchReport.Phone(input));

        [Theory]
        [InlineData("purnea", "Purnia")]
        [InlineData("Dinajpur Uttar", "Uttar Dinajpur")]
        [InlineData("KATIHAR dist", "Katihar")]
        public void Districts_are_matched(string input, string expected) => Assert.Equal(expected, ScratchReport.District(input));

        [Fact]
        public void A_district_outside_the_report_is_not_matched() => Assert.Null(ScratchReport.District("Siliguri"));

        [Theory]
        [InlineData("Facebook post", null)]
        [InlineData("Justdial", "https://www.facebook.com/someone")]
        [InlineData("WhatsApp group", null)]
        [InlineData("Truecaller", null)]
        public void Personal_sources_are_kept_out(string source, string? url) => Assert.NotNull(ScratchReport.Refuse("Some Name", "pharmacy", source, url));

        [Fact]
        public void A_business_listing_goes_in() => Assert.Null(ScratchReport.Refuse("Sample Medical Hall", "pharmacy", "Justdial", "https://www.justdial.com/x"));
    }
}
