using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Domain.Entities;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Instagram / Messenger referrals, the "How did you hear?" answers, and the contact book's filters.</summary>
    public class ContactsAndReferralsTests
    {
        [Fact]
        public void Referral_is_found_on_the_event_the_message_or_a_postback()
        {
            var onEvent = JsonDocument.Parse("{\"sender\":{\"id\":\"1\"},\"referral\":{\"ref\":\"RL-STONE-01\",\"source\":\"SHORTLINK\",\"type\":\"OPEN_THREAD\"}}").RootElement;
            var onMsg = JsonDocument.Parse("{\"message\":{\"text\":\"hi\",\"referral\":{\"source\":\"ADS\",\"ad_id\":\"2385\",\"ads_context_data\":{\"ad_title\":\"Stone clinic\",\"post_id\":\"99_1\"}}}}").RootElement;
            var onPostback = JsonDocument.Parse("{\"postback\":{\"payload\":\"GET_STARTED\",\"referral\":{\"ref\":\"PST-KASBA-01\"}}}").RootElement;
            Assert.NotNull(MetaService.ReferralOf(onEvent));
            Assert.NotNull(MetaService.ReferralOf(onMsg));
            Assert.NotNull(MetaService.ReferralOf(onPostback));
            Assert.Null(MetaService.ReferralOf(JsonDocument.Parse("{\"message\":{\"text\":\"hi\"}}").RootElement));

            var conv = new SocialConversation { Channel = "instagram" };
            var at = new DateTime(2026, 11, 30, 5, 0, 0, DateTimeKind.Utc);
            Assert.True(MetaService.ApplyReferral(conv, MetaService.ReferralOf(onMsg)!.Value, at));
            Assert.Equal("ADS", conv.RefSource);
            Assert.Equal("2385", conv.RefAdId);
            Assert.Equal("Stone clinic", conv.RefTitle);
            Assert.Equal("99_1", conv.RefPostId);
            Assert.Null(conv.RefCode);
            Assert.Equal(at, conv.RefAt);

            Assert.True(MetaService.ApplyReferral(conv, MetaService.ReferralOf(onEvent)!.Value, at));
            Assert.Equal("RL-STONE-01", conv.RefCode);
            Assert.Null(conv.RefAdId); // the latest referral replaces the older one
            Assert.False(MetaService.ApplyReferral(conv, JsonDocument.Parse("{}").RootElement, at));
        }

        [Fact]
        public void Heard_answers_have_labels_and_only_phone_and_walk_in_leads_are_asked()
        {
            Assert.Equal("Hoarding", Attribution.HeardLabel("hoarding"));
            Assert.Equal("Friend or family", Attribution.HeardLabel("friend"));
            Assert.Null(Attribution.HeardLabel("billboard"));
            Assert.Null(Attribution.HeardLabel(null));
            Assert.Equal(Attribution.Heard.Length, Attribution.Heard.Select(h => h.Key).Distinct().Count());
            Assert.True(Attribution.ShouldAsk(new Lead { Source = "walk_in" }));
            Assert.True(Attribution.ShouldAsk(new Lead { Source = "missed_call" }));
            Assert.False(Attribution.ShouldAsk(new Lead { Source = "whatsapp" }));
        }

        [Fact]
        public void Contact_book_filters_by_search_list_place_status_and_stop()
        {
            var book = new List<BookContact>
            {
                new() { Phone = "919876500001", Name = "Dr. Ahmad", Groups = { "partners" }, District = "Purnia", Block = "Kasba", Panchayat = "Rampur" },
                new() { Phone = "919876500002", Name = "Sita Devi", Groups = { "camp", "enquiries" }, District = "Purnia", LeadId = Guid.NewGuid(), LeadStatus = "arrived" },
                new() { Phone = "919876500003", Name = "Ravi", Groups = { "enquiries" }, LeadId = Guid.NewGuid(), LeadStatus = "new", Stopped = true },
            };
            IReadOnlyCollection<string> none = Array.Empty<string>();
            Assert.Equal(1, ContactBook.Filter(book, "ahmad", none, null, null, null, false).Count());
            Assert.Equal(1, ContactBook.Filter(book, "500002", none, null, null, null, false).Count());
            Assert.Equal(1, ContactBook.Filter(book, "rampur", none, null, null, null, false).Count());
            Assert.Equal(2, ContactBook.Filter(book, null, new[] { "enquiries" }, null, null, null, false).Count());
            Assert.Equal(2, ContactBook.Filter(book, null, none, "purnia", null, null, false).Count());
            Assert.Equal(1, ContactBook.Filter(book, null, none, "Purnia", "Kasba", null, false).Count());
            Assert.Equal(1, ContactBook.Filter(book, null, none, null, null, "came", false).Count());
            Assert.Equal(1, ContactBook.Filter(book, null, none, null, null, "open", false).Count());
            Assert.Equal(1, ContactBook.Filter(book, null, none, null, null, "none", false).Count());
            Assert.Equal(1, ContactBook.Filter(book, null, new[] { "enquiries" }, null, null, null, true).Count());
        }
    }
}
