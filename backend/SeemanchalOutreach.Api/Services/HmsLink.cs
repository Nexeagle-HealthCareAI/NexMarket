using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SeemanchalOutreach.Application.Interfaces;
using SeemanchalOutreach.Domain.Entities;

namespace SeemanchalOutreach.Api.Services
{
    /// <summary>
    /// The hospital's link key from 1HMS (Settings › Hospital software › 1HMS). A 1HMS admin makes it in 1HMS › Settings ›
    /// Connected apps and decides there what NexMarket may do; NexMarket only keeps the key (encrypted) and what 1HMS last said.
    /// </summary>
    public sealed class HmsLinkConfig
    {
        public const string Prefix = "hmslink.";
        public static readonly string[] SecretKeys = { Prefix + "key" };

        public string ApiUrl { get; set; } = HmsConfig.DefaultUrl;
        public string? Key { get; set; }
        public string? HospitalName { get; set; }
        /// <summary>connected | paused | revoked | error, from the last call.</summary>
        public string? State { get; set; }
        public string? LastError { get; set; }
        public List<string> Permissions { get; set; } = new();
        public List<HmsLinkDoctor> Doctors { get; set; } = new();
        public DateTime? LastSync { get; set; }
        public DateTime? OpdSince { get; set; }
        public DateTime? IpdSince { get; set; }
        public DateTime? RequestsSince { get; set; }
        public bool Connected => !string.IsNullOrWhiteSpace(Key);
        public bool May(string permission) => Permissions.Contains(permission);

