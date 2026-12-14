using System;
using System.Linq;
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
    public class SeoReviewRequestDto { public Guid LeadId { get; set; } }

    /// <summary>SEO → Google listing: Dr Noori's Business Profile item by item, review figures, and review requests after a visit.</summary>
    [ApiController]
    [Authorize]
    [PageAccess(Pages.Website, Pages.WebsiteReview, Pages.WebsitePublish, Pages.WebsiteDevelop)]
    [Route("api/v1/seo/listing")]
    public class SeoListingController : ControllerBase
    {
        public const string Doctor = "डॉ. मोहम्मद तक़दीस नूरी";
        private readonly SeoListing _listing;
        private readonly IMarketingDbContext _db;
        public SeoListingController(SeoListing listing, IMarketingDbContext db) { _listing = listing; _db = db; }

        [HttpGet]
        public async Task<IActionResult> Get([FromServices] WhatsAppOutbox outbox, [FromServices] IWhatsAppSender wa, [FromServices] SeoListingEdits edits, CancellationToken ct)
        {
            var s = _listing.Read();
            var checks = SeoListing.Checks(s, await _listing.ReplyRateAsync(ct));
            var (score, measured) = SeoListing.Score(checks);
            return Ok(new
            {
                snapshot = s, checks, score, measured, reviews = await _listing.ReviewStatsAsync(ct),
                reviewTemplate = outbox.Config.Template("review_request"), whatsappReady = wa.IsConfigured,
                requests = await CandidatesAsync(ct),
                edits = edits.All().Take(30), topics = await edits.TopicsAsync(ct), compare = await edits.CompareAsync(ct),
            });
        }

        [HttpPost("refresh")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> Refresh(CancellationToken ct)
        {
            if (_listing.Read().At is DateTime at && at > DateTime.UtcNow.AddMinutes(-10))
                return BadRequest(new { message = "The listing was read less than 10 minutes ago." });
            var s = await _listing.RefreshAsync(User.AgentIdOf() ?? "admin", ct);
            if (s.Error != null) return BadRequest(new { message = s.Error });
            return Ok(new { at = s.At, problems = s.PartErrors.Values });
        }

        /// <summary>Proposes a change to the listing (description, website, hours or services); nothing changes on Google until a person applies it.</summary>
        [HttpPost("edits")]
        [PageAccess(Pages.Website)]
        public async Task<IActionResult> Propose([FromBody] ListingEdit dto, [FromServices] SeoListingEdits edits, CancellationToken ct)
        {
            var (e, err) = await edits.ProposeAsync(dto, User.AgentIdOf() ?? "admin", ct);
            return err != null ? BadRequest(new { message = err }) : Ok(e);
        }

        /// <summary>Sends a proposed change to Google. Only people who can publish the website (Dr Noori, admins).</summary>
        [HttpPost("edits/{id:guid}/apply")]
        [PageAccess(Pages.WebsitePublish)]
        public async Task<IActionResult> Apply(Guid id, [FromServices] SeoListingEdits edits, CancellationToken ct)
        {
            var err = await edits.ApplyAsync(id, User.AgentIdOf() ?? "admin", ct);
            return err != null ? BadRequest(new { message = err }) : Ok(new { ok = true });
        }

        [HttpPost("edits/{id:guid}/reject")]
        [PageAccess(Pages.WebsitePublish)]
        public async Task<IActionResult> Reject(Guid id, [FromServices] SeoListingEdits edits, CancellationToken ct)
        {
            var err = await edits.RejectAsync(id, User.AgentIdOf() ?? "admin", ct);
            return err != null ? BadRequest(new { message = err }) : Ok(new { ok = true });
        }

        /// <summary>People who came to the hospital in the last 30 days, and whether they were already asked for a review.</summary>
        private async Task<object> CandidatesAsync(CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-30);
            var leads = await _db.Leads.AsNoTracking().Where(l => (l.Status == "arrived" || l.Status == "admitted") && l.LastActivityAt >= since && !l.OptOut)
                .OrderByDescending(l => l.LastActivityAt).Take(100).Select(l => new { l.Id, l.Name, l.Phone, l.Status, l.Department, l.LastActivityAt }).ToListAsync(ct);
            var phones = leads.Select(l => l.Phone).ToList();
            var asked = await _db.WaMessages.AsNoTracking().Where(m => m.Source == "review_request" && phones.Contains(m.Phone) && (m.Status != "failed" && m.Status != "blocked"))
                .GroupBy(m => m.Phone).Select(g => new { Phone = g.Key, At = g.Max(m => m.CreatedAt) }).ToListAsync(ct);
            var byPhone = asked.ToDictionary(a => a.Phone, a => a.At);
            return leads.Select(l => new
            {
                id = l.Id, name = l.Name, phone = l.Phone.Length > 4 ? "••••" + l.Phone[^4..] : l.Phone, status = l.Status, department = l.Department,
                visitAt = l.LastActivityAt, askedAt = byPhone.TryGetValue(l.Phone, out var at) ? at : (DateTime?)null,
            });
        }

        /// <summary>
        /// Sends the approved review-request template to one person who came for a visit. Once per person; never in bulk,
        /// so it can't be used to ask only happy patients (Google's rules) or to flood people.
        /// </summary>
        [HttpPost("review-request")]
        [PageAccess(Pages.WhatsApp)]
        public async Task<IActionResult> ReviewRequest([FromBody] SeoReviewRequestDto dto, [FromServices] WhatsAppOutbox outbox, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == dto.LeadId, ct);
            if (l == null) return NotFound();
            if (l.OptOut) return BadRequest(new { message = "They asked not to get WhatsApp messages." });
            if (l.Status is not ("arrived" or "admitted")) return BadRequest(new { message = "Ask only people who came for a visit (status Arrived or Admitted)." });
            var link = _listing.Read().ReviewUri;
            if (string.IsNullOrEmpty(link)) return BadRequest(new { message = "Google hasn't given a review link yet. Press Read the listing now." });
            var cfg = outbox.Config;
            var template = cfg.Template("review_request");
            if (template == null) return BadRequest(new { message = "No review-request template is chosen yet (WhatsApp → Account setup)." });
            if (await _db.WaMessages.AnyAsync(m => m.Phone == l.Phone && m.Source == "review_request" && m.Status != "failed" && m.Status != "blocked", ct))
                return BadRequest(new { message = "This person was already asked for a review." });

            var first = l.Name.StartsWith("+") ? "" : l.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var me = User.AgentIdOf() ?? "admin";
            var msg = await outbox.SendUseAsync(l.Phone, "review_request", "hi", new[] { first.Length > 0 ? first : "जी", Doctor, link },
                $"Review request ({template}) sent to {(first.Length > 0 ? first : "them")}", "review_request", me, l.Id, null, ct);
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the message." });
            return Ok(new { ok = true, at = msg.CreatedAt });
        }
    }
}
