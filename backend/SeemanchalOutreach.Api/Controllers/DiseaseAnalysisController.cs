using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>One opportunity a disease analysis points to, tracked until it is done.</summary>
    public sealed class DiseaseOpportunity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Title { get; set; } = "";
        /// <summary>camp | service | screening | content | outreach | partnership | staffing | research</summary>
        public string Kind { get; set; } = "camp";
        /// <summary>What in the data shows it: the numbers, places and groups.</summary>
        public string Evidence { get; set; } = "";
        /// <summary>What to do, by whom, and how to know it worked.</summary>
        public string Action { get; set; } = "";
        /// <summary>high | medium | low</summary>
        public string Priority { get; set; } = "medium";
        /// <summary>small | medium | large</summary>
        public string Effort { get; set; } = "medium";
        /// <summary>idea | planned | doing | done | dropped</summary>
        public string Status { get; set; } = "idea";
        public string? Owner { get; set; }
    }

    public sealed class DiseaseFigure
    {
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public string? Note { get; set; }
    }

    /// <summary>A written analysis of the disease register for a period, place or camp, with its opportunities.</summary>
    public sealed class DiseaseReport
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = "";
        /// <summary>What it covers, in words: "Baliya Belon camp, 13 Dec 2026" or "All camps, Oct to Dec 2026".</summary>
        public string Scope { get; set; } = "";
        public string? From { get; set; }
        public string? To { get; set; }
        public Guid? CampId { get; set; }
        public string? District { get; set; }
        /// <summary>How many records and people it rests on.</summary>
        public int Records { get; set; }
        public int People { get; set; }
        /// <summary>Three to five sentences: what the data says and what to do first.</summary>
        public string Summary { get; set; } = "";
        public List<DiseaseFigure> Figures { get; set; } = new();
        /// <summary>The full analysis in Markdown.</summary>
        public string Body { get; set; } = "";
        public List<DiseaseOpportunity> Opportunities { get; set; } = new();
        /// <summary>What the data can't tell, and what to record next time.</summary>
        public string? Limits { get; set; }
        /// <summary>draft | final</summary>
        public string Status { get; set; } = "final";
        public bool Archived { get; set; }
        public string CreatedBy { get; set; } = "";
        public string CreatedByName { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class DiseaseReportDto
    {
        public string? Title { get; set; }
        public string? Scope { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public Guid? CampId { get; set; }
        public string? District { get; set; }
        public int? Records { get; set; }
        public int? People { get; set; }
        public string? Summary { get; set; }
        public List<DiseaseFigure>? Figures { get; set; }
        public string? Body { get; set; }
        public List<DiseaseOpportunity>? Opportunities { get; set; }
        public string? Limits { get; set; }
        public string? Status { get; set; }
    }

    public class DiseaseOpportunityStatusDto
    {
        public string? Status { get; set; }
        public string? Owner { get; set; }
    }

    /// <summary>
    /// Health camps → Disease data → Analysis: written analyses of the disease register (by camp, place, age, gender and
    /// month) and the opportunities they point to, each tracked from idea to done. Written through the Claude connector or
    /// by the team; counts only, never names. Kept as JSON in the organisation's settings.
    /// </summary>
    [ApiController]
    [Route("api/v1/camps/disease/reports")]
    [Authorize]
    [PageAccess(Pages.Camps)]
    public class DiseaseAnalysisController : ControllerBase
    {
        public const string Key = "camps.disease.reports";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private static readonly string[] Kinds = { "camp", "service", "screening", "content", "outreach", "partnership", "staffing", "research" };
        private static readonly string[] Levels = { "high", "medium", "low" };
        private static readonly string[] Efforts = { "small", "medium", "large" };
        private static readonly string[] OppStatuses = { "idea", "planned", "doing", "done", "dropped" };

        private readonly IAppSettings _app;
        private readonly IMarketingDbContext _db;
        public DiseaseAnalysisController(IAppSettings app, IMarketingDbContext db) { _app = app; _db = db; }

        private string Me => User.AgentIdOf();

        private List<DiseaseReport> All()
        {
            var raw = _app.Get(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<DiseaseReport>>(raw, Json) ?? new(); } catch (JsonException) { return new(); }
        }

        private async Task SaveAsync(List<DiseaseReport> list, CancellationToken ct) =>
            await _app.SetAsync(new Dictionary<string, string?> { [Key] = JsonSerializer.Serialize(list.OrderByDescending(r => r.CreatedAt).Take(200).ToList(), Json) }, Array.Empty<string>(), Me, ct);

        private static string? Clip(string? s, int n) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length > n ? s[..n] : s; }
        private static bool IsDay(string? d) => DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        private static string? Apply(DiseaseReport r, DiseaseReportDto d)
        {
            if (d.Title != null) r.Title = Clip(d.Title, 160) ?? "";
            if (d.Scope != null) r.Scope = Clip(d.Scope, 200) ?? "";
            if (d.From != null) { if (d.From != "" && !IsDay(d.From)) return "Give from as yyyy-MM-dd."; r.From = d.From == "" ? null : d.From; }
            if (d.To != null) { if (d.To != "" && !IsDay(d.To)) return "Give to as yyyy-MM-dd."; r.To = d.To == "" ? null : d.To; }
            if (d.CampId != null) r.CampId = d.CampId == Guid.Empty ? null : d.CampId;
            if (d.District != null) r.District = Clip(d.District, 60);
            if (d.Records != null) r.Records = Math.Max(0, d.Records.Value);
            if (d.People != null) r.People = Math.Max(0, d.People.Value);
            if (d.Summary != null) r.Summary = Clip(d.Summary, 2000) ?? "";
            if (d.Figures != null) r.Figures = d.Figures.Where(f => !string.IsNullOrWhiteSpace(f.Label)).Take(12)
                .Select(f => new DiseaseFigure { Label = Clip(f.Label, 60)!, Value = Clip(f.Value, 40) ?? "", Note = Clip(f.Note, 120) }).ToList();
            if (d.Body != null) r.Body = Clip(d.Body, 60000) ?? "";
            if (d.Limits != null) r.Limits = Clip(d.Limits, 3000);
            if (d.Status != null) r.Status = d.Status == "draft" ? "draft" : "final";
            if (d.Opportunities != null)
            {
                var keep = r.Opportunities.ToDictionary(o => o.Title.ToLowerInvariant(), o => o);
                r.Opportunities = d.Opportunities.Where(o => !string.IsNullOrWhiteSpace(o.Title)).Take(20).Select(o =>
                {
                    var old = keep.GetValueOrDefault(o.Title.Trim().ToLowerInvariant());
                    return new DiseaseOpportunity
                    {
                        Id = old?.Id ?? Guid.NewGuid().ToString("N")[..8],
                        Title = Clip(o.Title, 160)!, Kind = Kinds.Contains(o.Kind) ? o.Kind : "camp",
                        Evidence = Clip(o.Evidence, 2000) ?? "", Action = Clip(o.Action, 2000) ?? "",
                        Priority = Levels.Contains(o.Priority) ? o.Priority : "medium", Effort = Efforts.Contains(o.Effort) ? o.Effort : "medium",
                        Status = OppStatuses.Contains(o.Status) && o.Status != "idea" ? o.Status : old?.Status ?? "idea",
                        Owner = Clip(o.Owner, 80) ?? old?.Owner,
                    };
                }).ToList();
            }
            if (r.Title.Length < 3) return "Give the analysis a title.";
            if (r.Body.Length < 20 && r.Summary.Length < 20) return "Write the analysis.";
            return null;
        }

        private object View(List<DiseaseReport> list, bool archived) => new
        {
            items = list.Where(r => r.Archived == archived).OrderByDescending(r => r.CreatedAt).ToList(),
            kinds = Kinds, statuses = OppStatuses,
            open = list.Where(r => !r.Archived).SelectMany(r => r.Opportunities.Where(o => o.Status is "idea" or "planned" or "doing")
                .Select(o => new { reportId = r.Id, report = r.Title, o.Id, o.Title, o.Kind, o.Priority, o.Effort, o.Status, o.Owner }))
                .OrderBy(o => Array.IndexOf(Levels, o.Priority)).ToList(),
        };

        [HttpGet]
        public IActionResult List([FromQuery] bool archived = false) => Ok(View(All(), archived));

        [HttpGet("{id:guid}")]
        public IActionResult Get(Guid id) => All().FirstOrDefault(r => r.Id == id) is { } r ? Ok(r) : NotFound(new { message = "That analysis isn't here any more." });

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] DiseaseReportDto dto, CancellationToken ct)
        {
            var list = All();
            var r = new DiseaseReport { CreatedBy = Me };
            r.CreatedByName = await _db.Agents.AsNoTracking().Where(a => a.AgentId == Me).Select(a => a.Name).FirstOrDefaultAsync(ct) ?? Me;
            if (Apply(r, dto) is string err) return BadRequest(new { message = err });
            list.Add(r);
            await SaveAsync(list, ct);
            return Ok(r);
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] DiseaseReportDto dto, CancellationToken ct)
        {
            var list = All();
            var r = list.FirstOrDefault(x => x.Id == id);
            if (r == null) return NotFound(new { message = "That analysis isn't here any more." });
            if (Apply(r, dto) is string err) return BadRequest(new { message = err });
            r.UpdatedAt = DateTime.UtcNow;
            await SaveAsync(list, ct);
            return Ok(r);
        }

        /// <summary>Moves one opportunity on (idea → planned → doing → done, or dropped) and sets who owns it.</summary>
        [HttpPost("{id:guid}/opportunities/{oppId}")]
        public async Task<IActionResult> Opportunity(Guid id, string oppId, [FromBody] DiseaseOpportunityStatusDto dto, CancellationToken ct)
        {
            var list = All();
            var o = list.FirstOrDefault(x => x.Id == id)?.Opportunities.FirstOrDefault(x => x.Id == oppId);
            if (o == null) return NotFound(new { message = "That opportunity isn't here any more." });
            if (dto.Status != null) { if (!OppStatuses.Contains(dto.Status)) return BadRequest(new { message = "Status is idea, planned, doing, done or dropped." }); o.Status = dto.Status; }
            if (dto.Owner != null) o.Owner = Clip(dto.Owner, 80);
            await SaveAsync(list, ct);
            return Ok(View(list, false));
        }

        /// <summary>Puts an analysis away (or back). Nothing is deleted.</summary>
        [HttpPost("{id:guid}/archive")]
        public async Task<IActionResult> Archive(Guid id, [FromQuery] bool undo, CancellationToken ct)
        {
            var list = All();
            var r = list.FirstOrDefault(x => x.Id == id);
            if (r == null) return NotFound();
            r.Archived = !undo; r.UpdatedAt = DateTime.UtcNow;
            await SaveAsync(list, ct);
            return Ok(View(list, false));
        }
    }
}
