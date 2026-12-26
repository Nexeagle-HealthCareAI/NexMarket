using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The plans a clinic or hospital can be on, what each allows, and what the organisation uses now. No payment yet:
    /// NexEagle sets an organisation's plan from the platform page. Only new broadcasts and new people are held at a
    /// limit; replies and reminders to patients always go.
    /// </summary>
    public static class Plans
    {
        public const string Trial = "trial", Clinic = "clinic", Hospital = "hospital", Chain = "chain";
        public const int TrialDays = 30;

        /// <summary>One plan. A null limit = no limit.</summary>
        public record Plan(string Key, string Name, string For, int? People, int? Centres, int? BroadcastsPerMonth, string[] Includes);

        public static readonly Plan[] All =
        {
            new(Trial, "Free trial", "Try everything for 30 days", 5, 1, 1000,
                new[] { "5 people", "1 centre", "1,000 broadcast messages a month", "Memo and report reading", "Leads, WhatsApp, visits" }),
            new(Clinic, "Clinic", "One clinic or a small nursing home", 10, 2, 5000,
                new[] { "10 people", "2 centres", "5,000 broadcast messages a month", "1HMS, MocDoc or Insta", "Website and SEO" }),
            new(Hospital, "Hospital", "A hospital with several departments", 40, 5, 25000,
                new[] { "40 people", "5 centres", "25,000 broadcast messages a month", "Field agents and camps", "Marketing spend" }),
            new(Chain, "Chain", "Several hospitals under one owner", null, null, null,
                new[] { "Unlimited people", "Unlimited centres", "Each centre its own numbers", "Reports across centres", "Help to set up" }),
        };

        public static Plan? Find(string? key) => All.FirstOrDefault(p => p.Key == (key ?? "").Trim().ToLowerInvariant());

        /// <summary>This organisation's plan row: its plan key and trial end. The first organisation (and any without a plan) has none.</summary>
        public record Current(Plan? Plan, DateTime? TrialEndsAt)
        {
            public bool TrialOver(DateTime now) => Plan?.Key == Trial && TrialEndsAt is DateTime t && t <= now;
            public int? DaysLeft(DateTime now) => Plan?.Key == Trial && TrialEndsAt is DateTime t ? Math.Max(0, (int)Math.Ceiling((t - now).TotalDays)) : null;
        }

        /// <summary>Reads the plan of the organisation this request is for, from the platform database.</summary>
        public static async Task<Current> CurrentAsync(IServiceScopeFactory scopes, CancellationToken ct)
        {
            var org = OrgScope.Current;
            if (org == null || org.Database == null) return new Current(null, null);
            using var platform = OrgScope.Enter(null);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
            var row = await db.Organisations.AsNoTracking().Where(o => o.Key == org.Key).Select(o => new { o.Plan, o.TrialEndsAt, o.ChainId }).FirstOrDefaultAsync(ct);
            return row == null ? new Current(null, null) : new Current(Find(row.Plan), row.TrialEndsAt);
        }

        public record Usage(int People, int Centres, int BroadcastsThisMonth);

        /// <summary>What this organisation uses now (people who can sign in, centres in its chain, broadcast messages this month).</summary>
        public static async Task<Usage> UsageAsync(IMarketingDbContext db, IServiceScopeFactory scopes, CancellationToken ct)
        {
            var people = await db.Agents.CountAsync(a => a.IsActive, ct);
            var monthStart = IstClock.StartOfIstDayUtc(new DateOnly(IstClock.NowIst.Year, IstClock.NowIst.Month, 1));
            var sent = await db.WaMessages.CountAsync(w => w.Direction == "out" && w.BroadcastId != null && w.CreatedAt >= monthStart && w.Status != "failed", ct);
            var centres = 1;
            var org = OrgScope.Current;
            if (org?.Database != null)
            {
                using var platform = OrgScope.Enter(null);
                using var scope = scopes.CreateScope();
                var pdb = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
                var chain = await pdb.Organisations.AsNoTracking().Where(o => o.Key == org.Key).Select(o => o.ChainId).FirstOrDefaultAsync(ct);
                if (chain != null) centres = await pdb.Organisations.CountAsync(o => o.ChainId == chain && o.Status == "active", ct);
            }
            return new Usage(people, centres, sent);
        }

        /// <summary>Why one more person can't be added now, or null.</summary>
        public static string? CantAddPerson(Current c, Usage u, DateTime now)
        {
            if (c.TrialOver(now)) return "The free trial has ended. Ask NexEagle to choose a plan, then add people again.";
            if (c.Plan?.People is int max && u.People >= max) return $"Your {c.Plan.Name} plan allows {max} people, and {u.People} can sign in now. Switch someone off in Users & roles, or ask NexEagle for a bigger plan.";
            return null;
        }

        /// <summary>Why a broadcast to this many people can't be scheduled now, or null.</summary>
        public static string? CantBroadcast(Current c, Usage u, int recipients, DateTime now)
        {
            if (c.TrialOver(now)) return "The free trial has ended, so new broadcasts wait until NexEagle sets a plan. Replies and reminders to patients still go.";
            if (c.Plan?.BroadcastsPerMonth is int max && u.BroadcastsThisMonth + recipients > max)
                return $"Your {c.Plan.Name} plan allows {max:N0} broadcast messages a month; {u.BroadcastsThisMonth:N0} have gone and this one adds {recipients:N0}. Send it to fewer people, wait for next month, or ask NexEagle for a bigger plan.";
            return null;
        }
    }
}
