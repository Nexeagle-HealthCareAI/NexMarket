using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>One long or question-style search: how Google showed the website for it, which page, and whether that page answers it.</summary>
    public sealed record SeoQuestion(
        string Query, int Words, string Language, string Topic, string Kind,
        double Shown, double Clicks, double? Place, double ShownBefore, double? PlaceBefore,
        string? Page, List<string> OtherPages, string? AnsweredBy, string Status, string Advice);

    public sealed record SeoQuestionsResult(
        string From, string To, int Total, double QuestionShown, double AllShown, double NamedShown, double HiddenShare,
        Dictionary<string, int> ByLanguage, Dictionary<string, int> ByStatus, Dictionary<string, int> ByTopic, List<SeoQuestion> Items, string Note);

    /// <summary>
    /// The long, question-style searches people type (English, Hindi, Hinglish, Bengali), from Search Console: which page Google
    /// shows for each and whether that page answers it in a heading or FAQ. The short town searches are followed by SeoEngine's targets;
    /// this covers what they miss.
    /// </summary>
    public class SeoQuestions
    {
        private static readonly Regex TokenRx = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.Compiled);
        private static readonly Regex Devanagari = new(@"\p{IsDevanagari}", RegexOptions.Compiled);
        private static readonly Regex Bengali = new(@"\p{IsBengali}", RegexOptions.Compiled);

        /// <summary>Question words that make a search a question wherever they stand.</summary>
        private static readonly HashSet<string> Wh = new(StringComparer.OrdinalIgnoreCase)
        {
            "what", "how", "why", "when", "which", "who", "whom", "where",
            "kya", "kyaa", "kaise", "kese", "kaisa", "kaisi", "kyu", "kyun", "kyon", "kyo", "kab", "kaun", "kon", "konsa", "kaunsa", "kitna", "kitne", "kitni",
            "kaha", "kahan", "kidhar", "kis", "kisko", "kiske", "kise",
            "क्या", "कैसे", "कैसा", "कैसी", "क्यों", "क्यूँ", "क्यों", "कब", "कौन", "कौनसा", "कितना", "कितने", "कितनी", "कहाँ", "कहां", "किस", "किसे", "किसको",
            "কি", "কী", "কেন", "কিভাবে", "কীভাবে", "কখন", "কোথায়", "কত", "কোন",
        };
        /// <summary>English helper verbs that make a question only at the start ("can kidney stone…", "is it…").</summary>
        private static readonly HashSet<string> Aux = new(StringComparer.OrdinalIgnoreCase) { "can", "could", "does", "do", "did", "is", "are", "should", "will", "would" };
        /// <summary>Words that mark Roman-script Hindi (Hinglish).</summary>
        private static readonly HashSet<string> HinglishWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "mein", "mai", "ka", "ki", "ke", "ko", "se", "hai", "hain", "hota", "hoti", "hote", "hone", "kya", "kaise", "kyu", "kyun", "kyon", "kab", "kaun", "kitna", "kitne",
            "kahan", "kaha", "peshab", "pesab", "jalan", "pathri", "pathar", "patthar", "dard", "ilaj", "ilaaj", "lakshan", "upay", "gharelu", "ling", "andkosh", "nas",
            "bimari", "rog", "kharcha", "wala", "wale", "karna", "kare", "karen", "nikalna", "nikalne", "aur", "nahi", "hua", "hui", "gurda", "mutra", "bar", "baar", "khoon",
        };
        /// <summary>Words that say nothing about the subject, left out when matching a search to a page's headings.</summary>
        private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "of", "in", "on", "for", "to", "and", "or", "with", "my", "your", "it", "me", "i", "at", "by", "from", "be", "get", "near",
            "ka", "ki", "ke", "ko", "se", "me", "mein", "mai", "hai", "hain", "aur", "ya", "to", "ho", "hota", "hoti", "hote", "hone", "kare", "karen", "karna",
            "का", "की", "के", "को", "से", "में", "है", "हैं", "और", "या", "तो", "होता", "होती", "होते", "होने", "करें", "करना",
        };
        /// <summary>Words of a plain "find me a doctor" search ("best urologist near me purnia"): those are short town searches dressed
        /// long, followed on the Ranks tab, so a long search needs at least two words besides these to count.</summary>
        private static readonly HashSet<string> Finder = new(StringComparer.OrdinalIgnoreCase)
        {
            "best", "top", "good", "near", "me", "nearby", "doctor", "doctors", "dr", "specialist", "hospital", "clinic", "in", "at", "for", "of", "the", "a",
            "bihar", "india", "west", "bengal", "male", "female", "list", "number", "no", "1", "3", "5", "10", "contact", "address", "phone", "online", "appointment",
            "डॉक्टर", "अस्पताल", "में", "पास",
        };
        private static bool FinderOnly(List<string> tokens) =>
            tokens.Count(t => !Finder.Contains(t) && !SeoEngine.Towns.Any(tw => tw.Words.Contains(t))
                && !Regex.IsMatch(t, "(logist|logy|logists|physician|surgeon|यूरोलॉजिस्ट)$")) < 2;

        private static readonly (string Topic, string[] Words)[] Topics =
        {
            ("Kidney stone", new[] { "stone", "pathri", "pathar", "patthar", "पथरी", "calcul", "पत्थर" }),
            ("Prostate", new[] { "prostat", "प्रोस्टेट", "bph" }),
            ("Urine and burning", new[] { "urine", "peshab", "pesab", "पेशाब", "jalan", "जलन", "uti", "mutra", "मूत्र", "burning", "urinat" }),
            ("Men's health", new[] { "sperm", "erect", "ling", "लिंग", "sex", "infertil", "androlog", "varicocele", "phimosis", "circumcis", "hydrocele", "andkosh", "अंडकोष", "testis", "testic", "scrot" }),
            ("Other departments", new[] { "neuro", "brain", "physician", "gastro", "cardio", "heart", "ortho", "gyn", "skin", "derma", "child", "pediatric", "ent " }),
            ("Cost and cover", new[] { "cost", "fee", "fees", "kharcha", "खर्च", "price", "ayushman", "आयुष्मान", "charge" }),
            ("Finding a doctor", new[] { "urolog", "doctor", "specialist", "hospital", "यूरोलॉजिस्ट", "डॉक्टर", "clinic", "surgeon", "nephrolog" }),
            ("Kidney", new[] { "kidney", "gurda", "गुर्दा", "किडनी", "nephro", "creatinine" }),
        };

        private readonly IMarketingDbContext _db;
        private readonly SiteInsights _insights;
        private readonly IAppSettings _app;
        public SeoQuestions(IMarketingDbContext db, SiteInsights insights, IAppSettings app) { _db = db; _insights = insights; _app = app; }

        public static List<string> Tokens(string s) => TokenRx.Matches(s.ToLowerInvariant()).Select(m => m.Value).ToList();

        /// <summary>Searches for Dr Noori by name are followed elsewhere (the name target), so they aren't counted here.</summary>
        public static bool IsBrand(string q) => Regex.IsMatch(q, "noori|taquedis|नूरी|तक़दीस|तकदीस", RegexOptions.IgnoreCase);

        /// <summary>"question" when it asks something (a question word, a helper verb first, or a question mark), "long" when it has
        /// five or more words, otherwise null.</summary>
        public static string? KindOf(string q)
        {
            if (IsBrand(q)) return null;
            var t = Tokens(q);
            if (t.Count == 0) return null;
            if (q.Contains('?') || t.Any(Wh.Contains) || (t.Count >= 3 && Aux.Contains(t[0]))) return "question";
            return t.Count >= 5 && !FinderOnly(t) ? "long" : null;
        }

        public static string LanguageOf(string q)
        {
            if (Devanagari.IsMatch(q)) return "Hindi";
            if (Bengali.IsMatch(q)) return "Bengali";
            return Tokens(q).Any(HinglishWords.Contains) ? "Hinglish" : "English";
        }

        public static string TopicOf(string q)
        {
            var low = q.ToLowerInvariant();
            foreach (var (topic, words) in Topics)
                if (words.Any(w => Regex.IsMatch(low, $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(w)}"))) return topic;
            return "Other";
        }

        /// <summary>The words that carry the subject, spelled one way (purnea → purnia, pathar → pathri, peshab → urine).</summary>
        public static List<string> Content(string s) => Tokens(s).Where(t => !Stop.Contains(t) && !Wh.Contains(t) && !Aux.Contains(t))
            .Select(SeoEngine.Canonical).Distinct().ToList();

        /// <summary>The heading (or FAQ question) that answers the search: one holding at least 60% of the search's subject words,
        /// two or more of them (all of them for a one-word subject). Words match on their start, so "stones" matches "stone".</summary>
        public static string? AnsweringHeading(string query, IEnumerable<string> headings)
        {
            var want = Content(query);
            if (want.Count == 0) return null;
            string? best = null; double bestScore = 0;
            foreach (var h in headings)
            {
                var have = Content(h);
                var hit = want.Count(w => have.Any(x => x == w || (w.Length >= 4 && x.StartsWith(w[..Math.Min(w.Length, 5)])) || (x.Length >= 4 && w.StartsWith(x[..Math.Min(x.Length, 5)]))));
                var score = (double)hit / want.Count;
                var enough = want.Count == 1 ? hit == 1 : hit >= 2 && score >= 0.6;
                if (enough && score > bestScore) { best = h; bestScore = score; }
            }
            return best;
        }

        private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public async Task<SeoQuestionsResult> ListAsync(CancellationToken ct)
        {
            var p = SiteInsights.Period(AttendanceService.TodayIst);
            var rows = await _db.ChannelMetrics.AsNoTracking()
                .Where(m => m.Source == "gsc" && m.Date >= p.PrevFrom && m.Date <= p.To && (m.Dimension == "" || m.Dimension.StartsWith("query:")))
                .Select(m => new { m.Date, m.Dimension, m.Metric, m.Value }).ToListAsync(ct);
            var allShown = rows.Where(r => r.Dimension == "" && r.Metric == "impressions" && r.Date >= p.From).Sum(r => (double)r.Value);
            var queries = rows.Where(r => r.Dimension.StartsWith("query:")).GroupBy(r => r.Dimension[6..]).ToList();
            var namedShown = queries.Sum(g => g.Where(r => r.Metric == "impressions" && r.Date >= p.From).Sum(r => (double)r.Value));

            var pairs = await _insights.QueryPagesAsync(ct);
            var pagesOf = pairs.GroupBy(x => x.Query).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Impressions).ToList());
            var crawl = SeoEngine.ReadCrawlFrom(_app);
            var headingsOf = crawl.Pages.ToDictionary(x => x.Path, x => (x.Title == null ? x.Headings : x.Headings.Prepend(x.Title)).ToList(), StringComparer.OrdinalIgnoreCase);

            var items = new List<SeoQuestion>();
            foreach (var g in queries)
            {
                var q = g.Key;
                var kind = KindOf(q);
                if (kind == null) continue;
                (double I, double C, double? P) Sum(DateOnly from, DateOnly to)
                {
                    var rs = g.Where(r => r.Date >= from && r.Date <= to).ToList();
                    var i = rs.Where(r => r.Metric == "impressions").Sum(r => (double)r.Value);
                    var c = rs.Where(r => r.Metric == "clicks").Sum(r => (double)r.Value);
                    var px = rs.Where(r => r.Metric == "position_x_impr").Sum(r => (double)r.Value);
                    return (i, c, i > 0 ? Math.Round(px / i, 1) : null);
                }
                var now = Sum(p.From, p.To);
                var before = Sum(p.PrevFrom, p.PrevTo);
                if (now.I <= 0 && before.I <= 0) continue;

                pagesOf.TryGetValue(q, out var shownPages);
                var page = shownPages?.FirstOrDefault()?.Path;
                var total = shownPages?.Sum(x => x.Impressions) ?? 0;
                var others = shownPages?.Skip(1).Where(x => x.Impressions >= Math.Max(1, total * 0.1)).Select(x => x.Path).ToList() ?? new();
                var answered = page != null && headingsOf.TryGetValue(page, out var hs) ? AnsweringHeading(q, hs) : null;
                var place = now.P ?? before.P;
                string status, advice;
                if (page == null)
                {
                    status = "no-page";
                    advice = "Google didn't say which page it showed (searches made by few people are often hidden). Check that one page answers it in a heading.";
                }
                else if (others.Count > 0)
                {
                    status = "competing";
                    advice = $"Google splits it between {page} and {string.Join(", ", others)}. Answer it fully on one of them and link the others to it.";
                }
                else if (answered == null)
                {
                    status = "not-answered";
                    advice = $"Google shows {page}, but no heading or FAQ there asks this. Add a short section headed by the question in the searcher's words, with a plain two or three line answer.";
                }
                else if (place is double pl && pl > 10)
                {
                    status = "answered-low";
                    advice = $"{page} answers it under “{answered}”, but at place {pl:0.#}. Put the answer in the first lines of that section and use the searcher's own words in the heading.";
                }
                else
                {
                    status = "answered";
                    advice = $"{page} answers it under “{answered}”.";
                }
                items.Add(new SeoQuestion(q, Tokens(q).Count, LanguageOf(q), TopicOf(q), kind, now.I, now.C, now.P, before.I, before.P, page, others, answered, status, advice));
            }
            items = items.OrderByDescending(x => x.Shown).ThenByDescending(x => x.ShownBefore).ThenBy(x => x.Query).ToList();
            var questionShown = items.Sum(x => x.Shown);
            var hidden = allShown > 0 ? Math.Round(Math.Max(0, 1 - namedShown / allShown), 3) : 0;
            var note = $"From Search Console, {D(p.From)} to {D(p.To)}, against the 28 days before. Google leaves out searches made by very few people, and long questions are often among them: "
                + (allShown > 0 ? $"{hidden:P0} of all showings in these 28 days came from searches Google doesn't name." : "the share can't be worked out yet.")
                + " Which page Google showed comes from the same 28 days; the headings come from the last website check.";
            return new SeoQuestionsResult(D(p.From), D(p.To), items.Count, questionShown, allShown, namedShown, hidden,
                items.GroupBy(x => x.Language).ToDictionary(g => g.Key, g => g.Count()),
                items.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count()),
                items.GroupBy(x => x.Topic).ToDictionary(g => g.Key, g => g.Count()),
                items.Take(300).ToList(), note);
        }
    }
}
