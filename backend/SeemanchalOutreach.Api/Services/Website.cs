using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// How the CRM reaches the website's repository on GitHub. Saved in the CRM (Website → Setup); the app's private key
    /// and the token are stored encrypted. Either a GitHub App (app id + private key) or a fine-grained token works.
    /// </summary>
    public class SiteConfig
    {
        public const string Prefix = "site.";
        public static readonly (string Key, bool Secret)[] Fields =
        {
            ("repoOwner", false), ("repoName", false), ("branch", false), ("contentDir", false), ("mediaDir", false), ("siteUrl", false),
            ("appId", false), ("privateKey", true), ("token", true), ("reviewTypes", false), ("departments", false), ("ai", false),
            ("connectedAt", false), ("importedAt", false), ("stagingBranch", false), ("scanFiles", false), ("syncSha", false), ("syncedAt", false),
            ("reReviewMonths", false), ("headOffice", false), ("branches", false), ("siteName", false),
            ("hook1Url", false), ("hook1Secret", true), ("hook2Url", false), ("hook2Secret", true), ("hook3Url", false), ("hook3Secret", true),
        };
        public static readonly string[] DefaultReviewTypes = { "article", "service", "testimonial" };
        public static IEnumerable<string> SecretKeys => Fields.Where(f => f.Secret).Select(f => Prefix + f.Key);

        public string? RepoOwner { get; set; }
        public string? RepoName { get; set; }
        /// <summary>The branch the live website is built from.</summary>
        public string Branch { get; set; } = "main";
        public string ContentDir { get; set; } = "content";
        public string MediaDir { get; set; } = "public/media/blogs";
        public string? SiteUrl { get; set; }
        public string? AppId { get; set; }
        public string? PrivateKey { get; set; }
        public string? Token { get; set; }
        /// <summary>Content types a named reviewer must approve before publishing.</summary>
        public List<string> ReviewTypes { get; set; } = DefaultReviewTypes.ToList();
        /// <summary>A branch the website deploys to a staging address, if it has one; empty = no staging.</summary>
        public string? StagingBranch { get; set; }
        /// <summary>Code files the "Missing information" list reads for [PLACEHOLDER: …] text.</summary>
        public List<string> ScanFiles { get; set; } = new() { "src/data/config.ts" };
        /// <summary>The website commit the CRM last compared with (to notice changes made directly on GitHub).</summary>
        public string? SyncSha { get; set; }
        public string? SyncedAt { get; set; }
        /// <summary>How often a reviewed medical page must be reviewed again.</summary>
        public int ReReviewMonths { get; set; } = 12;
        /// <summary>Branch: the head office organisation whose shared content it can adopt.</summary>
        public string? HeadOffice { get; set; }
        /// <summary>Head office: the branch organisations allowed to adopt its shared content.</summary>
        public List<string> Branches { get; set; } = new();
        /// <summary>Up to three addresses told about every publish, each with its own signing secret.</summary>
        public List<(int N, string Url, string? Secret)> Hooks { get; set; } = new();
        public List<string> Departments { get; set; } = SiteRules.DefaultDepartments.ToList();
        public bool Ai { get; set; }
        public string? ConnectedAt { get; set; }
        public string? ImportedAt { get; set; }

        public bool HasKey => !string.IsNullOrWhiteSpace(Token) || (!string.IsNullOrWhiteSpace(AppId) && !string.IsNullOrWhiteSpace(PrivateKey));
        public bool Connected => !string.IsNullOrWhiteSpace(RepoOwner) && !string.IsNullOrWhiteSpace(RepoName) && HasKey;
        public string Repo => $"{RepoOwner}/{RepoName}";
        public string FilePath(string name) => ContentDir.Trim('/') + "/" + name;
        /// <summary>Where a picture in the media folder is reached on the website ("public/media/blogs" → "/media/blogs").</summary>
        public string MediaUrl(string file)
        {
            var dir = MediaDir.Trim('/');
            if (dir.StartsWith("public/", StringComparison.Ordinal)) dir = dir["public/".Length..];
            else if (dir == "public") dir = "";
            return "/" + (dir.Length > 0 ? dir + "/" : "") + file;
        }

        public static List<string> ListOf(string? v, IEnumerable<string> fallback)
        {
            var list = (v ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => x.ToLowerInvariant()).Distinct().ToList();
            return v == null ? fallback.ToList() : list;
        }

        public static SiteConfig Load(IAppSettings s)
        {
            string? g(string k) { var v = s.Get(Prefix + k); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
            return new SiteConfig
            {
                RepoOwner = g("repoOwner"), RepoName = g("repoName"), Branch = g("branch") ?? "main", ContentDir = g("contentDir") ?? "content",
                MediaDir = g("mediaDir") ?? "public/media/blogs", SiteUrl = g("siteUrl")?.TrimEnd('/'), AppId = g("appId"), PrivateKey = g("privateKey"), Token = g("token"),
                ReviewTypes = ListOf(s.Get(Prefix + "reviewTypes"), DefaultReviewTypes).Where(SiteRules.Types.Contains).Union(new[] { "article" }).ToList(),
                StagingBranch = g("stagingBranch"), SyncSha = g("syncSha"), SyncedAt = g("syncedAt"),
                ReReviewMonths = int.TryParse(g("reReviewMonths"), out var rr) && rr is >= 1 and <= 60 ? rr : 12,
                HeadOffice = g("headOffice"), Branches = (g("branches") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => x.ToLowerInvariant()).ToList(),
                Hooks = new[] { 1, 2, 3 }.Select(n => (n, g($"hook{n}Url"), g($"hook{n}Secret"))).Where(h => h.Item2 != null).Select(h => (h.n, h.Item2!, h.Item3)).ToList(),
                ScanFiles = g("scanFiles") is { } sf ? sf.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"^[\w.\-/]+$")).Take(10).ToList() : new() { "src/data/config.ts" },
                Departments = g("departments") == null ? SiteRules.DefaultDepartments.ToList() : ListOf(g("departments"), SiteRules.DefaultDepartments).Where(SiteRules.SlugOk).ToList(),
                Ai = g("ai") == "on", ConnectedAt = g("connectedAt"), ImportedAt = g("importedAt"),
            };
        }
    }

    /// <summary>
    /// The rules for website content, with no database or network in them so they can be tested:
    /// what a valid article, question or hospital-details record is (the same checks the website's own build makes),
    /// who may move it where, and the exact files the website is given.
    /// </summary>
    public static class SiteRules
    {
        public static string[] Types => SiteTypes.All.Select(t => t.Key).ToArray();
        public static readonly string[] FaqCategories = { "appointment", "consultation", "hospital", "medical" };
        public static readonly string[] DefaultDepartments = { "urology", "ent", "general-medicine", "anesthesiology", "neurology" };
        public static readonly string[] SiteKeys = { "phone", "whatsappNumber", "email", "website", "consultationTimings", "emergencyInfo", "description", "medicalDisclaimer" };
        public static readonly Dictionary<string, string> SiteLabels = new()
        {
            ["phone"] = "Phone number", ["whatsappNumber"] = "WhatsApp number", ["email"] = "Email", ["website"] = "Website address",
            ["consultationTimings"] = "Consultation timings", ["emergencyInfo"] = "Emergency information", ["description"] = "Short description of the hospital",
            ["medicalDisclaimer"] = "Medical disclaimer",
        };

        public const int TitleBest = 60;
        public const int ExcerptMin = 70;
        public const int ExcerptMax = 160;
        public const int MaxSections = 30;
        public const int MaxImageBytes = 2 * 1024 * 1024;
        public static readonly Dictionary<string, string> ImageTypes = new() { ["image/jpeg"] = "jpg", ["image/png"] = "png", ["image/webp"] = "webp" };

        private static readonly Regex SlugRx = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled);
        public static bool SlugOk(string? s) => !string.IsNullOrEmpty(s) && s.Length <= 80 && SlugRx.IsMatch(s);

        /// <summary>"Kidney Stones: What to Do?" → "kidney-stones-what-to-do".</summary>
        public static string Slug(string? title)
        {
            var sb = new StringBuilder();
            foreach (var ch in (title ?? "").Trim().ToLowerInvariant())
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) sb.Append(ch);
                else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            }
            var s = sb.ToString().Trim('-');
            if (s.Length > 70) { s = s[..70]; var cut = s.LastIndexOf('-'); if (cut > 30) s = s[..cut]; }
            return s.Trim('-');
        }

        public static JsonObject Parse(string? json)
        {
            try { return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { return new JsonObject(); }
        }

        public static string Text(JsonNode? n)
        {
            if (n is JsonValue v && v.TryGetValue<string>(out var s)) return Regex.Replace(s, @"[ \t ]+", " ").Trim();
            return "";
        }

        private static List<string> Texts(JsonNode? n, int max) =>
            (n as JsonArray)?.Select(Text).Where(t => t.Length > 0).Take(max).ToList() ?? new List<string>();

        private static JsonArray Arr(IEnumerable<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());

        /// <summary>The working copy in the website's shape: known fields only, trimmed, empty lines dropped.</summary>
        public static JsonObject Clean(string type, JsonObject d)
        {
            if (SiteTypes.IsGeneric(type)) return SiteTypes.Clean(SiteTypes.Of(type), d);
            var o = new JsonObject();
            if (type == "faq")
            {
                o["id"] = Text(d["id"]); o["question"] = Text(d["question"]); o["answer"] = Text(d["answer"]); o["category"] = Text(d["category"]).ToLowerInvariant();
                return o;
            }
            if (type == "site")
            {
                foreach (var k in SiteKeys) o[k] = Text(d[k]);
                // Optional: used by starter websites (the hospital's own website keeps these in its code).
                foreach (var k in new[] { "name", "address" }) if (Text(d[k]).Length > 0) o[k] = Text(d[k]);
                return o;
            }
            o["slug"] = Text(d["slug"]).ToLowerInvariant();
            o["title"] = Text(d["title"]); o["excerpt"] = Text(d["excerpt"]); o["departmentId"] = Text(d["departmentId"]).ToLowerInvariant(); o["author"] = Text(d["author"]);
            if (Text(d["language"]).ToLowerInvariant() is "hi" or "bn") o["language"] = Text(d["language"]).ToLowerInvariant();
            if (Text(d["translationOf"]).Length > 0) o["translationOf"] = Text(d["translationOf"]).ToLowerInvariant();
            if (d["image"] is JsonObject img && (Text(img["src"]).Length > 0 || Text(img["alt"]).Length > 0))
                o["image"] = new JsonObject { ["src"] = Text(img["src"]), ["alt"] = Text(img["alt"]) };
            var sections = new JsonArray();
            foreach (var sec in (d["sections"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(MaxSections))
            {
                var heading = Text(sec["heading"]); var paras = Texts(sec["paragraphs"], 40); var points = Texts(sec["points"], 40);
                if (heading.Length == 0 && paras.Count == 0 && points.Count == 0) continue;
                var s = new JsonObject { ["heading"] = heading, ["paragraphs"] = Arr(paras) };
                if (points.Count > 0) s["points"] = Arr(points);
                // Lines after the list: the website shows them below the points.
                if (Texts(sec["closing"], 20) is { Count: > 0 } closing) s["closing"] = Arr(closing);
                sections.Add(s);
            }
            o["sections"] = sections;
            // The opening paragraphs, the questions at the end and the title and description in Google.
            // The website shows all of them; without them here, editing an article in the CRM would drop them.
            if (Texts(d["intro"], 10) is { Count: > 0 } intro) o["intro"] = Arr(intro);
            var faqs = new JsonArray();
            foreach (var f in (d["faqs"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(15))
            {
                var q = Text(f["question"]); var a = Text(f["answer"]);
                if (q.Length == 0 || a.Length == 0) continue;
                faqs.Add(new JsonObject { ["question"] = q, ["answer"] = a });
            }
            if (faqs.Count > 0) o["faqs"] = faqs;
            if (Text(d["seoTitle"]) is { Length: > 0 } seoTitle) o["seoTitle"] = seoTitle.Length > 120 ? seoTitle[..120] : seoTitle;
            if (Text(d["seoDescription"]) is { Length: > 0 } seoDesc) o["seoDescription"] = seoDesc.Length > 300 ? seoDesc[..300] : seoDesc;
            var refs = new JsonArray();
            foreach (var r in (d["references"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(20))
            {
                var label = Text(r["label"]); var url = Text(r["url"]);
                if (label.Length == 0 && url.Length == 0) continue;
                refs.Add(new JsonObject { ["label"] = label, ["url"] = url });
            }
            if (refs.Count > 0) o["references"] = refs;
            var related = new JsonArray();
            foreach (var r in (d["related"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(8))
            {
                var label = Text(r["label"]); var href = Text(r["href"]);
                if (label.Length == 0 && href.Length == 0) continue;
                related.Add(new JsonObject { ["label"] = label, ["href"] = href });
            }
            if (related.Count > 0) o["related"] = related;
            return o;
        }

        public static string KeyOf(string type, JsonObject d) =>
            SiteTypes.IsGeneric(type) ? SiteTypes.KeyOf(SiteTypes.Of(type), d) : type == "site" ? "site" : Text(d[type == "faq" ? "id" : "slug"]).ToLowerInvariant();
        public static string TitleOf(string type, JsonObject d) =>
            SiteTypes.IsGeneric(type) ? SiteTypes.TitleOf(SiteTypes.Of(type), d) : type == "site" ? "Hospital details" : Text(d[type == "faq" ? "question" : "title"]);

        /// <summary>What stops this from going to the website, in plain words. Empty when it is fine.</summary>
        public static List<string> Problems(string type, JsonObject d, IReadOnlyCollection<string> departments, bool hasPicture = false)
        {
            if (SiteTypes.IsGeneric(type)) return SiteTypes.Problems(SiteTypes.Of(type), d, departments);
            var p = new List<string>();
            if (type == "site")
            {
                foreach (var k in SiteKeys) if (Text(d[k]).Length == 0) p.Add($"{SiteLabels[k]} is empty.");
                if (Text(d["phone"]).Length > 0 && !Regex.IsMatch(Text(d["phone"]), @"^\d{10}$")) p.Add("The phone number must be the 10 digits only, without +91, spaces or dashes.");
                return p;
            }
            if (type == "faq")
            {
                if (!SlugOk(Text(d["id"]))) p.Add("The question needs a short id in lowercase letters, numbers and hyphens.");
                if (Text(d["question"]).Length == 0) p.Add("Write the question.");
                if (Text(d["answer"]).Length == 0) p.Add("Write the answer.");
                if (!FaqCategories.Contains(Text(d["category"]))) p.Add("Pick what the question is about.");
                return p;
            }
            if (!SlugOk(Text(d["slug"]))) p.Add("The web address needs lowercase letters, numbers and hyphens only.");
            if (Text(d["title"]).Length == 0) p.Add("Write the title.");
            if (Text(d["excerpt"]).Length == 0) p.Add("Write the short summary.");
            if (Text(d["author"]).Length == 0) p.Add("Write who the author is.");
            if (!departments.Contains(Text(d["departmentId"]))) p.Add("Pick the department.");
            var sections = (d["sections"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            if (sections.Count == 0) p.Add("Add at least one section.");
            for (var i = 0; i < sections.Count; i++)
            {
                var s = sections[i];
                if (Text(s["heading"]).Length == 0) p.Add($"Section {i + 1} has no heading.");
                if (Texts(s["paragraphs"], 99).Count == 0 && Texts(s["points"], 99).Count == 0) p.Add($"Section {i + 1} (\"{Text(s["heading"])}\") is empty.");
            }
            var refs = (d["references"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            for (var i = 0; i < refs.Count; i++)
                if (Text(refs[i]["label"]).Length == 0 || !Regex.IsMatch(Text(refs[i]["url"]), @"^https://\S+$")) p.Add($"Reference {i + 1} needs a name and a link that starts with https://.");
            var rel = (d["related"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            for (var i = 0; i < rel.Count; i++)
                if (Text(rel[i]["label"]).Length == 0 || !SiteTypes.PathOk(Text(rel[i]["href"]))) p.Add($"Related link {i + 1} needs a name and a page address on this website, like /blogs/kidney-stones.");
            if (Text(d["translationOf"]).Length > 0 && !SlugOk(Text(d["translationOf"]))) p.Add("The original article's address isn't valid.");
            var img = d["image"] as JsonObject;
            if (hasPicture || (img != null && Text(img["src"]).Length > 0))
            {
                if (img == null || Text(img["alt"]).Length == 0) p.Add("Describe the picture in a few words (for people who can't see it, and for Google).");
                if (!hasPicture && img != null && !Text(img["src"]).StartsWith('/')) p.Add("The picture must be one uploaded here.");
            }
            return p;
        }

        /// <summary>Things that don't stop publishing but are worth fixing for search results.</summary>
        public static List<string> Warnings(string type, JsonObject d, bool hasPicture = false)
        {
            var w = new List<string>();
            if (type != "article") return w;
            var title = Text(d["title"]); var ex = Text(d["excerpt"]);
            if (title.Length > TitleBest) w.Add($"The title is {title.Length} characters. Google usually cuts titles after about {TitleBest}.");
            if (ex.Length > 0 && ex.Length < ExcerptMin) w.Add($"The summary is short ({ex.Length} characters). {ExcerptMin} to {ExcerptMax} reads best in search results.");
            if (ex.Length > ExcerptMax) w.Add($"The summary is {ex.Length} characters. Google usually cuts it after about {ExcerptMax}.");
            if (!hasPicture && Text((d["image"] as JsonObject)?["src"]).Length == 0) w.Add("There is no picture. Articles with one get more clicks when shared.");
            if ((d["references"] as JsonArray)?.Count is null or 0) w.Add("There are no references. Medical facts are more trusted with a source.");
            var words = (d["sections"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Sum(s => Texts(s["paragraphs"], 99).Concat(Texts(s["points"], 99)).Sum(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length));
            if (words > 0 && words < 300) w.Add($"The article is short (about {words} words). 600 or more usually does better.");
            w.AddRange(SiteWriting.Check(d));
            return w;
        }

        public static bool NeedsReview(string type, SiteConfig c) => c.ReviewTypes.Contains(type);

        /// <summary>
        /// Checks that need the other items: a location page must be its own (at least 120 words of its own, the town named,
        /// and not mostly the same words as another location page), so the website never has thin copies of one page.
        /// </summary>
        public static List<string> ExtraProblems(SiteContent c, JsonObject d, IEnumerable<SiteContent> all)
        {
            var p = new List<string>();
            if (c.Type != "location") return p;
            var own = Text(d["intro"]) + " " + Text(d["howToReach"]);
            var words = Regex.Matches(own, @"[\p{L}\p{N}']+").Count;
            if (words < 120) p.Add($"The page has {words} words of its own; write at least 120 about this place (how to reach, nearby landmarks, what people there often come for).");
            var town = Text(d["town"]);
            if (town.Length > 0 && !own.Contains(town, StringComparison.OrdinalIgnoreCase)) p.Add($"Name {town} in the text.");
            foreach (var o in all.Where(x => x.Type == "location" && x.Id != c.Id && !x.Archived))
            {
                var od = Parse(o.Data);
                var sim = Similarity(own, Text(od["intro"]) + " " + Text(od["howToReach"]));
                if (sim >= 0.5) p.Add($"It is {sim:P0} the same as \"{o.Title}\". Rewrite it with what is true only of this place.");
            }
            return p;
        }

        /// <summary>How much two texts share, as runs of three words (0 = nothing, 1 = the same).</summary>
        public static double Similarity(string a, string b)
        {
            HashSet<string> Sh(string t)
            {
                var w = Regex.Matches(t.ToLowerInvariant(), @"[\p{L}\p{N}']+").Select(m => m.Value).ToList();
                var set = new HashSet<string>();
                for (var i = 0; i + 2 < w.Count; i++) set.Add(w[i] + " " + w[i + 1] + " " + w[i + 2]);
                return set;
            }
            var x = Sh(a); var y = Sh(b);
            if (x.Count == 0 || y.Count == 0) return 0;
            return Math.Round((double)x.Intersect(y).Count() / Math.Min(x.Count, y.Count), 2);
        }

        public static bool Live(SiteContent c) => !string.IsNullOrEmpty(c.Published);

        // What may happen next, as the reason it can't (null = it can).
        public static string? CantEdit(SiteContent c) =>
            c.Archived ? "This is archived. Bring it back first." : c.Status == "publishing" ? "This is being published right now. Try again in a few minutes." : null;

        /// <summary>A live page of a kind that needs review, whose last review is older than the set months (or was never recorded).</summary>
        public static bool DueForReview(SiteContent c, SiteConfig cfg, DateOnly today) =>
            !c.Archived && Live(c) && c.Status == "published" && NeedsReview(c.Type, cfg) && (c.ReviewedOn == null || c.ReviewedOn.Value.AddMonths(cfg.ReReviewMonths) <= today);

        public static string? CantSubmit(SiteContent c, List<string> problems, bool dueForReview = false) =>
            CantEdit(c) ?? (c.Status is "review" ? "This is already waiting for review."
                : c.Status is "approved" ? "This is already approved."
                : c.Status is "published" && !dueForReview ? "Nothing has changed since it was published."
                : problems.Count > 0 ? problems[0] : null);

        public static string? CantReview(SiteContent c) =>
            CantEdit(c) ?? (c.Status == "review" ? null : "This isn't waiting for review.");

        public static string? CantPublish(SiteContent c, SiteConfig cfg, List<string> problems) =>
            CantEdit(c) ?? (problems.Count > 0 ? problems[0]
                : c.Status != "approved" ? (NeedsReview(c.Type, cfg) ? "A reviewer has to approve this first." : "Mark it ready first.")
                : NeedsReview(c.Type, cfg) && string.IsNullOrWhiteSpace(c.ReviewedByName) ? "A named reviewer has to approve this first." : null);

        public static string? CantUnpublish(SiteContent c) =>
            c.Status == "publishing" ? "This is being published right now. Try again in a few minutes."
            : c.Type == "site" ? "The hospital's details can't be taken off the website."
            : !SiteTypes.Of(c.Type).CanUnpublish ? "A service page can't be taken off the website here; change its text instead."
            : !Live(c) ? "This isn't on the website." : null;

        public static string? CantArchive(SiteContent c) =>
            c.Status == "publishing" ? "This is being published right now." : Live(c) ? "Take it off the website first."
            : c.Type is "site" or "service" ? "This can't be archived." : null;

        /// <summary>The copy the website gets. An article keeps its first publishing date and carries its reviewer's name.</summary>
        public static JsonObject LiveCopy(SiteContent c, DateOnly today, string? pictureUrl)
        {
            if (SiteTypes.IsGeneric(c.Type)) return SiteTypes.LiveCopy(SiteTypes.Of(c.Type), Parse(c.Data));
            var d = Clean(c.Type, Parse(c.Data));
            if (c.Type != "article") return d;
            var o = new JsonObject
            {
                ["slug"] = Text(d["slug"]), ["title"] = Text(d["title"]), ["excerpt"] = Text(d["excerpt"]), ["departmentId"] = Text(d["departmentId"]),
                ["status"] = "published",
                ["publishedAt"] = (c.FirstPublishedOn ?? today).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["author"] = Text(d["author"]),
            };
            if (!string.IsNullOrWhiteSpace(c.ReviewedByName))
            {
                o["reviewedBy"] = c.ReviewedByName.Trim();
                if (c.ReviewedOn != null) o["reviewedOn"] = c.ReviewedOn.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }
            if (d["language"] != null) o["language"] = d["language"]!.DeepClone();
            if (d["translationOf"] != null) o["translationOf"] = d["translationOf"]!.DeepClone();
            var img = d["image"] as JsonObject;
            var src = pictureUrl ?? Text(img?["src"]);
            if (src.Length > 0) o["image"] = new JsonObject { ["src"] = src, ["alt"] = Text(img?["alt"]) };
            if (d["seoTitle"] != null) o["seoTitle"] = d["seoTitle"]!.DeepClone();
            if (d["seoDescription"] != null) o["seoDescription"] = d["seoDescription"]!.DeepClone();
            if (d["intro"] != null) o["intro"] = d["intro"]!.DeepClone();
            o["sections"] = d["sections"]!.DeepClone();
            if (d["faqs"] != null) o["faqs"] = d["faqs"]!.DeepClone();
            if (d["references"] != null) o["references"] = d["references"]!.DeepClone();
            if (d["related"] != null) o["related"] = d["related"]!.DeepClone();
            return o;
        }

        private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        public static string FileText(JsonNode n) => n.ToJsonString(Pretty).Replace("\r\n", "\n") + "\n";

        /// <summary>content/blog.json: newest first, then by address, so the same articles always give the same file.</summary>
        public static string BlogFile(IEnumerable<JsonObject> live) =>
            FileText(new JsonArray(live.OrderByDescending(a => Text(a["publishedAt"]), StringComparer.Ordinal).ThenBy(a => Text(a["slug"]), StringComparer.Ordinal)
                .Select(a => (JsonNode)a.DeepClone()).ToArray()));

        /// <summary>content/faqs.json in the order set in the CRM.</summary>
        public static string FaqFile(IEnumerable<(int Order, JsonObject Faq)> live) =>
            FileText(new JsonArray(live.OrderBy(f => f.Order).ThenBy(f => Text(f.Faq["id"]), StringComparer.Ordinal).Select(f => (JsonNode)f.Faq.DeepClone()).ToArray()));

        /// <summary>The plain reason in a failed build's log (the website prints "content/&lt;file&gt;: …"), or null.</summary>
        public static string? FailureReason(string? log)
        {
            if (string.IsNullOrEmpty(log)) return null;
            var m = Regex.Match(log, @"content/[\w.\-]+\.json: [^\r\n]{3,300}");
            if (m.Success) return m.Value.Trim();
            m = Regex.Match(log, @"(?:##\[error\]|error TS\d+:|ERROR:?)\s*([^\r\n]{3,300})");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        public static string Tail(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[^max..];
    }

    public class GitHubException : Exception
    {
        public int Status { get; }
        public GitHubException(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>The few GitHub calls publishing needs, for one repository, as a GitHub App or with a token.</summary>
    public class GitHubClient
    {
        private readonly IHttpClientFactory _http;
        private readonly IMemoryCache _cache;
        public GitHubClient(IHttpClientFactory http, IMemoryCache cache) { _http = http; _cache = cache; }

        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>A short-lived proof that we are the GitHub App, signed with its private key.</summary>
        public static string AppJwt(string appId, string privateKeyPem, DateTimeOffset now)
        {
            using var rsa = RSA.Create();
            try { rsa.ImportFromPem(privateKeyPem.Trim()); }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            { throw new GitHubException(400, "The private key can't be read. Paste the whole .pem file, from -----BEGIN to -----END."); }
            var head = B64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
            var t = now.ToUnixTimeSeconds();
            var body = B64Url(Encoding.UTF8.GetBytes($"{{\"iat\":{t - 60},\"exp\":{t + 540},\"iss\":\"{appId.Trim()}\"}}"));
            var sig = rsa.SignData(Encoding.ASCII.GetBytes(head + "." + body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return head + "." + body + "." + B64Url(sig);
        }

        private async Task<HttpResponseMessage> RawAsync(string bearer, HttpMethod method, string url, JsonNode? body, CancellationToken ct)
        {
            var req = new HttpRequestMessage(method, url.StartsWith("http", StringComparison.Ordinal) ? url : "https://api.github.com" + url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            req.Headers.UserAgent.ParseAdd("NexMarket-CRM/1.0");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            try { return await _http.CreateClient("github").SendAsync(req, ct); }
            catch (HttpRequestException) { throw new GitHubException(502, "Couldn't reach GitHub just now."); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new GitHubException(504, "GitHub took too long to answer."); }
        }

        private static string Plain(int status, string? message, SiteConfig c) => status switch
        {
            401 => "GitHub refused the key. Check the app id and private key (or the token) in Website → Setup.",
            403 => "GitHub says this key isn't allowed to do that. The app needs: Contents, Pull requests (read and write), Checks and Actions (read)." + (string.IsNullOrWhiteSpace(message) ? "" : $" ({message})"),
            404 => $"GitHub can't find {c.Repo}, or the app isn't installed on that repository.",
            _ => $"GitHub answered {status}" + (string.IsNullOrWhiteSpace(message) ? "." : $": {message}"),
        };

        public async Task<string> TokenAsync(SiteConfig c, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(c.Token)) return c.Token!.Trim();
            if (string.IsNullOrWhiteSpace(c.AppId) || string.IsNullOrWhiteSpace(c.PrivateKey)) throw new GitHubException(400, "The website isn't connected yet. Add the GitHub key in Website → Setup.");
            var key = $"gh-token:{c.AppId}:{c.Repo}:{c.PrivateKey!.Length}";
            if (_cache.TryGetValue(key, out string? cached) && cached != null) return cached;
            var jwt = AppJwt(c.AppId!, c.PrivateKey!, DateTimeOffset.UtcNow);
            using var inst = await RawAsync(jwt, HttpMethod.Get, $"/repos/{c.Repo}/installation", null, ct);
            if (!inst.IsSuccessStatusCode) throw new GitHubException((int)inst.StatusCode, Plain((int)inst.StatusCode, null, c));
            var id = JsonNode.Parse(await inst.Content.ReadAsStringAsync(ct))?["id"]?.ToString();
            using var tok = await RawAsync(jwt, HttpMethod.Post, $"/app/installations/{id}/access_tokens", null, ct);
            if (!tok.IsSuccessStatusCode) throw new GitHubException((int)tok.StatusCode, Plain((int)tok.StatusCode, null, c));
            var node = JsonNode.Parse(await tok.Content.ReadAsStringAsync(ct));
            var token = node?["token"]?.ToString() ?? throw new GitHubException(502, "GitHub gave no token.");
            _cache.Set(key, token, TimeSpan.FromMinutes(45));
            // What the installation was actually granted (the app's settings, as accepted on the organisation).
            if (node?["permissions"] is JsonObject granted) _cache.Set(key + ":perms", granted.ToJsonString(), TimeSpan.FromMinutes(45));
            return token;
        }

        /// <summary>
        /// For the connection test: a fresh key from GitHub (so permissions accepted a moment ago count), and what the app
        /// was granted on this repository, e.g. contents: write. Null when a token is used instead of an app.
        /// </summary>
        public async Task<JsonObject?> AppPermissionsAsync(SiteConfig c, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(c.Token) || string.IsNullOrWhiteSpace(c.AppId) || string.IsNullOrWhiteSpace(c.PrivateKey)) return null;
            var key = $"gh-token:{c.AppId}:{c.Repo}:{c.PrivateKey!.Length}";
            _cache.Remove(key);
            _cache.Remove(key + ":perms");
            await TokenAsync(c, ct);
            return _cache.TryGetValue(key + ":perms", out string? json) && json != null ? JsonNode.Parse(json) as JsonObject : null;
        }

        /// <summary>One call under /repos/{owner}/{name}. Null when <paramref name="missingOk"/> and GitHub says 404.</summary>
        public async Task<JsonNode?> SendAsync(SiteConfig c, HttpMethod method, string path, JsonNode? body, CancellationToken ct, bool missingOk = false)
        {
            using var res = await RawAsync(await TokenAsync(c, ct), method, $"/repos/{c.Repo}{path}", body, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (missingOk && (int)res.StatusCode == 404) return null;
            if (!res.IsSuccessStatusCode)
            {
                string? msg = null;
                try { msg = JsonNode.Parse(text)?["message"]?.ToString(); } catch (JsonException) { }
                throw new GitHubException((int)res.StatusCode, Plain((int)res.StatusCode, msg, c));
            }
            try { return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text); }
            catch (JsonException) { return new JsonObject(); }
        }

        public Task<JsonNode?> GetAsync(SiteConfig c, string path, CancellationToken ct, bool missingOk = false) => SendAsync(c, HttpMethod.Get, path, null, ct, missingOk);

        /// <summary>A text file on a branch, or null when it isn't there.</summary>
        public async Task<string?> FileAsync(SiteConfig c, string path, string branch, CancellationToken ct)
        {
            var n = await GetAsync(c, $"/contents/{path}?ref={Uri.EscapeDataString(branch)}", ct, missingOk: true);
            var b64 = n?["content"]?.ToString();
            if (string.IsNullOrEmpty(b64)) return n == null ? null : "";
            return Encoding.UTF8.GetString(Convert.FromBase64String(b64.Replace("\n", "")));
        }

        /// <summary>The log of one build job (plain text), or "" when it can't be read.</summary>
        public async Task<string> JobLogAsync(SiteConfig c, string jobId, CancellationToken ct)
        {
            try
            {
                using var res = await RawAsync(await TokenAsync(c, ct), HttpMethod.Get, $"/repos/{c.Repo}/actions/jobs/{jobId}/logs", null, ct);
                return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : "";
            }
            catch (GitHubException) { return ""; }
        }
    }

    /// <summary>
    /// Publishing to the website. A publish is a pull request with the content files: the website's own checks run on
    /// it, the CRM merges it when they pass, and the website deploys as it always does. If a check fails, nothing is
    /// merged, the live site stays as it was, and the reason is shown in plain words.
    /// </summary>
    public class SitePublisher
    {
        public static readonly string[] Active = { "queued", "checking", "merging", "deploying" };
        public const int ChecksMinutes = 45;
        public const int MergeHours = 24;

        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _app;
        private readonly GitHubClient _gh;
        private readonly IFileStore _files;
        private readonly INotifier _notifier;
        public SitePublisher(IMarketingDbContext db, IAppSettings app, GitHubClient gh, IFileStore files, INotifier notifier)
        { _db = db; _app = app; _gh = gh; _files = files; _notifier = notifier; }

        /// <summary>Publish or take down one item (Id = the item), or copy one library picture (Action "media", Id = the picture).</summary>
        public record Ask(Guid Id, string Action);

        public static string PictureFile(SiteContent c) => $"{c.Key}.{SiteRules.ImageTypes.GetValueOrDefault(c.ImageMime ?? "", "jpg")}";
        public static string BlogPath(string slug) => "/blogs/" + slug;

        /// <summary>The whole content file for one kind, from what will be live.</summary>
        public static string FileFor(string type, IEnumerable<(SiteContent Item, JsonObject Live)> live)
        {
            var rows = live.ToList();
            return type switch
            {
                "article" => SiteRules.BlogFile(rows.Select(r => r.Live)),
                "faq" => SiteRules.FaqFile(rows.Select(r => (r.Item.SortOrder, r.Live))),
                "site" => rows.Count == 0 ? "" : SiteRules.FileText(rows[0].Live),
                _ => SiteTypes.FileFor(SiteTypes.Of(type), rows),
            };
        }

        /// <summary>Lines up a publish. Returns the reason it can't start, or the new job.</summary>
        public async Task<(string? Problem, SitePublish? Job)> StartAsync(IReadOnlyList<Ask> asks, string by, string byName, CancellationToken ct, string target = "live")
        {
            var cfg = SiteConfig.Load(_app);
            if (!cfg.Connected) return ("The website isn't connected yet. A developer does that once in Website → Setup.", null);
            if (cfg.ImportedAt == null) return ("First bring in what is on the website now (Website → Setup → Bring in from the website), so nothing there is lost.", null);
            if (target == "staging" && string.IsNullOrWhiteSpace(cfg.StagingBranch)) return ("There is no staging branch set in Setup.", null);
            if (asks.Count == 0) return ("Pick what to publish.", null);
            if (asks.Count > 40) return ("Publish up to 40 things at a time.", null);
            if (await _db.SitePublishes.AnyAsync(p => Active.Contains(p.Status), ct)) return ("Another publish is still running. Wait for it to finish.", null);

            var all = await _db.SiteContents.Where(c => !c.Archived || c.Published != null).ToListAsync(ct);
            var media = await _db.SiteMedia.Where(m => !m.Archived).ToListAsync(ct);
            var today = AttendanceService.TodayIst;
            var items = new JsonArray(); var files = new JsonArray(); var titles = new List<string>(); var touched = new HashSet<string>();
            var mediaIds = new HashSet<Guid>();
            var next = all.ToDictionary(c => c.Id, c => c.Published);
            var added = new List<SiteContent>();
            foreach (var ask in asks.GroupBy(a => a.Id).Select(g => g.First()))
            {
                if (ask.Action == "media")
                {
                    var m = media.FirstOrDefault(x => x.Id == ask.Id);
                    if (m == null) return ("One of those pictures can't be found any more.", null);
                    mediaIds.Add(m.Id); titles.Add($"Picture: {m.Name}");
                    continue;
                }
                var c = all.FirstOrDefault(x => x.Id == ask.Id && !x.Archived) ?? all.FirstOrDefault(x => x.Id == ask.Id && ask.Action == "unpublish");
                if (c == null) return ("One of those can't be found any more.", null);
                var data = SiteRules.Parse(c.Data);
                if (ask.Action == "unpublish")
                {
                    if (SiteRules.CantUnpublish(c) is { } no) return ($"{c.Title}: {no}", null);
                    next[c.Id] = null;
                    titles.Add($"Take down: {c.Title}");
                }
                else
                {
                    var problems = SiteRules.Problems(c.Type, data, cfg.Departments, c.ImageKey != null);
                    problems.AddRange(SiteRules.ExtraProblems(c, data, all));
                    if (SiteRules.CantPublish(c, cfg, problems) is { } no) return ($"{c.Title}: {no}", null);
                    string? picture = null;
                    if (c.Type == "article" && c.ImageKey != null)
                    {
                        var file = PictureFile(c);
                        picture = cfg.MediaUrl(file);
                        files.Add(new JsonObject { ["path"] = cfg.MediaDir.Trim('/') + "/" + file, ["fileKey"] = c.ImageKey });
                    }
                    var copy = SiteRules.LiveCopy(c, today, picture);
                    next[c.Id] = copy.ToJsonString();
                    titles.Add($"Publish: {c.Title}");
                    // An article whose address changed leaves a redirect from the old address, and older redirects follow it.
                    var oldSlug = c.Type == "article" && c.Published != null ? SiteRules.Text(SiteRules.Parse(c.Published)["slug"]) : "";
                    if (oldSlug.Length > 0 && oldSlug != c.Key)
                    {
                        var from = BlogPath(oldSlug); var to = BlogPath(c.Key);
                        foreach (var r in all.Where(x => x.Type == "redirect" && x.Published != null && SiteRules.Text(SiteRules.Parse(x.Published)["to"]) == from))
                        {
                            var rd = SiteRules.Parse(r.Data); rd["to"] = to; r.Data = rd.ToJsonString(); r.Version++; r.Title = SiteRules.TitleOf("redirect", rd);
                            next[r.Id] = SiteTypes.LiveCopy(SiteTypes.Redirect, rd).ToJsonString(); touched.Add("redirect");
                            items.Add(new JsonObject { ["id"] = r.Id.ToString(), ["action"] = "publish", ["was"] = r.Status, ["live"] = next[r.Id], ["version"] = r.Version });
                            r.Status = "publishing";
                        }
                        var existing = all.FirstOrDefault(x => x.Type == "redirect" && x.Key == from);
                        var red = new JsonObject { ["from"] = from, ["to"] = to };
                        if (existing == null)
                        {
                            existing = new SiteContent { Type = "redirect", Key = from, Title = SiteRules.TitleOf("redirect", red), Data = red.ToJsonString(), Status = "approved", CreatedBy = by, CreatedByName = byName, UpdatedByName = byName };
                            _db.SiteContents.Add(existing); added.Add(existing); next[existing.Id] = null;
                            _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = existing.Id, Version = 1, Action = "created", Data = existing.Data, Note = $"Made when \"{c.Title}\" moved", By = by, ByName = byName });
                        }
                        else { existing.Data = red.ToJsonString(); existing.Version++; existing.Archived = false; }
                        next[existing.Id] = SiteTypes.LiveCopy(SiteTypes.Redirect, red).ToJsonString(); touched.Add("redirect");
                        items.Add(new JsonObject { ["id"] = existing.Id.ToString(), ["action"] = "publish", ["was"] = "approved", ["live"] = next[existing.Id], ["version"] = existing.Version });
                        existing.Status = "publishing";
                    }
                }
                touched.Add(c.Type);
                items.Add(new JsonObject { ["id"] = c.Id.ToString(), ["action"] = ask.Action == "unpublish" ? "unpublish" : "publish", ["was"] = c.Status, ["live"] = next[c.Id], ["version"] = c.Version });
                c.Status = "publishing";
            }
            all.AddRange(added);

            // Library pictures used by what is being published, that the website doesn't have yet (or has an older copy of).
            var newText = string.Join("\n", items.OfType<JsonObject>().Select(i => i["live"]?.ToString() ?? ""));
            foreach (var m in media.Where(m => !m.OnSite && newText.Contains(m.Path, StringComparison.Ordinal))) mediaIds.Add(m.Id);
            foreach (var m in media.Where(m => mediaIds.Contains(m.Id)))
                files.Add(new JsonObject { ["path"] = "public" + m.Path, ["fileKey"] = m.Key, ["mediaId"] = m.Id.ToString() });

            // Only the files for the kinds of content in this publish are written; the others are left exactly as they are.
            foreach (var type in touched)
            {
                var t = SiteTypes.Of(type);
                var live = all.Where(c => c.Type == type && next[c.Id] != null).Select(c => (c, SiteRules.Parse(next[c.Id]))).ToList();
                if (type == "doctor" && live.Count == 0) return ("The website needs at least one doctor on the Our doctors page.", null);
                if (type == "site" && live.Count == 0) continue;
                files.Add(new JsonObject { ["path"] = cfg.FilePath(t.File), ["text"] = FileFor(type, live) });
            }
            if (items.Count == 0 && mediaIds.Count == 0) return ("Pick what to publish.", null);

            var title = (target == "staging" ? "Staging: " : "") + (titles.Count == 1 ? titles[0] : $"{titles[0]} and {titles.Count - 1} more");
            var job = new SitePublish
            {
                Title = title.Length > 200 ? title[..200] : title, Items = items.ToJsonString(), Files = files.ToJsonString(), StartedBy = by, StartedByName = byName,
                Target = target, Media = new JsonArray(mediaIds.Select(x => (JsonNode)JsonValue.Create(x.ToString())!).ToArray()).ToJsonString(),
            };
            _db.SitePublishes.Add(job);
            await _db.SaveChangesAsync(ct);
            return (null, job);
        }

        private static IEnumerable<JsonObject> ItemsOf(SitePublish p) => (JsonNode.Parse(p.Items) as JsonArray ?? new JsonArray()).OfType<JsonObject>();
        private static IEnumerable<Guid> MediaOf(SitePublish p) => (JsonNode.Parse(string.IsNullOrEmpty(p.Media) ? "[]" : p.Media) as JsonArray ?? new JsonArray())
            .Select(x => Guid.TryParse(x?.ToString(), out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

        private void Stage(SitePublish p, string status, string? note = null)
        {
            p.Status = status; p.Note = note; p.UpdatedAt = DateTime.UtcNow; p.Tries = 0;
            if (status is "live" or "staged" or "failed" or "deploy_failed") p.FinishedAt = DateTime.UtcNow;
        }

        /// <summary>The content is now in the website's main branch: record what is live.</summary>
        private async Task ApplyAsync(SitePublish p, CancellationToken ct)
        {
            var today = AttendanceService.TodayIst;
            foreach (var it in ItemsOf(p))
            {
                if (!Guid.TryParse(it["id"]?.ToString(), out var id)) continue;
                var c = await _db.SiteContents.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (c == null) continue;
                var publish = it["action"]?.ToString() != "unpublish";
                c.Published = publish ? it["live"]?.ToString() : null;
                c.Status = publish ? "published" : "unpublished";
                c.Note = null; c.UpdatedAt = DateTime.UtcNow; c.StagedAt = null;
                if (publish) { c.FirstPublishedOn ??= today; c.PublishedAt = DateTime.UtcNow; c.PublishedByName = p.StartedByName; }
                _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = c.Version, Action = publish ? "published" : "unpublished", Data = c.Data, By = p.StartedBy, ByName = p.StartedByName, ReviewedByName = publish ? c.ReviewedByName : null });
            }
            foreach (var mid in MediaOf(p))
                if (await _db.SiteMedia.FirstOrDefaultAsync(m => m.Id == mid, ct) is { } m) m.OnSite = true;
            await SiteHooks.QueueAsync(_db, SiteConfig.Load(_app), p, ItemsOf(p).ToList(), ct);
        }

        /// <summary>The content is on the staging branch: nothing is live, the items stay ready to publish.</summary>
        private async Task ApplyStagedAsync(SitePublish p, CancellationToken ct)
        {
            foreach (var it in ItemsOf(p))
            {
                if (!Guid.TryParse(it["id"]?.ToString(), out var id)) continue;
                var c = await _db.SiteContents.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (c == null || c.Status != "publishing") continue;
                c.Status = it["was"]?.ToString() ?? "approved"; c.StagedAt = DateTime.UtcNow; c.Note = null;
                _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = c.Version, Action = "staged", Data = c.Data, By = p.StartedBy, ByName = p.StartedByName });
            }
        }

        private async Task FailAsync(SitePublish p, string why, CancellationToken ct, string? log = null)
        {
            foreach (var it in ItemsOf(p))
            {
                if (!Guid.TryParse(it["id"]?.ToString(), out var id)) continue;
                var c = await _db.SiteContents.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (c == null || c.Status != "publishing") continue;
                c.Status = it["was"]?.ToString() ?? "approved";
                c.Note = "Publishing didn't work: " + why;
                _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = c.Version, Action = "failed", Data = c.Data, Note = why, By = p.StartedBy, ByName = p.StartedByName });
            }
            if (log != null) p.Log = SiteRules.Tail(log, 8000);
            Stage(p, "failed", why);
            Tell(p, "Publishing didn't work", $"{p.Title}. {why} The live website is unchanged.");
        }

        private void Tell(SitePublish p, string title, string body) =>
            _notifier.Notify(new NotifyJob { To = new() { p.StartedBy }, Kind = "website", Title = title, Body = body.Length > 300 ? body[..300] : body, Link = "website", RefId = p.Id.ToString() });

        /// <summary>Moves one publish forward by one step. Safe to call again and again.</summary>
        public async Task StepAsync(SitePublish p, CancellationToken ct)
        {
            var cfg = SiteConfig.Load(_app);
            try
            {
                if (!cfg.Connected) await FailAsync(p, "The website isn't connected any more. Connect it again in Website → Setup.", ct);
                else if (p.Status == "queued") await OpenAsync(p, cfg, ct);
                else if (p.Status == "checking") await CheckAsync(p, cfg, ct);
                else if (p.Status == "merging") await MergeAsync(p, cfg, ct);
                else if (p.Status == "deploying") await DeployAsync(p, cfg, ct);
            }
            catch (GitHubException ex)
            {
                // A hiccup is tried again on the next round; after several, give up and say why.
                p.Tries++;
                if (p.Tries >= 6 || ex.Status is 400 or 401 or 403 or 404) await FailAsync(p, ex.Message, ct);
            }
            await _db.SaveChangesAsync(ct);
        }

        private async Task OpenAsync(SitePublish p, SiteConfig cfg, CancellationToken ct)
        {
            var baseBranch = p.Target == "staging" && !string.IsNullOrWhiteSpace(cfg.StagingBranch) ? cfg.StagingBranch! : cfg.Branch;
            var baseSha = (await _gh.GetAsync(cfg, $"/git/ref/heads/{baseBranch}", ct))?["object"]?["sha"]?.ToString()
                ?? throw new GitHubException(404, $"The branch \"{baseBranch}\" isn't in the repository.");
            var baseTree = (await _gh.GetAsync(cfg, $"/git/commits/{baseSha}", ct))?["tree"]?["sha"]?.ToString();

            var entries = new JsonArray();
            foreach (var f in (JsonNode.Parse(p.Files) as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                byte[] bytes;
                if (f["fileKey"]?.ToString() is { Length: > 0 } key)
                {
                    var opened = await _files.OpenAsync(key, ct);
                    if (opened == null) { await FailAsync(p, "A picture for this publish can't be found in storage. Upload it again.", ct); return; }
                    await using var s = opened.Value.Content; using var ms = new System.IO.MemoryStream();
                    await s.CopyToAsync(ms, ct); bytes = ms.ToArray();
                }
                else bytes = Encoding.UTF8.GetBytes(f["text"]?.ToString() ?? "");
                var blob = await _gh.SendAsync(cfg, HttpMethod.Post, "/git/blobs", new JsonObject { ["content"] = Convert.ToBase64String(bytes), ["encoding"] = "base64" }, ct);
                entries.Add(new JsonObject { ["path"] = f["path"]?.ToString(), ["mode"] = "100644", ["type"] = "blob", ["sha"] = blob?["sha"]?.ToString() });
            }
            var tree = (await _gh.SendAsync(cfg, HttpMethod.Post, "/git/trees", new JsonObject { ["base_tree"] = baseTree, ["tree"] = entries }, ct))?["sha"]?.ToString();
            if (tree == baseTree)
            {
                if (p.Target == "staging") { await ApplyStagedAsync(p, ct); Stage(p, "staged", "Staging already had exactly this content."); }
                else { await ApplyAsync(p, ct); Stage(p, "live", "The website already had exactly this content, so nothing needed to change."); }
                return;
            }
            var who = string.IsNullOrWhiteSpace(p.StartedByName) ? p.StartedBy : p.StartedByName;
            var commit = (await _gh.SendAsync(cfg, HttpMethod.Post, "/git/commits", new JsonObject
            {
                ["message"] = $"{p.Title}\n\nPublished from the CRM by {who}.", ["tree"] = tree, ["parents"] = new JsonArray(baseSha),
            }, ct))?["sha"]?.ToString();
            var branch = $"crm/publish-{p.StartedAt:yyyyMMdd-HHmmss}" + (p.Tries > 0 ? $"-{p.Tries}" : "");
            await _gh.SendAsync(cfg, HttpMethod.Post, "/git/refs", new JsonObject { ["ref"] = "refs/heads/" + branch, ["sha"] = commit }, ct);
            p.Branch = branch; p.HeadSha = commit;
            var lines = string.Join("\n", ItemsOf(p).Select(i => $"- {i["action"]}: {i["id"]}"));
            var pr = await _gh.SendAsync(cfg, HttpMethod.Post, "/pulls", new JsonObject
            {
                ["title"] = p.Title, ["head"] = branch, ["base"] = baseBranch,
                ["body"] = $"Published from the CRM (Website) by {who}.\n\nThe CRM merges this when the checks pass. If a check fails it is closed and the live site is unchanged.\n\n{lines}",
            }, ct);
            p.PrNumber = (int?)pr?["number"]; p.PrUrl = pr?["html_url"]?.ToString();
            Stage(p, "checking");
        }

        private record Runs(int Count, bool Running, string? BadName, string? BadId);

        private async Task<Runs> RunsAsync(SiteConfig cfg, string sha, CancellationToken ct)
        {
            var runs = ((await _gh.GetAsync(cfg, $"/commits/{sha}/check-runs?per_page=100", ct))?["check_runs"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            var bad = runs.FirstOrDefault(r => r["status"]?.ToString() == "completed" && r["conclusion"]?.ToString() is not ("success" or "neutral" or "skipped"));
            return new Runs(runs.Count, runs.Any(r => r["status"]?.ToString() != "completed"), bad?["name"]?.ToString(), bad?["id"]?.ToString());
        }

        private async Task CheckAsync(SitePublish p, SiteConfig cfg, CancellationToken ct)
        {
            var waited = DateTime.UtcNow - p.UpdatedAt;
            var runs = await RunsAsync(cfg, p.HeadSha!, ct);
            if (runs.BadName != null)
            {
                var log = runs.BadId == null ? "" : await _gh.JobLogAsync(cfg, runs.BadId, ct);
                try { await _gh.SendAsync(cfg, new HttpMethod("PATCH"), $"/pulls/{p.PrNumber}", new JsonObject { ["state"] = "closed" }, ct); } catch (GitHubException) { }
                await FailAsync(p, SiteRules.FailureReason(log) ?? $"The website's check \"{runs.BadName}\" failed. A developer can see why in Website → Developer.", ct, log);
                return;
            }
            if (runs.Running) { if (waited > TimeSpan.FromMinutes(ChecksMinutes)) await FailAsync(p, "The website's checks didn't finish in time. Try again.", ct); return; }
            if (runs.Count == 0 && waited < TimeSpan.FromMinutes(3)) return;   // checks take a moment to appear
            Stage(p, "merging");
        }

        private async Task MergeAsync(SitePublish p, SiteConfig cfg, CancellationToken ct)
        {
            var pr = await _gh.GetAsync(cfg, $"/pulls/{p.PrNumber}", ct);
            if (pr?["merged"]?.GetValue<bool>() != true)
            {
                if (pr?["state"]?.ToString() == "closed") { await FailAsync(p, "The pull request was closed on GitHub without merging.", ct); return; }
                try { await _gh.SendAsync(cfg, HttpMethod.Put, $"/pulls/{p.PrNumber}/merge", new JsonObject { ["merge_method"] = "squash", ["commit_title"] = $"{p.Title} (#{p.PrNumber})" }, ct); }
                catch (GitHubException ex) when (ex.Status is 405 or 409 or 422)
                {
                    // Usually a rule on the repository: a person must approve, or the branch is behind.
                    if (DateTime.UtcNow - p.UpdatedAt > TimeSpan.FromHours(MergeHours)) await FailAsync(p, "Nobody merged the pull request on GitHub within a day.", ct);
                    else p.Note = "The checks passed, but GitHub won't let the CRM merge yet (the repository may need a person's approval). Approve the pull request on GitHub and this carries on by itself.";
                    return;
                }
                pr = await _gh.GetAsync(cfg, $"/pulls/{p.PrNumber}", ct);
                if (pr?["merged"]?.GetValue<bool>() != true) return;
            }
            p.MergeSha = pr?["merge_commit_sha"]?.ToString();
            if (p.Target == "staging")
            {
                await ApplyStagedAsync(p, ct);
                Stage(p, "staged", "On the staging branch. Check it there, then publish to the live website.");
                Tell(p, "On staging", p.Title);
                return;
            }
            await ApplyAsync(p, ct);
            Stage(p, "deploying");
        }

        private async Task DeployAsync(SitePublish p, SiteConfig cfg, CancellationToken ct)
        {
            var waited = DateTime.UtcNow - p.UpdatedAt;
            var runs = string.IsNullOrEmpty(p.MergeSha) ? new Runs(0, false, null, null) : await RunsAsync(cfg, p.MergeSha, ct);
            if (runs.BadName != null)
            {
                var log = runs.BadId == null ? "" : await _gh.JobLogAsync(cfg, runs.BadId, ct);
                p.Log = SiteRules.Tail(log, 8000);
                Stage(p, "deploy_failed", $"The content was accepted, but putting the website live failed at \"{runs.BadName}\". The live site still shows the old content. A developer can run the deploy again on GitHub.");
                Tell(p, "The website didn't go live", $"{p.Title}. {p.Note}");
                return;
            }
            if (runs.Running && waited < TimeSpan.FromMinutes(ChecksMinutes)) return;
            if (runs.Count == 0 && waited < TimeSpan.FromMinutes(5)) return;
            Stage(p, "live", runs.Count == 0 ? "Accepted. The CRM couldn't see the website's deploy, so check the website in a few minutes."
                : runs.Running ? "Accepted. The deploy is taking long; check the website in a few minutes." : null);
            Tell(p, "Live on the website", p.Title + (p.Note == null ? "." : ". " + p.Note));
        }

        /// <summary>One kind's entries as the website has them, by key. Null when the website has no such file.</summary>
        private async Task<Dictionary<string, JsonObject>?> SiteEntriesAsync(SiteConfig cfg, SiteType t, string branch, CancellationToken ct, IHttpClientFactory? http = null)
        {
            var text = await _gh.FileAsync(cfg, cfg.FilePath(t.File), branch, ct);
            if (text == null) return null;
            JsonNode? node;
            try { node = JsonNode.Parse(text); } catch (JsonException) { throw new GitHubException(422, $"{cfg.FilePath(t.File)} on the website can't be read."); }
            var map = new Dictionary<string, JsonObject>();
            if (t.Shape == "single") { if (node is JsonObject o) map["site"] = o; return map; }
            if (t.Shape == "map")
            {
                foreach (var (k, v) in node as JsonObject ?? new JsonObject()) if (v is JsonObject o) map[k] = o;
                return map;
            }
            foreach (var e in (node as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                if (t.Key == "article" && e["status"]?.ToString() != "published") continue;
                var key = SiteRules.KeyOf(t.Key, SiteRules.Clean(t.Key, e));
                if (key.Length > 0) map[key] = e;
            }
            return map;
        }

        private SiteContent NewFromSite(SiteType t, string key, JsonObject live, int order, string by, string byName, string action, string note)
        {
            var data = t.Key is "article" or "faq" or "site" ? SiteRules.Clean(t.Key, live) : SiteTypes.FromSite(t, live, key);
            var c = new SiteContent
            {
                Type = t.Key, Key = key, Title = SiteRules.TitleOf(t.Key, data) is { Length: > 0 } title ? title : key, Data = data.ToJsonString(), Published = live.ToJsonString(),
                Status = "published", SortOrder = order, CreatedBy = by, CreatedByName = byName, UpdatedByName = byName,
                ReviewedByName = SiteRules.Text(live["reviewedBy"]) is { Length: > 0 } r ? r : null,
                FirstPublishedOn = t.Key == "article" ? Hoardings.Date(live["publishedAt"]?.ToString()) : null,
                PublishedAt = DateTime.UtcNow, PublishedByName = "Already on the website",
            };
            _db.SiteContents.Add(c);
            _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = 1, Action = action, Data = c.Data, Note = note, By = by, ByName = byName, ReviewedByName = c.ReviewedByName });
            return c;
        }

        /// <summary>
        /// Brings in what the website has now, so the CRM starts from the truth and a first publish loses nothing.
        /// Only adds records the CRM doesn't have; nothing already in the CRM is changed. Service pages are read from the
        /// text the website's build publishes at /_content/services.json, with any CRM changes already on GitHub laid over.
        /// </summary>
        public async Task<Dictionary<string, int>> ImportAsync(string by, string byName, CancellationToken ct, IHttpClientFactory? http = null)
        {
            var cfg = SiteConfig.Load(_app);
            var have = (await _db.SiteContents.Select(c => c.Type + ":" + c.Key).ToListAsync(ct)).ToHashSet();
            var counts = new Dictionary<string, int>();
            foreach (var t in SiteTypes.All)
            {
                Dictionary<string, JsonObject>? entries;
                if (t.Key == "service")
                {
                    entries = await ServiceTextAsync(cfg, ct, http);
                    if (entries == null) continue;
                    var overrides = await SiteEntriesAsync(cfg, t, cfg.Branch, ct) ?? new();
                    foreach (var (k, o) in overrides) if (entries.TryGetValue(k, out var e)) foreach (var (f, v) in o) e[f] = v?.DeepClone();
                }
                else entries = await SiteEntriesAsync(cfg, t, cfg.Branch, ct);
                if (entries == null)
                {
                    if (t.Key is "article" or "faq" or "site") throw new GitHubException(404, $"The website has no {cfg.FilePath(t.File)} on \"{cfg.Branch}\". The website's content files have to be merged first.");
                    continue;
                }
                var n = 0; var order = 0;
                foreach (var (key, live) in entries)
                {
                    order += 10;
                    if (have.Contains(t.Key + ":" + key)) continue;
                    have.Add(t.Key + ":" + key);
                    var c = NewFromSite(t, key, live, order, by, byName, "imported", "Brought in from the website");
                    if (t.Key == "service") { c.Published = SiteTypes.LiveCopy(t, SiteRules.Parse(c.Data)).ToJsonString(); }
                    n++;
                }
                counts[t.Key] = n;
            }
            await _db.SaveChangesAsync(ct);
            await _app.SetAsync(new Dictionary<string, string?> { [SiteConfig.Prefix + "importedAt"] = DateTime.UtcNow.ToString("o") }, SiteConfig.SecretKeys.ToList(), by, ct);
            return counts;
        }

        /// <summary>Every service page's current text, from the live website; null when the website doesn't publish it yet.</summary>
        private static async Task<Dictionary<string, JsonObject>?> ServiceTextAsync(SiteConfig cfg, CancellationToken ct, IHttpClientFactory? http)
        {
            if (http == null || string.IsNullOrWhiteSpace(cfg.SiteUrl)) return null;
            try
            {
                using var res = await http.CreateClient("linkcheck").GetAsync(cfg.SiteUrl + "/_content/services.json", ct);
                if (!res.IsSuccessStatusCode) return null;
                var map = new Dictionary<string, JsonObject>();
                foreach (var e in (JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    var id = SiteRules.Text(e["id"]);
                    if (!SiteRules.SlugOk(id)) continue;
                    // Text fields the website keeps only in its design are left out.
                    foreach (var k in e.Select(kv => kv.Key).ToList()) if (e[k] == null) e.Remove(k);
                    map[id] = e;
                }
                return map;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return null; }
        }

        /// <summary>
        /// Notices changes made directly on GitHub (not through the CRM) and records them, so the CRM always shows what is
        /// live. A draft open in the CRM is kept, with a note. Returns how many items changed.
        /// </summary>
        public async Task<int> SyncAsync(string? force, CancellationToken ct)
        {
            var cfg = SiteConfig.Load(_app);
            if (!cfg.Connected || cfg.ImportedAt == null) return 0;
            var sha = (await _gh.GetAsync(cfg, $"/git/ref/heads/{cfg.Branch}", ct, missingOk: true))?["object"]?["sha"]?.ToString();
            if (sha == null || (sha == cfg.SyncSha && force == null)) return 0;
            var changed = 0;
            var items = await _db.SiteContents.ToListAsync(ct);
            foreach (var t in SiteTypes.All)
            {
                var entries = await SiteEntriesAsync(cfg, t, cfg.Branch, ct);
                if (entries == null) continue;
                var mine = items.Where(c => c.Type == t.Key).ToList();
                foreach (var (key, live) in entries)
                {
                    var c = mine.FirstOrDefault(x => x.Key == key);
                    if (c == null)
                    {
                        if (t.Key == "service") continue;      // service pages come only from bring-in
                        NewFromSite(t, key, live, (mine.Count + 1) * 10, "github", "GitHub", "changed_on_github", "Added directly on GitHub");
                        changed++; continue;
                    }
                    var was = SiteRules.Parse(c.Published);
                    var now = (JsonObject)live.DeepClone();
                    if (t.Key == "service") { now = (JsonObject)was.DeepClone(); foreach (var (f, v) in live) now[f] = v?.DeepClone(); }
                    if (c.Published != null && JsonNode.DeepEquals(was, now)) continue;
                    c.Published = now.ToJsonString(); c.UpdatedAt = DateTime.UtcNow; c.Archived = false;
                    if (c.Status is "published" or "unpublished")
                    {
                        var data = t.Key is "article" or "faq" or "site" ? SiteRules.Clean(t.Key, now) : SiteTypes.FromSite(t, now, key);
                        // Keep what only the CRM holds (consent notes, links to CRM records).
                        foreach (var f in (SiteTypes.IsGeneric(t.Key) ? t.Fields.Where(f => f.CrmOnly) : Array.Empty<SiteField>()))
                            if (SiteRules.Parse(c.Data)[f.Name] is { } keep) data[f.Name] = keep.DeepClone();
                        c.Data = data.ToJsonString(); c.Version++; c.Status = "published"; c.Title = SiteRules.TitleOf(t.Key, data) is { Length: > 0 } title ? title : c.Title;
                    }
                    else c.Note = "Changed on GitHub while a draft was open here. The website shows the GitHub text; this draft is kept.";
                    _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = c.Version, Action = "changed_on_github", Data = c.Data, Note = "Changed directly on GitHub", By = "github", ByName = "GitHub" });
                    changed++;
                }
                if (t.Key is "service" or "site") continue;
                foreach (var c in mine.Where(x => x.Published != null && !entries.ContainsKey(x.Key) && x.Status != "publishing"))
                {
                    c.Published = null; c.UpdatedAt = DateTime.UtcNow;
                    if (c.Status == "published") c.Status = "unpublished";
                    _db.SiteContentVersions.Add(new SiteContentVersion { ContentId = c.Id, Version = c.Version, Action = "removed_on_github", Data = c.Data, Note = "Removed directly on GitHub", By = "github", ByName = "GitHub" });
                    changed++;
                }
            }
            await _db.SaveChangesAsync(ct);
            await _app.SetAsync(new Dictionary<string, string?> { [SiteConfig.Prefix + "syncSha"] = sha, [SiteConfig.Prefix + "syncedAt"] = DateTime.UtcNow.ToString("o") }, SiteConfig.SecretKeys.ToList(), "github", ct);
            return changed;
        }

        /// <summary>
        /// What runs by itself between publishes: scheduled publishing and taking down, camps leaving the day after,
        /// and noticing changes made on GitHub (every 10 minutes).
        /// </summary>
        public async Task HousekeepAsync(bool syncDue, CancellationToken ct)
        {
            var cfg = SiteConfig.Load(_app);
            if (!cfg.Connected || cfg.ImportedAt == null) return;
            if (await _db.SitePublishes.AnyAsync(p => Active.Contains(p.Status), ct)) return;
            var now = DateTime.UtcNow;
            var today = AttendanceService.TodayIst;
            var due = await _db.SiteContents.Where(c => !c.Archived && ((c.PublishAt != null && c.PublishAt <= now) || (c.UnpublishAt != null && c.UnpublishAt <= now && c.Published != null))).ToListAsync(ct);
            var camps = await _db.SiteContents.Where(c => c.Type == "camp" && c.Published != null && c.Status == "published").ToListAsync(ct);
            var asks = new List<Ask>(); string? who = null, whoName = null;
            foreach (var c in due)
            {
                var off = c.UnpublishAt != null && c.UnpublishAt <= now;
                if (off) { asks.Add(new Ask(c.Id, "unpublish")); c.UnpublishAt = null; }
                else if (c.Status == "approved") asks.Add(new Ask(c.Id, "publish"));
                else c.Note = "It was set to go live by itself, but it wasn't ready to publish at that time.";
                if (!off) c.PublishAt = null;
                who ??= c.ScheduledBy; whoName ??= c.ScheduledByName;
            }
            foreach (var c in camps)
                if (string.CompareOrdinal(SiteRules.Text(SiteRules.Parse(c.Published)["date"]), today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) < 0 && asks.All(a => a.Id != c.Id))
                    asks.Add(new Ask(c.Id, "unpublish"));
            if (asks.Count > 0)
            {
                var (problem, _) = await StartAsync(asks.Take(40).ToList(), who ?? "website", (whoName ?? "Website") + " (automatic)", ct);
                if (problem != null) foreach (var c in due) c.Note = "Didn't go by itself: " + problem;
                await _db.SaveChangesAsync(ct);
                return;
            }
            await _db.SaveChangesAsync(ct);
            if (syncDue)
            {
                await RemindReReviewAsync(cfg, ct);
                await SyncAsync(null, ct);
            }
        }

        /// <summary>Tells the reviewers, at most once a month per page, which medical pages are due to be reviewed again.</summary>
        private async Task RemindReReviewAsync(SiteConfig cfg, CancellationToken ct)
        {
            var today = AttendanceService.TodayIst;
            var monthAgo = DateTime.UtcNow.AddDays(-30);
            var due = (await _db.SiteContents.Where(c => c.Published != null && c.Status == "published" && !c.Archived).ToListAsync(ct))
                .Where(c => SiteRules.DueForReview(c, cfg, today) && (c.ReReviewAskedAt == null || c.ReReviewAskedAt < monthAgo)).ToList();
            if (due.Count == 0) return;
            foreach (var c in due) c.ReReviewAskedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            var names = string.Join(", ", due.Take(3).Select(c => c.Title)) + (due.Count > 3 ? $" and {due.Count - 3} more" : "");
            _notifier.Notify(new NotifyJob { ToOffice = true, Kind = "website", Title = $"Website: {due.Count} page{(due.Count == 1 ? "" : "s")} due for review again", Body = $"Last reviewed over {cfg.ReReviewMonths} months ago: {names}.", Link = "website", RefId = "rereview" });
        }

        public record Gap(string Where, string What, Guid? ItemId, string? File, int? Line);

        /// <summary>Everything still waiting for real information: placeholders and empty fields in the content, and [PLACEHOLDER: …] text in the code files set in Setup.</summary>
        public async Task<List<Gap>> GapsAsync(CancellationToken ct)
        {
            var gaps = new List<Gap>();
            var cfg = SiteConfig.Load(_app);
            foreach (var c in await _db.SiteContents.AsNoTracking().Where(c => !c.Archived).ToListAsync(ct))
            {
                var d = SiteRules.Parse(c.Published ?? c.Data);
                foreach (var (k, v) in d)
                {
                    var text = v?.ToJsonString() ?? "";
                    foreach (Match m in Regex.Matches(text, @"\[PLACEHOLDER:?\s*([^\]""]{0,120})\]"))
                        gaps.Add(new Gap($"{SiteTypes.Of(c.Type).Label}: {c.Title}", m.Groups[1].Value.Trim() is { Length: > 0 } w ? Cap(w) : k, c.Id, null, null));
                }
            }
            if (cfg.Connected)
            {
                foreach (var file in cfg.ScanFiles)
                {
                    string? text;
                    try { text = await _gh.FileAsync(cfg, file, cfg.Branch, ct); } catch (GitHubException) { continue; }
                    if (text == null) continue;
                    var lines = text.Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                        foreach (Match m in Regex.Matches(lines[i], @"\[PLACEHOLDER:?\s*([^\]]{0,120})\]"))
                            gaps.Add(new Gap("In the website's code", Cap(m.Groups[1].Value.Trim()), null, file, i + 1));
                }
            }
            return gaps.GroupBy(g => g.Where + g.What + g.File + g.Line).Select(g => g.First()).ToList();
            static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
        }
    }

    /// <summary>Moves each organisation's running publish forward, a step every 20 seconds.</summary>
    public class SitePublishWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SitePublishWorker> _logger;
        private readonly OrgDirectory _orgs;
        public SitePublishWorker(IServiceScopeFactory scopes, ILogger<SitePublishWorker> logger, OrgDirectory orgs) { _scopes = scopes; _logger = logger; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var lastSync = DateTime.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                var syncDue = DateTime.UtcNow - lastSync > TimeSpan.FromMinutes(10);
                if (syncDue) lastSync = DateTime.UtcNow;
                try
                {
                    await _orgs.ForEachAsync(async _ =>
                    {
                        using var scope = _scopes.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
                        var job = await db.SitePublishes.Where(p => SitePublisher.Active.Contains(p.Status)).OrderBy(p => p.StartedAt).FirstOrDefaultAsync(stoppingToken);
                        var publisher = scope.ServiceProvider.GetRequiredService<SitePublisher>();
                        // Webhooks about earlier publishes go out first, a few at a time.
                        try { await SiteHooks.SendDueAsync(db, SiteConfig.Load(scope.ServiceProvider.GetRequiredService<IAppSettings>()), scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("linkcheck"), stoppingToken); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Website webhooks failed this round."); }
                        if (job != null) await publisher.StepAsync(job, stoppingToken);
                        else
                        {
                            try { await publisher.HousekeepAsync(syncDue, stoppingToken); }
                            catch (GitHubException ex) { _logger.LogWarning("Website housekeeping: {Message}", ex.Message); }
                        }
                    });
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex) { _logger.LogError(ex, "The website publish worker failed this round."); }
                await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            }
        }
    }
}
