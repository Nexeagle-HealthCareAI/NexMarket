using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Api.Security;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The set-up wizard a new clinic sees after signing up: six steps, each worked out from what is really set (not
    /// ticked by hand), and each one skippable. The wizard stays on Today until every step is done or skipped.
    /// </summary>
    public static class Setup
    {
        public const string SkippedKey = "setup.skipped";
        public const string SoftwareKey = "setup.software";

        public record Step(string Key, string Name, string What, bool Done, bool Skipped, string Note);

        public static readonly (string Key, string Name, string What)[] Steps =
        {
            ("clinic", "Your clinic", "Name, town and address that patients see"),
            ("doctors", "Doctors and OPD hours", "Who patients can book, and when"),
            ("whatsapp", "WhatsApp number", "Connect now or later"),
            ("software", "Hospital software", "1HMS, MocDoc, Insta or none"),
            ("team", "Your team", "Invite people, pick their roles"),
            ("security", "Sign-in security", "A sign-in code for every admin"),
        };

        public static readonly string[] SoftwareChoices = { "1hms", "mocdoc", "insta", "none" };

        public static HashSet<string> Skipped(IAppSettings s) =>
            (s.Get(SkippedKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(k => Steps.Any(x => x.Key == k)).ToHashSet();

        public record Facts(bool ClinicNamed, int Doctors, bool WhatsApp, string? Software, int People, int Admins, int AdminsWithCode);

        /// <summary>The six steps from the facts: pure, so it can be tested.</summary>
        public static List<Step> From(Facts f, HashSet<string> skipped)
        {
            Step S(int i, bool done, string note) => new(Steps[i].Key, Steps[i].Name, Steps[i].What, done, !done && skipped.Contains(Steps[i].Key), note);
            return new List<Step>
            {
                S(0, f.ClinicNamed, f.ClinicNamed ? "Done" : "Not filled in yet"),
                S(1, f.Doctors > 0, f.Doctors == 0 ? "No doctors yet" : f.Doctors == 1 ? "1 doctor" : $"{f.Doctors} doctors"),
                S(2, f.WhatsApp, f.WhatsApp ? "Connected" : "Not connected"),
                S(3, f.Software != null, f.Software switch { "1hms" => "1HMS", "mocdoc" => "MocDoc", "insta" => "Insta (Excel upload)", "none" => "None: arrivals marked by hand", _ => "Not chosen" }),
                S(4, f.People > 1, f.People <= 1 ? "Only you so far" : $"{f.People} people"),
                S(5, f.Admins > 0 && f.AdminsWithCode >= f.Admins, f.Admins == 0 ? "No admins" : $"{f.AdminsWithCode} of {f.Admins} admins"),
            };
        }

        public static async Task<List<Step>> StepsAsync(IMarketingDbContext db, IAppSettings settings, IWhatsAppSender wa, CancellationToken ct)
        {
            var p = PracticeProfile.Load(settings);
            var software = settings.Get(SoftwareKey);
            if (software == null && HmsConfig.Load(settings).Ready) software = "1hms";
            var people = await db.Agents.AsNoTracking().Where(a => a.IsActive).Select(a => new { a.Role, a.MfaEnabledAt }).ToListAsync(ct);
            var admins = people.Where(a => RoleChecks.CanonicalDashboardRole(a.Role) == RoleChecks.Admin).ToList();
            var facts = new Facts(
                !string.IsNullOrWhiteSpace(p.HospitalName) && !string.IsNullOrWhiteSpace(p.City),
                await db.Doctors.CountAsync(d => d.IsActive, ct),
                wa.IsConfigured,
                SoftwareChoices.Contains(software) ? software : null,
                people.Count, admins.Count, admins.Count(a => a.MfaEnabledAt != null));
            return From(facts, Skipped(settings));
        }
    }
}