        public static HmsLinkConfig Load(IAppSettings s)
        {
            string? g(string k) { var v = s.Get(Prefix + k); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
            DateTime? d(string k) => DateTime.TryParse(g(k), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
            List<T> list<T>(string k) { try { return g(k) is { } j ? JsonSerializer.Deserialize<List<T>>(j) ?? new() : new(); } catch (JsonException) { return new(); } }
            return new HmsLinkConfig
            {
                ApiUrl = HmsConfig.Load(s).ApiUrl, Key = g("key"), HospitalName = g("hospital"), State = g("state"), LastError = g("error"),
                Permissions = list<string>("permissions"), Doctors = list<HmsLinkDoctor>("doctors"),
                LastSync = d("lastSync"), OpdSince = d("opdSince"), IpdSince = d("ipdSince"), RequestsSince = d("requestsSince"),
            };
        }
    }

    public sealed class HmsLinkDoctor { public string Id { get; set; } = ""; public string? Name { get; set; } }

    /// <summary>
    /// Talks to 1HMS's /link API with the hospital's link key (header X-Link-Key): checks the key, pulls OPD visits and
    /// admissions changed since the last sync (only the fields the 1HMS admin ticked), lists and sends a patient's
    /// prescriptions and discharge letters, and asks 1HMS for admissions. Leads whose phone matches a visit are marked
    /// Arrived, and Admitted for an admission.
    /// </summary>
    public class HmsLinkService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        public const int MaxPagesPerSync = 20;
        private readonly IHttpClientFactory _http;
        private readonly IAppSettings _settings;
        private readonly IMarketingDbContext _db;
        private readonly ILogger<HmsLinkService> _log;
        private readonly INotifier _notifier;

        public HmsLinkService(IHttpClientFactory http, IAppSettings settings, IMarketingDbContext db, ILogger<HmsLinkService> log, INotifier notifier)
        {
            _http = http; _settings = settings; _db = db; _log = log; _notifier = notifier;
        }

        public HmsLinkConfig Cfg => HmsLinkConfig.Load(_settings);

        public sealed record Reply(bool Ok, JsonElement? Body, string? Error, int Status, string? Code);

        /// <summary>One call to 1HMS's /link API. A refused key is remembered (paused or revoked) for the settings page.</summary>
        public async Task<Reply> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, string? key = null)
        {
            var c = Cfg;
            key ??= c.Key;
            if (string.IsNullOrWhiteSpace(key)) return new Reply(false, null, "1HMS isn't connected. Paste the key from 1HMS › Settings › Connected apps.", 0, "not_connected");
            using var req = new HttpRequestMessage(method, c.ApiUrl + "/link" + path);
            req.Headers.Add("X-Link-Key", key.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
            try
            {
                using var res = await _http.CreateClient("hms").SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                JsonElement? doc = null;
                if (!string.IsNullOrWhiteSpace(text)) { try { doc = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { } }
                if (res.IsSuccessStatusCode) return new Reply(true, doc, null, (int)res.StatusCode, null);
                var code = doc is { ValueKind: JsonValueKind.Object } d0 ? HmsService.Str(d0, "code") : null;
                var msg = doc is { ValueKind: JsonValueKind.Object } d1 ? HmsService.Str(d1, "message") ?? HmsService.Str(d1, "Message") : null;
                return new Reply(false, doc, msg ?? $"1HMS answered {(int)res.StatusCode}.", (int)res.StatusCode, code);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogWarning(ex, "1HMS link call failed: {Path}", path);
                return new Reply(false, null, "Couldn't reach 1HMS. Try again in a minute.", 0, "unreachable");
            }
        }

        /// <summary>What a refused call means for the link: paused, revoked, or nothing (a one-off error).</summary>
        public static string? StateOf(Reply r) => r.Ok ? "connected" : r.Code == "paused" ? "paused" : r.Status == 401 ? "revoked" : null;

        private async Task RememberAsync(Dictionary<string, string?> values, string by, CancellationToken ct) =>
            await _settings.SetAsync(values, HmsLinkConfig.SecretKeys, by, ct);

        /// <summary>
        /// Checks a key with 1HMS (whoami) and, when it works, keeps it with the hospital, permissions and doctors it allows.
        /// A key 1HMS refuses is not kept.
        /// </summary>
        public async Task<(bool Ok, string? Error)> ConnectAsync(string key, string by, CancellationToken ct)
        {
            key = (key ?? "").Trim();
            if (!key.StartsWith("hms_link_", StringComparison.Ordinal) || key.Length < 30) return (false, "That doesn't look like a 1HMS link key. It starts with hms_link_.");
            var r = await SendAsync(HttpMethod.Get, "/whoami", null, ct, key);
            if (!r.Ok || r.Body == null) return (false, r.Status == 401 ? "1HMS doesn't know this key, or it was revoked. Make a new one in 1HMS." : r.Error);
            var values = WhoAmIValues(r.Body.Value);
            values[HmsLinkConfig.Prefix + "key"] = key;
            values[HmsLinkConfig.Prefix + "error"] = null;
            await RememberAsync(values, by, ct);
            return (true, null);
        }

        /// <summary>Reads whoami again (the 1HMS admin may have changed the permissions).</summary>
        public async Task<(bool Ok, string? Error)> RefreshAsync(string by, CancellationToken ct)
        {
            var r = await SendAsync(HttpMethod.Get, "/whoami", null, ct);
            if (!r.Ok || r.Body == null)
            {
                var state = StateOf(r);
                await RememberAsync(new() { [HmsLinkConfig.Prefix + "state"] = state ?? "error", [HmsLinkConfig.Prefix + "error"] = r.Error }, by, ct);
                return (false, r.Error);
            }
            var values = WhoAmIValues(r.Body.Value);
            values[HmsLinkConfig.Prefix + "error"] = null;
            await RememberAsync(values, by, ct);
            return (true, null);
        }

        public static Dictionary<string, string?> WhoAmIValues(JsonElement b)
        {
            var perms = new List<string>();
            if (b.TryGetProperty("permissions", out var ps) && ps.ValueKind == JsonValueKind.Array)
                foreach (var p in ps.EnumerateArray()) if (p.GetString() is { } s) perms.Add(s);
            var doctors = new List<HmsLinkDoctor>();
            if (b.TryGetProperty("doctors", out var ds) && ds.ValueKind == JsonValueKind.Array)
                foreach (var d in ds.EnumerateArray()) doctors.Add(new HmsLinkDoctor { Id = HmsService.Str(d, "id") ?? "", Name = HmsService.Str(d, "name") });
            var hospital = b.TryGetProperty("hospital", out var h) ? HmsService.Str(h, "name") : null;
            return new Dictionary<string, string?>
            {
                [HmsLinkConfig.Prefix + "hospital"] = hospital,
                [HmsLinkConfig.Prefix + "permissions"] = JsonSerializer.Serialize(perms),
                [HmsLinkConfig.Prefix + "doctors"] = JsonSerializer.Serialize(doctors),
                [HmsLinkConfig.Prefix + "state"] = "connected",
            };
        }

        /// <summary>Forgets the key. With <paramref name="removeData"/>, also deletes every visit and admission brought in.</summary>
        public async Task DisconnectAsync(bool removeData, string by, CancellationToken ct)
        {
            var keys = new[] { "key", "hospital", "state", "error", "permissions", "doctors", "lastSync", "opdSince", "ipdSince", "requestsSince" };
            await RememberAsync(keys.ToDictionary(k => HmsLinkConfig.Prefix + k, _ => (string?)null), by, ct);
            if (removeData)
            {
                _db.HmsVisits.RemoveRange(await _db.HmsVisits.ToListAsync(ct));
                _db.HmsAdmissions.RemoveRange(await _db.HmsAdmissions.ToListAsync(ct));
                await _db.SaveChangesAsync(ct);
            }
        }

        // ───────────────────────────── Sync ─────────────────────────────

        public sealed record SyncResult(int Visits, int Admissions, int Requests, int Arrived, int Admitted, string? Error);

        /// <summary>
        /// Pulls OPD visits, admissions and admission-request answers changed since the last sync (each only when the key may),
        /// keeps them, and moves matching leads to Arrived or Admitted. Runs every 15 minutes, and from Sync now.
        /// </summary>
        public async Task<SyncResult> SyncAsync(string by, CancellationToken ct)
        {
            var c = Cfg;
            if (!c.Connected) return new SyncResult(0, 0, 0, 0, 0, "1HMS isn't connected.");
            var who = await RefreshAsync(by, ct);
            if (!who.Ok) return new SyncResult(0, 0, 0, 0, 0, who.Error);
            c = Cfg;
            int visits = 0, admissions = 0, requests = 0, arrived = 0, admitted = 0;
            string? error = null;
            var values = new Dictionary<string, string?>();

            if (c.May("opd_records"))
            {
                var since = c.OpdSince;
                for (var page = 0; page < MaxPagesPerSync; page++)
                {
                    var r = await SendAsync(HttpMethod.Get, "/opd" + SinceQuery(since), null, ct);
                    if (!r.Ok || r.Body == null) { error = r.Error; break; }
                    var (n, a, last, more) = await ApplyVisitsAsync(r.Body.Value, ct);
                    visits += n; arrived += a;
                    if (last != null) since = last;
                    if (!more) break;
                }
                if (since != null) values[HmsLinkConfig.Prefix + "opdSince"] = since.Value.ToString("O");
            }
            if (c.May("ipd_records"))
            {
                var since = c.IpdSince;
                for (var page = 0; page < MaxPagesPerSync; page++)
                {
                    var r = await SendAsync(HttpMethod.Get, "/ipd" + SinceQuery(since), null, ct);
                    if (!r.Ok || r.Body == null) { error ??= r.Error; break; }
                    var (n, a, last, more) = await ApplyAdmissionsAsync(r.Body.Value, ct);
                    admissions += n; admitted += a;
                    if (last != null) since = last;
                    if (!more) break;
                }
                if (since != null) values[HmsLinkConfig.Prefix + "ipdSince"] = since.Value.ToString("O");
            }
            if (c.May("request_admission") && await _db.HmsAdmissionRequests.AnyAsync(x => x.ReferralId != null, ct))
            {
                var since = c.RequestsSince ?? DateTime.UtcNow.AddDays(-60);
                var r = await SendAsync(HttpMethod.Get, "/admission-requests" + SinceQuery(since), null, ct);
                if (r.Ok && r.Body != null)
                {
                    var (n, a, last) = await ApplyRequestsAsync(r.Body.Value, ct);
                    requests += n; admitted += a;
                    if (last != null) values[HmsLinkConfig.Prefix + "requestsSince"] = last.Value.ToString("O");
                }
                else error ??= r.Error;
            }
            values[HmsLinkConfig.Prefix + "lastSync"] = DateTime.UtcNow.ToString("O");
            values[HmsLinkConfig.Prefix + "error"] = error;
            await RememberAsync(values, by, ct);
            return new SyncResult(visits, admissions, requests, arrived, admitted, error);
        }

        private static string SinceQuery(DateTime? since) => since == null ? "" : "?since=" + Uri.EscapeDataString(DateTime.SpecifyKind(since.Value, DateTimeKind.Utc).ToString("O"));

        private static DateTime? Date(JsonElement e, string name)
        {
            var s = HmsService.Str(e, name);
            if (s == null) return null;
            // 1HMS writes its UTC times without a zone mark.
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        }

        private static decimal? Dec(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

        private static int? Int(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

        private static JsonElement? Obj(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

        private static (List<JsonElement> Items, bool More) Items(JsonElement body)
        {
            var list = new List<JsonElement>();
            if (body.TryGetProperty("items", out var its) && its.ValueKind == JsonValueKind.Array) list.AddRange(its.EnumerateArray());
            var more = body.TryGetProperty("more", out var m) && m.ValueKind == JsonValueKind.True;
            return (list, more);
        }

        /// <summary>A sex code from 1HMS's words (Male, F, …).</summary>
        public static string? Sex(string? s) => (s ?? "").Trim().ToUpperInvariant() switch
        {
            "M" or "MALE" => "M", "F" or "FEMALE" => "F", "" => null, _ => "O",
        };

        private static void Person(JsonElement it, Action<string?, string?> contact, Action<int?, string?> ageSex,
            Action<string?, string?, string?, string?> address)
        {
            if (Obj(it, "contact") is { } c) contact(LeadInbox.NormalizePhone(HmsService.Str(c, "mobile")), HmsService.Str(c, "name"));
            if (Obj(it, "ageSex") is { } a)
            {
                var unit = HmsService.Str(a, "ageUnit");
                var age = Int(a, "age");
                // Only years count as an age here; a baby's months or days are left out.
                ageSex(unit == null || unit.StartsWith("Y", StringComparison.OrdinalIgnoreCase) ? age : null, Sex(HmsService.Str(a, "sex")));
            }
            if (Obj(it, "address") is { } ad) address(HmsService.Str(ad, "block"), HmsService.Str(ad, "district"), HmsService.Str(ad, "city"), HmsService.Str(ad, "pincode"));
        }

        public async Task<(int Kept, int Arrived, DateTime? Last, bool More)> ApplyVisitsAsync(JsonElement body, CancellationToken ct)
        {
            var (items, more) = Items(body);
            if (items.Count == 0) return (0, 0, null, false);
            var ids = items.Select(i => HmsService.Str(i, "id") ?? "").Where(x => x.Length > 0).ToList();
            var known = await _db.HmsVisits.Where(v => ids.Contains(v.RecordId)).ToDictionaryAsync(v => v.RecordId, ct);
            DateTime? last = null;
            var came = new List<(string Phone, DateOnly Day)>();
            foreach (var it in items)
            {
                var id = HmsService.Str(it, "id");
                if (string.IsNullOrEmpty(id)) continue;
                if (!known.TryGetValue(id, out var v)) { v = new HmsVisit { RecordId = id }; _db.HmsVisits.Add(v); known[id] = v; }
                v.PatientId = HmsService.Str(it, "patientId");
                v.Day = DateOnly.TryParse(HmsService.Str(it, "date"), CultureInfo.InvariantCulture, out var day) ? day : v.Day;
                v.Status = HmsService.Str(it, "status");
                v.DoctorId = HmsService.Str(it, "doctorId");
                v.DoctorName = HmsService.Str(it, "doctorName");
                v.BookingSource = HmsService.Str(it, "bookingSource");
                v.Campaign = HmsService.Str(it, "utmCampaign");
                if (Obj(it, "referrer") is { } rf) { v.Referrer = HmsService.Str(rf, "name"); v.ReferrerType = HmsService.Str(rf, "type"); }
                v.MarketingConsent = it.TryGetProperty("marketingConsent", out var mc) && mc.ValueKind == JsonValueKind.True;
                Person(it, (p, n) => { v.Phone = p; v.Name = n; }, (a, s) => { v.Age = a; v.Sex = s; },
                    (b, d, c, pin) => { v.Block = b; v.District = d; v.City = c; v.Pincode = pin; });
                if (Obj(it, "problem") is { } pr) v.Problem = Trim(HmsService.Str(pr, "diagnosis") ?? HmsService.Str(pr, "reason"), 300);
                v.Amount = Dec(it, "amountPaid");
                v.UpdatedAtHms = Date(it, "updatedAt") ?? v.UpdatedAtHms;
                v.SyncedAt = DateTime.UtcNow;
                last = v.UpdatedAtHms > (last ?? DateTime.MinValue) ? v.UpdatedAtHms : last;
                if (v.Phone != null && HmsService.Seen(v.Status)) came.Add((v.Phone, v.Day));
            }
            await _db.SaveChangesAsync(ct);
            var arrived = 0;
            foreach (var (phone, day) in came.Distinct())
                if (await MarkAsync(phone, "arrived", $"came to OPD on {day:d MMM} (1HMS)", ct) is { } leadId)
                {
                    arrived += leadId.Changed ? 1 : 0;
                    foreach (var v in known.Values.Where(x => x.Phone == phone && x.LeadId == null)) v.LeadId = leadId.Id;
                }
            await _db.SaveChangesAsync(ct);
            return (known.Count, arrived, last, more);
        }

        public async Task<(int Kept, int Admitted, DateTime? Last, bool More)> ApplyAdmissionsAsync(JsonElement body, CancellationToken ct)
        {
            var (items, more) = Items(body);
            if (items.Count == 0) return (0, 0, null, false);
            var ids = items.Select(i => HmsService.Str(i, "id") ?? "").Where(x => x.Length > 0).ToList();
            var known = await _db.HmsAdmissions.Where(v => ids.Contains(v.RecordId)).ToDictionaryAsync(v => v.RecordId, ct);
            DateTime? last = null;
            var phones = new List<(string Phone, DateTime At)>();
            foreach (var it in items)
            {
                var id = HmsService.Str(it, "id");
                if (string.IsNullOrEmpty(id)) continue;
                if (!known.TryGetValue(id, out var a)) { a = new HmsAdmission { RecordId = id }; _db.HmsAdmissions.Add(a); known[id] = a; }
                a.AdmissionNo = HmsService.Str(it, "admissionNo");
                a.PatientId = HmsService.Str(it, "patientId");
                a.AdmittedAt = Date(it, "admittedAt") ?? a.AdmittedAt;
                a.DischargedAt = Date(it, "dischargedAt");
                a.DaysStayed = Int(it, "daysStayed");
                a.Status = HmsService.Str(it, "status");
                a.DoctorId = HmsService.Str(it, "doctorId");
                a.DoctorName = HmsService.Str(it, "doctorName");
                a.ReferralSource = HmsService.Str(it, "referralSource");
                a.ReferralName = HmsService.Str(it, "referralName");
                a.Procedure = Trim(HmsService.Str(it, "procedure"), 200);
                Person(it, (p, n) => { a.Phone = p; a.Name = n; }, (ag, s) => { a.Age = ag; a.Sex = s; },
                    (b, d, c, pin) => { a.Block = b; a.District = d; a.City = c; a.Pincode = pin; });
                if (Obj(it, "diagnosis") is { } dg) a.Diagnosis = Trim(HmsService.Str(dg, "final") ?? HmsService.Str(dg, "admitting"), 300);
                a.Bill = Dec(it, "billAmount");
                if (Obj(it, "payer") is { } py) { a.PayerType = HmsService.Str(py, "type"); a.PayerName = HmsService.Str(py, "name"); }
                a.UpdatedAtHms = Date(it, "updatedAt") ?? a.AdmittedAt;
                a.SyncedAt = DateTime.UtcNow;
                last = a.UpdatedAtHms > (last ?? DateTime.MinValue) ? a.UpdatedAtHms : last;
                if (a.Phone != null) phones.Add((a.Phone, a.AdmittedAt));
            }
            await _db.SaveChangesAsync(ct);
            var admitted = 0;
            foreach (var (phone, at) in phones.Distinct())
                if (await MarkAsync(phone, "admitted", $"admitted on {(at + IstClock.Offset):d MMM} (1HMS)", ct) is { } leadId)
                {
                    admitted += leadId.Changed ? 1 : 0;
                    foreach (var a in known.Values.Where(x => x.Phone == phone && x.LeadId == null)) a.LeadId = leadId.Id;
                }
            await _db.SaveChangesAsync(ct);
            return (known.Count, admitted, last, more);
        }

        public async Task<(int Updated, int Admitted, DateTime? Last)> ApplyRequestsAsync(JsonElement body, CancellationToken ct)
        {
            var (items, _) = Items(body);
            DateTime? last = null;
            int updated = 0, admitted = 0;
            foreach (var it in items)
            {
                var rid = HmsService.Str(it, "referralId");
                var at = Date(it, "updatedAt");
                if (at != null && at > (last ?? DateTime.MinValue)) last = at;
                if (rid == null) continue;
                var req = await _db.HmsAdmissionRequests.FirstOrDefaultAsync(x => x.ReferralId == rid, ct);
                if (req == null) continue;
                var status = HmsService.Str(it, "status") ?? "pending";
                if (status == req.Status) continue;
                req.Status = status;
                req.DeclineReason = status == "declined" ? Trim(HmsService.Str(it, "reason"), 300) : null;
                req.UpdatedAt = DateTime.UtcNow;
                updated++;
                var lead = req.LeadId != null ? await _db.Leads.FirstOrDefaultAsync(l => l.Id == req.LeadId, ct) : null;
                if (lead != null)
                {
                    var text = status switch
                    {
                        "admitted" => "Admission confirmed by the 1HMS desk",
                        "declined" => "1HMS desk: not admitted" + (req.DeclineReason != null ? " (" + req.DeclineReason + ")" : ""),
                        "follow_up" => "1HMS desk: follow up later",
                        _ => "Admission request is waiting for the 1HMS desk",
                    };
                    _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", CreatedAt = DateTime.UtcNow, Text = text });
                    if (status == "admitted" && lead.Status != "admitted")
                    {
                        _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", CreatedAt = DateTime.UtcNow, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel("admitted")} (1HMS)" });
                        lead.Status = "admitted";
                        lead.LastActivityAt = DateTime.UtcNow;
                        await Controllers.LeadsController.SyncReferralAsync(_db, _settings, _notifier, lead, "admitted", "system", DateTime.UtcNow, "From 1HMS", ct);
                        admitted++;
                    }
                }
            }
            await _db.SaveChangesAsync(ct);
            return (updated, admitted, last);
        }

        private sealed record Marked(Guid Id, bool Changed);

        /// <summary>Whether a lead moves to <paramref name="target"/>: only forward, and a lost lead who came is brought back.</summary>
        public static bool Moves(string current, string target)
        {
            if (current == target) return false;
            if (current == "lost") return true;
            var rank = Array.IndexOf(LeadInbox.Statuses, current);
            return rank < Array.IndexOf(LeadInbox.Statuses, target);
        }

        /// <summary>
        /// Moves the newest lead with this phone forward to arrived or admitted (never back: an admitted lead stays admitted,
        /// and a lost lead who came is brought back as arrived).
        /// </summary>
        private async Task<Marked?> MarkAsync(string phone, string status, string why, CancellationToken ct)
        {
            var lead = await _db.Leads.Where(l => l.Phone == phone).OrderByDescending(l => l.LastActivityAt).FirstOrDefaultAsync(ct);
            if (lead == null) return null;
            if (!Moves(lead.Status, status)) return new Marked(lead.Id, false);
            _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "status", CreatedAt = DateTime.UtcNow, Text = $"{LeadInbox.StatusLabel(lead.Status)} → {LeadInbox.StatusLabel(status)}: {why}" });
            lead.Status = status;
            lead.LastActivityAt = DateTime.UtcNow;
            await Controllers.LeadsController.SyncReferralAsync(_db, _settings, _notifier, lead, status, "system", DateTime.UtcNow, "From 1HMS", ct);
            return new Marked(lead.Id, true);
        }

        private static string? Trim(string? s, int max) => s == null ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

        // ───────────────────────────── Documents ─────────────────────────────

        public sealed record Document(string Id, string Kind, string? DoctorName, DateTime? Date, string? FileName, string? Source);

        /// <summary>A patient's prescriptions and discharge letters in 1HMS, by phone, newest first.</summary>
        public async Task<(List<Document> Items, string? Error)> DocumentsAsync(string phone, CancellationToken ct)
        {
            var m10 = HmsService.Mobile10(phone);
            if (m10 == null) return (new(), "A 10-digit mobile number is needed.");
            var c = Cfg;
            if (!c.May("prescriptions") && !c.May("discharge")) return (new(), "1HMS hasn't allowed prescriptions or discharge letters for this key.");
            var r = await SendAsync(HttpMethod.Get, $"/patients/{m10}/documents", null, ct);
            if (!r.Ok || r.Body == null) return (new(), r.Error);
            var (items, _) = Items(r.Body.Value);
            return (items.Select(i => new Document(HmsService.Str(i, "id") ?? "", HmsService.Str(i, "kind") ?? "", HmsService.Str(i, "doctorName"),
                Date(i, "date"), HmsService.Str(i, "fileName"), HmsService.Str(i, "source"))).Where(d => d.Id.Length > 0).ToList(), null);
        }

        public static string KindLabel(string kind) => kind == "prescription" ? "Prescription" : "Discharge letter";

        /// <summary>The document's bytes from 1HMS (a short-lived storage link), with its name and type.</summary>
        public async Task<(byte[]? Bytes, string Mime, string FileName, string? Error)> FileAsync(string documentId, CancellationToken ct)
        {
            var r = await SendAsync(HttpMethod.Get, $"/documents/{Uri.EscapeDataString(documentId)}/file", null, ct);
            if (!r.Ok || r.Body == null) return (null, "", "", r.Error);
            var url = HmsService.Str(r.Body.Value, "url");
            var name = MetaUpload.SafeName(HmsService.Str(r.Body.Value, "fileName"), documentId.StartsWith("rx_") ? "prescription.pdf" : "discharge-letter.pdf");
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return (null, "", "", "1HMS didn't give a link to the file.");
            try
            {
                using var res = await _http.CreateClient("hms").GetAsync(u, ct);
                if (!res.IsSuccessStatusCode) return (null, "", "", "The file couldn't be downloaded from 1HMS.");
                var bytes = await res.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length > 15 * 1024 * 1024) return (null, "", "", "The file is larger than WhatsApp allows.");
                var mime = res.Content.Headers.ContentType?.MediaType ?? MimeOf(name);
                if (mime == "application/octet-stream" || mime == "binary/octet-stream") mime = MimeOf(name);
                return (bytes, mime, name, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogWarning(ex, "1HMS file download failed");
                return (null, "", "", "The file couldn't be downloaded from 1HMS.");
            }
        }

        public static string MimeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp", _ => "application/pdf",
        };

