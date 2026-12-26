using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Api.Controllers;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// What WhatsApp messages cost Meta charges for, worked out from the messages NexMarket sent: each template message
    /// that went out is charged by its category (marketing or utility, at Meta's India rates); replies inside the 24-hour
    /// window are free. An estimate: Meta's own invoice is the real figure.
    /// </summary>
    public static class WhatsAppCost
    {
        /// <summary>Meta's India rates per delivered template message, in rupees (from 1 Jan 2026).</summary>
        public const decimal Marketing = 0.8631m, Utility = 0.115m;

        public record Result(int Marketing, int Utility, int Free, decimal Cost, decimal MarketingCost, decimal UtilityCost, decimal RateMarketing, decimal RateUtility);

        /// <summary>The pack's own categories by name; anything else counts as marketing when it went in a broadcast, else utility.</summary>
        private static readonly Dictionary<string, string> PackCategory =
            WhatsAppTemplatesController.Pack("x").ToDictionary(p => p.T.Name, p => p.T.Category, StringComparer.OrdinalIgnoreCase);

        public static bool IsMarketing(string? template, bool broadcast) =>
            template != null && PackCategory.TryGetValue(template, out var c) ? c == "MARKETING" : broadcast;

        public static Result Count(IEnumerable<(string Type, string? Template, bool Broadcast)> sent)
        {
            int m = 0, u = 0, free = 0;
            foreach (var x in sent)
            {
                if (x.Type != "template") { free++; continue; }
                if (IsMarketing(x.Template, x.Broadcast)) m++; else u++;
            }
            var mc = Math.Round(m * Marketing, 2); var uc = Math.Round(u * Utility, 2);
            return new Result(m, u, free, mc + uc, mc, uc, Marketing, Utility);
        }

        public static async Task<Result> OfAsync(IMarketingDbContext db, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
        {
            var rows = await db.WaMessages.AsNoTracking()
                .Where(w => w.Direction == "out" && w.CreatedAt >= fromUtc && w.CreatedAt < toUtc && w.Status != "failed" && w.WaMessageId != null)
                .Select(w => new { w.Type, w.TemplateName, Broadcast = w.BroadcastId != null }).ToListAsync(ct);
            return Count(rows.Select(r => (r.Type, r.TemplateName, r.Broadcast)));
        }
    }
}
