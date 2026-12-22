using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    public class BroadcastAudience
    {
        /// <summary>partners | camp | referred | cards | enquiries. Empty = partners (broadcasts from before groups).</summary>
        public List<string> Groups { get; set; } = new();
        public List<string> ContactTypes { get; set; } = new();   // partner types (contact Role), e.g. rmp_doctor, asha_worker; empty = all
        public bool ImportantOnly { get; set; }
        /// <summary>Places; a person in any of them is included. All empty = everywhere.</summary>
        public List<string> Districts { get; set; } = new();
        public List<string> Blocks { get; set; } = new();
        public List<string> Panchayats { get; set; } = new();     // panchayat IDs
        /// <summary>Health camp people: only these camps (empty = all), only those who came, and those who didn't tick consent.</summary>
        public List<Guid> CampIds { get; set; } = new();
        public bool CampArrivedOnly { get; set; }
        public bool IncludeNoConsent { get; set; }
        /// <summary>Uploaded lists: only these lists (empty = all), and also people not marked as agreeing to messages.</summary>
        public List<string> Lists { get; set; } = new();
        public bool IncludeUploadedNoConsent { get; set; }
    }

    /// <summary>
    /// Builds the per-recipient template values and the preview text for each broadcast kind.
    /// The approved WhatsApp template for a kind must take the same values in the same order:
    ///   doctor_availability: {{1}} name, {{2}} doctor, {{3}} department, {{4}} date, {{5}} timing, {{6}} note
    ///   schedule_change:     {{1}} name, {{2}} doctor, {{3}} department, {{4}} details
    ///   camp_invite:         {{1}} name, {{2}} place, {{3}} date, {{4}} details
    ///   general_update:      {{1}} name, {{2}} message
    /// </summary>
    public static class BroadcastComposer
    {
        public static readonly string[] Kinds = { "doctor_availability", "schedule_change", "camp_invite", "general_update" };

        /// <summary>
        /// "template": any approved template, chosen when sending. Its params: template, templateLanguage, body (the text,
        /// for previews), values (JSON list; "{name}" = the person's first name), and headerType / headerMediaId / headerFile
        /// for a picture, PDF or video at the top.
        /// </summary>
        public const string AnyTemplate = "template";
        public const string NameToken = "{name}";

        public static List<string> TemplateValues(Dictionary<string, string> p)
        {
            try { return JsonSerializer.Deserialize<List<string>>(Get(p, "values")) ?? new(); }
            catch (JsonException) { return new(); }
        }

        public static WaHeader? HeaderOf(Dictionary<string, string> p)
        {
            var t = Get(p, "headerType"); var id = Get(p, "headerMediaId");
            return t is "image" or "document" or "video" && id.Length > 0 ? new WaHeader { Type = t, MediaId = id, FileName = Get(p, "headerFile") } : null;
        }

        /// <summary>The template's values for one person: "{name}" becomes their first name.</summary>
        public static List<string> TemplateParams(Dictionary<string, string> p, string recipientName) =>
            TemplateValues(p).Select(v => v.Replace(NameToken, BroadcastPeople.FirstName(recipientName))).ToList();

        public static string TemplatePreview(Dictionary<string, string> p, string recipientName)
        {
            var values = string.IsNullOrEmpty(recipientName) ? TemplateValues(p).Select(v => v.Replace(NameToken, "[Name]")).ToList() : TemplateParams(p, recipientName);
            var text = System.Text.RegularExpressions.Regex.Replace(Get(p, "body"), @"\{\{\s*(\d+)\s*\}\}", m =>
            {
                var i = int.Parse(m.Groups[1].Value) - 1;
                return i >= 0 && i < values.Count ? values[i] : m.Value;
            });
            var head = Get(p, "headerType") switch { "image" => "🖼 ", "document" => "📄 ", "video" => "🎬 ", _ => "" };
            return head + text;
        }

        private static string Get(Dictionary<string, string> p, string key) => p.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : "";

        public static Dictionary<string, string> ParseParams(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
            }
            catch (JsonException)
            {
                return new Dictionary<string, string>();
            }
        }

        public static List<string> BodyParams(string kind, Dictionary<string, string> p, string recipientName)
        {
            var name = string.IsNullOrWhiteSpace(recipientName) ? "ji" : recipientName.Trim();
            return kind switch
            {
                "doctor_availability" => new List<string> { name, Get(p, "doctorName"), Get(p, "department"), Get(p, "date"), Get(p, "timing"), Get(p, "note") },
                "schedule_change" => new List<string> { name, Get(p, "doctorName"), Get(p, "department"), Get(p, "details") },
                "camp_invite" => new List<string> { name, Get(p, "place"), Get(p, "date"), Get(p, "details") },
                _ => new List<string> { name, Get(p, "message") },
            };
        }

        /// <summary>A broadcast's language: hi, en, bn or ur (anything else is Hindi).</summary>
        public static string Lang(string? language) => language is "en" or "bn" or "ur" ? language : "hi";

        public static string Preview(string kind, string language, Dictionary<string, string> p, string recipientName)
        {
            var name = string.IsNullOrWhiteSpace(recipientName) ? "[Name]" : recipientName;
            string note = Get(p, "note");
            string extra = note != "" ? $"\n{note}" : "";
            if (language == "bn")
                return kind switch
                {
                    "doctor_availability" => $"প্রিয় {name},\n{Get(p, "doctorName")} ({Get(p, "department")}) {Get(p, "date")} তারিখে {Get(p, "timing")} OPD-তে রোগী দেখবেন।" + extra,
                    "schedule_change" => $"প্রিয় {name},\n{Get(p, "doctorName")} ({Get(p, "department")})-এর OPD সময়ে পরিবর্তন: {Get(p, "details")}",
                    "camp_invite" => $"প্রিয় {name},\n{Get(p, "place")}-তে {Get(p, "date")} তারিখে স্বাস্থ্য শিবির। {Get(p, "details")}".TrimEnd(),
                    _ => $"প্রিয় {name},\n{Get(p, "message")}",
                };
            if (language == "ur")
                return kind switch
                {
                    "doctor_availability" => $"آداب {name}،\n{Get(p, "doctorName")} ({Get(p, "department")}) {Get(p, "date")} کو {Get(p, "timing")} OPD میں موجود رہیں گے۔" + extra,
                    "schedule_change" => $"آداب {name}،\n{Get(p, "doctorName")} ({Get(p, "department")}) کے OPD وقت میں تبدیلی: {Get(p, "details")}",
                    "camp_invite" => $"آداب {name}،\n{Get(p, "place")} میں {Get(p, "date")} کو ہیلتھ کیمپ۔ {Get(p, "details")}".TrimEnd(),
                    _ => $"آداب {name}،\n{Get(p, "message")}",
                };
            bool hi = language != "en";
            switch (kind)
            {
                case "doctor_availability":
                    return hi
                        ? $"नमस्ते {name} जी,\n{OrgText.For("ग्लिसन अकबरी सुपर स्पेशलिटी हॉस्पिटल")} में {Get(p, "doctorName")} ({Get(p, "department")}) {Get(p, "date")} को {Get(p, "timing")} OPD में उपलब्ध रहेंगे।" + (note != "" ? $"\n{note}" : "")
                        : $"Hello {name},\n{Get(p, "doctorName")} ({Get(p, "department")}) will be available in OPD at {OrgText.For("Glisan Akbari Super Speciality Hospital")} on {Get(p, "date")}, {Get(p, "timing")}." + (note != "" ? $"\n{note}" : "");
                case "schedule_change":
                    return hi
                        ? $"नमस्ते {name} जी,\n{Get(p, "doctorName")} ({Get(p, "department")}) के OPD समय में बदलाव: {Get(p, "details")}"
                        : $"Hello {name},\nOPD change for {Get(p, "doctorName")} ({Get(p, "department")}): {Get(p, "details")}";
                case "camp_invite":
                    return hi
                        ? $"नमस्ते {name} जी,\n{OrgText.For("ग्लिसन अकबरी हॉस्पिटल")} का स्वास्थ्य शिविर: {Get(p, "place")}, {Get(p, "date")}। {Get(p, "details")}"
                        : $"Hello {name},\n{OrgText.For("Glisan Akbari Hospital")} health camp: {Get(p, "place")}, {Get(p, "date")}. {Get(p, "details")}";
                default:
                    return hi ? $"नमस्ते {name} जी,\n{Get(p, "message")}" : $"Hello {name},\n{Get(p, "message")}";
            }
        }

        public static string TitleFor(string kind, Dictionary<string, string> p) => kind switch
        {
            "doctor_availability" => $"{Get(p, "doctorName")} available {Get(p, "date")}".Trim(),
            "schedule_change" => $"OPD change: {Get(p, "doctorName")}".Trim(),
            "camp_invite" => $"Health camp, {Get(p, "place")}".Trim(),
            _ => Get(p, "message").Length > 60 ? Get(p, "message").Substring(0, 60) + "…" : Get(p, "message"),
        };

        /// <summary>Contacts a broadcast goes to: matching type/block, has a valid phone, hasn't opted out.</summary>
        public static IQueryable<OutreachContact> Audience(IMarketingDbContext db, BroadcastAudience a)
        {
            var q = db.Contacts.Where(c => !c.IsMerged && !c.PhoneInvalid && !c.WhatsappOptOut && c.Phone != null && c.Phone != "");
            if (a.ContactTypes.Count > 0) q = q.Where(c => a.ContactTypes.Contains(c.Role));
            if (a.ImportantOnly) q = q.Where(c => c.IsImportant);
            if (a.Blocks.Count > 0)
            {
                var panchayatIds = db.Panchayats.Where(p => a.Blocks.Contains(p.Block)).Select(p => p.PanchayatId);
                q = q.Where(c => panchayatIds.Contains(c.PanchayatId));
            }
            return q;
        }
    }

    /// <summary>Sends broadcasts whose scheduled time has come. Runs every 30 seconds.</summary>
    public class BroadcastDispatcher : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<BroadcastDispatcher> _logger;

        private readonly OrgDirectory _orgs;

        public BroadcastDispatcher(IServiceScopeFactory scopes, ILogger<BroadcastDispatcher> logger, OrgDirectory orgs)
        {
            _scopes = scopes;
            _logger = logger;
            _orgs = orgs;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Each organisation's broadcasts go out from its own database with its own WhatsApp number.
                await _orgs.ForEachAsync(_ => RunOnceAsync(stoppingToken));
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task RunOnceAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IMarketingDbContext>();
            var sender = scope.ServiceProvider.GetRequiredService<IWhatsAppSender>();
            var outbox = scope.ServiceProvider.GetRequiredService<WhatsAppOutbox>();
            var live = scope.ServiceProvider.GetRequiredService<ILiveEvents>();

            var now = DateTime.UtcNow;
            var due = await db.Broadcasts
                .Where(b => b.Status == "scheduled" && (b.ScheduledAt == null || b.ScheduledAt <= now))
                .OrderBy(b => b.ScheduledAt)
                .Take(3)
                .ToListAsync(ct);

            foreach (var b in due)
            {
                b.Status = "sending";
                await db.SaveChangesAsync(ct);

                if (!sender.IsConfigured)
                {
                    b.Status = "failed";
                    b.Error = "WhatsApp is not connected yet. An admin can connect the hospital's WhatsApp Business number in WhatsApp → Account setup.";
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                var audience = JsonSerializer.Deserialize<BroadcastAudience>(b.AudienceJson) ?? new BroadcastAudience();
                var parameters = BroadcastComposer.ParseParams(b.ParamsJson);
                var (contacts, _) = await BroadcastPeople.ResolveAsync(db, audience, ct);
                var anyTemplate = b.Kind == BroadcastComposer.AnyTemplate;
                var header = anyTemplate ? BroadcastComposer.HeaderOf(parameters) : null;

                int sent = 0, failed = 0;
                foreach (var c in contacts)
                {
                    if (ct.IsCancellationRequested) break;
                    var phone = c.Phone;
                    // Through the outbox: respects the pause switch, the daily limit and opt-outs, and shows in the message log.
                    var res = anyTemplate
                        ? await outbox.SendTemplateAsync(phone, parameters.GetValueOrDefault("template") ?? "", parameters.GetValueOrDefault("templateLanguage") ?? "hi",
                            BroadcastComposer.TemplateParams(parameters, c.Name), header, BroadcastComposer.TemplatePreview(parameters, c.Name), "broadcast", b.CreatedBy, null, b.Id, ct)
                        : await outbox.SendUseAsync(phone, b.Kind, b.Language, BroadcastComposer.BodyParams(b.Kind, parameters, c.Name),
                            BroadcastComposer.Preview(b.Kind, b.Language, parameters, c.Name), "broadcast", b.CreatedBy, null, b.Id, ct);
                    var ok = res.Status == "sent";
                    db.BroadcastRecipients.Add(new BroadcastRecipient
                    {
                        BroadcastId = b.Id,
                        ContactClientId = c.Key.StartsWith("p:") ? c.Key[2..] : c.Key,
                        Name = c.Name,
                        Phone = phone,
                        Status = ok ? "sent" : "failed",
                        ProviderMessageId = res.WaMessageId,
                        Error = res.Error,
                        SentAt = ok ? DateTime.UtcNow : null,
                    });
                    if (ok) sent++; else failed++;
                    // Paused part-way, or today's limit reached: stop here instead of failing everyone.
                    if (res.Status == "blocked" && res.Error != null && !res.Error.StartsWith("They asked")) { b.Error = res.Error; break; }
                    // Stay well inside WhatsApp's per-second limits for a new business number.
                    await Task.Delay(120, ct);
                }

                b.RecipientCount = contacts.Count;
                b.SentCount = sent;
                b.FailedCount = failed;
                b.SentAt = DateTime.UtcNow;
                b.Status = sent > 0 || contacts.Count == 0 ? "sent" : "failed";
                if (b.Status == "failed" && b.Error == null) b.Error = "No message could be delivered.";
                await db.SaveChangesAsync(ct);

                await live.PublishAsync(new LiveEvent { Kind = "broadcast", Text = $"WhatsApp \"{b.Title}\" sent to {sent} people", RefId = b.Id.ToString() });
            }
        }
    }
}
