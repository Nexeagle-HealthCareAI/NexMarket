using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Google → Google Ads: what the draft checks catch before a campaign reaches Dr Noori or Google.</summary>
    public class GoogleAdsTests
    {
        [Theory]
        [InlineData("Best Urologist in Purnia")]
        [InlineData("No.1 Kidney Doctor")]
        [InlineData("Guaranteed stone removal")]
        [InlineData("Free consultation today")]
        [InlineData("पथरी का पक्का इलाज")]
        [InlineData("सबसे अच्छा डॉक्टर")]
        [InlineData("Consultation fee ₹300")]
        public void Banned_words_are_caught(string text) => Assert.NotNull(GoogleAdsService.BannedWhy(text));

        [Theory]
        [InlineData("MCh Urologist in Purnia")]
        [InlineData("पथरी का इलाज, पूर्णिया")]
        [InlineData("OPD Daily 10 am to 4 pm")]
        [InlineData("Kidney Stone Treatment Purnia")]
        public void Plain_words_pass(string text) => Assert.Null(GoogleAdsService.BannedWhy(text));

        [Fact]
        public void Click_codes_look_like_GA_dash_four()
        {
            Assert.True(GoogleAdsService.IsClickCode("GA-7K2M"));
            Assert.False(GoogleAdsService.IsClickCode("GGL-AD"));
            Assert.False(GoogleAdsService.IsClickCode("GA-7"));
        }

        [Fact]
        public void Terms_are_cleaned_for_keywords_and_blocks()
        {
            Assert.Equal("urologist job vacancy", GoogleAdsService.CleanTerm("  Urologist   JOB vacancy!! "));
            Assert.Equal("पथरी का डॉक्टर", GoogleAdsService.CleanTerm("पथरी का डॉक्टर"));
            Assert.Null(GoogleAdsService.CleanTerm("a"));
        }

        [Fact]
        public void Latin_and_Hindi_letters_count_once()
        {
            Assert.Equal(29, GoogleAdsService.GLen("Kidney Stone Treatment Purnia"));
            Assert.Equal(GoogleAdsService.GLen("पथरी"), "पथरी".Length);
        }
    }
}
