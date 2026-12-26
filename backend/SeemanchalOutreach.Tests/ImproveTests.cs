using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using Xunit;
using static SeemanchalOutreach.Api.Services.Improve;

namespace SeemanchalOutreach.Tests
{
    public class ImproveTests
    {
        private sealed class Settings : IAppSettings
        {
            public Dictionary<string, string> Values = new();
            public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;
            public bool Unreadable(string key) => false;
            public DateTime? UpdatedAt(string key) => null;
            public Task SetAsync(IDictionary<string, string?> values, ICollection<string> secretKeys, string updatedBy, CancellationToken ct = default)
            {
                foreach (var (k, v) in values) { if (string.IsNullOrEmpty(v)) Values.Remove(k); else Values[k] = v; }
                return Task.CompletedTask;
            }
        }

        private static Improve Make(Settings s) => new(null!, s, null!, NullLogger<Improve>.Instance);
        private static readonly DateTime T0 = new(2026, 12, 20, 6, 0, 0, DateTimeKind.Utc);
        private static LeadRow L(string src, string status, int? replyMin, DateOnly? visit = null) =>
            new(src, status, T0, replyMin == null ? null : T0.AddMinutes(replyMin.Value), visit);

        [Fact]
        public void Figures_count_the_funnel_by_source_and_the_reply_times()
        {
            var rows = new List<LeadRow>
            {
                L("ad", "new", null), L("ad", "contacted", 40), L("ad", "appointment", 10), L("ad", "arrived", 5),
                L("whatsapp", "admitted", 2), L("whatsapp", "lost", 120),
            };
            var visits = new List<LeadRow> { L("ad", "appointment", 10, new DateOnly(2026, 12, 21)), L("ad", "arrived", 5, new DateOnly(2026, 12, 21)) };
            var f = Figures(rows, new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 25), visits);
            Assert.Equal(6, f.Leads);
            Assert.Equal(5, f.Replied);
            Assert.Equal(3, f.Booked);
            Assert.Equal(2, f.Arrived);
            Assert.Equal(1, f.Admitted);
            Assert.Equal(10, f.MedianReplyMinutes);            // 2, 5, 10, 40, 120
            Assert.Equal(0.5, f.RepliedIn15Share);              // 3 of 6
            Assert.Equal(2, f.VisitsDue);
            Assert.Equal(1, f.VisitsCame);
            var ad = f.BySource.First();
            Assert.Equal("ad", ad.Source);
            Assert.Equal((4, 3, 2, 1), (ad.Leads, ad.Replied, ad.Booked, ad.Arrived));
        }

        [Fact]
        public void Median_of_an_even_list_is_the_middle_pair_average_and_empty_is_null()
        {
            Assert.Equal(15, Median(new double[] { 10, 20 }));
            Assert.Null(Median(Array.Empty<double>()));
        }

