using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class GameQuestionDto
    {
        public string? Q { get; set; }
        public List<string>? Options { get; set; }
        public int Answer { get; set; }
        public string? Explain { get; set; }
        public string? Scene { get; set; }
        /// <summary>A short resolution line for the New Year game's end card (optional).</summary>
        public string? Tip { get; set; }
    }

    public class GameDto
    {
        public string? Slug { get; set; }
        public string? Title { get; set; }
        public string? Template { get; set; }
        public string? Specialty { get; set; }
        public string? Language { get; set; }
        public string? DoctorName { get; set; }
        public string? DoctorLines { get; set; }
        public string? WhatsApp { get; set; }
        public string? WhatsAppText { get; set; }
        public bool AskVillage { get; set; } = true;
        public List<GameQuestionDto>? Questions { get; set; }
    }

    public class GamePlaceDto { public string? Name { get; set; } }
    public class GameReviewDto { public string? Note { get; set; } }

    /// <summary>Rules for QR health games that need no database, so they can be tested.</summary>
    public static class GameRules
    {
        public static readonly string[] Templates = { "penalty", "newyear" };
        public static readonly string[] Scenes = { "water", "colour", "beer", "salt", "prostate", "hold", "blood", "kidney", "doctor" };
        /// <summary>Words a medical council would object to in health promotion.</summary>
        private static readonly string[] Flagged = { "best", "guarantee", "guaranteed", "100%", "cure", "permanent", "free", "fees", "fee", "₹", "सबसे अच्छा", "गारंटी", "पक्का इलाज", "मुफ़्त", "मुफ्त", "फीस" };

        public static string Slug(string? s)
        {
            var x = Regex.Replace((s ?? "").Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            return x.Length > 40 ? x[..40].Trim('-') : x;
        }

        public static string Digits(string? s) => new string((s ?? "").Where(char.IsDigit).ToArray());

        /// <summary>A WhatsApp number with India's code if it was typed as 10 digits.</summary>
        public static string WhatsApp(string? s) { var d = Digits(s); return d.Length == 10 ? "91" + d : d; }

        public static List<GameQuestionDto> Clean(IEnumerable<GameQuestionDto>? qs) => (qs ?? Array.Empty<GameQuestionDto>()).Select(q =>
        {
            // Blank answers are dropped; the right answer keeps pointing at the same text.
            var all = (q.Options ?? new List<string>()).Select(o => (o ?? "").Trim()).ToList();
            var kept = all.Select((o, i) => (o, i)).Where(x => x.o.Length > 0).Take(4).ToList();
            var answer = kept.FindIndex(x => x.i == q.Answer);
            return new GameQuestionDto
            {
                Q = (q.Q ?? "").Trim(),
                Options = kept.Select(x => x.o).ToList(),
                Answer = answer,
                Explain = (q.Explain ?? "").Trim(),
                Scene = Scenes.Contains(q.Scene) ? q.Scene : "doctor",
                Tip = string.IsNullOrWhiteSpace(q.Tip) ? null : q.Tip.Trim(),
            };
        }).Where(q => q.Q!.Length > 0).Take(15).ToList();

        /// <summary>What must be fixed before a game can go for the doctor's check. Empty = ready.</summary>
        public static List<string> Problems(Game g, List<GameQuestionDto> qs)
        {
            var p = new List<string>();
            if (g.Title.Length == 0) p.Add("Give the game a name.");
            if (g.Slug.Length < 2) p.Add("Give the game a link (letters, digits and dashes).");
            if (qs.Count < 3) p.Add("Add at least 3 questions.");
            for (var i = 0; i < qs.Count; i++)
            {
                var q = qs[i];
                if (q.Options!.Count < 2) p.Add($"Question {i + 1} needs at least 2 answers.");
                else if (q.Answer < 0 || q.Answer >= q.Options.Count) p.Add($"Question {i + 1}: mark which answer is right.");
                if (string.IsNullOrWhiteSpace(q.Explain)) p.Add($"Question {i + 1} needs an explanation.");
            }
            if (g.WhatsApp.Length is < 11 or > 15) p.Add("Add the WhatsApp number for appointments.");
            return p;
        }

        /// <summary>Words to look at again before sending (not a block): claims and prices.</summary>
        public static List<string> Words(Game g, List<GameQuestionDto> qs)
        {
            var text = string.Join(" ", new[] { g.Title, g.DoctorLines, g.WhatsAppText }.Concat(qs.SelectMany(q => new[] { q.Q ?? "", q.Explain ?? "", q.Tip ?? "" }.Concat(q.Options ?? new List<string>()))));
            return Flagged.Where(w => Regex.IsMatch(text, w.All(char.IsAsciiLetter) ? $@"\b{Regex.Escape(w)}\b" : Regex.Escape(w), RegexOptions.IgnoreCase)).Distinct().ToList();
        }

        /// <summary>The copy players see, made when the doctor approves it.</summary>
        private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static string PublishedJson(Game g, List<GameQuestionDto> qs) => JsonSerializer.Serialize(new
        {
            slug = g.Slug, title = g.Title, template = g.Template, language = g.Language,
            doctorName = g.DoctorName, doctorLines = g.DoctorLines, whatsApp = g.WhatsApp, whatsAppText = g.WhatsAppText, askVillage = g.AskVillage,
            questions = qs.Select(q => new { q = q.Q, options = q.Options, answer = q.Answer, explain = q.Explain, scene = q.Scene, tip = q.Tip }),
        }, Plain);

        /// <summary>The note a WhatsApp chat from this game starts with, so the Leads inbox can tell where it came from.</summary>
        public static string LeadTag(string slug) => $"(Game: {slug})";

        public static int[] Answers(string? json)
        {
            try { return JsonSerializer.Deserialize<int[]>(json ?? "[]") ?? Array.Empty<int>(); } catch (JsonException) { return Array.Empty<int>(); }
        }

        public static string Village(string? s)
        {
            var v = Regex.Replace((s ?? "").Trim(), @"\s+", " ");
            v = new string(v.Where(c => char.IsLetter(c) || c == ' ' || c == '-' || c == '.' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark).ToArray()).Trim();
            if (v.Length == 0) return "";
            v = v.Length > 60 ? v[..60] : v;
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(v.ToLowerInvariant());
        }
    }

    /// <summary>The first game, already used on posters before the Games page existed.</summary>
    public static class StarterGames
    {
        public const string NayaSaalQuestions = """[{"q": "सर्दी में प्यास कम लगती है। तो क्या पानी भी कम पीना ठीक है?", "options": ["नहीं, सर्दी में भी भरपूर पानी पिएँ", "हाँ, सर्दी में पानी की ज़रूरत नहीं"], "answer": 0, "scene": "water", "explain": "सर्दी में भी शरीर को पानी चाहिए। कम पानी से पेशाब गाढ़ा होता है और पथरी का खतरा बढ़ता है। इतना पानी पिएँ कि पेशाब हल्का पीला रहे। किडनी या दिल की बीमारी हो तो डॉक्टर से पूछें।", "tip": "सर्दी में भी भरपूर पानी पिएँगे"}, {"q": "शादी-पार्टी के पकौड़े, अचार और नमकीन। ज़्यादा नमक से क्या हो सकता है?", "options": ["पथरी और BP का खतरा बढ़ता है", "कुछ नहीं होता", "पथरी घुल जाती है"], "answer": 0, "scene": "salt", "explain": "ज़्यादा नमक से पेशाब में कैल्शियम बढ़ता है और पथरी बन सकती है, BP भी बढ़ सकता है। अचार, पापड़ और पैकेट वाला नमकीन कम खाएँ।", "tip": "नमक, अचार और पापड़ कम खाएँगे"}, {"q": "पेशाब का कौन-सा रंग बताता है कि पानी ठीक पी रहे हैं?", "options": ["हल्का पीला", "गहरा पीला", "भूरा या लाल"], "answer": 0, "scene": "colour", "explain": "हल्का पीला रंग सही है। गहरा पीला मतलब और पानी चाहिए। भूरा या लाल रंग दिखे तो डॉक्टर को दिखाएँ।", "tip": "पेशाब के रंग से पानी का ध्यान रखेंगे"}, {"q": "मेले, सफ़र या लंबे कार्यक्रम में देर तक पेशाब रोककर रखना…", "options": ["ठीक नहीं, संक्रमण हो सकता है", "अच्छी आदत है"], "answer": 0, "scene": "hold", "explain": "देर तक रोकने से पेशाब की थैली में कीटाणु बढ़ सकते हैं और जलन व संक्रमण हो सकता है। ज़रूरत हो तब जाएँ।", "tip": "पेशाब देर तक नहीं रोकेंगे"}, {"q": "50 साल के बाद रात में 2–3 बार पेशाब के लिए उठना पड़े, तो?", "options": ["जाँच करवाएँ, इसका इलाज होता है", "बुढ़ापे में ऐसा ही होता है, कुछ न करें"], "answer": 0, "scene": "prostate", "explain": "उम्र के साथ प्रोस्टेट बढ़ सकता है और पेशाब की नली को दबाता है। इससे धार कमज़ोर होती है और बार-बार जाना पड़ता है। जाँच से इसका पता चलता है और इलाज होता है।", "tip": "घर के बुज़ुर्गों की पेशाब की तकलीफ़ पर ध्यान देंगे"}, {"q": "दर्द की गोलियाँ (पेनकिलर) रोज़ अपने आप लेते रहना किडनी के लिए…", "options": ["नुकसानदेह हो सकता है, डॉक्टर से पूछें", "बिल्कुल सुरक्षित है"], "answer": 0, "scene": "kidney", "explain": "बिना सलाह के लंबे समय तक दर्द की गोलियाँ लेने से किडनी पर बुरा असर पड़ सकता है। कोई भी दवा रोज़ लेनी हो तो डॉक्टर से पूछें।", "tip": "दर्द की गोली डॉक्टर से पूछकर ही लेंगे"}]""";

        public const string SehatQuestions = """[{"q": "किडनी के लिए दिन में कितना पानी पीना अच्छा है?", "options": ["इतना कि पेशाब हल्का पीला रहे", "सिर्फ़ 2–3 गिलास", "प्यास लगे तब भी कम"], "answer": 0, "explain": "आम तौर पर 8–10 गिलास पानी, गर्मी और मेहनत में और ज़्यादा। पानी ज़्यादा पिएँगे तो पेशाब हल्का होगा और पथरी बनने का खतरा घटेगा। किडनी या दिल की बीमारी हो तो डॉक्टर से पूछें।", "scene": "water"}, {"q": "पेशाब का रंग गहरा पीला है। इसका क्या मतलब है?", "options": ["पानी कम पी रहे हैं", "सब ठीक है", "इससे कोई फ़र्क नहीं"], "answer": 0, "explain": "गहरा पीला रंग बताता है कि शरीर को और पानी चाहिए। हल्का पीला रंग सही है।", "scene": "colour"}, {"q": "क्या बीयर पीने से पथरी निकल जाती है?", "options": ["हाँ", "नहीं, यह गलत बात है"], "answer": 1, "explain": "यह गलत धारणा है। शराब से शरीर का पानी घटता है। पथरी का सही इलाज जाँच के बाद डॉक्टर तय करते हैं।", "scene": "beer"}, {"q": "खाने में ज़्यादा नमक लेने से पथरी का खतरा…", "options": ["बढ़ता है", "घटता है", "कोई असर नहीं"], "answer": 0, "explain": "ज़्यादा नमक से पेशाब में कैल्शियम बढ़ता है और पथरी बन सकती है। अचार, पापड़ और पैकेट वाले नमकीन कम खाएँ।", "scene": "salt"}, {"q": "50 साल के बाद पुरुषों को रात में बार-बार पेशाब आए, तो?", "options": ["प्रोस्टेट बढ़ा हो सकता है, जाँच करवाएँ", "यह सिर्फ़ बुढ़ापा है", "कुछ करने की ज़रूरत नहीं"], "answer": 0, "explain": "उम्र के साथ प्रोस्टेट बढ़ जाता है और पेशाब की नली को दबाता है। इससे धार कमज़ोर होती है और बार-बार जाना पड़ता है। इसका इलाज होता है।", "scene": "prostate"}, {"q": "पेशाब को देर तक रोककर रखना…", "options": ["अच्छी आदत है", "ठीक नहीं, संक्रमण हो सकता है"], "answer": 1, "explain": "देर तक रोकने से पेशाब की थैली में कीटाणु बढ़ सकते हैं और जलन व संक्रमण हो सकता है। ज़रूरत हो तब जाएँ।", "scene": "hold"}, {"q": "पेशाब में खून दिखे पर दर्द न हो, तो क्या करें?", "options": ["जल्दी डॉक्टर को दिखाएँ", "दर्द नहीं तो चिंता नहीं", "कुछ दिन देखते हैं"], "answer": 0, "explain": "बिना दर्द के खून आना भी किसी बीमारी का संकेत हो सकता है। देर न करें, जल्दी जाँच करवाएँ।", "scene": "blood"}]""";
    }

    /// <summary>
    /// The CRM's Games page: make QR health games, send them for the doctor's check, make a QR code for each place
    /// and see who played. Players stay anonymous; a player becomes a lead only by messaging on WhatsApp.
    /// </summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Camps)]
    [Route("api/v1/games")]
    public class GamesController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IPermissionService _perms;
        public GamesController(IMarketingDbContext db, IPermissionService perms) { _db = db; _perms = perms; }

        private string Me => User.AgentIdOf();
        private async Task<string> MyNameAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
        private IActionResult No(string message) => BadRequest(new { message });
        private async Task<bool> CanReviewAsync() => User.IsAdmin() || await _perms.GetLevelAsync(User, Pages.WebsiteReview) >= Pages.Edit;

        private static List<GameQuestionDto> Qs(Game g) =>
            JsonSerializer.Deserialize<List<GameQuestionDto>>(g.Questions, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<GameQuestionDto>();

        private static object Detail(Game g, List<GamePlace> places, bool canReview) => new
        {
            id = g.Id, slug = g.Slug, title = g.Title, template = g.Template, specialty = g.Specialty, language = g.Language,
            doctorName = g.DoctorName, doctorLines = g.DoctorLines, whatsApp = g.WhatsApp, whatsAppText = g.WhatsAppText, askVillage = g.AskVillage,
            questions = Qs(g), status = g.Status, hasLiveCopy = g.Published != null, reviewedByName = g.ReviewedByName, reviewedAt = g.ReviewedAt, reviewNote = g.ReviewNote,
            updatedAt = g.UpdatedAt, updatedByName = g.UpdatedByName, canReview,
            places = places.Select(p => new { id = p.Id, code = p.Code, name = p.Name }),
            problems = GameRules.Problems(g, Qs(g)), words = GameRules.Words(g, Qs(g)),
            scenes = GameRules.Scenes,
        };

        /// <summary>Every game with its last 30 days.</summary>
        [HttpGet]
        public async Task<IActionResult> List(CancellationToken ct)
        {
            var games = await _db.Games.AsNoTracking().OrderBy(g => g.Status == "live" ? 0 : g.Status == "review" ? 1 : 2).ThenByDescending(g => g.UpdatedAt).ToListAsync(ct);
            var from = AttendanceService.TodayIst.AddDays(-29);
            var plays = await _db.GamePlays.AsNoTracking().Where(p => p.Day >= from)
                .GroupBy(p => p.GameId)
                .Select(g => new { id = g.Key, opened = g.Count(), played = g.Count(p => p.Answered > 0), finished = g.Count(p => p.Finished), whatsapp = g.Count(p => p.WhatsApp) })
                .ToListAsync(ct);
            return Ok(new
            {
                items = games.Select(g =>
                {
                    var s = plays.FirstOrDefault(p => p.id == g.Id);
                    return new { id = g.Id, slug = g.Slug, title = g.Title, template = g.Template, specialty = g.Specialty, language = g.Language, status = g.Status,
                        questions = Qs(g).Count, reviewedByName = g.ReviewedByName, updatedAt = g.UpdatedAt,
                        opened = s?.opened ?? 0, played = s?.played ?? 0, finished = s?.finished ?? 0, whatsapp = s?.whatsapp ?? 0 };
                }),
                canReview = await CanReviewAsync(),
                hasSehat = games.Any(g => g.Slug == "sehat"), hasNayaSaal = games.Any(g => g.Slug == "naya-saal"),
            });
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            var places = await _db.GamePlaces.AsNoTracking().Where(p => p.GameId == id).OrderBy(p => p.CreatedAt).ToListAsync(ct);
            return Ok(Detail(g, places, await CanReviewAsync()));
        }

        private async Task<string?> ApplyAsync(Game g, GameDto d, CancellationToken ct)
        {
            var slug = GameRules.Slug(d.Slug ?? d.Title);
            if (slug.Length < 2) return "Give the game a link in English letters, for example kidney-quiz.";
            if (slug != g.Slug && await _db.Games.AnyAsync(x => x.Slug == slug && x.Id != g.Id, ct)) return "Another game already uses that link. Pick a different one.";
            if (g.Published != null && slug != g.Slug) return "The link can't change once the game has been live: printed QR codes use it.";
            g.Slug = slug;
            g.Title = (d.Title ?? "").Trim();
            g.Template = GameRules.Templates.Contains(d.Template) ? d.Template! : "penalty";
            g.Specialty = string.IsNullOrWhiteSpace(d.Specialty) ? "Urology" : d.Specialty.Trim();
            g.Language = string.IsNullOrWhiteSpace(d.Language) ? "hi" : d.Language.Trim();
            g.DoctorName = (d.DoctorName ?? "").Trim();
            g.DoctorLines = (d.DoctorLines ?? "").Trim();
            g.WhatsApp = GameRules.WhatsApp(d.WhatsApp);
            g.WhatsAppText = (d.WhatsAppText ?? "").Trim();
            g.AskVillage = d.AskVillage;
            g.Questions = JsonSerializer.Serialize(GameRules.Clean(d.Questions), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            g.UpdatedAt = DateTime.UtcNow;
            g.UpdatedByName = await MyNameAsync(ct);
            return null;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] GameDto d, CancellationToken ct)
        {
            var g = new Game { CreatedByName = await MyNameAsync(ct) };
            if (await ApplyAsync(g, d, ct) is { } err) return No(err);
            _db.Games.Add(g);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = g.Id });
        }

        /// <summary>Save the draft. A live game keeps playing its approved copy until the doctor checks the changes.</summary>
        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] GameDto d, CancellationToken ct)
        {
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            if (await ApplyAsync(g, d, ct) is { } err) return No(err);
            if (g.Status == "review") { g.Status = g.Published != null ? "live" : "draft"; g.ReviewNote = "Changed after it was sent, so it needs sending again."; }
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpPost("{id:guid}/submit")]
        public async Task<IActionResult> Submit(Guid id, CancellationToken ct)
        {
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            var problems = GameRules.Problems(g, Qs(g));
            if (problems.Count > 0) return No(problems[0]);
            g.Status = "review"; g.ReviewNote = null; g.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>The doctor (anyone who can review website articles) approves: players see this version from now on.</summary>
        [HttpPost("{id:guid}/approve")]
        public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
        {
            if (!await CanReviewAsync()) return StatusCode(403, new { message = "Only someone who checks medical content (Manage website → review) can approve a game." });
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            var qs = Qs(g);
            var problems = GameRules.Problems(g, qs);
            if (problems.Count > 0) return No(problems[0]);
            g.Published = GameRules.PublishedJson(g, qs);
            g.Status = "live"; g.ReviewedByName = await MyNameAsync(ct); g.ReviewedAt = DateTime.UtcNow; g.ReviewNote = null; g.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpPost("{id:guid}/send-back")]
        public async Task<IActionResult> SendBack(Guid id, [FromBody] GameReviewDto d, CancellationToken ct)
        {
            if (!await CanReviewAsync()) return StatusCode(403, new { message = "Only someone who checks medical content can send a game back." });
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            g.Status = g.Published != null ? "live" : "draft";
            g.ReviewNote = string.IsNullOrWhiteSpace(d.Note) ? "Sent back by the doctor." : d.Note.Trim();
            g.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpPost("{id:guid}/pause")]
        public async Task<IActionResult> Pause(Guid id, CancellationToken ct)
        {
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            if (g.Status != "live") return No("Only a live game can be paused.");
            g.Status = "paused"; g.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpPost("{id:guid}/resume")]
        public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
        {
            var g = await _db.Games.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            if (g.Status != "paused" || g.Published == null) return No("Only a paused game that was approved can go live again.");
            g.Status = "live"; g.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>A new place for the game's QR code, so its scans are counted apart.</summary>
        [HttpPost("{id:guid}/places")]
        public async Task<IActionResult> AddPlace(Guid id, [FromBody] GamePlaceDto d, CancellationToken ct)
        {
            if (!await _db.Games.AnyAsync(x => x.Id == id, ct)) return NotFound();
            var name = (d.Name ?? "").Trim();
            if (name.Length == 0) return No("Name the place, for example Kadwa East match banner.");
            var code = GameRules.Slug(name);
            if (code.Length == 0) code = "place";
            if (code.Length > 24) code = code[..24].Trim('-');
            var taken = await _db.GamePlaces.Where(p => p.GameId == id).Select(p => p.Code).ToListAsync(ct);
            var c = code; var n = 2; while (taken.Contains(c)) c = $"{code}-{n++}";
            var p = new GamePlace { GameId = id, Code = c, Name = name.Length > 80 ? name[..80] : name };
            _db.GamePlaces.Add(p);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = p.Id, code = p.Code, name = p.Name });
        }

        /// <summary>
        /// Ready-made games. "sehat" (the penalty quiz already on the football posters) is added live, as it was in use
        /// before this page; "naya-saal" (the New Year health check) is added for the doctor's check.
        /// </summary>
        [HttpPost("starter")]
        public async Task<IActionResult> Starter([FromQuery] string? key, CancellationToken ct)
        {
            key = string.IsNullOrWhiteSpace(key) ? "sehat" : key.Trim().ToLowerInvariant();
            if (key is not ("sehat" or "naya-saal")) return No("Unknown ready-made game.");
            if (await _db.Games.AnyAsync(x => x.Slug == key, ct)) return No("That game is already here.");
            var name = await MyNameAsync(ct);
            var g = new Game
            {
                Slug = key, Specialty = "Urology", Language = "hi", AskVillage = true,
                CreatedByName = name, UpdatedByName = name,
            };
            if (OrgText.IsFirst)
            {
                g.DoctorName = "Dr Md Taquedis Noori";
                g.DoctorLines = "MCh (Urology), IPGMER & SSKM, Kolkata · मूत्र रोग विशेषज्ञ\nGlisan Akbari SuperSpeciality Hospital, लाइन बाज़ार, पूर्णिया";
                g.WhatsApp = "919234606330";
                g.WhatsAppText = "नमस्ते, मुझे डॉ. नूरी से अपॉइंटमेंट चाहिए";
            }
            else
            {
                var names = PracticeProfile.Current;
                g.DoctorName = names.Doctor;
                g.DoctorLines = string.Join("\n", new[] { names.DoctorTitle, names.HospitalInTown }.Where(x => !string.IsNullOrWhiteSpace(x)));
                g.WhatsAppText = "नमस्ते, मुझे अपॉइंटमेंट चाहिए";
            }
            if (key == "sehat")
            {
                g.Title = "सेहत का पेनल्टी शूटआउट"; g.Template = "penalty"; g.Questions = StarterGames.SehatQuestions;
                g.DoctorLines += "\nहर शुक्रवार दोपहर 2–6 बजे, सरकार मेडिकल, किशनगंज";
            }
            else { g.Title = "नए साल का सेहत चेकअप"; g.Template = "newyear"; g.Questions = StarterGames.NayaSaalQuestions; }
            var qs = Qs(g);
            g.Questions = JsonSerializer.Serialize(qs, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            if (key == "sehat")
            {
                g.Published = GameRules.PublishedJson(g, qs);
                g.Status = "live"; g.ReviewedByName = "already live on posters before this page"; g.ReviewedAt = DateTime.UtcNow;
            }
            else g.Status = "review";
            _db.Games.Add(g);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = g.Id });
        }

        /// <summary>Who played, how far they got, what they knew, where they scanned, and who asked for an appointment.</summary>
        [HttpGet("{id:guid}/results")]
        public async Task<IActionResult> Results(Guid id, [FromQuery] int days = 30, CancellationToken ct = default)
        {
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            days = Math.Clamp(days, 1, 365);
            var today = AttendanceService.TodayIst;
            var from = today.AddDays(-(days - 1));
            var plays = await _db.GamePlays.AsNoTracking().Where(p => p.GameId == id && p.Day >= from).ToListAsync(ct);
            var places = await _db.GamePlaces.AsNoTracking().Where(p => p.GameId == id).ToListAsync(ct);
            var live = g.Published != null ? JsonNode.Parse(g.Published)?["questions"]?.AsArray() : null;
            var qText = live?.Select(q => q?["q"]?.ToString() ?? "").ToList() ?? Qs(g).Select(q => q.Q ?? "").ToList();
            var qAns = live?.Select(q => (int?)q?["answer"] ?? -1).ToList() ?? Qs(g).Select(q => q.Answer).ToList();

            var answered = new int[qText.Count]; var right = new int[qText.Count];
            foreach (var p in plays)
            {
                var a = GameRules.Answers(p.Answers);
                for (var i = 0; i < Math.Min(a.Length, qText.Count); i++)
                {
                    if (a[i] < 0) continue;
                    answered[i]++;
                    if (a[i] == qAns[i]) right[i]++;
                }
            }
            var since = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-5.5);
            var tag = GameRules.LeadTag(g.Slug);
            var leads = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= since && l.Note != null && (l.Note.Contains(tag) || (g.Slug == "sehat" && l.Note.Contains("Quiz - Football Rizwanpur")))).Select(l => l.Status).ToListAsync(ct);
            var finished = plays.Where(p => p.Finished).ToList();
            string PlaceName(string? code) => code == null ? "Shared link" : places.FirstOrDefault(x => x.Code == code)?.Name ?? code;

            return Ok(new
            {
                from = from.ToString("yyyy-MM-dd"), to = today.ToString("yyyy-MM-dd"),
                opened = plays.Count, played = plays.Count(p => p.Answered > 0), finished = finished.Count, whatsapp = plays.Count(p => p.WhatsApp), shared = plays.Count(p => p.Shared),
                averageScore = finished.Count > 0 ? Math.Round(finished.Average(p => (double)p.Score), 1) : (double?)null,
                questionCount = qText.Count,
                leads = leads.Count, arrived = leads.Count(s => s is "arrived" or "admitted"),
                byDay = Enumerable.Range(0, days).Select(i => from.AddDays(i)).Select(day => new
                {
                    day = day.ToString("yyyy-MM-dd"),
                    opened = plays.Count(p => p.Day == day), played = plays.Count(p => p.Day == day && p.Answered > 0), finished = plays.Count(p => p.Day == day && p.Finished),
                }),
                questions = qText.Select((q, i) => new { q, answered = answered[i], right = right[i] }),
                byPlace = plays.GroupBy(p => p.Place).Select(x => new { code = x.Key, name = PlaceName(x.Key), opened = x.Count(), played = x.Count(p => p.Answered > 0), whatsapp = x.Count(p => p.WhatsApp) })
                    .OrderByDescending(x => x.opened),
                villages = plays.Where(p => !string.IsNullOrEmpty(p.Village)).GroupBy(p => p.Village!).Select(x => new { village = x.Key, players = x.Count() }).OrderByDescending(x => x.players).Take(15),
                recent = plays.Where(p => p.Answered > 0).OrderByDescending(p => p.LastAt).Take(50).Select(p =>
                {
                    var a = GameRules.Answers(p.Answers);
                    var wrong = Enumerable.Range(0, Math.Min(a.Length, qText.Count)).Where(i => a[i] >= 0 && a[i] != qAns[i]).Select(i => i + 1).ToList();
                    return new { id = p.Id, at = p.LastAt, place = PlaceName(p.Place), village = p.Village, score = p.Score, answered = p.Answered, total = p.QuestionCount, finished = p.Finished, whatsapp = p.WhatsApp, wrong };
                }),
            });
        }

        /// <summary>Every play in the period as a spreadsheet. No names or numbers are kept, so none are in it.</summary>
        [HttpGet("{id:guid}/plays.csv")]
        public async Task<IActionResult> Csv(Guid id, [FromQuery] int days = 30, CancellationToken ct = default)
        {
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (g == null) return NotFound();
            var from = AttendanceService.TodayIst.AddDays(-(Math.Clamp(days, 1, 365) - 1));
            var plays = await _db.GamePlays.AsNoTracking().Where(p => p.GameId == id && p.Day >= from).OrderBy(p => p.StartedAt).ToListAsync(ct);
            var places = await _db.GamePlaces.AsNoTracking().Where(p => p.GameId == id).ToListAsync(ct);
            static string Cell(string? s) => s == null ? "" : s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
            var sb = new StringBuilder("day,started_utc,place,village,answered,questions,score,finished,tapped_whatsapp,tapped_share,answers\n");
            foreach (var p in plays)
                sb.Append(string.Join(",", p.Day.ToString("yyyy-MM-dd"), p.StartedAt.ToString("yyyy-MM-dd HH:mm"), Cell(places.FirstOrDefault(x => x.Code == p.Place)?.Name ?? p.Place ?? "Shared link"),
                    Cell(p.Village), p.Answered, p.QuestionCount, p.Score, p.Finished ? "yes" : "no", p.WhatsApp ? "yes" : "no", p.Shared ? "yes" : "no", Cell(p.Answers))).Append('\n');
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"{g.Slug}-plays.csv");
        }
    }

    /// <summary>
    /// For the public game page (no sign-in): read a live game and record one play. Nothing personal is taken: only the
    /// answers, the score, the place on the QR code and, if the player chose to give it, their village.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("api/v1/public/games")]
    public class PublicGamesController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        public PublicGamesController(IMarketingDbContext db) { _db = db; }

        private async Task<JsonObject?> BodyAsync(CancellationToken ct)
        {
            using var r = new System.IO.StreamReader(Request.Body, Encoding.UTF8);
            var body = await r.ReadToEndAsync(ct);
            if (body.Length > 2000) return null;
            try { return JsonNode.Parse(body.Length == 0 ? "{}" : body) as JsonObject; } catch (JsonException) { return null; }
        }

        [HttpGet("{slug}")]
        [EnableRateLimiting("game")]
        public async Task<IActionResult> Get(string slug, CancellationToken ct)
        {
            Response.Headers["Access-Control-Allow-Origin"] = "*";
            Response.Headers["Cache-Control"] = "public, max-age=60";
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == slug, ct);
            if (g == null || g.Published == null) return NotFound(new { message = "This game isn't here." });
            if (g.Status == "paused") return NotFound(new { message = "This game is paused for now." });
            return Content(g.Published, "application/json");
        }

        /// <summary>Someone opened the game: returns the play's id, used for each answer.</summary>
        [HttpPost("{slug}/plays")]
        [EnableRateLimiting("game")]
        public async Task<IActionResult> Start(string slug, CancellationToken ct)
        {
            Response.Headers["Access-Control-Allow-Origin"] = "*";
            var o = await BodyAsync(ct);
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == slug && x.Published != null && x.Status == "live", ct);
            if (g == null) return NotFound();
            var place = GameRules.Slug(o?["place"]?.ToString());
            if (place.Length == 0 || !await _db.GamePlaces.AnyAsync(p => p.GameId == g.Id && p.Code == place, ct)) place = "";
            var count = JsonNode.Parse(g.Published!)?["questions"]?.AsArray().Count ?? 0;
            var p = new GamePlay { GameId = g.Id, Place = place.Length > 0 ? place : null, Day = AttendanceService.TodayIst, QuestionCount = count };
            _db.GamePlays.Add(p);
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = p.Id });
        }

        /// <summary>The player answered, finished, gave their village or tapped WhatsApp. Sent as text/plain JSON.</summary>
        [HttpPost("plays/{id:guid}")]
        [EnableRateLimiting("game")]
        public async Task<IActionResult> Update(Guid id, CancellationToken ct)
        {
            Response.Headers["Access-Control-Allow-Origin"] = "*";
            var o = await BodyAsync(ct);
            if (o == null) return BadRequest();
            var p = await _db.GamePlays.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p == null || p.StartedAt < DateTime.UtcNow.AddHours(-12)) return NotFound();
            var g = await _db.Games.AsNoTracking().FirstOrDefaultAsync(x => x.Id == p.GameId, ct);
            if (g?.Published == null) return NotFound();
            var keys = JsonNode.Parse(g.Published)?["questions"]?.AsArray().Select(q => (int?)q?["answer"] ?? -1).ToArray() ?? Array.Empty<int>();
            if (o["answers"] is JsonArray arr)
            {
                var a = arr.Take(keys.Length).Select(x => x is JsonValue v && v.TryGetValue<int>(out var n) && n >= -1 && n < 10 ? n : -1).ToArray();
                p.Answers = JsonSerializer.Serialize(a);
                p.Answered = a.Count(x => x >= 0);
                p.Score = a.Where((x, i) => x >= 0 && x == keys[i]).Count();
            }
            if (o["finished"]?.GetValue<bool>() == true && p.Answered >= keys.Length) p.Finished = true;
            if (o["whatsapp"]?.GetValue<bool>() == true) p.WhatsApp = true;
            if (o["shared"]?.GetValue<bool>() == true) p.Shared = true;
            if (o["village"] is JsonValue vv && g.AskVillage) { var v = GameRules.Village(vv.ToString()); p.Village = v.Length > 0 ? v : null; }
            p.LastAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return NoContent();
        }
    }
}
