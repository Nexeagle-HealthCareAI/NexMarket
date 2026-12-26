using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Reads the reports and prescriptions patients send on WhatsApp (photos and PDFs) with Claude, before Memo answers.
    /// It copies what is written (report kind, date, name on it, the values) and adds one plain line for the desk; it never
    /// says what a value means. The result is saved on the message like a report read by hand, shown to Memo in the chat
    /// and put into the doctor's alert. Only for chats Memo may see; a report someone already read is left alone.
    /// </summary>
    public class ReportReader
    {
        public const string By = "ai:claude";
        private const int MaxImageBytes = 4_800_000;
        private const int MaxPdfBytes = 9_000_000;

        private readonly IMarketingDbContext _db;
        private readonly AiClient _ai;
        private readonly IAppSettings _settings;
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<ReportReader> _log;

        public ReportReader(IMarketingDbContext db, AiClient ai, IAppSettings settings, IConfiguration config, IHttpClientFactory http, ILogger<ReportReader> log)
        {
            _db = db; _ai = ai; _settings = settings; _config = config; _http = http; _log = log;
        }

        public const string Instructions =
            "You read one medical document a patient sent to a hospital's WhatsApp: a lab report, a scan report (USG, CT, X-ray), " +
            "a prescription, a discharge summary, or something else. Copy what is written; do not interpret.\n" +
            "Rules: never diagnose, never say whether a value is good or bad, never suggest a medicine, test or dose. " +
            "Copy numbers with their units exactly as printed. If the picture is not a medical document (a selfie, a screenshot of a chat, " +
            "a payment receipt), say so in kind and leave values empty. If parts can't be read, say which in the note.\n" +
            "Answer with JSON: {\"kind\": short name like \"USG KUB\" or \"Prescription\" or \"Not a medical document\", " +
            "\"date\": the date printed on it or \"\", \"patient\": name, age and sex printed on it or \"\", " +
            "\"values\": up to 12 short lines, each one finding or value as printed (e.g. \"Left kidney: calculus 7.2 mm\"), " +
            "\"note\": one plain line for the hospital team in simple Hinglish saying what the document is and anything unreadable (no advice)}.";

        /// <summary>Reports from the last 3 days nobody has read yet, oldest first (only those whose chat is not left to the team).</summary>
        public async Task<List<WaMessage>> PendingAsync(int take, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-3);
            var rows = await _db.WaMessages.Where(m => m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.CreatedAt >= since)
                .OrderBy(m => m.CreatedAt).Take(60).ToListAsync(ct);
            var list = rows.Where(PatientReports.IsReport).Where(m =>
            {
                var f = PatientReports.Fields(m);
                return !f.ContainsKey("reportAt") && !f.ContainsKey("readTried");
            }).ToList();
            if (list.Count == 0) return list;
            // Chats left to the team (team-only) or the doctor's own chat are not read here.
            var phones = list.Select(m => m.Phone).Distinct().ToList();
            var skip = (await _db.WaConversations.AsNoTracking().Where(c => phones.Contains(c.Phone)).Select(c => new { c.Phone, c.Labels }).ToListAsync(ct))
                .Where(c => (c.Labels ?? "").Contains("team-only")).Select(c => c.Phone).ToHashSet();
            var doctor = PatientReports.LoadAlert(_settings).Phone;
            if (doctor != null) skip.Add(doctor);
            return list.Where(m => !skip.Contains(m.Phone)).Take(take).ToList();
        }

        /// <summary>Reads one report. Returns the saved values line, or null when it couldn't be read (tried once, not again).</summary>
        public async Task<string?> ReadAsync(WaMessage m, CancellationToken ct)
        {
            var f = PatientReports.Fields(m);
            void Tried(string why) { f["readTried"] = DateTime.UtcNow.ToString("o"); f["readError"] = why; PatientReports.SetFields(m, f); }
            if (LeadInbox.MediaOf(m) is not { } media) { Tried("no file"); await _db.SaveChangesAsync(ct); return null; }
            var cfg = LeadInbox.Wa(_settings, _config);
            var (bytes, mime, err) = await PatientReports.DownloadAsync(_http, cfg, media.Id, media.Mime, ct);
            if (bytes == null) { Tried(err ?? "download failed"); await _db.SaveChangesAsync(ct); return null; }
            var isImage = mime is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
            var isPdf = mime == "application/pdf";
            if ((!isImage && !isPdf) || (isImage && bytes.Length > MaxImageBytes) || (isPdf && bytes.Length > MaxPdfBytes))
            {
                Tried(isImage || isPdf ? "too large" : "not a photo or PDF");
                await _db.SaveChangesAsync(ct);
                return null;
            }
            var b64 = Convert.ToBase64String(bytes);
            var block = isImage
                ? new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = mime, ["data"] = b64 } }
                : new JsonObject { ["type"] = "document", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "application/pdf", ["data"] = b64 } };
            var messages = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = Instructions },
                new JsonObject { ["role"] = "user", ["content"] = new JsonArray(block, new JsonObject { ["type"] = "text", ["text"] = "Read this document." + (string.IsNullOrWhiteSpace(m.Text) ? "" : " The patient wrote with it: " + m.Text.Trim()) }) },
            };
            JsonObject answer;
            try
            {
                var (msg, _) = await _ai.ChatAsync(messages, null, new JsonObject { ["type"] = "json_object" }, ct, patient: true, maxTokens: 1500, temperature: 0);
                answer = JsonNode.Parse(AiClient.JsonPart(msg["content"]?.ToString() ?? "{}")) as JsonObject ?? new JsonObject();
            }
            catch (AiUnavailableException) { throw; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Reading a report failed");
                Tried("couldn't read");
                await _db.SaveChangesAsync(ct);
                return null;
            }

            var (data, note) = Compose(answer);
            f["reportData"] = data.Length > 0 ? data : null;
            f["reportNote"] = note.Length > 0 ? note : null;
            f["reportBy"] = By;
            f["reportAt"] = DateTime.UtcNow.ToString("o");
            PatientReports.SetFields(m, f);
            var leadId = m.LeadId ?? await _db.WaConversations.Where(c => c.Phone == m.Phone).Select(c => c.LeadId).FirstOrDefaultAsync(ct);
            if (leadId != null && note.Length > 0)
                _db.LeadActivities.Add(new LeadActivity { LeadId = leadId.Value, Kind = "note", Text = "Report read by Claude: " + LeadInbox.Shorten(note, 400) });
            await _db.SaveChangesAsync(ct);
            return data;
        }

        /// <summary>The saved values text and the desk note from Claude's answer, cut to what the report page allows.</summary>
        public static (string Data, string Note) Compose(JsonObject a)
        {
            static string S(JsonNode? n) => (n?.ToString() ?? "").Trim();
            var lines = new List<string>();
            var kind = S(a["kind"]); var date = S(a["date"]); var patient = S(a["patient"]);
            var head = string.Join(", ", new[] { kind, date, patient }.Where(x => x.Length > 0));
            if (head.Length > 0) lines.Add(head);
            if (a["values"] is JsonArray vals)
                lines.AddRange(vals.Select(S).Where(x => x.Length > 0).Take(12).Select(x => x.Length > 200 ? x[..200] : x));
            var data = string.Join("\n", lines);
            if (data.Length > 4000) data = data[..4000];
            var note = S(a["note"]);
            if (note.Length > 1000) note = note[..1000];
            return (data, note);
        }

        /// <summary>The values read from this patient's reports in the last 7 days, for the doctor's alert (up to 6 lines).</summary>
        public static async Task<List<string>> PointsAsync(IMarketingDbContext db, string phone, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddDays(-7);
            var msgs = await db.WaMessages.AsNoTracking().Where(m => m.Phone == phone && m.Direction == "in" && (m.Type == "image" || m.Type == "document") && m.CreatedAt >= since)
                .OrderBy(m => m.CreatedAt).ToListAsync(ct);
            var points = new List<string>();
            foreach (var m in msgs)
            {
                var data = PatientReports.Fields(m).GetValueOrDefault("reportData");
                if (string.IsNullOrWhiteSpace(data)) continue;
                var lines = data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                points.Add(lines.Length > 1 ? lines[0] + ": " + string.Join("; ", lines.Skip(1).Take(4)) : lines[0]);
            }
            return points.Select(p => p.Length > 190 ? p[..190] + "…" : p).Take(6).ToList();
        }
    }
}
