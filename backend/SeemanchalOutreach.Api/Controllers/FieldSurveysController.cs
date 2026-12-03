using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class FieldSurveyDto
    {
        public string? Title { get; set; }
        public string? Instructions { get; set; }
        /// <summary>[[lng,lat], …], at least 3 corners.</summary>
        public List<double[]>? Area { get; set; }
        public List<string>? SpotTypes { get; set; }
        public List<string>? RoadTypes { get; set; }
        public List<FieldQuestion>? Questions { get; set; }
        public DateOnly? DueDate { get; set; }
        /// <summary>draft | active</summary>
        public string? Status { get; set; }
        /// <summary>The people it is given to (agent IDs). Anyone with a NexMarket login: field agents, HR, managers.</summary>
        public List<string>? Assignees { get; set; }
        /// <summary>Optional: the area split between people, one part each (the person must be in Assignees).</summary>
        public List<FieldZoneDto>? Zones { get; set; }
    }

    public class FieldZoneDto
    {
        public string? AgentId { get; set; }
        public string? Name { get; set; }
        /// <summary>[[lng,lat], …], at least 3 corners.</summary>
        public List<double[]>? Area { get; set; }
    }

    public class FieldInsideDto
    {
        public List<double[]>? Area { get; set; }
        /// <summary>The survey being changed, left out of the overlap check.</summary>
        public Guid? Except { get; set; }
    }

    public class FieldSpotActDto
    {
        /// <summary>approve | distinct | merge | hoarding | partner</summary>
        public string? Action { get; set; }
        public List<Guid>? Ids { get; set; }
        /// <summary>merge: the spot to keep.</summary>
        public Guid? Keep { get; set; }
    }

    public class FieldSpotEditDto
    {
        public string? Type { get; set; }
        public string? Name { get; set; }
        public string? Note { get; set; }
        public double? Lat { get; set; }
        public double? Lng { get; set; }
    }

    /// <summary>
    /// Occasional field surveys in the CRM: an admin draws the area, sets the spot and road types and the questions, and gives
    /// it to whoever should do it. The results (routes by road type, marked spots with photos, answers) come back here.
    /// </summary>
    [ApiController]
    [Route("api/v1/field-surveys")]
    [Authorize]
    [PageAccess(Pages.Field)]
    public class FieldSurveysController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IFileStore _files;
        private readonly INotifier _notifier;
        public FieldSurveysController(IMarketingDbContext db, IFileStore files, INotifier notifier) { _db = db; _files = files; _notifier = notifier; }

        private async Task<Dictionary<string, (string Name, string Role)>> PeopleAsync(CancellationToken ct) =>
            await _db.Agents.AsNoTracking().ToDictionaryAsync(a => a.AgentId, a => (a.Name, a.Role), ct);

        [HttpGet("defaults")]
        public async Task<IActionResult> Defaults(CancellationToken ct)
        {
            var list = await _db.Agents.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.Name)
                .Select(a => new { a.AgentId, a.Name, a.Role, a.Block }).ToListAsync(ct);
            // How busy each person is with field mapping: areas given and not yet submitted, and what they walked this week.
            var open = await (from a in _db.FieldSurveyAssignees.AsNoTracking()
                              join f in _db.FieldSurveys.AsNoTracking() on a.SurveyId equals f.Id
                              where f.Status == "active" && a.Status != "submitted"
                              select new { a.AgentId, f.DueDate }).ToListAsync(ct);
            var weekAgo = DateTime.UtcNow.AddDays(-7);
            var km7 = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.StartedAt >= weekAgo).GroupBy(t => t.AgentId)
                .Select(g => new { g.Key, m = g.Sum(x => x.DistanceM) }).ToListAsync(ct);
            var people = list.Select(a => new
            {
                agentId = a.AgentId, name = a.Name, role = a.Role, block = a.Block,
                openAreas = open.Count(o => o.AgentId == a.AgentId),
                busyUntil = open.Where(o => o.AgentId == a.AgentId && o.DueDate != null).Select(o => o.DueDate).Max(),
                kmWeek = Math.Round((km7.FirstOrDefault(k => k.Key == a.AgentId)?.m ?? 0) / 1000, 1),
            });
            return Ok(new { spotTypes = FieldSurveys.DefaultSpotTypes, roadTypes = FieldSurveys.DefaultRoadTypes, questionTypes = FieldSurveys.QuestionTypes, people });
        }

        [HttpGet]
        public async Task<IActionResult> List(CancellationToken ct)
        {
            var surveys = await _db.FieldSurveys.AsNoTracking().OrderByDescending(s => s.CreatedAt).Take(200).ToListAsync(ct);
            var ids = surveys.Select(s => s.Id).ToList();
            var asg = await _db.FieldSurveyAssignees.AsNoTracking().Where(a => ids.Contains(a.SurveyId)).Select(a => new { a.SurveyId, a.Status }).ToListAsync(ct);
            var spots = await _db.FieldSurveySpots.AsNoTracking().Where(s => ids.Contains(s.SurveyId) && !s.Removed && s.MergedIntoId == null).GroupBy(s => s.SurveyId).Select(g => new { g.Key, n = g.Count() }).ToListAsync(ct);
            var km = await _db.FieldSurveyTracks.AsNoTracking().Where(t => ids.Contains(t.SurveyId)).GroupBy(t => t.SurveyId).Select(g => new { g.Key, m = g.Sum(x => x.DistanceM) }).ToListAsync(ct);
            return Ok(new
            {
                items = surveys.Select(s => new
                {
                    id = s.Id, title = s.Title, status = s.Status, dueDate = s.DueDate, createdAt = s.CreatedAt, closedAt = s.ClosedAt,
                    assigned = asg.Count(a => a.SurveyId == s.Id),
                    started = asg.Count(a => a.SurveyId == s.Id && a.Status != "assigned"),
                    submitted = asg.Count(a => a.SurveyId == s.Id && a.Status == "submitted"),
                    spots = spots.FirstOrDefault(x => x.Key == s.Id)?.n ?? 0,
                    km = Math.Round((km.FirstOrDefault(x => x.Key == s.Id)?.m ?? 0) / 1000, 1),
                }),
            });
        }

        /// <summary>Road types counted as main roads; the rest are village roads and tracks.</summary>
        private static readonly string[] MainRoads = { "Highway (NH / SH)", "District road" };

        /// <summary>
        /// Every marked area at once, for the All areas map: each survey's boundary with its progress and how much of it has
        /// been walked, the routes walked and the spots marked inside them, where people are right now, and running
        /// hoardings for reference. <paramref name="agent"/> keeps one person's areas and work; <paramref name="from"/>/
        /// <paramref name="to"/> keep routes and spots from those days (how much is walked always counts every day).
        /// </summary>
        [HttpGet("map")]
        public async Task<IActionResult> Map([FromQuery] string? agent, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var fromUtc = from != null ? IstClock.StartOfIstDayUtc(from.Value) : (DateTime?)null;
            var toUtc = to != null ? IstClock.StartOfIstDayUtc(to.Value.AddDays(1)) : (DateTime?)null;
            var todayUtc = IstClock.StartOfIstDayUtc(today);
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;

            var surveys = await _db.FieldSurveys.AsNoTracking().OrderByDescending(s => s.CreatedAt).Take(300).ToListAsync(ct);
            var ids = surveys.Select(s => s.Id).ToList();
            var asg = await _db.FieldSurveyAssignees.AsNoTracking().Where(a => ids.Contains(a.SurveyId)).ToListAsync(ct);
            if (!string.IsNullOrEmpty(agent))
            {
                var mine = asg.Where(a => a.AgentId == agent).Select(a => a.SurveyId).ToHashSet();
                surveys = surveys.Where(s => mine.Contains(s.Id)).ToList();
                ids = surveys.Select(s => s.Id).ToList();
            }
            var allTracks = await _db.FieldSurveyTracks.AsNoTracking().Where(t => ids.Contains(t.SurveyId)).ToListAsync(ct);
            var allPts = allTracks.ToDictionary(t => t.Id, t => FieldSurveys.Points(t.PointsJson));
            var tracks = allTracks.Where(t => (string.IsNullOrEmpty(agent) || t.AgentId == agent)
                && (fromUtc == null || (t.EndedAt ?? t.UpdatedAt) >= fromUtc) && (toUtc == null || t.StartedAt < toUtc)).ToList();
            var sq = _db.FieldSurveySpots.AsNoTracking().Where(x => ids.Contains(x.SurveyId) && !x.Removed && x.MergedIntoId == null);
            if (!string.IsNullOrEmpty(agent)) sq = sq.Where(x => x.AgentId == agent);
            if (fromUtc != null) sq = sq.Where(x => x.TakenAt >= fromUtc);
            if (toUtc != null) sq = sq.Where(x => x.TakenAt < toUtc);
            var spots = await sq.Select(x => new { x.Id, x.SurveyId, x.AgentId, x.Type, x.Name, x.Lat, x.Lng, x.TakenAt, HasPhoto = x.PhotoKey != null }).ToListAsync(ct);

            // The place an area sits in: the panchayat nearest its middle.
            var pans = await _db.Panchayats.AsNoTracking()
                .Select(p => new { p.Name, p.Block, p.District, Lat = p.ManualLat ?? p.CentroidLat, Lng = p.ManualLng ?? p.CentroidLng })
                .Where(p => p.Lat != null && p.Lng != null).ToListAsync(ct);
            (string? Pan, string? Block, string? District) PlaceOf(List<double[]> ring)
            {
                if (ring.Count == 0 || pans.Count == 0) return (null, null, null);
                double lng = ring.Average(c => c[0]), lat = ring.Average(c => c[1]);
                var n = pans.OrderBy(p => Math.Pow(p.Lat!.Value - lat, 2) + Math.Pow((p.Lng!.Value - lng) * Math.Cos(lat * Math.PI / 180), 2)).First();
                return (n.Name, n.Block, n.District);
            }

            var areas = surveys.Select(s =>
            {
                var ring = FieldSurveys.Area(s.AreaJson);
                var a = asg.Where(x => x.SurveyId == s.Id).ToList();
                var t = tracks.Where(x => x.SurveyId == s.Id).ToList();
                var routes = allTracks.Where(x => x.SurveyId == s.Id).Select(x => allPts[x.Id]).ToList();
                var sp = spots.Where(x => x.SurveyId == s.Id).ToList();
                var lastTrack = t.Select(x => (At: x.EndedAt ?? x.UpdatedAt, x.AgentId)).ToList();
                var last = lastTrack.Concat(sp.Select(x => (At: x.TakenAt, x.AgentId))).OrderByDescending(x => x.At).FirstOrDefault();
                var submitted = a.Count(x => x.Status == "submitted");
                var started = a.Count(x => x.Status != "assigned");
                var overdue = s.Status == "active" && s.DueDate != null && s.DueDate < today && submitted < a.Count ? today.DayNumber - s.DueDate.Value.DayNumber : 0;
                var quiet = last.At == default ? (int?)null : (int)(DateTime.UtcNow - last.At).TotalDays;
                var state = s.Status == "draft" ? "draft" : s.Status == "closed" || (a.Count > 0 && submitted == a.Count) ? "done" : overdue > 0 ? "late" : "active";
                var notStartedDays = state == "active" && a.Count > 0 && started == 0 ? (int)(DateTime.UtcNow - a.Min(x => x.AssignedAt)).TotalDays : (int?)null;
                var needs = state == "late" || (notStartedDays ?? 0) >= 2 || (state == "active" && started > 0 && (quiet ?? 0) >= 5);
                var (pan, block, district) = PlaceOf(ring);
                var cover = FieldSurveys.Coverage(ring, routes);
                var plan = s.CoverState == "covered" && s.NextCoverOn != null && s.NextCoverOn <= today ? "due" : s.CoverState;
                return new
                {
                    plan, coveredAt = s.CoveredAt, coveredBy = s.CoveredBy == null ? null : Name(s.CoveredBy), nextCoverOn = s.NextCoverOn, note = s.PlanNote, instructions = s.Instructions,
                    id = s.Id, title = s.Title, status = s.Status, state, dueDate = s.DueDate, overdueDays = overdue, createdBy = Name(s.CreatedBy),
                    createdAt = s.CreatedAt, closedAt = s.ClosedAt, area = ring, panchayat = pan, block, district,
                    km2 = Math.Round(FieldSurveys.AreaKm2(ring), 1),
                    coverage = cover?.Pct ?? 0, squares = cover?.Total ?? 0, missing = cover?.Missed.Count ?? 0,
                    assigned = a.Count, started, submitted, notStartedDays, needs,
                    people = a.OrderBy(x => x.ZoneName ?? "").ThenBy(x => Name(x.AgentId)).Select(x =>
                    {
                        var zone = FieldSurveys.Area(x.ZoneJson);
                        return new
                        {
                            agentId = x.AgentId, name = Name(x.AgentId), status = x.Status, lastSyncAt = x.LastSyncAt,
                            zoneName = x.ZoneName, zone = zone.Count >= 3 ? zone : null,
                            zoneCoverage = zone.Count >= 3 ? FieldSurveys.Coverage(zone, routes)?.Pct : null,
                            km = Math.Round(allTracks.Where(y => y.SurveyId == s.Id && y.AgentId == x.AgentId).Sum(y => y.DistanceM) / 1000, 1),
                        };
                    }),
                    km = Math.Round(t.Sum(x => x.DistanceM) / 1000, 1),
                    spots = sp.Count,
                    outside = sp.Count(x => !FieldSurveys.Inside(ring, x.Lat, x.Lng)),
                    noPhoto = sp.Count(x => !x.HasPhoto),
                    spotsByType = sp.GroupBy(x => x.Type).Select(g => new { type = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                    lastAt = last.At == default ? (DateTime?)null : last.At,
                    lastBy = last.At == default ? null : Name(last.AgentId),
                    quietDays = quiet,
                };
            }).ToList();

            // Out today: who walked or marked something today, where, and since when.
            var todayWork = tracks.Where(t => (t.EndedAt ?? t.UpdatedAt) >= todayUtc).Select(t => (t.AgentId, t.SurveyId, At: t.StartedAt < todayUtc ? todayUtc : t.StartedAt))
                .Concat(spots.Where(x => x.TakenAt >= todayUtc).Select(x => (x.AgentId, x.SurveyId, At: x.TakenAt)))
                .GroupBy(x => x.AgentId).Select(g => { var f = g.OrderBy(x => x.At).First(); return new { name = Name(g.Key), survey = surveys.FirstOrDefault(s => s.Id == f.SurveyId)?.Title, since = f.At }; })
                .OrderBy(x => x.since).ToList();

            // Where people are now: each person's last point in the past hour.
            var hourAgoMs = new DateTimeOffset(DateTime.UtcNow.AddHours(-1)).ToUnixTimeMilliseconds();
            var live = allTracks.Where(t => t.UpdatedAt >= DateTime.UtcNow.AddHours(-1))
                .SelectMany(t => allPts[t.Id].Where(p => p[3] >= hourAgoMs).Select(p => (t.AgentId, t.SurveyId, P: p)))
                .GroupBy(x => x.AgentId).Select(g =>
                {
                    var l = g.OrderByDescending(x => x.P[3]).First();
                    var at = DateTimeOffset.FromUnixTimeMilliseconds((long)l.P[3]).UtcDateTime;
                    return new { agentId = g.Key, name = Name(g.Key), lat = l.P[0], lng = l.P[1], at, survey = surveys.FirstOrDefault(s => s.Id == l.SurveyId)?.Title, moving = DateTime.UtcNow - at < TimeSpan.FromMinutes(10) };
                }).OrderBy(x => x.name).ToList();

            var hoardings = await _db.Hoardings.AsNoTracking().Where(h => h.Status != "rejected" && h.Status != "ended")
                .Select(h => new { lat = h.Lat, lng = h.Lng, place = h.Place, kind = h.Kind, status = h.Status }).Take(2000).ToListAsync(ct);
            var mainKm = tracks.Where(t => t.RoadType != null && MainRoads.Contains(t.RoadType)).Sum(t => t.DistanceM) / 1000;

            return Ok(new
            {
                today,
                totals = new
                {
                    areas = areas.Count, active = areas.Count(a => a.state == "active"), late = areas.Count(a => a.state == "late"),
                    done = areas.Count(a => a.state == "done"), draft = areas.Count(a => a.state == "draft"), needs = areas.Count(a => a.needs),
                    km = Math.Round(tracks.Sum(t => t.DistanceM) / 1000, 1), mainKm = Math.Round(mainKm, 1),
                    villageKm = Math.Round(tracks.Sum(t => t.DistanceM) / 1000 - mainKm, 1),
                    spots = spots.Count,
                    covered = areas.Count(a => a.plan == "covered"), next = areas.Count(a => a.plan == "next"),
                    planned = areas.Count(a => a.plan == "planned"), due = areas.Count(a => a.plan == "due"),
                    spotsByType = spots.GroupBy(x => x.Type).Select(g => new { type = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(4),
                },
                outToday = todayWork,
                live,
                areas,
                tracks = tracks.Where(t => t.PointCount > 1).Select(t => new
                {
                    surveyId = t.SurveyId, agentId = t.AgentId, roadType = t.RoadType,
                    main = t.RoadType != null && MainRoads.Contains(t.RoadType),
                    points = FieldSurveys.Thin(allPts[t.Id], 150),
                }),
                spots = spots.Select(x =>
                {
                    var ring = areas.First(a => a.id == x.SurveyId).area;
                    return new { id = x.Id, surveyId = x.SurveyId, type = x.Type, name = x.Name, person = Name(x.AgentId), lat = x.Lat, lng = x.Lng, takenAt = x.TakenAt, inside = FieldSurveys.Inside(ring, x.Lat, x.Lng) };
                }),
                hoardings,
                people = asg.Select(a => a.AgentId).Distinct().Select(a => new { agentId = a, name = Name(a) }).OrderBy(p => p.name),
            });
        }

        public class QuickAreaDto
        {
            public string? Title { get; set; }
            public List<double[]>? Area { get; set; }
            /// <summary>next | planned | covered (null = no plan yet)</summary>
            public string? CoverState { get; set; }
            /// <summary>For an area covered before: when.</summary>
            public DateOnly? CoveredOn { get; set; }
            public DateOnly? NextCoverOn { get; set; }
            public DateOnly? DueDate { get; set; }
            public string? Note { get; set; }
            public string? Instructions { get; set; }
            public List<string>? Assignees { get; set; }
        }

        private static readonly string[] CoverStates = { "next", "planned", "covered" };
        private static string? Clip(string? v, int n) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length > n ? v.Trim()[..n] : v.Trim();

        private void SetCover(FieldSurvey s, string? state, DateOnly? coveredOn)
        {
            state = CoverStates.Contains(state) ? state : null;
            // Covered again after it fell due: a new covered date, and the old cover-again date is used up.
            var due = s.CoverState == "covered" && s.NextCoverOn != null && s.NextCoverOn <= DateOnly.FromDateTime(IstClock.NowIst);
            if (state == "covered" && due) s.NextCoverOn = null;
            if (state == "covered" && (s.CoverState != "covered" || due))
            {
                s.CoveredAt = coveredOn != null ? IstClock.StartOfIstDayUtc(coveredOn.Value).AddHours(12) : DateTime.UtcNow;
                s.CoveredBy = User.AgentIdOf();
            }
            else if (state == "covered" && coveredOn != null) s.CoveredAt = IstClock.StartOfIstDayUtc(coveredOn.Value).AddHours(12);
            if (state != "covered") { s.CoveredAt = null; s.CoveredBy = null; }
            s.CoverState = state;
        }

        /// <summary>
        /// An area drawn straight on the All areas map, with what is known about it: its cover plan (cover next, planned,
        /// or already covered and when), who goes, by when, and a note. It gets the usual spot and road types and no
        /// questions; given to people it is open in their app, already covered it is closed, otherwise a draft.
        /// </summary>
        [HttpPost("quick")]
        public async Task<IActionResult> Quick([FromBody] QuickAreaDto d, CancellationToken ct)
        {
            var dto = new FieldSurveyDto { Title = d.Title, Area = d.Area, Assignees = d.Assignees, DueDate = d.DueDate, Instructions = d.Instructions };
            var err = Validate(dto, out var spotTypes, out var roadTypes, out var questions);
            if (err != null) return BadRequest(new { message = err });
            var s = new FieldSurvey
            {
                Title = d.Title!.Trim(), Instructions = Clip(d.Instructions, 2000),
                AreaJson = FieldSurveys.ToJson(d.Area!.Where(p => p.Length >= 2).Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6) })),
                SpotTypesJson = FieldSurveys.ToJson(spotTypes), RoadTypesJson = FieldSurveys.ToJson(roadTypes), QuestionsJson = "[]",
                DueDate = d.DueDate, CreatedBy = User.AgentIdOf(), PlanNote = Clip(d.Note, 2000), NextCoverOn = d.NextCoverOn,
            };
            SetCover(s, d.CoverState, d.CoveredOn);
            s.Status = s.CoverState == "covered" ? "closed" : (d.Assignees?.Count ?? 0) > 0 ? "active" : "draft";
            if (s.Status == "closed") s.ClosedAt = s.CoveredAt;
            _db.FieldSurveys.Add(s);
            var added = await SetAssigneesAsync(s, d.Assignees ?? new(), null, ct);
            await _db.SaveChangesAsync(ct);
            if (s.Status == "active") Tell(s, added);
            return Ok(new { id = s.Id, status = s.Status });
        }

        public class PlanDto
        {
            public string? Title { get; set; }
            /// <summary>next | planned | covered | none</summary>
            public string? CoverState { get; set; }
            public DateOnly? CoveredOn { get; set; }
            public DateOnly? NextCoverOn { get; set; }
            public bool ClearNextCoverOn { get; set; }
            public DateOnly? DueDate { get; set; }
            public bool ClearDueDate { get; set; }
            public string? Note { get; set; }
            public string? Instructions { get; set; }
            /// <summary>When given: the people on the area (zones are kept).</summary>
            public List<string>? Assignees { get; set; }
            /// <summary>When given: a new outline.</summary>
            public List<double[]>? Area { get; set; }
            /// <summary>With cover state covered: also close the survey (nobody keeps walking it).</summary>
            public bool Close { get; set; }
        }

        /// <summary>Change an area from the map: only what is sent changes (name, cover plan, dates, note, people, outline).</summary>
        [HttpPut("{id:guid}/plan")]
        public async Task<IActionResult> Plan(Guid id, [FromBody] PlanDto d, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That area isn't here any more." });
            if (d.Title != null) { if (string.IsNullOrWhiteSpace(d.Title)) return BadRequest(new { message = "Give the area a name." }); s.Title = Clip(d.Title, 120)!; }
            if (d.Area != null)
            {
                var ring = d.Area.Where(p => p.Length >= 2).ToList();
                if (ring.Count < 3) return BadRequest(new { message = "The area needs at least 3 corners." });
                if (ring.Count > 500) return BadRequest(new { message = "The area has too many corners (500 at most)." });
                if (ring.Any(p => p[1] < -90 || p[1] > 90 || p[0] < -180 || p[0] > 180)) return BadRequest(new { message = "The area has a corner outside the map." });
                s.AreaJson = FieldSurveys.ToJson(ring.Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6) }));
            }
            if (d.CoverState != null) SetCover(s, d.CoverState == "none" ? null : d.CoverState, d.CoveredOn);
            if (d.NextCoverOn != null) s.NextCoverOn = d.NextCoverOn;
            if (d.ClearNextCoverOn) s.NextCoverOn = null;
            if (d.DueDate != null) s.DueDate = d.DueDate;
            if (d.ClearDueDate) s.DueDate = null;
            if (d.Note != null) s.PlanNote = Clip(d.Note, 2000);
            if (d.Instructions != null) s.Instructions = Clip(d.Instructions, 2000);
            var wasActive = s.Status == "active";
            if (d.CoverState == "covered" && d.Close && s.Status != "closed") { s.Status = "closed"; s.ClosedAt = DateTime.UtcNow; }
            // Planned again after being covered: open it for walking.
            if (d.CoverState is "next" or "planned" && s.Status == "closed")
            {
                s.ClosedAt = null;
                // Back to walking: open in the app when people are on it, else a draft until someone is given it.
                s.Status = await _db.FieldSurveyAssignees.AnyAsync(a => a.SurveyId == s.Id, ct) ? "active" : "draft";
            }
            List<string> added = new();
            if (d.Assignees != null)
            {
                added = await SetAssigneesAsync(s, d.Assignees, null, ct);
                if (s.Status == "draft" && d.Assignees.Count > 0) s.Status = "active";
            }
            s.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (s.Status == "active")
                Tell(s, wasActive ? added : await _db.FieldSurveyAssignees.Where(a => a.SurveyId == s.Id).Select(a => a.AgentId).ToListAsync(ct));
            return Ok(new { id = s.Id, status = s.Status, coverState = s.CoverState });
        }

        /// <summary>Delete an area that nothing was recorded in (no route walked, no spot marked); anything walked is kept for good.</summary>
        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That area isn't here any more." });
            if (await _db.FieldSurveyTracks.AnyAsync(t => t.SurveyId == id, ct) || await _db.FieldSurveySpots.AnyAsync(x => x.SurveyId == id, ct)
                || await _db.FieldSurveyAssignees.AnyAsync(a => a.SurveyId == id && a.AnswersJson != null, ct))
                return BadRequest(new { message = "Something was already recorded in this area, so it can't be deleted. Close it instead." });
            _db.FieldSurveyAssignees.RemoveRange(await _db.FieldSurveyAssignees.Where(a => a.SurveyId == id).ToListAsync(ct));
            _db.FieldSurveys.Remove(s);
            await _db.SaveChangesAsync(ct);
            return Ok(new { deleted = true });
        }

        /// <summary>One area's squares: walked and still missing, for the whole area and for each person's zone.</summary>
        [HttpGet("{id:guid}/coverage")]
        public async Task<IActionResult> CoverageOf(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            var people = await PeopleAsync(ct);
            var routes = (await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.SurveyId == id).Select(t => t.PointsJson).ToListAsync(ct)).Select(FieldSurveys.Points).ToList();
            var ring = FieldSurveys.Area(s.AreaJson);
            var grid = FieldSurveys.Coverage(ring, routes);
            var zones = (await _db.FieldSurveyAssignees.AsNoTracking().Where(a => a.SurveyId == id && a.ZoneJson != null).ToListAsync(ct))
                .Select(a => (a, Ring: FieldSurveys.Area(a.ZoneJson))).Where(x => x.Ring.Count >= 3)
                .Select(x =>
                {
                    var g = FieldSurveys.Coverage(x.Ring, routes);
                    return new { agentId = x.a.AgentId, name = people.TryGetValue(x.a.AgentId, out var p) ? p.Name : x.a.AgentId, zoneName = x.a.ZoneName, zone = x.Ring, pct = g?.Pct ?? 0, missing = g?.Missed.Count ?? 0, total = g?.Total ?? 0 };
                }).ToList();
            return Ok(new { grid, zones });
        }

        /// <summary>
        /// One person's day, to replay on the map: every point they walked with its time (in every area), the spots they
        /// marked, and where they stopped (10 minutes or more within about 60 m, or no signal for 10 minutes or more).
        /// </summary>
        [HttpGet("replay")]
        public async Task<IActionResult> Replay([FromQuery] string? agent, [FromQuery] DateOnly? date, CancellationToken ct)
        {
            // No day asked: the latest day anyone walked (today if they did).
            var lastWalk = date == null ? await _db.FieldSurveyTracks.AsNoTracking().Where(t => string.IsNullOrEmpty(agent) || t.AgentId == agent)
                .OrderByDescending(t => t.UpdatedAt).Select(t => (DateTime?)(t.EndedAt ?? t.UpdatedAt)).FirstOrDefaultAsync(ct) : null;
            var day = date ?? (lastWalk != null ? DateOnly.FromDateTime(lastWalk.Value.AddHours(5.5)) : DateOnly.FromDateTime(IstClock.NowIst));
            var start = IstClock.StartOfIstDayUtc(day);
            var end = IstClock.StartOfIstDayUtc(day.AddDays(1));
            long startMs = new DateTimeOffset(start).ToUnixTimeMilliseconds(), endMs = new DateTimeOffset(end).ToUnixTimeMilliseconds();
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;
            var titles = await _db.FieldSurveys.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Title, ct);
            var dayTracks = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.StartedAt < end && (t.EndedAt ?? t.UpdatedAt) >= start).ToListAsync(ct);
            var walkers = dayTracks.GroupBy(t => t.AgentId).Select(g => new { agentId = g.Key, name = Name(g.Key), km = Math.Round(g.Sum(t => t.DistanceM) / 1000, 1) }).OrderByDescending(x => x.km).ToList();
            agent = string.IsNullOrEmpty(agent) ? walkers.FirstOrDefault()?.agentId : agent;
            if (agent == null) return Ok(new { date = day, agent = (string?)null, name = (string?)null, people = walkers, segments = Array.Empty<object>(), spots = Array.Empty<object>(), stops = Array.Empty<object>(), km = 0.0 });

            var segs = dayTracks.Where(t => t.AgentId == agent)
                .Select(t => (t, Pts: FieldSurveys.Points(t.PointsJson).Where(p => p[3] >= startMs && p[3] < endMs).ToList()))
                .Where(x => x.Pts.Count > 0).OrderBy(x => x.Pts[0][3]).ToList();
            var all = segs.SelectMany(x => x.Pts).OrderBy(p => p[3]).ToList();
            var stops = new List<object>();
            for (int i = 0; i < all.Count;)
            {
                int j = i;
                while (j + 1 < all.Count && FieldSurveys.MetersBetween(all[i][0], all[i][1], all[j + 1][0], all[j + 1][1]) < 60) j++;
                var mins = (all[j][3] - all[i][3]) / 60000;
                if (mins >= 10) stops.Add(new { lat = all[i][0], lng = all[i][1], from = (long)all[i][3], to = (long)all[j][3], minutes = (int)mins, kind = "stop" });
                else if (j + 1 < all.Count && (all[j + 1][3] - all[j][3]) / 60000 >= 10)
                    stops.Add(new { lat = all[j][0], lng = all[j][1], from = (long)all[j][3], to = (long)all[j + 1][3], minutes = (int)((all[j + 1][3] - all[j][3]) / 60000), kind = "gap" });
                i = j + 1;
            }
            var spots = await _db.FieldSurveySpots.AsNoTracking().Where(x => x.AgentId == agent && !x.Removed && x.MergedIntoId == null && x.TakenAt >= start && x.TakenAt < end)
                .OrderBy(x => x.TakenAt).Select(x => new { id = x.Id, type = x.Type, name = x.Name, lat = x.Lat, lng = x.Lng, at = x.TakenAt }).ToListAsync(ct);
            return Ok(new
            {
                date = day, agent, name = Name(agent), people = walkers,
                days = await RecentDaysAsync(agent, ct),
                segments = segs.Select(x => new
                {
                    survey = titles.TryGetValue(x.t.SurveyId, out var tt) ? tt : null, roadType = x.t.RoadType,
                    main = x.t.RoadType != null && MainRoads.Contains(x.t.RoadType),
                    points = (x.Pts.Count > 1500 ? x.Pts.Where((p, k) => k % (int)Math.Ceiling(x.Pts.Count / 1500.0) == 0 || k == x.Pts.Count - 1).ToList() : x.Pts)
                        .Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6), p[3] }),
                }),
                spots, stops,
                km = Math.Round(segs.Sum(x => FieldSurveys.Distance(x.Pts)) / 1000, 1),
            });
        }

        /// <summary>The last 30 days on which this person walked anything (IST dates, newest first).</summary>
        private async Task<List<DateOnly>> RecentDaysAsync(string agent, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-45);
            var spans = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.AgentId == agent && t.UpdatedAt >= since)
                .Select(t => new { t.StartedAt, End = t.EndedAt ?? t.UpdatedAt }).ToListAsync(ct);
            var days = new SortedSet<DateOnly>();
            foreach (var x in spans)
                for (var d = DateOnly.FromDateTime(x.StartedAt.AddHours(5.5)); d <= DateOnly.FromDateTime(x.End.AddHours(5.5)) && days.Count < 400; d = d.AddDays(1)) days.Add(d);
            return days.Reverse().Take(30).ToList();
        }

        /// <summary>
        /// What a drawn area holds, while it is being drawn: its size, the panchayats whose middle is inside it, running
        /// hoardings and partners already inside, and the other open areas it overlaps.
        /// </summary>
        [HttpPost("inside")]
        public async Task<IActionResult> Inside([FromBody] FieldInsideDto d, CancellationToken ct)
        {
            var ring = (d.Area ?? new()).Where(p => p.Length >= 2).ToList();
            if (ring.Count < 3) return Ok(new { km2 = 0.0, squares = 0, panchayats = Array.Empty<object>(), hoardings = 0, partners = 0, partnersByRole = Array.Empty<object>(), overlaps = Array.Empty<object>() });
            double minLat = ring.Min(p => p[1]), maxLat = ring.Max(p => p[1]), minLng = ring.Min(p => p[0]), maxLng = ring.Max(p => p[0]);
            var pans = (await _db.Panchayats.AsNoTracking()
                .Select(p => new { p.PanchayatId, p.Name, p.Block, p.District, Lat = p.ManualLat ?? p.CentroidLat, Lng = p.ManualLng ?? p.CentroidLng })
                .Where(p => p.Lat >= minLat && p.Lat <= maxLat && p.Lng >= minLng && p.Lng <= maxLng).ToListAsync(ct))
                .Where(p => FieldSurveys.Inside(ring, p.Lat!.Value, p.Lng!.Value)).OrderBy(p => p.Name).ToList();
            var hoard = (await _db.Hoardings.AsNoTracking().Where(h => h.Status != "rejected" && h.Status != "ended" && h.Lat >= minLat && h.Lat <= maxLat && h.Lng >= minLng && h.Lng <= maxLng)
                .Select(h => new { h.Lat, h.Lng }).ToListAsync(ct)).Count(h => FieldSurveys.Inside(ring, h.Lat, h.Lng));
            var partners = (await _db.Contacts.AsNoTracking().Where(c => c.Latitude >= minLat && c.Latitude <= maxLat && c.Longitude >= minLng && c.Longitude <= maxLng)
                .Select(c => new { c.Role, Lat = c.Latitude!.Value, Lng = c.Longitude!.Value }).ToListAsync(ct)).Where(c => FieldSurveys.Inside(ring, c.Lat, c.Lng)).ToList();
            var grid = FieldSurveys.Coverage(ring, Array.Empty<List<double[]>>());
            // Overlap with other open areas: share of this area's squares whose middle is inside the other area.
            var others = await _db.FieldSurveys.AsNoTracking().Where(f => f.Status != "closed" && (d.Except == null || f.Id != d.Except)).Select(f => new { f.Id, f.Title, f.AreaJson }).ToListAsync(ct);
            var cellKm2 = grid == null ? 0 : grid.DLat * 110.574 * grid.DLng * 111.32 * Math.Cos((minLat + maxLat) / 2 * Math.PI / 180);
            var overlaps = new List<object>();
            if (grid != null)
                foreach (var o in others)
                {
                    var or = FieldSurveys.Area(o.AreaJson);
                    if (or.Count < 3 || or.Max(p => p[1]) < minLat || or.Min(p => p[1]) > maxLat || or.Max(p => p[0]) < minLng || or.Min(p => p[0]) > maxLng) continue;
                    var n = grid.Missed.Count(c => FieldSurveys.Inside(or, grid.Lat0 + (c[0] + 0.5) * grid.DLat, grid.Lng0 + (c[1] + 0.5) * grid.DLng));
                    if (n > 0) overlaps.Add(new { id = o.Id, title = o.Title, km2 = Math.Round(n * cellKm2, 1), area = or });
                }
            return Ok(new
            {
                km2 = Math.Round(FieldSurveys.AreaKm2(ring), 1), squares = grid?.Total ?? 0,
                panchayats = pans.Select(p => new { id = p.PanchayatId, name = p.Name, block = p.Block, district = p.District }),
                hoardings = hoard, partners = partners.Count,
                partnersByRole = partners.GroupBy(p => p.Role).Select(g => new { role = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                overlaps,
            });
        }

        private string? Validate(FieldSurveyDto d, out List<string> spotTypes, out List<string> roadTypes, out List<FieldQuestion> questions)
        {
            static List<string> Clean(IEnumerable<string>? xs) => (xs ?? Enumerable.Empty<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0)
                .Select(x => x.Length > 60 ? x[..60] : x).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList();
            spotTypes = Clean(d.SpotTypes ?? FieldSurveys.DefaultSpotTypes.ToList());
            roadTypes = Clean(d.RoadTypes ?? FieldSurveys.DefaultRoadTypes.ToList());
            questions = new();
            if (string.IsNullOrWhiteSpace(d.Title)) return "Give the survey a name.";
            if (d.Area == null || d.Area.Count(p => p.Length >= 2) < 3) return "Draw the area on the map: at least 3 corners.";
            if (d.Area.Any(p => p.Length < 2 || p[1] < -90 || p[1] > 90 || p[0] < -180 || p[0] > 180)) return "The area has a corner outside the map.";
            if (d.Area.Count > 500) return "The area has too many corners (500 at most).";
            if (spotTypes.Count == 0) return "Keep at least one spot type.";
            foreach (var q in d.Questions ?? new())
            {
                var text = (q.Text ?? "").Trim();
                if (text.Length == 0) continue;
                var type = FieldSurveys.QuestionTypes.Contains(q.Type) ? q.Type : "text";
                var opts = Clean(q.Options);
                if ((type is "choice" or "multi") && opts.Count < 2) return $"\"{text}\" needs at least two answers to pick from.";
                questions.Add(new FieldQuestion { Id = string.IsNullOrWhiteSpace(q.Id) ? Guid.NewGuid().ToString("N")[..10] : q.Id.Trim()[..Math.Min(40, q.Id.Trim().Length)], Text = text.Length > 300 ? text[..300] : text, Type = type, Options = type is "choice" or "multi" ? opts : null, Required = q.Required });
            }
            if (questions.Count > 40) return "40 questions at most.";
            foreach (var z in d.Zones ?? new())
            {
                if (string.IsNullOrWhiteSpace(z.AgentId)) continue;
                if (!(d.Assignees ?? new()).Contains(z.AgentId)) return "Each zone must go to one of the people picked.";
                if (z.Area == null || z.Area.Count(p => p.Length >= 2) < 3) return $"Zone \"{z.Name}\" needs at least 3 corners.";
                if (z.Area.Count > 2000) return $"Zone \"{z.Name}\" has too many corners.";
            }
            return null;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] FieldSurveyDto d, CancellationToken ct)
        {
            var err = Validate(d, out var spotTypes, out var roadTypes, out var questions);
            if (err != null) return BadRequest(new { message = err });
            var s = new FieldSurvey
            {
                Title = d.Title!.Trim(), Instructions = string.IsNullOrWhiteSpace(d.Instructions) ? null : d.Instructions.Trim(),
                AreaJson = FieldSurveys.ToJson(d.Area!.Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6) })),
                SpotTypesJson = FieldSurveys.ToJson(spotTypes), RoadTypesJson = FieldSurveys.ToJson(roadTypes), QuestionsJson = FieldSurveys.ToJson(questions),
                DueDate = d.DueDate, Status = d.Status == "draft" ? "draft" : "active", CreatedBy = User.AgentIdOf(),
            };
            _db.FieldSurveys.Add(s);
            var added = await SetAssigneesAsync(s, d.Assignees ?? new(), d.Zones ?? new(), ct);
            await _db.SaveChangesAsync(ct);
            if (s.Status == "active") Tell(s, added);
            return Ok(new { id = s.Id });
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] FieldSurveyDto d, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            var err = Validate(d, out var spotTypes, out var roadTypes, out var questions);
            if (err != null) return BadRequest(new { message = err });
            var wasActive = s.Status == "active";
            s.Title = d.Title!.Trim();
            s.Instructions = string.IsNullOrWhiteSpace(d.Instructions) ? null : d.Instructions.Trim();
            s.AreaJson = FieldSurveys.ToJson(d.Area!.Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6) }));
            s.SpotTypesJson = FieldSurveys.ToJson(spotTypes);
            s.RoadTypesJson = FieldSurveys.ToJson(roadTypes);
            // Answers already given keep their question ids, so questions keep theirs when edited.
            s.QuestionsJson = FieldSurveys.ToJson(questions);
            s.DueDate = d.DueDate;
            if (s.Status != "closed") s.Status = d.Status == "draft" ? "draft" : "active";
            s.UpdatedAt = DateTime.UtcNow;
            var added = await SetAssigneesAsync(s, d.Assignees ?? new(), d.Zones ?? new(), ct);
            await _db.SaveChangesAsync(ct);
            if (s.Status == "active") Tell(s, wasActive ? added : (await _db.FieldSurveyAssignees.Where(a => a.SurveyId == s.Id).Select(a => a.AgentId).ToListAsync(ct)));
            return Ok(new { id = s.Id });
        }

        /// <summary>
        /// Adds the new people; removes people who were taken off only if they haven't recorded anything (nothing recorded is
        /// ever deleted). Each person's zone is set from <paramref name="zones"/> (or cleared when they have none).
        /// </summary>
        private async Task<List<string>> SetAssigneesAsync(FieldSurvey s, List<string> wanted, List<FieldZoneDto>? zones, CancellationToken ct)
        {
            var valid = await _db.Agents.AsNoTracking().Where(a => wanted.Contains(a.AgentId)).Select(a => a.AgentId).ToListAsync(ct);
            var current = await _db.FieldSurveyAssignees.Where(a => a.SurveyId == s.Id).ToListAsync(ct);
            var added = new List<string>();
            foreach (var aid in valid.Distinct())
                if (!current.Any(c => c.AgentId == aid)) { var n = new FieldSurveyAssignee { SurveyId = s.Id, AgentId = aid }; _db.FieldSurveyAssignees.Add(n); current.Add(n); added.Add(aid); }
            // Zones: null keeps everyone's zone as it is (changing only who is on the area).
            foreach (var c in current.Where(c => zones != null && valid.Contains(c.AgentId)))
            {
                var z = zones?.FirstOrDefault(x => x.AgentId == c.AgentId && x.Area != null && x.Area.Count(p => p.Length >= 2) >= 3);
                c.ZoneName = z == null ? null : string.IsNullOrWhiteSpace(z.Name) ? "My zone" : z.Name.Trim().Length > 60 ? z.Name.Trim()[..60] : z.Name.Trim();
                c.ZoneJson = z == null ? null : FieldSurveys.ToJson(z.Area!.Where(p => p.Length >= 2).Select(p => new[] { Math.Round(p[0], 6), Math.Round(p[1], 6) }));
            }
            foreach (var c in current.Where(c => !valid.Contains(c.AgentId)).ToList())
            {
                var hasData = c.Status != "assigned" || c.AnswersJson != null
                    || await _db.FieldSurveySpots.AnyAsync(x => x.SurveyId == s.Id && x.AgentId == c.AgentId, ct)
                    || await _db.FieldSurveyTracks.AnyAsync(x => x.SurveyId == s.Id && x.AgentId == c.AgentId, ct);
                if (!hasData) _db.FieldSurveyAssignees.Remove(c);
            }
            return added;
        }

        private void Tell(FieldSurvey s, List<string> to)
        {
            if (to.Count == 0) return;
            _notifier.Notify(new NotifyJob
            {
                To = to, Except = User.AgentIdOf(), Kind = "field_survey",
                Title = "New field survey: " + s.Title,
                Body = s.DueDate != null ? $"Please finish it by {s.DueDate:d MMM}. Open the app → Field mapping." : "Open the app → Field mapping.",
                Link = $"field-survey:{s.Id}", RefId = s.Id.ToString(),
            });
        }

        public class NudgeDto { public string? AgentId { get; set; } }

        /// <summary>Tells one person how many squares of their zone (or of the area) nobody has walked yet; the app shows the nearest.</summary>
        [HttpPost("{id:guid}/nudge")]
        public async Task<IActionResult> Nudge(Guid id, [FromBody] NudgeDto d, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            var a = await _db.FieldSurveyAssignees.AsNoTracking().FirstOrDefaultAsync(x => x.SurveyId == id && x.AgentId == d.AgentId, ct);
            if (a == null) return BadRequest(new { message = "That person isn't on this survey." });
            var routes = (await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.SurveyId == id).Select(t => t.PointsJson).ToListAsync(ct)).Select(FieldSurveys.Points).ToList();
            var zone = FieldSurveys.Area(a.ZoneJson);
            var grid = FieldSurveys.Coverage(zone.Count >= 3 ? zone : FieldSurveys.Area(s.AreaJson), routes);
            var missing = grid?.Missed.Count ?? 0;
            if (missing == 0) return BadRequest(new { message = "Every square there has been walked." });
            _notifier.Notify(new NotifyJob
            {
                To = new() { a.AgentId }, Except = User.AgentIdOf(), Kind = "field_survey",
                Title = $"Still to walk: {s.Title}",
                Body = $"{missing} {(missing == 1 ? "square" : "squares")} of {(a.ZoneName ?? "the area")} ({grid!.Pct}% walked so far). Open Field mapping in the app to see the nearest one.",
                Link = $"field-survey:{s.Id}", RefId = s.Id.ToString(),
            });
            return Ok(new { missing, pct = grid.Pct });
        }

        [HttpPost("{id:guid}/close")]
        public async Task<IActionResult> Close(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            s.Status = "closed"; s.ClosedAt = DateTime.UtcNow; s.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { status = s.Status });
        }

        [HttpPost("{id:guid}/reopen")]
        public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            s.Status = "active"; s.ClosedAt = null; s.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { status = s.Status });
        }

        /// <summary>Everything about one survey for the CRM: settings, each person's progress, the routes, spots, totals and answers.</summary>
        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get(Guid id, [FromQuery] string? agent, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound(new { message = "That survey isn't here any more." });
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;
            var asg = await _db.FieldSurveyAssignees.AsNoTracking().Where(a => a.SurveyId == id).ToListAsync(ct);
            var tracks = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.SurveyId == id && (agent == null || t.AgentId == agent)).ToListAsync(ct);
            var spots = await _db.FieldSurveySpots.AsNoTracking().Where(x => x.SurveyId == id && !x.Removed && x.MergedIntoId == null && (agent == null || x.AgentId == agent)).OrderBy(x => x.TakenAt).ToListAsync(ct);
            var area = FieldSurveys.Area(s.AreaJson);
            var questions = FieldSurveys.Questions(s.QuestionsJson);
            var allTracks = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.SurveyId == id).Select(t => new { t.AgentId, t.DistanceM }).ToListAsync(ct);
            var allSpots = agent == null ? spots : await _db.FieldSurveySpots.AsNoTracking().Where(x => x.SurveyId == id && !x.Removed && x.MergedIntoId == null).ToListAsync(ct);

            // Answers: each person's, and a tally per question.
            var answered = asg.Where(a => a.AnswersJson != null).Select(a => (a.AgentId, Ans: FieldSurveys.Answers(a.AnswersJson))).ToList();
            object Tally(FieldQuestion q)
            {
                var vals = answered.Where(x => x.Ans.ContainsKey(q.Id)).Select(x => (x.AgentId, V: x.Ans[q.Id])).ToList();
                if (q.Type is "yesno" or "choice" or "multi")
                {
                    var picks = vals.SelectMany(v => v.V.ValueKind == JsonValueKind.Array ? v.V.EnumerateArray().Select(e => e.ToString()) : new[] { v.V.ToString() })
                        .Where(x => x.Length > 0).GroupBy(x => x).Select(g => new { answer = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
                    return new { q.Id, q.Text, q.Type, answers = vals.Count, counts = picks, list = (object?)null };
                }
                return new { q.Id, q.Text, q.Type, answers = vals.Count, counts = (object?)null, list = (object?)vals.Select(v => new { person = Name(v.AgentId), answer = v.V.ToString() }).ToList() };
            }

            return Ok(new
            {
                survey = new
                {
                    id = s.Id, title = s.Title, instructions = s.Instructions, status = s.Status, dueDate = s.DueDate, createdAt = s.CreatedAt, closedAt = s.ClosedAt,
                    createdBy = Name(s.CreatedBy), area, spotTypes = FieldSurveys.Strings(s.SpotTypesJson), roadTypes = FieldSurveys.Strings(s.RoadTypesJson), questions,
                },
                totals = new
                {
                    assigned = asg.Count, started = asg.Count(a => a.Status != "assigned"), submitted = asg.Count(a => a.Status == "submitted"),
                    km = Math.Round(allTracks.Sum(t => t.DistanceM) / 1000, 2), spots = allSpots.Count, photos = allSpots.Count(x => x.PhotoKey != null),
                    outsideArea = allSpots.Count(x => !FieldSurveys.Inside(area, x.Lat, x.Lng)),
                },
                people = asg.OrderBy(a => Name(a.AgentId)).Select(a => new
                {
                    agentId = a.AgentId, name = Name(a.AgentId), role = people.TryGetValue(a.AgentId, out var p) ? p.Role : null, status = a.Status,
                    startedAt = a.StartedAt, submittedAt = a.SubmittedAt, lastSyncAt = a.LastSyncAt, answered = a.AnswersJson != null,
                    zoneName = a.ZoneName, zone = a.ZoneJson == null ? null : FieldSurveys.Area(a.ZoneJson),
                    km = Math.Round(allTracks.Where(t => t.AgentId == a.AgentId).Sum(t => t.DistanceM) / 1000, 2),
                    spots = allSpots.Count(x => x.AgentId == a.AgentId),
                }),
                spotsByType = allSpots.GroupBy(x => x.Type).Select(g => new { type = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                roadKm = tracks.GroupBy(t => t.RoadType ?? "Not set").Select(g => new { roadType = g.Key, km = Math.Round(g.Sum(x => x.DistanceM) / 1000, 2) }).OrderByDescending(x => x.km),
                tracks = tracks.Select(t => new { id = t.ClientId, agentId = t.AgentId, roadType = t.RoadType, km = Math.Round(t.DistanceM / 1000, 2), points = FieldSurveys.Thin(FieldSurveys.Points(t.PointsJson)) }),
                spots = spots.Select(x => new
                {
                    id = x.Id, agentId = x.AgentId, person = Name(x.AgentId), type = x.Type, name = x.Name, roadType = x.RoadType, lat = x.Lat, lng = x.Lng,
                    accuracy = x.AccuracyM, note = x.Note, hasPhoto = x.PhotoKey != null, takenAt = x.TakenAt, inside = FieldSurveys.Inside(area, x.Lat, x.Lng),
                }),
                answers = questions.Select(Tally),
            });
        }

        /// <summary>
        /// Spots to check: every marked spot (one area, or all), with what needs a look — the same place marked twice (same
        /// type within 30 m), no photo, outside the area, no proper type — and what was already made of it.
        /// </summary>
        [HttpGet("spots/review")]
        public async Task<IActionResult> Review([FromQuery] Guid? survey, CancellationToken ct)
        {
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;
            var surveys = await _db.FieldSurveys.AsNoTracking().Select(f => new { f.Id, f.Title, f.AreaJson }).ToListAsync(ct);
            var rings = surveys.ToDictionary(f => f.Id, f => FieldSurveys.Area(f.AreaJson));
            var q = _db.FieldSurveySpots.AsNoTracking().Where(x => !x.Removed && x.MergedIntoId == null);
            if (survey != null) q = q.Where(x => x.SurveyId == survey);
            var spots = await q.OrderByDescending(x => x.TakenAt).Take(3000).ToListAsync(ct);
            // Possible duplicates: same type, within 30 m, and not both marked "different".
            var dups = new Dictionary<Guid, List<Guid>>();
            var byType = spots.GroupBy(x => x.Type.Trim().ToLowerInvariant());
            foreach (var g in byType)
            {
                var l = g.OrderBy(x => x.Lat).ToList();
                for (int i = 0; i < l.Count; i++)
                    for (int j = i + 1; j < l.Count && l[j].Lat - l[i].Lat < 0.0003; j++)
                    {
                        if (l[i].ReviewState == "distinct" && l[j].ReviewState == "distinct") continue;
                        if (FieldSurveys.MetersBetween(l[i].Lat, l[i].Lng, l[j].Lat, l[j].Lng) > 30) continue;
                        (dups.TryGetValue(l[i].Id, out var a) ? a : dups[l[i].Id] = new()).Add(l[j].Id);
                        (dups.TryGetValue(l[j].Id, out var b) ? b : dups[l[j].Id] = new()).Add(l[i].Id);
                    }
            }
            double OutM(FieldSurveySpot x)
            {
                var r = rings.TryGetValue(x.SurveyId, out var rr) ? rr : new();
                if (r.Count < 3 || FieldSurveys.Inside(r, x.Lat, x.Lng)) return 0;
                return r.Min(c => FieldSurveys.MetersBetween(x.Lat, x.Lng, c[1], c[0]));
            }
            var items = spots.Select(x =>
            {
                var outM = OutM(x);
                var needs = new List<string>();
                if (dups.ContainsKey(x.Id)) needs.Add("duplicate");
                if (x.ReviewState != "ok")
                {
                    if (x.PhotoKey == null) needs.Add("photo");
                    if (outM > 0) needs.Add("outside");
                    if (x.Type == "Other") needs.Add("type");
                }
                return new
                {
                    id = x.Id, surveyId = x.SurveyId, survey = surveys.FirstOrDefault(f => f.Id == x.SurveyId)?.Title, type = x.Type, name = x.Name, roadType = x.RoadType,
                    note = x.Note, lat = x.Lat, lng = x.Lng, accuracy = x.AccuracyM, person = Name(x.AgentId), agentId = x.AgentId, takenAt = x.TakenAt,
                    hasPhoto = x.PhotoKey != null, outsideM = (int)Math.Round(outM), reviewState = x.ReviewState, reviewedAt = x.ReviewedAt,
                    hoardingId = x.HoardingId, contactId = x.ContactId,
                    duplicates = dups.TryGetValue(x.Id, out var d) ? d : new List<Guid>(), needs,
                };
            }).ToList();
            return Ok(new
            {
                items,
                counts = new
                {
                    needs = items.Count(i => i.needs.Count > 0), duplicates = items.Count(i => i.needs.Contains("duplicate")),
                    photo = items.Count(i => i.needs.Contains("photo")), outside = items.Count(i => i.needs.Contains("outside")),
                    type = items.Count(i => i.needs.Contains("type")), all = items.Count,
                },
                areas = rings.Where(r => survey == null || r.Key == survey).Select(r => new { id = r.Key, title = surveys.First(f => f.Id == r.Key).Title, area = r.Value }),
            });
        }

        /// <summary>
        /// Do something with checked spots: approve (fine as it is), distinct (not the same place after all), merge (keep one,
        /// hide the others, keeping a photo and name if the kept one lacks them), hoarding (suggest a hoarding place at each),
        /// partner (add each as a partner lead in its nearest panchayat).
        /// </summary>
        [HttpPost("spots/act")]
        public async Task<IActionResult> Act([FromBody] FieldSpotActDto d, CancellationToken ct)
        {
            var ids = (d.Ids ?? new()).Distinct().Take(500).ToList();
            if (d.Keep != null && !ids.Contains(d.Keep.Value)) ids.Add(d.Keep.Value);
            var spots = await _db.FieldSurveySpots.Where(x => ids.Contains(x.Id) && !x.Removed && x.MergedIntoId == null).ToListAsync(ct);
            if (spots.Count == 0) return BadRequest(new { message = "Pick at least one spot." });
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;
            int done = 0, skipped = 0;
            switch (d.Action)
            {
                case "approve":
                case "distinct":
                    foreach (var x in spots) { x.ReviewState = d.Action == "approve" ? "ok" : "distinct"; x.ReviewedBy = me; x.ReviewedAt = now; done++; }
                    break;
                case "merge":
                {
                    var keep = spots.FirstOrDefault(x => x.Id == d.Keep) ?? spots.OrderBy(x => x.TakenAt).First();
                    if (spots.Count < 2) return BadRequest(new { message = "Pick at least two spots to merge." });
                    foreach (var x in spots.Where(x => x.Id != keep.Id).OrderBy(x => x.TakenAt))
                    {
                        if (keep.PhotoKey == null && x.PhotoKey != null) { keep.PhotoKey = x.PhotoKey; keep.PhotoMime = x.PhotoMime; }
                        if (string.IsNullOrWhiteSpace(keep.Name) && !string.IsNullOrWhiteSpace(x.Name)) keep.Name = x.Name;
                        if (string.IsNullOrWhiteSpace(keep.Note) && !string.IsNullOrWhiteSpace(x.Note)) keep.Note = x.Note;
                        keep.HoardingId ??= x.HoardingId; keep.ContactId ??= x.ContactId;
                        x.MergedIntoId = keep.Id; x.ReviewedBy = me; x.ReviewedAt = now; x.UpdatedAt = now;
                        done++;
                    }
                    keep.ReviewState = "ok"; keep.ReviewedBy = me; keep.ReviewedAt = now; keep.UpdatedAt = now;
                    break;
                }
                case "hoarding":
                case "partner":
                {
                    var pans = await _db.Panchayats.AsNoTracking()
                        .Select(p => new { p.PanchayatId, p.Name, p.Block, p.District, Lat = p.ManualLat ?? p.CentroidLat, Lng = p.ManualLng ?? p.CentroidLng })
                        .Where(p => p.Lat != null && p.Lng != null).ToListAsync(ct);
                    foreach (var x in spots)
                    {
                        var pan = pans.OrderBy(p => Math.Pow(p.Lat!.Value - x.Lat, 2) + Math.Pow((p.Lng!.Value - x.Lng) * Math.Cos(x.Lat * Math.PI / 180), 2)).FirstOrDefault();
                        if (d.Action == "hoarding")
                        {
                            if (x.HoardingId != null) { skipped++; continue; }
                            var type = x.Type.ToLowerInvariant();
                            var h = new Hoarding
                            {
                                ClientId = "fs-" + x.Id.ToString("N"), Place = x.Name ?? (pan != null ? $"{x.Type}, {pan.Name}" : x.Type), Landmark = x.Note?.Length > 200 ? x.Note[..200] : x.Note,
                                District = pan?.District, Block = pan?.Block, Lat = x.Lat, Lng = x.Lng, Accuracy = x.AccuracyM,
                                Kind = type.Contains("wall") ? "wall" : type.Contains("shop") || type.Contains("chemist") ? "shop" : "hoarding",
                                Status = "suggested", SuggestedBy = x.AgentId, SuggestedByName = Name(x.AgentId), AgentNote = $"From field mapping ({x.Type})",
                            };
                            _db.Hoardings.Add(h);
                            if (x.PhotoKey != null) _db.HoardingPhotos.Add(new HoardingPhoto { HoardingId = h.Id, Kind = "site", FileKey = x.PhotoKey, Mime = x.PhotoMime ?? "image/jpeg", By = x.AgentId, At = x.TakenAt });
                            x.HoardingId = h.Id;
                        }
                        else
                        {
                            if (x.ContactId != null || pan == null) { skipped++; continue; }
                            if (string.IsNullOrWhiteSpace(x.Name)) { skipped++; continue; }
                            var type = x.Type.ToLowerInvariant();
                            var role = type.Contains("chemist") || type.Contains("medic") ? "medicine_shop" : type.Contains("rmp") || type.Contains("clinic") ? "rmp_doctor"
                                : type.Contains("asha") ? "asha_worker" : type.Contains("ward") ? "ward_member" : "prominent_person";
                            var c = new OutreachContact
                            {
                                ClientId = "fs-" + x.Id.ToString("N"), DeviceId = "crm", AgentId = x.AgentId, PanchayatId = pan.PanchayatId, Role = role,
                                Profession = role == "prominent_person" ? x.Type : null, Name = x.Name!.Trim(), Latitude = x.Lat, Longitude = x.Lng,
                                Status = "Lead", Comments = x.Note, CreatedAt = x.TakenAt,
                            };
                            _db.Contacts.Add(c);
                            x.ContactId = c.Id;
                        }
                        x.ReviewState = "ok"; x.ReviewedBy = me; x.ReviewedAt = now; x.UpdatedAt = now;
                        done++;
                    }
                    break;
                }
                default: return BadRequest(new { message = "Unknown action." });
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { done, skipped });
        }

        /// <summary>Correct a spot from the office: its type, name, note, or where its pin is.</summary>
        [HttpPut("spots/{spotId:guid}")]
        public async Task<IActionResult> EditSpot(Guid spotId, [FromBody] FieldSpotEditDto d, CancellationToken ct)
        {
            var x = await _db.FieldSurveySpots.FirstOrDefaultAsync(s => s.Id == spotId, ct);
            if (x == null) return NotFound(new { message = "That spot isn't here any more." });
            static string? Clip(string? v, int n) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length > n ? v.Trim()[..n] : v.Trim();
            if (d.Type != null) x.Type = Clip(d.Type, 60) ?? x.Type;
            if (d.Name != null) x.Name = Clip(d.Name, 120);
            if (d.Note != null) x.Note = Clip(d.Note, 1000);
            if (d.Lat is >= -90 and <= 90 && d.Lng is >= -180 and <= 180) { x.Lat = Math.Round(d.Lat.Value, 6); x.Lng = Math.Round(d.Lng.Value, 6); }
            x.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpGet("spots/{spotId:guid}/photo")]
        public async Task<IActionResult> Photo(Guid spotId, CancellationToken ct)
        {
            var x = await _db.FieldSurveySpots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == spotId, ct);
            if (x?.PhotoKey == null) return NotFound(new { message = "No photo for this spot." });
            var f = await _files.OpenAsync(x.PhotoKey, ct);
            if (f == null) return NotFound(new { message = "The photo is no longer in storage." });
            return File(f.Value.Content, f.Value.ContentType);
        }

        [HttpGet("{id:guid}/export.csv")]
        public async Task<IActionResult> Export(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound();
            var people = await PeopleAsync(ct);
            var spots = await _db.FieldSurveySpots.AsNoTracking().Where(x => x.SurveyId == id && !x.Removed && x.MergedIntoId == null).OrderBy(x => x.TakenAt).ToListAsync(ct);
            static string Csv(string? v)
            {
                v ??= "";
                if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
                return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
            }
            var sb = new StringBuilder("Type,Name,Road type,Latitude,Longitude,Accuracy (m),Note,Marked by,Marked at (IST),Photo,Google Maps\n");
            foreach (var x in spots)
                sb.Append(Csv(x.Type)).Append(',').Append(Csv(x.Name)).Append(',').Append(Csv(x.RoadType)).Append(',')
                  .Append(x.Lat.ToString("0.000000", CultureInfo.InvariantCulture)).Append(',').Append(x.Lng.ToString("0.000000", CultureInfo.InvariantCulture)).Append(',')
                  .Append(x.AccuracyM?.ToString("0", CultureInfo.InvariantCulture) ?? "").Append(',').Append(Csv(x.Note)).Append(',')
                  .Append(Csv(people.TryGetValue(x.AgentId, out var p) ? p.Name : x.AgentId)).Append(',')
                  .Append((x.TakenAt + IstClock.Offset).ToString("yyyy-MM-dd HH:mm")).Append(',').Append(x.PhotoKey != null ? "yes" : "").Append(',')
                  .Append($"https://maps.google.com/?q={x.Lat.ToString(CultureInfo.InvariantCulture)},{x.Lng.ToString(CultureInfo.InvariantCulture)}").Append('\n');
            var name = new string(s.Title.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"field-survey-{name}-spots.csv");
        }

        /// <summary>Routes and spots as GeoJSON, to open in Google Earth, QGIS or geojson.io.</summary>
        [HttpGet("{id:guid}/export.geojson")]
        public async Task<IActionResult> ExportGeo(Guid id, CancellationToken ct)
        {
            var s = await _db.FieldSurveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound();
            var people = await PeopleAsync(ct);
            string Name(string a) => people.TryGetValue(a, out var p) ? p.Name : a;
            var tracks = await _db.FieldSurveyTracks.AsNoTracking().Where(t => t.SurveyId == id).ToListAsync(ct);
            var spots = await _db.FieldSurveySpots.AsNoTracking().Where(x => x.SurveyId == id && !x.Removed && x.MergedIntoId == null).ToListAsync(ct);
            var area = FieldSurveys.Area(s.AreaJson);
            var features = new List<object>();
            if (area.Count >= 3)
                features.Add(new { type = "Feature", properties = new { kind = "area", name = s.Title }, geometry = new { type = "Polygon", coordinates = new[] { area.Append(area[0]).ToList() } } });
            foreach (var t in tracks)
            {
                var pts = FieldSurveys.Points(t.PointsJson);
                if (pts.Count < 2) continue;
                features.Add(new { type = "Feature", properties = new { kind = "route", roadType = t.RoadType, person = Name(t.AgentId), km = Math.Round(t.DistanceM / 1000, 3) },
                    geometry = new { type = "LineString", coordinates = pts.Select(p => new[] { p[1], p[0] }) } });
            }
            foreach (var x in spots)
                features.Add(new { type = "Feature", properties = new { kind = "spot", spotType = x.Type, name = x.Name, roadType = x.RoadType, note = x.Note, person = Name(x.AgentId), at = x.TakenAt },
                    geometry = new { type = "Point", coordinates = new[] { x.Lng, x.Lat } } });
            var json = JsonSerializer.Serialize(new { type = "FeatureCollection", features });
            return File(Encoding.UTF8.GetBytes(json), "application/geo+json", "field-survey.geojson");
        }
    }
}
