using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// What health camps found and what they led to, for the AI analyst and the "What camps find" page. Counts only,
    /// never names or phone numbers:
    ///  - screening: high BP, high sugar, low oxygen and fever found in the vitals, by age group, sex and block, and how many
    ///    of those people were referred (people flagged but not referred are a missed chance);
    ///  - the funnel: booked → attended → referred → came to the hospital → admitted, by camp, camp type, block, department
    ///    and how people came to the camp;
    ///  - cost: spent per attendee, per referral, per patient who came and per admission;
    ///  - follow-up gaps: referred but not yet come, by department, urgent ones first;
    ///  - what people search for in each district (Keywords), to set disease burden against demand.
    /// </summary>
    public static class CampAnalytics
    {
        public sealed record Vitals(int? Age, string? Sex, int? BpSys, int? BpDia, int? Sugar, string? SugarKind, int? Spo2, decimal? TempF);

        /// <summary>Screening flags from one person's vitals: hbp (≥140/90), severe_hbp (≥160/100), high_sugar (random/PP ≥200, fasting ≥126), low_spo2 (&lt;94), fever (≥100.4 °F).</summary>
        public static List<string> Flags(Vitals v)
        {
            var f = new List<string>();
            if ((v.BpSys ?? 0) >= 140 || (v.BpDia ?? 0) >= 90) f.Add("hbp");
            if ((v.BpSys ?? 0) >= 160 || (v.BpDia ?? 0) >= 100) f.Add("severe_hbp");
            if (v.Sugar is int s && (v.SugarKind == "fasting" ? s >= 126 : s >= 200)) f.Add("high_sugar");
            if (v.Spo2 is int o && o > 0 && o < 94) f.Add("low_spo2");
            if (v.TempF is decimal t && t >= 100.4m) f.Add("fever");
            return f;
        }

        public static readonly Dictionary<string, string> FlagLabels = new()
        {
            ["hbp"] = "High BP (≥140/90)", ["severe_hbp"] = "Very high BP (≥160/100)", ["high_sugar"] = "High sugar", ["low_spo2"] = "Low oxygen (<94%)", ["fever"] = "Fever (≥100.4 °F)",
        };

        private static string Band(int? age) => age is int a ? DiseaseRegister.BandFor(a) : "unknown";
        private static double Pct(int n, int of) => of > 0 ? Math.Round(100.0 * n / of, 1) : 0;
        private static decimal? Per(decimal spent, int n) => spent > 0 && n > 0 ? Math.Round(spent / n) : null;

        private sealed class P
        {
            public Guid Id; public Guid CampId; public string Status = ""; public bool Referred; public bool Urgent; public string? Dept; public string Source = "";
            public int? Age; public string? Sex; public List<string> Conditions = new(); public List<string> Flags = new(); public bool Came; public bool Admitted; public string Block = "—"; public string District = "—";
        }

        /// <summary>The whole picture for camps held in the last <paramref name="days"/> days, optionally one district or block.</summary>
        public static async Task<object> PackAsync(IMarketingDbContext db, int days, string? district, string? block, CancellationToken ct, bool small = false)
        {
            var from = DateOnly.FromDateTime(IstClock.NowIst).AddDays(-days + 1);
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var cq = db.HealthCamps.AsNoTracking().Where(c => c.Date >= from && c.Date <= today && c.Status != "cancelled");
            if (!string.IsNullOrWhiteSpace(district)) cq = cq.Where(c => c.District == district);
            if (!string.IsNullOrWhiteSpace(block)) cq = cq.Where(c => c.Block == block);
            var camps = await cq.OrderByDescending(c => c.Date).ToListAsync(ct);
            if (camps.Count == 0) return new { days, district, block, camps = 0, note = "No health camps held in this period and place." };
            var ids = camps.Select(c => c.Id).ToList();
            var byCamp = camps.ToDictionary(c => c.Id);

            var raw = await db.CampPatients.AsNoTracking().Where(p => ids.Contains(p.CampId) && p.Status != "cancelled")
                .Select(p => new { p.Id, p.CampId, p.Status, p.ReferToHospital, p.Urgent, p.Department, p.Source, p.Age, p.Sex, p.Conditions, p.BpSystolic, p.BpDiastolic, p.Sugar, p.SugarKind, p.Spo2, p.TempF, p.LeadId })
                .ToListAsync(ct);

            // Came and admitted: from the referral desk (camp-<patient id>) or the patient's follow-up lead.
            var refs = await db.Referrals.AsNoTracking().Where(r => r.CampId != null && ids.Contains(r.CampId.Value))
                .Select(r => new { r.ClientId, r.Status, r.ArrivedAt, r.AdmittedAt }).ToListAsync(ct);
            var came = new HashSet<Guid>(); var admitted = new HashSet<Guid>();
            foreach (var r in refs)
            {
                if (!Guid.TryParse(r.ClientId.Replace("camp-", ""), out var pid)) continue;
                if (r.ArrivedAt != null || PatientResults.CameStages.Contains(r.Status)) came.Add(pid);
                if (r.AdmittedAt != null || PatientResults.AdmittedStages.Contains(r.Status)) { came.Add(pid); admitted.Add(pid); }
            }
            var leadIds = raw.Where(p => p.LeadId != null).Select(p => p.LeadId!.Value).Distinct().ToList();
            var leadStatus = leadIds.Count == 0 ? new Dictionary<Guid, string>() : await db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Status, ct);

            var people = raw.Select(p =>
            {
                var c = byCamp[p.CampId];
                var ls = p.LeadId != null ? leadStatus.GetValueOrDefault(p.LeadId.Value) : null;
                return new P
                {
                    Id = p.Id, CampId = p.CampId, Status = p.Status, Referred = p.ReferToHospital, Urgent = p.Urgent, Dept = string.IsNullOrWhiteSpace(p.Department) ? null : p.Department,
                    Source = p.Source, Age = p.Age, Sex = p.Sex, Conditions = CampBook.Codes(p.Conditions),
                    Flags = Flags(new Vitals(p.Age, p.Sex, p.BpSystolic, p.BpDiastolic, p.Sugar, p.SugarKind, p.Spo2, p.TempF)),
                    Came = came.Contains(p.Id) || ls is "arrived" or "admitted", Admitted = admitted.Contains(p.Id) || ls == "admitted",
                    Block = c.Block ?? "—", District = c.District ?? "—",
                };
            }).ToList();
            var att = people.Where(p => p.Status == "attended").ToList();
            var spent = camps.Sum(c => c.Spent);

            object Funnel(IEnumerable<P> ps, decimal cost)
            {
                var l = ps.ToList();
                var a = l.Count(p => p.Status == "attended"); var r = l.Count(p => p.Referred); var c = l.Count(p => p.Referred && p.Came); var ad = l.Count(p => p.Referred && p.Admitted);
                return new
                {
                    booked = l.Count, attended = a, noShowPct = Pct(l.Count(p => p.Status == "no_show"), l.Count), referred = r, referredPct = Pct(r, a),
                    came = c, cameOfReferredPct = Pct(c, r), admitted = ad,
                    spent = cost > 0 ? (decimal?)cost : null, perAttendee = Per(cost, a), perCame = Per(cost, c), perAdmitted = Per(cost, ad),
                };
            }

            // Screening: flags found in the vitals, and how many flagged people were referred.
            var measured = att.Count(p => raw.First(r => r.Id == p.Id) is var r && (r.BpSystolic != null || r.Sugar != null || r.Spo2 != null || r.TempF != null));
            var screening = FlagLabels.Keys.Select(f =>
            {
                var flagged = att.Where(p => p.Flags.Contains(f)).ToList();
                return new
                {
                    flag = f, label = FlagLabels[f], people = flagged.Count, ofMeasuredPct = Pct(flagged.Count, measured),
                    referred = flagged.Count(p => p.Referred), notReferred = flagged.Count(p => !p.Referred), came = flagged.Count(p => p.Came),
                    byAge = flagged.GroupBy(p => Band(p.Age)).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()),
                    bySex = flagged.GroupBy(p => p.Sex ?? "U").ToDictionary(g => g.Key, g => g.Count()),
                    topBlocks = flagged.GroupBy(p => p.Block).OrderByDescending(g => g.Count()).Take(small ? 3 : 5).Select(g => new { block = g.Key, n = g.Count(), ofAttendedPct = Pct(g.Count(), att.Count(x => x.Block == g.Key)) }),
                };
            }).Where(x => x.people > 0).ToList();

            // Conditions the doctors suspected, with who has them and whether they reached the hospital.
            var conditions = att.SelectMany(p => p.Conditions.Select(c => (c, p))).GroupBy(x => x.c).Select(g =>
            {
                var ps = g.Select(x => x.p).ToList();
                return new
                {
                    condition = CampBook.ConditionLabel(g.Key), dept = CampBook.DeptFor(g.Key), people = ps.Count, ofAttendedPct = Pct(ps.Count, att.Count),
                    referred = ps.Count(p => p.Referred), came = ps.Count(p => p.Referred && p.Came), admitted = ps.Count(p => p.Referred && p.Admitted),
                    women = ps.Count(p => p.Sex == "F"), men = ps.Count(p => p.Sex == "M"),
                    topAge = ps.GroupBy(p => Band(p.Age)).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault(),
                    topBlocks = ps.GroupBy(p => p.Block).OrderByDescending(x => x.Count()).Take(3).Select(x => $"{x.Key} {x.Count()}"),
                };
            }).OrderByDescending(x => x.people).Take(small ? 8 : 15).ToList();

            // Referrals by department: who gets sent, who comes, who is admitted.
            var byDept = att.Where(p => p.Referred).GroupBy(p => p.Dept ?? (p.Conditions.Count > 0 ? CampBook.DeptFor(p.Conditions[0]) : "Not set"))
                .Select(g => new { dept = g.Key, referred = g.Count(), came = g.Count(p => p.Came), cameOfReferredPct = Pct(g.Count(p => p.Came), g.Count()), admitted = g.Count(p => p.Admitted), urgentNotCome = g.Count(p => p.Urgent && !p.Came) })
                .OrderByDescending(x => x.referred).ToList();

            var byType = camps.GroupBy(c => c.CampType).Select(g => new
            {
                type = CampBook.TypeLabel(g.Key), camps = g.Count(),
                funnel = Funnel(people.Where(p => g.Any(c => c.Id == p.CampId)), g.Sum(c => c.Spent)),
            }).ToList();
            var byBlock = camps.GroupBy(c => (c.District ?? "—") + " / " + (c.Block ?? "—")).Select(g => new
            {
                place = g.Key, camps = g.Count(),
                funnel = Funnel(people.Where(p => g.Any(c => c.Id == p.CampId)), g.Sum(c => c.Spent)),
                topConditions = att.Where(p => g.Any(c => c.Id == p.CampId)).SelectMany(p => p.Conditions).GroupBy(x => x).OrderByDescending(x => x.Count()).Take(3).Select(x => $"{CampBook.ConditionLabel(x.Key)} {x.Count()}"),
            }).OrderByDescending(x => x.camps).Take(small ? 8 : 15).ToList();
            var bySource = people.GroupBy(p => p.Source).Select(g => new
            {
                source = g.Key, booked = g.Count(), attended = g.Count(p => p.Status == "attended"), noShowPct = Pct(g.Count(p => p.Status == "no_show"), g.Count()),
                referred = g.Count(p => p.Referred), came = g.Count(p => p.Referred && p.Came),
            }).OrderByDescending(x => x.booked).ToList();
            var perCamp = camps.Take(small ? 8 : 20).Select(c =>
            {
                var ps = people.Where(p => p.CampId == c.Id).ToList();
                return new
                {
                    camp = c.Title, date = c.Date.ToString("yyyy-MM-dd"), type = CampBook.TypeLabel(c.CampType), place = $"{c.Block ?? "—"}, {c.District ?? "—"}",
                    targetRegistrations = c.TargetRegistrations, targetReferrals = c.TargetReferrals, funnel = Funnel(ps, c.Spent),
                    top = ps.Where(p => p.Status == "attended").SelectMany(p => p.Conditions).GroupBy(x => x).OrderByDescending(x => x.Count()).Take(3).Select(x => CampBook.ConditionLabel(x.Key)),
                };
            }).ToList();

            var demographics = new
            {
                byAge = att.GroupBy(p => Band(p.Age)).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()),
                women = att.Count(p => p.Sex == "F"), men = att.Count(p => p.Sex == "M"),
            };
            var followUp = new
            {
                referredNotCome = att.Count(p => p.Referred && !p.Came),
                urgentNotCome = att.Count(p => p.Referred && p.Urgent && !p.Came),
                flaggedNotReferred = att.Count(p => p.Flags.Count > 0 && !p.Referred),
            };
            var months = camps.GroupBy(c => c.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(g => g.Key).Select(g => new
            {
                month = g.Key, camps = g.Count(), attended = att.Count(p => g.Any(c => c.Id == p.CampId)),
                top = att.Where(p => g.Any(c => c.Id == p.CampId)).SelectMany(p => p.Conditions).GroupBy(x => x).OrderByDescending(x => x.Count()).Take(3).Select(x => CampBook.ConditionLabel(x.Key)),
            }).ToList();

            // What people in these districts search for (Keywords), to set what camps find against demand.
            var districts = camps.Select(c => c.District).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct().ToList();
            var demand = await SearchDemandAsync(db, districts!, small ? 5 : 8, ct);

            return new
            {
                days, district, block,
                totals = Funnel(people, spent),
                camps = camps.Count, measuredVitals = measured,
                demographics, screening, conditions, referralsByDepartment = byDept, followUp,
                byCampType = byType, byPlace = byBlock, bySource, months, recentCamps = perCamp,
                searchDemand = demand,
                note = "Counts only. Flags come from vitals entered at the camp desk; people without vitals are not counted in flag rates. 'came' and 'admitted' come from the referral desk and the patient's lead.",
            };
        }

        /// <summary>Monthly searches per district for the biggest Keywords topics (Keyword Planner per district); empty until Keywords has run.</summary>
        public static async Task<object> SearchDemandAsync(IMarketingDbContext db, List<string> districts, int top, CancellationToken ct)
        {
            if (!await db.KwAreaVolumes.AnyAsync(ct)) return new { note = "Keywords hasn't fetched searches per district yet." };
            var rows = await (from a in db.KwAreaVolumes.AsNoTracking()
                              join k in db.KwKeywords.AsNoTracking() on a.KeywordId equals k.Id
                              join t in db.KwTopics.AsNoTracking() on k.TopicId equals t.Id
                              where districts.Count == 0 || districts.Contains(a.District)
                              select new { a.District, t.Name, t.Department, a.Volume }).ToListAsync(ct);
            return rows.GroupBy(r => r.District).Select(g => new
            {
                district = g.Key,
                topics = g.GroupBy(r => (r.Name, r.Department)).Select(x => new { topic = x.Key.Name, dept = x.Key.Department, searchesPerMonth = x.Sum(r => r.Volume) })
                    .OrderByDescending(x => x.searchesPerMonth).Take(top),
            }).ToList();
        }
    }
}