        [Fact]
        public void Leaks_put_late_call_backs_and_unanswered_leads_first_and_flag_ads_that_bring_nobody()
        {
            var rows = Enumerable.Range(0, 30).Select(i => L("ad", i < 2 ? "appointment" : "contacted", 25)).ToList();
            var f = Figures(rows, new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 25));
            var cb = new CallbackFigures(10, 7, 3, 20, new() { new OwnerLate("Desk", 5), new OwnerLate("Nobody", 2) });
            var spend = new SpendFigures(4000, 2000, 0, null, null);
            var leaks = Leaks(f, cb, spend, 3);
            Assert.Equal("callbacks", leaks[0].Area);
            Assert.Contains("Desk 5", leaks[0].Text);
            Assert.Contains(leaks, l => l.Text.Contains("waited more than 25 minutes"));
            Assert.Contains(leaks, l => l.Text.Contains("3 WhatsApp chats"));
            Assert.Contains(leaks, l => l.Area == "ads" && l.Text.Contains("30 leads, 2 booked, 0 came"));
            Assert.Contains(leaks, l => l.Text.Contains("₹6000 spent on ads and no patient"));
        }

        [Fact]
        public void A_good_week_has_no_leaks()
        {
            var rows = Enumerable.Range(0, 5).Select(_ => L("whatsapp", "arrived", 5)).ToList();
            var f = Figures(rows, new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 25));
            Assert.Empty(Leaks(f, new CallbackFigures(0, 0, 0, null, new()), new SpendFigures(null, null, 0, null, null), 0));
        }

        [Fact]
        public async Task A_proposal_goes_live_only_when_approved_and_can_be_rolled_back()
        {
            var s = new Settings();
            var imp = Make(s);
            var text1 = "Reply in the language the person wrote in. Give the address and the OPD fee of ₹500 only.";
            var (b, err) = await imp.ProposeAsync("whatsapp-replies", "WhatsApp replies", "whatsapp", text1, "Starting rules", "claude", "claude", default);
            Assert.Null(err);
            Assert.Null(b!.Active);
            Assert.Equal(1, b.Proposed!.N);

            Assert.Null(await imp.DecideAsync("whatsapp-replies", 1, "approve", "admin", default));
            var text2 = text1 + " Ask one question at a time.";
            (b, err) = await imp.ProposeAsync("whatsapp-replies", null, null, text2, "Long replies got no answer in 9 of 12 chats", "claude", "claude", default);
            Assert.Null(err);
            Assert.Equal(1, b!.Active!.N);                       // still the old text until approved
            Assert.Null(await imp.DecideAsync("whatsapp-replies", 2, "approve", "admin", default));
            Assert.Equal(text2, imp.Playbooks().Single().Active!.Text);

            Assert.Null(await imp.DecideAsync("whatsapp-replies", 1, "rollback", "admin", default));
            var book = imp.Playbooks().Single();
            Assert.Equal(1, book.Active!.N);
            Assert.Equal("retired", book.Versions.Single(v => v.N == 2).Status);
            Assert.NotNull(await imp.DecideAsync("whatsapp-replies", 1, "approve", "admin", default));   // already active
        }

        [Fact]
        public async Task A_new_proposal_replaces_the_waiting_one_and_bad_input_is_refused()
        {
            var imp = Make(new Settings());
            await imp.ProposeAsync("review-replies", "Review replies", "reviews", "Thank the person by name and keep it short.", "first", "a", "crm", default);
            var (b, _) = await imp.ProposeAsync("review-replies", null, null, "Thank the person by name, keep it short, no medical words.", "second", "a", "crm", default);
            Assert.Single(b!.Versions, v => v.Status == "proposed");
            Assert.Equal("rejected", b.Versions.Single(v => v.N == 1).Status);

            Assert.NotNull((await imp.ProposeAsync("Bad Key!", "x", null, "long enough text for a playbook", "why", "a", "crm", default)).Error);
            Assert.NotNull((await imp.ProposeAsync("new-one", null, null, "long enough text for a playbook", "why", "a", "crm", default)).Error);   // needs a title
            Assert.NotNull((await imp.ProposeAsync("new-one", "T", null, "short", "why", "a", "crm", default)).Error);
            Assert.NotNull((await imp.ProposeAsync("new-one", "T", null, "long enough text for a playbook", "", "a", "crm", default)).Error);
        }

        [Fact]
        public async Task Ledger_changes_need_a_metric_get_a_check_day_and_record_their_result()
        {
            var imp = Make(new Settings());
            Assert.NotNull((await imp.AddAsync(new LedgerEntry { Area = "whatsapp", Kind = "change", Title = "Shorter first reply" }, "a", "crm", default)).Error);
            Assert.NotNull((await imp.AddAsync(new LedgerEntry { Area = "nowhere", Kind = "lesson", Title = "x" }, "a", "crm", default)).Error);

            var (lesson, _) = await imp.AddAsync(new LedgerEntry { Area = "whatsapp", Kind = "lesson", Title = "People ask the fee before booking" }, "a", "claude", default);
            Assert.Equal("noted", lesson!.Status);
            var (change, err) = await imp.AddAsync(new LedgerEntry { Area = "whatsapp", Kind = "change", Title = "Shorter first reply", Metric = "median first reply (min)", Before = "21" }, "a", "claude", default);
            Assert.Null(err);
            Assert.Equal("open", change!.Status);
            Assert.NotNull(change.CheckOn);
            Assert.Equal("claude", change.Via);

            var due = Due(imp.Ledger(), DateOnly.ParseExact(change.CheckOn!, "yyyy-MM-dd"));
            Assert.Single(due);
            Assert.Empty(Due(imp.Ledger(), DateOnly.ParseExact(change.CheckOn!, "yyyy-MM-dd").AddDays(-1)));

            Assert.Null(await imp.ResultAsync(change.Id, "12", "kept", "Halved", "admin", default));
            var saved = imp.Ledger().Single(e => e.Id == change.Id);
            Assert.Equal(("12", "kept"), (saved.After, saved.Status));
            Assert.NotNull(await imp.ResultAsync(change.Id, null, "maybe", null, "admin", default));
        }
    
        [Fact]
        public async Task The_desk_rules_come_in_as_version_one_and_an_approved_change_reaches_the_desk()
        {
            var s = new Settings();
            var imp = Make(s);
            var (b, err) = await imp.ImportAsync(DeskKey, "admin", default);
            Assert.Null(err);
            Assert.Equal(1, b!.Active!.N);
            Assert.Equal(ClaudeDeskRules.Default.Trim(), b.Active.Text);
            Assert.False(imp.Drifted(imp.Playbooks().Single()));
            Assert.NotNull((await imp.ImportAsync(DeskKey, "admin", default)).Error);   // already matches

            var text2 = ClaudeDeskRules.Default.Trim() + "\n- Ask one question at a time.";
            await imp.ProposeAsync(DeskKey, null, null, text2, "evidence", "claude", "claude", default);
            Assert.Equal(ClaudeDeskRules.Default, ClaudeDeskSettings.Load(s).RulesText);   // not live until approved
            Assert.Null(await imp.DecideAsync(DeskKey, 2, "approve", "admin", default));
            Assert.Equal(text2, ClaudeDeskSettings.Load(s).RulesText);
            Assert.Null(await imp.DecideAsync(DeskKey, 1, "rollback", "admin", default));
            Assert.Equal(ClaudeDeskRules.Default.Trim(), ClaudeDeskSettings.Load(s).RulesText);

            var desk = ClaudeDeskSettings.Load(s); desk.Rules = "edited by hand on the desk page"; await desk.SaveAsync(s, "x", default);
            Assert.True(imp.Drifted(imp.Playbooks().Single()));
            Assert.NotNull((await imp.ImportAsync("review-replies", "admin", default)).Error);
        }

        [Fact]
        public void History_merge_keeps_the_newest_figures_for_a_day_in_date_order()
        {
            var a = new DayStat("2026-12-20", 10, 9, 2, 1, 0, 12, 5, 2, 400, 300, 8, 0);
            var b = new DayStat("2026-12-19", 7, 7, 1, 1, 0, 9, null, null, null, null, 5, 0);
            var a2 = a with { Arrived = 2 };
            var m = Merge(new[] { a, b }, new[] { a2 });
            Assert.Equal(new[] { "2026-12-19", "2026-12-20" }, m.Select(d => d.Day));
            Assert.Equal(2, m[1].Arrived);
            Assert.Equal(3, Merge(Enumerable.Range(1, 9).Select(i => b with { Day = $"2026-12-0{i}" }), Array.Empty<DayStat>(), keep: 3).Count);
        }
}
}
