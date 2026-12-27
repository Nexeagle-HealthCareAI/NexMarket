using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Reports › Hospital data: the OPD visits and admissions brought in from 1HMS, counted by month, area, doctor, problem
    /// and source, and how leads of each source and area went on to OPD and IPD. Only what the 1HMS admin shared is here.
    /// </summary>
    public static class HospitalData
    {
        public sealed record Window(DateOnly From, DateOnly To);

        public static Window Range(string? from, string? to)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            DateOnly? p(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            var t = p(to) ?? today;
            var f = p(from) ?? new DateOnly(t.Year, t.Month, 1).AddMonths(-5);
            if (f > t) (f, t) = (t, f);
            if (t.DayNumber - f.DayNumber > 800) f = t.AddDays(-800);
            return new Window(f, t);
        }

        private static string Area(string? block, string? district, string? city) =>
            !string.IsNullOrWhiteSpace(block) ? block!.Trim() : !string.IsNullOrWhiteSpace(city) ? city!.Trim() : !string.IsNullOrWhiteSpace(district) ? district!.Trim() : "Not shared";

        /// <summary>Groups free-text problems loosely: lower case, first 40 characters.</summary>
        public static string ProblemGroup(string? p)
        {
            var t = (p ?? "").Trim();
            if (t.Length == 0) return "Not shared";
            t = char.ToUpperInvariant(t[0]) + t[1..].ToLowerInvariant();
            return t.Length > 40 ? t[..40] + "…" : t;
        }

        public static string SourceOf(string? bookingSource, string? referrerType)
        {
            if (!string.IsNullOrWhiteSpace(referrerType)) return "Referred: " + referrerType!.Trim();
            if (string.IsNullOrWhiteSpace(bookingSource)) return "Walk-in or desk";
            return bookingSource!.Trim();
        }

        public static async Task<object> SummaryAsync(IMarketingDbContext db, Window w, CancellationToken ct)
        {
            var fromUtc = IstClock.StartOfIstDayUtc(w.From);
            var toUtc = IstClock.StartOfIstDayUtc(w.To.AddDays(1));
            var visits = await db.HmsVisits.AsNoTracking().Where(v => v.Day >= w.From && v.Day <= w.To).ToListAsync(ct);
            var came = visits.Where(v => HmsService.Seen(v.Status)).ToList();
            var admissions = await db.HmsAdmissions.AsNoTracking().Where(a => a.AdmittedAt >= fromUtc && a.AdmittedAt < toUtc).ToListAsync(ct);

            var months = new List<object>();
            for (var m = new DateOnly(w.From.Year, w.From.Month, 1); m <= w.To; m = m.AddMonths(1))
            {
                var mv = came.Where(v => v.Day.Year == m.Year && v.Day.Month == m.Month).ToList();
                var ma = admissions.Where(a => (a.AdmittedAt + IstClock.Offset).Year == m.Year && (a.AdmittedAt + IstClock.Offset).Month == m.Month).ToList();
                months.Add(new
                {
                    month = m.ToString("yyyy-MM"), label = m.ToString("MMM yyyy", CultureInfo.InvariantCulture), opd = mv.Count,
                    newPatients = mv.Select(v => v.PatientId).Distinct().Count(), ipd = ma.Count, ipdBill = ma.Sum(a => a.Bill ?? 0), opdPaid = mv.Sum(v => v.Amount ?? 0),
                });
            }

            var areas = came.Select(v => (Area(v.Block, v.District, v.City), v.District, ipd: false))
                .Concat(admissions.Select(a => (Area(a.Block, a.District, a.City), a.District, ipd: true)))
                .GroupBy(x => x.Item1)
                .Select(g => new { area = g.Key, district = g.Select(x => x.District).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)), opd = g.Count(x => !x.ipd), ipd = g.Count(x => x.ipd) })
                .OrderByDescending(x => x.opd + x.ipd).Take(40).ToList();

            var doctors = came.Select(v => (v.DoctorName ?? "Not shared", false)).Concat(admissions.Select(a => (a.DoctorName ?? "Not shared", true)))
                .GroupBy(x => x.Item1).Select(g => new { doctor = g.Key, opd = g.Count(x => !x.Item2), ipd = g.Count(x => x.Item2) })
                .OrderByDescending(x => x.opd + x.ipd).ToList();

            var problems = came.GroupBy(v => ProblemGroup(v.Problem)).Select(g => new { problem = g.Key, opd = g.Count() })
                .Concat(admissions.GroupBy(a => ProblemGroup(a.Procedure ?? a.Diagnosis)).Select(g => new { problem = g.Key, opd = 0 }))
                .GroupBy(x => x.problem).Select(g => new
                {
                    problem = g.Key, opd = g.Sum(x => x.opd),
                    ipd = admissions.Count(a => ProblemGroup(a.Procedure ?? a.Diagnosis) == g.Key),
                })
                .OrderByDescending(x => x.opd + x.ipd).Take(30).ToList();

            var sources = came.GroupBy(v => SourceOf(v.BookingSource, v.ReferrerType)).Select(g => new { source = g.Key, opd = g.Count() })
                .OrderByDescending(x => x.opd).ToList();
            var ipdSources = admissions.GroupBy(a => string.IsNullOrWhiteSpace(a.ReferralSource) ? "Not shared" : a.ReferralSource!.Trim())
                .Select(g => new { source = g.Key, ipd = g.Count() }).OrderByDescending(x => x.ipd).ToList();

            // Leads made in the window, by their source: how many came to OPD and how many were admitted.
            var leads = await db.Leads.AsNoTracking().Where(l => l.CreatedAt >= fromUtc && l.CreatedAt < toUtc)
                .Select(l => new { l.Id, l.Source, l.Status, l.PartnerClientId }).ToListAsync(ct);
            var leadIds = leads.Select(l => l.Id).ToList();
            var leadOpd = (await db.HmsVisits.AsNoTracking().Where(v => v.LeadId != null && leadIds.Contains(v.LeadId.Value)).Select(v => new { v.LeadId, v.Status }).ToListAsync(ct))
                .Where(v => HmsService.Seen(v.Status)).Select(v => v.LeadId!.Value).ToHashSet();
            var leadIpd = (await db.HmsAdmissions.AsNoTracking().Where(a => a.LeadId != null && leadIds.Contains(a.LeadId.Value)).Select(a => a.LeadId!.Value).ToListAsync(ct)).ToHashSet();
            bool cameOf(Guid id, string status) => leadOpd.Contains(id) || leadIpd.Contains(id) || BusinessData.ArrivedStatuses.Contains(status);
            bool admittedOf(Guid id, string status) => leadIpd.Contains(id) || BusinessData.AdmittedStatuses.Contains(status);
            var funnel = leads.GroupBy(l => l.Source).Select(g => new
            {
                source = LeadInbox.SourceLabel(g.Key), leads = g.Count(), opd = g.Count(l => cameOf(l.Id, l.Status)), ipd = g.Count(l => admittedOf(l.Id, l.Status)),
            }).OrderByDescending(x => x.leads).ToList();

            var partnerIds = leads.Where(l => l.PartnerClientId != null).Select(l => l.PartnerClientId!).Distinct().ToList();
            var names = await db.Contacts.AsNoTracking().Where(c => partnerIds.Contains(c.ClientId)).ToDictionaryAsync(c => c.ClientId, c => c.Name, ct);
            var partners = leads.Where(l => l.PartnerClientId != null).GroupBy(l => l.PartnerClientId!).Select(g => new
            {
                partner = names.TryGetValue(g.Key, out var n) ? n : "Partner", leads = g.Count(), opd = g.Count(l => cameOf(l.Id, l.Status)), ipd = g.Count(l => admittedOf(l.Id, l.Status)),
            }).Where(x => x.opd + x.ipd > 0).OrderByDescending(x => x.ipd).ThenByDescending(x => x.opd).Take(50).ToList();

            return new
            {
                from = w.From.ToString("yyyy-MM-dd"), to = w.To.ToString("yyyy-MM-dd"),
                totals = new
                {
                    opd = came.Count, opdBooked = visits.Count, patients = came.Select(v => v.PatientId).Distinct().Count(), ipd = admissions.Count,
                    ipdBill = admissions.Sum(a => a.Bill ?? 0), opdPaid = came.Sum(v => v.Amount ?? 0),
                    withPhone = came.Count(v => v.Phone != null), consented = came.Count(v => v.MarketingConsent),
                },
                months, areas, doctors, problems, sources, ipdSources, funnel, partners,
            };
        }
    }
}
