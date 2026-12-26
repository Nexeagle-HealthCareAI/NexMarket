using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>What Google's Business Profile APIs said about the doctor's listing, fetched once a day.</summary>
    public sealed class ListingSnapshot
    {
        public DateTime? At { get; set; }
        public string? Location { get; set; }
        public string? Error { get; set; }
        /// <summary>Per part (info, attributes, photos, posts): why Google refused, when it did.</summary>
        public Dictionary<string, string> PartErrors { get; set; } = new();
        public string? Title { get; set; }
        public string? PrimaryCategory { get; set; }
        /// <summary>Google's id for the main category (categories/gcid:…), needed to add services.</summary>
        public string? PrimaryCategoryId { get; set; }
        /// <summary>The services exactly as Google holds them, so adding one keeps the rest.</summary>
        public string? ServiceItemsJson { get; set; }
        public string? HoursText { get; set; }
        public List<string> Categories { get; set; } = new();
        public string? Description { get; set; }
        public string? Phone { get; set; }
        public List<string> OtherPhones { get; set; } = new();
        public string? Website { get; set; }
        public string? Address { get; set; }
        public List<string> Hours { get; set; } = new();
        /// <summary>Holiday hours set on the listing (Google's specialHours), one per day.</summary>
        public List<SpecialDay> SpecialHours { get; set; } = new();
        /// <summary>Google's specialHourPeriods exactly as read, so adding holiday hours keeps the ones already there.</summary>
        public string? SpecialHoursJson { get; set; }
        public List<string> ServiceArea { get; set; } = new();
        public List<string> Services { get; set; } = new();
        public int Attributes { get; set; }
        public string? OpenStatus { get; set; }
        public string? MapsUri { get; set; }
        public string? ReviewUri { get; set; }
        public string? PlaceId { get; set; }
        public bool HasPendingEdits { get; set; }
        public bool HasGoogleUpdated { get; set; }
        /// <summary>Fields with an edit waiting for Google's review (Google's pendingMask, e.g. phoneNumbers, regularHours).
        /// The values above are the owner's version, so for these fields they are not yet what the public sees.</summary>
        public List<string> PendingFields { get; set; } = new();
        /// <summary>Fields where Google's public version differs from the owner's (diffMask).</summary>
        public List<string> GoogleDiffFields { get; set; } = new();
        /// <summary>What the public sees while an edit is pending: Google's version of the phone numbers, website and hours.</summary>
        public string? LivePhone { get; set; }
        public List<string> LiveOtherPhones { get; set; } = new();
        public string? LiveWebsite { get; set; }
        public List<string> LiveHours { get; set; } = new();
        public string? LiveDescription { get; set; }
        public int Photos { get; set; }
        public int PhotosLast30 { get; set; }
        public DateTime? LastPhotoAt { get; set; }
        public bool HasCover { get; set; }
        public bool HasLogo { get; set; }
        public Dictionary<string, int> PhotoKinds { get; set; } = new();
        public int Posts { get; set; }
        public DateTime? LastPostAt { get; set; }
        public int PostsLast30 { get; set; }
    }

    /// <summary>One day of holiday hours: open with times, or closed.</summary>
    public sealed record SpecialDay(string Date, bool Closed, string? Open, string? Close);

    /// <summary>National holidays the OPD stays open on (medical services run on them). Google asks for holiday hours on these days;
    /// without them the listing can say "Hours might differ" and patients may think the hospital is shut.</summary>
    public static class Holidays
    {
        public static readonly (int Month, int Day, string Name)[] National = { (1, 26, "Republic Day"), (8, 15, "Independence Day"), (10, 2, "Gandhi Jayanti") };

        /// <summary>National holidays from today up to the given number of days ahead.</summary>
        public static List<(DateOnly Date, string Name)> Upcoming(DateOnly today, int days)
        {
            var list = new List<(DateOnly, string)>();
            for (var y = today.Year; y <= today.AddDays(days).Year; y++)
                foreach (var (m, d, n) in National)
                {
                    var date = new DateOnly(y, m, d);
                    if (date >= today && date <= today.AddDays(days)) list.Add((date, n));
                }
            return list.OrderBy(x => x.Item1).ToList();
        }
    }

    public sealed record ListingCheck(string Key, string Label, bool Ok, double Weight, string Detail, string Fix, string Who);

    /// <summary>
    /// Phase 2 of the SEO engine: Dr Noori's Google listing, item by item (name, categories, description, hours, service
    /// area, services, photos, posts, reviews), scored out of 15, with what to fix and who fixes it. Reads only.
    /// </summary>
    public class SeoListing
    {
        public const string Key = "seo.listing";
        private const string Info = "https://mybusinessbusinessinformation.googleapis.com/v1/";
        private const string V4 = "https://mybusiness.googleapis.com/v4/";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private static readonly Regex Banned = new(@"\b(best|top|no\.?\s*1|number one|guarantee|cheapest|free)\b|सर्वश्रेष्ठ|बेस्ट|गारंटी", RegexOptions.IgnoreCase);

        private readonly IAppSettings _app;
        private readonly GoogleApi _google;
        private readonly IMarketingDbContext _db;
        private readonly ILogger<SeoListing> _log;

        public SeoListing(IAppSettings app, GoogleApi google, IMarketingDbContext db, ILogger<SeoListing> log) { _app = app; _google = google; _db = db; _log = log; }

        public ListingSnapshot Read() => ReadFrom(_app);
        public static ListingSnapshot ReadFrom(IAppSettings app)
        {
            var raw = app.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new ListingSnapshot();
            try { return JsonSerializer.Deserialize<ListingSnapshot>(raw, Json) ?? new ListingSnapshot(); } catch (JsonException) { return new ListingSnapshot(); }
        }

        private static string? S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        private static JsonElement O(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
        private static IEnumerable<JsonElement> A(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
        private static DateTime? T(JsonElement e, string name) => DateTime.TryParse(S(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

        /// <summary>Fetches the listing, its attributes, photos and posts from Google and saves the result.</summary>
        public async Task<ListingSnapshot> RefreshAsync(string by, CancellationToken ct)
        {
            var cfg = GoogleConfig.Load(_app);
            var s = new ListingSnapshot { At = DateTime.UtcNow, Location = cfg.GbpLocation };
            if (string.IsNullOrEmpty(cfg.RefreshToken) || string.IsNullOrEmpty(cfg.GbpLocation))
            {
                s.Error = "The Google Business Profile isn't connected yet (Google → Setup).";
                await SaveAsync(s, by, ct);
                return s;
            }

            const string mask = "name,title,phoneNumbers,categories,storefrontAddress,websiteUri,regularHours,specialHours,serviceArea,profile,openInfo,metadata,serviceItems";
            var info = await _google.GetAsync(cfg, $"{Info}{cfg.GbpLocation}?readMask={mask}", ct);
            if (info.Ok && info.Doc != null)
            {
                using var d = info.Doc;
                var r = d.RootElement;
                s.Title = S(r, "title");
                var cats = O(r, "categories");
                s.PrimaryCategory = S(O(cats, "primaryCategory"), "displayName");
                s.PrimaryCategoryId = S(O(cats, "primaryCategory"), "name");
                s.ServiceItemsJson = r.TryGetProperty("serviceItems", out var si) && si.ValueKind == JsonValueKind.Array ? si.GetRawText() : "[]";
                s.Categories = A(cats, "additionalCategories").Select(c => S(c, "displayName")).Where(x => x != null).Select(x => x!).ToList();
                s.Description = S(O(r, "profile"), "description");
                s.Phone = S(O(r, "phoneNumbers"), "primaryPhone");
                s.OtherPhones = A(O(r, "phoneNumbers"), "additionalPhones").Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
                s.Website = S(r, "websiteUri");
                var addr = O(r, "storefrontAddress");
                if (addr.ValueKind == JsonValueKind.Object)
                    s.Address = string.Join(", ", A(addr, "addressLines").Select(x => x.GetString()).Append(S(addr, "locality")).Append(S(addr, "administrativeArea")).Append(S(addr, "postalCode")).Where(x => !string.IsNullOrWhiteSpace(x)));
                s.Hours = HoursOf(r);
                var special = O(O(r, "specialHours"), "specialHourPeriods");
                s.SpecialHoursJson = special.ValueKind == JsonValueKind.Array ? special.GetRawText() : "[]";
                s.SpecialHours = SpecialOf(r);
                s.ServiceArea = A(O(O(r, "serviceArea"), "places"), "placeInfos").Select(p => S(p, "placeName")).Where(x => x != null).Select(x => x!).ToList();
                s.Services = A(r, "serviceItems").Select(i => S(O(i, "structuredServiceItem"), "serviceTypeId") ?? S(O(O(i, "freeFormServiceItem"), "label"), "displayName"))
                    .Where(x => x != null).Select(x => x!.StartsWith("job_type_id:") ? x[12..].Replace('_', ' ') : x).Distinct().ToList();
                s.OpenStatus = S(O(r, "openInfo"), "status");
                var meta = O(r, "metadata");
                s.MapsUri = S(meta, "mapsUri");
                s.ReviewUri = S(meta, "newReviewUri");
                s.PlaceId = S(meta, "placeId");
                s.HasPendingEdits = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("hasPendingEdits", out var pe) && pe.ValueKind == JsonValueKind.True;
                s.HasGoogleUpdated = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("hasGoogleUpdated", out var gu) && gu.ValueKind == JsonValueKind.True;
            }
            else s.PartErrors["info"] = Explain(info.Error, info.Status, "My Business Business Information API");

            // The read above returns the owner's version, pending edits included. When something is waiting for Google's
            // review, read Google's own version too, so the CRM shows what the public sees and which fields are pending.
            if (s.HasPendingEdits || s.HasGoogleUpdated)
            {
                var upd = await _google.GetAsync(cfg, $"{Info}{cfg.GbpLocation}:getGoogleUpdated?readMask=phoneNumbers,websiteUri,regularHours,profile", ct);
                if (upd.Ok && upd.Doc != null)
                {
                    using var d = upd.Doc;
                    var r = d.RootElement;
                    // "metadata" is Google's own bookkeeping, not a field anyone edited.
                    static List<string> Mask(string? m) => (m ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(f => !f.StartsWith("metadata")).ToList();
                    s.PendingFields = Mask(S(r, "pendingMask"));
                    s.GoogleDiffFields = Mask(S(r, "diffMask"));
                    var loc = O(r, "location");
                    s.LivePhone = S(O(loc, "phoneNumbers"), "primaryPhone");
                    s.LiveOtherPhones = A(O(loc, "phoneNumbers"), "additionalPhones").Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
                    s.LiveWebsite = S(loc, "websiteUri");
                    s.LiveHours = HoursOf(loc);
                    s.LiveDescription = S(O(loc, "profile"), "description");
                }
                else _log.LogInformation("getGoogleUpdated failed: {Status} {Error}", upd.Status, upd.Error);
            }

            var attrs = await _google.GetAsync(cfg, $"{Info}{cfg.GbpLocation}/attributes", ct);
            if (attrs.Ok && attrs.Doc != null) { using var d = attrs.Doc; s.Attributes = A(d.RootElement, "attributes").Count(); }
            else s.PartErrors["attributes"] = Explain(attrs.Error, attrs.Status, "My Business Business Information API");

            if (!string.IsNullOrEmpty(cfg.GbpAccount))
            {
                var media = await _google.GetAsync(cfg, $"{V4}{cfg.GbpAccount}/{cfg.GbpLocation}/media?pageSize=100", ct);
                if (media.Ok && media.Doc != null)
                {
                    using var d = media.Doc;
                    var items = A(d.RootElement, "mediaItems").ToList();
                    s.Photos = d.RootElement.TryGetProperty("totalMediaItemCount", out var tc) && tc.TryGetInt32(out var n) ? n : items.Count;
                    var times = items.Select(i => T(i, "createTime")).Where(x => x != null).Select(x => x!.Value).ToList();
                    s.LastPhotoAt = times.Count > 0 ? times.Max() : null;
                    s.PhotosLast30 = times.Count(t => t >= DateTime.UtcNow.AddDays(-30));
                    var kinds = items.Select(i => S(O(i, "locationAssociation"), "category") ?? "OTHER").ToList();
                    s.PhotoKinds = kinds.GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());
                    s.HasCover = kinds.Contains("COVER");
                    s.HasLogo = kinds.Contains("PROFILE") || kinds.Contains("LOGO");
                }
                else s.PartErrors["photos"] = Explain(media.Error, media.Status, "Google My Business API");

                var posts = await _google.GetAsync(cfg, $"{V4}{cfg.GbpAccount}/{cfg.GbpLocation}/localPosts?pageSize=100", ct);
                if (posts.Ok && posts.Doc != null)
                {
                    using var d = posts.Doc;
                    var items = A(d.RootElement, "localPosts").Where(p => S(p, "state") is null or "LIVE").ToList();
                    s.Posts = items.Count;
                    var times = items.Select(p => T(p, "createTime")).Where(x => x != null).Select(x => x!.Value).ToList();
                    s.LastPostAt = times.Count > 0 ? times.Max() : null;
                    s.PostsLast30 = times.Count(t => t >= DateTime.UtcNow.AddDays(-30));
                }
                else s.PartErrors["posts"] = Explain(posts.Error, posts.Status, "Google My Business API");
            }
            else s.PartErrors["photos"] = s.PartErrors["posts"] = "The Business Profile account isn't saved (Google → Setup), so photos and posts can't be read.";

            if (s.PartErrors.Count == 4) s.Error = "Google didn't answer for any part of the listing. " + s.PartErrors["info"];
            await SaveAsync(s, by, ct);
            return s;
        }

        private static string FieldName(string mask) => mask.Split('.')[0] switch
        {
            "phoneNumbers" => "phone numbers",
            "regularHours" => "opening hours",
            "specialHours" => "holiday hours",
            "websiteUri" => "website link",
            "profile" => "description",
            "serviceItems" => "services",
            "serviceArea" => "service area",
            "title" => "name",
            "categories" => "categories",
            "storefrontAddress" => "address",
            var other => other,
        };

        private static string? DateOf(JsonElement d) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("year", out var y) && d.TryGetProperty("month", out var m) && d.TryGetProperty("day", out var dd)
            ? $"{y.GetInt32():0000}-{m.GetInt32():00}-{dd.GetInt32():00}" : null;
        private static string? TimeOf(JsonElement t) => t.ValueKind == JsonValueKind.Object ? $"{(t.TryGetProperty("hours", out var h) ? h.GetInt32() : 0):00}:{(t.TryGetProperty("minutes", out var m) ? m.GetInt32() : 0):00}" : null;

        /// <summary>The listing's holiday hours, one entry per day (a period over several days counts for each of them).</summary>
        public static List<SpecialDay> SpecialOf(JsonElement loc)
        {
            var list = new List<SpecialDay>();
            foreach (var p in A(O(loc, "specialHours"), "specialHourPeriods"))
            {
                if (DateOf(O(p, "startDate")) is not string start || !DateOnly.TryParse(start, CultureInfo.InvariantCulture, out var from)) continue;
                var to = DateOf(O(p, "endDate")) is string end && DateOnly.TryParse(end, CultureInfo.InvariantCulture, out var e) && e >= from && e <= from.AddDays(31) ? e : from;
                var closed = p.TryGetProperty("closed", out var c) && c.ValueKind == JsonValueKind.True;
                for (var d = from; d <= to; d = d.AddDays(1))
                    list.Add(new SpecialDay(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), closed, closed ? null : TimeOf(O(p, "openTime")), closed ? null : TimeOf(O(p, "closeTime"))));
            }
            return list;
        }

        private static List<string> HoursOf(JsonElement loc) => A(O(loc, "regularHours"), "periods").Select(p =>
        {
            string Tm(JsonElement t) => t.ValueKind == JsonValueKind.Object ? $"{(t.TryGetProperty("hours", out var h) ? h.GetInt32() : 0):00}:{(t.TryGetProperty("minutes", out var m) ? m.GetInt32() : 0):00}" : "00:00";
            return $"{S(p, "openDay")} {Tm(O(p, "openTime"))}–{Tm(O(p, "closeTime"))}";
        }).ToList();

        /// <summary>True when an edit to this listing field (description, website, phone, hours, services) waits for Google's review.</summary>
        public static bool IsPending(ListingSnapshot s, string field) => field switch
        {
            "phone" => s.PendingFields.Any(f => f.StartsWith("phoneNumbers")),
            "website" => s.PendingFields.Contains("websiteUri"),
            "hours" => s.PendingFields.Any(f => f.StartsWith("regularHours")),
            "holidays" => s.PendingFields.Any(f => f.StartsWith("specialHours")),
            "description" => s.PendingFields.Any(f => f.StartsWith("profile")),
            "services" => s.PendingFields.Any(f => f.StartsWith("serviceItems")),
            _ => false,
        };

        private static string Explain(string? error, int status, string api) =>
            status == 403 && (error ?? "").Contains("disabled", StringComparison.OrdinalIgnoreCase) || (error ?? "").Contains("has not been used", StringComparison.OrdinalIgnoreCase)
                ? $"The {api} is not turned on in the Google Cloud project. A developer turns it on (APIs & Services → Library); nothing else changes."
                : status == 429 ? "Google's limit for this API was reached; it tries again tomorrow." : error ?? $"Google said {status}.";

        private Task SaveAsync(ListingSnapshot s, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(s, Json) }, Array.Empty<string>(), by, ct);

        /// <summary>The listing checklist. Weights add up to 15 once scaled; items Google didn't answer for aren't counted.</summary>
        public static List<ListingCheck> Checks(ListingSnapshot s, double? replyRate, DateOnly? today = null)
        {
            var list = new List<ListingCheck>();
            var names = PracticeProfile.Current;
            var doc = names.DoctorShort;
            if (!s.PartErrors.ContainsKey("info") && s.At != null)
            {
                var title = s.Title ?? "";
                var stuffed = title.Length > 40 || Regex.IsMatch(title, @"urolog|purnia|purnea|kidney|stone|hospital|specialist|best|clinic", RegexOptions.IgnoreCase);
                list.Add(new("name", "Listing name", (names.NameMark == null || title.Contains(names.NameMark, StringComparison.OrdinalIgnoreCase)) && !stuffed, 1,
                    title.Length == 0 ? "No name." : $"“{title}”",
                    stuffed ? $"Use the doctor's real name only ({names.Doctor}). Extra words like a town or a treatment in the name break Google's rules and can get the listing suspended."
                        : $"The name should be the doctor's real name, {names.Doctor}.", "The team (in the Business Profile)"));
                var primary = s.PrimaryCategory ?? "";
                list.Add(new("category", "Main category", primary.Contains("Urolog", StringComparison.OrdinalIgnoreCase), 2,
                    primary.Length == 0 ? "No main category." : primary,
                    "Set the main category to Urologist. It is the strongest signal for “urologist near me” on the map.", "The team (in the Business Profile)"));
                list.Add(new("categories", "Other categories", s.Categories.Count >= 1, 0.5,
                    s.Categories.Count == 0 ? "None." : string.Join(", ", s.Categories),
                    $"Add one or two more that are true for {doc}, such as Doctor or Andrologist (only if he offers it). Don't add hospital categories to a doctor's listing.", "The team (in the Business Profile)"));
                var desc = s.Description ?? "";
                var towns = SeoEngine.Towns.Count(t => t.Words.Any(w => desc.Contains(w, StringComparison.OrdinalIgnoreCase)));
                var banned = Banned.Match(desc);
                list.Add(new("description", "Description", desc.Length >= 250 && towns >= 2 && !banned.Success, 1.5,
                    desc.Length == 0 ? "No description." : $"{desc.Length} of 750 letters; names {towns} towns" + (banned.Success ? $"; uses “{banned.Value}”" : ""),
                    banned.Success ? $"Take out “{banned.Value}”: NMC rules and Google both object to it." : "Write 500 to 750 letters in plain words: MCh urologist, what he treats, OPD 10 am to 4 pm, the hospital and Line Bazar, and the towns patients come from (Purnia, Kishanganj, Araria, Katihar, Madhepura, Uttar Dinajpur, Malda). No superlatives or fees.",
                    $"Claude drafts, {doc} approves, the team pastes it"));
                var phonePending = IsPending(s, "phone");
                list.Add(new("phone", "Phone number", !string.IsNullOrEmpty(phonePending ? s.LivePhone : s.Phone), 1,
                    phonePending
                        ? $"Public now: {string.Join(", ", new[] { s.LivePhone }.Concat(s.LiveOtherPhones).Where(x => !string.IsNullOrEmpty(x)))}. Waiting for Google's review: {string.Join(", ", new[] { s.Phone }.Concat(s.OtherPhones).Where(x => !string.IsNullOrEmpty(x)))}."
                        : s.Phone ?? "None.",
                    phonePending ? "Google is reviewing the new numbers (it can take up to 7 days). Don't edit the phone again meanwhile; each new edit can restart the review." : "Add the number the OPD desk answers.",
                    "The team (in the Business Profile)"));
                var site = s.Website ?? "";
                list.Add(new("website", "Website link", site.Length > 0 && site.Contains("utm_", StringComparison.OrdinalIgnoreCase), 1,
                    site.Length == 0 ? "None." : site,
                    site.Length == 0 ? $"Link the listing to {doc}'s page on the website." : "Add ?utm_source=google&utm_medium=organic&utm_campaign=gbp to the link so visits from the listing are counted separately in Analytics.",
                    "The team (in the Business Profile)"));
                list.Add(new("address", "Address", (s.Address ?? "").Length > 10, 0.5, s.Address ?? "None.", $"The address must match the website and every directory word for word: {(names.Address.Length > 0 ? names.Address : names.HospitalInTown)}.", "The team"));
                list.Add(new("hours", "Opening hours", s.Hours.Count >= 5, 1, s.Hours.Count == 0 ? "Not set." : $"{s.Hours.Count} periods set",
                    "Set OPD hours (10 am to 4 pm) for every day he sees patients, and add special hours for holidays.", "The team (in the Business Profile)"));
                // Holiday hours: medical services stay open on national holidays, so each coming one should carry holiday hours
                // marked open (10 am to 4 pm). Without them Google can show "Hours might differ"; marked closed would turn patients away.
                var day = today ?? AttendanceService.TodayIst;
                var coming = Holidays.Upcoming(day, 60);
                if (coming.Count > 0)
                {
                    var byDate = s.SpecialHours.GroupBy(x => x.Date).ToDictionary(g => g.Key, g => g.First());
                    string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var missing = coming.Where(h => !byDate.ContainsKey(D(h.Date))).ToList();
                    var closed = coming.Where(h => byDate.TryGetValue(D(h.Date), out var sd) && sd.Closed).ToList();
                    string Name((DateOnly Date, string Name) h) => $"{h.Name} ({h.Date:d MMM yyyy})";
                    var detail = string.Join("; ", coming.Select(h => byDate.TryGetValue(D(h.Date), out var sd)
                        ? $"{Name(h)}: {(sd.Closed ? "set as closed" : $"open {sd.Open}–{sd.Close}")}" : $"{Name(h)}: no holiday hours"));
                    list.Add(new("holidays", "Holiday hours", missing.Count == 0 && closed.Count == 0, 0.5, detail,
                        closed.Count > 0
                            ? $"The OPD runs on national holidays, but the listing says closed on {string.Join(", ", closed.Select(Name))}. Change it to open 10 am to 4 pm."
                            : $"Medical services stay open on national holidays. Add holiday hours, open 10 am to 4 pm, for {string.Join(", ", missing.Select(Name))}, so Google shows the listing open instead of “Hours might differ”.",
                        "Claude proposes holiday hours, an admin presses Apply"));
                }
                list.Add(new("area", "Service area", s.ServiceArea.Count >= 4, 1, s.ServiceArea.Count == 0 ? "None." : string.Join(", ", s.ServiceArea),
                    "Add the districts patients come from: Purnia, Kishanganj, Araria, Katihar, Madhepura, Uttar Dinajpur, Malda (up to 20 places).", "The team (in the Business Profile)"));
                list.Add(new("services", "Services", s.Services.Count >= 5, 1, s.Services.Count == 0 ? "None." : $"{s.Services.Count}: " + string.Join(", ", s.Services.Take(8)),
                    "List what he treats in the words people search: kidney stone (pathri), prostate, urine infection, RIRS, TURP, cystoscopy, hydrocele, circumcision.", "Claude drafts, the team adds them"));
                list.Add(new("updates", "Edits by Google", !s.HasGoogleUpdated && !s.HasPendingEdits, 0.5,
                    s.PendingFields.Count > 0 ? $"Waiting for Google's review: {string.Join(", ", s.PendingFields.Select(FieldName).Distinct())}."
                        : s.HasGoogleUpdated ? "Google changed something on the listing." : s.HasPendingEdits ? "An edit is waiting for Google's review." : "None waiting.",
                    s.PendingFields.Count > 0 && !s.HasGoogleUpdated ? "Nothing to do but wait: Google publishes reviewed edits within about 7 days. Avoid editing those fields again meanwhile."
                        : "Open the Business Profile, check Google's suggested changes and accept or reject each one.", "The team"));
            }
            if (!s.PartErrors.ContainsKey("attributes") && s.At != null)
                list.Add(new("attributes", "Attributes", s.Attributes >= 3, 0.5, $"{s.Attributes} set", "Fill the ones that are true: wheelchair-accessible entrance, appointments, online care, languages.", "The team (in the Business Profile)"));
            if (!s.PartErrors.ContainsKey("photos") && s.At != null)
            {
                list.Add(new("photos", "Photos", s.Photos >= 20, 1.5, $"{s.Photos} photos", "Aim for 20 or more real photos: the building from Dharamshala Road, the entrance sign, reception, OPD room, equipment. No patient faces, no doctor photo in promotion.", "The team (phone camera)"));
                list.Add(new("photos-new", "New photos", s.PhotosLast30 >= 2, 1, s.LastPhotoAt == null ? "No dated photos." : $"{s.PhotosLast30} in 30 days; last on {s.LastPhotoAt:d MMM yyyy}", "Add two or three new photos a month; fresh photos keep the listing active.", "The team"));
                list.Add(new("cover", "Cover and logo", s.HasCover && s.HasLogo, 0.5, $"Cover {(s.HasCover ? "set" : "missing")}, logo {(s.HasLogo ? "set" : "missing")}", "Set a cover photo (the hospital front) and the hospital logo.", "The team"));
            }
            if (!s.PartErrors.ContainsKey("posts") && s.At != null)
                list.Add(new("posts", "Posts", s.LastPostAt != null && s.LastPostAt >= DateTime.UtcNow.AddDays(-8), 1.5,
                    s.LastPostAt == null ? "No live posts." : $"{s.PostsLast30} in 30 days; last on {s.LastPostAt:d MMM}",
                    "Post at least once a week. The Monday Brand Studio job writes a Google post text (gbp) for every post; approve it and post it.", $"Claude writes, {doc} approves, the team posts"));
            if (replyRate != null)
                list.Add(new("replies", "Review replies", replyRate >= 0.9, 1, $"{replyRate:P0} of reviews have a reply", "Reply to every review; the 9 am job replies to 20 a day.", "Claude (daily job)"));
            if (s.At != null)
                list.Add(new("review-link", "Review link", !string.IsNullOrEmpty(s.ReviewUri), 0.5, s.ReviewUri ?? "Not available from Google.", "Google gives the link once the listing is verified.", "The team"));
            return list;
        }

        public static (double Score, bool Measured) Score(List<ListingCheck> checks)
        {
            var max = checks.Sum(c => c.Weight);
            return max <= 0 ? (0, false) : (Math.Round(15 * checks.Where(c => c.Ok).Sum(c => c.Weight) / max, 1), true);
        }

        public async Task<double?> ReplyRateAsync(CancellationToken ct)
        {
            var total = await _db.GoogleReviews.CountAsync(ct);
            return total == 0 ? null : (double)await _db.GoogleReviews.CountAsync(r => r.ReplyText != null, ct) / total;
        }

        /// <summary>Review figures for the Google listing tab: stars, replies, reply time and new reviews by month.</summary>
        public async Task<object> ReviewStatsAsync(CancellationToken ct)
        {
            var rows = await _db.GoogleReviews.AsNoTracking().Select(r => new { r.Stars, r.PostedAt, r.ReplyText, r.RepliedAt, r.Comment }).ToListAsync(ct);
            if (rows.Count == 0) return new { count = 0 };
            var replied = rows.Where(r => r.RepliedAt != null && r.RepliedAt >= r.PostedAt).Select(r => (r.RepliedAt!.Value - r.PostedAt).TotalHours).OrderBy(h => h).ToList();
            var start = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-11);
            var months = Enumerable.Range(0, 12).Select(i => start.AddMonths(i)).Select(m => new
            {
                month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                count = rows.Count(r => r.PostedAt >= m && r.PostedAt < m.AddMonths(1)),
                stars = rows.Where(r => r.PostedAt >= m && r.PostedAt < m.AddMonths(1)).Select(r => (double?)r.Stars).Average(),
            });
            return new
            {
                count = rows.Count,
                rating = Math.Round(rows.Average(r => r.Stars), 2),
                stars = Enumerable.Range(1, 5).Reverse().Select(n => new { stars = n, count = rows.Count(r => r.Stars == n) }),
                unanswered = rows.Count(r => r.ReplyText == null),
                withText = rows.Count(r => !string.IsNullOrWhiteSpace(r.Comment)),
                medianReplyHours = replied.Count == 0 ? (double?)null : Math.Round(replied[replied.Count / 2], 1),
                last30 = rows.Count(r => r.PostedAt >= DateTime.UtcNow.AddDays(-30)),
                months,
            };
        }
    }
}
