using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// Reports patients send on WhatsApp (photos and PDFs) and the alert that tells the doctor about a patient.
    ///
    /// The file stays with Meta (about 30 days) and is fetched when someone opens it. What was read from it is kept on the
    /// message itself (ParamsJson, next to the media id): "reportData" (the values in the report), "reportNote" (a short
    /// observation for the desk, never a diagnosis), "reportBy" and "reportAt"; "toDoctorAt" once the file went to the
    /// doctor. Nothing new in the database.
    ///
    /// The alert is an approved template sent to the doctor's own WhatsApp (outside the 24-hour window a template is the
    /// only thing WhatsApp delivers). The files follow straight away when the doctor's chat is open; otherwise they wait,
    /// and go the moment the doctor writes anything to the hospital's number (the alert asks him to reply OK).
    /// </summary>
    public static class PatientReports
    {
        public const string AlertKey = "wa.doctorAlert";
        public const string PendingKey = "wa.doctorAlert.pending";
        public const long MaxBytes = 16 * 1024 * 1024;

        public class AlertSettings
        {
            public string? Phone { get; set; }
            public string Template { get; set; } = "nx_patient_alert";
            public string Language { get; set; } = "en";
        }

        public class Pending
        {
            public string Patient { get; set; } = "";
            public List<Guid> Ids { get; set; } = new();
            public DateTime At { get; set; }
        }

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public static AlertSettings LoadAlert(IAppSettings s)
        {
            var raw = s.Get(AlertKey);
            if (string.IsNullOrWhiteSpace(raw)) return new AlertSettings();
            try { return JsonSerializer.Deserialize<AlertSettings>(raw, Json) ?? new AlertSettings(); } catch (JsonException) { return new AlertSettings(); }
        }

        public static List<Pending> LoadPending(IAppSettings s)
        {
            var raw = s.Get(PendingKey);
            if (string.IsNullOrWhiteSpace(raw)) return new List<Pending>();
            try { return JsonSerializer.Deserialize<List<Pending>>(raw, Json) ?? new List<Pending>(); } catch (JsonException) { return new List<Pending>(); }
        }

        public static Task SavePendingAsync(IAppSettings s, List<Pending> list, string by, CancellationToken ct)
            => s.SetAsync(new Dictionary<string, string?> { [PendingKey] = list.Count == 0 ? null : JsonSerializer.Serialize(list.TakeLast(50).ToList(), Json) },
                Array.Empty<string>(), by, ct);

        /// <summary>The message's stored fields (media id, mime, file name and what was read from it).</summary>
        public static Dictionary<string, string?> Fields(WaMessage m)
        {
            if (string.IsNullOrEmpty(m.ParamsJson)) return new Dictionary<string, string?>();
            try { return JsonSerializer.Deserialize<Dictionary<string, string?>>(m.ParamsJson) ?? new Dictionary<string, string?>(); }
            catch (JsonException) { return new Dictionary<string, string?>(); }
        }

        /// <summary>A number as people read it: +91 92346 06330.</summary>
        public static string Show(string phone) => phone.Length == 12 && phone.StartsWith("91") ? $"+91 {phone[2..7]} {phone[7..]}" : "+" + phone;

        public static void SetFields(WaMessage m, Dictionary<string, string?> f) => m.ParamsJson = JsonSerializer.Serialize(f);

        /// <summary>A photo or document a person sent in.</summary>
        public static bool IsReport(WaMessage m) => m.Direction == "in" && (m.Type == "image" || m.Type == "document") && LeadInbox.MediaOf(m) != null;

        /// <summary>The file from Meta, kept in memory only.</summary>
        public static async Task<(byte[]? Bytes, string Mime, string? Error)> DownloadAsync(IHttpClientFactory http, WhatsAppConfig cfg, string mediaId, string? knownMime, CancellationToken ct)
        {
            if (!cfg.IsConfigured) return (null, "", "WhatsApp isn't connected.");
            var client = http.CreateClient("meta");
            using var infoReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{cfg.ApiVersion}/{Uri.EscapeDataString(mediaId)}");
            infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            using var infoRes = await client.SendAsync(infoReq, ct);
            if (!infoRes.IsSuccessStatusCode) return (null, "", "WhatsApp no longer has this file (Meta keeps them about 30 days).");
            using var info = JsonDocument.Parse(await infoRes.Content.ReadAsStringAsync(ct));
            var url = info.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            var mime = (info.RootElement.TryGetProperty("mime_type", out var mt) ? mt.GetString() : null) ?? knownMime ?? "application/octet-stream";
            var size = info.RootElement.TryGetProperty("file_size", out var fs) && fs.TryGetInt64(out var n) ? n : 0;
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return (null, "", "WhatsApp didn't give the file.");
            if (size > MaxBytes) return (null, "", "The file is too big.");
            using var fileReq = new HttpRequestMessage(HttpMethod.Get, url);
            fileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            using var fileRes = await client.SendAsync(fileReq, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!fileRes.IsSuccessStatusCode) return (null, "", "WhatsApp didn't give the file.");
            if (fileRes.Content.Headers.ContentLength > MaxBytes) return (null, "", "The file is too big.");
            var bytes = await fileRes.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0 || bytes.Length > MaxBytes) return (null, "", "The file is empty or too big.");
            return (bytes, mime.Split(';')[0].Trim().ToLowerInvariant(), null);
        }

        /// <summary>
        /// Sends a patient's files into the doctor's chat (only within 24 hours of the doctor's last message). Each goes with a
        /// caption naming the patient; each is marked "toDoctorAt" so it is never sent twice.
        /// </summary>
        public static async Task<(int Sent, string? Error)> SendFilesAsync(IMarketingDbContext db, WhatsAppOutbox outbox, IHttpClientFactory http, IFileStore files,
            WhatsAppConfig cfg, string doctorPhone, IReadOnlyList<WaMessage> reports, string patientLabel, string? by, CancellationToken ct)
        {
            var sent = 0; string? error = null;
            for (var i = 0; i < reports.Count; i++)
            {
                var r = reports[i];
                var f = Fields(r);
                if (f.ContainsKey("toDoctorAt")) continue;
                if (LeadInbox.MediaOf(r) is not { } media) continue;
                var (bytes, mime, err) = await DownloadAsync(http, cfg, media.Id, media.Mime, ct);
                if (bytes == null) { error = err; continue; }
                var name = MetaUpload.SafeName(media.File ?? "", mime == "application/pdf" ? "report.pdf" : "report.jpg");
                await using var stream = new System.IO.MemoryStream(bytes);
                var key = await files.SaveAsync("wa-sent", $"{Guid.NewGuid():N}-{name}", stream, mime, ct);
                var caption = reports.Count > 1 ? $"{patientLabel}: report {i + 1} of {reports.Count}" : $"{patientLabel}: report";
                var msg = await outbox.SendMediaAsync(http, doctorPhone, bytes, mime, name, caption, key, "alert", by, null, ct);
                if (msg.Status == "sent") { sent++; f["toDoctorAt"] = DateTime.UtcNow.ToString("o"); SetFields(r, f); }
                else error = msg.Error ?? "WhatsApp didn't accept the file.";
            }
            await db.SaveChangesAsync(ct);
            return (sent, error);
        }
    }

    /// <summary>
    /// When the doctor writes to the hospital's number (for example "OK" after an alert), the reports waiting for him go into
    /// his chat. Runs after the webhook has answered Meta.
    /// </summary>
    public class DoctorAlertFlusher
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<DoctorAlertFlusher> _log;
        public DoctorAlertFlusher(IServiceScopeFactory scopes, ILogger<DoctorAlertFlusher> log) { _scopes = scopes; _log = log; }

        public void Queue(string doctorPhone)
        {
            _ = Task.Run(async () =>
            {
                try { await FlushAsync(doctorPhone); }
                catch (Exception ex) { _log.LogWarning(ex, "Reports for the doctor were not sent"); }
            });
        }

        private async Task FlushAsync(string doctorPhone)
        {
            using var scope = _scopes.CreateScope();
            var sp = scope.ServiceProvider;
            var settings = sp.GetRequiredService<IAppSettings>();
            var pending = PatientReports.LoadPending(settings);
            if (pending.Count == 0) return;
            var db = sp.GetRequiredService<IMarketingDbContext>();
            var outbox = sp.GetRequiredService<WhatsAppOutbox>();
            var cfg = LeadInbox.Wa(settings, sp.GetRequiredService<IConfiguration>());
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var left = new List<PatientReports.Pending>();
            foreach (var p in pending.Where(x => x.At > DateTime.UtcNow.AddDays(-7)))
            {
                var msgs = await db.WaMessages.Where(m => p.Ids.Contains(m.Id)).OrderBy(m => m.CreatedAt).ToListAsync(cts.Token);
                var name = await db.WaConversations.AsNoTracking().Where(c => c.Phone == p.Patient).Select(c => c.Name).FirstOrDefaultAsync(cts.Token) ?? "+" + p.Patient;
                var (_, err) = await PatientReports.SendFilesAsync(db, outbox, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IFileStore>(), cfg,
                    doctorPhone, msgs, $"{name} ({PatientReports.Show(p.Patient)})", null, cts.Token);
                if (msgs.Any(m => !PatientReports.Fields(m).ContainsKey("toDoctorAt"))) left.Add(p);
                if (err != null) _log.LogInformation("A report for the doctor didn't go: {Error}", err);
            }
            await PatientReports.SavePendingAsync(settings, left, "system", cts.Token);
        }
    }
}
