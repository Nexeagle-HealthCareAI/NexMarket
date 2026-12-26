using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The names NexMarket uses for this organisation: the doctor it markets, the hospital, the town and the WhatsApp
    /// assistant. An admin sets them in Departments &amp; doctors. The first organisation keeps the names it always had;
    /// every other organisation starts from its own name and neutral words ("the doctor", "the assistant").
    /// </summary>
    public class PracticeProfile
    {
        public const string Key = "practice.profile";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        /// <summary>The settings store, set once at start-up, so wording anywhere can use the current organisation's names.</summary>
        public static IAppSettings? Store { get; set; }

        /// <summary>The current organisation's names (the defaults when the store isn't set, as in tests).</summary>
        public static PracticeProfile Current => Store == null ? Defaults() : Load(Store);

        /// <summary>Full name as patients and Google know it, e.g. Dr Md Taquedis Noori.</summary>
        public string DoctorName { get; set; } = "";
        /// <summary>Short form for everyday sentences, e.g. Dr Noori.</summary>
        public string DoctorShort { get; set; } = "";
        /// <summary>Degree and specialty, e.g. MCh Urologist.</summary>
        public string DoctorTitle { get; set; } = "";
        /// <summary>The hospital's full name, e.g. Glisan Akbari Super Speciality Hospital.</summary>
        public string HospitalName { get; set; } = "";
        /// <summary>Short form, e.g. Glisan Akbari Hospital.</summary>
        public string HospitalShort { get; set; } = "";
        /// <summary>The town the hospital is in, e.g. Purnia.</summary>
        public string City { get; set; } = "";
        /// <summary>The full address, written the same way everywhere (website, Google listing, directories).</summary>
        public string Address { get; set; } = "";
        /// <summary>The WhatsApp assistant's name, e.g. Memo.</summary>
        public string AssistantName { get; set; } = "";

        /// <summary>The first organisation's names.</summary>
        public static PracticeProfile First() => new()
        {
            DoctorName = "Dr Md Taquedis Noori", DoctorShort = "Dr Noori", DoctorTitle = "MCh Urologist",
            HospitalName = "Glisan Akbari Super Speciality Hospital", HospitalShort = "Glisan Akbari Hospital", City = "Purnia",
            Address = "Glisan Akbari Super Speciality Hospital, Dharamshala Road, Line Bazar, Purnia, Bihar 854301",
            AssistantName = "Memo",
        };

        /// <summary>What an organisation starts with before an admin fills the names in.</summary>
        public static PracticeProfile Defaults() => OrgText.IsFirst ? First() : new PracticeProfile
        {
            DoctorShort = "the doctor", HospitalName = OrgText.Name, HospitalShort = OrgText.Name, AssistantName = "the assistant",
        };

        /// <summary>The saved names over the defaults: a blank saved field keeps the default.</summary>
        public static PracticeProfile Load(IAppSettings settings)
        {
            var p = Defaults();
            var raw = settings.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return p;
            PracticeProfile? saved;
            try { saved = JsonSerializer.Deserialize<PracticeProfile>(raw, Json); } catch (JsonException) { return p; }
            if (saved == null) return p;
            static string Pick(string mine, string fallback) => string.IsNullOrWhiteSpace(mine) ? fallback : mine.Trim();
            return new PracticeProfile
            {
                DoctorName = Pick(saved.DoctorName, p.DoctorName),
                DoctorShort = Pick(saved.DoctorShort, Pick(saved.DoctorName, p.DoctorShort)),
                DoctorTitle = Pick(saved.DoctorTitle, p.DoctorTitle),
                HospitalName = Pick(saved.HospitalName, p.HospitalName),
                HospitalShort = Pick(saved.HospitalShort, Pick(saved.HospitalName, p.HospitalShort)),
                City = Pick(saved.City, p.City),
                Address = Pick(saved.Address, p.Address),
                AssistantName = Pick(saved.AssistantName, p.AssistantName),
            };
        }

        /// <summary>Why the names can't be saved, or null.</summary>
        public string? Problem()
        {
            foreach (var (v, max, label) in new[] { (DoctorName, 120, "Doctor's name"), (DoctorShort, 60, "Short name"), (DoctorTitle, 120, "Degree and specialty"),
                (HospitalName, 160, "Hospital name"), (HospitalShort, 80, "Short hospital name"), (City, 80, "Town"), (Address, 300, "Address"), (AssistantName, 40, "Assistant's name") })
                if ((v ?? "").Length > max) return $"{label} is too long (at most {max} letters).";
            return null;
        }

        public Task SaveAsync(IAppSettings settings, string by, CancellationToken ct) =>
            settings.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(this, Json) }, Array.Empty<string>(), by, ct);

        /// <summary>The doctor's full name, or the short form when no full name is set.</summary>
        public string Doctor => string.IsNullOrWhiteSpace(DoctorName) ? DoctorShort : DoctorName;

        /// <summary>The doctor with degree, e.g. "Dr Md Taquedis Noori (MCh Urologist)".</summary>
        public string DoctorWithTitle => string.IsNullOrWhiteSpace(DoctorTitle) ? Doctor : $"{Doctor} ({DoctorTitle})";

        /// <summary>Hospital and town, e.g. "Glisan Akbari Super Speciality Hospital, Purnia".</summary>
        public string HospitalInTown => string.IsNullOrWhiteSpace(City) ? HospitalName : $"{HospitalName}, {City}";

        /// <summary>The word to look for in a Google listing or a search to know it is the doctor's own (his surname).</summary>
        public string? NameMark
        {
            get
            {
                var parts = (DoctorName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 ? parts[^1] : null;
            }
        }
    }
}
