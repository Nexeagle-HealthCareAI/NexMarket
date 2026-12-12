using System.Linq;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Brand Studio: what counts as a question, its language and topic, matching wordings, and the NMC word check.</summary>
    public class BrandStudioTests
    {
        [Fact]
        public void Questions_are_told_from_chat()
        {
            Assert.True(BrandRules.LooksLikeQuestion("How big does a kidney stone have to be before it needs surgery?"));
            Assert.True(BrandRules.LooksLikeQuestion("pathri ka ilaj kya hai"));
            Assert.True(BrandRules.LooksLikeQuestion("पथरी का ऑपरेशन बिना चीरा के हो सकता है क्या"));
            Assert.False(BrandRules.LooksLikeQuestion("ok thank you"));
            Assert.False(BrandRules.LooksLikeQuestion("Please send the location"));
        }

        [Fact]
        public void Language_comes_from_the_script_and_hindi_words()
        {
            Assert.Equal("hi", BrandRules.Language("पथरी का ऑपरेशन बिना चीरा के हो सकता है क्या?"));
            Assert.Equal("bn", BrandRules.Language("কিডনিতে পাথর হলে কি অপারেশন লাগে?"));
            Assert.Equal("hinglish", BrandRules.Language("peshab baar baar aana kya prostate hai"));
            Assert.Equal("en", BrandRules.Language("How big is a kidney stone before surgery?"));
        }

        [Fact]
        public void Topic_comes_from_the_words_used()
        {
            Assert.Equal("Kidney stones", BrandRules.Topic("Pathri kitni badi ho to operation karna padta hai?"));
            Assert.Equal("UTI", BrandRules.Topic("Is burning while passing urine always an infection?"));
            Assert.Equal("Blood in urine", BrandRules.Topic("पेशाब में खून आना कितना खतरनाक है?"));
            Assert.Equal("Prostate", BrandRules.Topic("What does an enlarged prostate feel like?"));
            Assert.Equal("Other", BrandRules.Topic("Where do I park my car?"));
        }

        [Fact]
        public void Personal_details_are_taken_out()
        {
            var s = BrandRules.Clean("Call me on 98765 43210 or a@b.com, is stone surgery safe? https://x.y/z")!;
            Assert.DoesNotContain("98765", s);
            Assert.DoesNotContain("@", s);
            Assert.DoesNotContain("http", s);
            Assert.Null(BrandRules.Clean("hi?"));
        }

        [Fact]
        public void Two_wordings_of_one_question_match()
        {
            Assert.Equal(BrandRules.Norm("Is kidney-stone surgery painful??"), BrandRules.Norm("is kidney stone surgery painful"));
            Assert.True(BrandRules.Alike("Is kidney stone surgery painful?", "kidney stone surgery is painful?") >= BrandRules.SameQuestion);
            Assert.True(BrandRules.Alike("Is kidney stone surgery painful?", "Who can donate a kidney?") < BrandRules.SameQuestion);
        }

        [Fact]
        public void Other_wordings_are_kept_once_and_at_most_five()
        {
            var json = "[]";
            for (var i = 0; i < 8; i++) json = BrandRules.AddOther(json, "Main question?", $"Other way {i}?");
            json = BrandRules.AddOther(json, "Main question?", "main question");
            Assert.Equal(5, BrandRules.Others(json).Count);
            Assert.Equal("search,whatsapp", BrandRules.AddSource(BrandRules.AddSource("search", "whatsapp"), "search"));
        }

        [Fact]
        public void The_nmc_check_flags_superlatives_promises_and_stories()
        {
            var flags = BrandRules.NmcFlags("He is the best urologist in Purnia. Most small stones pass on their own. We guarantee a permanent cure. My patient said it was easy.");
            Assert.Equal(3, flags.Count);
            Assert.Contains(flags, f => f.Text.Contains("best"));
            Assert.Contains(flags, f => f.Text.Contains("guarantee"));
            Assert.Contains(flags, f => f.Text.Contains("My patient"));
            Assert.Empty(BrandRules.NmcFlags("Stones smaller than about 5 mm often pass with water. See a doctor the same day if you have fever."));
        }

        [Fact]
        public void The_answer_becomes_article_sections()
        {
            var body = "First paragraph.\n\nSecond paragraph.\n\nThird.\n\nFourth.\n\nFifth.";
            var s = BrandRules.Sections("How big is too big?", body);
            Assert.Equal(2, s.Count);
            Assert.Equal("How big is too big?", s[0]!["heading"]!.ToString());
            Assert.Equal(4, s[0]!["paragraphs"]!.AsArray().Count);
            Assert.True(BrandRules.Excerpt(string.Concat(Enumerable.Repeat("Word word word. ", 30))).Length <= 160);
        }

        [Fact]
        public void Channels_are_kept_in_order_and_unknown_ones_dropped()
        {
            var l = BrandRules.ChannelList("[{\"platform\":\"quora\",\"text\":\"q\",\"on\":true},{\"platform\":\"tiktok\",\"text\":\"x\"},{\"platform\":\"linkedin\",\"text\":\"l\",\"on\":false}]");
            Assert.Equal(new[] { "linkedin", "quora" }, l.Select(c => c.Platform).ToArray());
            Assert.False(l[0].On);
        }

        [Fact]
        public void Staff_lines_family_cases_names_and_chat_are_left_out()
        {
            Assert.NotNull(BrandRules.WhyNot("Ji bataiye aapki kya seva kar sakte hai?"));
            Assert.NotNull(BrandRules.WhyNot("Meri beti 5 sal ki hai, use peshab me jalan hai kya karein?"));
            Assert.NotNull(BrandRules.WhyNot("Ji aap kaun ⟦P5⟧ ke doctor Hain?"));
            Assert.NotNull(BrandRules.WhyNot("Kitna nambar m mera name h?"));
            Assert.NotNull(BrandRules.WhyNot("Kitne baje aayenge aap log?"));
            Assert.NotNull(BrandRules.WhyNot("How are you doing today?"));
            Assert.Null(BrandRules.WhyNot("pathri ka ilaj kya hai?"));
            Assert.Null(BrandRules.WhyNot("urologist or nephrologist me kya antar hai"));
            Assert.Null(BrandRules.WhyNot("What does a urologist do?"));
        }

        [Fact]
        public void Wordings_in_english_and_hinglish_of_one_question_match()
        {
            Assert.True(BrandRules.Alike("What is a urologist?", "Urologist kya hota hai?") >= BrandRules.SameQuestion);
            Assert.True(BrandRules.Alike("urologist kaun hote hai", "urologist ka matlab kya hai") >= BrandRules.SameQuestion);
            Assert.Equal(BrandRules.Script("en"), BrandRules.Script("hinglish"));
            Assert.Equal("hinglish", BrandRules.Language("Kitna nambar m mera name h"));
        }

        [Fact]
        public void Every_channel_shows_on_an_answer_started_before_it_was_added()
        {
            var l = BrandRules.ChannelList("[{\"platform\":\"linkedin\",\"text\":\"l\",\"on\":true}]", fill: true);
            Assert.Equal(BrandRules.Channels.Length, l.Count);
            Assert.Equal("instagram", l[0].Platform);
            Assert.Equal("l", l.Single(c => c.Platform == "linkedin").Text);
            Assert.True(BrandRules.Channels.Where(c => c.Ads).Select(c => c.Key).SequenceEqual(new[] { "instagram", "facebook", "wachannel", "whatsapp", "youtube", "googleads" }));
        }
    }
}
