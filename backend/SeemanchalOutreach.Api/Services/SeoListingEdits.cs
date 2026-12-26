using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    public sealed class ListingService { public string Name { get; set; } = ""; public string? Description { get; set; } }

    /// <summary>A change to Dr Noori's Google listing, proposed by Claude or the team, applied only when a person confirms it.</summary>
    public sealed class ListingEdit
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        /// <summary>description | website | phone | hours | services | holidays</summary>
        public string Field { get; set; } = "";
        /// <summary>description or website: the new text.</summary>
        public string? Text { get; set; }
        /// <summary>hours: days (MONDAY…SUNDAY) and HH:mm times.</summary>
        public List<string> Days { get; set; } = new();
        public string? Open { get; set; }
        public string? Close { get; set; }
        /// <summary>holidays: the days (yyyy-MM-dd) to set holiday hours for, open from Open to Close (or closed when Closed).</summary>
        public List<string> Dates { get; set; } = new();
        public bool Closed { get; set; }
        /// <summary>phone: the other numbers to show besides the main one (Text), up to two; empty removes them.</summary>
        public List<string> OtherPhones { get; set; } = new();
        /// <summary>services: the ones to add (existing ones are kept).</summary>
        public List<ListingService> Services { get; set; } = new();
        public string? Current { get; set; }
        public string Why { get; set; } = "";
        /// <summary>proposed | applied | rejected | failed</summary>
        public string Status { get; set; } = "proposed";
        public string ProposedBy { get; set; } = "";
        public DateTime ProposedAt { get; set; } = DateTime.UtcNow;
        public string? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? Error { get; set; }
    }

    /// <summary>
    /// The rest of the Google listing work (card #80): edits to the listing proposed here and sent to Google only after a person
    /// confirms each one, what reviewers talk about, and whether the listing and the website say the same thing.
    /// </summary>
    public class SeoListingEdits
    {
        public const string Key = "seo.listingEdits";
        public static readonly string[] Fields = { "description", "website", "phone", "hours", "services", "holidays" };
        public static readonly string[] DayNames = { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY", "SUNDAY" };
        private static readonly Regex Time = new(@"^([01]\d|2[0-3]):[0-5]\d$");
        private static readonly Regex Banned = new(@"\b(best|top|no\.?\s*1|number one|guarantee[d]?|cheapest|100\s*%|cure[sd]?)\b|सर्वश्रेष्ठ|बेस्ट|गारंटी|छूट", RegexOptions.IgnoreCase);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private const string Info = "https://mybusinessbusinessinformation.googleapis.com/v1/";

        private readonly IAppSettings _app;
        private readonly GoogleApi _google;
        private readonly SeoListing _listing;
        private readonly IMarketingDbContext _db;
        public SeoListingEdits(IAppSettings app, GoogleApi google, SeoListing listing, IMarketingDbContext db) { _app = app; _google = google; _listing = listing; _db = db; }

        public List<ListingEdit> All()
        {
            var raw = _app.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<ListingEdit>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }
        private Task SaveAsync(List<ListingEdit> list, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(list.OrderByDescending(e => e.ProposedAt).Take(100).ToList(), Json) }, Array.Empty<string>(), by, ct);

        /// <summary>Checks a proposal; null when it is fine, otherwise why not.</summary>
        public static string? Validate(ListingEdit e)
        {
            switch (e.Field)
            {
                case "description":
                    var t = (e.Text ?? "").Trim();
                    if (t.Length < 100 || t.Length > 750) return "The description must be 100 to 750 letters.";
                    if (Regex.IsMatch(t, @"https?://|www\.", RegexOptions.IgnoreCase)) return "Google doesn't allow links in the description.";
                    var b = Banned.Match(t);
                    return b.Success ? $"Take out “{b.Value}”: NMC rules don't allow it." : null;
                case "website":
                    return Uri.TryCreate(e.Text, UriKind.Absolute, out var u) && u.Scheme == "https" ? null : "The website link must be a full https:// address.";
                case "phone":
                    if (Phone(e.Text) == null) return "The main number must be a 10-digit Indian mobile or landline number (with or without +91).";
                    if (e.OtherPhones.Count > 2) return "Google shows up to two other numbers.";
                    if (e.OtherPhones.Any(p => Phone(p) == null)) return "Each other number must be a 10-digit Indian number.";
                    return null;
                case "hours":
                    if (e.Days.Count == 0 || e.Days.Any(d => !DayNames.Contains(d))) return "Pick the days (MONDAY to SUNDAY).";
                    if (!Time.IsMatch(e.Open ?? "") || !Time.IsMatch(e.Close ?? "") || string.CompareOrdinal(e.Open, e.Close) >= 0) return "Opening and closing times must be HH:mm, opening first.";
                    return null;
                case "services":
                    if (e.Services.Count == 0 || e.Services.Count > 15) return "Add 1 to 15 services.";
                    foreach (var s in e.Services)
                    {
                        if (string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 120) return "Each service needs a name under 120 letters.";
                        if ((s.Description ?? "").Length > 300) return "A service description must be under 300 letters.";
                        var m = Banned.Match(s.Name + " " + s.Description);
                        if (m.Success) return $"Take out “{m.Value}”: NMC rules don't allow it.";
                    }
                    return null;
                case "holidays":
                    if (e.Dates.Count == 0 || e.Dates.Count > 15) return "Give 1 to 15 days (yyyy-MM-dd).";
                    var today = AttendanceService.TodayIst;
                    foreach (var d in e.Dates)
                    {
                        if (!DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return $"“{d}” isn't a date (yyyy-MM-dd).";
                        if (day < today || day > today.AddDays(400)) return $"{d} must be from today up to a year ahead.";
                    }
                    if (!e.Closed && (!Time.IsMatch(e.Open ?? "") || !Time.IsMatch(e.Close ?? "") || string.CompareOrdinal(e.Open, e.Close) >= 0)) return "Opening and closing times must be HH:mm, opening first.";
                    return null;
                default: return "Field must be description, website, phone, hours, services or holidays.";
            }
        }

        public async Task<(ListingEdit? Edit, string? Error)> ProposeAsync(ListingEdit e, string by, CancellationToken ct)
        {
            e.Field = (e.Field ?? "").Trim().ToLowerInvariant();
            e.Days = e.Days.Select(d => d.Trim().ToUpperInvariant()).Distinct().ToList();
            e.Dates = e.Dates.Select(d => d.Trim()).Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList();
            if (e.Field == "holidays" && !e.Closed) { e.Open ??= "10:00"; e.Close ??= "16:00"; }
            var err = Validate(e);
            if (err != null) return (null, err);
            if (string.IsNullOrWhiteSpace(e.Why)) return (null, "Say why the change helps.");
            var snap = _listing.Read();
            e.Current = e.Field switch
            {
                "description" => snap.Description, "website" => snap.Website,
                "phone" => string.Join(", ", new[] { snap.Phone }.Concat(snap.OtherPhones).Where(x => !string.IsNullOrWhiteSpace(x))),
                "hours" => snap.Hours.Count > 0 ? string.Join("; ", snap.Hours) : null,
                "services" => snap.Services.Count > 0 ? string.Join(", ", snap.Services) : null,
                "holidays" => string.Join("; ", e.Dates.Select(d => snap.SpecialHours.FirstOrDefault(x => x.Date == d) is SpecialDay sd
                    ? $"{d}: {(sd.Closed ? "closed" : $"{sd.Open}–{sd.Close}")}" : $"{d}: not set")),
                _ => null,
            };
            var list = All();
            // One open proposal per field: a newer one replaces it.
            list.RemoveAll(x => x.Field == e.Field && x.Status == "proposed");
            e.Id = Guid.NewGuid(); e.Status = "proposed"; e.ProposedBy = by; e.ProposedAt = DateTime.UtcNow; e.DecidedAt = null; e.DecidedBy = null; e.Error = null;
            e.Why = e.Why.Trim();
            list.Add(e);
            await SaveAsync(list, by, ct);
            return (e, null);
        }

        public async Task<string?> RejectAsync(Guid id, string by, CancellationToken ct)
        {
            var list = All();
            var e = list.FirstOrDefault(x => x.Id == id);
            if (e == null || e.Status != "proposed") return "That proposal isn't open.";
            e.Status = "rejected"; e.DecidedBy = by; e.DecidedAt = DateTime.UtcNow;
            await SaveAsync(list, by, ct);
            return null;
        }

        /// <summary>Sends one confirmed proposal to Google, then reads the listing again.</summary>
        public async Task<string?> ApplyAsync(Guid id, string by, CancellationToken ct)
        {
            var list = All();
            var e = list.FirstOrDefault(x => x.Id == id);
            if (e == null || e.Status != "proposed") return "That proposal isn't open.";
            var err = Validate(e);
            if (err != null) return err;
            var cfg = GoogleConfig.Load(_app);
            if (string.IsNullOrEmpty(cfg.GbpLocation)) return "The Google Business Profile isn't connected (Google → Setup).";
            var snap = _listing.Read();

            string mask; object body;
            switch (e.Field)
            {
                case "description": mask = "profile.description"; body = new { profile = new { description = e.Text!.Trim() } }; break;
                case "website": mask = "websiteUri"; body = new { websiteUri = e.Text!.Trim() }; break;
                case "phone":
                    mask = "phoneNumbers";
                    body = new { phoneNumbers = new { primaryPhone = Phone(e.Text)!, additionalPhones = e.OtherPhones.Select(p => Phone(p)!).Where(p => p != Phone(e.Text)).Distinct().ToArray() } };
                    break;
                case "hours":
                    var (oh, om) = (int.Parse(e.Open![..2], CultureInfo.InvariantCulture), int.Parse(e.Open[3..], CultureInfo.InvariantCulture));
                    var (chh, cm) = (int.Parse(e.Close![..2], CultureInfo.InvariantCulture), int.Parse(e.Close[3..], CultureInfo.InvariantCulture));
                    mask = "regularHours";
                    body = new { regularHours = new { periods = e.Days.OrderBy(d => Array.IndexOf(DayNames, d)).Select(d => new
                    {
                        openDay = d, openTime = new { hours = oh, minutes = om }, closeDay = d, closeTime = new { hours = chh, minutes = cm },
                    }) } };
                    break;
                case "services":
                    if (string.IsNullOrEmpty(snap.PrimaryCategoryId)) return "Read the listing again first (the main category's id is needed to add services).";
                    var items = JsonNode.Parse(snap.ServiceItemsJson ?? "[]") as JsonArray ?? new JsonArray();
                    var have = items.Select(i => i?["freeFormServiceItem"]?["label"]?["displayName"]?.GetValue<string>()?.Trim().ToLowerInvariant()).Where(x => x != null).ToHashSet();
                    foreach (var s in e.Services.Where(s => !have.Contains(s.Name.Trim().ToLowerInvariant())))
                        items.Add(new JsonObject
                        {
                            ["freeFormServiceItem"] = new JsonObject
                            {
                                ["category"] = snap.PrimaryCategoryId,
                                ["label"] = new JsonObject { ["displayName"] = s.Name.Trim(), ["description"] = s.Description?.Trim() ?? "", ["languageCode"] = "en" },
                            },
                        });
                    mask = "serviceItems"; body = new { serviceItems = items };
                    break;
                case "holidays":
                    // Keep holiday hours already set for other days; replace the ones for these days.
                    var periods = (JsonNode.Parse(snap.SpecialHoursJson ?? "[]") as JsonArray ?? new JsonArray())
                        .Where(p => p?["startDate"] is JsonObject sdt && !e.Dates.Contains($"{sdt["year"]?.GetValue<int>():0000}-{sdt["month"]?.GetValue<int>():00}-{sdt["day"]?.GetValue<int>():00}"))
                        .Select(p => p!.DeepClone()).ToList();
                    foreach (var d in e.Dates)
                    {
                        var day = DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                        JsonObject Date() => new() { ["year"] = day.Year, ["month"] = day.Month, ["day"] = day.Day };
                        var p = new JsonObject { ["startDate"] = Date(), ["endDate"] = Date() };
                        if (e.Closed) p["closed"] = true;
                        else
                        {
                            p["openTime"] = new JsonObject { ["hours"] = int.Parse(e.Open![..2], CultureInfo.InvariantCulture), ["minutes"] = int.Parse(e.Open[3..], CultureInfo.InvariantCulture) };
                            p["closeTime"] = new JsonObject { ["hours"] = int.Parse(e.Close![..2], CultureInfo.InvariantCulture), ["minutes"] = int.Parse(e.Close[3..], CultureInfo.InvariantCulture) };
                        }
                        periods.Add(p);
                    }
                    mask = "specialHours"; body = new JsonObject { ["specialHours"] = new JsonObject { ["specialHourPeriods"] = new JsonArray(periods.ToArray()) } };
                    break;
                default: return "Unknown field.";
            }
            var r = await _google.SendAsync(cfg, new System.Net.Http.HttpMethod("PATCH"), $"{Info}{cfg.GbpLocation}?updateMask={mask}", body, null, ct);
            r.Doc?.Dispose();
            e.DecidedBy = by; e.DecidedAt = DateTime.UtcNow;
            if (!r.Ok) { e.Status = "failed"; e.Error = r.Error; }
            else e.Status = "applied";
            await SaveAsync(list, by, ct);
            if (r.Ok) await _listing.RefreshAsync(by, ct);
            return r.Ok ? null : "Google refused the change: " + r.Error;
        }

        // ── Review topics ──
        private static readonly (string Topic, string[] Words)[] Topics =
        {
            ("Doctor's manner and explanation", new[] { "explain", "samjha", "samjhaya", "caring", "polite", "humble", "friendly", "nature", "vyavhar", "व्यवहार", "स्वभाव", "समझा", "acche doctor", "achhe doctor", "good doctor", "well behaved", "patience" }),
            ("Staff and hospital team", new[] { "staff", "nurse", "team", "reception", "स्टाफ", "कर्मचारी" }),
            ("Waiting time", new[] { "wait", "waiting", "late", "delay", "time lagta", "intezar", "इंतजार", "देर" }),
            ("Cleanliness", new[] { "clean", "hygiene", "dirty", "saaf", "safai", "साफ", "गंदा" }),
            ("Cost and charges", new[] { "cost", "charge", "fee", "fees", "price", "expensive", "cheap", "paisa", "kharcha", "पैसा", "खर्च", "बिल", "bill" }),
            ("Treatment and recovery", new[] { "treatment", "ilaj", "operation", "surgery", "recover", "relief", "aaram", "theek", "इलाज", "ऑपरेशन", "आराम" }),
            ("Facilities and equipment", new[] { "facility", "facilities", "machine", "equipment", "modern", "suvidha", "सुविधा" }),
            ("Getting there and finding it", new[] { "location", "parking", "address", "road", "find", "पता" }),
            ("Appointment and booking", new[] { "appointment", "booking", "call", "phone", "number", "अपॉइंटमेंट" }),
        };

        /// <summary>What reviewers talk about over the last 12 months, with the average stars when each topic comes up.</summary>
        public async Task<object> TopicsAsync(CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddMonths(-12);
            var rows = await _db.GoogleReviews.AsNoTracking().Where(r => r.PostedAt >= since && r.Comment != null && r.Comment != "")
                .Select(r => new { r.Stars, r.Comment, r.PostedAt }).ToListAsync(ct);
            var list = Topics.Select(t =>
            {
                var hits = rows.Where(r => t.Words.Any(w => Regex.IsMatch(r.Comment!, $@"(?<![\p{{L}}]){Regex.Escape(w)}", RegexOptions.IgnoreCase))).ToList();
                return new
                {
                    topic = t.Topic, count = hits.Count, low = hits.Count(h => h.Stars <= 3),
                    stars = hits.Count > 0 ? Math.Round(hits.Average(h => h.Stars), 1) : (double?)null,
                    // Short lines from low-star reviews first: what to fix. Internal only; never quoted in public replies.
                    examples = hits.OrderBy(h => h.Stars).ThenByDescending(h => h.PostedAt).Take(3)
                        .Select(h => new { stars = h.Stars, text = h.Comment!.Length > 160 ? h.Comment[..160] + "…" : h.Comment }),
                };
            }).Where(t => t.count > 0).OrderByDescending(t => t.low).ThenByDescending(t => t.count).ToList();
            return new { reviewsWithText = rows.Count, topics = list };
        }

        // ── Listing against the website ──
        /// <summary>A number as Google expects it (+91 followed by 10 digits), or null when it isn't one.</summary>
        public static string? Phone(string? s)
        {
            var d = Regex.Replace(s ?? "", @"\D", "");
            if (d.StartsWith("91") && d.Length == 12) d = d[2..];
            else if (d.StartsWith("0") && d.Length == 11) d = d[1..];
            return d.Length == 10 && d[0] != '0' ? "+91 " + d : null;
        }

        private static string Digits(string? s) { var d = Regex.Replace(s ?? "", @"\D", ""); return d.Length > 10 ? d[^10..] : d; }

        /// <summary>The listing's phone, website and hours next to what the website shows (Manage website → Hospital details).</summary>
        public async Task<List<object>> CompareAsync(CancellationToken ct)
        {
            var snap = _listing.Read();
            var site = await _db.SiteContents.AsNoTracking().Where(c => c.Type == "site").OrderByDescending(c => c.Published != null).FirstOrDefaultAsync(ct);
            JsonObject? d = null;
            try { d = JsonNode.Parse(site?.Published ?? site?.Data ?? "{}") as JsonObject; } catch (JsonException) { }
            string? F(string k) => d?[k]?.ToString();
            var siteUrl = SiteConfig.Load(_app).SiteUrl;
            var rows = new List<object>();
            void Row(string what, string? listing, string? website, bool? same, string fix) => rows.Add(new { what, listing, website, same, fix });
            // While a phone edit waits for Google's review, compare what the public sees (Google's version), not the owner's.
            var phonePending = SeoListing.IsPending(snap, "phone");
            var pubPhone = phonePending ? snap.LivePhone : snap.Phone;
            var pubOthers = phonePending ? snap.LiveOtherPhones : snap.OtherPhones;
            var lp = Digits(pubPhone); var wp = Digits(F("phone")); var ww = Digits(F("whatsappNumber"));
            var listed = new[] { pubPhone }.Concat(pubOthers).Select(Digits).Where(x => x.Length == 10).ToList();
            var shown = string.Join(", ", new[] { pubPhone }.Concat(pubOthers).Where(x => !string.IsNullOrWhiteSpace(x)));
            if (phonePending) shown += $" (Google is reviewing: {string.Join(", ", new[] { snap.Phone }.Concat(snap.OtherPhones).Where(x => !string.IsNullOrWhiteSpace(x)))})";
            Row("Phone", shown, string.Join(", ", new[] { F("phone"), F("whatsappNumber") }.Where(x => !string.IsNullOrWhiteSpace(x))),
                lp.Length == 10 && wp.Length == 10 ? listed.Contains(wp) : null,
                phonePending ? "The new numbers are with Google for review (up to 7 days). Until then the public sees the old ones; don't edit the phone again meanwhile."
                    : "Use the same number on the listing and the website, the one the OPD desk answers.");
            Uri.TryCreate(snap.Website, UriKind.Absolute, out var lu); Uri.TryCreate(siteUrl, UriKind.Absolute, out var su);
            Row("Website", snap.Website, siteUrl, lu != null && su != null ? lu.Host.Replace("www.", "") == su.Host.Replace("www.", "") : null,
                "The listing must link to the hospital's own website (Dr Noori's page), with ?utm_source=google so its visits and enquiries count as Google.");
            var wt = F("consultationTimings");
            bool? hoursSame = null;
            if (snap.Hours.Count > 0 && !string.IsNullOrWhiteSpace(wt))
            {
                // A rough check: the listing's opening and closing hours appear in the website's timings text.
                var first = snap.Hours[0];
                var m = Regex.Match(first, @"(\d\d):\d\d–(\d\d):\d\d");
                if (m.Success)
                {
                    int o = int.Parse(m.Groups[1].Value), c = int.Parse(m.Groups[2].Value);
                    string H(int h) => (h % 12 == 0 ? 12 : h % 12).ToString(CultureInfo.InvariantCulture);
                    hoursSame = Regex.IsMatch(wt, $@"\b{H(o)}\b") && Regex.IsMatch(wt, $@"\b{H(c)}\b");
                }
            }
            Row("Hours", snap.Hours.Count > 0 ? string.Join("; ", snap.Hours) : null, wt, hoursSame,
                "OPD hours must read the same on the listing, the website and every directory.");
            return rows;
        }
    }
}
