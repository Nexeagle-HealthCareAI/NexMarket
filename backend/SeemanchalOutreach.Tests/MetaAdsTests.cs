using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Social → Ads: reading a campaign's goal, budget units and how rules read.</summary>
    public class MetaAdsTests
    {
        [Fact]
        public void Goal_comes_from_where_the_ad_sends_people()
        {
            Assert.Equal("whatsapp", MetaAdsService.GoalOf("OUTCOME_ENGAGEMENT", new[] { "WHATSAPP" }));
            Assert.Equal("form", MetaAdsService.GoalOf("OUTCOME_LEADS", new string?[] { null }));
            Assert.Equal("calls", MetaAdsService.GoalOf("OUTCOME_TRAFFIC", new[] { "PHONE_CALL" }));
            Assert.Equal("web", MetaAdsService.GoalOf("OUTCOME_TRAFFIC", new[] { "WEBSITE" }));
            Assert.Equal("reach", MetaAdsService.GoalOf("OUTCOME_AWARENESS", new string?[0]));
        }

        [Fact]
        public void Budgets_are_in_paise_for_rupees()
        {
            Assert.Equal(100, MetaAdsService.Offset("INR"));
            Assert.Equal(1, MetaAdsService.Offset("JPY"));
        }

        [Fact]
        public void Rules_read_as_a_sentence()
        {
            var r = new MetaAdRule { Kind = "pause", MinSpend = 3000, CostPerPatient = 2500, WindowDays = 7 };
            Assert.Equal("Pause a campaign when in the last 7 days it has spent over ₹3,000 and costs more than ₹2,500 per patient.", MetaAdsService.RuleText(r));
            r.Kind = "raise"; r.CampaignName = "Kidney stone"; r.RaiseCap = 1000;
            Assert.Contains("\"Kidney stone\" by 20% (up to ₹1,000 a day)", MetaAdsService.RuleText(r));
        }
    }
}
