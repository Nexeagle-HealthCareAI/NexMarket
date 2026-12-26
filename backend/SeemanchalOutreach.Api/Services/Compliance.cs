using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// One check across everything the public sees: website pages, social posts and the WhatsApp templates (the review
    /// request above all). It uses the NMC advertising rules Brand Studio already applies, the hospital's own rules for
    /// patient material (no medicine names or doses, no fees), Google's review rules (no rewards, no asking only happy
    /// patients) and the words that make Google limit an ad landing on a page. It only points at sentences; it never edits.
    /// </summary>
    public class ComplianceCheck
    {
        public sealed record Hit(string Text, string Why, string Rule, string Level);
        public sealed record Item(string Source, string Id, string Title, string Status, string Link, List<Hit> Hits);

        /// <summary>The hospital's own rules for patient material, on top of the NMC rules.</summary>
        private static readonly (Regex Rx, string Why, string Rule, string Level)[] HouseRules =
        {
            (new Regex(@"\b\d+(\.\d+)?\s?(mg|mcg|ml|iu)\b|\b(tablet|tab\.|capsule|syrup|injection|ointment)\b|गोली|कैप्सूल|सिरप", RegexOptions.IgnoreCase),
                "Names a medicine or a dose. Patient material stays general; medicines are for the doctor to decide in person.", "house", "fix"),
            (new Regex(@"(₹|\brs\.?|\binr)\s?\d|\b\d[\d,]*\s?(rupees|रुपये|रुपए)\b|\bfees?\b|फीस", RegexOptions.IgnoreCase),
                "Mentions a fee or price. The team explains cost on a call; it isn't written in public material.", "house", "check"),
        };

        /// <summary>Google's rules for asking for reviews.</summary>
        private static readonly (Regex Rx, string Why, string Rule, string Level)[] ReviewRules =
        {
            (new Regex(@"\b(gift|reward|prize|coupon|discount|cashback|free (check-?up|consultation|test))\b|इनाम|उपहार|छूट|डिस्काउंट|मुफ्त", RegexOptions.IgnoreCase),
                "Offers something for a review. Google removes reviews given for a reward.", "google-reviews", "fix"),
            (new Regex(@"\b(if you (are|were) (happy|satisfied)|only if|5[- ]?star|five[- ]?star|good review|positive review)\b|अगर आप (खुश|संतुष्ट)|5 स्टार|पांच स्टार|अच्छा रिव्यू", RegexOptions.IgnoreCase),
                "Asks for a good review or only happy patients. Google's rules ask for honest reviews from everyone.", "google-reviews", "fix"),
        };

        /// <summary>Words Google treats as birth control, fertility or sexual health: an ad that lands on such a page is limited.</summary>
        private static readonly Regex AdLimited = new(
            @"\b(infertility|fertility|sperm|semen|erectile|impotence|sexual (health|problems?|weakness)|vasectomy|premature ejaculation)\b|नपुंसकता|शुक्राणु|बांझपन|मर्दाना कमजोरी|गुप्त रोग",
            RegexOptions.IgnoreCase);

        private readonly IMarketingDbContext _db;
        private readonly IWhatsAppSender _wa;
        private readonly WhatsAppOutbox _outbox;
        public ComplianceCheck(IMarketingDbContext db, IWhatsAppSender wa, WhatsAppOutbox outbox) { _db = db; _wa = wa; _outbox = outbox; }

        private static readonly Regex SentenceSplit = new(@"(?<=[.!?।])\s+|\n+");

        /// <summary>Sentences in the text that break a rule, each once, with the first rule it breaks.</summary>
        public static List<Hit> Check(string text, bool reviewRequest = false, bool adPage = false)
        {
            var hits = new List<Hit>();
            foreach (var sentence in SentenceSplit.Split(text ?? "").Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                var shown = sentence.Length > 300 ? sentence[..300] + "…" : sentence;
                if (hits.Any(h => h.Text == shown)) continue;
                var nmc = BrandRules.NmcRules.FirstOrDefault(r => r.Rx.IsMatch(sentence));
                if (nmc.Rx != null) { hits.Add(new(shown, nmc.Why, "nmc", "fix")); continue; }
                var rule = (reviewRequest ? ReviewRules : Array.Empty<(Regex, string, string, string)>()).Concat(HouseRules).FirstOrDefault(r => r.Item1.IsMatch(sentence));
                if (rule.Item1 != null) { hits.Add(new(shown, rule.Item2, rule.Item3, rule.Item4)); continue; }
                if (adPage && AdLimited.IsMatch(sentence))
                    hits.Add(new(shown, "Google limits ads that land on a page with this (birth control, fertility and sexual health). Point ads at a page without it.", "google-ads", "note"));
            }
            return hits;
        }

        /// <summary>
        /// The firm rules a draft is stopped for before it goes public: the clear breaks of the NMC advertising guidelines
        /// (best or number one, promised results, testimonials, running down others, price baits) and naming a medicine or
        /// dose. Softer words (top, leading, offer) stay warnings on the Compliance tab.
        /// </summary>
        private static readonly (Regex Rx, string Why)[] Firm =
        {
            (new Regex(@"\b(the best|best (urologist|doctor|hospital|surgeon|treatment|clinic)|no\.?\s?1|number one)\b|सर्वश्रेष्ठ|सबसे अच्छे (डॉक्टर|अस्पताल)|नंबर 1|বেস্ট|সেরা", RegexOptions.IgnoreCase), "Says he or the hospital is the best or number one."),
            (new Regex(@"\b(guarantee[ds]?|100\s?% (cure|success|result)|permanent(ly)? cure|cure[ds]? forever|no side effects?|risk[- ]free)\b|गारंटी|पक्का इलाज|100% इलाज", RegexOptions.IgnoreCase), "Promises a result."),
            (new Regex(@"\b(testimonial|my patient (said|says)|patient (story|review)s?)\b|मरीज़? ने कहा", RegexOptions.IgnoreCase), "Uses a patient's story or words."),
            (new Regex(@"\b(better than (other|any)|unlike other doctors)\b", RegexOptions.IgnoreCase), "Compares with other doctors or hospitals."),
            (new Regex(@"\b(cheapest|lowest price|\d+\s?% off|discount|free (operation|surgery|treatment))\b|सबसे सस्ता|छूट", RegexOptions.IgnoreCase), "Uses a price as bait."),
            (new Regex(@"\b\d+(\.\d+)?\s?(mg|mcg|ml|iu)\b|\b(tablet|capsule|syrup)\b|गोली|कैप्सूल|सिरप", RegexOptions.IgnoreCase), "Names a medicine or a dose."),
        };

        /// <summary>
        /// The check before anything goes public (a website page sent for review, a post sent, a broadcast scheduled).
        /// Null when it may go; otherwise one message naming each sentence to change and why.
        /// </summary>
        public static string? Blocker(string text)
        {
            var found = new List<string>();
            foreach (var sentence in SentenceSplit.Split(text ?? "").Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                var rule = Firm.FirstOrDefault(r => r.Rx.IsMatch(sentence));
                if (rule.Rx == null) continue;
                var shown = sentence.Length > 120 ? sentence[..120] + "\u2026" : sentence;
                var line = $"\u201c{shown}\u201d: {rule.Why}";
                if (!found.Contains(line)) found.Add(line);
                if (found.Count == 5) break;
            }
            return found.Count == 0 ? null : "Change this before it goes out (NMC advertising rules): " + string.Join(" ", found);
        }

        /// <summary>Every string inside a page's JSON, in order, so headings, paragraphs and FAQs are all read.</summary>
        private static IEnumerable<string> Strings(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String:
                    var s = e.GetString();
                    // Addresses, slugs, dates and picture keys aren't sentences.
                    if (!string.IsNullOrWhiteSpace(s) && s.Contains(' ') && !s.StartsWith("http") && !s.StartsWith("/")) yield return s;
                    break;
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                        if (p.Name is not ("image" or "slug" or "url" or "href" or "icon" or "date" or "key")) foreach (var x in Strings(p.Value)) yield return x;
                    break;
                case JsonValueKind.Array:
                    foreach (var i in e.EnumerateArray()) foreach (var x in Strings(i)) yield return x;
                    break;
            }
        }

        public static string PageText(string json)
        {
            try { using var d = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json); return string.Join("\n", Strings(d.RootElement)); }
            catch (JsonException) { return ""; }
        }

        public async Task<object> RunAsync(CancellationToken ct)
        {
            var items = new List<Item>();
            var errors = new List<string>();

            // Website: the working copy of every page that isn't archived (what will go live next).
            var pages = await _db.SiteContents.AsNoTracking().Where(p => !p.Archived && p.Status != "unpublished")
                .Select(p => new { p.Id, p.Type, p.Title, p.Status, p.Data }).ToListAsync(ct);
            foreach (var p in pages)
            {
                var hits = Check(p.Title + "\n" + PageText(p.Data), adPage: p.Type is "service" or "site");
                if (hits.Count > 0) items.Add(new("website", p.Id.ToString(), p.Title, p.Status, "/admin/website", hits));
            }

            // Posts written in the CRM (all platforms) in the last 90 days, drafts and scheduled ones included.
            var since = DateTime.UtcNow.AddDays(-90);
            var hub = await _db.SocialHubPosts.AsNoTracking().Where(p => p.UpdatedAt >= since || p.Status == "draft" || p.Status == "scheduled")
                .Select(p => new { p.Id, p.Body, p.Status }).ToListAsync(ct);
            var hubIds = hub.Select(h => h.Id).ToList();
            var own = await _db.SocialHubTargets.AsNoTracking().Where(t => hubIds.Contains(t.PostId) && t.Text != null).Select(t => new { t.PostId, t.Text }).ToListAsync(ct);
            foreach (var p in hub)
            {
                var text = p.Body + "\n" + string.Join("\n", own.Where(o => o.PostId == p.Id).Select(o => o.Text));
                var hits = Check(text);
                if (hits.Count > 0) items.Add(new("post", p.Id.ToString(), Title(p.Body), p.Status, "/admin/social", hits));
            }
            // Posts made straight on Facebook or Instagram and read back.
            var synced = await _db.SocialPosts.AsNoTracking().Where(p => p.Status == "active" && p.PostedAt >= since && p.Text != null)
                .Select(p => new { p.Id, p.Channel, p.Text, p.Permalink }).ToListAsync(ct);
            foreach (var p in synced)
            {
                var hits = Check(p.Text!);
                if (hits.Count > 0) items.Add(new("post", p.Id.ToString(), $"{p.Channel}: {Title(p.Text!)}", "posted", p.Permalink ?? "/admin/social", hits));
            }

            // WhatsApp templates: the review request against Google's review rules, every approved one against the rest.
            var cfg = _outbox.Config;
            var reviewTemplate = cfg.Template("review_request");
            if (!string.IsNullOrEmpty(cfg.BusinessAccountId))
            {
                var r = await _wa.GraphGetAsync($"{cfg.BusinessAccountId}/message_templates?fields=name,status,components&limit=250", null, null, ct);
                if (!r.Ok || r.Json == null) errors.Add("WhatsApp templates couldn't be read: " + (r.Error ?? "no answer"));
                else
                {
                    using var doc = JsonDocument.Parse(r.Json);
                    if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                        foreach (var t in data.EnumerateArray())
                        {
                            var name = t.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                            var status = t.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
                            if (status is "REJECTED" or "DISABLED" or "DELETED") continue;
                            var text = t.TryGetProperty("components", out var comps) && comps.ValueKind == JsonValueKind.Array
                                ? string.Join("\n", comps.EnumerateArray().Select(c => c.TryGetProperty("text", out var x) ? x.GetString() : null).Where(x => x != null))
                                : "";
                            var isReview = name == reviewTemplate || name.Contains("review", StringComparison.OrdinalIgnoreCase);
                            var hits = Check(text, reviewRequest: isReview);
                            if (hits.Count > 0 || (isReview && name == reviewTemplate))
                                items.Add(new(isReview ? "review" : "template", name, isReview ? $"Review request: {name}" : name, status.ToLowerInvariant(), "/admin/whatsapp", hits));
                        }
                }
            }
            else errors.Add("WhatsApp isn't set up, so its templates weren't checked.");

            var withHits = items.Where(i => i.Hits.Count > 0).ToList();
            return new
            {
                at = DateTime.UtcNow,
                read = new { pages = pages.Count, posts = hub.Count + synced.Count, reviewTemplate },
                fix = withHits.Sum(i => i.Hits.Count(h => h.Level == "fix")),
                check = withHits.Sum(i => i.Hits.Count(h => h.Level == "check")),
                notes = withHits.Sum(i => i.Hits.Count(h => h.Level == "note")),
                // null: no review-request template chosen or found; true: it breaks none of the rules.
                reviewOk = items.FirstOrDefault(i => i.Source == "review" && i.Id == reviewTemplate) is Item rt ? rt.Hits.Count == 0 : (bool?)null,
                items = withHits.OrderBy(i => i.Hits.Any(h => h.Level == "fix") ? 0 : i.Hits.Any(h => h.Level == "check") ? 1 : 2).ThenBy(i => i.Source),
                errors,
            };
        }

        private static string Title(string text)
        {
            var first = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            return first.Length > 70 ? first[..70] + "…" : first;
        }
    }
}
