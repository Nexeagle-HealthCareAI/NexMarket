using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SeemanchalOutreach.Api.Security;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The leads inbox: everyone who might become a patient, from WhatsApp, a partner's QR code, a camp, an ad or
    /// a call to the desk. Shared by the leads API and the WhatsApp webhook.
    /// </summary>
    public static class LeadInbox
    {
        public static readonly string[] Statuses = { "new", "contacted", "appointment", "arrived", "admitted", "lost" };
        public static readonly string[] Open = { "new", "contacted", "appointment" };
        public static readonly string[] Sources = { "whatsapp", "partner_qr", "partner", "ad", "camp", "missed_call", "walk_in", "desk", "agent", "web",
            "fb_form", "ig_form", "facebook", "instagram", "google_listing", "google_ads", "link" };

        public static string StatusLabel(string s) => s switch
        {
            "new" => "New",
            "contacted" => "Contacted",
            "appointment" => "Appointment booked",
            "arrived" => "Arrived",
            "admitted" => "Admitted",
            "lost" => "Not interested",
            _ => s,
        };

        public static string SourceLabel(string s) => s switch
        {
            "whatsapp" => "WhatsApp",
            "partner_qr" => "Partner QR code",
            "partner" => "Partner",
            "ad" => "Facebook / Instagram ad",
            "broadcast" => "WhatsApp broadcast",
            "camp" => "Health camp",
            "missed_call" => "Missed call",
            "walk_in" => "Walk-in",
            "desk" => "Call to desk",
            "agent" => "Field agent",
            "web" => "Website",
            "fb_form" => "Facebook lead form",
            "ig_form" => "Instagram lead form",
            "facebook" => "Facebook message",
            "instagram" => "Instagram message",
            "google_listing" => "Google search / Maps",
            "google_ads" => "Google ad",
            "link" => "Tracked link",
            "centre" => "Another centre",
            _ => s,
        };

        /// <summary>Any Indian mobile format → 91XXXXXXXXXX, or null.</summary>
        public static string? NormalizePhone(string? phone)
        {
            if (string.IsNullOrWhiteSpace(phone)) return null;
            var digits = new string(phone.Where(char.IsDigit).ToArray()).TrimStart('0');
            if (digits.Length == 10) return "91" + digits;
            if (digits.Length == 12 && digits.StartsWith("91")) return digits;
            return null;
        }

        public static string Last10(string phone) => phone.Length >= 10 ? phone[^10..] : phone;

        /// <summary>WhatsApp lets the hospital reply freely for 24 hours after the person's last message.</summary>
        public static bool WindowOpen(Lead l) => l.LastInboundAt != null && l.LastInboundAt > DateTime.UtcNow.AddHours(-24);

        // ─── Codes on QR posters and links ───
        private const string CodeChars = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I/L
        private static readonly Regex RefRx = new(@"\b(?:ref|referral|code|कोड)\s*[:#\-]?\s*([A-Za-z0-9][A-Za-z0-9\-]{2,15})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CampRx = new(@"\bcamp\s*[:#\-]\s*([^\n\r]{2,60})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string NewCode() => "G" + new string(Enumerable.Range(0, 5).Select(_ => CodeChars[RandomNumberGenerator.GetInt32(CodeChars.Length)]).ToArray());

        /// <summary>How a tracked link shows on its leads: "IG-BIO · Instagram bio" (the code first, so the report can group by it).</summary>
        public static string LinkRef(TrackedLink l) => $"{l.Code} · {l.Name}";

        /// <summary>The code of a tracked link from a lead's source detail, or null.</summary>
        public static string? LinkCodeOf(string? sourceRef) =>
            string.IsNullOrWhiteSpace(sourceRef) ? null : sourceRef.Split(" · ", 2)[0].Trim().ToUpperInvariant();

        /// <summary>
        /// Google as the source: the website's own codes (GGL-WEB for a visit from Google search or Maps, GGL-AD after a Google ad
        /// click) or a tracked link made for Google (the Business Profile's website or WhatsApp button). Null otherwise.
        /// </summary>
        public static string? GoogleSourceOf(string? code, TrackedLink? link) =>
            code == "GGL-AD" ? "google_ads" : code == "GGL-WEB" ? "google_listing" : link?.Channel == "google" ? "google_listing" : null;

        public static (string? Ref, string? Camp) ParseTags(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return (null, null);
            var r = RefRx.Match(text);
            var c = CampRx.Match(text);
            return (r.Success ? r.Groups[1].Value.ToUpperInvariant() : null, c.Success ? c.Groups[1].Value.Trim().TrimEnd('.', '!') : null);
        }

        /// <summary>The WhatsApp connection and messages, from WhatsApp → Account setup (or the server configuration).</summary>
        public static WhatsAppConfig Wa(IAppSettings settings, IConfiguration config) => WhatsAppConfig.Load(settings, k => config[k]);

        /// <summary>The hospital's WhatsApp number as people dial it, digits only.</summary>
        public static string? DisplayPhone(WhatsAppConfig wa) => NormalizePhone(wa.DisplayPhone);

        /// <summary>A wa.me link that opens a chat with the hospital, the message already typed in.</summary>
        public static string? WaLink(WhatsAppConfig wa, string message)
        {
            var phone = DisplayPhone(wa);
            return phone == null ? null : $"https://wa.me/{phone}?text={Uri.EscapeDataString(message)}";
        }

        public static string QrMessage(WhatsAppConfig wa, string? code, string? camp)
        {
            var greeting = wa.QrGreeting;
            if (!string.IsNullOrWhiteSpace(code)) return $"{greeting}\nRef: {code}";
            if (!string.IsNullOrWhiteSpace(camp)) return $"{greeting}\nCamp: {camp}";
            return greeting;
        }

        /// <summary>Office people who work the leads inbox: admins, and anyone who can open the Referral desk or WhatsApp pages.</summary>
        public static async Task<List<string>> DeskPeopleAsync(IMarketingDbContext db, IPermissionService perms, CancellationToken ct)
        {
            var people = await db.Agents.AsNoTracking().Where(a => a.IsActive).Select(a => new { a.AgentId, a.Role }).ToListAsync(ct);
            var result = new List<string>();
            var cache = new Dictionary<string, bool>();
            foreach (var p in people)
            {
                var role = RoleChecks.CanonicalDashboardRole(p.Role);
                if (role == null) continue;
                if (role == RoleChecks.Admin) { result.Add(p.AgentId); continue; }
                if (!cache.TryGetValue(role, out var ok))
                {
                    var levels = await perms.GetLevelsAsync(role);
                    ok = (levels.TryGetValue(Pages.Desk, out var d) && d >= Pages.View) || (levels.TryGetValue(Pages.WhatsApp, out var w) && w >= Pages.View);
                    cache[role] = ok;
                }
                if (ok) result.Add(p.AgentId);
            }
            return result;
        }

        public static string Shorten(string? s, int n = 120) => string.IsNullOrEmpty(s) ? "" : s.Length > n ? s[..n] + "…" : s;

        public class Inbound
        {
            public string From { get; set; } = string.Empty;
            public string? ProfileName { get; set; }
            public string Type { get; set; } = "text";
            public string Text { get; set; } = string.Empty;
            public string? WaMessageId { get; set; }
            /// <summary>Set when they tapped a Click-to-WhatsApp ad.</summary>
            public string? AdRef { get; set; }
            /// <summary>A photo, video, voice note or document: Meta's media id, kept so the inbox can show it (Meta keeps it 30 days).</summary>
            /// <summary>Click-to-WhatsApp ad: Meta's ad ID, the ad's link and the click ID (ctwa_clid), from the message's referral.</summary>
            public string? AdId { get; set; }
            public string? AdUrl { get; set; }
            public string? AdClickId { get; set; }
            public string? MediaId { get; set; }
            public string? MediaMime { get; set; }
            public string? MediaFile { get; set; }
            /// <summary>The doctor's own number (where patient alerts go): kept in the inbox, but never a lead and never auto-answered.</summary>
            public bool Staff { get; set; }
            /// <summary>The id of the reply button or list row they tapped, when they tapped one.</summary>
            public string? ReplyId { get; set; }
            /// <summary>The WhatsApp booking chat answers this message itself: no instant or keyword reply.</summary>
            public bool NoAutoReply { get; set; }
        }

        /// <summary>What is kept on an incoming message about its photo or file (in ParamsJson; incoming messages have no template values).</summary>
        public static string? MediaJson(Inbound m) => string.IsNullOrWhiteSpace(m.MediaId) ? null
            : System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?> { ["mediaId"] = m.MediaId, ["mime"] = m.MediaMime, ["file"] = m.MediaFile });

        /// <summary>The media id kept on an incoming message, or null.</summary>
        public static (string Id, string? Mime, string? File)? MediaOf(WaMessage m)
        {
            if (string.IsNullOrEmpty(m.ParamsJson) || !(m.Direction == "in" ? m.ParamsJson.Contains("mediaId") : m.ParamsJson.Contains("fileKey"))) return null;
            try
            {
                var d = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string?>>(m.ParamsJson);
                var id = d?.GetValueOrDefault(m.Direction == "in" ? "mediaId" : "fileKey");
                return string.IsNullOrWhiteSpace(id) ? null : (id!, d!.GetValueOrDefault("mime"), d.GetValueOrDefault("file"));
            }
            catch (System.Text.Json.JsonException) { return null; }
        }

        public class IngestResult
        {
            public Lead? Lead { get; set; }
            public WaConversation? Conversation { get; set; }
            public bool Stop { get; set; }
            public bool IsNew { get; set; }
        }

        /// <summary>
        /// A message someone sent to the hospital's WhatsApp number. Saves it in their conversation, finds or creates
        /// their lead (credited to a partner when it carries their code), applies the automation rules (assignment,
        /// instant and keyword replies), and tells the owner, or the desk when nobody has it yet.
        /// </summary>
        public static async Task<IngestResult> IngestAsync(IMarketingDbContext db, IPermissionService perms, INotifier notifier, WhatsAppOutbox outbox,
            Inbound m, CancellationToken ct)
        {
            var result = new IngestResult();
            var phone = NormalizePhone(m.From) ?? m.From;
            if (!string.IsNullOrEmpty(m.WaMessageId) && await db.WaMessages.AnyAsync(x => x.WaMessageId == m.WaMessageId, ct)) return result; // WhatsApp retried

            var rules = outbox.Rules;
            var cfg = outbox.Config;
            var now = DateTime.UtcNow;
            var isStop = rules.IsStop(m.Text);
            result.Stop = isStop;

            var conv = await outbox.ConversationAsync(phone, m.ProfileName, ct);
            result.Conversation = conv;
            conv.LastMessage = Shorten(m.Text, 160);
            conv.LastDirection = "in";
            conv.LastMessageAt = now;
            conv.LastInboundAt = now;
            conv.Unread++;
            conv.Status = "open";

            var lead = db.Leads.Local.FirstOrDefault(l => l.Phone == phone) ?? await db.Leads.FirstOrDefaultAsync(l => l.Phone == phone, ct);
            var msg = new WaMessage { Phone = phone, Direction = "in", Type = m.Type, Text = m.Text, WaMessageId = m.WaMessageId, Status = "received", Source = "in", CreatedAt = now, ParamsJson = MediaJson(m) };
            db.WaMessages.Add(msg);

            if (isStop)
            {
                conv.OptOut = true;
                if (lead != null)
                {
                    lead.OptOut = true;
                    msg.LeadId = lead.Id;
                    db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", Text = "Asked not to be messaged on WhatsApp (STOP)." });
                }
                Consents.Stopped(db, phone, lead?.Id, m.Text);
                result.Lead = lead;
                return result;
            }
            // The consent register: a first message is a yes to replies about their own care; writing after STOP is a yes again.
            if (!m.Staff) await Consents.WroteAsync(db, phone, lead?.Id, conv.OptOut, ct);
            if (conv.OptOut) conv.OptOut = false; // writing to us again means they're happy to hear back

            var (code, camp) = ParseTags(m.Text);
            OutreachContact? partner = null;
            if (code != null) partner = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.ReferralCode == code && !c.IsMerged, ct);
            // Not a partner's code: a tracked link (Instagram bio, a hoarding's QR, a pamphlet…).
            var link = code != null && partner == null ? await db.TrackedLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code, ct) : null;
            // The website adds GGL-WEB (or GGL-AD after a Google ad click) to its WhatsApp message when the visit came from Google.
            var googleSource = GoogleSourceOf(code, link);
            // "GA-7K2M": the website's code for one Google ad click, so the chat is credited to that click, campaign and keyword.
            var adClick = code != null && partner == null && link == null && GoogleAdsService.IsClickCode(code) ? await db.GoogleAdClicks.FirstOrDefaultAsync(x => x.Code == code, ct) : null;
            if (adClick != null) googleSource = "google_ads";
            // A Click-to-WhatsApp ad that is in the content library: credit that content.
            var adContent = m.AdId != null ? await Attribution.ByAdAsync(db, m.AdId, ct) : null;
            // The sender may be a partner themselves (an ASHA worker or RMP doctor writing about a patient).
            var last10 = Last10(phone);
            var senderPartner = partner == null
                ? await db.Contacts.AsNoTracking().Where(c => c.Phone != null && c.Phone.EndsWith(last10) && !c.IsMerged).FirstOrDefaultAsync(ct)
                : null;
            if (senderPartner != null) conv.PartnerClientId ??= senderPartner.ClientId;

            // A partner just chatting (no patient code, no camp) stays a conversation unless the rules say otherwise.
            var makeLead = !m.Staff && (lead != null || partner != null || link != null || googleSource != null || camp != null || m.AdRef != null || senderPartner == null || rules.PartnerMessagesAreLeads);
            bool isNew = false, reopened = false;
            if (makeLead)
            {
                isNew = lead == null;
                if (lead == null)
                {
                    lead = new Lead
                    {
                        Phone = phone,
                        Name = !string.IsNullOrWhiteSpace(m.ProfileName) ? m.ProfileName!.Trim() : senderPartner?.Name ?? ("+" + phone),
                        Source = partner != null ? "partner_qr" : googleSource ?? (link != null ? "link" : m.AdRef != null ? "ad" : camp != null ? "camp" : senderPartner != null ? "partner" : "whatsapp"),
                        SourceRef = partner != null ? code : link != null ? LinkRef(link) : adClick != null ? $"Google ad ({code})" : googleSource != null ? "Website, came from Google" : adContent != null && m.AdRef != null ? LinkRef(adContent) : m.AdRef ?? camp,
                        PartnerClientId = partner?.ClientId ?? senderPartner?.ClientId,
                        Note = Shorten(m.Text, 500),
                        CreatedAt = now,
                    };
                    db.Leads.Add(lead);
                    db.LeadActivities.Add(new LeadActivity
                    {
                        LeadId = lead.Id, Kind = "created", CreatedAt = now,
                        Text = partner != null ? $"Messaged on WhatsApp using {partner.Name}'s code {code}"
                            : link != null ? $"Messaged on WhatsApp from the tracked link “{link.Name}” ({link.Code})" : $"Messaged on WhatsApp ({SourceLabel(lead.Source)}{(lead.SourceRef != null ? ": " + lead.SourceRef : "")})",
                    });
                }
                else
                {
                    if (lead.ClosedAt != null && lead.ClosedAt < now.AddDays(-7))
                    {
                        // A new enquiry from someone whose last one was closed a while ago.
                        reopened = true;
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "reopened", Text = $"Wrote again after being marked {StatusLabel(lead.Status).ToLowerInvariant()}; back to New.", CreatedAt = now });
                        lead.Status = "new";
                        lead.ClosedAt = null;
                        lead.FirstResponseAt = null;
                        lead.LostReason = null;
                    }
                    if (partner != null && lead.PartnerClientId == null)
                    {
                        lead.PartnerClientId = partner.ClientId;
                        lead.Source = "partner_qr";
                        lead.SourceRef = code;
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "source", Text = $"Credited to {partner.Name} (code {code})", CreatedAt = now });
                    }
                    if (googleSource != null && link == null && lead.Source == "whatsapp")
                    {
                        lead.Source = googleSource;
                        lead.SourceRef = adClick != null ? $"Google ad ({code})" : "Website, came from Google";
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "source", Text = $"Came from Google through the website ({code})", CreatedAt = now });
                    }
                    if (link != null && lead.Source == "whatsapp")
                    {
                        // Someone who had written before with nothing to go on: now we know where they saw us.
                        lead.Source = googleSource ?? "link";
                        lead.SourceRef = LinkRef(link);
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "source", Text = $"Came from the tracked link “{link.Name}” ({link.Code})", CreatedAt = now });
                    }
                    if (lead.Name.StartsWith("+") && !string.IsNullOrWhiteSpace(m.ProfileName)) lead.Name = m.ProfileName!.Trim();
                }
                msg.LeadId = lead.Id;
                conv.LeadId = lead.Id;
                lead.LastInboundAt = now;
                lead.LastActivityAt = now;
                lead.LastMessage = Shorten(m.Text, 160);
                lead.Unread++;
                if (lead.OptOut) lead.OptOut = false;

                // Automatic assignment: the person (from the chosen list) with the fewest open leads.
                if ((isNew || reopened) && lead.OwnerId == null && rules.AssignMode == "balance" && rules.AssignTo.Count > 0)
                {
                    var pool = await db.Agents.AsNoTracking().Where(a => rules.AssignTo.Contains(a.AgentId) && a.IsActive).Select(a => new { a.AgentId, a.Name }).ToListAsync(ct);
                    if (pool.Count > 0)
                    {
                        var ids = pool.Select(p => p.AgentId).ToList();
                        var load = await db.Leads.AsNoTracking().Where(l => l.OwnerId != null && ids.Contains(l.OwnerId) && Open.Contains(l.Status))
                            .GroupBy(l => l.OwnerId!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
                        var pick = pool.OrderBy(p => load.GetValueOrDefault(p.AgentId)).ThenBy(p => p.Name).First();
                        lead.OwnerId = pick.AgentId;
                        db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "owner", Text = $"Assigned to {pick.Name} automatically", CreatedAt = now.AddMilliseconds(1) });
                    }
                }
                conv.AssignedTo ??= lead.OwnerId;
            }
            result.Lead = lead;
            result.IsNew = isNew;

            // Where this message came from, kept as a touch on the lead (see Attribution).
            if (lead != null)
            {
                if (partner != null) await Attribution.TouchAsync(db, lead.Id, "whatsapp", "partner", ct, @ref: code, detail: partner.Name);
                if (link != null) await Attribution.TouchAsync(db, lead.Id, "whatsapp", "code", ct, link: link);
                if (m.AdRef != null || m.AdId != null)
                    await Attribution.TouchAsync(db, lead.Id, "whatsapp", "ad", ct, link: adContent, adId: m.AdId, @ref: m.AdRef,
                        detail: string.Join(" ", new[] { m.AdClickId != null ? "ctwa_clid=" + m.AdClickId : null, m.AdUrl }.Where(x => x != null)));
                if (camp != null) await Attribution.TouchAsync(db, lead.Id, "camp", "camp", ct, @ref: camp);
                if (adClick != null)
                {
                    await Attribution.TouchAsync(db, lead.Id, "whatsapp", "ad", ct, @ref: adClick.CampaignId ?? "Google ad", detail: adClick.Keyword);
                    var click = adClick.Gclid; // only a gclid can be reported back as a conversion
                    if (click != null && lead.Gclid == null && lead.AdsArrivedSentAt == null) { lead.Gclid = click; lead.GclidAt = adClick.CreatedAt; }
                    if (adClick.LeadId == null) { adClick.LeadId = lead.Id; adClick.UsedAt = now; }
                }
            }

            // "Camp: KSB12" from a camp's QR poster: book them into that camp and confirm.
            string? reply = null, source = null;
            if (camp != null)
            {
                var hc = await CampBook.BookFromWhatsAppAsync(db, camp, phone, m.ProfileName ?? lead?.Name, lead?.Id, partner?.ClientId ?? senderPartner?.ClientId, ct);
                if (hc != null)
                {
                    if (lead != null && lead.Source == "camp") lead.SourceRef = hc.Title;
                    var booked = db.CampPatients.Local.FirstOrDefault(x => x.CampId == hc.Id && x.Phone == phone)
                        ?? await db.CampPatients.AsNoTracking().FirstOrDefaultAsync(x => x.CampId == hc.Id && x.Phone == phone, ct);
                    var when = hc.Date.ToString("d MMM");
                    reply = $"नमस्ते! {hc.Title} में आपका पंजीकरण हो गया है।\nतारीख: {when}, {hc.StartTime}–{hc.EndTime}\nजगह: {hc.Venue ?? hc.Block ?? ""}\nटोकन नंबर: {booked?.Token}\nYou're registered for the camp. Please bring old reports and medicines.";
                    source = "camp";
                }
            }

            // Replies: a keyword rule first (at most once per rule per 12 hours), else the instant reply to a new enquiry.
            var rule = reply == null && !m.NoAutoReply ? rules.Match(m.Text) : null;
            if (rule != null)
            {
                var since = now.AddHours(-12);
                var tag = "rule:" + rule.Id;
                if (!await db.WaMessages.AnyAsync(x => x.Phone == phone && x.Source == tag && x.CreatedAt >= since, ct)) { reply = rule.Reply; source = tag; }
            }
            if (reply == null && (isNew || reopened) && !m.NoAutoReply)
            {
                reply = !rules.InOfficeHours(now) && !string.IsNullOrWhiteSpace(rules.AfterHoursReply) ? rules.AfterHoursReply : cfg.AutoReply;
                source = "auto";
            }
            if (m.Staff) reply = null;
            if (!string.IsNullOrWhiteSpace(reply))
            {
                // The instant reply carries the "Appointment lein" button, which starts the booking chat (WaBookingBot).
                if (source == "auto" && lead != null && outbox.BookingBotOn)
                {
                    // With a welcome picture (Memo), it rides on top of the same message; WhatsApp can't fetch it → sent without.
                    var pic = WaBookingBot.IsImageLink(cfg.AutoReplyImage);
                    var preview = (pic ? "🖼 " : "") + reply!.Trim() + "\n\n[ " + WaBookingBot.StartLabel + " ]";
                    await outbox.SendInteractiveAsync(phone, WaBookingBot.StartButton(reply!.Trim(), cfg.AutoReplyImage), preview, source!, null, lead.Id, ct,
                        pic ? WaBookingBot.StartButton(reply!.Trim()) : null);
                }
                else
                    await outbox.SendTextAsync(phone, reply!.Trim(), source!, null, lead?.Id, ct);
            }

            var owner = lead?.OwnerId ?? conv.AssignedTo;
            var to = owner != null ? new List<string> { owner } : await DeskPeopleAsync(db, perms, ct);
            var partnerName = partner?.Name ?? senderPartner?.Name;
            notifier.Notify(new NotifyJob
            {
                To = to,
                Kind = "lead",
                Title = lead == null ? $"WhatsApp from {senderPartner?.Name ?? conv.Name} (partner)"
                    : isNew || reopened ? $"New lead: {lead.Name}{(partnerName != null && partner != null ? $" (via {partnerName})" : "")}"
                    : $"WhatsApp from {lead.Name}",
                Body = string.IsNullOrEmpty(m.Text) ? "(" + m.Type + ")" : Shorten(m.Text, 200),
                Link = lead != null ? $"lead:{lead.Id}" : $"wa:{phone}",
                RefId = lead?.Id.ToString() ?? phone,
            });
            return result;
        }

        /// <summary>
        /// A new lead with no owner yet: when the WhatsApp automation says "share between people", it goes to whoever on
        /// that list has the fewest open leads. Returns the name of the person picked, or null.
        /// </summary>
        public static async Task<string?> AutoAssignAsync(IMarketingDbContext db, WaAutomation rules, Lead lead, DateTime now, CancellationToken ct)
        {
            if (lead.OwnerId != null || rules.AssignMode != "balance" || rules.AssignTo.Count == 0) return null;
            var pool = await db.Agents.AsNoTracking().Where(a => rules.AssignTo.Contains(a.AgentId) && a.IsActive).Select(a => new { a.AgentId, a.Name }).ToListAsync(ct);
            if (pool.Count == 0) return null;
            var ids = pool.Select(p => p.AgentId).ToList();
            var load = await db.Leads.AsNoTracking().Where(l => l.OwnerId != null && ids.Contains(l.OwnerId) && Open.Contains(l.Status))
                .GroupBy(l => l.OwnerId!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
            var pick = pool.OrderBy(p => load.GetValueOrDefault(p.AgentId)).ThenBy(p => p.Name).First();
            lead.OwnerId = pick.AgentId;
            db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "owner", Text = $"Assigned to {pick.Name} automatically", CreatedAt = now.AddMilliseconds(1) });
            return pick.Name;
        }

        /// <summary>Somebody on the desk did something with a lead: the first time counts as the response time.</summary>
        public static void Touch(Lead l, string by, bool responded)
        {
            var now = DateTime.UtcNow;
            l.LastActivityAt = now;
            if (responded && l.FirstResponseAt == null) l.FirstResponseAt = now;
            if (responded && l.Status == "new") l.Status = "contacted";
            if (l.OwnerId == null) l.OwnerId = by; // whoever replies first takes it
        }
    }
}