        // ───────────────────────────── Admission requests ─────────────────────────────

        public sealed class AdmissionInput
        {
            public Guid? LeadId { get; set; }
            public string? Phone { get; set; }
            public string? Name { get; set; }
            public string? DoctorId { get; set; }
            public DateOnly? PlannedDate { get; set; }
            public string? Reason { get; set; }
            public string? Notes { get; set; }
        }

        /// <summary>Asks 1HMS for an admission. The 1HMS desk confirms the date and bed; the answer comes back with the sync.</summary>
        public async Task<(HmsAdmissionRequest? Request, string? Error)> RequestAdmissionAsync(AdmissionInput x, string by, string? byName, CancellationToken ct)
        {
            var c = Cfg;
            if (!c.May("request_admission")) return (null, "1HMS hasn't allowed admission requests for this key.");
            var lead = x.LeadId != null ? await _db.Leads.FirstOrDefaultAsync(l => l.Id == x.LeadId, ct) : null;
            var phone = LeadInbox.NormalizePhone(x.Phone ?? lead?.Phone);
            if (phone == null) return (null, "A 10-digit mobile number is needed.");
            if (string.IsNullOrWhiteSpace(x.Reason)) return (null, "Say why the patient needs admission (in plain words).");
            var doctorId = x.DoctorId ?? HmsConfig.Load(_settings).DoctorId ?? (c.Doctors.Count == 1 ? c.Doctors[0].Id : null);
            if (string.IsNullOrWhiteSpace(doctorId)) return (null, "Choose the doctor.");
            if (x.PlannedDate != null && x.PlannedDate < DateOnly.FromDateTime(IstClock.NowIst)) return (null, "The planned date is in the past.");
            var req = new HmsAdmissionRequest
            {
                LeadId = lead?.Id, Phone = phone, Name = Trim(x.Name ?? lead?.Name, 120), DoctorId = doctorId,
                DoctorName = c.Doctors.FirstOrDefault(d => d.Id.Equals(doctorId, StringComparison.OrdinalIgnoreCase))?.Name,
                PlannedDate = x.PlannedDate, Reason = Trim(x.Reason, 200)!, Notes = Trim(x.Notes, 500), RequestedBy = by, RequestedByName = byName,
            };
            var r = await SendAsync(HttpMethod.Post, "/admission-requests", new
            {
                mobile = HmsService.Mobile10(phone), patientName = req.Name, doctorId = req.DoctorId,
                plannedDate = req.PlannedDate?.ToString("yyyy-MM-dd"), reason = req.Reason, notes = req.Notes, appRef = req.Id.ToString("N")[..8],
            }, ct);
            if (!r.Ok || r.Body == null)
            {
                if (r.Code is "already_requested" or "patient_not_found") return (null, r.Error);
                req.Status = "failed"; req.Error = r.Error;
            }
            else req.ReferralId = HmsService.Str(r.Body.Value, "referralId");
            _db.HmsAdmissionRequests.Add(req);
            if (lead != null && req.Status != "failed")
                _db.LeadActivities.Add(new LeadActivity { LeadId = lead.Id, Kind = "note", CreatedAt = DateTime.UtcNow, Text = $"Admission requested in 1HMS by {byName ?? by}: {req.Reason}" });
            await _db.SaveChangesAsync(ct);
            return req.Status == "failed" ? (null, req.Error) : (req, null);
        }

