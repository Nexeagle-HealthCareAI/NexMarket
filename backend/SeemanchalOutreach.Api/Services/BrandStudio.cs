using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Brand Studio rules that need no database: what counts as a question, which language and topic it is, how two
    /// wordings are matched, and the channels an answer goes to.
    /// </summary>
    public static class BrandRules
    {
        public static readonly string[] Statuses = { "new", "writing", "waiting", "published", "dismissed" };
        public static readonly string[] Sources = { "search", "whatsapp", "instagram", "facebook", "agents", "reviews", "quora", "reddit", "youtube", "person" };
        public static readonly string[] Languages = { "en", "hi", "hinglish", "bn", "ur" };

        /// <summary>
        /// The channels an answer is written for, in the order they are shown. The first six are Social → Publish
        /// platforms (posted by NexMarket or prepared for a person); "youtube" is a script he records.
        /// </summary>
        public static readonly (string Key, string Label, int Max)[] Channels =
        {
            ("linkedin", "LinkedIn", 3000), ("facebook", "Facebook", 3000), ("instagram", "Instagram", 2200), ("gbp", "Google Business Profile", 1500),
            ("quora", "Quora", 20000), ("reddit", "Reddit", 10000), ("substack", "Substack", 20000), ("youtube", "YouTube Short script", 1200),
        };

        public static bool IsChannel(string? key) => Channels.Any(c => c.Key == key);

        /// <summary>Topics and the words (English, Hinglish, Hindi, Bengali) that put a question under them, first match wins.</summary>
        public static readonly (string Topic, string[] Words)[] Topics =
        {
            ("Kidney stones", new[] { "stone", "stones", "pathri", "pathari", "patthar", "पथरी", "পাথর", "calculi", "renal colic", "kidney pain" }),
            ("Prostate", new[] { "prostate", "prostrate", "bph", "प्रोस्टेट", "প্রোস্টেট", "baar baar peshab", "bar bar peshab", "raat ko peshab", "बार बार पेशाब" }),
            ("Blood in urine", new[] { "blood in urine", "peshab me khoon", "peshab mein khoon", "पेशाब में खून", "hematuria", "haematuria", "red urine" }),
            ("UTI", new[] { "uti", "infection", "burning", "jalan", "जलन", "संक्रमण", "জ্বালা" }),
            ("Transplant", new[] { "transplant", "donor", "प्रत्यारोपण", "dialysis", "डायलिसिस" }),
            ("Kidney health", new[] { "kidney", "किडनी", "গুর্দা", "কিডনি", "creatinine", "क्रिएटिनिन" }),
            ("Men's health", new[] { "erectile", "infertility", "sperm", "testis", "hydrocele", "hernia" }),
            ("Bladder", new[] { "bladder", "incontinence", "leak", "peshab ruk", "peshab nahi", "पेशाब रुक" }),
            ("First visit", new[] { "urologist", "appointment", "fees", "fee", "timing", "opd", "doctor kab", "डॉक्टर" }),
        };

        private static readonly string[] QuestionWords =
        {
            "what", "why", "how", "when", "where", "which", "who", "is", "are", "can", "could", "should", "do", "does", "will", "kya", "kyu", "kyun", "kaise",
            "kab", "kitna", "kitni", "kitne", "kaun", "kahan", "kidhar", "kyon",
        };
        private static readonly string[] QuestionMarks = { "?", "？", "क्या", "कैसे", "क्यों", "कब", "कितना", "कितनी", "कौन", "कहाँ", "কি", "কেন", "কিভাবে", "কখন", "کیا", "کیوں", "کیسے" };
        private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
        {
            "a", "an", "the", "is", "are", "am", "i", "my", "me", "to", "of", "in", "on", "for", "and", "or", "it", "do", "does", "can", "be", "with",
            "hai", "ho", "ka", "ki", "ke", "se", "me", "mein", "ko", "kya", "hain", "hota", "hoti", "sir", "doctor", "dr", "please", "pls", "plz",
        };

        private static readonly Regex Spaces = new(@"\s+");
        private static readonly Regex Digits = new(@"\+?\d[\d\s\-]{5,}\d");
        private static readonly Regex Emails = new(@"[\w.+-]+@[\w-]+\.[\w.]+");
        private static readonly Regex Urls = new(@"https?://\S+", RegexOptions.IgnoreCase);

        /// <summary>A question fit to keep: phone numbers, emails and links taken out, trimmed to 300 characters; null when nothing is left.</summary>
        public static string? Clean(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var s = Urls.Replace(text, " ");
            s = Emails.Replace(s, " ");
            s = Digits.Replace(s, " ");
            s = Spaces.Replace(s, " ").Trim(' ', '-', ',', '.', ':');
            if (s.Length < 12) return null;
            if (s.Length > 300) s = s[..300].TrimEnd() + "…";
            return s;
        }

        /// <summary>Reads as a question a patient would ask: a question mark or question word, 3 to 40 words.</summary>
        public static bool LooksLikeQuestion(string text)
        {
            var words = Words(text);
            if (words.Count < 3 || words.Count > 40) return false;
            if (QuestionMarks.Any(m => text.Contains(m, StringComparison.Ordinal))) return true;
            return QuestionWords.Contains(words[0]) || words.Contains("kya") || words.Contains("kaise") || words.Contains("kyu") || words.Contains("kyun");
        }

        private static List<string> Words(string text) =>
            Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{M}\p{N}']+").Select(m => m.Value).ToList();

        /// <summary>Lower case, letters and numbers only, single spaces: two wordings that only differ in punctuation match.</summary>
        public static string Norm(string text) => string.Join(' ', Words(text));

        /// <summary>How alike two questions are, 0 to 1, by the words they share (common little words left out).</summary>
        public static double Alike(string a, string b)
        {
            var x = Words(a).Where(w => !Stop.Contains(w)).ToHashSet();
            var y = Words(b).Where(w => !Stop.Contains(w)).ToHashSet();
            if (x.Count == 0 || y.Count == 0) return 0;
            return (double)x.Intersect(y).Count() / x.Union(y).Count();
        }

        public const double SameQuestion = 0.7;

        /// <summary>en, hi, bn or ur by the script; Latin text with common Hindi words is hinglish.</summary>
        public static string Language(string text)
        {
            int dev = 0, ben = 0, ara = 0, lat = 0;
            foreach (var ch in text)
            {
                if (ch >= 0x0900 && ch <= 0x097F) dev++;
                else if (ch >= 0x0980 && ch <= 0x09FF) ben++;
                else if (ch >= 0x0600 && ch <= 0x06FF) ara++;
                else if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z') lat++;
            }
            var top = new[] { (dev, "hi"), (ben, "bn"), (ara, "ur"), (lat, "en") }.OrderByDescending(x => x.Item1).First();
            if (top.Item2 != "en") return top.Item2;
            var w = Words(text);
            string[] hindi = { "kya", "hai", "kaise", "kyu", "kyun", "mein", "ka", "ki", "ke", "ko", "nahi", "hota", "hoti", "kab", "kitna", "peshab", "pathri", "dard", "ilaj" };
            return w.Count(hindi.Contains) >= 2 ? "hinglish" : "en";
        }

        public static string Topic(string text)
        {
            var t = " " + text.ToLowerInvariant() + " ";
            foreach (var (topic, words) in Topics)
                if (words.Any(w => w.Contains(' ') || !Regex.IsMatch(w, @"^[a-z]+$") ? t.Contains(w, StringComparison.Ordinal) : Regex.IsMatch(t, $@"\b{Regex.Escape(w)}\b")))
                    return topic;
            return "Other";
        }

        public static List<string> SourceList(string sources) => sources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        public static string AddSource(string sources, string source)
        {
            var l = SourceList(sources);
            if (!l.Contains(source)) l.Add(source);
            return string.Join(',', l);
        }

        public static List<string> Others(string json)
        {
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); } catch (JsonException) { return new(); }
        }

        /// <summary>Keeps up to five other wordings, each once, not the question itself.</summary>
        public static string AddOther(string json, string main, string other)
        {
            var l = Others(json);
            if (Norm(other) != Norm(main) && !l.Any(o => Norm(o) == Norm(other)) && l.Count < 5) l.Add(other);
            return JsonSerializer.Serialize(l);
        }

        public sealed class Channel
        {
            public string Platform { get; set; } = "";
            public string Text { get; set; } = "";
            public bool On { get; set; } = true;
        }

        public static List<Channel> ChannelList(string json)
        {
            List<Channel> l;
            try { l = JsonSerializer.Deserialize<List<Channel>>(json, Json) ?? new(); } catch (JsonException) { l = new(); }
            return l.Where(c => IsChannel(c.Platform)).GroupBy(c => c.Platform).Select(g => g.First())
                .OrderBy(c => Array.FindIndex(Channels, x => x.Key == c.Platform)).ToList();
        }

        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public static Dictionary<string, string> Bodies(string json)
        {
            try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(); } catch (JsonException) { return new(); }
        }

        /// <summary>
        /// Words the NMC's October 2026 advertising guidelines rule out for a doctor: superlatives, promises, comparison with
        /// other doctors and patient stories. Each hit is a sentence for the doctor to change; the check never edits his words.
        /// </summary>
        public static readonly (Regex Rx, string Why)[] NmcRules =
        {
            (new Regex(@"\b(best|no\.?\s?1|number one|top(most)?|leading|most experienced|famous|renowned)\b|सर्वश्रेष्ठ|सबसे अच्छ|नंबर 1|সেরা", RegexOptions.IgnoreCase), "Says he or the hospital is the best or top. The NMC guidelines don't allow it."),
            (new Regex(@"\b(guarantee[ds]?|100\s?%|permanent(ly)? cure|cure[ds]? forever|no side effects?|painless|risk[- ]free|always works)\b|गारंटी|पक्का इलाज|১০০%", RegexOptions.IgnoreCase), "Promises a result. The guidelines don't allow guaranteed or certain results."),
            (new Regex(@"\b(cheapest|lowest price|discount|offer|free (operation|surgery|treatment))\b|सबसे सस्ता|छूट", RegexOptions.IgnoreCase), "Reads as a price offer. Fees may be stated as facts only."),
            (new Regex(@"\b(my patient|a patient of mine|patient (said|told|story)|testimonial|cured (him|her))\b|मरीज़? ने कहा", RegexOptions.IgnoreCase), "Tells a patient's story. The guidelines don't allow testimonials."),
            (new Regex(@"\b(better than|unlike other doctors|other hospitals)\b", RegexOptions.IgnoreCase), "Compares with other doctors or hospitals."),
        };

        public sealed record Flag(string Text, string Why);

        /// <summary>Sentences that break a rule above, each once.</summary>
        public static List<Flag> NmcFlags(string text)
        {
            var flags = new List<Flag>();
            foreach (var sentence in Regex.Split(text ?? "", @"(?<=[.!?।])\s+|\n+").Select(s => s.Trim()).Where(s => s.Length > 0))
                foreach (var (rx, why) in NmcRules)
                    if (rx.IsMatch(sentence) && !flags.Any(f => f.Text == sentence)) { flags.Add(new(sentence.Length > 300 ? sentence[..300] + "…" : sentence, why)); break; }
            return flags;
        }

        /// <summary>The line shown under every post: who wrote it, and that it is general information.</summary>
        public static string Footer(string doctor, string title) =>
            $"{doctor}, {title}. For general information; please see a doctor about your own symptoms.";

        /// <summary>The article's sections from the answer: each paragraph becomes one, under the question.</summary>
        public static JsonArray Sections(string question, string body)
        {
            var paras = Regex.Split(body.Trim(), @"\n\s*\n").Select(p => Spaces.Replace(p, " ").Trim()).Where(p => p.Length > 0).ToList();
            var first = new JsonObject
            {
                ["heading"] = question.Length > 120 ? question[..120] : question,
                ["paragraphs"] = new JsonArray(paras.Take(4).Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
                ["points"] = new JsonArray(),
            };
            var arr = new JsonArray { first };
            if (paras.Count > 4)
                arr.Add(new JsonObject
                {
                    ["heading"] = "More to know",
                    ["paragraphs"] = new JsonArray(paras.Skip(4).Take(4).Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
                    ["points"] = new JsonArray(),
                });
            return arr;
        }

        public static string Excerpt(string body)
        {
            var s = Spaces.Replace(body, " ").Trim();
            if (s.Length <= 155) return s.Length >= 50 ? s : (s + " Answered by a urologist.").Trim();
            var cut = s[..155];
            var dot = cut.LastIndexOf(". ", StringComparison.Ordinal);
            return dot > 60 ? cut[..(dot + 1)] : cut.TrimEnd() + "…";
        }
    }

    /// <summary>Gathers questions from what the CRM already holds, and works out what each answer brought in.</summary>
    public class BrandStudioService
    {
        private readonly IMarketingDbContext _db;
        private readonly ChatAiService _ai;
        public BrandStudioService(IMarketingDbContext db, ChatAiService ai) { _db = db; _ai = ai; }

        public sealed record Found(string Text, string Source, DateTime At, int Weight);

        /// <summary>
        /// Looks through the last <paramref name="days"/> days of searches (Keywords), WhatsApp, Instagram and Messenger
        /// messages people sent, field agents' lead notes and Google reviews for questions, and adds each to the bank or
        /// counts it on the one already there. Names known to be patients are hidden before anything is kept.
        /// </summary>
        public async Task<(int Added, int Counted)> CollectAsync(string by, int days, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-days);
            var found = new List<Found>();

            // Searches that reach the hospital (Search Console, Business Profile, Ads), weighted by how often they were shown.
            var kws = await _db.KwKeywords.AsNoTracking().Where(k => k.Impressions > 0 || k.GbpViews > 0).OrderByDescending(k => k.Impressions + k.GbpViews)
                .Select(k => new { k.Text, n = k.Impressions + k.GbpViews }).Take(2000).ToListAsync(ct);
            found.AddRange(kws.Select(k => new Found(k.Text, "search", DateTime.UtcNow, Math.Max(1, Math.Min(50, k.n / 20)))));

            var wa = await _db.WaMessages.AsNoTracking().Where(m => m.Direction == "in" && m.Type == "text" && m.CreatedAt >= since)
                .OrderByDescending(m => m.CreatedAt).Select(m => new { m.Text, m.CreatedAt }).Take(5000).ToListAsync(ct);
            found.AddRange(wa.Select(m => new Found(m.Text, "whatsapp", m.CreatedAt, 1)));

            var social = await (from m in _db.SocialMessages.AsNoTracking()
                                join c in _db.SocialConversations.AsNoTracking() on m.ConversationId equals c.Id
                                where m.Direction == "in" && m.Text != null && m.CreatedAt >= since
                                orderby m.CreatedAt descending
                                select new { m.Text, m.CreatedAt, c.Channel }).Take(3000).ToListAsync(ct);
            found.AddRange(social.Select(m => new Found(m.Text!, m.Channel == "instagram" ? "instagram" : "facebook", m.CreatedAt, 1)));

            var notes = await _db.LeadActivities.AsNoTracking().Where(a => a.Kind == "note" && a.By != null && a.CreatedAt >= since)
                .OrderByDescending(a => a.CreatedAt).Select(a => new { a.Text, a.CreatedAt }).Take(3000).ToListAsync(ct);
            found.AddRange(notes.Select(n => new Found(n.Text, "agents", n.CreatedAt, 1)));

            var reviews = await _db.GoogleReviews.AsNoTracking().Where(r => r.Comment != null && r.PostedAt >= since)
                .Select(r => new { r.Comment, r.PostedAt }).Take(1000).ToListAsync(ct);
            found.AddRange(reviews.Select(r => new Found(r.Comment!, "reviews", r.PostedAt, 1)));

            var red = await _ai.RedactorAsync(ct);
            return await AddAsync(found.Select(f => f with { Text = red.Hide(f.Text) }).ToList(), by, ct);
        }

        /// <summary>Adds questions to the bank, or counts them on the one that reads the same. Caller-independent: saves.</summary>
        public async Task<(int Added, int Counted)> AddAsync(IReadOnlyList<Found> found, string by, CancellationToken ct)
        {
            var bank = await _db.BrandQuestions.Where(q => q.Status != "dismissed" || q.UpdatedAt > DateTime.UtcNow.AddDays(-180)).ToListAsync(ct);
            int added = 0, counted = 0;
            foreach (var f in found)
            {
                foreach (var piece in Regex.Split(f.Text, @"(?<=[?？।])\s+|\n+"))
                {
                    var text = BrandRules.Clean(piece);
                    if (text == null || !BrandRules.LooksLikeQuestion(text)) continue;
                    var norm = BrandRules.Norm(text);
                    var lang = BrandRules.Language(text);
                    var same = bank.FirstOrDefault(b => b.Norm == norm) ?? bank.Where(b => b.Language == lang)
                        .Select(b => (b, s: BrandRules.Alike(b.Text, text))).Where(x => x.s >= BrandRules.SameQuestion).OrderByDescending(x => x.s).Select(x => x.b).FirstOrDefault();
                    if (same != null)
                    {
                        same.Times += f.Weight;
                        same.Sources = BrandRules.AddSource(same.Sources, f.Source);
                        same.OthersJson = BrandRules.AddOther(same.OthersJson, same.Text, text);
                        if (f.At > same.LastSeenAt) same.LastSeenAt = f.At;
                        same.UpdatedAt = DateTime.UtcNow;
                        counted++;
                        continue;
                    }
                    var fresh = new BrandQuestion
                    {
                        Text = text, Norm = norm, Language = lang, Topic = BrandRules.Topic(text), Sources = f.Source, Times = f.Weight,
                        CreatedBy = by, LastSeenAt = f.At,
                    };
                    _db.BrandQuestions.Add(fresh);
                    bank.Add(fresh);
                    added++;
                }
            }
            await _db.SaveChangesAsync(ct);
            return (added, counted);
        }

        public sealed record ChannelResult(string Channel, int Posts, int Leads, int Booked);

        /// <summary>
        /// What answers brought in, per channel: leads that came through a tracked link of an answer's Social → Publish post
        /// or through its website page, and how many of them arrived or were admitted. Only answers approved since
        /// <paramref name="since"/>.
        /// </summary>
        public async Task<List<ChannelResult>> ResultsAsync(DateTime since, CancellationToken ct)
        {
            var answers = await _db.BrandAnswers.AsNoTracking().Where(a => a.Status == "approved" && a.ApprovedAt >= since).Select(a => new { a.HubPostId, a.PagePath }).ToListAsync(ct);
            var postIds = answers.Where(a => a.HubPostId != null).Select(a => a.HubPostId!.Value).ToList();
            var targets = await _db.SocialHubTargets.AsNoTracking().Where(t => postIds.Contains(t.PostId)).Select(t => new { t.Platform, t.Status, t.LinkId }).ToListAsync(ct);
            var pages = answers.Where(a => a.PagePath != null).Select(a => a.PagePath!).ToList();
            var pageLinks = await _db.TrackedLinks.AsNoTracking().Where(l => l.PagePath != null && pages.Contains(l.PagePath) && l.Kind == "page").Select(l => l.Id).ToListAsync(ct);

            var linkIds = targets.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).Concat(pageLinks).ToList();
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => t.LinkId != null && linkIds.Contains(t.LinkId.Value)).Select(t => new { t.LinkId, t.LeadId }).ToListAsync(ct);
            var leadIds = touches.Select(t => t.LeadId).Distinct().ToList();
            var came = (await _db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id) && (l.Status == "arrived" || l.Status == "admitted")).Select(l => l.Id).ToListAsync(ct)).ToHashSet();

            var rows = new List<ChannelResult>();
            foreach (var g in targets.GroupBy(t => t.Platform))
            {
                var ids = g.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).ToHashSet();
                var leads = touches.Where(t => ids.Contains(t.LinkId!.Value)).Select(t => t.LeadId).Distinct().ToList();
                rows.Add(new(g.Key, g.Count(t => t.Status == "posted"), leads.Count, leads.Count(came.Contains)));
            }
            var webLeads = touches.Where(t => pageLinks.Contains(t.LinkId!.Value)).Select(t => t.LeadId).Distinct().ToList();
            rows.Add(new("website", pages.Count, webLeads.Count, webLeads.Count(came.Contains)));
            return rows.OrderByDescending(r => r.Booked).ThenByDescending(r => r.Leads).ToList();
        }
    }

    /// <summary>Gathers new questions into Brand Studio once a day after 6:00 India time, for each organisation that has used it.</summary>
    public class BrandCollector : BackgroundService
    {
        public const string RanKey = "brand.collectedOn";
        private readonly IServiceScopeFactory _scopes;
        private readonly OrgDirectory _orgs;
        private readonly ILogger<BrandCollector> _log;
        public BrandCollector(IServiceScopeFactory scopes, OrgDirectory orgs, ILogger<BrandCollector> log) { _scopes = scopes; _orgs = orgs; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(90), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var now = IstClock.NowIst;
                    if (now.Hour >= 6)
                    {
                        var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        await _orgs.ForEachAsync(async _ =>
                        {
                            using var scope = _scopes.CreateScope();
                            var sp = scope.ServiceProvider;
                            var settings = sp.GetRequiredService<IAppSettings>();
                            if (settings.Get(RanKey) == today) return;
                            var db = sp.GetRequiredService<IMarketingDbContext>();
                            // Only where Brand Studio has been opened and used: an organisation with no questions yet starts it by hand.
                            if (!await db.BrandQuestions.AnyAsync(stoppingToken)) return;
                            await settings.SetAsync(new Dictionary<string, string?> { [RanKey] = today }, Array.Empty<string>(), "brand", stoppingToken);
                            await sp.GetRequiredService<BrandStudioService>().CollectAsync("brand", 2, stoppingToken);
                        });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Brand Studio question collection failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
