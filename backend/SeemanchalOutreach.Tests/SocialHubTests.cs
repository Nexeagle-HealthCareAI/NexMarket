using System.Collections.Generic;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Social → Publish: how each platform counts and reads the text, codes, and the pages opened for posting by hand.</summary>
    public class SocialHubTests
    {
        [Fact]
        public void X_counts_links_as_23_and_emoji_as_2()
        {
            Assert.Equal(5, SocialPlatforms.XLength("hello"));
            Assert.Equal(4, SocialPlatforms.XLength("पथरी"));
            Assert.Equal(2, SocialPlatforms.XLength("😀"));
            Assert.Equal(27, SocialPlatforms.XLength("see https://glisan.example/a?utm_campaign=X-STONE-01"));
        }

        [Fact]
        public void LinkedIn_text_is_escaped_and_hashtags_kept()
        {
            Assert.Equal("Free camp \\(Sunday\\) {hashtag|\\#|KidneyStone} \\@ 10am", SocialAdapters.LinkedInText("Free camp (Sunday) #KidneyStone @ 10am"));
            Assert.Equal("Room \\#", SocialAdapters.LinkedInText("Room #"));
        }

        [Fact]
        public void Codes_carry_the_platform_and_skip_taken_ones()
        {
            var taken = new HashSet<string> { "X-UROLOGY-01" };
            Assert.Equal("X-UROLOGY-02", SocialPlatforms.Code(SocialPlatforms.Find("x")!, "Urology", "camp", taken.Contains));
            Assert.Equal("LI-KIDNEY-01", SocialPlatforms.Code(SocialPlatforms.Find("linkedin")!, null, "Kidney stone camp at Purnia", _ => false));
            Assert.True(SocialPlatforms.Code(SocialPlatforms.Find("gbp")!, "Gastroenterology", "x", _ => false).Length <= 16);
        }

        [Fact]
        public void Posting_by_hand_opens_the_right_page()
        {
            var meta = new MetaConfig();
            Assert.StartsWith("https://www.reddit.com/r/purnia/submit?type=TEXT&title=Laser", SocialAdapters.HandUrl("reddit", "b", "Laser", "r/purnia", null, meta));
            Assert.Equal("https://glisan.substack.com/publish/post", SocialAdapters.HandUrl("substack", "b", "t", "glisan.substack.com", null, meta));
            Assert.Equal("https://www.quora.com/", SocialAdapters.HandUrl("quora", "b", null, "https://evil.example/x", null, meta));
            Assert.StartsWith("https://x.com/intent/post?text=", SocialAdapters.HandUrl("x", "hi", null, null, null, meta));
        }

        [Fact]
        public void Phone_numbers_are_found_for_Google()
        {
            Assert.Matches(SocialPlatforms.PhoneRx, "Call 091623 21859 now");
            Assert.Matches(SocialPlatforms.PhoneRx, "+91 98765-43210");
            Assert.DoesNotMatch(SocialPlatforms.PhoneRx, "Open 9am to 5pm, 2026");
        }
    }
}
