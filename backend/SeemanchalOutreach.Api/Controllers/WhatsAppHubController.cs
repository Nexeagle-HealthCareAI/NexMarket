using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    public class WaTextDto { public string Text { get; set; } = string.Empty; }

    public class WaTemplateSendDto
    {
        public string Template { get; set; } = string.Empty;
        public string Language { get; set; } = "hi";
        public List<string> Values { get; set; } = new();
        /// <summary>The message as the person will read it (for the inbox and the log).</summary>
        public string? Preview { get; set; }
    }

    public class WaNewConversationDto : WaTemplateSendDto
    {
        public string Phone { get; set; } = string.Empty;
        public string? Name { get; set; }
    }

    public class WaConversationUpdateDto
    {
        /// <summary>"" = nobody.</summary>
        public string? AssignedTo { get; set; }
        public string? Status { get; set; }
        public bool? OptOut { get; set; }
        public string? Name { get; set; }
        /// <summary>Replaces all labels (null = leave them).</summary>
        public List<string>? Labels { get; set; }
        public List<string>? AddLabels { get; set; }
        public List<string>? RemoveLabels { get; set; }
        /// <summary>Replaces the whole note ("" clears it).</summary>
        public string? Notes { get; set; }
        /// <summary>Adds one dated line to the note, under the person's name.</summary>
        public string? AddNote { get; set; }
    }

    public class WaPauseDto { public bool Paused { get; set; } }

    /// <summary>
    /// The WhatsApp hub in the CRM: every conversation on the hospital's number, the full message log with resend,
    /// the pause switch and daily limit, and the automation rules.
    /// </summary>
    [ApiController]
    [Route("api/v1/whatsapp")]
    [Authorize]
    [PageAccess(Pages.WhatsApp, Pages.Desk)]
    public class WhatsAppHubController : ControllerBase
    {
        private readonly IMarketingDbContext _db;
        private readonly WhatsAppOutbox _outbox;
        private readonly IAppSettings _settings;
        private readonly IPermissionService _perms;
        private readonly IWhatsAppSender _wa;

        public WhatsAppHubController(IMarketingDbContext db, WhatsAppOutbox outbox, IAppSettings settings, IPermissionService perms, IWhatsAppSender wa)
        {
            _db = db;
            _outbox = outbox;
            _settings = settings;
            _perms = perms;
            _wa = wa;
        }

        private static readonly Regex TemplateName = new(@"^[a-z0-9_]{1,100}$");
        private static readonly Regex LangCode = new(@"^[a-z]{2,3}(_[A-Z]{2})?$");
        private static bool WindowOpen(WaConversation c) => c.LastInboundAt != null && c.LastInboundAt > DateTime.UtcNow.AddHours(-24);

        private async Task<Dictionary<string, string>> NamesAsync(IEnumerable<string?> ids, CancellationToken ct)
        {
            var list = ids.Where(i => !string.IsNullOrEmpty(i)).Select(i => i!).Distinct().ToList();
            if (list.Count == 0) return new();
            return await _db.Agents.AsNoTracking().Where(a => list.Contains(a.AgentId)).ToDictionaryAsync(a => a.AgentId, a => a.Name, ct);
        }

        // ─── Status bar ───
        [HttpGet("status")]
        public async Task<IActionResult> Status(CancellationToken ct)
        {
            var rules = _outbox.Rules;
            var cfg = _outbox.Config;
            var today = IstClock.TodayStartUtc;
            var templatesToday = await _db.WaMessages.CountAsync(m => m.Direction == "out" && m.TemplateName != null && m.Status != "failed" && m.Status != "blocked" && m.CreatedAt >= today, ct);
            var unread = await _db.WaConversations.CountAsync(c => c.Unread > 0, ct);
            var pausedByName = rules.PausedBy != null ? (await NamesAsync(new[] { rules.PausedBy }, ct)).GetValueOrDefault(rules.PausedBy) : null;
            var me = User.AgentIdOf();
            var level = User.IsAdmin() ? Pages.Edit : await _perms.GetLevelAsync(User, Pages.WhatsApp);
            // Spend against the budget, from the last figure read from Meta (only for people who manage WhatsApp).
            object? billing = null;
            if (level >= Pages.Edit)
            {
                var b = WaBillingSettings.Load(_settings);
                var snap = WaBillingSnapshot.Load(_settings);
                if (b.MonthlyBudget > 0)
                    billing = new { budget = b.MonthlyBudget, spent = snap.SpentThisMonth, currency = snap.Currency, alertPercent = b.AlertPercent, stopAtBudget = b.StopAtBudget, at = snap.At };
            }
            return Ok(new
            {
                billing,
                connected = cfg.IsConfigured,
                displayPhone = LeadInbox.DisplayPhone(cfg),
                hospital = cfg.HospitalName,
                paused = rules.Paused, pausedBy = pausedByName, pausedAt = rules.PausedAt,
                templatesToday, dailyLimit = rules.DailyTemplateLimit,
                unread,
                canManage = level >= Pages.Edit,
                isAdmin = User.IsAdmin(),
                me,
            });
        }

        // ─── Inbox ───
        [HttpGet("conversations")]
        public async Task<IActionResult> Conversations([FromQuery] string? filter, [FromQuery] string? q, [FromQuery] string? label, [FromQuery] int page = 1, [FromQuery] int pageSize = 30, CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            var me = User.AgentIdOf();
            var all = _db.WaConversations.AsNoTracking().AsQueryable();
            if (ChatLabels.Clean(label) is { } lb)
            {
                // Stored comma separated: match the whole label, wherever it sits.
                all = all.Where(c => c.Labels != null && ("," + c.Labels + ",").Contains("," + lb + ","));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim().ToLower();
                var digits = new string(s.Where(char.IsDigit).ToArray());
                all = all.Where(c => c.Name.ToLower().Contains(s) || (digits.Length >= 4 && c.Phone.Contains(digits)) || (c.LastMessage != null && c.LastMessage.ToLower().Contains(s)));
            }
            // A chat that only got a broadcast (and nothing since) waits in the Broadcasts folder, out of Open, until they write back.
            var msgs = _db.WaMessages.AsNoTracking();
            var bcOnly = all.Where(c => (c.LastDirection == "out" && c.LastMessage != null && c.LastMessage.StartsWith("Broadcast: "))
                || (c.LastInboundAt == null && c.LastMessage == null && msgs.Any(m => m.Phone == c.Phone && m.BroadcastId != null)));
            var working = all.Where(c => !((c.LastDirection == "out" && c.LastMessage != null && c.LastMessage.StartsWith("Broadcast: "))
                || (c.LastInboundAt == null && c.LastMessage == null && msgs.Any(m => m.Phone == c.Phone && m.BroadcastId != null))));
            var bcAll = all.Where(c => msgs.Any(m => m.Phone == c.Phone && m.BroadcastId != null && m.Status != "blocked"));
            var bcReplied = all.Where(c => c.LastInboundAt != null && msgs.Any(m => m.Phone == c.Phone && m.BroadcastId != null && m.Status != "blocked" && m.CreatedAt < c.LastInboundAt));
            var bcFailed = all.Where(c => msgs.Any(m => m.Phone == c.Phone && m.BroadcastId != null && m.Status == "failed"));
            var leadsQ = _db.Leads.AsNoTracking();
            var withLead = all.Where(c => c.LeadId != null);
            var dayAgo = DateTime.UtcNow.AddHours(-24);
            IQueryable<WaConversation> LeadIn(params string[] st) => withLead.Where(c => leadsQ.Any(l => l.Id == c.LeadId && st.Contains(l.Status)));
            var leadReply = withLead.Where(c => c.Status == "open" && c.LastDirection == "in");
            var leadFollow = LeadIn("new", "contacted").Where(c => c.LastDirection == "out" && c.LastMessageAt < dayAgo);
            var leadMine = withLead.Where(c => c.AssignedTo == me || leadsQ.Any(l => l.Id == c.LeadId && l.OwnerId == me));
            var needPhones = await NeedsReply.PhonesAsync(_db, PatientReports.LoadAlert(_settings).Phone, ct);
            var needs = all.Where(c => needPhones.Contains(c.Phone));
            var counts = new
            {
                needs_reply = await needs.CountAsync(ct),
                open = await working.CountAsync(c => c.Status == "open", ct),
                unread = await all.CountAsync(c => c.Unread > 0, ct),
                mine = await working.CountAsync(c => c.AssignedTo == me && c.Status == "open", ct),
                unassigned = await working.CountAsync(c => c.AssignedTo == null && c.Status == "open", ct),
                done = await all.CountAsync(c => c.Status == "done", ct),
                broadcasts = await bcAll.CountAsync(ct),
                bc_noreply = await bcOnly.CountAsync(ct),
                bc_replied = await bcReplied.CountAsync(ct),
                bc_failed = await bcFailed.CountAsync(ct),
                lead_reply = await leadReply.CountAsync(ct),
                lead_new = await LeadIn("new").CountAsync(ct),
                lead_contacted = await LeadIn("contacted").CountAsync(ct),
                lead_appointment = await LeadIn("appointment").CountAsync(ct),
                lead_followup = await leadFollow.CountAsync(ct),
                lead_mine = await leadMine.CountAsync(ct),
                leads = await withLead.CountAsync(ct),
            };
            var list = filter switch
            {
                "needs_reply" => needs,
                "unread" => all.Where(c => c.Unread > 0),
                "mine" => working.Where(c => c.AssignedTo == me && c.Status == "open"),
                "unassigned" => working.Where(c => c.AssignedTo == null && c.Status == "open"),
                "leads" => withLead,
                "partners" => all.Where(c => c.PartnerClientId != null),
                "done" => all.Where(c => c.Status == "done"),
                "broadcasts" => bcAll,
                "bc_noreply" => bcOnly,
                "bc_replied" => bcReplied,
                "bc_failed" => bcFailed,
                "lead_reply" => leadReply,
                "lead_new" => LeadIn("new"),
                "lead_contacted" => LeadIn("contacted"),
                "lead_appointment" => LeadIn("appointment"),
                "lead_followup" => leadFollow,
                "lead_mine" => leadMine,
                "all" => all,
                _ => working.Where(c => c.Status == "open"),
            };
            var total = await list.CountAsync(ct);
            // Needs a reply: whoever has waited longest comes first.
            var ordered = filter == "needs_reply" ? list.OrderBy(c => c.LastInboundAt) : list.OrderByDescending(c => c.Unread > 0).ThenByDescending(c => c.LastMessageAt);
            var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            var rowPhones = rows.Select(r => r.Phone).ToList();
            var calls = (await _db.Callbacks.AsNoTracking().Where(x => x.Status == "open" && rowPhones.Contains(x.Phone)).Select(x => new { x.Phone, x.DueAt }).ToListAsync(ct))
                .GroupBy(x => x.Phone).ToDictionary(g => g.Key, g => g.Min(x => x.DueAt));
            var names = await NamesAsync(rows.Select(r => r.AssignedTo), ct);
            var pids = rows.Where(r => r.PartnerClientId != null).Select(r => r.PartnerClientId!).Distinct().ToList();
            var partners = pids.Count == 0 ? new Dictionary<string, string>() : await _db.Contacts.AsNoTracking().Where(c => pids.Contains(c.ClientId)).ToDictionaryAsync(c => c.ClientId, c => c.Name, ct);
            var lids = rows.Where(r => r.LeadId != null).Select(r => r.LeadId!.Value).ToList();
            var leadRows = lids.Count == 0 ? new Dictionary<Guid, (string Status, string Source)>() : (await _db.Leads.AsNoTracking().Where(l => lids.Contains(l.Id)).Select(l => new { l.Id, l.Status, l.Source }).ToListAsync(ct)).ToDictionary(l => l.Id, l => (l.Status, l.Source));
            return Ok(new
            {
                items = rows.Select(c => new
                {
                    phone = c.Phone, name = c.Name, status = c.Status, unread = c.Unread, optOut = c.OptOut,
                    lastMessage = c.LastMessage, lastDirection = c.LastDirection, lastMessageAt = c.LastMessageAt, windowOpen = WindowOpen(c),
                    assignedTo = c.AssignedTo, assignedName = c.AssignedTo != null ? names.GetValueOrDefault(c.AssignedTo) : null,
                    leadId = c.LeadId, leadStatus = c.LeadId != null && leadRows.TryGetValue(c.LeadId.Value, out var lr) ? lr.Status : null,
                    leadSource = c.LeadId != null && leadRows.TryGetValue(c.LeadId.Value, out var lr2) ? LeadInbox.SourceLabel(lr2.Source) : null,
                    partnerClientId = c.PartnerClientId, partnerName = c.PartnerClientId != null ? partners.GetValueOrDefault(c.PartnerClientId) : null,
                    labels = ChatLabels.Parse(c.Labels), notes = c.Notes, lastInboundAt = c.LastInboundAt,
                    callBackBy = calls.TryGetValue(c.Phone, out var due) ? due : (DateTime?)null,
                    callBackLate = calls.TryGetValue(c.Phone, out var due2) && due2 < DateTime.UtcNow,
                }),
                total, page, pageSize, counts,
            });
        }

        private async Task<WaConversation?> FindAsync(string phone, CancellationToken ct)
        {
            var p = LeadInbox.NormalizePhone(phone) ?? phone;
            return await _db.WaConversations.FirstOrDefaultAsync(c => c.Phone == p, ct);
        }

        [HttpGet("conversations/{phone}")]
        public async Task<IActionResult> Conversation(string phone, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.Phone == c.Phone).OrderByDescending(m => m.CreatedAt).Take(300).ToListAsync(ct);
            msgs.Reverse();
            var names = await NamesAsync(msgs.Select(m => m.SentBy).Append(c.AssignedTo), ct);
            var lead = c.LeadId != null ? await _db.Leads.AsNoTracking().Where(l => l.Id == c.LeadId).Select(l => new { l.Id, l.Name, l.Status, l.OwnerId, l.Source, l.Department }).FirstOrDefaultAsync(ct) : null;
            var partner = c.PartnerClientId != null ? await _db.Contacts.AsNoTracking().Where(x => x.ClientId == c.PartnerClientId).Select(x => new { clientId = x.ClientId, x.Name, x.Role, x.PanchayatId }).FirstOrDefaultAsync(ct) : null;
            var bids = msgs.Where(m => m.BroadcastId != null).Select(m => m.BroadcastId!.Value).Distinct().ToList();
            var broadcasts = bids.Count == 0 ? new Dictionary<Guid, string>() : await _db.Broadcasts.AsNoTracking().Where(b => bids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Title, ct);
            var openCall = await _db.Callbacks.AsNoTracking().Where(x => x.Phone == c.Phone && x.Status == "open").OrderBy(x => x.DueAt).FirstOrDefaultAsync(ct);
            var who = await NamesAsync(new[] { c.NotesBy, openCall?.CreatedBy }, ct);
            var notesBy = c.NotesBy != null ? who.GetValueOrDefault(c.NotesBy) ?? c.NotesBy : null;
            var createdByName = openCall != null ? who.GetValueOrDefault(openCall.CreatedBy) ?? openCall.CreatedBy : null;
            return Ok(new
            {
                conversation = new
                {
                    phone = c.Phone, name = c.Name, status = c.Status, unread = c.Unread, optOut = c.OptOut, assignedTo = c.AssignedTo,
                    assignedName = c.AssignedTo != null ? names.GetValueOrDefault(c.AssignedTo) : null, lastInboundAt = c.LastInboundAt, createdAt = c.CreatedAt,
                    labels = ChatLabels.Parse(c.Labels), notes = c.Notes, notesAt = c.NotesAt,
                    notesBy = c.NotesBy == null ? null : c.NotesBy.StartsWith("ai:") ? "Claude" : notesBy,
                },
                callBack = openCall == null ? null : new
                {
                    id = openCall.Id, dueAt = openCall.DueAt, reason = openCall.Reason, late = openCall.DueAt < DateTime.UtcNow,
                    assignedTo = openCall.AssignedTo, createdBy = openCall.CreatedBy.StartsWith("ai:") ? "Claude" : createdByName,
                },
                labelOptions = ChatLabels.Suggested.Select(l => new { key = l.Key, label = l.Label, hint = l.Hint }),
                windowOpen = WindowOpen(c),
                windowClosesAt = c.LastInboundAt?.AddHours(24),
                lead, partner,
                messages = msgs.Select(m => new
                {
                    id = m.Id, at = m.CreatedAt, direction = m.Direction, type = m.Type, text = m.Text, status = m.Status, error = m.Error,
                    source = m.Source, template = m.TemplateName, byName = m.SentBy != null ? names.GetValueOrDefault(m.SentBy) : null,
                    broadcast = m.BroadcastId != null ? broadcasts.GetValueOrDefault(m.BroadcastId.Value) : null,
                    media = LeadInbox.MediaOf(m) is { } md ? new { mime = md.Mime, file = md.File } : null,
                }),
            });
        }

        /// <summary>
        /// The photo, video, voice note or document someone sent, fetched from Meta when the desk opens it. Nothing is
        /// stored on our side; Meta keeps media for 30 days, after which it can only be seen on the phone.
        /// </summary>
        [HttpGet("messages/{id:guid}/media")]
        public async Task<IActionResult> Media(Guid id, [FromServices] IHttpClientFactory http, [FromServices] IConfiguration config, [FromServices] IFileStore files, CancellationToken ct)
        {
            var m = await _db.WaMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m == null) return NotFound();
            if (LeadInbox.MediaOf(m) is not { } media) return NotFound(new { message = "This message has no photo or file we can open. Messages from before 27 Nov can only be seen on the phone." });
            if (m.Direction == "out")
            {
                // A file the desk sent: NexMarket kept its own copy.
                var kept = await files.OpenAsync(media.Id, ct);
                if (kept == null) return StatusCode(410, new { message = "This file is no longer kept here." });
                var kt = (media.Mime ?? kept.Value.ContentType).Split(';')[0].Trim().ToLowerInvariant();
                Response.Headers["Cache-Control"] = "private, max-age=3600";
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                if (kt is "image/jpeg" or "image/png" or "image/webp" or "application/pdf") return File(kept.Value.Content, kt);
                return File(kept.Value.Content, "application/octet-stream", SafeFileName(media.File) ?? "file");
            }
            var cfg = LeadInbox.Wa(_settings, config);
            if (!cfg.IsConfigured) return StatusCode(503, new { message = "WhatsApp isn't connected." });
            var client = http.CreateClient("meta");

            using var infoReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{cfg.ApiVersion}/{Uri.EscapeDataString(media.Id)}");
            infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            using var infoRes = await client.SendAsync(infoReq, ct);
            if (!infoRes.IsSuccessStatusCode)
                return StatusCode(410, new { message = "WhatsApp no longer has this file (Meta keeps them about 30 days). It is still on the phone that received it." });
            using var info = JsonDocument.Parse(await infoRes.Content.ReadAsStringAsync(ct));
            var url = info.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            var mime = (info.RootElement.TryGetProperty("mime_type", out var mt) ? mt.GetString() : null) ?? media.Mime ?? "application/octet-stream";
            var size = info.RootElement.TryGetProperty("file_size", out var fs) && fs.TryGetInt64(out var n) ? n : 0;
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return StatusCode(502, new { message = "WhatsApp didn't give the file." });
            if (size > MaxMediaBytes) return StatusCode(413, new { message = "This file is too big to open here. See it on the phone." });

            using var fileReq = new HttpRequestMessage(HttpMethod.Get, url);
            fileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            using var fileRes = await client.SendAsync(fileReq, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!fileRes.IsSuccessStatusCode) return StatusCode(502, new { message = "WhatsApp didn't give the file." });
            if (fileRes.Content.Headers.ContentLength > MaxMediaBytes) return StatusCode(413, new { message = "This file is too big to open here. See it on the phone." });
            var bytes = await fileRes.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > MaxMediaBytes) return StatusCode(413, new { message = "This file is too big to open here. See it on the phone." });

            // Only what a browser can show safely is shown inline; anything else downloads.
            var type = mime.Split(';')[0].Trim().ToLowerInvariant();
            var inline = type is "image/jpeg" or "image/png" or "image/webp" or "video/mp4" or "video/3gpp" or "audio/ogg" or "audio/mpeg" or "audio/mp4" or "audio/aac" or "audio/amr" or "application/pdf";
            Response.Headers["Cache-Control"] = "private, max-age=3600";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            if (inline) return File(bytes, type);
            var name = SafeFileName(media.File) ?? "whatsapp-file";
            return File(bytes, "application/octet-stream", name);
        }

        private const long MaxMediaBytes = 25 * 1024 * 1024;

        private static string? SafeFileName(string? f)
        {
            if (string.IsNullOrWhiteSpace(f)) return null;
            var s = Regex.Replace(System.IO.Path.GetFileName(f.Trim()), @"[^\w.\- ]", "_");
            return s.Length == 0 ? null : s.Length > 100 ? s[..100] : s;
        }

        [HttpPost("conversations/{phone}/read")]
        public async Task<IActionResult> Read(string phone, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            c.Unread = 0;
            if (c.LeadId != null)
            {
                var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == c.LeadId, ct);
                if (l != null) l.Unread = 0;
            }
            var me = User.AgentIdOf();
            var refs = new List<string> { c.Phone };
            if (c.LeadId != null) refs.Add(c.LeadId.Value.ToString());
            foreach (var n in await _db.Notifications.Where(n => n.UserId == me && n.Kind == "lead" && n.ReadAt == null && n.RefId != null && refs.Contains(n.RefId)).ToListAsync(ct))
                n.ReadAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true });
        }

        /// <summary>After the desk replies: the conversation (and the lead, if any) counts as answered and gets an owner.</summary>
        private async Task AfterReplyAsync(WaConversation c, WaMessage msg, CancellationToken ct)
        {
            if (msg.Status != "sent") return;
            var me = User.AgentIdOf();
            c.Unread = 0;
            c.AssignedTo ??= me;
            if (c.LeadId == null) return;
            var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == c.LeadId, ct);
            if (l == null) return;
            var hadOwner = l.OwnerId != null;
            LeadInbox.Touch(l, me, true);
            if (!hadOwner && l.OwnerId == me) _db.LeadActivities.Add(new LeadActivity { LeadId = l.Id, Kind = "owner", Text = "Took this lead (replied in the WhatsApp inbox)", By = me });
            l.LastMessage = "You: " + LeadInbox.Shorten(msg.Text, 150);
            l.Unread = 0;
        }

        [HttpPost("conversations/{phone}/text")]
        public async Task<IActionResult> SendText(string phone, [FromBody] WaTextDto dto, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            var text = (dto.Text ?? "").Trim();
            if (text.Length == 0) return BadRequest(new { message = "Write a message first." });
            if (text.Length > 4000) return BadRequest(new { message = "That's too long for one WhatsApp message." });
            if (!WindowOpen(c)) return BadRequest(new { message = "It's been more than 24 hours since they last wrote. WhatsApp only allows an approved template now.", windowClosed = true });
            var msg = await _outbox.SendTextAsync(c.Phone, text, "inbox", User.AgentIdOf(), c.LeadId, ct);
            await AfterReplyAsync(c, msg, ct);
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the message." });
            return Ok(new { id = msg.Id });
        }

        // ─── Documents: saved files the desk sends in two taps, and files sent in a chat ───

        public class WaDoc
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string FileKey { get; set; } = "";
            public string Mime { get; set; } = "";
            public string FileName { get; set; } = "";
            public long Size { get; set; }
            public string? By { get; set; }
            public DateTime At { get; set; }
        }

        private const string DocsKey = "whatsapp.documents";
        private const long MaxDocBytes = 16L << 20;

        private List<WaDoc> Docs()
        {
            var raw = _settings.Get(DocsKey);
            if (string.IsNullOrWhiteSpace(raw)) return new();
            try { return JsonSerializer.Deserialize<List<WaDoc>>(raw) ?? new(); } catch (JsonException) { return new(); }
        }

        private static string? DocMime(byte[] b)
        {
            var m = MetaUpload.Sniff(b);
            if (m is "image/jpeg" or "image/png" or "application/pdf") return m;
            if (b.Length > 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "image/webp";
            return null;
        }

        private static async Task<(byte[]? Bytes, string? Mime, string? Error)> ReadDocAsync(IFormFile? file, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return (null, null, "Choose a file.");
            if (file.Length > MaxDocBytes) return (null, null, "WhatsApp takes files up to 16 MB.");
            await using var ms = new System.IO.MemoryStream();
            await file.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var mime = DocMime(bytes);
            if (mime == null) return (null, null, "Send a PDF or a photo (JPG, PNG or WebP).");
            if (mime.StartsWith("image/") && bytes.Length > 5L << 20) return (null, null, "Photos can be up to 5 MB on WhatsApp.");
            return (bytes, mime, null);
        }

        /// <summary>The saved documents anyone on the desk can send: OPD timings, maps, camp posters, leaflets.</summary>
        [HttpGet("documents")]
        public IActionResult ListDocuments()
            => Ok(Docs().OrderByDescending(d => d.At).Select(d => new { id = d.Id, name = d.Name, mime = d.Mime, fileName = d.FileName, size = d.Size, at = d.At }));

        [HttpPost("documents")]
        [RequestSizeLimit(17 * 1024 * 1024)]
        public async Task<IActionResult> AddDocument([FromForm] IFormFile? file, [FromForm] string? name, [FromServices] IFileStore files, CancellationToken ct)
        {
            var (bytes, mime, err) = await ReadDocAsync(file, ct);
            if (bytes == null) return BadRequest(new { message = err });
            var fileName = MetaUpload.SafeName(file!.FileName, mime == "application/pdf" ? "document.pdf" : "photo");
            var label = (name ?? "").Trim();
            if (label.Length == 0) label = System.IO.Path.GetFileNameWithoutExtension(fileName);
            if (label.Length > 80) label = label[..80];
            await using var stream = new System.IO.MemoryStream(bytes);
            var key = await files.SaveAsync("wa-documents", $"{Guid.NewGuid():N}-{fileName}", stream, mime!, ct);
            var list = Docs();
            if (list.Count >= 200) return BadRequest(new { message = "Up to 200 saved documents. Remove one first." });
            var doc = new WaDoc { Id = Guid.NewGuid().ToString("N")[..12], Name = label, FileKey = key, Mime = mime!, FileName = fileName, Size = bytes.Length, By = User.AgentIdOf(), At = DateTime.UtcNow };
            list.Add(doc);
            await _settings.SetAsync(new Dictionary<string, string?> { [DocsKey] = JsonSerializer.Serialize(list) }, WhatsAppConfig.SecretKeys.ToList(), User.AgentIdOf(), ct);
            return Ok(new { id = doc.Id, name = doc.Name });
        }

        /// <summary>Takes a document off the list (the stored file stays: nothing is deleted).</summary>
        [HttpPost("documents/{id}/remove")]
        public async Task<IActionResult> RemoveDocument(string id, CancellationToken ct)
        {
            var list = Docs();
            if (list.RemoveAll(d => d.Id == id) == 0) return NotFound();
            await _settings.SetAsync(new Dictionary<string, string?> { [DocsKey] = JsonSerializer.Serialize(list) }, WhatsAppConfig.SecretKeys.ToList(), User.AgentIdOf(), ct);
            return Ok(new { ok = true });
        }

        [HttpGet("documents/{id}/file")]
        public async Task<IActionResult> DocumentFile(string id, [FromServices] IFileStore files, CancellationToken ct)
        {
            var d = Docs().FirstOrDefault(x => x.Id == id);
            if (d == null) return NotFound();
            var f = await files.OpenAsync(d.FileKey, ct);
            if (f == null) return StatusCode(410, new { message = "This file is no longer kept here." });
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(f.Value.Content, d.Mime);
        }

        /// <summary>
        /// Sends a document or photo in an open chat: a file picked now, or one of the saved documents (docId). WhatsApp only
        /// allows this within 24 hours of their last message.
        /// </summary>
        [HttpPost("conversations/{phone}/document")]
        [RequestSizeLimit(17 * 1024 * 1024)]
        public async Task<IActionResult> SendDocument(string phone, [FromForm] IFormFile? file, [FromForm] string? docId, [FromForm] string? caption,
            [FromServices] IFileStore files, [FromServices] IHttpClientFactory http, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            if (!WindowOpen(c)) return BadRequest(new { message = "It's been more than 24 hours since they last wrote, so WhatsApp only allows an approved template. Send one first; when they reply you can send files.", windowClosed = true });
            if ((caption ?? "").Length > 1000) return BadRequest(new { message = "The caption is too long." });
            byte[] bytes; string mime; string fileName; string key;
            if (!string.IsNullOrWhiteSpace(docId))
            {
                var d = Docs().FirstOrDefault(x => x.Id == docId);
                if (d == null) return NotFound(new { message = "That document isn't in the list any more." });
                var f = await files.OpenAsync(d.FileKey, ct);
                if (f == null) return StatusCode(410, new { message = "That document's file is no longer kept here." });
                await using (var s = f.Value.Content) { await using var ms = new System.IO.MemoryStream(); await s.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
                mime = d.Mime; fileName = d.FileName; key = d.FileKey;
            }
            else
            {
                var (b, m, err) = await ReadDocAsync(file, ct);
                if (b == null) return BadRequest(new { message = err });
                bytes = b; mime = m!;
                fileName = MetaUpload.SafeName(file!.FileName, mime == "application/pdf" ? "document.pdf" : "photo");
                await using var stream = new System.IO.MemoryStream(bytes);
                key = await files.SaveAsync("wa-sent", $"{Guid.NewGuid():N}-{fileName}", stream, mime, ct);
            }
            var msg = await _outbox.SendMediaAsync(http, c.Phone, bytes, mime, fileName, caption, key, "inbox", User.AgentIdOf(), c.LeadId, ct);
            await AfterReplyAsync(c, msg, ct);
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the file." });
            return Ok(new { id = msg.Id });
        }

        private static readonly string[] HumanSources = { "inbox", "lead", "resend" };

        /// <summary>
        /// Vita writes a reply for this chat; the person reads it, edits it and sends it (nothing is sent here). Vita sees the
        /// last messages only (names, numbers and addresses are removed before the AI sees them), answers from the
        /// hospital's records, and says when a person must deal with it instead.
        /// </summary>
        [HttpPost("conversations/{phone}/suggest")]
        public async Task<IActionResult> Suggest(string phone, [FromServices] System.Net.Http.IHttpClientFactory http,
            [FromServices] Microsoft.Extensions.Options.IOptions<AgentsSettings> agents, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            var cfg = agents.Value;
            if (OrgScope.Current?.Database != null) return StatusCode(503, new { message = "Vita isn't available for your organisation yet." });
            if (string.IsNullOrWhiteSpace(cfg.Secret)) return StatusCode(503, new { message = "Vita isn't connected yet (the agents service isn't set up on the server)." });
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => m.Phone == c.Phone && m.Status != "blocked")
                .OrderByDescending(m => m.CreatedAt).Take(10).ToListAsync(ct);
            msgs.Reverse();
            if (!msgs.Any(m => m.Direction == "in")) return BadRequest(new { message = "They haven't written anything yet." });
            var body = new
            {
                audience = c.PartnerClientId != null && c.LeadId == null ? "partner" : "patient",
                messages = msgs.Select(m => new
                {
                    direction = m.Direction,
                    by = m.Direction == "in" ? "person" : m.SentBy != null && m.SentBy.StartsWith("ai:") ? "vita" : HumanSources.Contains(m.Source) && m.SentBy != null ? "desk" : "auto",
                    text = m.Text.Length > 2000 ? m.Text[..2000] : m.Text,
                }),
            };
            try
            {
                var client = http.CreateClient("agents");
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, cfg.Url.TrimEnd('/') + "/v1/draft")
                {
                    Content = System.Net.Http.Json.JsonContent.Create(body),
                };
                req.Headers.Add("X-Agents-Secret", cfg.Secret);
                using var res = await client.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if ((int)res.StatusCode == 409) return Conflict(new { message = "Vita is stopped (Stop all on the Vita agents page)." });
                if (!res.IsSuccessStatusCode) return StatusCode(502, new { message = "Vita couldn't write a reply just now. Please write it yourself." });
                return Content(text, "application/json");
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return StatusCode(503, new { message = "Vita isn't answering right now. Please write the reply yourself." });
            }
        }

        private string? CheckTemplate(WaTemplateSendDto dto)
        {
            if (!TemplateName.IsMatch(dto.Template ?? "")) return "Pick a template.";
            if (!LangCode.IsMatch(dto.Language ?? "")) return "Unknown template language.";
            if (dto.Values.Count > 10 || dto.Values.Any(v => (v ?? "").Length > 500)) return "Too many or too long values.";
            if (dto.Values.Any(string.IsNullOrWhiteSpace)) return "Fill in every value.";
            return null;
        }

        [HttpPost("conversations/{phone}/template")]
        public async Task<IActionResult> SendTemplate(string phone, [FromBody] WaTemplateSendDto dto, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            var err = CheckTemplate(dto);
            if (err != null) return BadRequest(new { message = err });
            var preview = LeadInbox.Shorten(string.IsNullOrWhiteSpace(dto.Preview) ? $"Template {dto.Template}" : dto.Preview, 1500);
            var msg = await _outbox.SendTemplateAsync(c.Phone, dto.Template, dto.Language, dto.Values.Select(v => v.Trim()).ToList(), preview, "inbox", User.AgentIdOf(), c.LeadId, null, ct);
            await AfterReplyAsync(c, msg, ct);
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the message." });
            return Ok(new { id = msg.Id });
        }

        /// <summary>Message someone who hasn't written yet: only an approved template can start a conversation.</summary>
        [HttpPost("conversations")]
        public async Task<IActionResult> Start([FromBody] WaNewConversationDto dto, CancellationToken ct)
        {
            var phone = LeadInbox.NormalizePhone(dto.Phone);
            if (phone == null) return BadRequest(new { message = "Enter a 10-digit mobile number." });
            var err = CheckTemplate(dto);
            if (err != null) return BadRequest(new { message = err });
            var c = await _outbox.ConversationAsync(phone, dto.Name, ct);
            var preview = LeadInbox.Shorten(string.IsNullOrWhiteSpace(dto.Preview) ? $"Template {dto.Template}" : dto.Preview, 1500);
            var msg = await _outbox.SendTemplateAsync(phone, dto.Template, dto.Language, dto.Values.Select(v => v.Trim()).ToList(), preview, "inbox", User.AgentIdOf(), c.LeadId, null, ct);
            c.AssignedTo ??= User.AgentIdOf();
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "WhatsApp didn't accept the message.", phone });
            return Ok(new { phone });
        }

        [HttpPatch("conversations/{phone}")]
        public async Task<IActionResult> Update(string phone, [FromBody] WaConversationUpdateDto dto, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            if (dto.AssignedTo != null)
            {
                var to = dto.AssignedTo.Length == 0 ? null : dto.AssignedTo;
                if (to != null && !await _db.Agents.AnyAsync(a => a.AgentId == to && a.IsActive, ct)) return BadRequest(new { message = "That person isn't active." });
                c.AssignedTo = to;
            }
            if (dto.Status is "open" or "done") { c.Status = dto.Status; if (dto.Status == "done") c.Unread = 0; }
            if (dto.OptOut != null)
            {
                c.OptOut = dto.OptOut.Value;
                if (c.LeadId != null) { var l = await _db.Leads.FirstOrDefaultAsync(x => x.Id == c.LeadId, ct); if (l != null) l.OptOut = c.OptOut; }
            }
            if (!string.IsNullOrWhiteSpace(dto.Name)) c.Name = dto.Name.Trim()[..Math.Min(120, dto.Name.Trim().Length)];
            if (dto.Labels != null || dto.AddLabels != null || dto.RemoveLabels != null)
                c.Labels = ChatLabels.Apply(c.Labels, dto.Labels, dto.AddLabels, dto.RemoveLabels);
            var me = User.AgentIdOf();
            if (dto.Notes != null) { c.Notes = ChatLabels.Trim(dto.Notes); c.NotesAt = DateTime.UtcNow; c.NotesBy = me; }
            if (!string.IsNullOrWhiteSpace(dto.AddNote))
            {
                var who = await _db.Agents.AsNoTracking().Where(a => a.AgentId == me).Select(a => a.Name).FirstOrDefaultAsync(ct);
                var first = (who ?? "Desk").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Desk";
                var line = dto.AddNote.Trim();
                c.Notes = ChatLabels.AppendNote(c.Notes, line.Length > 300 ? line[..300] : line, first, DateTime.UtcNow);
                c.NotesAt = DateTime.UtcNow; c.NotesBy = me;
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true, labels = ChatLabels.Parse(c.Labels), notes = c.Notes });
        }

        /// <summary>Turns a conversation into a lead in the Leads inbox (or returns the existing one).</summary>
        [HttpPost("conversations/{phone}/lead")]
        public async Task<IActionResult> MakeLead(string phone, CancellationToken ct)
        {
            var c = await FindAsync(phone, ct);
            if (c == null) return NotFound();
            var existing = await _db.Leads.FirstOrDefaultAsync(l => l.Phone == c.Phone, ct);
            if (existing != null) { c.LeadId = existing.Id; await _db.SaveChangesAsync(ct); return Ok(new { id = existing.Id, existed = true }); }
            var me = User.AgentIdOf();
            var now = DateTime.UtcNow;
            var lead = new Lead
            {
                Name = c.Name, Phone = c.Phone, Source = c.PartnerClientId != null ? "partner" : "whatsapp", PartnerClientId = c.PartnerClientId,
                OwnerId = c.AssignedTo ?? me, CreatedBy = me, CreatedAt = now, LastActivityAt = now, LastInboundAt = c.LastInboundAt,
                LastMessage = c.LastMessage, Note = c.LastDirection == "in" ? c.LastMessage : null, Status = "new",
            };
            _db.Leads.Add(lead);
            _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "created", By = me, CreatedAt = now, Text = "Made a lead from the WhatsApp inbox" });
            c.LeadId = lead.Id;
            foreach (var m in await _db.WaMessages.Where(m => m.Phone == c.Phone && m.LeadId == null).ToListAsync(ct)) m.LeadId = lead.Id;
            await _db.SaveChangesAsync(ct);
            return Ok(new { id = lead.Id, existed = false });
        }

        // ─── Message log ───
        [HttpGet("messages")]
        public async Task<IActionResult> Messages([FromQuery] string? direction, [FromQuery] string? status, [FromQuery] string? source, [FromQuery] string? q,
            [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            var list = _db.WaMessages.AsNoTracking().AsQueryable();
            if (direction is "in" or "out") list = list.Where(m => m.Direction == direction);
            if (!string.IsNullOrWhiteSpace(status)) list = status == "problem" ? list.Where(m => m.Status == "failed" || m.Status == "blocked") : list.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(source)) list = source == "rule" ? list.Where(m => m.Source.StartsWith("rule:")) : list.Where(m => m.Source == source);
            if (from != null) list = list.Where(m => m.CreatedAt >= DateTime.SpecifyKind(from.Value, DateTimeKind.Utc));
            if (to != null) list = list.Where(m => m.CreatedAt < DateTime.SpecifyKind(to.Value, DateTimeKind.Utc));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim().ToLower();
                var digits = new string(s.Where(char.IsDigit).ToArray());
                list = list.Where(m => m.Text.ToLower().Contains(s) || (digits.Length >= 4 && m.Phone.Contains(digits)) || (m.TemplateName != null && m.TemplateName.Contains(s)));
            }
            var total = await list.CountAsync(ct);
            var rows = await list.OrderByDescending(m => m.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            var phones = rows.Select(r => r.Phone).Distinct().ToList();
            var convNames = await _db.WaConversations.AsNoTracking().Where(c => phones.Contains(c.Phone)).ToDictionaryAsync(c => c.Phone, c => c.Name, ct);
            var names = await NamesAsync(rows.Select(r => r.SentBy), ct);

            var since = DateTime.UtcNow.AddDays(-7);
            var week = await _db.WaMessages.AsNoTracking().Where(m => m.Direction == "out" && m.CreatedAt >= since).GroupBy(m => m.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
            int n(string k) => week.FirstOrDefault(w => w.Key == k)?.N ?? 0;
            var received7 = await _db.WaMessages.CountAsync(m => m.Direction == "in" && m.CreatedAt >= since, ct);
            return Ok(new
            {
                items = rows.Select(m => new
                {
                    id = m.Id, at = m.CreatedAt, phone = m.Phone, name = convNames.GetValueOrDefault(m.Phone), direction = m.Direction, type = m.Type,
                    source = m.Source, template = m.TemplateName, text = m.Text, status = m.Status, error = m.Error,
                    byName = m.SentBy != null ? names.GetValueOrDefault(m.SentBy) : null, leadId = m.LeadId,
                    canResend = m.Direction == "out" && (m.Status == "failed" || m.Status == "blocked") && (m.TemplateName != null || m.Type == "text"),
                }),
                total, page, pageSize,
                week = new { sent = n("sent") + n("delivered") + n("read"), delivered = n("delivered") + n("read"), read = n("read"), failed = n("failed"), blocked = n("blocked"), received = received7 },
            });
        }

        [HttpPost("messages/{id:guid}/resend")]
        public async Task<IActionResult> Resend(Guid id, CancellationToken ct)
        {
            var m = await _db.WaMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m == null) return NotFound();
            if (m.Direction != "out" || (m.Status != "failed" && m.Status != "blocked")) return BadRequest(new { message = "Only messages that didn't go out can be sent again." });
            WaMessage msg;
            if (m.TemplateName != null)
            {
                var values = string.IsNullOrEmpty(m.ParamsJson) ? new List<string>() : JsonSerializer.Deserialize<List<string>>(m.ParamsJson) ?? new List<string>();
                msg = await _outbox.SendTemplateAsync(m.Phone, m.TemplateName, m.TemplateLanguage ?? _outbox.Config.HindiCode, values, m.Text, "resend", User.AgentIdOf(), m.LeadId, m.BroadcastId, ct);
            }
            else
            {
                var c = await FindAsync(m.Phone, ct);
                if (c == null || !WindowOpen(c)) return BadRequest(new { message = "More than 24 hours since they last wrote: send a template from the inbox instead." });
                msg = await _outbox.SendTextAsync(m.Phone, m.Text, "resend", User.AgentIdOf(), m.LeadId, ct);
            }
            await _db.SaveChangesAsync(ct);
            if (msg.Status != "sent") return BadRequest(new { message = msg.Error ?? "Still not sent." });
            return Ok(new { id = msg.Id });
        }

        // ─── Automation & controls ───
        [HttpGet("automation")]
        public async Task<IActionResult> Automation(CancellationToken ct)
        {
            var ids = await LeadInbox.DeskPeopleAsync(_db, _perms, ct);
            var people = await _db.Agents.AsNoTracking().Where(a => ids.Contains(a.AgentId)).OrderBy(a => a.Name).Select(a => new { agentId = a.AgentId, name = a.Name, role = a.Role }).ToListAsync(ct);
            var cfg = _outbox.Config;
            return Ok(new { rules = _outbox.Rules, people, autoReply = cfg.AutoReply, connected = cfg.IsConfigured });
        }

        [HttpPut("automation")]
        [PageAccess(Pages.WhatsApp)]
        public async Task<IActionResult> SaveAutomation([FromBody] WaAutomation dto, CancellationToken ct)
        {
            var current = _outbox.Rules;
            if (dto.DailyTemplateLimit < 0 || dto.DailyTemplateLimit > 100000) return BadRequest(new { message = "Daily limit must be between 0 (no limit) and 100,000." });
            if (dto.ReplyTargetMinutes < 1 || dto.ReplyTargetMinutes > 1440) return BadRequest(new { message = "Reply target must be between 1 minute and 24 hours." });
            if (WaAutomation.ParseTime(dto.OfficeStart) == null || WaAutomation.ParseTime(dto.OfficeEnd) == null) return BadRequest(new { message = "Office hours look like 09:00 and 18:00." });
            if (WaAutomation.ParseTime(dto.OfficeStart) >= WaAutomation.ParseTime(dto.OfficeEnd)) return BadRequest(new { message = "Office hours must end after they start." });
            if (dto.OfficeDays.Any(d => d < 0 || d > 6)) return BadRequest(new { message = "Unknown day." });
            if ((dto.AfterHoursReply ?? "").Length > 1000) return BadRequest(new { message = "The after-hours reply is too long." });
            if (dto.AssignMode is not ("none" or "balance")) return BadRequest(new { message = "Unknown assignment mode." });
            if (dto.Keywords.Count > 50) return BadRequest(new { message = "Up to 50 keyword replies." });
            foreach (var k in dto.Keywords)
            {
                k.Words = k.Words.Select(w => w.Trim()).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
                if (k.Words.Count == 0) return BadRequest(new { message = "Each keyword reply needs at least one word." });
                if (k.Words.Any(w => w.Length > 40)) return BadRequest(new { message = "Keywords are short words like OPD or timing." });
                if (string.IsNullOrWhiteSpace(k.Reply) || k.Reply.Length > 1000) return BadRequest(new { message = $"Write a reply (up to 1,000 characters) for “{k.Words[0]}”." });
                if (string.IsNullOrWhiteSpace(k.Id) || k.Id.Length > 20 || !k.Id.All(char.IsLetterOrDigit)) k.Id = Guid.NewGuid().ToString("n")[..8];
            }
            dto.StopWords = dto.StopWords.Select(w => w.Trim()).Where(w => w.Length > 0 && w.Length <= 30).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
            if (dto.StopWords.Count == 0) dto.StopWords = new WaAutomation().StopWords;
            dto.AssignTo = dto.AssignTo.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().Take(50).ToList();
            // The pause switch has its own button (and keeps who paused it).
            dto.Paused = current.Paused;
            dto.PausedBy = current.PausedBy;
            dto.PausedAt = current.PausedAt;
            await dto.SaveAsync(_settings, User.AgentIdOf(), ct);
            return Ok(new { ok = true });
        }

        [HttpPost("pause")]
        [PageAccess(Pages.WhatsApp)]
        public async Task<IActionResult> Pause([FromBody] WaPauseDto dto, CancellationToken ct)
        {
            var rules = _outbox.Rules;
            rules.Paused = dto.Paused;
            rules.PausedBy = dto.Paused ? User.AgentIdOf() : null;
            rules.PausedAt = dto.Paused ? DateTime.UtcNow : null;
            await rules.SaveAsync(_settings, User.AgentIdOf(), ct);
            return Ok(new { paused = rules.Paused });
        }
    }
}
