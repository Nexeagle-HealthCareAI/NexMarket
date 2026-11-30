using System.Linq;
using System.Text.Json;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    public class KeywordPlannerTests
    {
        [Fact]
        public void Seed_words_are_split_tidied_and_capped()
        {
            var s = KeywordPlannerService.SeedsOf("Kidney Stone, pathri;  urologist\nkidney stone, x");
            Assert.Equal(new[] { "kidney stone", "pathri", "urologist" }, s);
            Assert.Equal(20, KeywordPlannerService.SeedsOf(string.Join(",", Enumerable.Range(0, 30).Select(i => "word" + i))).Count);
            Assert.Empty(KeywordPlannerService.SeedsOf(null));
        }

        [Fact]
        public void Places_fall_back_to_bihar_and_keep_only_known_districts()
        {
            var known = new[] { "Purnia", "Katihar", "Uttar Dinajpur" };
            Assert.Equal(new[] { "Bihar" }, KeywordPlannerService.PlacesOf(null, known));
            Assert.Equal(new[] { "Bihar" }, KeywordPlannerService.PlacesOf(new[] { "Purnia", "Bihar" }, known));
            Assert.Equal(new[] { "Katihar", "Purnia" }, KeywordPlannerService.PlacesOf(new[] { "purnia", "Katihar", "Mars" }, known));
            Assert.Equal(new[] { "Bihar" }, KeywordPlannerService.PlacesOf(new[] { "Mars" }, known));
        }

        [Fact]
        public void The_same_question_has_the_same_key()
        {
            var a = KeywordPlannerService.KeyOf("ideas", new { seeds = new[] { "pathri" }, lang = "hi" });
            var b = KeywordPlannerService.KeyOf("ideas", new { seeds = new[] { "pathri" }, lang = "hi" });
            var c = KeywordPlannerService.KeyOf("ideas", new { seeds = new[] { "pathri" }, lang = "en" });
            Assert.Equal(a, b);
            Assert.NotEqual(a, c);
        }

        private const string IdeasJson = """
        {"results":[
          {"text":"Pathri Ka Ilaj","keywordIdeaMetrics":{"avgMonthlySearches":"1600","competition":"LOW","competitionIndex":"12","lowTopOfPageBidMicros":"6000000","highTopOfPageBidMicros":"22500000",
            "monthlySearchVolumes":[{"month":"DECEMBER","year":"2025","monthlySearches":"800"},{"month":"JANUARY","year":"2026","monthlySearches":"830"},{"month":"FEBRUARY","year":"2026","monthlySearches":"1000"},
              {"month":"MARCH","year":"2026","monthlySearches":"1400"},{"month":"APRIL","year":"2026","monthlySearches":"2100"},{"month":"MAY","year":"2026","monthlySearches":"2600"},
              {"month":"JUNE","year":"2026","monthlySearches":"2450"},{"month":"JULY","year":"2026","monthlySearches":"1800"},{"month":"AUGUST","year":"2026","monthlySearches":"1550"},
              {"month":"SEPTEMBER","year":"2026","monthlySearches":"1300"},{"month":"OCTOBER","year":"2026","monthlySearches":"1050"},{"month":"NOVEMBER","year":"2026","monthlySearches":"900"}]}},
          {"text":"kidney stone treatment","keywordIdeaMetrics":{"avgMonthlySearches":"2900","competition":"MEDIUM"}},
          {"text":"pathri ka ilaj","keywordIdeaMetrics":{"avgMonthlySearches":"5"}},
          {"text":"x"}
        ]}
        """;

        [Fact]
        public void Ideas_are_read_sorted_and_deduplicated()
        {
            using var doc = JsonDocument.Parse(IdeasJson);
            var ideas = KeywordPlannerService.IdeasOf(doc.RootElement);
            Assert.Equal(2, ideas.Count);
            Assert.Equal("kidney stone treatment", ideas[0].Text);
            Assert.Equal("medium", ideas[0].Competition);
            Assert.Null(ideas[0].BidLow);
            var p = ideas[1];
            Assert.Equal("pathri ka ilaj", p.Text);
            Assert.Equal(1600, p.Searches);
            Assert.Equal(6m, p.BidLow);
            Assert.Equal(22.5m, p.BidHigh);
            Assert.Equal(12, p.Months.Count);
            Assert.Equal("2025-12", p.MonthKeys[0]);
            Assert.Equal(900, p.Months[^1]);
            Assert.Equal(new[] { 4, 5, 6, 7 }, KeywordPlannerService.PeaksOf(p.MonthKeys, p.Months));
        }

        [Fact]
        public void Ideas_survive_being_kept_and_read_back()
        {
            using var doc = JsonDocument.Parse(IdeasJson);
            var ideas = KeywordPlannerService.IdeasOf(doc.RootElement);
            var back = JsonSerializer.Deserialize<System.Collections.Generic.List<KeywordPlannerService.Idea>>(JsonSerializer.Serialize(ideas))!;
            Assert.Equal(ideas[1].Months, back[1].Months);
            Assert.Equal(ideas[1].BidHigh, back[1].BidHigh);
            Assert.Equal(ideas[1].MonthKeys, back[1].MonthKeys);
        }

        [Fact]
        public void Seasonal_levels_are_read_against_the_departments_own_average()
        {
            var levels = KeywordPlannerService.LevelsOf(new long[] { 40, 50, 60, 80, 100, 100, 80, 60, 50, 50, 50, 50 });
            Assert.Equal(1, levels[0]);
            Assert.Equal(5, levels[4]);
            Assert.Equal(12, levels.Length);
            Assert.All(KeywordPlannerService.LevelsOf(new long[] { 0, 0, 0, 0, 0, 10, 10, 0, 0, 0, 0, 0 }), l => Assert.Equal(0, l));
        }

        [Fact]
        public void Due_soon_means_a_peak_starts_one_to_three_months_ahead()
        {
            Assert.True(KeywordPlannerService.DueSoon(new[] { 4, 5, 6 }, 2));
            Assert.False(KeywordPlannerService.DueSoon(new[] { 4, 5, 6 }, 5));      // already in season
            Assert.False(KeywordPlannerService.DueSoon(new[] { 4, 5, 6 }, 10));
            Assert.True(KeywordPlannerService.DueSoon(new[] { 1, 2 }, 11));         // across the new year
            Assert.False(KeywordPlannerService.DueSoon(System.Array.Empty<int>(), 3));
        }

        [Fact]
        public void A_forecast_is_read_into_plain_money_and_counts()
        {
            using var doc = JsonDocument.Parse("""{"campaignForecastMetrics":{"impressions":12000.4,"clickThroughRate":0.045,"averageCpcMicros":"14200000","clicks":540.2,"costMicros":"7668000000","conversions":3.24}}""");
            var f = KeywordPlannerService.ForecastOf(doc.RootElement);
            Assert.Equal(540m, (decimal)f["clicks"]!);
            Assert.Equal(7668m, (decimal)f["cost"]!);
            Assert.Equal(14.2m, (decimal)f["cpc"]!);
            Assert.Equal(4.5m, (decimal)f["ctr"]!);
            Assert.Empty(KeywordPlannerService.ForecastOf(JsonDocument.Parse("{}").RootElement));
        }

        [Fact]
        public void Match_types_default_to_phrase()
        {
            Assert.Equal("EXACT", KeywordPlannerService.MatchOf("exact"));
            Assert.Equal("BROAD", KeywordPlannerService.MatchOf("broad"));
            Assert.Equal("PHRASE", KeywordPlannerService.MatchOf(null));
        }
    }
}
