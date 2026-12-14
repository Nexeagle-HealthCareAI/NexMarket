using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>Dr Noori's entry on one directory, as Claude or the team found it.</summary>
    public sealed class DirectoryCheck
    {
        public string Site { get; set; } = "";
        /// <summary>correct | wrong | missing | unchecked</summary>
        public string Status { get; set; } = "unchecked";
        public string? Url { get; set; }
        public string? Name { get; set; }
        public string? Address { get; set; }
        public string? Phone { get; set; }
        public string? Hours { get; set; }
        public string? Specialty { get; set; }
        /// <summary>What is wrong or missing, in plain words.</summary>
        public string? Note { get; set; }
        public DateTime? CheckedAt { get; set; }
        public string? CheckedBy { get; set; }
    }

    /// <summary>A page elsewhere that names Dr Noori or the hospital, found in a monthly check.</summary>
    public sealed class Mention
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Url { get; set; } = "";
        public string Title { get; set; } = "";
        /// <summary>news | directory | social | partner | college | association | other</summary>
        public string Kind { get; set; } = "other";
        /// <summary>The page links to the website (not just names him).</summary>
        public bool Links { get; set; }
        public bool NamesDoctor { get; set; }
        public string? Note { get; set; }
        public DateTime FoundAt { get; set; } = DateTime.UtcNow;
        public string? FoundBy { get; set; }
    }

    public sealed class AiQuestion
    {
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>hi | hinglish | en | bn</summary>
        public string Lang { get; set; } = "en";
    }

    /// <summary>One answer to a set question, from one AI tool, in one month.</summary>
    public sealed class AiAnswer
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string QuestionId { get; set; } = "";
        /// <summary>yyyy-MM</summary>
        public string Month { get; set; } = "";
        /// <summary>Which tool answered, e.g. "Claude (web search)", "Google AI Overview", "ChatGPT".</summary>
        public string Engine { get; set; } = "";
        public bool NamesDoctor { get; set; }
        public bool NamesHospital { get; set; }
        /// <summary>Who it named first, when not Dr Noori.</summary>
        public string? FirstNamed { get; set; }
        public string Summary { get; set; } = "";
        public List<string> Sources { get; set; } = new();
        /// <summary>A fact in the answer that is wrong about Dr Noori (old phone, wrong hospital…).</summary>
        public string? Wrong { get; set; }
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
        public string? CheckedBy { get; set; }
    }

    /// <summary>
    /// Phase 4a of the SEO engine: whether other sites and AI tools describe Dr Noori correctly. Claude checks the directories,
    /// mentions and set questions once a month through web search and saves what it found here; the team can add or correct
    /// entries. Free: no paid data.
    /// </summary>
    public class SeoAuthority
    {
        public const string DirKey = "seo.directories", MentionKey = "seo.mentions", QuestionKey = "seo.aiQuestions", AnswerKey = "seo.aiAnswers", ScoreKey = "seo.scores";
        public static readonly (string Site, string Home)[] Directories =
        {
            ("Justdial", "https://www.justdial.com"), ("Practo", "https://www.practo.com"), ("Sulekha", "https://www.sulekha.com"),
            ("Lybrate", "https://www.lybrate.com"), ("Credihealth", "https://www.credihealth.com"), ("Bajaj Finserv Health", "https://www.bajajfinservhealth.in"),
        };
        public static readonly string[] Statuses = { "correct", "wrong", "missing", "unchecked" };
        public static readonly string[] Kinds = { "news", "directory", "social", "partner", "college", "association", "other" };

        public static readonly List<AiQuestion> DefaultQuestions = new()
        {
            new() { Id = "q1", Text = "Who is a good urologist in Purnia?", Lang = "en" },
            new() { Id = "q2", Text = "Urologist near Kishanganj", Lang = "en" },
            new() { Id = "q3", Text = "Where can I get kidney stone treatment in Purnia?", Lang = "en" },
            new() { Id = "q4", Text = "पूर्णिया में यूरोलॉजिस्ट कौन है?", Lang = "hi" },
            new() { Id = "q5", Text = "पथरी का डॉक्टर पूर्णिया", Lang = "hi" },
            new() { Id = "q6", Text = "pathri ka ilaj Purnia mein kahan hota hai", Lang = "hinglish" },
            new() { Id = "q7", Text = "Araria ke paas urologist", Lang = "hinglish" },
            new() { Id = "q8", Text = "Prostate treatment in Seemanchal", Lang = "en" },
            new() { Id = "q9", Text = "Who is Dr Md Taquedis Noori?", Lang = "en" },
            new() { Id = "q10", Text = "Urologist near Malda or Raiganj", Lang = "en" },
        };

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly IAppSettings _app;
        public SeoAuthority(IAppSettings app) { _app = app; }

        private T Load<T>(string key, Func<T> empty)
        {
            var raw = _app.Get(key);
            if (string.IsNullOrWhiteSpace(raw)) return empty();
            try { return JsonSerializer.Deserialize<T>(raw, Json) ?? empty(); } catch (JsonException) { return empty(); }
        }
        private Task Save(string key, object v, string by, CancellationToken ct) =>
            _app.SetAsync(new Dictionary<string, string?> { [key] = JsonSerializer.Serialize(v, Json) }, Array.Empty<string>(), by, ct);

        public static string MonthOf(DateTime utc) => utc.AddHours(5.5).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        // ── Directories ──
        public List<DirectoryCheck> Dirs()
        {
            var saved = Load(DirKey, () => new List<DirectoryCheck>());
            var all = Directories.Select(d => saved.FirstOrDefault(s => s.Site == d.Site) ?? new DirectoryCheck { Site = d.Site }).ToList();
            all.AddRange(saved.Where(s => Directories.All(d => d.Site != s.Site)));
            return all;
        }
        public async Task<DirectoryCheck> SaveDirAsync(DirectoryCheck c, string by, CancellationToken ct)
        {
            var list = Load(DirKey, () => new List<DirectoryCheck>());
            list.RemoveAll(x => string.Equals(x.Site, c.Site, StringComparison.OrdinalIgnoreCase));
            c.CheckedAt = DateTime.UtcNow; c.CheckedBy = by;
            list.Add(c);
            await Save(DirKey, list, by, ct);
            return c;
        }

        // ── Mentions ──
        public List<Mention> Mentions() => Load(MentionKey, () => new List<Mention>()).OrderByDescending(m => m.FoundAt).ToList();
        /// <summary>Adds a mention, or updates the one already saved for the same address. Returns false when it was already there.</summary>
        public async Task<bool> AddMentionAsync(Mention m, string by, CancellationToken ct)
        {
            var list = Load(MentionKey, () => new List<Mention>());
            var have = list.FirstOrDefault(x => Norm(x.Url) == Norm(m.Url));
            if (have != null) { have.Title = m.Title; have.Kind = m.Kind; have.Links = m.Links; have.NamesDoctor = m.NamesDoctor; have.Note = m.Note; }
            else { m.FoundAt = DateTime.UtcNow; m.FoundBy = by; list.Add(m); }
            await Save(MentionKey, list.OrderByDescending(x => x.FoundAt).Take(500).ToList(), by, ct);
            return have == null;
        }
        public async Task<bool> RemoveMentionAsync(Guid id, string by, CancellationToken ct)
        {
            var list = Load(MentionKey, () => new List<Mention>());
            if (list.RemoveAll(x => x.Id == id) == 0) return false;
            await Save(MentionKey, list, by, ct);
            return true;
        }
        private static string Norm(string url) => url.Trim().TrimEnd('/').Replace("https://", "").Replace("http://", "").Replace("www.", "").ToLowerInvariant();

        // ── AI answers ──
        public List<AiQuestion> Questions() { var q = Load(QuestionKey, () => new List<AiQuestion>()); return q.Count > 0 ? q : DefaultQuestions; }
        public Task SaveQuestionsAsync(List<AiQuestion> q, string by, CancellationToken ct) => Save(QuestionKey, q, by, ct);
        public List<AiAnswer> Answers() => Load(AnswerKey, () => new List<AiAnswer>());
        /// <summary>Saves an answer; one per question, tool and month (a later save replaces it).</summary>
        public async Task SaveAnswerAsync(AiAnswer a, string by, CancellationToken ct)
        {
            var list = Answers();
            list.RemoveAll(x => x.QuestionId == a.QuestionId && x.Month == a.Month && string.Equals(x.Engine, a.Engine, StringComparison.OrdinalIgnoreCase));
            a.CheckedAt = DateTime.UtcNow; a.CheckedBy = by;
            list.Add(a);
            // Keep 24 months.
            var cutoff = MonthOf(DateTime.UtcNow.AddMonths(-24));
            await Save(AnswerKey, list.Where(x => string.CompareOrdinal(x.Month, cutoff) >= 0).ToList(), by, ct);
        }

        // ── Score history (one per day, for the monthly report) ──
        public SortedDictionary<string, int> Scores() => Load(ScoreKey, () => new SortedDictionary<string, int>());
        public async Task RecordScoreAsync(int score, CancellationToken ct)
        {
            var s = Scores();
            s[DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = score;
            while (s.Count > 400) s.Remove(s.Keys.First());
            await Save(ScoreKey, s, "auto", ct);
        }

        /// <summary>Authority out of 10: directories correct (6) and pages that link to the website in the last 3 months (4).</summary>
        public (double Score, bool Measured, string Note) Score()
        {
            var dirs = Dirs();
            var checkedDirs = dirs.Where(d => d.Status != "unchecked").ToList();
            if (checkedDirs.Count == 0) return (0, false, "Not checked yet. The monthly check fills it in.");
            var correct = dirs.Count(d => d.Status == "correct");
            var recent = Mentions().Count(m => m.Links && m.FoundAt >= DateTime.UtcNow.AddDays(-92));
            var score = 6.0 * correct / Math.Max(dirs.Count, 1) + 4.0 * Math.Min(recent / 5.0, 1);
            return (Math.Round(score, 1), true, $"{correct} of {dirs.Count} directories correct; {recent} pages linking to the website found in 3 months.");
        }
    }
}
