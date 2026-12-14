using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The monthly SEO report for Dr Noori: the score at the start and end of the month, Google search and listing figures
    /// against the month before, reviews, website enquiries, ranks that moved, directories, mentions, AI answers and speed.
    /// Built from what NexMarket already holds; nothing is fetched.
    /// </summary>
    public class SeoReport
    {
        private readonly IMarketingDbContext _db;
        private readonly SeoEngine _seo;
        private readonly SeoAuthority _authority;
        private readonly SeoListing _listing;
        private readonly SeoSpeed _speed;

        public SeoReport(IMarketingDbContext db, SeoEngine seo, SeoAuthority authority, SeoListing listing, SeoSpeed speed)
        { _db = db; _seo = seo; _authority = authority; _listing = listing; _speed = speed; }

        public sealed record Figure(string Label, double Now, double Before, string? Unit = null, bool LowerIsBetter = false);

        public async Task<object> BuildAsync(string month, CancellationToken ct)
        {
            var first = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var last = first.AddMonths(1).AddDays(-1);
            var pFirst = first.AddMonths(-1); var pLast = first.AddDays(-1);
            var today = AttendanceService.TodayIst;
            var current = last >= today;
            // Google's figures arrive 2 to 5 days late: compare the same number of days in both months.
            var upTo = current ? today.AddDays(-3) : last;
            var days = Math.Max(upTo.DayNumber - first.DayNumber + 1, 0);
            var pUpTo = pFirst.AddDays(Math.Max(days - 1, 0));

            var rows = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Dimension == "" && m.Date >= pFirst && m.Date <= last && (m.Source == "gsc" || m.Source == "gbp"))
                .Select(m => new { m.Date, m.Source, m.Metric, m.Value }).ToListAsync(ct);
            double Sum(string src, string metric, DateOnly a, DateOnly b) => rows.Where(r => r.Source == src && r.Metric == metric && r.Date >= a && r.Date <= b).Sum(r => (double)r.Value);
            double Pos(DateOnly a, DateOnly b) { var i = Sum("gsc", "impressions", a, b); return i > 0 ? Math.Round(Sum("gsc", "position_x_impr", a, b) / i, 1) : 0; }

            var figures = new List<Figure>
            {
                new("Visits from Google search", Sum("gsc", "clicks", first, upTo), Sum("gsc", "clicks", pFirst, pUpTo)),
                new("Times shown in Google search", Sum("gsc", "impressions", first, upTo), Sum("gsc", "impressions", pFirst, pUpTo)),
                new("Average place in Google search", Pos(first, upTo), Pos(pFirst, pUpTo), null, true),
                new("Calls from the Google listing", Sum("gbp", "calls", first, upTo), Sum("gbp", "calls", pFirst, pUpTo)),
                new("Direction requests", Sum("gbp", "directions", first, upTo), Sum("gbp", "directions", pFirst, pUpTo)),
                new("Website visits from the listing", Sum("gbp", "website_clicks", first, upTo), Sum("gbp", "website_clicks", pFirst, pUpTo)),
            };

            static DateTime U(DateOnly d) => d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-5.5);
            DateTime uPFirst = U(pFirst), uFirst = U(first), uEnd = U(last.AddDays(1));
            var reviews = await _db.GoogleReviews.AsNoTracking().Where(r => r.PostedAt >= uPFirst && r.PostedAt < uEnd)
                .Select(r => new { r.PostedAt, r.Stars, r.ReplyText }).ToListAsync(ct);
            var revNow = reviews.Where(r => r.PostedAt >= uFirst).ToList();
            var revBefore = reviews.Where(r => r.PostedAt < uFirst).ToList();
            figures.Add(new("New Google reviews", revNow.Count, revBefore.Count));
            var enquiries = await _db.Leads.AsNoTracking().CountAsync(l => l.Source == "web" && l.CreatedAt >= uFirst && l.CreatedAt < uEnd, ct);
            var enquiriesBefore = await _db.Leads.AsNoTracking().CountAsync(l => l.Source == "web" && l.CreatedAt >= uPFirst && l.CreatedAt < uFirst, ct);
            figures.Add(new("Enquiries from the website", enquiries, enquiriesBefore));

            var scores = _authority.Scores().Where(s => string.CompareOrdinal(s.Key, first.ToString("yyyy-MM-dd")) >= 0 && string.CompareOrdinal(s.Key, last.ToString("yyyy-MM-dd")) <= 0).ToList();
            int? scoreStart = scores.Count > 0 ? scores[0].Value : null, scoreEnd = scores.Count > 0 ? scores[^1].Value : null;
            object? parts = null;
            if (current)
            {
                var t = await _seo.TodayAsync(ct);
                scoreEnd = t.Score; scoreStart ??= t.Score;
                parts = t.Parts.Select(p => new { p.Label, p.Score, p.Max, p.Measured });
            }

            // Ranks: average place in the month's weeks against the month before, for searches shown in both.
            var ranks = await _seo.RanksAsync(12, ct);
            var moved = ranks.Select(r =>
            {
                double? Avg(DateOnly a, DateOnly b)
                {
                    var ws = r.Weeks.Where(w => DateOnly.TryParse(w.Week, CultureInfo.InvariantCulture, out var d) && d >= a && d <= b && w.Position != null && w.Impressions > 0).ToList();
                    var imp = ws.Sum(w => w.Impressions);
                    return imp > 0 ? Math.Round(ws.Sum(w => w.Position!.Value * w.Impressions) / imp, 1) : null;
                }
                return new { label = r.Target.Label, town = r.Target.Town, now = Avg(first.AddDays(-6), last), before = Avg(pFirst.AddDays(-6), pLast) };
            }).Where(x => x.now != null && x.before != null).Select(x => new { x.label, x.town, x.now, x.before, change = Math.Round(x.before!.Value - x.now!.Value, 1) })
              .Where(x => Math.Abs(x.change) >= 1).OrderByDescending(x => Math.Abs(x.change)).Take(10).ToList();

            var dirs = _authority.Dirs();
            var mentions = _authority.Mentions().Where(m => SeoAuthority.MonthOf(m.FoundAt) == month).ToList();
            var answers = _authority.Answers().Where(a => a.Month == month).ToList();
            var listingChecks = SeoListing.Checks(_listing.Read(), await _listing.ReplyRateAsync(ct));
            var done = _seo.Done().Count(d => SeoAuthority.MonthOf(d.Value) == month);
            var slow = SeoSpeed.Slow(_speed.Read()).Select(s => s.Path).ToList();

            return new
            {
                month, from = first.ToString("yyyy-MM-dd"), to = upTo.ToString("yyyy-MM-dd"), partial = current, comparedDays = days,
                scoreStart, scoreEnd, parts,
                figures = figures.Select(f => new { f.Label, now = Math.Round(f.Now, 1), before = Math.Round(f.Before, 1), f.LowerIsBetter }),
                reviews = new { count = revNow.Count, stars = revNow.Count > 0 ? Math.Round(revNow.Average(r => r.Stars), 1) : (double?)null, replied = revNow.Count(r => r.ReplyText != null) },
                ranks = moved,
                listing = new { ok = listingChecks.Count(c => c.Ok), total = listingChecks.Count, toFix = listingChecks.Where(c => !c.Ok).Select(c => c.Label) },
                directories = dirs.Select(d => new { d.Site, d.Status, d.Note }),
                mentions = mentions.Select(m => new { m.Title, m.Url, m.Kind, m.Links }),
                ai = new
                {
                    asked = answers.Count, named = answers.Count(a => a.NamesDoctor),
                    engines = answers.Select(a => a.Engine).Distinct(),
                    wrong = answers.Where(a => !string.IsNullOrWhiteSpace(a.Wrong)).Select(a => new { a.Engine, a.Wrong }),
                },
                todosDone = done, slowPages = slow,
            };
        }
    }
}
