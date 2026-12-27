using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Api.Services;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Controllers
{
    public class AbhaDto { public string? Number { get; set; } public string? Address { get; set; } public bool Consent { get; set; } }

    public class NewLeadDto
    {
        public string Name { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string? Source { get; set; }
        public string? SourceRef { get; set; }
        public string? PartnerClientId { get; set; }
        public string? Department { get; set; }
        public string? Note { get; set; }
        public bool AssignToMe { get; set; } = true;
        /// <summary>The answer to "How did you hear about us?" (a key of Attribution.Heard).</summary>
        public string? Heard { get; set; }
        /// <summary>A code they remember, off a poster or a reel.</summary>
        public string? HeardCode { get; set; }
        public string? HeardDetail { get; set; }
    }

    public class LeadHeardDto
    {
        public string Heard { get; set; } = string.Empty;
        public string? Code { get; set; }
        public string? Detail { get; set; }
    }

    public class UpdateLeadDto
    {
        public string? Name { get; set; }
        public string? Status { get; set; }
        public string? LostReason { get; set; }
        /// <summary>"" to leave it unassigned.</summary>
        public string? OwnerId { get; set; }
        public string? Department { get; set; }
        public string? PartnerClientId { get; set; }
    }

    public class LeadVisitDto
    {
        /// <summary>yyyy-MM-dd; empty clears the visit day.</summary>
        public string? Date { get; set; }
        /// <summary>HH:mm, optional.</summary>
        public string? Time { get; set; }
    }

    public class LeadNoteDto
    {
        public string Text { get; set; } = string.Empty;
        /// <summary>note | call</summary>
        public string? Kind { get; set; }
    }

    public class LeadMessageDto
    {
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>
    /// The leads inbox: everyone who might become a patient, from WhatsApp, partner QR codes, camps, ads and calls,
    /// with the WhatsApp conversation, an owner, a status and how fast the desk replied.
    /// </summary>
    [ApiController]
    [Route("api/v1/leads")]
    [Authorize]
    [PageAccess(Pages.Desk, Pages.WhatsApp)]
    public class LeadsController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IWhatsAppSender _wa;
        private readonly IConfiguration _config;
        private readonly INotifier _notifier;
        private readonly ILiveEvents _live;
        private readonly IPermissionService _perms;
        private readonly IAppSettings _settings;

        public LeadsController(IMarketingDbContext db, IWhatsAppSender wa, IConfiguration config, INotifier notifier, ILiveEvents live, IPermissionService perms, IAppSettings settings)
        {
            _settings = settings;
            _db = db;
            _wa = wa;
            _config = config;
            _notifier = notifier;
            _live = live;
            _perms = perms;
        }

        /// <summary>A lead counts as waiting too long when it's still New this many minutes after it came in.</summary>
        public const int DefaultReplyTargetMinutes = 15;
        private int ReplyTargetMinutes => Math.Clamp(WaAutomation.Load(_settings).ReplyTargetMinutes, 1, 24 * 60);

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? source, [FromQuery] string? q,
            [FromQuery] bool mine = false, [FromQuery] bool unassigned = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 30,
            [FromQuery] string? period = null, [FromQuery] string? from = null, [FromQuery] string? to = null, CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var me = User.AgentIdOf();

            var all = _db.Leads.AsNoTracking().AsQueryable();
            if (mine) all = all.Where(l => l.OwnerId == me);
            if (unassigned) all = all.Where(l => l.OwnerId == null);
            if (!string.IsNullOrWhiteSpace(source)) all = all.Where(l => l.Source == source);
            // Only the leads that came in during a period (Today, This week…), when one is asked for.
            if (!string.IsNullOrWhiteSpace(period))
            {
                var pr = LeadPeriod.Resolve(period, from, to);
                all = all.Where(l => l.CreatedAt >= pr.FromUtc && l.CreatedAt < pr.ToUtc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim().ToLower();
                var digits = new string(s.Where(char.IsDigit).ToArray());
                all = all.Where(l => l.Name.ToLower().Contains(s) || (digits.Length >= 4 && l.Phone.Contains(digits))
                    || (l.SourceRef != null && l.SourceRef.ToLower().Contains(s)) || (l.Department != null && l.Department.ToLower().Contains(s)));
            }

            // Counts per status for the tabs (before the status filter).
            var counts = await all.GroupBy(l => l.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
            var waitingSince = DateTime.UtcNow.AddMinutes(-ReplyTargetMinutes);
            var overdue = await all.CountAsync(l => l.Status == "new" && l.FirstResponseAt == null && l.CreatedAt < waitingSince, ct);
            var unread = await all.Where(l => l.Unread > 0).CountAsync(ct);

            var list = all;
            if (status == "open") list = list.Where(l => LeadInbox.Open.Contains(l.Status));
            else if (!string.IsNullOrWhiteSpace(status)) list = list.Where(l => l.Status == status);

            var total = await list.CountAsync(ct);
            var rows = await list.OrderByDescending(l => l.Unread > 0).ThenByDescending(l => l.LastActivityAt)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

            var names = await NamesAsync(rows.Select(r => r.OwnerId), ct);
            var partners = await PartnersAsync(rows.Select(r => r.PartnerClientId), ct);

            return Ok(new
            {
                items = rows.Select(l => Row(l, names, partners)),
                total, page, pageSize,
                counts, overdue, unread,
                replyTargetMinutes = ReplyTargetMinutes,
                whatsappConfigured = _wa.IsConfigured,
            });
        }

        /// <summary>Headline numbers for the top of the page: this month's leads by source and how many became patients.</summary>
        [HttpGet("summary")]
        public async Task<IActionResult> Summary([FromQuery] string? period, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
        {
            var pr = LeadPeriod.Resolve(period, from, to);
            var today = IstClock.TodayStartUtc;
            var month = await _db.Leads.AsNoTracking().Where(l => l.CreatedAt >= pr.FromUtc && l.CreatedAt < pr.ToUtc)
                .Select(l => new { l.Source, l.Status, l.CreatedAt, l.FirstResponseAt }).ToListAsync(ct);
            var responded = month.Where(l => l.FirstResponseAt != null).Select(l => (l.FirstResponseAt!.Value - l.CreatedAt).TotalMinutes).OrderBy(x => x).ToList();
            double? median = responded.Count == 0 ? null : Math.Round(responded[responded.Count / 2]);
            return Ok(new
            {
                today = await _db.Leads.AsNoTracking().CountAsync(l => l.CreatedAt >= today, ct),
                month = month.Count,
                period = pr.View,
                booked = month.Count(l => l.Status is "appointment" or "arrived" or "admitted"),
                arrived = month.Count(l => l.Status is "arrived" or "admitted"),
                admitted = month.Count(l => l.Status == "admitted"),
                medianReplyMinutes = median,
                bySource = month.GroupBy(l => l.Source).Select(g => new
                {
                    source = g.Key, label = LeadInbox.SourceLabel(g.Key), n = g.Count(),
                    arrived = g.Count(x => x.Status is "arrived" or "admitted"),
                }).OrderByDescending(x => x.n),
            });
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            var l = await _db.Leads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var acts = await _db.LeadActivities.AsNoTracking().Where(a => a.LeadId == id).OrderBy(a => a.CreatedAt).Take(500).ToListAsync(ct);
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.LeadId == id || (m.LeadId == null && m.Phone == l.Phone))
                .OrderByDescending(m => m.CreatedAt).Take(300).ToListAsync(ct);
            msgs.Reverse();
            var names = await NamesAsync(acts.Select(a => a.By).Concat(msgs.Select(m => m.SentBy)).Append(l.OwnerId), ct);
            var partners = await PartnersAsync(new[] { l.PartnerClientId }, ct);
            var partner = l.PartnerClientId != null
                ? await _db.Contacts.AsNoTracking().Where(c => c.ClientId == l.PartnerClientId)
                    .Select(c => new { clientId = c.ClientId, c.Name, c.Role, c.Phone, c.PanchayatId, c.ReferralCode }).FirstOrDefaultAsync(ct)
                : null;
            var referral = await _db.Referrals.AsNoTracking().Where(r => r.ClientId == "lead-" + id.ToString())
                .Select(r => new { r.ClientId, r.Status }).FirstOrDefaultAsync(ct);

            var timeline = acts.Select(a => new TimelineItem
            {
                Id = a.Id, At = a.CreatedAt, Type = "activity", Kind = a.Kind, Text = a.Text, By = a.By, ByName = a.By != null && names.TryGetValue(a.By, out var n) ? n : null,
            }).Concat(msgs.Select(m => new TimelineItem
            {
                Id = m.Id, At = m.CreatedAt, Type = "message", Kind = m.Direction, MsgType = m.Type, Text = m.Text, Status = m.Status, Error = m.Error,
                By = m.SentBy, ByName = m.SentBy != null && names.TryGetValue(m.SentBy, out var n2) ? n2 : null,
                Media = LeadInbox.MediaOf(m) is { } md ? new TimelineMedia { Mime = md.Mime, File = md.File } : null,
            })).OrderBy(x => x.At).ToList();

            // Where they came from, first touch first (see Attribution).
            var touchRows = await _db.LeadTouches.AsNoTracking().Where(t => t.LeadId == id).OrderBy(t => t.At).Take(30).ToListAsync(ct);
            var touchLinkIds = touchRows.Where(t => t.LinkId != null).Select(t => t.LinkId!.Value).Distinct().ToList();
            var touchLinks = await _db.TrackedLinks.AsNoTracking().Where(x => touchLinkIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => new { x.Name, x.Kind, x.Code }, ct);
            var touchBcIds = touchRows.Where(t => t.BroadcastId != null).Select(t => t.BroadcastId!.Value).Distinct().ToList();
            var touchBcs = await _db.Broadcasts.AsNoTracking().Where(b => touchBcIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Title, ct);
            var touches = touchRows.Select(t => new
            {
                at = t.At, channel = t.Channel, kind = t.Kind, first = t.IsFirst,
                content = t.LinkId != null && touchLinks.TryGetValue(t.LinkId.Value, out var c) ? c.Name : null,
                contentKind = t.LinkId != null && touchLinks.TryGetValue(t.LinkId.Value, out var c2) ? c2.Kind : null,
                code = t.LinkId != null && touchLinks.TryGetValue(t.LinkId.Value, out var c3) ? c3.Code : null,
                broadcast = t.BroadcastId != null ? touchBcs.GetValueOrDefault(t.BroadcastId.Value) : null,
                @ref = t.Ref,
                detail = t.Detail,
                heard = t.Kind == "asked" ? Attribution.HeardLabel(t.Ref) : null,
            });
            var asked = touchRows.Any(t => t.Kind == "asked");

            return Ok(new
            {
                lead = Row(l, names, partners),
                partner,
                referral,
                timeline,
                touches,
                askHeard = !asked && Attribution.ShouldAsk(l),
                heardOptions = Attribution.Heard.Select(h => new { key = h.Key, label = h.Label }),
                windowOpen = LeadInbox.WindowOpen(l),
                windowClosesAt = l.LastInboundAt?.AddHours(24),
                whatsappConfigured = _wa.IsConfigured,
                templateReady = _wa.IsConfigured && LeadInbox.Wa(_settings, _config).Template("lead_followup") != null,
            });
        }

        public class TimelineItem
        {
            public Guid Id { get; set; }
            public DateTime At { get; set; }
            public string Type { get; set; } = "";
            public string Kind { get; set; } = "";
            public string? MsgType { get; set; }
            public string Text { get; set; } = "";
            public string? Status { get; set; }
            public string? Error { get; set; }
            public string? By { get; set; }
            public string? ByName { get; set; }
            /// <summary>A photo or file they sent that the inbox can open (GET api/v1/whatsapp/messages/{id}/media).</summary>
            public TimelineMedia? Media { get; set; }
        }

        public class TimelineMedia
        {
            public string? Mime { get; set; }
            public string? File { get; set; }
        }

        /// <summary>Someone called the desk, walked in, or a field agent passed on a name. One lead per phone number.</summary>
        [HttpPost]
        public async Task<IActionResult> Create([FromBody] NewLeadDto dto, CancellationToken ct)
        {
            var phone = LeadInbox.NormalizePhone(dto.Phone);
            if (phone == null) return BadRequest(new { message = "Enter a 10-digit mobile number." });
            var name = (dto.Name ?? "").Trim();
            if (name.Length == 0) return BadRequest(new { message = "Enter the person's name." });
            var source = LeadInbox.Sources.Contains(dto.Source ?? "") ? dto.Source! : "desk";
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;

            string? partnerId = null;
            if (!string.IsNullOrWhiteSpace(dto.PartnerClientId))
                partnerId = await _db.Contacts.Where(c => c.ClientId == dto.PartnerClientId).Select(c => c.ClientId).FirstOrDefaultAsync(ct);

            var existing = await _db.Leads.FirstOrDefaultAsync(l => l.Phone == phone, ct);
            if (existing != null)
            {
                // Same person again: note it on their lead instead of making a second one.
                var text = $"Came in again ({LeadInbox.SourceLabel(source)})" + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $": {dto.Note!.Trim()}");
                _db.LeadActivities.Add(new LeadActivity { LeadId = existing.Id, Kind = "note", Text = text, By = me, CreatedAt = now });
                if (!LeadInbox.Open.Contains(existing.Status))
                {
                    _db.LeadActivities.Add(new LeadActivity { LeadId = existing.Id, Kind = "reopened", Text = "Back to New.", By = me, CreatedAt = now.AddMilliseconds(1) });
                    existing.Status = "new";
                    existing.ClosedAt = null;
                }
                existing.PartnerClientId ??= partnerId;
                existing.Department ??= string.IsNullOrWhiteSpace(dto.Department) ? null : dto.Department.Trim();
                existing.LastActivityAt = now;
                if (Attribution.HeardLabel(dto.Heard) != null) await Attribution.AskedAsync(_db, existing, dto.Heard!, dto.HeardCode, dto.HeardDetail, ct);
                await _db.SaveChangesAsync(ct);
                return Ok(new { id = existing.Id, existed = true });
            }

            var lead = new Lead
            {
                Name = name, Phone = phone, Source = source,
                SourceRef = string.IsNullOrWhiteSpace(dto.SourceRef) ? null : dto.SourceRef.Trim(),
                PartnerClientId = partnerId,
                Department = string.IsNullOrWhiteSpace(dto.Department) ? null : dto.Department.Trim(),
                Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim(),
                OwnerId = dto.AssignToMe ? me : null,
                CreatedBy = me, CreatedAt = now, LastActivityAt = now,
                // Someone on the desk is already talking to them.
                FirstResponseAt = source is "desk" or "walk_in" ? now : null,
                Status = source is "desk" or "walk_in" ? "contacted" : "new",
            };
            _db.Leads.Add(lead);
            _db.LeadActivities.Add(new LeadActivity
            {
                LeadId = lead.Id, Kind = "created", By = me, CreatedAt = now,
                Text = $"Added ({LeadInbox.SourceLabel(source)})" + (lead.Note != null ? $": {lead.Note}" : ""),
            });
            if (Attribution.HeardLabel(dto.Heard) != null) await Attribution.AskedAsync(_db, lead, dto.Heard!, dto.HeardCode, dto.HeardDetail, ct);
            await _db.SaveChangesAsync(ct);
            if (lead.OwnerId == null)
            {
                _notifier.Notify(new NotifyJob
                {
                    To = await LeadInbox.DeskPeopleAsync(_db, _perms, ct), Except = me, Kind = "lead",
                    Title = $"New lead: {lead.Name}", Body = lead.Note ?? LeadInbox.SourceLabel(source), Link = $"lead:{lead.Id}", RefId = lead.Id.ToString(),
                });
            }
            await _live.PublishAsync(new LiveEvent { Kind = "lead", Text = $"New lead: {lead.Name} ({LeadInbox.SourceLabel(source)})", RefId = lead.Id.ToString() });
            return Ok(new { id = lead.Id, existed = false });
        }

        [HttpPatch("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] UpdateLeadDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;
            var myName = (await NamesAsync(new[] { me }, ct)).GetValueOrDefault(me) ?? "Someone";

            if (!string.IsNullOrWhiteSpace(dto.Name) && dto.Name.Trim() != l.Name)
            {
                _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "note", Text = $"Name changed from {l.Name} to {dto.Name.Trim()}", By = me, CreatedAt = now });
                l.Name = dto.Name.Trim();
            }
            if (dto.Department != null && dto.Department.Trim() != (l.Department ?? ""))
            {
                l.Department = dto.Department.Trim().Length == 0 ? null : dto.Department.Trim();
                _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "note", Text = l.Department == null ? "Department cleared" : $"Department: {l.Department}", By = me, CreatedAt = now });
            }
            if (dto.PartnerClientId != null && dto.PartnerClientId != (l.PartnerClientId ?? ""))
            {
                var p = dto.PartnerClientId.Length == 0 ? null : await _db.Contacts.AsNoTracking().Where(c => c.ClientId == dto.PartnerClientId).Select(c => new { c.ClientId, c.Name }).FirstOrDefaultAsync(ct);
                if (dto.PartnerClientId.Length > 0 && p == null) return BadRequest(new { message = "Partner not found." });
                l.PartnerClientId = p?.ClientId;
                _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "source", Text = p == null ? "No longer credited to a partner" : $"Credited to {p.Name}", By = me, CreatedAt = now });
            }
            if (dto.OwnerId != null && dto.OwnerId != (l.OwnerId ?? ""))
            {
                string? owner = dto.OwnerId.Length == 0 ? null : dto.OwnerId;
                if (owner != null && !await _db.Agents.AnyAsync(a => a.AgentId == owner && a.IsActive, ct)) return BadRequest(new { message = "That person isn't active." });
                l.OwnerId = owner;
                var ownerName = owner == null ? null : (await NamesAsync(new[] { owner }, ct)).GetValueOrDefault(owner);
                _db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = id, Kind = "owner", By = me, CreatedAt = now,
                    Text = owner == null ? "Unassigned" : owner == me ? $"{myName} took this lead" : $"Assigned to {ownerName}",
                });
                if (owner != null && owner != me)
                {
                    _notifier.Notify(new NotifyJob
                    {
                        To = new() { owner }, Kind = "lead", Title = $"Lead assigned to you: {l.Name}",
                        Body = $"{myName} gave you this lead. {l.LastMessage ?? l.Note ?? ""}".Trim(), Link = $"lead:{l.Id}", RefId = l.Id.ToString(),
                    });
                }
            }

            string? newStatus = dto.Status?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(newStatus) && newStatus != l.Status)
            {
                if (!LeadInbox.Statuses.Contains(newStatus)) return BadRequest(new { message = "Unknown status." });
                var from = l.Status;
                l.Status = newStatus;
                l.LostReason = newStatus == "lost" ? (string.IsNullOrWhiteSpace(dto.LostReason) ? null : dto.LostReason.Trim()) : null;
                l.ClosedAt = newStatus is "admitted" or "lost" ? now : null;
                _db.LeadActivities.Add(new LeadActivity
                {
                    LeadId = id, Kind = "status", By = me, CreatedAt = now,
                    Text = $"{LeadInbox.StatusLabel(from)} → {LeadInbox.StatusLabel(newStatus)}" + (l.LostReason != null ? $" ({l.LostReason})" : ""),
                });
                LeadInbox.Touch(l, me, newStatus != "new");
                l.Status = newStatus; // Touch may have moved New to Contacted
                await SyncReferralAsync(l, newStatus, me, now, ct);
            }

            l.LastActivityAt = now;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>
        /// A lead a partner sent who books or arrives goes to the Referral desk as that partner's patient, so they're credited
        /// (and paid) like any other referral. Later status changes follow it there.
        /// </summary>
        private Task SyncReferralAsync(Lead l, string status, string me, DateTime now, CancellationToken ct) =>
            SyncReferralAsync(_db, _settings, _notifier, l, status, me, now, "From the leads inbox", ct);

        /// <summary>The same, for other callers (the 1HMS sync): <paramref name="note"/> says where the change came from.</summary>
        public static async Task SyncReferralAsync(IMarketingDbContext db, IAppSettings settings, INotifier notifier, Lead l, string status, string me, DateTime now, string note, CancellationToken ct)
        {
            string? stage = status switch { "appointment" => "pending", "arrived" => "arrived", "admitted" => "admitted", "lost" => "lost", _ => null };
            if (stage == null) return;
            // A patient a health camp sent: their place on the Referral desk is the camp's referral.
            var campIds = await db.CampPatients.AsNoTracking().Where(p => p.LeadId == l.Id && p.ReferToHospital).Select(p => p.Id).ToListAsync(ct);
            if (campIds.Count > 0)
            {
                var ids = campIds.Select(PatientResults.CampClientId).ToList();
                var camp = await db.Referrals.Where(x => ids.Contains(x.ClientId)).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
                if (camp == null || camp.Status == stage || (stage == "pending" && camp.Status != "pending")) return;
                camp.Status = stage;
                if (stage is "arrived" or "admitted" && camp.ArrivedAt == null) camp.ArrivedAt = now;
                if (stage == "admitted" && camp.AdmittedAt == null) camp.AdmittedAt = now;
                camp.UpdatedAt = now;
                db.ReferralStatusEntries.Add(new ReferralStatusEntry { ReferralClientId = camp.ClientId, Status = stage, ChangedBy = me, ChangedAt = now, Note = note });
                return;
            }
            if (l.PartnerClientId == null) return;
            var refId = "lead-" + l.Id;
            var r = await db.Referrals.FirstOrDefaultAsync(x => x.ClientId == refId, ct);
            if (r == null)
            {
                if (stage == "lost") return;
                var partner = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == l.PartnerClientId, ct);
                if (partner == null) return;
                r = new PatientReferral
                {
                    ClientId = refId, DeviceId = "crm-leads", ContactId = partner.ClientId, AgentId = partner.AgentId,
                    PatientName = l.Name, Department = l.Department ?? "", ClientPhone = l.Phone.Length == 12 ? l.Phone[2..] : l.Phone,
                    Notes = $"From the leads inbox ({LeadInbox.SourceLabel(l.Source)}).", ReferralDate = now, CreatedAt = now, Status = "pending",
                };
                db.Referrals.Add(r);
                db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "note", By = me, CreatedAt = now.AddMilliseconds(2), Text = $"Added to the Referral desk as {partner.Name}'s patient" });
            }
            if (r.Status == stage) return;
            bool hadArrived = r.ArrivedAt != null, hadAdmitted = r.AdmittedAt != null;
            r.Status = stage;
            if (stage is "arrived" or "admitted" && r.ArrivedAt == null) r.ArrivedAt = now;
            if (stage == "admitted" && r.AdmittedAt == null) r.AdmittedAt = now;
            await PatientMoney.ApplyRuleAsync(db, settings, r, !hadArrived && r.ArrivedAt != null, !hadAdmitted && r.AdmittedAt != null, me, ct);
            r.UpdatedAt = now;
            db.ReferralStatusEntries.Add(new ReferralStatusEntry { ReferralClientId = refId, Status = stage, ChangedBy = me, ChangedAt = now, Note = note });
            if (!string.IsNullOrEmpty(r.AgentId))
            {
                notifier.Notify(new NotifyJob
                {
                    To = new() { r.AgentId }, Except = me, Kind = "referral",
                    Title = $"{r.PatientName}: {ReferralsController.StageLabel(stage)}",
                    Body = "A patient from your partner's QR code / WhatsApp.", Link = $"referral:{refId}", RefId = refId,
                });
            }
        }

        /// <summary>The desk asked "How did you hear about us?" and wrote down the answer.</summary>
        [HttpPost("{id:guid}/heard")]
        public async Task<IActionResult> Heard(Guid id, [FromBody] LeadHeardDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var label = Attribution.HeardLabel(dto.Heard);
            if (label == null) return BadRequest(new { message = "Pick what they said." });
            var touch = await Attribution.AskedAsync(_db, l, dto.Heard, dto.Code, dto.Detail, ct);
            var text = $"Heard of us from: {label}" + (string.IsNullOrWhiteSpace(dto.Detail) ? "" : $" ({dto.Detail.Trim()})");
            _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "note", Text = text.Length > 2000 ? text[..2000] : text, By = User.AgentIdOf() });
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true, saved = touch != null, linked = touch?.LinkId != null });
        }

        /// <summary>Sets the day they said they'll come (or clears it). Reminders go out the evening before and that morning.</summary>
        [HttpPut("{id:guid}/visit")]
        public async Task<IActionResult> SetVisit(Guid id, [FromBody] LeadVisitDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            DateOnly? day = null;
            if (!string.IsNullOrWhiteSpace(dto.Date))
            {
                if (!DateOnly.TryParseExact(dto.Date.Trim(), "yyyy-MM-dd", out var d)) return BadRequest(new { message = "Give the day as yyyy-MM-dd." });
                var today = DateOnly.FromDateTime(IstClock.NowIst);
                if (d < today || d > today.AddDays(90)) return BadRequest(new { message = "Pick a day from today up to 90 days ahead." });
                day = d;
            }
            string? time = null;
            if (!string.IsNullOrWhiteSpace(dto.Time))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(dto.Time.Trim(), @"^([01]?\d|2[0-3]):[0-5]\d$")) return BadRequest(new { message = "Give the time as HH:mm, e.g. 11:30." });
                time = dto.Time.Trim().PadLeft(5, '0');
            }
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;
            if (day != null && l.Status is "new" or "contacted" or "lost")
            {
                _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "status", By = me, CreatedAt = now, Text = $"{LeadInbox.StatusLabel(l.Status)} → {LeadInbox.StatusLabel("appointment")} (gave a day)" });
                l.Status = "appointment"; l.ClosedAt = null; l.LostReason = null;
            }
            LeadVisits.Set(_db, l, day, time, null, me, "set by the desk");
            await _db.SaveChangesAsync(ct);
            var names = await NamesAsync(new[] { l.OwnerId }, ct);
            return Ok(Row(l, names, await PartnersAsync(new[] { l.PartnerClientId }, ct)));
        }

        /// <summary>Who is coming today and tomorrow, the next days, and who had a day that has passed without coming.</summary>
        [HttpGet("visits")]
        public async Task<IActionResult> Visits(CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var from = today.AddDays(-14);
            var to = today.AddDays(7);
            var rows = await _db.Leads.AsNoTracking()
                .Where(l => l.VisitOn != null && l.VisitOn >= from && l.VisitOn <= to && (l.VisitOn >= today || l.Status == "appointment"))
                .OrderBy(l => l.VisitOn).ThenBy(l => l.VisitTime).Take(400).ToListAsync(ct);
            var names = await NamesAsync(rows.Select(r => r.OwnerId), ct);
            var partners = await PartnersAsync(rows.Select(r => r.PartnerClientId), ct);
            var replies = await ReminderReplies.ForAsync(_db, rows, ct);
            object V(Lead l) => Row(l, names, partners);
            var remindersOn = !string.Equals(_settings.Get(LeadVisits.SettingOn), "off", StringComparison.OrdinalIgnoreCase)
                && LeadInbox.Wa(_settings, _config).Template("visit_reminder") != null;
            return Ok(new
            {
                today = today.ToString("yyyy-MM-dd"),
                remindersOn,
                comingToday = rows.Where(l => l.VisitOn == today).Select(V),
                comingTomorrow = rows.Where(l => l.VisitOn == today.AddDays(1)).Select(V),
                later = rows.Where(l => l.VisitOn > today.AddDays(1)).Select(V),
                missed = rows.Where(l => l.VisitOn < today && l.Status == "appointment").OrderByDescending(l => l.VisitOn).Select(V),
                cameToday = rows.Count(l => l.VisitOn == today && l.Status is "arrived" or "admitted"),
                reminders = replies.ToDictionary(r => r.Key.ToString(), r => r.Value),
            });
        }

        /// <summary>The consent register for this lead's number: the current answer for each kind, and every change.</summary>
        [HttpGet("{id:guid}/consent")]
        public async Task<IActionResult> Consent(Guid id, CancellationToken ct)
        {
            var l = await _db.Leads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var (now, history) = await Consents.ForAsync(_db, l.Phone, ct);
            var names = await NamesAsync(history.Select(h => h.By), ct);
            return Ok(new
            {
                now,
                history = history.Select(h => new
                {
                    h.Kind, kindLabel = Consents.Kinds.FirstOrDefault(k => k.Key == h.Kind).Label, h.Given, h.Source, sourceLabel = Consents.SourceLabel(h.Source),
                    h.Note, h.At, by = h.By == null ? null : names.GetValueOrDefault(h.By) ?? h.By,
                }),
                optOut = l.OptOut,
            });
        }

        public class ConsentDto { public string? Kind { get; set; } public bool Given { get; set; } public string? Source { get; set; } public string? Note { get; set; } }

        /// <summary>Records a yes or a no the person gave (on a call, at the desk, on a form). A no to WhatsApp also stops all messages.</summary>
        [HttpPost("{id:guid}/consent")]
        public async Task<IActionResult> AddConsent(Guid id, [FromBody] ConsentDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            if (!Consents.IsKind(dto.Kind)) return BadRequest(new { message = "Which consent?" });
            var source = dto.Source is "call" or "desk" or "form" or "booking" ? dto.Source : "desk";
            var me = User.AgentIdOf();
            Consents.Add(_db, l.Phone, l.Id, dto.Kind!, dto.Given, source, dto.Note, me);
            if (dto.Kind == "whatsapp")
            {
                l.OptOut = !dto.Given;
                var conv = await _db.WaConversations.FirstOrDefaultAsync(c => c.Phone == l.Phone, ct);
                if (conv != null) conv.OptOut = !dto.Given;
                if (!dto.Given) Consents.Add(_db, l.Phone, l.Id, "marketing", false, source, "No to WhatsApp messages", me);
            }
            var label = Consents.Kinds.First(k => k.Key == dto.Kind).Label;
            _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "note", By = me, Text = $"Consent: {(dto.Given ? "yes" : "no")} to {label.ToLowerInvariant()} ({Consents.SourceLabel(source)})" });
            await _db.SaveChangesAsync(ct);
            return await Consent(id, ct);
        }

        /// <summary>Everything NexMarket holds about this person, as one file they can be given (their right to a copy).</summary>
        [HttpGet("{id:guid}/export")]
        public async Task<IActionResult> Export(Guid id, CancellationToken ct)
        {
            var l = await _db.Leads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var messages = await _db.WaMessages.AsNoTracking().Where(m => m.Phone == l.Phone).OrderBy(m => m.CreatedAt)
                .Select(m => new { m.CreatedAt, m.Direction, m.Type, m.Text }).ToListAsync(ct);
            var activity = await _db.LeadActivities.AsNoTracking().Where(a => a.LeadId == l.Id).OrderBy(a => a.CreatedAt).Select(a => new { a.CreatedAt, a.Kind, a.Text }).ToListAsync(ct);
            var callbacks = await _db.Callbacks.AsNoTracking().Where(c => c.Phone == l.Phone).Select(c => new { c.CreatedAt, c.Reason, c.Status, c.Outcome }).ToListAsync(ct);
            var (consent, history) = await Consents.ForAsync(_db, l.Phone, ct);
            _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "note", By = User.AgentIdOf(), Text = "A copy of their data was downloaded" });
            await _db.SaveChangesAsync(ct);
            var data = new
            {
                exportedAt = DateTime.UtcNow,
                person = new { l.Name, l.Phone, l.Status, source = LeadInbox.SourceLabel(l.Source), l.CreatedAt, visitOn = l.VisitOn, followUpOn = l.FollowUpOn },
                consent, consentHistory = history.Select(h => new { h.Kind, h.Given, source = Consents.SourceLabel(h.Source), h.Note, h.At }),
                messages, activity, callbacks,
            };
            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            return File(json, "application/json", $"data-{l.Phone}-{DateTime.UtcNow:yyyyMMdd}.json");
        }

        public class EraseDto { public string? Confirm { get; set; } }

        /// <summary>
        /// Erases a person's data on their request: name, notes, message texts and files, report readings and activity
        /// texts are removed. The number stays only on the do-not-message list, so they are never messaged again.
        /// Admins only; the words ERASE must be typed. It can't be undone.
        /// </summary>
        [HttpPost("{id:guid}/erase")]
        public async Task<IActionResult> Erase(Guid id, [FromBody] EraseDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can erase someone's data." });
            if (!string.Equals(dto.Confirm?.Trim(), "ERASE", StringComparison.Ordinal)) return BadRequest(new { message = "Type ERASE to confirm. This can't be undone." });
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var me = User.AgentIdOf();
            var phone = l.Phone;
            foreach (var m in await _db.WaMessages.Where(m => m.Phone == phone).ToListAsync(ct)) { m.Text = "[erased]"; m.ParamsJson = null; }
            foreach (var a in await _db.LeadActivities.Where(a => a.LeadId == l.Id).ToListAsync(ct)) a.Text = "[erased]";
            foreach (var c in await _db.Callbacks.Where(c => c.Phone == phone).ToListAsync(ct)) { c.Name = "Erased"; c.Reason = "[erased]"; c.Outcome = null; if (c.Status == "open") c.Status = "cancelled"; }
            var conv = await _db.WaConversations.FirstOrDefaultAsync(c => c.Phone == phone, ct);
            if (conv != null) { conv.Name = "Erased"; conv.Notes = null; conv.OptOut = true; conv.Labels = "team-only"; }
            l.Name = "Erased"; l.Note = null; l.LastMessage = null; l.OptOut = true; l.FollowUpOn = null; l.FollowUpReason = null; l.SurgeryWhat = null; l.SurgeryStage = null;
            l.Status = "lost"; l.LostReason = "Data erased on request";
            Consents.Add(_db, phone, l.Id, "whatsapp", false, "erase", null, me);
            Consents.Add(_db, phone, l.Id, "marketing", false, "erase", null, me);
            Consents.Add(_db, phone, l.Id, "share", false, "erase", null, me);
            _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "note", By = me, Text = "Data erased on the person's request. The number is kept only so they are never messaged again." });
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>
        /// Leads › Follow-ups: who should come back (overdue, this week, later), and who is deciding on an operation, by step.
        /// A follow-up that is booked, or whose visit has passed with them coming, drops off the list.
        /// </summary>
        [HttpGet("followups")]
        public async Task<IActionResult> FollowUpList([FromServices] WhatsAppOutbox outbox, CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            var follow = await _db.Leads.AsNoTracking().Where(l => l.FollowUpOn != null).OrderBy(l => l.FollowUpOn).Take(500).ToListAsync(ct);
            var surgery = await _db.Leads.AsNoTracking().Where(l => l.SurgeryStage != null && l.SurgeryStage != "done" && l.SurgeryStage != "declined")
                .OrderBy(l => l.SurgeryStageAt).Take(300).ToListAsync(ct);
            var all = follow.Concat(surgery).ToList();
            var names = await NamesAsync(all.Select(r => r.OwnerId), ct);
            var partners = await PartnersAsync(all.Select(r => r.PartnerClientId), ct);
            object V(Lead l) => Row(l, names, partners);
            var open = follow.Where(l => !FollowUps.Booked(l)).ToList();
            var week = today.AddDays(7);
            return Ok(new
            {
                today = today.ToString("yyyy-MM-dd"),
                recallOn = !string.Equals(_settings.Get(FollowUps.Setting), "off", StringComparison.OrdinalIgnoreCase),
                templateReady = outbox.Config.Template(FollowUps.Use) != null,
                overdue = open.Where(l => l.FollowUpOn < today).Select(V),
                thisWeek = open.Where(l => l.FollowUpOn >= today && l.FollowUpOn <= week).Select(V),
                later = open.Where(l => l.FollowUpOn > week).Select(V),
                booked = follow.Where(l => FollowUps.Booked(l) && l.VisitOn >= today).Select(V),
                stages = FollowUps.Stages.Where(s => s.Key is not ("done" or "declined")).Select(s => new
                {
                    key = s.Key, label = s.Label,
                    leads = surgery.Where(l => l.SurgeryStage == s.Key).Select(V),
                }),
            });
        }

        public class FollowUpDto { public string? Date { get; set; } public int? Days { get; set; } public string? Reason { get; set; } }

        /// <summary>The patient's ABHA number and address, typed from their card with their yes. Blank clears it.</summary>
        [HttpPut("{id:guid}/abha")]
        public async Task<IActionResult> SetAbha(Guid id, [FromBody] AbhaDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var (num, numErr) = Abha.Number(dto.Number);
            if (numErr != null) return BadRequest(new { message = numErr, field = "number" });
            var (addr, addrErr) = Abha.AddressOf(dto.Address);
            if (addrErr != null) return BadRequest(new { message = addrErr, field = "address" });
            if ((num != null || addr != null) && !dto.Consent) return BadRequest(new { message = "Tick that the patient agreed to share their ABHA with the hospital.", field = "consent" });
            var had = l.AbhaNumber != null || l.AbhaAddress != null;
            l.AbhaNumber = num; l.AbhaAddress = addr;
            l.AbhaConsentAt = num != null || addr != null ? (l.AbhaConsentAt ?? DateTime.UtcNow) : null;
            _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "note", By = User.AgentIdOf(), CreatedAt = DateTime.UtcNow,
                Text = num != null || addr != null ? (had ? "ABHA changed" : "ABHA added, with the patient's yes") : "ABHA removed" });
            await _db.SaveChangesAsync(ct);
            return Ok(new { abhaNumber = Abha.Show(l.AbhaNumber), abhaAddress = l.AbhaAddress, abhaConsentAt = l.AbhaConsentAt });
        }

        /// <summary>Sets when the doctor wants them back: a date, or a number of days from today. An empty date clears it.</summary>
        [HttpPut("{id:guid}/followup")]
        public async Task<IActionResult> SetFollowUp(Guid id, [FromBody] FollowUpDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var today = DateOnly.FromDateTime(IstClock.NowIst);
            DateOnly? day = null;
            if (dto.Days is > 0 and <= 730) day = today.AddDays(dto.Days.Value);
            else if (!string.IsNullOrWhiteSpace(dto.Date))
            {
                if (!DateOnly.TryParseExact(dto.Date.Trim(), "yyyy-MM-dd", out var d)) return BadRequest(new { message = "Give the date as yyyy-MM-dd." });
                if (d < today) return BadRequest(new { message = "Pick today or a later day." });
                day = d;
            }
            FollowUps.Set(_db, l, day, dto.Reason, User.AgentIdOf());
            await _db.SaveChangesAsync(ct);
            var names = await NamesAsync(new[] { l.OwnerId }, ct);
            return Ok(Row(l, names, await PartnersAsync(new[] { l.PartnerClientId }, ct)));
        }

        public class SurgeryDto { public string? Stage { get; set; } public string? What { get; set; } }

        /// <summary>Moves a patient deciding on an operation to a step (advised, estimate, thinking, fixed, done, declined). Empty clears it.</summary>
        [HttpPut("{id:guid}/surgery")]
        public async Task<IActionResult> SetSurgery(Guid id, [FromBody] SurgeryDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            try { FollowUps.SetStage(_db, l, dto.Stage, dto.What, User.AgentIdOf()); }
            catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
            await _db.SaveChangesAsync(ct);
            var names = await NamesAsync(new[] { l.OwnerId }, ct);
            return Ok(Row(l, names, await PartnersAsync(new[] { l.PartnerClientId }, ct)));
        }

        /// <summary>Switches the follow-up recall message on or off for this centre.</summary>
        [HttpPost("followups/settings")]
        public async Task<IActionResult> RecallSetting([FromBody] FeedbackSettingDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can switch this." });
            await _settings.SetAsync(new Dictionary<string, string?> { [FollowUps.Setting] = dto.On ? "on" : "off" }, Array.Empty<string>(), User.AgentIdOf() ?? "admin", ct);
            return Ok(new { on = dto.On });
        }

        /// <summary>Answers to the evening feedback question: counts, the unhappy ones to call first, and what people wrote after.</summary>
        [HttpGet("feedback")]
        public async Task<IActionResult> Feedback([FromQuery] int days = 7, [FromServices] WhatsAppOutbox? outbox = null, CancellationToken ct = default)
        {
            days = Math.Clamp(days, 1, 90);
            var since = DateTime.UtcNow.AddDays(-days);
            var asked = await _db.WaMessages.AsNoTracking().CountAsync(m => m.Direction == "out" && m.Source == VisitFeedback.Source && m.CreatedAt >= since && m.Status != "failed" && m.Status != "blocked", ct);
            var acts = await _db.LeadActivities.AsNoTracking().Where(a => a.Kind == VisitFeedback.Kind && a.CreatedAt >= since)
                .OrderByDescending(a => a.CreatedAt).Take(500).Select(a => new { a.LeadId, a.Text, a.CreatedAt }).ToListAsync(ct);
            static string KeyOf(string t) => t.Contains(": bad") ? "bad" : t.Contains(": okay") ? "okay" : "good";
            var ids = acts.Select(a => a.LeadId).Distinct().ToList();
            var leads = await _db.Leads.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.Phone }).ToListAsync(ct);
            var phones = leads.Select(l => l.Phone).ToList();
            // What they wrote in the day after answering (their own words, not the button).
            var words = await _db.WaMessages.AsNoTracking()
                .Where(m => m.Direction == "in" && m.Type == "text" && m.CreatedAt >= since && phones.Contains(m.Phone))
                .Select(m => new { m.Phone, m.Text, m.CreatedAt }).ToListAsync(ct);
            var open = await _db.Callbacks.AsNoTracking().Where(c => phones.Contains(c.Phone) && c.Status == "open").Select(c => c.Phone).ToListAsync(ct);
            var rows = acts.Select(a =>
            {
                var l = leads.FirstOrDefault(x => x.Id == a.LeadId);
                var key = KeyOf(a.Text);
                var said = l == null ? null : words.Where(w => w.Phone == l.Phone && w.CreatedAt > a.CreatedAt && w.CreatedAt < a.CreatedAt.AddDays(1) && VisitFeedback.AnswerOf(w.Text) == null)
                    .OrderBy(w => w.CreatedAt).Select(w => w.Text).FirstOrDefault();
                return new
                {
                    leadId = a.LeadId, name = l?.Name, phone = l?.Phone, answer = key, label = VisitFeedback.Label(key), at = a.CreatedAt,
                    said, callbackOpen = l != null && open.Contains(l.Phone),
                };
            }).ToList();
            var cfgReady = outbox != null && outbox.Config.Template(VisitFeedback.Use) != null;
            return Ok(new
            {
                days, asked, answered = rows.Count,
                good = rows.Count(r => r.answer == "good"), okay = rows.Count(r => r.answer == "okay"), bad = rows.Count(r => r.answer == "bad"),
                on = !string.Equals(_settings.Get(VisitFeedback.Setting), "off", StringComparison.OrdinalIgnoreCase),
                templateReady = cfgReady,
                callFirst = rows.Where(r => r.answer == "bad"),
                answers = rows.Where(r => r.answer != "bad").Take(100),
            });
        }

        public class FeedbackSettingDto { public bool On { get; set; } }

        /// <summary>Switches the evening feedback question on or off for this centre.</summary>
        [HttpPost("feedback/settings")]
        public async Task<IActionResult> FeedbackSetting([FromBody] FeedbackSettingDto dto, CancellationToken ct)
        {
            if (!User.IsAdmin()) return StatusCode(403, new { message = "Only an admin can switch this." });
            await _settings.SetAsync(new Dictionary<string, string?> { [VisitFeedback.Setting] = dto.On ? "on" : "off" }, Array.Empty<string>(), User.AgentIdOf() ?? "admin", ct);
            return Ok(new { on = dto.On });
        }

        [HttpPost("{id:guid}/notes")]
        public async Task<IActionResult> AddNote(Guid id, [FromBody] LeadNoteDto dto, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var text = (dto.Text ?? "").Trim();
            if (text.Length == 0) return BadRequest(new { message = "Write something first." });
            var me = User.AgentIdOf();
            var kind = dto.Kind == "call" ? "call" : "note";
            _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = kind, Text = text.Length > 2000 ? text[..2000] : text, By = me });
            var hadOwner = l.OwnerId != null;
            LeadInbox.Touch(l, me, kind == "call");
            if (!hadOwner && l.OwnerId == me) _db.LeadActivities.Add(new LeadActivity { LeadId = id, Kind = "owner", Text = "Took this lead", By = me, CreatedAt = DateTime.UtcNow.AddMilliseconds(1) });
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        [HttpPost("{id:guid}/read")]
        public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            if (l.Unread != 0) { l.Unread = 0; await _db.SaveChangesAsync(ct); }
            // Clear the bell for this lead too.
            var me = User.AgentIdOf();
            var key = id.ToString();
            var ns = await _db.Notifications.Where(n => n.UserId == me && n.Kind == "lead" && n.RefId == key && n.ReadAt == null).ToListAsync(ct);
            foreach (var n in ns) n.ReadAt = DateTime.UtcNow;
            if (ns.Count > 0) await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>A WhatsApp reply typed by the desk. Only allowed within 24 hours of the person's last message.</summary>
        [HttpPost("{id:guid}/whatsapp")]
        public async Task<IActionResult> SendText(Guid id, [FromBody] LeadMessageDto dto, [FromServices] WhatsAppOutbox outbox, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            var text = (dto.Text ?? "").Trim();
            if (text.Length == 0) return BadRequest(new { message = "Write a message first." });
            if (l.OptOut) return BadRequest(new { message = "They asked not to get WhatsApp messages." });
            if (!LeadInbox.WindowOpen(l)) return BadRequest(new { message = "It's been more than 24 hours since they last wrote, so WhatsApp only allows the follow-up template now.", windowClosed = true });

            var me = User.AgentIdOf();
            var msg = await outbox.SendTextAsync(l.Phone, text, "lead", me, l.Id, ct);
            return await SavedAsync(l, me, msg, ct);
        }

        /// <summary>The approved follow-up template (chosen in WhatsApp → Account setup), for when the 24-hour window has closed.</summary>
        [HttpPost("{id:guid}/whatsapp/template")]
        public async Task<IActionResult> SendTemplate(Guid id, [FromServices] WhatsAppOutbox outbox, CancellationToken ct)
        {
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (l == null) return NotFound();
            if (l.OptOut) return BadRequest(new { message = "They asked not to get WhatsApp messages." });
            var cfg = outbox.Config;
            if (cfg.Template("lead_followup") == null) return BadRequest(new { message = "No follow-up template is chosen yet. An admin can pick one in WhatsApp → Account setup." });

            var me = User.AgentIdOf();
            var first = l.Name.StartsWith("+") ? "" : l.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var preview = $"Follow-up message ({cfg.Template("lead_followup")}) sent to {(first.Length > 0 ? first : "them")}";
            var msg = await outbox.SendUseAsync(l.Phone, "lead_followup", "hi", new[] { first.Length > 0 ? first : "जी", cfg.HospitalName }, preview, "followup", me, l.Id, null, ct);
            return await SavedAsync(l, me, msg, ct);
        }

        private async Task<IActionResult> SavedAsync(Lead l, string me, WaMessage msg, CancellationToken ct)
        {
            var ok = msg.Status == "sent";
            if (ok)
            {
                var hadOwner = l.OwnerId != null;
                LeadInbox.Touch(l, me, true);
                if (!hadOwner && l.OwnerId == me) _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "owner", Text = "Took this lead", By = me, CreatedAt = DateTime.UtcNow });
                l.LastMessage = "You: " + LeadInbox.Shorten(msg.Text, 150);
                l.Unread = 0;
            }
            await _db.SaveChangesAsync(ct);
            if (!ok) return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the message.", id = msg.Id });
            return Ok(new { id = msg.Id, status = msg.Status });
        }

        /// <summary>People who can take leads, for the owner picker.</summary>
        [HttpGet("people")]
        public async Task<IActionResult> People(CancellationToken ct)
        {
            var ids = await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            var open = await _db.Leads.AsNoTracking().Where(l => l.OwnerId != null && LeadInbox.Open.Contains(l.Status))
                .GroupBy(l => l.OwnerId!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
            var people = await _db.Agents.AsNoTracking().Where(a => ids.Contains(a.AgentId))
                .Select(a => new { agentId = a.AgentId, name = a.Name, role = a.Role, photoUrl = a.PhotoUrl }).ToListAsync(ct);
            return Ok(people.OrderBy(p => p.name).Select(p => new { p.agentId, p.name, p.role, p.photoUrl, open = open.GetValueOrDefault(p.agentId) }));
        }

        /// <summary>A WhatsApp link (and the text for a QR code) for a camp or poster, e.g. ?camp=Kasba 12 Nov.</summary>
        [HttpGet("link")]
        public IActionResult Link([FromQuery] string? camp)
        {
            var c = string.IsNullOrWhiteSpace(camp) ? null : camp.Trim();
            var cfg = LeadInbox.Wa(_settings, _config);
            var message = LeadInbox.QrMessage(cfg, null, c);
            return Ok(new { message, waLink = LeadInbox.WaLink(cfg, message), displayPhone = LeadInbox.DisplayPhone(cfg), hospital = cfg.HospitalName });
        }

        private async Task<Dictionary<string, string>> NamesAsync(IEnumerable<string?> ids, CancellationToken ct)
        {
            var list = ids.Where(i => !string.IsNullOrEmpty(i)).Select(i => i!).Distinct().ToList();
            if (list.Count == 0) return new();
            return await _db.Agents.AsNoTracking().Where(a => list.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
        }

        private async Task<Dictionary<string, string>> PartnersAsync(IEnumerable<string?> ids, CancellationToken ct)
        {
            var list = ids.Where(i => !string.IsNullOrEmpty(i)).Select(i => i!).Distinct().ToList();
            if (list.Count == 0) return new();
            return await _db.Contacts.AsNoTracking().Where(c => list.Contains(c.ClientId)).ToDictionaryAsync(c => c.ClientId, c => c.Name, ct);
        }

        private static object Row(Lead l, Dictionary<string, string> names, Dictionary<string, string> partners) => new
        {
            id = l.Id, name = l.Name, phone = l.Phone,
            source = l.Source, sourceLabel = LeadInbox.SourceLabel(l.Source), sourceRef = l.SourceRef,
            partnerClientId = l.PartnerClientId,
            partnerName = l.PartnerClientId != null && partners.TryGetValue(l.PartnerClientId, out var pn) ? pn : null,
            department = l.Department, status = l.Status, lostReason = l.LostReason,
            ownerId = l.OwnerId, ownerName = l.OwnerId != null && names.TryGetValue(l.OwnerId, out var on) ? on : null,
            note = l.Note, lastMessage = l.LastMessage, unread = l.Unread, optOut = l.OptOut,
            createdAt = l.CreatedAt, lastActivityAt = l.LastActivityAt, firstResponseAt = l.FirstResponseAt, lastInboundAt = l.LastInboundAt,
            windowOpen = LeadInbox.WindowOpen(l),
            visitOn = l.VisitOn?.ToString("yyyy-MM-dd"), visitTime = l.VisitTime, visitDoctor = l.VisitDoctor,
            remindedEveAt = l.RemindedEveAt, remindedMorningAt = l.RemindedMorningAt,
            followUpOn = l.FollowUpOn?.ToString("yyyy-MM-dd"), followUpReason = l.FollowUpReason, recallSentAt = l.RecallSentAt,
            followUpBooked = l.FollowUpOn != null && FollowUps.Booked(l),
            surgeryStage = l.SurgeryStage, surgeryWhat = l.SurgeryWhat, surgeryStageAt = l.SurgeryStageAt,
            abhaNumber = Abha.Show(l.AbhaNumber), abhaAddress = l.AbhaAddress, abhaConsentAt = l.AbhaConsentAt,
        };
    }

    /// <summary>
    /// A partner's own referral code: printed on their QR poster and in the WhatsApp link they share. Patients who use it
    /// land in the leads inbox already credited to that partner. Field agents can fetch it too, to share from the app.
    /// </summary>
    [ApiController]
    [Route("api/v1/partners")]
    [Authorize]
    public class PartnerReferralLinkController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly IConfiguration _config;
        private readonly IAppSettings _settings;

        public PartnerReferralLinkController(IMarketingDbContext db, IConfiguration config, IAppSettings settings)
        {
            _db = db;
            _config = config;
            _settings = settings;
        }

        [HttpGet("{clientId}/referral-link")]
        public async Task<IActionResult> Get(string clientId, CancellationToken ct)
        {
            var c = await _db.Contacts.FirstOrDefaultAsync(x => x.ClientId == clientId && !x.IsMerged, ct);
            if (c == null) return NotFound();
            if (string.IsNullOrEmpty(c.ReferralCode))
            {
                for (var i = 0; i < 8; i++)
                {
                    var code = LeadInbox.NewCode();
                    if (!await _db.Contacts.AnyAsync(x => x.ReferralCode == code, ct)) { c.ReferralCode = code; break; }
                }
                if (string.IsNullOrEmpty(c.ReferralCode)) return StatusCode(500, new { message = "Could not make a code. Try again." });
                await _db.SaveChangesAsync(ct);
            }
            var cfg = LeadInbox.Wa(_settings, _config);
            var message = LeadInbox.QrMessage(cfg, c.ReferralCode, null);
            var leads = await _db.Leads.AsNoTracking().Where(l => l.PartnerClientId == c.ClientId).Select(l => l.Status).ToListAsync(ct);
            return Ok(new
            {
                code = c.ReferralCode,
                name = c.Name,
                message,
                waLink = LeadInbox.WaLink(cfg, message),
                displayPhone = LeadInbox.DisplayPhone(cfg),
                hospital = cfg.HospitalName,
                leads = leads.Count,
                arrived = leads.Count(s => s is "arrived" or "admitted"),
                admitted = leads.Count(s => s == "admitted"),
            });
        }
    }
}