        public static object View(HmsAdmissionRequest r) => new
        {
            id = r.Id, leadId = r.LeadId, phone = r.Phone, name = r.Name, doctorName = r.DoctorName, plannedDate = r.PlannedDate?.ToString("yyyy-MM-dd"),
            reason = r.Reason, status = r.Status, declineReason = r.DeclineReason, requestedBy = r.RequestedByName ?? r.RequestedBy, createdAt = r.CreatedAt, updatedAt = r.UpdatedAt,
        };
    }

    /// <summary>Every 15 minutes, for each organisation that connected 1HMS, brings in what changed.</summary>
    public class HmsLinkWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<HmsLinkWorker> _log;
        private readonly OrgDirectory _orgs;
        public HmsLinkWorker(IServiceScopeFactory scopes, ILogger<HmsLinkWorker> log, OrgDirectory orgs) { _scopes = scopes; _log = log; _orgs = orgs; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await _orgs.ForEachAsync(async _ =>
                {
                    try
                    {
                        using var scope = _scopes.CreateScope();
                        var link = scope.ServiceProvider.GetRequiredService<HmsLinkService>();
                        var c = link.Cfg;
                        if (!c.Connected || c.State is "revoked") return;
                        await link.SyncAsync("system", stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "1HMS sync failed"); }
                });
                await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
            }
        }
    }
}
