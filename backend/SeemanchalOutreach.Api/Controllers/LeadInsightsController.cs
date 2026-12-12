using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;

namespace SeemanchalOutreach.Api.Controllers
{
    /// <summary>
    /// Leads → Conversion &amp; learnings: what happened to every lead (contacted, booked, came, admitted, lost), by source and by
    /// the person handling it, how fast the first reply was, and Vita's weekly read of what worked and what to change.
    /// </summary>
    [ApiController]
    [Route("api/v1/leads/insights")]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    public class LeadInsightsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IAppSettings _settings;

        public LeadInsightsController(IMarketingDbContext db, IAppSettings settings)
        {
            _db = db;
            _settings = settings;
        }

        private static readonly string[] Booked = { "appointment", "arrived", "admitted" };
        private static readonly string[] Came = { "arrived", "admitted" };
        private const string LearningsKey = "leads.learnings";

        private static double? Median(List<double> xs)
        {
            if (xs.Count == 0) return null;
            xs.Sort();
            return xs.Count % 2 == 1 ? xs[xs.Count / 2] : (xs[xs.Count / 2 - 1] + xs[xs.Count / 2]) / 2;
        }

        [HttpGet]
        public async Task<IActionResult> Get([FromQuery] int days = 30, [FromQuery] string? source = null, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 365);
            var from = DateTime.UtcNow.AddDays(-days);
            var q = _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= from);
            if (!string.IsNullOrWhiteSpace(source)) q = q.Where(l => l.Source == source);
            var rows = await q.Select(l => new { l.Id, l.Source, l.Status, l.OwnerId, l.CreatedAt, l.FirstResponseAt, l.LostReason }).ToListAsync(ct);

            bool Contacted(string status, DateTime? first) => first != null || status != "new";
            double? Mins(DateTime created, DateTime? first) => first == null ? null : Math.Max(0, (first.Value - created).TotalMinutes);

            var funnel = new[]
            {
                new { stage = "Leads", n = rows.Count },
                new { stage = "Contacted", n = rows.Count(r => Contacted(r.Status, r.FirstResponseAt)) },
                new { stage = "Appointment", n = rows.Count(r => Booked.Contains(r.Status)) },
                new { stage = "Came (OPD / camp)", n = rows.Count(r => Came.Contains(r.Status)) },
                new { stage = "Admitted", n = rows.Count(r => r.Status == "admitted") },
            };

            var replies = rows.Select(r => Mins(r.CreatedAt, r.FirstResponseAt)).Where(m => m != null).Select(m => m!.Value).ToList();
            var fast = rows.Where(r => Mins(r.CreatedAt, r.FirstResponseAt) is { } m && m <= 15).ToList();
            var slow = rows.Where(r => Mins(r.CreatedAt, r.FirstResponseAt) is { } m && m > 15).ToList();
            double Rate<T>(List<T> xs, Func<T, bool> ok) => xs.Count == 0 ? 0 : (double)xs.Count(ok) / xs.Count;

            var bySource = rows.GroupBy(r => r.Source).Select(g => new
            {
                source = g.Key, label = LeadInbox.SourceLabel(g.Key), leads = g.Count(),
                contacted = g.Count(r => Contacted(r.Status, r.FirstResponseAt)),
                booked = g.Count(r => Booked.Contains(r.Status)), came = g.Count(r => Came.Contains(r.Status)), admitted = g.Count(r => r.Status == "admitted"),
                lost = g.Count(r => r.Status == "lost"),
            }).OrderByDescending(x => x.leads).ToList();

            var ownerIds = rows.Where(r => r.OwnerId != null).Select(r => r.OwnerId!).Distinct().ToList();
            var names = ownerIds.Count == 0 ? new Dictionary<string, string>() : await _db.Agents.AsNoTracking().Where(a => ownerIds.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
            var byOwner = rows.GroupBy(r => r.OwnerId ?? "").Select(g => new
            {
                owner = g.Key, name = g.Key == "" ? "Nobody yet" : names.GetValueOrDefault(g.Key) ?? g.Key, leads = g.Count(),
                firstReplyMins = Median(g.Select(r => Mins(r.CreatedAt, r.FirstResponseAt)).Where(m => m != null).Select(m => m!.Value).ToList()),
                booked = g.Count(r => Booked.Contains(r.Status)), came = g.Count(r => Came.Contains(r.Status)), lost = g.Count(r => r.Status == "lost"),
            }).OrderByDescending(x => x.leads).ToList();

            var lostReasons = rows.Where(r => r.Status == "lost").GroupBy(r => string.IsNullOrWhiteSpace(r.LostReason) ? "No reason written" : r.LostReason!.Trim())
                .Select(g => new { reason = g.Key, n = g.Count() }).OrderByDescending(x => x.n).Take(12).ToList();

            return Ok(new
            {
                days, from, funnel, bySource, byOwner, lostReasons,
                firstReplyMedianMins = Median(replies),
                fastBookRate = Rate(fast, r => Booked.Contains(r.Status)),
                slowBookRate = Rate(slow, r => Booked.Contains(r.Status)),
                learnings = Saved(),
            });
        }

        private JsonNode? Saved()
        {
            var raw = _settings.Get(LearningsKey);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try { return JsonNode.Parse(raw); } catch (JsonException) { return null; }
        }

        /// <summary>
        /// Vita reads the last weeks' leads (booked, came and lost ones, with their chats, names and numbers taken out) and writes
        /// what worked, why leads were lost and what to change. Saved for everyone; written again on request.
        /// </summary>
        [HttpPost("learnings")]
        public async Task<IActionResult> Learnings([FromServices] GroqClient groq, [FromServices] ChatAiService ai, [FromQuery] int days = 30, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 7, 120);
            var from = DateTime.UtcNow.AddDays(-days);
            var leads = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= from && l.Status != "new")
                .OrderByDescending(l => l.LastActivityAt).Take(120)
                .Select(l => new { l.Id, l.Phone, l.Source, l.SourceRef, l.Status, l.LostReason, l.CreatedAt, l.FirstResponseAt }).ToListAsync(ct);
            if (leads.Count < 3) return BadRequest(new { message = "Not enough leads yet in this period for Vita to learn from." });
            var picked = leads.Where(l => Booked.Contains(l.Status)).Take(30).Concat(leads.Where(l => l.Status == "lost").Take(30))
                .Concat(leads.Where(l => l.Status == "contacted").Take(20)).ToList();
            var phones = picked.Select(l => l.Phone).ToList();
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => phones.Contains(m.Phone) && m.Status != "blocked" && m.Source != "broadcast")
                .OrderBy(m => m.CreatedAt).Select(m => new { m.Phone, m.Direction, m.Text, m.CreatedAt }).ToListAsync(ct);
            var red = await ai.RedactorAsync(ct);
            var cases = new List<string>();
            var keys = new Dictionary<string, (Guid Id, string Phone)>();
            var i = 0;
            foreach (var l in picked)
            {
                i++;
                var key = "L" + i;
                keys[key] = (l.Id, l.Phone);
                var lines = msgs.Where(m => m.Phone == l.Phone).TakeLast(10)
                    .Select(m => (m.Direction == "in" ? "Person: " : "Hospital: ") + red.Hide(m.Text.Length > 220 ? m.Text[..220] : m.Text));
                var reply = l.FirstResponseAt == null ? "no reply" : $"first reply after {Math.Round((l.FirstResponseAt.Value - l.CreatedAt).TotalMinutes)} min";
                cases.Add($"[{key}] source: {LeadInbox.SourceLabel(l.Source)}{(l.SourceRef != null ? " (" + red.Hide(l.SourceRef) + ")" : "")}; outcome: {LeadInbox.StatusLabel(l.Status)}" +
                    $"{(l.Status == "lost" && !string.IsNullOrWhiteSpace(l.LostReason) ? "; reason given: " + red.Hide(l.LostReason!) : "")}; {reply}\n  " + string.Join("\n  ", lines));
            }
            var system = "You coach the patient-enquiry desk of a hospital in Purnia, Bihar, India, whose brand is the urologist Dr Md Taquedis Noori. " +
                "You get recent leads (people who wrote in) with their outcome and the chat. Find patterns: what the desk did that led to bookings and visits, " +
                "why leads were lost, and three to five concrete changes for next week (wording, speed, follow-up, information to give). Be specific and practical, " +
                "in simple English. " + Redactor.Rule + " Do not copy hidden tokens into your points. Each point must cite the case keys (like L3) it comes from. Never give medical advice. Never name or describe a patient.";
            var item = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["point"] = new JsonObject { ["type"] = "string" }, ["cases"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["maxItems"] = 6 } },
                ["required"] = new JsonArray("point", "cases"),
                ["additionalProperties"] = false,
            };
            JsonObject List(int max) => new() { ["type"] = "array", ["items"] = item.DeepClone(), ["maxItems"] = max };
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["worked"] = List(5), ["lost"] = List(5), ["change"] = List(5) },
                ["required"] = new JsonArray("worked", "lost", "change"),
                ["additionalProperties"] = false,
            };
            var messages = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = string.Join("\n\n", cases) },
            };
            JsonObject result;
            try
            {
                var format = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "lead_learnings", ["schema"] = schema } };
                var (msg, _) = await groq.ChatAsync(messages, null, format, ct, temperature: 0.2, reasoningEffort: "medium", maxPromptChars: 30000);
                var content = msg["content"]?.ToString() ?? "";
                var a = content.IndexOf('{'); var b = content.LastIndexOf('}');
                if (a < 0 || b <= a) return StatusCode(502, new { message = "Vita's answer couldn't be read. Try again." });
                result = JsonNode.Parse(content[a..(b + 1)])!.AsObject();
            }
            catch (AnalystUnavailableException e) { return StatusCode(503, new { message = e.Message }); }
            catch (JsonException) { return StatusCode(502, new { message = "Vita's answer couldn't be read. Try again." }); }
            catch (System.Net.Http.HttpRequestException) { return StatusCode(502, new { message = "Couldn't reach Vita just now. Try again." }); }

            // Case keys become links to the chats they came from.
            JsonArray Points(string name)
            {
                var outArr = new JsonArray();
                foreach (var p in result[name] as JsonArray ?? new JsonArray())
                {
                    var refs = new JsonArray();
                    foreach (var c in p?["cases"] as JsonArray ?? new JsonArray())
                        if (c?.ToString() is { } k && keys.TryGetValue(k.Trim(), out var v)) refs.Add(new JsonObject { ["leadId"] = v.Id.ToString(), ["phone"] = v.Phone });
                    outArr.Add(new JsonObject { ["point"] = p?["point"]?.ToString() ?? "", ["chats"] = refs });
                }
                return outArr;
            }
            var saved = new JsonObject
            {
                ["at"] = DateTime.UtcNow, ["days"] = days, ["leads"] = picked.Count,
                ["worked"] = Points("worked"), ["lost"] = Points("lost"), ["change"] = Points("change"),
            };
            await _settings.SetAsync(new Dictionary<string, string?> { [LearningsKey] = saved.ToJsonString() }, WhatsAppConfig.SecretKeys.ToList(), User.AgentIdOf(), ct);
            return Ok(saved);
        }
    }
}
